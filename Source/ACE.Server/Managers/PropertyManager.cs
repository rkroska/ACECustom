using ACE.Database;
using ACE.Database.Models.Shard;
using log4net;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Timers;

#nullable enable
namespace ACE.Server.Managers
{
    // Immutable class that holds a config setting for the server.
    public class ConfigProperty<T> where T : notnull
    {
        private readonly T _value;
        public readonly bool HasValue;
        public readonly T Default;
        public readonly string Description;

        public ConfigProperty(T value, T defaultValue, string description)
        {
            _value = value;
            HasValue = true;
            Default = defaultValue;
            Description = description;
        }

        public ConfigProperty(T defaultValue, string description)
        {
            _value = default;
            HasValue = false;
            Default = defaultValue;
            Description = description;
        }

        // Returns a new ConfigProperty with the desired value.
        public ConfigProperty<T> WithValue(T newValue)
        {
            return new ConfigProperty<T>(newValue, Default, Description);
        }
        public T Value => HasValue ? _value : Default;
    }

    // ==================================================================================
    // To change these values for the server,
    // please use the /modifybool, /modifylong, /modifydouble, and /modifystring commands
    // ==================================================================================
    public static class ServerConfig
    {
        private static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod()!.DeclaringType);

        /// <summary>
        /// Old key name -> its current name (owner 2026-10-01: endgame settings named after a tier became Zone Control
        /// "zc_" keys). An old name still works in /modify* and a row stored under it still loads - into the new key.
        /// </summary>
        private static readonly Dictionary<string, string> RenamedKeys = BuildRenamedKeys();

        /// <summary>The old-name -> new-name map behind <see cref="RenamedKeys"/>: the v11_ -> zc_ endgame keys, and #595's
        /// Prestige Coin falloff pace (same meaning under the kill cap's name).</summary>
        private static Dictionary<string, string> BuildRenamedKeys()
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var s in new[]
            {
                "pcthp_enabled", "pcthp_min_variation", "pcthp_base", "pcthp_tier_growth", "pcthp_boss_mult", "pcthp_crit_mult",
                "pcthp_variance", "pcthp_aug_threshold", "pcthp_reduction_cap", "pcthp_reduction_r", "min_attack_skill",
                "relief_aug_start", "relief_aug_max", "relief_aug_cap", "relief_aug_bend",
                "relief_dr_start", "relief_dr_max", "relief_dr_cap", "relief_dr_bend",
                "relief_critdr_start", "relief_critdr_max", "relief_critdr_cap", "relief_critdr_bend",
                "vuln_enabled", "vuln_min_variation", "vuln_effectiveness", "vuln_cap",
                "mob_dmg_taken_enabled", "mob_dmg_taken_min_variation", "mob_dmg_taken_mult", "mob_dmg_taken_boss_mult", "mob_dmg_taken_floor",
            })
                d["v11_" + s] = "zc_" + s;

            // Prestige Coin kill cap (2026-11-17): the falloff's full-rate pace from #595, same meaning under its new name
            d["zc_pcoin_falloff_kills_per_hour"] = "zc_kill_cap_start";
            return d;
        }

        /// <summary>The current name of a key (an old renamed name maps to its new one).</summary>
        public static string CanonicalKey(string key) => key != null && RenamedKeys.TryGetValue(key, out var renamed) ? renamed : key;

        /// <summary>Retrieve the property info by key (an old renamed key resolves to its current name).</summary>
        private static PropertyInfo? GetPropertyInfo<T>(string key) where T : notnull
        {
            key = CanonicalKey(key);
            var propInfo = typeof(ServerConfig).GetProperty(key, BindingFlags.Public | BindingFlags.Static);
            if (propInfo == null) return null;
            if (propInfo.PropertyType != typeof(ConfigProperty<T>)) return null;
            return propInfo;
        }

        /// <summary>
        /// Gets a ConfigProperty<T> for a configuration property using its string key.
        /// </summary>
        public static ConfigProperty<T>? GetConfigProperty<T>(string key) where T : notnull
        {
            var propertyInfo = GetPropertyInfo<T>(key);
            if (propertyInfo == null) return null;
            return (ConfigProperty<T>)propertyInfo.GetValue(null)!;
        }

        /// <summary>
        /// Sets a new value for a configuration property using its string key.
        /// This creates a new immutable ConfigProperty instance and atomically replaces the old one.
        /// Returns a bool representing whether the set succeeded or not.
        /// </summary>
        public static bool SetValue<T>(string key, T newValue, bool markModified = true) where T : notnull
        {
            // a double setting is never NaN / Infinity: every reader multiplies or compares with it, and NaN slips past
            // Math.Max / Math.Min / range checks (review 2026-10-04: a NaN aug-curve cap made players take no damage)
            if (newValue is double d && !double.IsFinite(d))
                return false;
            key = CanonicalKey(key);   // a change typed under an old name is stored under the new one
            var propInfo = GetPropertyInfo<T>(key);
            if (propInfo == null)
            {
                return false;
            }
            var oldVal = (ConfigProperty<T>)propInfo.GetValue(null)!;
            ConfigProperty<T> newVal = oldVal.WithValue(newValue);
            propInfo.SetValue(null, newVal);

            if (markModified) {
                // Assign, do NOT TryAdd. These dictionaries hold the value still waiting to be written,
                // and WriteUpdatesToDb only drains them every 5 minutes. TryAdd keeps the value that got
                // there first, so changing one property twice inside that window silently discarded the
                // second change - and worse, the following LoadFromDb read the stale first value back out
                // of the database and reapplied it over the live one, undoing what the admin just typed.
                if (typeof(T) == typeof(bool))
                {
                    _modifiedBoolProps[key] = (ConfigProperty<bool>)(object)newVal;
                }
                else if (typeof(T) == typeof(long))
                {
                    _modifiedLongProps[key] = (ConfigProperty<long>)(object)newVal;
                }
                else if (typeof(T) == typeof(double))
                {
                    _modifiedDoubleProps[key] = (ConfigProperty<double>)(object)newVal;
                }
                else if (typeof(T) == typeof(string))
                {
                    _modifiedStringProps[key] = (ConfigProperty<string>)(object)newVal;
                }
            }
            return true;
        }


        /// <summary>
        /// Loads all config values from the database.
        /// </summary>
        public static void LoadFromDb()
        {
            // Skip any key with a write still pending: the database row is older than the live
            // value, and applying it here would revert the admin's change until the next drain.
            // A row stored under an OLD key name (RenamedKeys) loads into the new key - unless a row under the new name
            // exists too, which then wins.
            var bools = DatabaseManager.ShardConfig.GetAllBools().ToList();
            var longs = DatabaseManager.ShardConfig.GetAllLongs().ToList();
            var doubles = DatabaseManager.ShardConfig.GetAllDoubles().ToList();
            var strings = DatabaseManager.ShardConfig.GetAllStrings().ToList();
            var storedKeys = new HashSet<string>(bools.Select(c => c.Key).Concat(longs.Select(c => c.Key))
                .Concat(doubles.Select(c => c.Key)).Concat(strings.Select(c => c.Key)), StringComparer.Ordinal);
            bool Shadowed(string key) => RenamedKeys.TryGetValue(key, out var renamed) && storedKeys.Contains(renamed);

            foreach (ConfigPropertiesBoolean c in bools)
            {
                if (_modifiedBoolProps.ContainsKey(CanonicalKey(c.Key)) || Shadowed(c.Key)) continue;
                SetValue(c.Key, c.Value, markModified: false);
            }
            // the endgame combat rules used to ride the retired system's switch (2026-10-01): a server that stored it
            // OFF keeps those rules off. Written ONCE (markModified) so later loads read zc_combat_rules_enabled itself and
            // flipping the retired switch can never turn the combat rules on (CodeRabbit #539)
            var legacySwitch = bools.FirstOrDefault(c => c.Key == nameof(prestige_systems_enabled));
            if (legacySwitch != null && !storedKeys.Contains(nameof(zc_combat_rules_enabled)) && !_modifiedBoolProps.ContainsKey(nameof(zc_combat_rules_enabled)))
                SetValue(nameof(zc_combat_rules_enabled), legacySwitch.Value, markModified: true);

            foreach (ConfigPropertiesLong c in longs)
            {
                var key = CanonicalKey(c.Key);
                if (_modifiedLongProps.ContainsKey(key) || _modifiedDoubleProps.ContainsKey(key) || Shadowed(c.Key)) continue;
                if (!SetValue(c.Key, c.Value, markModified: false) && GetPropertyInfo<double>(c.Key) != null)
                    SetValue(c.Key, (double)c.Value, markModified: false);
            }

            foreach (ConfigPropertiesDouble c in doubles)
            {
                if (_modifiedDoubleProps.ContainsKey(CanonicalKey(c.Key)) || Shadowed(c.Key)) continue;
                SetValue(c.Key, c.Value, markModified: false);
            }
            // the Prestige Coin kill cap (2026-11-17) replaced #595's falloff share zc_pcoin_falloff_mult (the share KEPT past the
            // pace; 1 = no falloff) with zc_kill_cap_reduction (the share CUT at each step) - not a plain rename. A server that
            // stored the old share keeps its meaning (1 stays "no cut"): written ONCE as 1 - share (markModified), so later loads
            // read zc_kill_cap_reduction itself, as #539 did for the combat switch. (#595's zc_pcoin_falloff_reserve has no
            // counterpart in the coin hour; a stored row is ignored.)
            var legacyFalloffShare = doubles.FirstOrDefault(c => c.Key == "zc_pcoin_falloff_mult");
            if (legacyFalloffShare != null && double.IsFinite(legacyFalloffShare.Value)
                && !storedKeys.Contains(nameof(zc_kill_cap_reduction)) && !_modifiedDoubleProps.ContainsKey(nameof(zc_kill_cap_reduction)))
                SetValue(nameof(zc_kill_cap_reduction), 1.0 - Math.Clamp(legacyFalloffShare.Value, 0.0, 1.0), markModified: true);

            foreach (ConfigPropertiesString c in strings)
            {
                if (_modifiedStringProps.ContainsKey(CanonicalKey(c.Key)) || Shadowed(c.Key)) continue;
                SetValue(c.Key, c.Value, markModified: false);
            }
        }

        /// <summary>
        /// Writes the updated config values to the database. Returns false when a row could not be written.
        /// A row that fails (e.g. the database is unreachable) is NOT dropped (2026-11-19): it is queued again, so the next save
        /// - the property worker's, every 5 minutes - tries it again, and LoadFromDb keeps the in-memory value meanwhile
        /// instead of reverting it to the old row. When the DATABASE is the problem (a connection or transient failure) the
        /// pass stops there, as before - the rows after it stay queued, so an outage costs one row's retries per pass, not one
        /// per queued row. Any other failure belongs to that row only: it is logged and queued again, and the pass goes on,
        /// so one row that can never be written does not hold back every other setting.
        /// One pass at a time (FlushLock; the property worker holds it for its write AND its reload, see FlushAndReload): a
        /// failed older row can only be queued again while no newer value for its key is pending (TryAdd), so it never comes
        /// back over a newer one.
        /// </summary>
        public static bool WriteUpdatesToDb()
        {
            lock (FlushLock)
                return WriteUpdatesToDbLocked();
        }

        /// <summary>
        /// Runs a read-modify-write of a setting while no save or reload pass is running, so a reload that read the
        /// database earlier can't put the old value back. False, without running it, when a pass holds on for 2 s.
        /// </summary>
        public static bool TryChange(Action change)
        {
            if (!System.Threading.Monitor.TryEnter(FlushLock, TimeSpan.FromSeconds(2)))
                return false;
            try
            {
                change();
                return true;
            }
            finally { System.Threading.Monitor.Exit(FlushLock); }
        }

        /// <summary>
        /// For an admin command (often on the world thread): write the queued rows now. It waits at most 2 s for a pass that is
        /// already running (the property worker's) instead of queueing behind it; its own write is synchronous, as it always
        /// was. Returns true only when THIS key has really been written; false = not saved yet (the write failed, or the
        /// worker's pass was still running) - a later pass writes it, and only a crash or forced stop before that loses it.
        /// </summary>
        public static bool SaveNow(string key)
        {
            if (!System.Threading.Monitor.TryEnter(FlushLock, TimeSpan.FromSeconds(2)))
                return false;   // the worker's pass may be writing this very row right now - never report it as saved
            try
            {
                WriteUpdatesToDbLocked();
                return !IsPendingSave(key);   // answered inside the lock: no other pass can be half way through it
            }
            finally { System.Threading.Monitor.Exit(FlushLock); }
        }

        /// <summary>
        /// SaveNow for several keys at once: true only when every one of them has really been written, checked inside the save
        /// lock (no other pass can be half way through one of them). False when the lock wasn't free within 2 s: not confirmed.
        /// </summary>
        public static bool SaveAllNow(params string[] keys)
        {
            if (!System.Threading.Monitor.TryEnter(FlushLock, TimeSpan.FromSeconds(2)))
                return false;
            try
            {
                WriteUpdatesToDbLocked();
                return keys.All(key => !IsPendingSave(key));
            }
            finally { System.Threading.Monitor.Exit(FlushLock); }
        }

        /// <summary>The property worker's pass (and the shutdown flush): write, then reload, under the save lock - so no save
        /// can complete between the reload reading a row and checking whether that key is still queued, and put the old row
        /// back over a value that was just saved.</summary>
        /// <param name="skipIfBusy">The 5-minute timer: when a pass is still running (stuck on a database outage), skip this
        /// tick instead of piling up threads waiting behind it. The shutdown flush waits.</param>
        public static void FlushAndReload(bool skipIfBusy = false)
        {
            if (!System.Threading.Monitor.TryEnter(FlushLock, skipIfBusy ? TimeSpan.Zero : System.Threading.Timeout.InfiniteTimeSpan))
                return;
            try
            {
                WriteUpdatesToDbLocked();
                LoadFromDb();
            }
            finally { System.Threading.Monitor.Exit(FlushLock); }
        }

        /// <summary>True when the database itself failed (connection, timeout, retries used up) - not this one row.</summary>
        public static bool IsDatabaseOutage(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is Microsoft.EntityFrameworkCore.Storage.RetryLimitExceededException || e is TimeoutException
                    || e is System.Net.Sockets.SocketException || (e is System.Data.Common.DbException db && db.IsTransient))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// True when the database holds this key's latest value: not queued, and no save pass is running (a running pass has
        /// already taken its row off the queue but may not have written it yet). False = not sure yet; never blocks.
        /// </summary>
        public static bool IsSavedNow(string key)
        {
            if (!System.Threading.Monitor.TryEnter(FlushLock))
                return false;
            try { return !IsPendingSave(key); }
            finally { System.Threading.Monitor.Exit(FlushLock); }
        }

        /// <summary>True while a change to this config key is queued and not yet in the database.</summary>
        public static bool IsPendingSave(string key)
        {
            var k = CanonicalKey(key);
            return _modifiedBoolProps.ContainsKey(k) || _modifiedLongProps.ContainsKey(k)
                || _modifiedDoubleProps.ContainsKey(k) || _modifiedStringProps.ContainsKey(k);
        }

        private static readonly object FlushLock = new();

        private static bool WriteUpdatesToDbLocked()
        {
            var outage = false;
            var ok = FlushPending(_modifiedBoolProps, ref outage, (key, property) =>
                {
                    if (DatabaseManager.ShardConfig.BoolExists(key))
                        DatabaseManager.ShardConfig.SaveBool(new ConfigPropertiesBoolean { Key = key, Value = property.Value, Description = property.Description });
                    else
                        DatabaseManager.ShardConfig.AddBool(key, property.Value, property.Description);
                });
            if (!outage) ok &= FlushPending(_modifiedLongProps, ref outage, (key, property) =>
                {
                    if (DatabaseManager.ShardConfig.LongExists(key))
                        DatabaseManager.ShardConfig.SaveLong(new ConfigPropertiesLong { Key = key, Value = property.Value, Description = property.Description });
                    else
                        DatabaseManager.ShardConfig.AddLong(key, property.Value, property.Description);
                });
            if (!outage) ok &= FlushPending(_modifiedDoubleProps, ref outage, (key, property) =>
                {
                    if (DatabaseManager.ShardConfig.DoubleExists(key))
                        DatabaseManager.ShardConfig.SaveDouble(new ConfigPropertiesDouble { Key = key, Value = property.Value, Description = property.Description });
                    else
                        DatabaseManager.ShardConfig.AddDouble(key, property.Value, property.Description);
                });
            if (!outage) ok &= FlushPending(_modifiedStringProps, ref outage, (key, property) =>
                {
                    if (DatabaseManager.ShardConfig.StringExists(key))
                        DatabaseManager.ShardConfig.SaveString(new ConfigPropertiesString { Key = key, Value = property.Value, Description = property.Description });
                    else
                        DatabaseManager.ShardConfig.AddString(key, property.Value, property.Description);
                });
            return ok && !outage;
        }

        /// <summary>Writes the queued rows. A row that throws is logged and queued again (a newer change made meanwhile wins);
        /// on a database outage the pass stops there (<paramref name="outage"/> set), otherwise it goes on with the next row.</summary>
        private static bool FlushPending<T>(ConcurrentDictionary<string, ConfigProperty<T>> pending, ref bool outage, Action<string, ConfigProperty<T>> save)
        {
            var ok = true;
            foreach (var key in pending.Keys)
            {
                if (!pending.TryRemove(key, out var property))
                    continue;
                try
                {
                    save(key, property);
                }
                catch (Exception ex)
                {
                    ok = false;
                    pending.TryAdd(key, property);
                    log.Error($"[CONFIG] could not write {key} to the database - kept, it is tried again on the next save: {ex.Message}");
                    if (IsDatabaseOutage(ex))
                    {
                        outage = true;   // the database is down: leave the rest queued for the next pass
                        return false;
                    }
                }
            }
            return ok;
        }

        /// <summary>
        /// Prints a human-readable config string.
        /// </summary>
        public static string DebugString()
        {
            var properties = typeof(ServerConfig).GetProperties(BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic);
            var propsByType = new Dictionary<System.Type, List<string>>();
            var sb = new StringBuilder();
            sb.AppendLine("Configuration Properties:");
            sb.AppendLine("-------------------------");

            foreach (var propInfo in properties)
            {
                // Check if the property type is a ConfigProperty<T>
                if (propInfo.PropertyType.IsGenericType && propInfo.PropertyType.GetGenericTypeDefinition() == typeof(ConfigProperty<>))
                {
                    // Get the generic type argument (T), e.g., bool, long, double, string
                    var propertyType = propInfo.PropertyType.GetGenericArguments()[0];
                    if (!propsByType.ContainsKey(propertyType)) propsByType[propertyType] = [];

                    dynamic prop = propInfo.GetValue(null)!;
                    propsByType[propertyType].Add(
                        string.Format("- {0}: {1} (Current: {2}, Default: {3})", prop.Name, prop.Description, prop.HasValue ? prop.Value.ToString() : "not set", prop.Default.ToString())
                    );
                }
            }

            // --- Output Formatting ---
            foreach (var kvp in propsByType.OrderBy(x => x.Key.Name))
            {
                sb.AppendLine($"\n{kvp.Key.Name} properties:");
                foreach (var detail in kvp.Value) sb.AppendLine(detail);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Human-readable dump of combat-pet-related server properties (current effective values + copy-paste /modify* lines).
        /// Includes <c>pet_*</c>, <c>damage_event_debug*</c>, and <c>mob_awareness_range</c> (scales creature awareness used by combat pet targeting).
        /// </summary>
        public static string CombatPetRelatedServerConfigDump()
        {
            static bool IncludeKey(string name) =>
                name.StartsWith("pet_", StringComparison.Ordinal)
                || name.StartsWith("damage_event_debug", StringComparison.Ordinal)
                || string.Equals(name, "mob_awareness_range", StringComparison.Ordinal);

            var sb = new StringBuilder();
            sb.AppendLine("=== ServerConfig: combat pets & related ===");
            sb.AppendLine("Effective values = code defaults overridden by shard config DB + any /modify* this process.");
            sb.AppendLine("Keys: pet_*, damage_event_debug*, mob_awareness_range");
            sb.AppendLine();

            var props = typeof(ServerConfig).GetProperties(BindingFlags.Public | BindingFlags.Static)
                .Where(p => IncludeKey(p.Name))
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .ToList();

            foreach (var pi in props)
            {
                if (!pi.PropertyType.IsGenericType || pi.PropertyType.GetGenericTypeDefinition() != typeof(ConfigProperty<>))
                    continue;

                var cfgObj = pi.GetValue(null);
                if (cfgObj == null)
                    continue;

                // ConfigProperty<T> exposes HasValue/Default as public fields; Value is a property.
                const BindingFlags instancePublic = BindingFlags.Public | BindingFlags.Instance;
                var cfgType = cfgObj.GetType();
                var hasValueField = cfgType.GetField(nameof(ConfigProperty<bool>.HasValue), instancePublic);
                var defaultField = cfgType.GetField(nameof(ConfigProperty<bool>.Default), instancePublic);
                var valueProp = cfgType.GetProperty(nameof(ConfigProperty<bool>.Value), instancePublic);
                if (hasValueField == null || defaultField == null || valueProp == null)
                    continue;

                var hasValue = (bool)hasValueField.GetValue(cfgObj)!;
                var val = valueProp.GetValue(cfgObj);
                var def = defaultField.GetValue(cfgObj);
                var valueType = pi.PropertyType.GetGenericArguments()[0];

                var source = hasValue ? "override (DB or /modify)" : "code default";

                sb.AppendLine($"{pi.Name}: {FormatConfigValueForDump(val, valueType)} (default {FormatConfigValueForDump(def, valueType)}, {source})");
                sb.AppendLine(BuildModifyCommandLine(pi.Name, val, valueType));
                sb.AppendLine();
            }

            return sb.ToString();
        }

        /// <summary>
        /// Compact double formatting for in-game chat (avoids binary float noise like 0.84999999999999998).
        /// </summary>
        private static string FormatDoubleForPetConfigDump(double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d))
                return d.ToString(CultureInfo.InvariantCulture);

            var r = Math.Round(d, 6, MidpointRounding.AwayFromZero);
            if (Math.Abs(r - Math.Truncate(r)) < 1e-9)
                return ((long)Math.Truncate(r)).ToString(CultureInfo.InvariantCulture);

            return r.ToString("0.######", CultureInfo.InvariantCulture);
        }

        private static string FormatConfigValueForDump(object? value, Type valueType)
        {
            if (value == null)
                return "null";
            if (valueType == typeof(double))
                return FormatDoubleForPetConfigDump((double)value);
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }

        private static string BuildModifyCommandLine(string key, object? value, Type valueType)
        {
            if (value == null)
                return $"# (no value) {key}";

            if (valueType == typeof(bool))
                return $"/modifybool {key} {((bool)value).ToString().ToLowerInvariant()}";
            if (valueType == typeof(long))
                return $"/modifylong {key} {Convert.ToInt64(value, CultureInfo.InvariantCulture)}";
            if (valueType == typeof(double))
                return $"/modifydouble {key} {FormatDoubleForPetConfigDump((double)value)}";
            if (valueType == typeof(string))
            {
                var s = (string)value;
                return $"/modifystring {key} {s}";
            }

            return $"# {key} ({valueType.Name})";
        }

        /// <summary>
        /// Modified properties that need to be written to the database.
        /// </summary>
        private static readonly ConcurrentDictionary<string, ConfigProperty<bool>> _modifiedBoolProps = [];
        private static readonly ConcurrentDictionary<string, ConfigProperty<long>> _modifiedLongProps = [];
        private static readonly ConcurrentDictionary<string, ConfigProperty<double>> _modifiedDoubleProps = [];
        private static readonly ConcurrentDictionary<string, ConfigProperty<string>> _modifiedStringProps = [];

        /// <summary>
        /// Public accessors for the current config values.
        /// These properties' names will match the key used for storing them to the database using reflection.
        /// </summary>
        public static ConfigProperty<bool> account_login_boots_in_use { get; private set; } = new(true, "if FALSE, oldest connection to account is not booted when new connection occurs");
        public static ConfigProperty<bool> advocate_fane_auto_bestow { get; private set; } = new(false, "If enabled, Advocate Fane will automatically bestow new advocates to advocate_fane_auto_bestow_level");
        public static ConfigProperty<bool> aetheria_heal_color { get; private set; } = new(false, "If enabled, changes the aetheria healing over time messages from the default retail red color to green");
        public static ConfigProperty<bool> allow_combat_mode_crafting { get; private set; } = new(false, "If enabled, allows players to do crafting (recipes) from all stances. Forces players to NonCombat first, then continues to recipe action.");
        public static ConfigProperty<bool> allow_door_hold { get; private set; } = new(true, "enables retail behavior where standing on a door while it is closing keeps the door as ethereal until it is free from collisions, effectively holding the door open for other players");
        public static ConfigProperty<bool> allow_fast_chug { get; private set; } = new(true, "enables retail behavior where a player can consume food and drink faster than normal by breaking animation");
        public static ConfigProperty<bool> allow_jump_loot { get; private set; } = new(true, "enables retail behavior where a player can quickly loot items while jumping, bypassing the 'crouch down' animation");
        public static ConfigProperty<bool> allow_negative_dispel_resist { get; private set; } = new(true, "enables retail behavior where #-# negative dispels can be resisted");
        public static ConfigProperty<bool> allow_negative_rating_curve { get; private set; } = new(true, "enables retail behavior where negative DRR from void dots didn't switch to the reverse rating formula, resulting in a possibly unintended curve that quickly ramps up as -rating goes down, eventually approaching infinity / divide by 0 for -100 rating. less than -100 rating would produce negative numbers.");
        public static ConfigProperty<bool> allow_pkl_bump { get; private set; } = new(true, "enables retail behavior where /pkl checks for entry collisions, bumping the player position over if standing on another PKLite. This effectively enables /pkl door skipping from retail");
        public static ConfigProperty<bool> allow_summoning_killtask_multicredit { get; private set; } = new(true, "enables retail behavior where a summoner can get multiple killtask credits from a monster");
        public static ConfigProperty<bool> assess_creature_mod { get; private set; } = new(false, "(non-retail function) If enabled, re-enables former skill formula, when assess creature skill is not trained or spec'ed");
        public static ConfigProperty<bool> attribute_augmentation_safety_cap { get; private set; } = new(true, "if TRUE players are not able to use attribute augmentations if the innate value of the target attribute is >= 96. All normal restrictions to these augmentations still apply.");
        /// <summary>When true, <c>/createinst</c> from prestige variation 11 auto-adds instances for variations 12 through max configured. When false (default), only explicit <c>-mirror</c>/<c>-mv</c> lists mirror; use <c>/modifybool</c>.</summary>
        public static ConfigProperty<bool> createinst_auto_mirror_higher_prestige_variants { get; private set; } = new(false, "createinst from var 11 auto-mirrors to 12..max when TRUE. Default FALSE: mirror only with -mirror list. Retail (null/0-10) never mirrors.");
        public static ConfigProperty<bool> chat_disable_general { get; private set; } = new(false, "disable general global chat channel");
        public static ConfigProperty<bool> chat_disable_lfg { get; private set; } = new(false, "disable lfg global chat channel");
        public static ConfigProperty<bool> chat_disable_olthoi { get; private set; } = new(false, "disable olthoi global chat channel");
        public static ConfigProperty<bool> chat_disable_roleplay { get; private set; } = new(false, "disable roleplay global chat channel");
        public static ConfigProperty<bool> chat_disable_trade { get; private set; } = new(false, "disable trade global chat channel");
        public static ConfigProperty<bool> chat_echo_only { get; private set; } = new(false, "global chat returns to sender only");
        public static ConfigProperty<bool> chat_echo_reject { get; private set; } = new(false, "global chat returns to sender on reject");
        public static ConfigProperty<bool> chat_inform_reject { get; private set; } = new(true, "global chat informs sender on reason for reject");
        public static ConfigProperty<bool> chat_log_abuse { get; private set; } = new(false, "log abuse chat");
        public static ConfigProperty<bool> chat_log_admin { get; private set; } = new(false, "log admin chat");
        public static ConfigProperty<bool> chat_log_advocate { get; private set; } = new(false, "log advocate chat");
        public static ConfigProperty<bool> chat_log_allegiance { get; private set; } = new(false, "log allegiance chat");
        public static ConfigProperty<bool> chat_log_audit { get; private set; } = new(true, "log audit chat");
        public static ConfigProperty<bool> chat_log_debug { get; private set; } = new(false, "log debug chat");
        public static ConfigProperty<bool> chat_log_fellow { get; private set; } = new(false, "log fellow chat");
        public static ConfigProperty<bool> chat_log_general { get; private set; } = new(false, "log general chat");
        public static ConfigProperty<bool> chat_log_global { get; private set; } = new(false, "log global broadcasts");
        public static ConfigProperty<bool> chat_log_help { get; private set; } = new(false, "log help chat");
        public static ConfigProperty<bool> chat_log_lfg { get; private set; } = new(false, "log LFG chat");
        public static ConfigProperty<bool> chat_log_olthoi { get; private set; } = new(false, "log olthoi chat");
        public static ConfigProperty<bool> chat_log_qa { get; private set; } = new(false, "log QA chat");
        public static ConfigProperty<bool> chat_log_roleplay { get; private set; } = new(false, "log roleplay chat");
        public static ConfigProperty<bool> chat_log_sentinel { get; private set; } = new(false, "log sentinel chat");
        public static ConfigProperty<bool> chat_log_society { get; private set; } = new(false, "log society chat");
        public static ConfigProperty<bool> chat_log_trade { get; private set; } = new(false, "log trade chat");
        public static ConfigProperty<bool> chat_log_townchans { get; private set; } = new(false, "log advocate town chat");
        public static ConfigProperty<bool> chat_requires_account_15days { get; private set; } = new(false, "global chat privileges requires accounts to be 15 days or older");
        public static ConfigProperty<bool> chess_enabled { get; private set; } = new(true, "if FALSE then chess will be disabled");
        public static ConfigProperty<bool> use_cloak_proc_custom_scale { get; private set; } = new(false, "If TRUE, the calculation for cloak procs will be based upon the values set by the server oeprator.");
        public static ConfigProperty<bool> client_movement_formula { get; private set; } = new(false, "If enabled, server uses DoMotion/StopMotion self-client movement methods instead of apply_raw_movement");
        public static ConfigProperty<bool> container_opener_name { get; private set; } = new(false, "If enabled, when a player tries to open a container that is already in use by someone else, replaces 'someone else' in the message with the actual name of the player");
        public static ConfigProperty<bool> corpse_decay_tick_logging { get; private set; } = new(false, "If ENABLED then player corpse ticks will be logged");
        public static ConfigProperty<bool> corpse_destroy_pyreals { get; private set; } = new(true, "If FALSE then pyreals will not be completely destroyed on player death");
        public static ConfigProperty<bool> craft_exact_msg { get; private set; } = new(false, "If TRUE, and player has crafting chance of success dialog enabled, shows them an additional message in their chat window with exact %");
        public static ConfigProperty<bool> creature_name_check { get; private set; } = new(true, "if enabled, creature names in world database restricts player names during character creation");
        public static ConfigProperty<bool> creatures_drop_createlist_wield { get; private set; } = new(false, "If FALSE then Wielded items in CreateList will not drop. Retail defaulted to TRUE but there are currently data errors");
        public static ConfigProperty<bool> equipmentsetid_enabled { get; private set; } = new(true, "enable this to allow adding EquipmentSetIDs to loot armor");
        public static ConfigProperty<bool> equipmentsetid_name_decoration { get; private set; } = new(false, "enable this to add the EquipmentSet name to loot armor name");
        public static ConfigProperty<bool> fastbuff { get; private set; } = new(true, "If TRUE, enables the fast buffing trick from retail.");
        public static ConfigProperty<bool> fellow_busy_no_recruit { get; private set; } = new(true, "if FALSE, fellows can be recruited while they are busy, different from retail");
        public static ConfigProperty<bool> fellow_kt_killer { get; private set; } = new(true, "if FALSE, fellowship kill tasks will share with the fellowship, even if the killer doesn't have the quest");
        public static ConfigProperty<bool> fellow_kt_landblock { get; private set; } = new(false, "if TRUE, fellowship kill tasks will share with landblock range (192 distance radius, or entire dungeon)");
        public static ConfigProperty<bool> fellow_quest_bonus { get; private set; } = new(false, "if TRUE, applies EvenShare formula to fellowship quest reward XP (300% max bonus, defaults to false in retail)");
        public static ConfigProperty<bool> fellowship_additive { get; private set; } = new ConfigProperty<bool>(false, "changes the calculation of fellowship sharing");
        public static ConfigProperty<long> fellowship_max_size { get; private set; } = new(0, "the most members a fellowship may have, auto fellowships included; 0 = no limit (owner 2026-11-05). Live: /modifylong fellowship_max_size <n>. Lowering it never removes anyone: a fellowship over the new size just takes nobody new");
        public static ConfigProperty<bool> fellowship_xp_debug_logging { get; private set; } = new(false, "if enabled, logs detailed fellowship XP distance check statistics every 10 seconds for performance monitoring");
        public static ConfigProperty<bool> fix_chest_missing_inventory_window { get; private set; } = new(false, "Very non-standard fix. This fixes an acclient bug where unlocking a chest, and then quickly opening it before the client has received the Locked=false update from server can result in the chest opening, but with the chest inventory window not displaying. Bug has a higher chance of appearing with more network latency.");
        public static ConfigProperty<bool> gateway_ties_summonable { get; private set; } = new(true, "if disabled, players cannot summon ties from gateways. defaults to enabled, as in retail");
        public static ConfigProperty<bool> guid_reuse_advance_instance { get; private set; } = new(true, "Invisible-mob fix (2026-09-18). If TRUE, every object on a dynamic GUID (new, or restored from the database) starts its ObjectInstance sequence at a server-uptime value (60-minute units), so a client still holding a record for an earlier owner of a recycled GUID replaces it instead of treating the new object as the old one (a creature that is never drawn but still attacks). FALSE = stock ACE (constant instance 0). READ ONCE AT STARTUP: a change applies on the next restart only, because the client rejects an instance lower than one it already saw on that GUID, so switching off mid-session would hide new objects. Kill switch for the first days on live, to be removed afterwards. To disable: /modifybool guid_reuse_advance_instance false, then restart.");
        public static ConfigProperty<bool> house_15day_account { get; private set; } = new(true, "if disabled, houses can be purchased with accounts created less than 15 days old");
        public static ConfigProperty<bool> house_30day_cooldown { get; private set; } = new(true, "if disabled, houses can be purchased without waiting 30 days between each purchase");
        public static ConfigProperty<bool> house_hook_limit { get; private set; } = new(true, "if disabled, house hook limits are ignored");
        public static ConfigProperty<bool> vault_enabled { get; private set; } = new(true, "Account Vault: if disabled, /storage and the storage slot refuse and no strongbox opens; a character that logs in while it is disabled has no storage slot");
        public static ConfigProperty<long> vault_max_pages { get; private set; } = new(50, "Account Vault: strongboxes one account may hold, every character's Personal Strongboxes counted (250 items each). Used as 1 to 255. A strongbox that already exists always opens, also above a lowered limit");
        public static ConfigProperty<double> vault_sort_cooldown_minutes { get; private set; } = new(2.0, "Account Vault: the shortest time between two /storage sort runs on one account");
        public static ConfigProperty<bool> vault_sort_enabled { get; private set; } = new(true, "Account Vault: if disabled, /storage sort (and the storage plugin's Sort) refuses; a sort under way finishes");
        public static ConfigProperty<bool> vault_site_move { get; private set; } = new(false, "Account Vault: if enabled, players can move items on the website's Storage page (between their strongboxes, and to or from the packs of a character that is in the game) and sort their strongboxes there. Disabled = the page shows everything, and strongboxes can be renamed, given a picture and put in another order there, nothing more");
        public static ConfigProperty<string> vault_excluded_items { get; private set; } = new("", "Account Vault: more items that never go into a strongbox, as wcids separated by commas. Everything the bank takes is refused anyway. One already in a strongbox can still be taken out");
        public static ConfigProperty<bool> house_hookgroup_limit { get; private set; } = new(true, "if disabled, house hook group limits are ignored");
        public static ConfigProperty<bool> house_per_char { get; private set; } = new(false, "if TRUE, allows 1 house per char instead of 1 house per account");
        public static ConfigProperty<bool> house_purchase_requirements { get; private set; } = new(true, "if disabled, requirements to purchase/rent house are not checked");
        public static ConfigProperty<bool> house_rent_enabled { get; private set; } = new(true, "If FALSE then rent is not required");
        public static ConfigProperty<bool> emote_give_merge_stacks { get; private set; } = new(true, "(non-retail function) If enabled, stackable items an NPC gives (emote Give) first top up matching stacks the player already carries, so a reward needs no free pack slot when a stack has room");
        public static ConfigProperty<bool> iou_trades { get; private set; } = new(false, "(non-retail function) If enabled, IOUs can be traded for objects that are missing in DB but added/restored later on");
        public static ConfigProperty<bool> item_dispel { get; private set; } = new(false, "if enabled, allows players to dispel items. defaults to end of retail, where item dispels could only target creatures");
        public static ConfigProperty<bool> legacy_loot_system { get; private set; } = new(false, "use the previous iteration of the ace lootgen system");
        public static ConfigProperty<bool> lifestone_broadcast_death { get; private set; } = new(true, "if true, player deaths are additionally broadcast to other players standing near the destination lifestone");
        public static ConfigProperty<bool> loot_quality_mod { get; private set; } = new(true, "if FALSE then the loot quality modifier of a Death Treasure profile does not affect loot generation");
        public static ConfigProperty<bool> missile_power_bar { get; private set; } = new(true, "If TRUE, the missile accuracy bar scales DAMAGE along the missile power ladder: missile_power_fast (bar 0, default 1.0), missile_power_mid (bar 0.5, default 0 = the average of fast and full) and missile_power_full (bar 1, default 2.5), each clamped to 0.1-10 at use and editable live with /missilepower <fast> <full> [mid]; attack skill keeps a 1.0x-1.6x accuracy bonus across the bar. If FALSE, retail behavior: the bar scales attack skill 0.6x-1.6x and damage is flat. Applies live, no restart. Use /modifybool missile_power_bar <true/false>.");
        /// <summary>Missile power ladder (owner 2026-09-12): damage multiplier at the FAST end of the accuracy bar
        /// (bar = 0). Only read while missile_power_bar is TRUE. Edit with /missilepower.</summary>
        public static ConfigProperty<double> missile_power_fast { get; private set; } = new(1.0, "Missile power ladder: damage multiplier at full speed (bar 0). Active only while missile_power_bar is TRUE. Edit with /missilepower <fast> <full> [mid].");
        /// <summary>Missile power ladder: multiplier at FULL draw (bar = 1).</summary>
        public static ConfigProperty<double> missile_power_full { get; private set; } = new(2.5, "Missile power ladder: damage multiplier at full draw (bar 1). Active only while missile_power_bar is TRUE. Edit with /missilepower <fast> <full> [mid].");
        /// <summary>Missile power ladder: multiplier at MID bar (0.5). 0 = unset = the average of fast and full (a straight line).</summary>
        public static ConfigProperty<double> missile_power_mid { get; private set; } = new(0.0, "Missile power ladder: damage multiplier at mid bar (0.5). 0 = the average of fast and full (straight line). Active only while missile_power_bar is TRUE. Edit with /missilepower <fast> <full> [mid].");
        /// <summary>Windup move cap for NPK casters, in metres (2026-11-23). PK casters always use WindupMoveCap.PkCap (6 m);
        /// NPKs had no cap at all, so a client that does not stop its character during a windup could run through every cast.
        /// 0 = off (retail ACE behavior). See WindupMoveCap.</summary>
        public static ConfigProperty<double> npk_windup_max_move { get; private set; } = new(0.0, "Max distance in metres an NPK may move from where a spell windup started before the cast fizzles ('Your movement disrupted spell casting!'; once the gesture has started, mana and components are still spent, like the PK cap). Client positions in the first 0.25 s of a cast move the start point (the server's view lags the client), so up to ~4.5 m of running at cast start is forgiven. Checked at every client position during the cast and when the spell lands; for 3 s after it lands, positions further than run speed allows from the cast start are refused and the client is sent back. 0 = off, NPKs move freely (default, retail ACE). PKs always use the fixed 6 m cap. Measured 2026-11-23: retail client 1.7-9.2 m per Clouded Soul windup while moving, a client that ignores windups 6.7-17 m. Applies live. Use /modifydouble npk_windup_max_move <metres>.");
        public static ConfigProperty<bool> myquest_throttle_enabled { get; private set; } = new(true, "if TRUE, then the player will be limited in their calls to this");
        public static ConfigProperty<bool> zc_weapon_zone_lock { get; private set; } = new(false, "if TRUE, ZC-stamped weapons (ZcTier 11+) only apply their CUSTOM power - aug-scaling damage, modifier cards, procs - while their PLAYER wielder stands inside an enabled Zone Control area; outside, the weapon performs at its base T11 stats (the fallback). FALSE (default) = full power everywhere. Applies live, no restart. Use /modifybool zc_weapon_zone_lock <true/false>. Surfaced as the GM Tools > Combat 'Only in Authored Areas' toggle.");
        public static ConfigProperty<bool> zc_armor_zone_lock { get; private set; } = new(false, "if TRUE, worn ZC-stamped gear (ZcTier 11+) only contributes its Modifier LINES - the 50200-block bonuses and the ZC portion of the Gear* rating sums - while the PLAYER wearing it stands inside an enabled Zone Control area; outside, the gear falls back to its base stats (AL/protections stay). FALSE (default) = full power everywhere. Applies live. Use /modifybool zc_armor_zone_lock <true/false>. GM Tools > Shard Combat 'Armor Zone Lock'.");
        public static ConfigProperty<bool> set_ratings_enabled { get; private set; } = new(false, "T9+ ARMOUR SET BONUSES (owner 2026-11-30): if TRUE, wearing 2+ T9+ pieces of one retail armour set gives a flat percent in its stat, the same at every tier (full set: Soldier's / Archer's / Adept's +10% melee / missile / spell damage, Defender's 10% less damage taken, Dexterous +12% on the final crit damage, Swift +5 crit chance points, Hearty +10% max health, Wise +10% healing received, Hardened 10% less crit damage taken, Reinforced 10% fewer crits taken, Interlocking 10% less nether damage, the proof sets 20% less damage of their element). Converted to the matching rating on top of what the player has, outside the gear caps. T11+ pieces stop counting under the armor zone lock; T9/T10 pieces count everywhere. Retail set spells are unchanged. Applies live. Use /modifybool set_ratings_enabled <true/false>.");
        public static ConfigProperty<string> set_ratings_count_factors { get; private set; } = new("0.25,0.5,0.75,1.0", "T9+ ARMOUR SET BONUSES: share of the full-set percent for 2, 3, 4, 5 pieces (one value per count from 2 up; the last value is the full set and the piece count where counting stops). Applies live.");
        public static ConfigProperty<string> set_ratings_pct_overrides { get; private set; } = new("", "T9+ ARMOUR SET BONUSES: per-set override of the full-set percent, as Name=value pairs separated by commas (e.g. Hearty=8,Swift=4). Defaults: Soldiers/Archers/Adepts/Defenders/Hearty/Wise/Hardened/Reinforced/Interlocking 10, Dexterous 12, Swift 5 (crit chance points), Flameproof/Acidproof/Coldproof/Lightningproof 20. Reductions are held under 90. Empty = all defaults. Applies live.");
        public static ConfigProperty<long> zc_lock_t10_damage { get; private set; } = new(211, "while the armor zone lock holds T11+ worn gear (outside a T11 zone), the Damage rating a FULL 18-piece T11 kit counts as - each worn T11 piece gives 1/18 of it. Default = max T10 gear.");
        public static ConfigProperty<long> zc_lock_t10_damage_resist { get; private set; } = new(92, "while the armor zone lock holds T11+ worn gear (outside a T11 zone), the Damage Resist rating a FULL 18-piece T11 kit counts as - each worn T11 piece gives 1/18 of it. Default = max T10 gear.");
        public static ConfigProperty<long> zc_lock_t10_crit { get; private set; } = new(28, "while the armor zone lock holds T11+ worn gear (outside a T11 zone), the Crit rating a FULL 18-piece T11 kit counts as - each worn T11 piece gives 1/18 of it. Default = max T10 gear.");
        public static ConfigProperty<long> zc_lock_t10_crit_resist { get; private set; } = new(19, "while the armor zone lock holds T11+ worn gear (outside a T11 zone), the Crit Resist rating a FULL 18-piece T11 kit counts as - each worn T11 piece gives 1/18 of it. Default = max T10 gear.");
        public static ConfigProperty<long> zc_lock_t10_crit_damage { get; private set; } = new(194, "while the armor zone lock holds T11+ worn gear (outside a T11 zone), the Crit Damage rating a FULL 18-piece T11 kit counts as - each worn T11 piece gives 1/18 of it. Default = max T10 gear.");
        public static ConfigProperty<long> zc_lock_t10_crit_damage_resist { get; private set; } = new(73, "while the armor zone lock holds T11+ worn gear (outside a T11 zone), the Crit Damage Resist rating a FULL 18-piece T11 kit counts as - each worn T11 piece gives 1/18 of it. Default = max T10 gear.");
        public static ConfigProperty<long> zc_lock_t10_healing_boost { get; private set; } = new(355, "while the armor zone lock holds T11+ worn gear (outside a T11 zone), the Healing Boost rating a FULL 18-piece T11 kit counts as - each worn T11 piece gives 1/18 of it. Default = max T10 gear.");
        public static ConfigProperty<long> zc_lock_t10_nether_resist { get; private set; } = new(142, "while the armor zone lock holds T11+ worn gear (outside a T11 zone), the Nether Resist rating a FULL 18-piece T11 kit counts as - each worn T11 piece gives 1/18 of it. Default = max T10 gear.");
        public static ConfigProperty<long> zc_lock_t10_max_health { get; private set; } = new(1810, "while the armor zone lock holds T11+ worn gear (outside a T11 zone), the Max Health (hit points) a FULL 18-piece T11 kit counts as - each worn T11 piece gives 1/18 of it. Default = max T10 gear. A live change reaches a player at their next zone border, re-equip or login.");
        public static ConfigProperty<bool> zc_pertier_authoring { get; private set; } = new(false, "AUTHORING-UX mode shared by every dev's ZoneControl plugin (it changes where the Modifiers tabs WRITE, not how combat resolves). FALSE (default) = Anchored banding: T11 and T25 anchor boxes on the v11 Default, tiers 12-24 derived on the line. TRUE = Per-Tier: every tier's boxes edit that tier's own VariationDefault directly; an authored per-tier value shadows the anchor lerp for that stat (the Merge shadow rule). Flip via /modifybool zc_pertier_authoring <true/false> or the Modifiers tab switch.");
        public static ConfigProperty<bool> audit_short_numbers { get; private set; } = new(true, "if TRUE (default), large AMOUNTS in audit lines (in-game Audit channel + its Discord copy: /grantxp, /grantluminance) print short with the exact amount after it - 5B (5,000,000,000), 1.2M (1,200,000) (K / M / B / T / Q). FALSE = full numbers with commas. Ids are never shortened (owner 2026-09-27). Applies live. Use /modifybool audit_short_numbers <true/false>. GM Tools > Shard Combat > Audit Log 'Short Numbers'.");
        public static ConfigProperty<bool> zc_killxp_diag { get; private set; } = new(false, "if TRUE, every governed (Zone Control) monster kill writes a [KILLXP] line per rewarded player to the server log - the launch-day XP/luminance readout, since the client filters that chat. OFF by default; switch it on only while a shard is being tuned, never on a busy live shard. Use /modifybool zc_killxp_diag <true/false>.");
        public static ConfigProperty<bool> zc_proc_diag { get; private set; } = new(false, "if TRUE, every Zone Control Cast-on-Strike proc (arc and ring) writes a [ZCPROC] line with its damage terms to the server log. Bring-up diagnostic from 2026-08-27; OFF by default since 2026-09-04. Use /modifybool zc_proc_diag <true/false>.");
        public static ConfigProperty<bool> npc_hairstyle_fullrange { get; private set; } = new(false, "if TRUE, allows generated creatures to use full range of hairstyles. Retail only allowed first nine (0-8) out of 51");
        public static ConfigProperty<bool> offline_xp_passup_limit { get; private set; } = new(true, "if FALSE, allows unlimited xp to passup to offline characters in allegiances");
        public static ConfigProperty<bool> olthoi_play_disabled { get; private set; } = new(false, "if false, allows players to create and play as olthoi characters");
        public static ConfigProperty<bool> encounter_spawn_base_variation_only { get; private set; } = new(false, "if TRUE, world encounter table spawns are skipped only on Prestige landblock variations (PrestigeManager.IsPrestigeVariation: variation > 1000). The base landblock (NULL; 0 is always base) and every layer from 1 to 1000 still run encounters. FALSE = same encounter rows for all variations (stock ACE).");
        public static ConfigProperty<bool> encounter_spawn_base_layer_only { get; private set; } = new(true, "if TRUE, world encounter table spawns (outdoor random generators from the encounter DB) run only on the base landblock: VariationId NULL (0 is always base and is converted to NULL on load). Skips every explicit layer (any non-NULL variation). FALSE = stock ACE (encounters on every variation unless encounter_spawn_base_variation_only blocks prestige).");
        public static ConfigProperty<bool> nearby_health_updates { get; private set; } = new(true, "Nearby health updates: a player who switches them on with /nearbyhealth also receives the health of the creatures around them (never of players), not only of the one they have selected. FALSE = off for everyone, whatever a player has switched on.");
        public static ConfigProperty<long> nearby_health_min_ms { get; private set; } = new(400, "Nearby health updates: the shortest time, in milliseconds, between two health readings of one creature sent to the players who opted in (50 to 10000). A death is always sent at once.");
        public static ConfigProperty<long> nearby_health_max_creatures { get; private set; } = new(20, "Nearby health updates: how many creatures one player is told about - the nearest this many attackable creatures in view, chosen again once a second. 0 = no limit.");
        public static ConfigProperty<long> clone_zone_variation { get; private set; } = new(0, "The landblock variation that holds the reduced-reward copies of Thaelaryn Island and the Valley of Death (CloneZones). 0 = off: no clone zones exist and nothing below applies. On that variation, inside those two landblock lists: kill luminance and the listed corpse drops are multiplied by the area's reward multiplier, and the UCM check does not run.");
        public static ConfigProperty<double> clone_zone_thaelaryn_reward_mult { get; private set; } = new(1.0, "Reward multiplier on the Thaelaryn Island clone zone (see clone_zone_variation): kill luminance is multiplied by it, and each create-list drop of an item in clone_zone_reduced_drops is kept with this chance. 1.0 = same as the original; 0.25 = a quarter. Above 1.0 raises luminance only - drops are never raised.");
        public static ConfigProperty<double> clone_zone_vod_reward_mult { get; private set; } = new(1.0, "Reward multiplier on the Valley of Death clone zone (see clone_zone_variation and clone_zone_thaelaryn_reward_mult).");
        public static ConfigProperty<double> deeds_breath_chance { get; private set; } = new(0.20, "QB Deeds tier 12: the chance (0 to 1) that one of the player's attacks on a monster casts Breath of Renewal on them. One roll per swing, shot or harmful cast - extra strikes, cleave targets and projectiles never add rolls. 0 = off.");
        public static ConfigProperty<double> deeds_breath_heal_mult { get; private set; } = new(0.6, "QB Deeds tier 12: multiplier on Breath of Renewal's own 500-750 heal when the Deeds proc casts it (0.6 = 300-450). Healing ratings still apply after it. The Paragon armor gem's Breath of Renewal is not affected. 1.0 = the spell's full heal.");
        public static ConfigProperty<double> deeds_breath_life_aug_mult { get; private set; } = new(0.02, "QB Deeds tier 12: the share of the player's life augs (Luminance life augs + Triune Weave) added to a Deeds Breath of Renewal heal. 0.02 = 3,000 augs add 60. Every other heal still adds the full count. 1.0 = the full count.");
        public static ConfigProperty<double> deeds_damage_step { get; private set; } = new(0.02, "QB Deeds damage steps: the damage added at EACH of tiers 3, 6, 9, 12 and 15 (0.02 = +2 pct per step, x1.10 at 15k QB). Every attack style against monsters, its own multiplier on top of everything else. 0 = off. Live: /modifydouble deeds_damage_step 0.03");
        public static ConfigProperty<double> deeds_cheatdeath_immunity { get; private set; } = new(5.0, "QB Deeds tier 13 Cheat Death: seconds of immunity to all damage after a monster's killing blow leaves the player at 1 HP. Must stay BELOW deeds_cheatdeath_cooldown or the Deeds save is off. (A save from Cheat Death BOOTS uses the zone's cheatdeath_immunity instead.)");
        public static ConfigProperty<double> deeds_cheatdeath_cooldown { get; private set; } = new(600.0, "QB Deeds tier 13 Cheat Death: seconds before it can save the player again, counted from the save. The timer is shared with Cheat Death boots. At or below deeds_cheatdeath_immunity = the Deeds save is OFF (0 = the live off switch). (A save from the boots uses the zone's cheatdeath_cooldown instead.)");
        public static ConfigProperty<double> deeds_crit_base_mult { get; private set; } = new(1.0, "QB Deeds tier 14: how much of the attack's BASE crit chance is added again against monsters. 1.0 = the base once more (10 pct -> 20 pct, Biting Strike 25 -> 35); 0.5 = 10 pct -> 15 pct; 0 = off.");
        public static ConfigProperty<double> deeds_loot_luck_chance { get; private set; } = new(1.0, "QB Deeds tier 15: the chance (0 to 1) that a kill's loot is rolled with luck (every quality / grade roll of that kill rolled twice, the better kept). One roll per kill. 1.0 = every kill; 0 = off.");
        public static ConfigProperty<double> deeds_rebuff_lockout { get; private set; } = new(120.0, "QB Deeds tier 10: seconds /rebuff and the Deedkeeper's Writ are refused after a monster, trap or other player dispels one of the player's buffs. 0 = no lockout.");
        public static ConfigProperty<long> deeds_max_tier { get; private set; } = new(15, "QB Deeds: the highest tier ANY player gets, whatever their QB (0 to 15). 15 = no cap; 10 = everyone at 10k QB or more is treated as 10k; 0 = Deeds off server-wide. Online players move to the new cap within a few seconds (heartbeat), buffs included.");
        public static ConfigProperty<string> clone_zone_reduced_drops { get; private set; } = new("30010112,300101186,3110182,3110334,19853080,3110246,3110247,3110248", "Comma-separated wcids whose create-list drops are cut in a clone zone by the area's reward multiplier (see clone_zone_variation): the drops rolled from a creature's create list at death, and the create-list items it carries or wields. Loot generated from treasure tables is not affected. Default: Thaelaryn Core, Necrolytic Extract (Thaelaryn Island); Valley Monougat, Trophy, Bewitching Bauble and the three Fallen Trophies (Valley of Death). One list for both areas. Empty = no drop is cut.");
        public static ConfigProperty<bool> override_encounter_spawn_rates { get; private set; } = new(false, "if enabled, landblock encounter spawns are overidden by double properties below.");
        public static ConfigProperty<bool> permit_corpse_all { get; private set; } = new(false, "If TRUE, /permit grants permittees access to all corpses of the permitter. Defaults to FALSE as per retail, where /permit only grants access to 1 locked corpse");
        public static ConfigProperty<bool> persist_movement { get; private set; } = new(false, "If TRUE, persists autonomous movements such as turns and sidesteps through non-autonomous server actions. Retail didn't appear to do this, but some players may prefer this.");
        public static ConfigProperty<bool> pet_stow_replace { get; private set; } = new(false, "pet stowing for different pet devices becomes a stow and replace. defaults to retail value of false");

        // Combat pet / bond / capture (custom): referenced by CombatPet, PetDevice, Creature_Death, etc.
        public static ConfigProperty<bool> pet_bond_enabled { get; private set; } = new(false, "If TRUE, pet bond XP and bond scaling features are enabled.");
        public static ConfigProperty<bool> pet_bond_tier_scaling_enabled { get; private set; } = new(false, "If TRUE, combat pet damage on Zone Control monsters above tier 11 is raised toward its tier 11 level in step with the pet's bond: multiplier = gap ^ min(1, bond / bond needed for the tier). Needs pet_bond_enabled. Read on every hit, no resummon needed. Use /modifybool.");
        public static ConfigProperty<bool> pet_apply_capture_source_damage_type{ get; private set; } = new(true, "If TRUE, combat pets may use captured source damage type metadata.");
        public static ConfigProperty<bool> pet_combat_unlimited_lifespan { get; private set; } = new(false, "If TRUE, combat pets ignore summoned lifespan decay.");
        public static ConfigProperty<bool> pet_combat_summon_aug_spell_mitigation_enabled { get; private set; } = new(false, "If TRUE, reduce spell damage to combat pets from augmentation scaling.");
        public static ConfigProperty<bool> pet_combat_summon_aug_spell_mitigation_players_only { get; private set; } = new(true, "If TRUE, aug mitigation applies only when spell source is a player.");
        public static ConfigProperty<bool> pet_combat_summon_aug_physical_mitigation_enabled { get; private set; } = new(false, "If TRUE, reduce melee/missile (DamageEvent) damage to combat pets from summon aug mitigation.");
        public static ConfigProperty<bool> pet_combat_summon_aug_physical_mitigation_players_only { get; private set; } = new(true, "If TRUE, physical mitigation applies only when the attacker is a player.");
        /// <summary>When TRUE, Overpower resist (method B) uses max(pet EMD/MissileD, owner EMD/MissileD × fraction) so high-level owners help pets vs Overpower mobs. Default FALSE preserves stock behavior.</summary>
        public static ConfigProperty<bool> pet_combat_overpower_resist_use_owner_effective_defense { get; private set; } = new(false, "If TRUE, CombatPet Overpower resist uses the higher of pet or (owner effective melee/missile defense × pet_combat_overpower_resist_owner_defense_fraction). Stock=FALSE.");
        public static ConfigProperty<double> pet_combat_overpower_resist_owner_defense_fraction { get; private set; } = new(0.5, "Scales owner GetEffectiveDefenseSkill when pet_combat_overpower_resist_use_owner_effective_defense is TRUE (0–1, clamped server-side). Try 0.45–0.65.");
        public static ConfigProperty<double> pet_combat_rating_mult_damage { get; private set; } = new(1.0, "Multiplier applied to combat pet DamageRating at summon (after GearDamage + bond additions). 1.0 = unchanged. Use /modifydouble.");
        public static ConfigProperty<double> pet_combat_rating_mult_damage_resist { get; private set; } = new(1.0, "Multiplier applied to combat pet DamageResistRating at summon (after GearDamageResist + bond additions). 1.0 = unchanged. Use /modifydouble.");
        public static ConfigProperty<double> pet_combat_rating_mult_crit_damage { get; private set; } = new(1.0, "Multiplier applied to combat pet CritDamageRating at summon (after GearCritDamage + bond additions). 1.0 = unchanged. Use /modifydouble.");
        public static ConfigProperty<double> pet_combat_rating_mult_crit_damage_resist { get; private set; } = new(1.0, "Multiplier applied to combat pet CritDamageResistRating at summon (after GearCritDamageResist + bond additions). 1.0 = unchanged. Use /modifydouble.");
        public static ConfigProperty<double> pet_combat_rating_mult_crit { get; private set; } = new(1.0, "Multiplier applied to combat pet CritRating at summon (after GearCrit). 1.0 = unchanged. Use /modifydouble.");
        public static ConfigProperty<double> pet_combat_rating_mult_crit_resist { get; private set; } = new(1.0, "Multiplier applied to combat pet CritResistRating at summon (after GearCritResist). 1.0 = unchanged. Use /modifydouble.");
        /// <summary>Additional global multiplier applied to melee/missile damage taken by combat pets after the normal DamageEvent armor/resist pipeline (and after aug/bond mitigation). 1.0 = unchanged.</summary>
        public static ConfigProperty<double> pet_combat_physical_damage_taken_multiplier { get; private set; } = new(1.0, "Multiplier applied to combat pet melee/missile damage taken after aug/bond mitigation. 1.0 = unchanged. Use /modifydouble pet_combat_physical_damage_taken_multiplier.");
        /// <summary>Additional multiplier applied only to critical-hit damage taken by combat pets (physical DamageEvent path). 1.0 = unchanged.</summary>
        public static ConfigProperty<double> pet_combat_crit_damage_taken_multiplier { get; private set; } = new(1.0, "Multiplier applied to combat pet physical critical hit damage taken. 1.0 = unchanged. Use /modifydouble pet_combat_crit_damage_taken_multiplier.");
        /// <summary>Multiplier applied to the final melee/missile damage a combat pet deals to a Zone Control monster at variation 11 or higher (DamageEvent). Stacks with pet_combat_rating_mult_damage. 1.0 = unchanged.</summary>
        public static ConfigProperty<double> pet_bond_tier_scaling_bond_first_tier { get; private set; } = new(1000.0, "Bond scaling by tier: bond needed to close the whole tier gap at the first scaled tier (pet_bond_tier_scaling_first_tier, default 12). Read on every hit. Use /modifydouble.");
        public static ConfigProperty<double> pet_bond_tier_scaling_bond_per_tier { get; private set; } = new(34.6, "Bond scaling by tier: extra bond needed for each tier above the first scaled tier (1000 + 34.6 x 13 = 1450 at tier 25). Read on every hit. Use /modifydouble.");
        public static ConfigProperty<double> pet_bond_tier_scaling_max_gap { get; private set; } = new(100.0, "Bond scaling by tier: upper limit on the tier gap a pet can close (the multiplier never exceeds this; 1 or less turns the bonus off). Safety limit against a mis-set zone stat. Melee and missile hits only. Read on every hit. Use /modifydouble.");
        public static ConfigProperty<double> pet_combat_endgame_damage_dealt_multiplier{ get; private set; } = new(1.0, "Multiplier applied to combat pet melee/missile damage dealt to Zone Control monsters at variation 11+. Read on every hit, no resummon needed. 1.0 = unchanged. Use /modifydouble pet_combat_endgame_damage_dealt_multiplier.");
        /// <summary>When TRUE, combat pet resistance mod in DamageEvent may borrow the owner's <see cref="Player.GetResistanceMod"/> pipeline (life prots/vulns/natural resists) for physical/elemental/nether damage types.</summary>
        public static ConfigProperty<bool> pet_combat_resistance_use_owner_pipeline { get; private set; } = new(false, "If TRUE, CombatPet resistance uses owner Player.GetResistanceMod blended by pet_combat_resistance_owner_blend (0..1) for Slash/Pierce/Bludgeon/Fire/Cold/Acid/Electric/Nether. Default FALSE.");
        public static ConfigProperty<double> pet_combat_resistance_owner_blend { get; private set; } = new(1.0, "Blend fraction (0..1) for owner resistance when pet_combat_resistance_use_owner_pipeline is TRUE. 0=ignore owner (1.0). 1=full owner resistance. Implemented as pow(ownerResistMod, blend) for smooth scaling.");
        public static ConfigProperty<bool> pet_combat_resistance_owner_blend_scale_with_bond { get; private set; } = new(false, "If TRUE, scales pet_combat_resistance_owner_blend by bond level using a diminishing-returns curve (requires pet_bond_enabled).");
        public static ConfigProperty<double> pet_combat_resistance_owner_blend_bond_scale { get; private set; } = new(250.0, "Bond scale for scaling owner-blend: towardCap = 1-exp(-bond/scale). Higher = slower ramp.");
        public static ConfigProperty<bool> pet_combat_damage_debug_chat { get; private set; } = new(false, "If TRUE, sends combat pet outgoing hit and evade lines to owner chat (System). /modifybool pet_combat_damage_debug_chat true");
        /// <summary>One-line server log per melee/missile hit when the attacker is a <see cref="CombatPet"/> (base roll, pre-mitigation, final). Default FALSE. /modifybool pet_combat_outgoing_damage_event_debug_log.</summary>
        public static ConfigProperty<bool> pet_combat_outgoing_damage_event_debug_log { get; private set; } = new(false, "If TRUE, logs a compact DamageEvent line for each combat pet outgoing physical hit (server log). /modifybool pet_combat_outgoing_damage_event_debug_log.");
        /// <summary>Verbose melee/missile <see cref="ACE.Server.Entity.DamageEvent"/> lines in server log for Player or CombatPet defenders (see also damage_event_debug_only_nonplayer_attackers).</summary>
        public static ConfigProperty<bool> damage_event_debug_server_log { get; private set; } = new(false, "If TRUE, logs extensive melee/missile DamageEvent detail to the server log when the defender is a Player or CombatPet (incoming damage only). For pet→mob outgoing hits use pet_combat_outgoing_damage_event_debug_log. /modifybool damage_event_debug_server_log.");
        public static ConfigProperty<bool> damage_event_debug_only_nonplayer_attackers { get; private set; } = new(true, "If TRUE, damage_event_debug_server_log only runs when the attacker is not a Player (mob→player vs mob→pet). Set FALSE to log player attackers (PvP).");
        /// <summary>Verbose melee/missile <see cref="ACE.Server.Entity.DamageEvent"/> lines in server log for PLAYER attackers hitting non-player creatures — the outgoing case the defender-side logger excludes. Weapon-scaling tuning aid. Default FALSE.</summary>
        public static ConfigProperty<bool> damage_event_debug_player_vs_mob { get; private set; } = new(false, "If TRUE, logs extensive melee/missile DamageEvent detail to the server log when a Player attacks a non-player creature (outgoing damage; weapon tuning aid). /modifybool damage_event_debug_player_vs_mob.");
        /// <summary>Cap on PLAYER physical crit damage as a multiple of a max normal hit (all flats included). Bows' multiplied damage slice made their crits land ~7x a normal hit (owner 2026-08-01: tone down). 0 = uncapped. Mob crits are governed by the zone crit system instead.</summary>
        // player_crit_damage_cap DELETED 2026-08-29 (owner; it was our own 2026-08-01 addition, not
        // upstream ACE): the unified crit model makes the Crushing Blow band the ratio's bound by
        // construction, so the clamp had no read sites left. Any stored config row is an ignored
        // orphan.
        public static ConfigProperty<bool> pet_combat_recall_block_debug { get; private set; } = new(false, "If TRUE, logs recall-block diagnostics (server log only).");
        public static ConfigProperty<bool> pet_combat_recall_block_device_cooldown_visual { get; private set; } = new(false, "Legacy/no-op for refresh logic: damage-triggered essence cooldown uses pet_combat_essence_damage_cooldown_ring_seconds whenever that value is > 0. Kept for config compatibility.");
        public static ConfigProperty<bool> pet_melee_motion_dps_normalize { get; private set; } = new(false, "If TRUE, scales combat pet melee damage to normalize DPS vs motion table changes.");
        public static ConfigProperty<bool> pet_combat_follow_owner_when_idle { get; private set; } = new(true, "If TRUE, idle combat pets follow owner using Pet.Tick / leash behavior.");
        /// <summary>If TRUE, prints combat-pet AI targeting/leash lines to stdout (not per-tick movement). /modifybool pet_combat_debug_follow_ai_console.</summary>
        public static ConfigProperty<bool> pet_combat_debug_follow_ai_console { get; private set; } = new(false, "If TRUE, combat pet AI trace to stdout for target acquire/drop, leash/recall, and attack actions only (movement/follow ticks omitted). Default FALSE.");
        /// <summary>If TRUE, logs server physics pet↔player collision checks to stdout (throttled). Use to see if blockage is server vs client Ethereal. /modifybool pet_player_collision_debug_console.</summary>
        public static ConfigProperty<bool> pet_player_collision_debug_console { get; private set; } = new(false, "If TRUE, throttled stdout lines for pet vs player FindObjCollisions / report_object_collision (server physics only).");
        /// <summary>If TRUE, server physics blocks pet movement vs doors, monsters, and non-player objects while Ethereal allows client player walk-through. /modifybool pet_block_nonplayer_collision.</summary>
        public static ConfigProperty<bool> pet_block_nonplayer_collision { get; private set; } = new(true, "If TRUE, server physics blocks pet movement vs doors, monsters, and non-player objects while Ethereal allows client player walk-through. /modifybool pet_block_nonplayer_collision false");
        public static ConfigProperty<bool> pet_self_boost_overflow_to_combat_pet { get; private set; } = new(false, "If TRUE, beneficial self-cast overflow healing may apply to active combat pet.");
        public static ConfigProperty<bool> pet_summon_cooldown_on_pet_death_only { get; private set; } = new(false, "If TRUE, applies essence cooldown on combat pet death only (not every dismiss).");
        public static ConfigProperty<bool> pet_combat_summon_skips_shared_cooldown { get; private set; } = new(false, "If TRUE, a successful combat pet summon does not start the essence SharedCooldown; use pet_combat_essence_damage_cooldown_ring_seconds for combat pings and death (or pet_summon_cooldown_on_pet_death_only) for full essence duration.");
        public static ConfigProperty<bool> pet_device_pyreal_auto_refill_enabled { get; private set; } = new(false, "If TRUE, players with PetDevicePyrealAutoRefillEnrolled may pay pyreals to refill empty summoning essence charges when summoning.");
        public static ConfigProperty<bool> pet_charm_universal_summoning_mastery_enabled { get; private set; } = new(true, "If TRUE, players with Universal Summoning Mastery charm active may use pet devices of any SummoningMastery (Primalist / Necromancer / Naturalist). Toggle: /modifybool pet_charm_universal_summoning_mastery_enabled false");

        // Universal Quiver charm (WCID 78780032, Player_UniversalQuiver.cs): bow / crossbow / atlatl swaps without ammo swaps.
        public static ConfigProperty<bool> universal_quiver_enabled { get; private set; } = new(true, "If TRUE, a player with the Universal Quiver charm active fires the matching prismatic ammo (universal_quiver_projectiles) from any bow, crossbow or atlatl while the ammo slot is EMPTY. Ammo in the slot is always used first. Toggle: /modifybool universal_quiver_enabled false");
        public static ConfigProperty<double> universal_quiver_look_size { get; private set; } = new(1.5, "Quiver looks (Quiver Pattern on the Universal Quiver Charm or a launcher): the creature model a shot takes is scaled to about this many meters across. Applies to every look at once, including ones already applied. Toggle: /modifydouble universal_quiver_look_size 1.5");
        public static ConfigProperty<string> universal_quiver_look_size_overrides { get; private set; } = new("", "Quiver looks: per-creature size factors for models that come out too big or too small, as creatureWcid:factor pairs (e.g. 1234:1.5,5678:0.7). Multiplies universal_quiver_look_size; applies at once. Edit: /modifystring universal_quiver_look_size_overrides 1234:1.5");
        public static ConfigProperty<string> universal_quiver_projectiles { get; private set; } = new("1:4395100,2:4395101,4:4395102", "Universal Quiver: the projectile weenie fired for each launcher AmmoType, as ammoType:wcid pairs. Default: Infinite Deadly Prismatic Arrow / Quarrel / Atlatl Dart, so damage matches the purchasable set exactly.");

        // Room Assign (RoomAssignManager): holds live in memory only - a server restart clears them. Negative counts as 0.
        public static ConfigProperty<bool> room_assign_test_tools { get; private set; } = new(false, "Dungeon TEST tools (/zonecontrol dungeon fill, clear, admin, markers, doors show): fake players that make rooms count as taken, admins counting as players, landing markers, a door preview. They change real hand-out decisions or spawn objects, so they are OFF unless this is true. Change live: /modifybool room_assign_test_tools true");
        public static ConfigProperty<long> room_assign_logout_hold_minutes { get; private set; } = new(15, "Room Assign: minutes a one-player room stays held for the ACCOUNT of a character who logged out inside it (nobody else is sent there meanwhile). 0 = no logout holds, max 10080. Change live: /modifylong room_assign_logout_hold_minutes <minutes>");
        public static ConfigProperty<long> room_assign_leave_hold_seconds { get; private set; } = new(120, "Room Assign: seconds a one-player room stays held for the ACCOUNT of a player who teleported out of it (recall, portal, death), so they return to the same room. 120 s (owner 2026-09-23): long enough to nip out of the dungeon for a fast trade and come back to the same chamber. 0 = no leave holds, max 86400. Change live: /modifylong room_assign_leave_hold_seconds <seconds>");
        public static ConfigProperty<long> room_assign_switch_lockout_seconds { get; private set; } = new(60, "Room Assign: seconds after a character leaves a Vaulted Dungeon it had a chamber in (recall, portal, death, or logging out inside it - from the chamber or anywhere else in that dungeon) before any character of the same ACCOUNT can get a chamber in a DIFFERENT dungeon; standing in a dungeon you had a chamber in blocks entering another one outright. Going back into the same dungeon is never blocked. Stops hopping between two dungeons to clear two spawns (owner 2026-09-26: 60 s - spawns are always 20 s or more apart). 0 = off, max 86400. Change live: /modifylong room_assign_switch_lockout_seconds <seconds>");
        public static ConfigProperty<long> room_assign_logout_hold_renewals { get; private set; } = new(1, "Room Assign: extra logout holds an ACCOUNT may take after the first, in a dungeon before it must be handed a room there that is new to it (relogging into its own room does not refill them; ending the visit - logging out outside every room - does). Stops relogging to keep a room forever; 1 still covers crashing twice. 0-100. Change live: /modifylong room_assign_logout_hold_renewals <count>");
        public static ConfigProperty<long> pet_bond_level_cap { get; private set; } = new(1000, "Maximum pet bond level. Set to 0 (or negative) for unlimited.");
        public static ConfigProperty<double> pet_summon_lifespan_seconds_per_aug { get; private set; } = new(0.0, "Additive seconds per luminance Summon aug on pet summon (stacked with duration term when both > 0). Set 0 if only spell-duration scaling is desired.");
        public static ConfigProperty<bool> pet_combat_lifespan_duration_aug_ignore_summon_cap { get; private set; } = new(false, "If TRUE, duration-based lifespan bonus uses full luminance Spell Duration aug count × pet_combat_lifespan_seconds_per_duration_aug. If FALSE (default), uses min(Summon, Duration) counts so duration cannot exceed summon investment.");
        public static ConfigProperty<double> pet_combat_lifespan_seconds_per_duration_aug { get; private set; } = new(0.0, "Seconds added per effective spell-duration luminance aug (full count if pet_combat_lifespan_duration_aug_ignore_summon_cap; else min(Summon, Duration)). Additive with pet_summon_lifespan_seconds_per_aug.");
        public static ConfigProperty<long> pet_combat_recall_block_after_damage_seconds { get; private set; } = new(0, "Seconds after combat pet damage during which essence stow/recall is blocked and catch-up follow is delayed while still engaged nearby; owner-recall distance still drops target if owner kites away (0 = off).");
        public static ConfigProperty<long> pet_combat_essence_damage_cooldown_ring_seconds { get; private set; } = new(5, "Summoning essence cooldown ring duration (seconds) after combat pet deals or takes damage. Separate from pet_combat_recall_block_after_damage_seconds. 0 = no damage-triggered ring.");
        public static ConfigProperty<long> pet_combat_summon_initial_shared_cooldown_seconds { get; private set; } = new(0, "If > 0, overrides the summoning essence SharedCooldown duration (seconds) on successful combat pet summon only; does not affect death cooldown or damage-triggered ring refresh.");
        public static ConfigProperty<long> pet_bond_xp_min_award { get; private set; } = new(1, "Minimum bond XP awarded per qualifying kill.");

        public static ConfigProperty<double> pet_combat_summon_aug_benefit_multiplier { get; private set; } = new(1.0, "Scales combat pet summon-aug bonuses (+all attributes / +all skills per luminance Summon aug). 1.0 = current behavior (+1 per aug). Clamped server-side to 0–10. Use /modifydouble.");
        public static ConfigProperty<double> pet_combat_summon_aug_spell_mitigation_max { get; private set; } = new(0.5, "Upper cap on aug spell mitigation fraction for combat pets.");
        public static ConfigProperty<double> pet_combat_summon_aug_spell_mitigation_scale { get; private set; } = new(1.0, "Scales aug spell mitigation applied to combat pets.");
        public static ConfigProperty<double> pet_combat_summon_aug_physical_mitigation_max { get; private set; } = new(0.5, "Upper cap on aug physical (melee/missile) mitigation fraction for combat pets.");
        public static ConfigProperty<double> pet_combat_summon_aug_physical_mitigation_scale { get; private set; } = new(1.0, "Scales aug physical mitigation applied to combat pets.");

        /// <summary>
        /// Synthetic effective AL added in Creature_BodyPart for combat pets (armor pipeline), from owner item augs at summon.
        /// Does not change attack/defense/damage item-aug bonuses — those still use GetItemAugPercentageRating only.
        /// </summary>
        public static ConfigProperty<double> pet_combat_item_aug_synthetic_armor_multiplier { get; private set; } = new(1.0, "Multiplies the legacy item-aug armor term (200 + 200×rating) before linear add. 1.0 = stock behavior for that term.");
        public static ConfigProperty<double> pet_combat_item_aug_synthetic_armor_per_effective_aug { get; private set; } = new(0.0, "Adds this much effective AL per effective item aug (min with summon augs). 0 = off. Use for linear parity with high item-aug players without buffing pet offense.");
        public static ConfigProperty<long> pet_combat_item_aug_synthetic_armor_max { get; private set; } = new(0, "Caps total synthetic item-aug armor after multiplier + linear (0 = no cap).");

        // Additional combat pet mitigation from bond level (applies to melee/missile via DamageEvent).
        public static ConfigProperty<bool> pet_bond_physical_mitigation_enabled { get; private set; } = new(false, "If TRUE, reduce melee/missile (DamageEvent) damage to combat pets from bond level (PetBondLevel).");
        public static ConfigProperty<double> pet_bond_physical_mitigation_max { get; private set; } = new(0.6, "Upper cap on bond physical (melee/missile) mitigation fraction for combat pets.");
        public static ConfigProperty<double> pet_bond_physical_mitigation_scale { get; private set; } = new(200.0, "Scales bond physical mitigation applied to combat pets (higher = slower approach to cap).");
        public static ConfigProperty<double> pet_bond_xp_multiplier { get; private set; } = new(1.0, "Multiplier for bond XP from creature kills.");
        public static ConfigProperty<double> pet_bond_cdr_cap { get; private set; } = new(0.0, "Bond level bonus cap for cooldown reduction (interpreted by PetDevice).");
        public static ConfigProperty<double> pet_bond_cd_cap { get; private set; } = new(0.0, "Bond level bonus cap for cooldown (seconds or fraction per design).");
        public static ConfigProperty<double> pet_bond_vitality_per_level { get; private set; } = new(0.0, "Vitality scaling per bond level.");

        // Pet potency / essence residue / bond strain (custom)
        public static ConfigProperty<bool> pet_potency_enabled { get; private set; } = new(false, "If TRUE, enables potency spend, body-part scaling, residue drops, and bond strain hooks.");
        public static ConfigProperty<bool> pet_residue_drops_enabled { get; private set; } = new(true, "If TRUE, combat pets can award Essence Residue on kills (requires pet_potency_enabled).");
        public static ConfigProperty<bool> pet_residue_salvage_enabled { get; private set; } = new(true, "If TRUE, spare captured essences can be salvaged for residue (requires pet_potency_enabled).");
        public static ConfigProperty<bool> pet_bred_essence_salvage_enabled { get; private set; } = new(true, "If TRUE, the Essence Resonator also salvages BRED pet essences, so an owner can bin a pet they are finished with. Pays pet_bred_essence_salvage_yield whatever the pet's quality (requires pet_residue_salvage_enabled).");
        public static ConfigProperty<long> pet_bred_essence_salvage_yield { get; private set; } = new(1, "Flat Savage Echo paid for salvaging a bred pet essence, whatever its quality. Kept a token because a herd of females breeds babies indefinitely: 5 would let a 20-female herd make ~600 echo a day without hunting. 0 = the essence is taken and nothing is paid. Capped at 10,000 per salvage (one stack).");
        public static ConfigProperty<bool> pet_strain_enabled { get; private set; } = new(false, "If TRUE, player damage rating is reduced while a combat pet is summoned based on active potency.");
        public static ConfigProperty<double> pet_potency_damage_per_level { get; private set; } = new(0.02, "Fraction of body-part DVal added per active potency level (0.02 = +2%/level). Resummon pet after change.");
        public static ConfigProperty<long> pet_bond_tier_scaling_first_tier { get; private set; } = new(12, "Bond scaling by tier: the first zone tier it applies to (12 or higher; tier 11 is the reference and is never scaled). Read on every hit. Use /modifylong.");
        public static ConfigProperty<long> pet_potency_active_cap{ get; private set; } = new(0, "Hard cap on active potency (0 = unlimited). Resummon pet after change.");
        public static ConfigProperty<long> pet_potency_bond_divisor { get; private set; } = new(2, "Active potency cap from bond = ceil(bond / divisor). Resummon pet after change.");
        public static ConfigProperty<long> pet_potency_bond_offense_min_active { get; private set; } = new(1, "When stored > 0 and bond >= 1, bond offense cap is at least this. Resummon after change.");
        public static ConfigProperty<bool> pet_potency_scale_dvar { get; private set; } = new(false, "If TRUE, also multiply body-part DVar by potency mult. Resummon after change.");
        public static ConfigProperty<long> pet_potency_cost_base { get; private set; } = new(20, "Residue cost for stored L -> L+1 = cost_base * (L+1)^exponent.");
        public static ConfigProperty<double> pet_potency_cost_exponent { get; private set; } = new(1.0, "Exponent for per-level residue cost.");
        public static ConfigProperty<long> pet_potency_max_stored { get; private set; } = new(0, "Cap stored potency (0 = unlimited).");
        public static ConfigProperty<double> pet_residue_drop_t9 { get; private set; } = new(0.8, "Expected Savage Echo on successful T9-tier drop (fractional OK; probabilistically rounded to whole echoes). /modifydouble");
        public static ConfigProperty<double> pet_residue_drop_t10 { get; private set; } = new(1.5, "Expected Savage Echo on successful T10-tier drop (fractional OK). /modifydouble");
        public static ConfigProperty<double> pet_residue_drop_default { get; private set; } = new(0.3, "Expected Savage Echo when tier unknown / below T9 (fractional OK). /modifydouble");
        public static ConfigProperty<double> pet_residue_drop_chance_mult { get; private set; } = new(1.0, "Multiplies pet damage share before residue drop RNG.");
        public static ConfigProperty<double> pet_residue_drop_min_pet_share { get; private set; } = new(0.0, "Skip residue drop if pet share below this.");
        public static ConfigProperty<double> pet_residue_drop_max_pet_share { get; private set; } = new(1.0, "Cap pet share used for drop chance.");
        public static ConfigProperty<double> pet_residue_shiny_mult { get; private set; } = new(5.0, "Multiplies residue drop amount for shiny creatures.");
        public static ConfigProperty<double> pet_residue_global_mult { get; private set; } = new(1.0, "Multiplies final residue drop amount.");
        public static ConfigProperty<bool> pet_residue_require_bond_attuned { get; private set; } = new(true, "Only award kill drops for bond-attuned combat essences.");
        public static ConfigProperty<long> pet_residue_salvage_base { get; private set; } = new(5, "Flat Savage Echo yield per salvage (Siphoned and Hollow give this amount; shiny multiplier still applies on top). The final yield is capped at 10,000 per salvage (one stack).");
        public static ConfigProperty<double> pet_residue_salvage_per_creature_level { get; private set; } = new(0.0, "Legacy: per-level scaling added to salvage base. 0 = disabled (flat yield).");
        public static ConfigProperty<double> pet_residue_salvage_mult { get; private set; } = new(1.0, "Legacy: global salvage yield multiplier. 1.0 = no reduction.");
        public static ConfigProperty<double> pet_residue_hollow_mult { get; private set; } = new(0.75, "Hollow essence salvage multiplier vs Siphoned. 1.0 = same yield.");
        public static ConfigProperty<double> pet_residue_salvage_shiny_mult { get; private set; } = new(5.0, "Shiny essence salvage multiplier (applied on top of base or creature override).");

        // Pet breeding (custom)
        public static ConfigProperty<bool> pet_breeding_enabled { get; private set; } = new(true, "If TRUE, enables pet breeding by using one combat pet device on another in the Seedy Motel.");
        public static ConfigProperty<double> pet_breeding_cooldown_hours { get; private set; } = new(4.0, "Recovery cooldown in hours before a female combat pet device can be bred again. The baby is delivered at the breed itself, so this is rest, not gestation.");
        public static ConfigProperty<long> pet_breeding_min_bond { get; private set; } = new(100, "Minimum bond level required on parent devices to breed. Bond only grows while pet_bond_enabled is TRUE; a device with no bond counts as 1.");
        public static ConfigProperty<long> pet_breeding_min_parent_level { get; private set; } = new(100, "Minimum tier of parent combat pet devices required to breed (tiers 50, 80, 100, 125, 150, 180, 200, 250, 300).");
        public static ConfigProperty<long> pet_breeding_allowed_landblock { get; private set; } = new(0x0106L, "Where breeding is allowed. A 16-bit landblock (0x0106 = Ruggan's Annex, the Seedy Motel) matches the whole landblock; a full 32-bit cell (0x01060186) matches only that exact cell. 0 = allowed anywhere.");
        public static ConfigProperty<long> pet_breeding_allowed_variant { get; private set; } = new(2, "Landblock variation ID where breeding is allowed (2 = Ruggan's Annex; the base layer of 0x0106 is a retail dungeon). -1 = ignore variation.");
        public static ConfigProperty<bool> pet_breeding_force_mutation { get; private set; } = new(false, "If TRUE, forces a mutation and color mutation to occur on every breed roll.");
        public static ConfigProperty<double> pet_breeding_base_mutation_chance { get; private set; } = new(0.05, "Flat mutation chance for stat lines per breed (0.05 = 5%). With decay at 0 this is constant regardless of accumulated mutations.");
        public static ConfigProperty<double> pet_breeding_potency_mutation_chance { get; private set; } = new(0.03, "Independent chance for a rare Potency mutation to occur (0.03 = 3.0%).");
        public static ConfigProperty<double> pet_breeding_mutation_decay_rate { get; private set; } = new(0.0, "Decay factor per inherited mutation. 0 = flat chance (no diminishing returns; fits an uncapped server). Raise for catch-up-style diminishing returns.");
        public static ConfigProperty<bool> pet_breeding_bypass_male_charges { get; private set; } = new(false, "TEST ONLY: if TRUE, male breeding charges are neither checked nor consumed.");
        public static ConfigProperty<bool> pet_breeding_bypass_female_cooldown { get; private set; } = new(false, "TEST ONLY: if TRUE, the female recovery cooldown is neither checked nor written.");
        public static ConfigProperty<bool> pet_breeding_dismiss_after_breed { get; private set; } = new(true, "If TRUE, both parents' summoned pets are dismissed after a successful breed, so re-breeding requires a re-summon (and its use cooldown).");
        public static ConfigProperty<double> pet_breeding_mutation_min_floor { get; private set; } = new(0.02, "Absolute minimum mutation chance floor (0.02 = 2.0%).");
        public static ConfigProperty<long> pet_breeding_damage_mutation_step { get; private set; } = new(10, "Damage rating bonus granted per damage mutation.");
        public static ConfigProperty<long> pet_breeding_dr_mutation_step { get; private set; } = new(10, "Damage resist rating bonus granted per DR mutation.");
        public static ConfigProperty<long> pet_breeding_crit_mutation_step { get; private set; } = new(5, "Crit rating bonus granted per crit mutation.");
        public static ConfigProperty<long> pet_breeding_vitality_mutation_step { get; private set; } = new(50, "Max health bonus granted per vitality mutation.");
        public static ConfigProperty<long> pet_breeding_potency_mutation_step { get; private set; } = new(25, "Potency gained per potency mutation.");
        public static ConfigProperty<long> pet_breeding_potency_soft_cap { get; private set; } = new(1000, "Potency level above which potency mutation gains diminish.");
        public static ConfigProperty<long> pet_breeding_potency_hard_cap { get; private set; } = new(0, "Maximum allowable potency from breeding (0 = uncapped). The effective cap is the smallest positive of this and pet_potency_max_stored.");
        public static ConfigProperty<long> pet_breeding_max_stat_mutations { get; private set; } = new(0, "Maximum mutation points allowed per individual stat line (0 = uncapped).");
        public static ConfigProperty<double> pet_breeding_dance_sync_seconds { get; private set; } = new(5.0, "Seconds within which both partners must dance for breeding to trigger.");
        public static ConfigProperty<long> pet_breeding_male_max_charges { get; private set; } = new(10, "Breeding charges an male device holds when fully rested.");
        public static ConfigProperty<double> pet_breeding_male_charge_reset_hours { get; private set; } = new(24.0, "Hours before a male device refills its breeding charges (0 = never refill).");
        public static ConfigProperty<bool> pet_breeding_guardian_enabled { get; private set; } = new(false, "If TRUE, a mutation breed spawns a mating guardian wearing the offspring's look; the two parent pets must kill it to complete the birth.");
        public static ConfigProperty<double> pet_breeding_guardian_timeout_seconds { get; private set; } = new(90.0, "Seconds the mating guardian stands before it fades. On timeout the birth still completes (no-fail).");
        public static ConfigProperty<long> pet_breeding_guardian_template_wcid { get; private set; } = new(7, "Creature weenie used as the mating guardian's combat template (default 7 = drudgeskulker). Its look is replaced by the offspring's.");
        public static ConfigProperty<double> pet_breeding_guardian_health_mult { get; private set; } = new(1.0, "Mating guardian max health = (parent pet 1 max health + parent pet 2 max health) x this.");
        public static ConfigProperty<double> pet_breeding_guardian_damage_mult { get; private set; } = new(0.5, "True multiplier on the mating guardian's outgoing base damage (0.5 = half). The base hit is 8% of the defending parent pet's max health clamped to 20-500, then this multiplier, then halved again if an Offering of Subjugation was consumed.");
        public static ConfigProperty<double> pet_breeding_guardian_translucency { get; private set; } = new(0.6, "How see-through the mating guardian is (0 = solid, 1 = invisible). Retail ghosts use 0.5-0.65.");

        // Pet maturity: bred babies grow into adults by killing creatures at or above their tier.
        public static ConfigProperty<bool> pet_maturity_enabled { get; private set; } = new(true, "If TRUE, bred pet essences are born juvenile: smaller, weaker, unable to breed, and grow by kills. Existing essences are unaffected.");
        public static ConfigProperty<long> pet_maturity_kills_required { get; private set; } = new(300, "Kills a juvenile needs to reach adulthood. Only creatures at or above the essence tier count.");
        public static ConfigProperty<long> pet_maturity_stages { get; private set; } = new(5, "Growth stages between birth and adulthood; each stage steps size and strength toward adult.");
        public static ConfigProperty<string> recipe_guide_hidden_wcids { get; private set; } = new("", "RECIPES PAGE: item ids (weenie class ids) hidden from players on the portal Recipes page, separated by commas or spaces. Admins tick 'Hide from players' on the page to change it; a hidden item drops out of search, quick picks and the enlightenment ladder, along with every recipe that needs it or makes only it (a turn-in with other rewards is listed without it). Applies live.");
        public static ConfigProperty<string> pet_maturity_stage_names { get; private set; } = new("Newborn,Whelp,Juvenile,Adolescent,Young Adult", "Comma-separated growth stage names, first = newborn. Used in the pet's name, growth messages and the ID panel. Missing entries fall back to 'Stage N'.");
        public static ConfigProperty<double> pet_maturity_min_damage_share { get; private set; } = new(0.10, "Fraction of a creature's health the juvenile must have dealt for the kill to count (0.10 = 10%).");
        public static ConfigProperty<double> pet_maturity_juvenile_scale { get; private set; } = new(0.5, "Size of a stage-1 juvenile relative to adult (0.5 = half size). Grows per stage.");
        public static ConfigProperty<double> pet_maturity_juvenile_strength { get; private set; } = new(0.5, "Fraction of adult strength a stage-1 juvenile fights with: max health, outgoing damage, and all combat ratings. Grows per stage.");
        public static ConfigProperty<bool> pet_maturity_imprint_on_summon { get; private set; } = new(true, "If TRUE, a bred essence imprints on the first character to summon it: attuned, no trade, no drop, usable by nobody else. Newborns stay tradeable until summoned.");
        public static ConfigProperty<bool> pet_breeding_allow_shiny { get; private set; } = new(false, "If FALSE (default), shiny essences cannot breed and the shiny variant is never inherited. Shiny stays a capture-only trait.");
        public static ConfigProperty<bool> pet_sex_icon_underlay_enabled { get; private set; } = new(true, "If TRUE, every combat pet essence shows a sex-coloured square behind its inventory icon, so male and female can be told apart without appraising.");
        public static ConfigProperty<long> pet_sex_icon_underlay_male { get; private set; } = new(100670255, "Icon underlay DataId used for male essences (0x06001B2F). 0 = leave the icon alone.");
        public static ConfigProperty<long> pet_sex_icon_underlay_female { get; private set; } = new(100670253, "Icon underlay DataId used for female essences (0x06001B2D). 0 = leave the icon alone.");
        public static ConfigProperty<bool> pet_breeding_verbose_logging { get; private set; } = new(false, "If TRUE, every dance trigger and location/enable failure is logged at INFO. Off by default: any player can spam these with a dance macro.");
        public static ConfigProperty<bool> pet_trace { get; private set; } = new(false, "If TRUE, writes the full copy-paste [PetTrace] session trace at INFO: every breeding gate, config value, inheritance line, roll, REPLAY blob, guardian event, birth, maturity credit, consumable, tailoring and neutering use, AND every combat exchange server-wide (every melee/missile/magic hit, evade, DoT tick, heal and death, for players, monsters, pets and guardians) with the full damage arithmetic. EXTREMELY verbose: for a controlled test session only, never on a live shard. Off = zero cost.");
        public static ConfigProperty<bool> pet_visual_packet_debug { get; private set; } = new(false, "If TRUE, logs the [CREATURE PACKET DEBUG] line for every creature ObjDesc built. Very noisy; turn on only while diagnosing appearance problems.");
        public static ConfigProperty<string> forge_dye_mode { get; private set; } = new("full", "How a blacksmithing dye (PropertyInt.ForgeDyePalette) paints a weapon. 'full' (chosen 2026-09-28) = the whole 2048-colour palette, as bred pets do. 'ranges' = only the palette ranges the weapon's own ClothingBase colour option recolours (falls back to 'full' when it has none).");
        // Blacksmithing (ForgeMath). Every value is a PLACEHOLDER until balanced in the website simulator.
        public static ConfigProperty<double> forge_higher_parent_chance { get; private set; } = new(0.55, "Chance each forged value comes from the better of the two weapons (ties: the main weapon).");
        public static ConfigProperty<string> forge_roll_mode { get; private set; } = new("between", "How a numeric stat both weapons have is rolled in a forge. 'pick' = one of the two values, the better with forge_higher_parent_chance. 'between' = uniformly anywhere between the two. 'best-of-two' = between the two, as the better of two rolls (averages two thirds toward the better value). Spells, traits and the element always pick one.");
        public static ConfigProperty<bool> forge_enabled { get; private set; } = new(false, "Master switch for the whole smithy: forge smiths and every forge tool. FALSE = all of it is closed, whatever the four switches below say. Developer commands (@forge_now, @dye_weapon, @dye_armor) ignore it.");
        public static ConfigProperty<bool> forge_smith_enabled { get; private set; } = new(false, "Forging at a smith NPC. Needs forge_enabled too. FALSE = the smith turns every item away.");
        public static ConfigProperty<bool> forge_hone_enabled { get; private set; } = new(false, "Honing with hone stones (and flux). Needs forge_enabled too. FALSE = a hone stone does nothing, even at a grindstone.");
        public static ConfigProperty<bool> forge_dye_enabled { get; private set; } = new(false, "Dyes at a dye vat. Needs forge_enabled too. FALSE = a dye does nothing.");
        public static ConfigProperty<bool> forge_unbind_enabled { get; private set; } = new(false, "Unbinding oil. Needs forge_enabled too. FALSE = the oil does nothing.");
        // Community goals (2026-11-29, CommunityGoalManager): server-wide item / quest goals that switch settings on for a while.
        public static ConfigProperty<bool> community_goals_enabled { get; private set; } = new(true, "COMMUNITY GOALS: if FALSE, nothing counts toward any community goal and goal NPCs take nothing. Bonuses already on still end on time. Change live: /modifybool community_goals_enabled false");
        // Paragon Collector NPC (PropertyBool 56100 ParagonCollector, ParagonCollectorService). Luminance is banked as-is: no quest / enlightenment / enchantment multipliers.
        public static ConfigProperty<bool> paragon_collector_enabled { get; private set; } = new(true, "PARAGON COLLECTOR: if FALSE, every Paragon Collector NPC turns all items away. Change live: /modifybool paragon_collector_enabled false");
        public static ConfigProperty<long> paragon_collector_lum_armor { get; private set; } = new(2_000_000_000_000, "PARAGON COLLECTOR: luminance banked for one finished Paragon armor piece (level 50, ParagonArmorCompleted). 0 = the collector refuses armor. Change live: /modifylong paragon_collector_lum_armor <amount>");
        public static ConfigProperty<long> paragon_collector_lum_weapon { get; private set; } = new(1_500_000_000_000, "PARAGON COLLECTOR: luminance banked for one finished Paragon weapon (level 50, ParagonEnlCompleted). 0 = the collector refuses weapons. Change live: /modifylong paragon_collector_lum_weapon <amount>");
        public static ConfigProperty<long> paragon_collector_lum_clothing { get; private set; } = new(1_500_000_000_000, "PARAGON COLLECTOR: luminance banked for one finished Illuminated clothing piece (level 20, IlluminatedClothingCompleted). 0 = the collector refuses clothing. Change live: /modifylong paragon_collector_lum_clothing <amount>");
        public static ConfigProperty<long> paragon_collector_lum_jewelry { get; private set; } = new(1_000_000_000_000, "PARAGON COLLECTOR: luminance banked for one finished Illuminated jewelry piece (level 15, IlluminatedJewelryCompleted). 0 = the collector refuses jewelry. Change live: /modifylong paragon_collector_lum_jewelry <amount>");
        public static ConfigProperty<long> paragon_collector_lum_trinket { get; private set; } = new(1_000_000_000_000, "PARAGON COLLECTOR: luminance banked for one finished Quiddity trinket (level 6, AlignMyQuiddity). 0 = the collector refuses trinkets. Change live: /modifylong paragon_collector_lum_trinket <amount>");
        public static ConfigProperty<long> forge_fee_pyreals { get; private set; } = new(250_000, "Flat pyreal fee per forge at a smith, taken from banked pyreals first, then pyreal coins in the pack.");
        public static ConfigProperty<double> forge_spark_chance { get; private set; } = new(0.02, "Chance a forge adds a free hone level on a random line (skipped at the hone cap).");
        public static ConfigProperty<long> forge_hone_base_cost { get; private set; } = new(250_000, "Pyreals for a hone attempt on a weapon with 0 hone levels. Paid whether the attempt succeeds or not.");
        public static ConfigProperty<double> forge_hone_cost_growth { get; private set; } = new(2.0, "Hone attempt cost multiplier per total hone level already on the weapon.");
        public static ConfigProperty<double> forge_hone_base_chance { get; private set; } = new(0.60, "Hone success chance at 0 hone levels.");
        public static ConfigProperty<double> forge_hone_chance_step { get; private set; } = new(0.05, "Hone success chance lost per total hone level already on the weapon.");
        public static ConfigProperty<double> forge_hone_min_chance { get; private set; } = new(0.15, "Floor for the hone success chance before misfortune and flux are added.");
        public static ConfigProperty<double> forge_hone_misfortune_step { get; private set; } = new(0.05, "Bonus to the next hone attempt per consecutive failure; resets on success.");
        public static ConfigProperty<long> forge_hone_max_levels { get; private set; } = new(10, "Maximum total hone levels on one weapon, across all lines.");
        public static ConfigProperty<double> forge_hone_step_damage { get; private set; } = new(0.02, "Max damage gained per hone level, as a fraction of the base roll.");
        public static ConfigProperty<double> forge_hone_step_variance { get; private set; } = new(0.05, "Variance removed per hone level, as a fraction of the base roll.");
        public static ConfigProperty<double> forge_hone_step_speed { get; private set; } = new(0.05, "Weapon time removed per hone level, as a fraction of the base roll.");
        public static ConfigProperty<double> forge_hone_step_attack { get; private set; } = new(0.01, "Attack mod gained per hone level, as a fraction of the base roll.");
        public static ConfigProperty<double> forge_hone_step_defense { get; private set; } = new(0.01, "Melee / missile / magic defense mod gained per hone level, as a fraction of the base roll.");
        public static ConfigProperty<double> forge_hone_step_damage_mod { get; private set; } = new(0.02, "Elemental / missile damage mod gained per hone level, as a fraction of the base roll.");
        public static ConfigProperty<double> forge_unbind_fraction { get; private set; } = new(0.25, "Unbind fee as a fraction of the expected pyreals sunk into the weapon's hone levels.");
        public static ConfigProperty<long> forge_unbind_min_fee { get; private set; } = new(25_000_000, "Minimum pyreal fee to unbind a forged or honed weapon.");
        public static ConfigProperty<double> forge_flux_bonus { get; private set; } = new(0.10, "Hone chance added by one Smith's Flux. One is used per attempt when the player carries any.");
        public static ConfigProperty<long> forge_dye_fee_pyreals { get; private set; } = new(2_500_000, "Pyreals per piece for one try of an any-colour dye (10 MMD notes). With forge_dye_charge_on_try FALSE: the price to KEEP a colour instead.");
        public static ConfigProperty<long> forge_dye_family_fee_pyreals { get; private set; } = new(2_500_000, "Pyreals per piece for one try of a colour-family dye (Crimson, Azure...). With forge_dye_charge_on_try FALSE: the price to KEEP a colour instead.");
        public static ConfigProperty<bool> forge_dye_charge_on_try { get; private set; } = new(true, "TRUE = a dye is paid for when the colour is put on, per piece, and the pyreals are spent whether the player keeps it or not. FALSE = trying is free and only a kept colour is paid for.");
        public static ConfigProperty<long> forge_dye_preview_seconds { get; private set; } = new(60, "How long a tried-on dye shows before it washes out unless kept.");
        public static ConfigProperty<double> forge_station_range { get; private set; } = new(15.0, "How close (metres) a player must stand to a grindstone or dye vat to use hone stones or dyes.");
        public static ConfigProperty<long> pet_strain_potency_threshold { get; private set; } = new(50, "No bond strain at or below this active potency.");
        public static ConfigProperty<double> pet_strain_per_potency_level { get; private set; } = new(1.0, "Player DR penalty per active level above strain threshold.");
        public static ConfigProperty<long> pet_strain_max_rating { get; private set; } = new(0, "Cap bond strain magnitude (0 = no cap).");
        public static ConfigProperty<bool> pet_strain_while_player_dead { get; private set; } = new(false, "If FALSE, no strain when player is dead.");
        public static ConfigProperty<bool> pet_strain_combat_pet_only { get; private set; } = new(true, "If TRUE, passive pets never apply strain.");
        public static ConfigProperty<bool> pet_potency_debug_chat { get; private set; } = new(false, "Owner chat on residue drops and potency spends.");
        public static ConfigProperty<bool> pet_potency_debug_log { get; private set; } = new(false, "Server log for residue drops and potency spends.");
        public static ConfigProperty<bool> pet_strain_debug_chat { get; private set; } = new(false, "Owner chat showing bond strain DR (spammy).");

        public static ConfigProperty<long> pet_device_pyreal_auto_refill_cost_per_charge { get; private set; } = new(1, "Pyreal cost per restored essence charge when auto-refill is enabled.");
        public static ConfigProperty<double> pet_combat_owner_recall_distance_m { get; private set; } = new(0.0, "Pet-to-owner tether (m): pet farther than this from owner may defer acquire or drop target (Monster_Tick). 0 = use pet_combat_leash_radius_m for tether via GetCombatPetOwnerTetherM. Does not widen owner-side mob acquire radius (that uses leash only). Set higher than leash so pets can fight while owner kites.");
        public static ConfigProperty<double> pet_combat_leash_radius_m { get; private set; } = new(0.0, "Foe must be within this distance (m) of the pet or of the owner to acquire (owner-side check uses leash radius only, not recall tether). 0 = disabled.");
        public static ConfigProperty<double> pet_owner_max_follow_distance_m { get; private set; } = new(70.0, "Max distance (m) from owner before passive or combat pet auto-despawns (idle SlowTick and engaged combat checks). Values <= 0 are treated as 1. Use /modifydouble.");
        public static ConfigProperty<double> pet_melee_motion_dps_normalize_min { get; private set; } = new(0.5, "Minimum melee DPS normalization factor.");
        public static ConfigProperty<double> pet_melee_motion_dps_normalize_max { get; private set; } = new(2.0, "Maximum melee DPS normalization factor.");

        public static ConfigProperty<bool> player_config_command { get; private set; } = new(false, "If enabled, players can use /config to change their settings via text commands");
        public static ConfigProperty<bool> player_receive_immediate_save { get; private set; } = new(false, "if enabled, when the player receives items from an NPC, they will be saved immediately");
        public static ConfigProperty<bool> pk_server { get; private set; } = new(false, "set this to TRUE for darktide servers");
        public static ConfigProperty<bool> pk_server_safe_training_academy { get; private set; } = new(false, "set this to TRUE to disable pk fighting in training academy and time to exit starter town safely");
        public static ConfigProperty<bool> pkl_server { get; private set; } = new(false, "set this to TRUE for pink servers");
        public static ConfigProperty<bool> quest_info_enabled { get; private set; } = new(false, "toggles the /myquests player command");
        public static ConfigProperty<bool> rares_real_time { get; private set; } = new(true, "allow for second chance roll based on an rng seeded timestamp for a rare on rare eligible kills that do not generate a rare, rares_max_seconds_between defines maximum seconds before second chance kicks in");
        public static ConfigProperty<bool> rares_real_time_v2 { get; private set; } = new(false, "chances for a rare to be generated on rare eligible kills are modified by the last time one was found per each player, rares_max_days_between defines maximum days before guaranteed rare generation");
        public static ConfigProperty<bool> runrate_add_hooks { get; private set; } = new(false, "if TRUE, adds some runrate hooks that were missing from retail (exhaustion done, raise skill/attribute");
        public static ConfigProperty<bool> reportbug_enabled { get; private set; } = new(false, "toggles the /reportbug player command");
        public static ConfigProperty<bool> require_spell_comps { get; private set; } = new(true, "if FALSE, spell components are no longer required to be in inventory to cast spells. defaults to enabled, as in retail");
        public static ConfigProperty<bool> safe_spell_comps { get; private set; } = new(false, "if TRUE, disables spell component burning for everyone");
        public static ConfigProperty<bool> salvage_handle_overages { get; private set; } = new(false, "in retail, if 2 salvage bags were combined beyond 100 structure, the overages would be lost");
        public static ConfigProperty<bool> show_ammo_buff { get; private set; } = new(false, "shows active enchantments such as blood drinker on equipped missile ammo during appraisal");
        public static ConfigProperty<bool> show_aura_buff { get; private set; } = new(false, "shows active aura enchantments on wielded items during appraisal");
        public static ConfigProperty<bool> show_dat_warning { get; private set; } = new(false, "if TRUE, will alert player (dat_warning_msg) when client attempts to download from server and boot them from game, disabled by default");
        public static ConfigProperty<bool> show_dot_messages { get; private set; } = new(false, "enabled, shows combat messages for DoT damage ticks. defaults to disabled, as in retail");
        public static ConfigProperty<bool> show_first_login_gift { get; private set; } = new(false, "if TRUE, will show on first login that the player earned bonus item (Blackmoor's Favor and/or Asheron's Benediction), disabled by default because msg is kind of odd on an emulator");
        public static ConfigProperty<bool> show_mana_conv_bonus_0 { get; private set; } = new(true, "if disabled, only shows mana conversion bonus if not zero, during appraisal of casting items");
        public static ConfigProperty<bool> smite_uses_takedamage { get; private set; } = new(false, "if enabled, smite applies damage via TakeDamage");
        public static ConfigProperty<bool> spellcast_recoil_queue { get; private set; } = new(false, "if true, players can queue the next spell to cast during recoil animation");
        public static ConfigProperty<bool> spell_projectile_ethereal { get; private set; } = new(false, "broadcasts all spell projectiles as ethereal to clients only, and manually send stop velocity on collision. can fix various issues with client missing target id.");
        public static ConfigProperty<bool> ring_aoe_los_indoor { get; private set; } = new(true, "if TRUE, player ring AOE (hand-cast, Rocky Shrapnel, Ring of Agony, Cast on Strike ring procs, Explosive Arrow) only hits targets in line of sight of the blast when the blast or the target is indoors (dungeon, building interior, basement). Walls, closed doors and solid objects block. The creature whose hit triggered a proc ring is always hit. Applies live. Use /modifybool ring_aoe_los_indoor <true/false>.");
        public static ConfigProperty<bool> ring_aoe_los_ignore_ground { get; private set; } = new(false, "if TRUE, ring line of sight (ring_aoe_los_indoor / ring_aoe_los_outdoor) ignores the ground outdoors, so hills never block a ring; buildings, doors, walls and objects still do. FALSE (default) = the ground blocks a ring the same way it blocks a streak. Applies from the next cast. Use /modifybool ring_aoe_los_ignore_ground <true/false>.");
        public static ConfigProperty<bool> ring_aoe_los_outdoor { get; private set; } = new(true, "if TRUE, player ring AOE only hits targets in line of sight of the blast when both the blast and the target are outdoors. Buildings, closed doors, rocks, trees and other solid objects block, and so do hills unless ring_aoe_los_ignore_ground is TRUE. The creature whose hit triggered a proc ring is always hit. Applies live. Use /modifybool ring_aoe_los_outdoor <true/false>.");
        public static ConfigProperty<bool> suicide_instant_death { get; private set; } = new(false, "if enabled, @die command kills player instantly. defaults to disabled, as in retail");
        public static ConfigProperty<bool> taboo_table { get; private set; } = new(true, "if enabled, taboo table restricts player names during character creation");
        public static ConfigProperty<bool> tailoring_intermediate_uieffects { get; private set; } = new(false, "If true, tailoring intermediate icons retain the magical/elemental highlight of the original item");
        public static ConfigProperty<bool> trajectory_alt_solver { get; private set; } = new(false, "use the alternate trajectory solver for missiles and spell projectiles");
        public static ConfigProperty<bool> universal_masteries { get; private set; } = new(true, "if TRUE, matches end of retail masteries - players wielding almost any weapon get +5 DR, except if the weapon \"seems tough to master\". " +
                                                                                                 "if FALSE, players start with mastery of 1 melee and 1 ranged weapon type based on heritage, and can later re-select these 2 masteries");
        public static ConfigProperty<bool> generator_spawn_failure_warn_logging { get; private set; } = new(false, "If TRUE, generator placement failures (EnterWorld returned false) log at WARN instead of DEBUG. Use to diagnose missing bell/NPC spawns without noisy logs in production.");
        public static ConfigProperty<bool> log_inventory_load_debug { get; private set; } = new(false, "If TRUE, enables verbose [LOAD DEBUG] logs during player login and container/inventory item loading.");
        public static ConfigProperty<bool> log_loot_cantrip_debug { get; private set; } = new(false, "If TRUE, enables [LOOT][EPIC] and [LOOT][LEGENDARY] logs when creatures generate epic/legendary cantrips on death.");
        public static ConfigProperty<bool> log_bank_debug { get; private set; } = new(false, "If TRUE, enables verbose [BANK_DEBUG] logging for player deposits, withdrawals, and currency scanning.");
        public static ConfigProperty<bool> log_generator_debug { get; private set; } = new(false, "If TRUE, enables verbose generator randomization and failed spawning logs.");
        public static ConfigProperty<bool> variation_interaction_diag_verbose { get; private set; } = new(false, "If TRUE, emits WARN-level [VariationInteraction] traces for: TrackObject/AddTrackedObject variation blocks, FindObject visibility blocks, UseItem/UseWithTarget player resolution, and trade open/close. Toggle live: /modifybool variation_interaction_diag_verbose true");
        public static ConfigProperty<bool> visibility_create_object_diag_verbose { get; private set; } = new(false, "If TRUE, emits WARN-level [VisibilityCO] traces for CreateObject paths: handle_visible_cells, AddVisibleObject clamp accept/reject, TrackObject/enqueue_objs, post-teleport ReconcileVisibilityAfterArrival (#467). Use to find where distance limits are bypassed. Toggle live: /modifybool visibility_create_object_diag_verbose true");
        public static ConfigProperty<long> visibility_create_object_diag_min_distance { get; private set; } = new(240, "With visibility_create_object_diag_verbose: only log when 2D distance (m) is >= this value (reduces spam). 0 = log all. Default 240 matches InitialClamp_Dist.");
        public static ConfigProperty<bool> prompt_add_augment_economy_console_debug { get; private set; } = new(false, "If TRUE, prints verbose GetPromptAddAugmentEconomy diagnostics to console and DEBUG log (world DB host/database, full weenie emote dump, per-action type/msg compatibility, match candidates, chosen template). Toggle live: /modifybool prompt_add_augment_economy_console_debug true");
        public static ConfigProperty<bool> indoor_spawn_placement_diag_verbose { get; private set; } = new(false, "If TRUE, emits verbose INFO/DEBUG traces for indoor placement on landblock 0x00B0 (colosseum): generator Specific payloads, LScape.get_landcell cache keys, GetVisible misses, build_visible_cells stats, find_visible_child_cell + AdjustCell probe. Toggle live: /modifybool indoor_spawn_placement_diag_verbose true");
        public static ConfigProperty<bool> landblock_readd_diag_verbose { get; private set; } = new(false, "If TRUE, emits throttled WARN-level diagnostics (incl. stack traces) when a Player is redundantly re-added to the same landblock / NotifyPlayers would re-fire. Toggle live: /modifybool landblock_readd_diag_verbose true");
        public static ConfigProperty<bool> spawn_diag_verbose { get; private set; } = new(false, "If TRUE, emits WARN-level [SpawnDiag] traces when an object fails to spawn/place: get_landcell NULL, enter_world FAILED (incl. sposErr placement error), and AddWorldObject/CreateWorldObjects add failures. Default OFF -- when off the entire diag path (string building included) is skipped, so there is zero overhead. Turn on only when investigating spawn failures. Toggle live: /modifybool spawn_diag_verbose true");
        public static ConfigProperty<bool> regen_diag_verbose { get; private set; } = new(false, "If TRUE, emits WARN-level [RegenDiag] lines for every PLAYER vital regen tick evaluation (health/stamina/mana below max): current/max, regen rate, attribute/stance/enchantment/aug modifiers, whether the Zone Control Suppression card blocked the Prodigal regen line, the zone regen multiplier, and the resulting tick. Use to prove what Prodigal Regeneration (or its suppression) is actually contributing. Noisy: one line per vital per ~5s per player below max. Default OFF - zero overhead when off. Toggle live: /modifybool regen_diag_verbose true");
        public static ConfigProperty<bool> landblock_lifecycle_diag_verbose { get; private set; } = new(false, "If TRUE, emits WARN-level [LbLife] traces for landblock lifecycle: CONSTRUCT (instance created, physics built, walkable), INIT (spawn task started, incl. reload flag) and SPAWN-COMPLETE (objects actually landed, with count). Each line carries the landblock id AND variation. Use to catch void landblocks - a CONSTRUCT with no matching INIT/SPAWN-COMPLETE for that (landblock, variation) IS the void. Default OFF. Toggle live: /modifybool landblock_lifecycle_diag_verbose true");
        /// <summary>Variant review 2026-09-12 (item 6) test diag: WARN-level [LANDBLOCK GROUP] traces for every group add / merge / new / split with the variation, a rate-limited trace whenever a landblock tick touches an ADJACENT that sits in a different group (the cross-thread case the regrouping removes), and a 60 s summary of groups per variation plus any same-variation groups close enough that they should have merged. Toggle live: /modifybool landblock_group_diag_verbose true</summary>
        public static ConfigProperty<bool> landblock_group_diag_verbose { get; private set; } = new(false, "If TRUE, emits WARN-level [LANDBLOCK GROUP] traces: group add/merge/new/split with variation, cross-group adjacency touches (rate-limited), and a 60 s per-variation summary. Test diag for the variant grouping change. Toggle live: /modifybool landblock_group_diag_verbose true");
        public static ConfigProperty<bool> generator_diag_verbose { get; private set; } = new(false, "If TRUE, emits WARN-level [GenDiag] traces through the whole generator spawn path: InitializeGenerator loaded values (MaxGeneratedObjects/InitGeneratedObjects/GeneratorRadius/RegenerationInterval + every profile's probability/wcid/init/max), SelectAProfile enqueue decisions, GetSpawnObjectsForProfile slot math, and every object actually spawned WITH THE GENERATOR THAT SPAWNED IT. Answers 'is the server reading the values I put in the DB, and who spawned this mob'. Default OFF -- the whole path incl. string building is skipped when off. Pair with generator_diag_wcid. Toggle live: /modifybool generator_diag_verbose true");
        public static ConfigProperty<long> generator_diag_wcid { get; private set; } = new(0, "With generator_diag_verbose: trace ONLY the generator with this weenie class id (0 = every generator on the server, very noisy). Set live: /modifylong generator_diag_wcid 730000073");
        public static ConfigProperty<bool> use_generator_rotation_offset { get; private set; } = new(true, "enables or disables using the generator's current rotation when offseting relative positions");
        public static ConfigProperty<bool> use_turbine_chat { get; private set; } = new(true, "enables or disables global chat channels (General, LFG, Roleplay, Trade, Olthoi, Society, Allegience)");
        public static ConfigProperty<bool> use_wield_requirements { get; private set; } = new(true, "disable this to bypass wield requirements. mostly for dev debugging");
        public static ConfigProperty<bool> version_info_enabled { get; private set; } = new(false, "toggles the /aceversion player command");
        public static ConfigProperty<bool> vendor_shop_uses_generator { get; private set; } = new(false, "enables or disables vendors using generator system in addition to createlist to create artificial scarcity");
        public static ConfigProperty<bool> vendor_sell_batched_saves { get; private set; } = new(true, "if TRUE, selling to a vendor saves and removes the sold items from the database in batches. FALSE uses the old one save + one remove per item path (for A/B testing).");
        public static ConfigProperty<bool> vendor_sell_timing_log { get; private set; } = new(false, "if TRUE, logs timing for every sale to a vendor: world thread time per step, vendor list size sent to the client, shard save queue depth, and when the database save + remove finished. Diagnostic only.");
        public static ConfigProperty<long> pyreal_ledger_retention_days { get; private set; } = new(180, "Pyreal ledger: hourly rows and flags older than this many days are deleted (checked every 6 hours, in small batches). 0 = keep everything. Change live: /modifylong pyreal_ledger_retention_days <days>");
        public static ConfigProperty<bool> economy_ledger { get; private set; } = new(true, "Economy ledger: if TRUE, records what creates and removes luminance, coins and keys (per day, character and source) for the admin Economy page. Read at startup. Switch live without a restart: @economyledger on | off");
        public static ConfigProperty<bool> economy_snapshots { get; private set; } = new(true, "Economy ledger: if TRUE, adds up the server-wide supply of every currency once a day (UTC) for the admin Economy page. Read-only on game data. Change live: /modifybool economy_snapshots false");
        public static ConfigProperty<bool> economy_snapshot_items { get; private set; } = new(true, "Economy ledger: if TRUE, the daily supply snapshot also counts currency items in character packs (read-only queries, one item type at a time; 20 to 50 seconds of database reads in total on a large shard). FALSE counts banked balances only. Change live: /modifybool economy_snapshot_items false");
        public static ConfigProperty<long> economy_snapshot_hour_utc { get; private set; } = new(10, "Economy ledger: the daily supply snapshot runs at the first minute of this UTC hour (0-23) or later; pick a quiet hour. A server that has never taken one takes it right away. Change live: /modifylong economy_snapshot_hour_utc <hour>");
        public static ConfigProperty<long> economy_ledger_retention_days { get; private set; } = new(180, "Economy ledger: flow rows older than this many days are deleted (checked every 6 hours, in small batches). Supply snapshots are kept. 0 = keep everything. Change live: /modifylong economy_ledger_retention_days <days>");
        public static ConfigProperty<long> economy_active_days { get; private set; } = new(30, "Economy page: the starting value of its 'active in the last N days' filter (the viewer can change it on the page). An account counts as active when one of its characters logged into the game within that many days. 0 = everyone. Change live: /modifylong economy_active_days 30");
        public static ConfigProperty<long> economy_holder_retention_days { get; private set; } = new(180, "Economy ledger: the per-account holdings that each daily supply snapshot saves (so the Economy page can filter by activity) are deleted after this many days. The daily totals are kept. 0 = keep everything. Change live: /modifylong economy_holder_retention_days 180");
        public static ConfigProperty<long> leaderboard_active_days { get; private set; } = new(30, "Leaderboards: in-game /top only lists accounts with a character that logged into the game within this many days, and the web leaderboards start with this filter (the viewer can change it there). 0 = everyone. Change live: /modifylong leaderboard_active_days 30");
        public static ConfigProperty<double> economy_target_weekly_min_pct { get; private set; } = new(-1.0, "Economy page: a currency whose supply changes by less than this percent per week is shown as deflating. Change live: /modifydouble economy_target_weekly_min_pct -1");
        public static ConfigProperty<double> economy_target_weekly_max_pct { get; private set; } = new(0.1, "Economy page: a currency whose supply changes by more than this percent per week is shown as inflating. A little above zero so that day to day noise does not read as inflation. Change live: /modifydouble economy_target_weekly_max_pct 0.1");
        public static ConfigProperty<string> pyreal_ledger_exchange_accounts { get; private set; } = new("", "Pyreal ledger: comma-separated CHARACTER NAMES of player-run exchanges (players who buy and sell currency for others). Each name marks the whole account that owns it; the Transfers and Stalled exporters reports then treat its volume as trade. Change live: /modifystring pyreal_ledger_exchange_accounts Atm");
        public static ConfigProperty<bool> pyreal_ledger { get; private set; } = new(true, "if TRUE, the pyreal ledger records every banked pyreal change and currency item movement for the admin Pyreal Ledger page. Read at startup; a change takes effect on the next restart.");
        public static ConfigProperty<bool> pyreal_auto_deposit_on_kill { get; private set; } = new(true, "if TRUE, the pyreal coins a monster would leave on its corpse go straight to the killer's banked pyreals instead (top damager, or a pet's owner). The killer must be an online player, otherwise the coins stay on the corpse. Pyreal peas and trade notes are not affected. Change live: /modifybool pyreal_auto_deposit_on_kill false");
        public static ConfigProperty<bool> world_closed { get; private set; } = new(false, "enable this to startup world as a closed to players world");
        public static ConfigProperty<bool> enl_removes_society { get; private set; } = new(true, "if true, enlightenment will remove society flags");
        public static ConfigProperty<long> enl_level_retention_from { get; private set; } = new(50, "ENLIGHTENMENT: characters at this Enlightenment or higher can use a Level Retention Stone, which makes their next enlightenment keep their level (up to enl_keeps_level_up_to) instead of returning it to 1. Skills still reset. 0 = any Enlightenment. Change live: /modifylong enl_level_retention_from 50");
        public static ConfigProperty<long> enl_keeps_level_up_to { get; private set; } = new(700, "ENLIGHTENMENT: a character that used a Level Retention Stone keeps its level when it enlightens, up to this level; above it the level drops to this level and its total experience to this level's. Skills still reset, and the skill credit pool is rebuilt with the level credits of the kept level. 0 = keep any level. Change live: /modifylong enl_keeps_level_up_to 700");
        public static ConfigProperty<bool> enl_gate_fee_enabled { get; private set; } = new(true, "ENLIGHTENMENT GATE FEE: if TRUE, a character refused at the 150 or 300 enlightenment gate for lacking the Paragon is offered a fee instead (enl_gate_150_* / enl_gate_300_*). Characters who already paid keep their pass when this is FALSE. Change live: /modifybool enl_gate_fee_enabled false");
        public static ConfigProperty<long> enl_gate_150_pyreals { get; private set; } = new(20_000_000_000, "ENLIGHTENMENT GATE FEE: pyreals to enlighten past 150 without the 50th Paragon (pack coins and trade notes first, then the bank). 0 = no pyreal cost.");
        public static ConfigProperty<long> enl_gate_150_enlightened_coins { get; private set; } = new(50_000, "ENLIGHTENMENT GATE FEE: Enlightened Coins to enlighten past 150 without the 50th Paragon (pack first, then the bank). 0 = none.");
        public static ConfigProperty<long> enl_gate_150_prestige_coins { get; private set; } = new(200, "ENLIGHTENMENT GATE FEE: Prestige Coins to enlighten past 150 without the 50th Paragon (pack first, then the bank). 0 = none.");
        public static ConfigProperty<long> enl_gate_300_pyreals { get; private set; } = new(50_000_000_000, "ENLIGHTENMENT GATE FEE: pyreals to enlighten past 300 without the 50th Armor Paragon (pack coins and trade notes first, then the bank). 0 = no pyreal cost.");
        public static ConfigProperty<long> enl_gate_300_enlightened_coins { get; private set; } = new(100_000, "ENLIGHTENMENT GATE FEE: Enlightened Coins to enlighten past 300 without the 50th Armor Paragon (pack first, then the bank). 0 = none.");
        public static ConfigProperty<long> enl_gate_300_prestige_coins { get; private set; } = new(500, "ENLIGHTENMENT GATE FEE: Prestige Coins to enlighten past 300 without the 50th Armor Paragon (pack first, then the bank). 0 = none.");
        public static ConfigProperty<bool> action_queue_tracking_enabled { get; private set; } = new(false, "if TRUE, enables runtime performance tracking for ActionQueue to identify slow actions. Zero overhead when disabled.");
        public static ConfigProperty<bool> siphon_lens_enabled { get; private set; } = new(false, "if TRUE, enables siphon lens drops from all creature deaths. Use /modifybool siphon_lens_enabled true to activate.");
        public static ConfigProperty<bool> enable_web_portal { get; private set; } = new(true, "If FALSE, the web portal API is disabled and all requests will return an error.");
        public static ConfigProperty<bool> session_pool_emergency_shutdown_enabled { get; private set; } = new(false, "If TRUE, closes world and begins graceful shutdown when total session count reaches session_pool_emergency_threshold. Toggle live: /modifybool session_pool_emergency_shutdown_enabled true");
        public static ConfigProperty<bool> session_pool_emergency_close_world { get; private set; } = new(true, "When session pool emergency shutdown triggers, close world immediately to block new logins.");
        public static ConfigProperty<bool> session_pool_stale_sweeper_enabled { get; private set; } = new(true, "If TRUE, forcibly removes stale unauthenticated sessions that missed normal cleanup. Does not affect authenticated or in-world sessions.");
        public static ConfigProperty<long> session_pool_emergency_threshold { get; private set; } = new(0, "Total session count that triggers emergency shutdown. 0 = 90% of MaximumAllowedSessions (e.g. 900 when max is 1000).");
        public static ConfigProperty<long> session_pool_emergency_shutdown_seconds { get; private set; } = new(300, "Grace period in seconds before process exit when session pool emergency shutdown triggers.");
        public static ConfigProperty<long> session_pool_early_reject_threshold_percent { get; private set; } = new(95, "Reject new login requests when session pool is at or above this percent of MaximumAllowedSessions. 0 = disabled.");
        public static ConfigProperty<long> session_pool_stale_unauth_max_age_seconds { get; private set; } = new(30, "Remove unauthenticated AuthLoginRequest sessions older than this many seconds (stale sweeper).");
        public static ConfigProperty<long> session_pool_stuck_termination_max_age_seconds { get; private set; } = new(10, "Force-drop unauthenticated sessions stuck in termination grace longer than this many seconds.");
        public static ConfigProperty<long> char_delete_time { get; private set; } = new(3600, "the amount of time in seconds a deleted character can be restored");
        public static ConfigProperty<long> chat_requires_account_time_seconds { get; private set; } = new(0, "the amount of time in seconds an account is required to have existed for for global chat privileges");
        public static ConfigProperty<long> chat_requires_player_age { get; private set; } = new(0, "the amount of time in seconds a player is required to have played for global chat privileges");
        public static ConfigProperty<long> chat_requires_player_level { get; private set; } = new(0, "the level a player is required to have for global chat privileges");
        public static ConfigProperty<long> corpse_spam_limit { get; private set; } = new(15, "the number of corpses a player is allowed to leave on a landblock at one time");
        public static ConfigProperty<long> empty_corpse_decay_seconds { get; private set; } = new(3, "the amount of time in seconds an empty corpse will take to decay (including corpses that have been looted empty)");
        public static ConfigProperty<long> default_subscription_level { get; private set; } = new(1, "retail defaults to 1, 1 = standard subscription (same as 2 and 3), 4 grants ToD pre-order bonus item Asheron's Benediction");
        public static ConfigProperty<long> fellowship_even_share_level { get; private set; } = new(50, "level when fellowship XP sharing is no longer restricted");
        public static ConfigProperty<long> mansion_min_rank { get; private set; } = new(-1, "overrides the default allegiance rank required to own a mansion");
        public static ConfigProperty<long> max_chars_per_account { get; private set; } = new(11, "retail defaults to 11, client supports up to 20");
        public static ConfigProperty<long> pk_timer { get; private set; } = new(20, "the number of seconds where a player cannot perform certain actions (ie. teleporting) after becoming involved in a PK battle");
        public static ConfigProperty<long> player_save_interval { get; private set; } = new(300, "the number of seconds between automatic player saves");
        public static ConfigProperty<long> rares_max_days_between { get; private set; } = new(45, "for rares_real_time_v2: the maximum number of days a player can go before a rare is generated on rare eligible creature kills");
        public static ConfigProperty<long> rares_max_seconds_between { get; private set; } = new(5256000, "for rares_real_time: the maximum number of seconds a player can go before a second chance at a rare is allowed on rare eligible creature kills that did not generate a rare");
        public static ConfigProperty<long> summoning_killtask_multicredit_cap { get; private set; } = new(2, "if allow_summoning_killtask_multicredit is enabled, the maximum # of killtask credits a player can receive from 1 kill");
        public static ConfigProperty<long> teleport_visibility_fix { get; private set; } = new(0, "Fixes some possible issues with invisible players and mobs. 0 = default / disabled, 1 = players only, 2 = creatures, 3 = all world objects");
        public static ConfigProperty<long> enl_50_base_lum_cost { get; private set; } = new(100000000, "LEGACY (unused): luminance enlightenment cost is defined per row in shard table config_enlightenment_tier (lum_base_per_target). Kept for reference / tooling.");
        public static ConfigProperty<long> enl_150_base_lum_cost { get; private set; } = new(1000000000, "LEGACY (unused): see config_enlightenment_tier. Kept for reference / tooling.");
        public static ConfigProperty<long> enl_300_base_lum_cost { get; private set; } = new(2000000000, "LEGACY (unused): see config_enlightenment_tier. Kept for reference / tooling.");
        public static ConfigProperty<long> dynamic_quest_repeat_hours { get; private set; } = new(20, "the number of hours before a player can do another dynamic quest");
        public static ConfigProperty<long> dynamic_quest_max_xp { get; private set; } = new(5000000000, "the maximum base xp rewarded from a dynamic quest");
        public static ConfigProperty<long> max_nether_dot_damage_rating { get; private set; } = new(50, "the maximum damage rating from Void DoTs");
        public static ConfigProperty<long> bank_command_limit { get; private set; } = new(5, "The number of seconds a player must wait between making a bank deposit or withdrawl");
        public static ConfigProperty<long> clap_command_limit { get; private set; } = new(60, "The number of seconds a player must wait between using the clap command");
        public static ConfigProperty<long> qb_command_limit { get; private set; } = new(60, "The number of seconds a player must wait between using the qb list command");
        public static ConfigProperty<long> monster_tick_throttle_limit { get; private set; } = new(75, "Maximum number of monsters to process per tick per landblock. Higher = faster AI reactions but larger spikes during mass spawns. Adjust based on Discord alerts.");
        public static ConfigProperty<long> action_queue_throttle_limit { get; private set; } = new(300, "Maximum number of actions to process per tick. Higher = faster queue clearing but larger CPU spikes during heavy load. Adjust based on Discord alerts.");
        public static ConfigProperty<long> action_queue_track_threshold_ms { get; private set; } = new(10, "ActionQueue tracking: Only track actions taking longer than this many milliseconds. Lower = more detailed tracking but more overhead.");
        public static ConfigProperty<long> action_queue_warn_threshold_ms { get; private set; } = new(100, "ActionQueue tracking: Log warnings and send Discord alerts for actions exceeding this threshold in milliseconds.");
        public static ConfigProperty<long> action_queue_report_interval_minutes { get; private set; } = new(5, "ActionQueue tracking: Generate aggregated performance reports every N minutes.");
        public static ConfigProperty<long> action_queue_discord_max_alerts_per_minute { get; private set; } = new(3, "ActionQueue tracking: Maximum number of Discord alerts per minute to prevent API throttling. 0 = disable Discord alerts.");
        public static ConfigProperty<long> login_block_discord_max_alerts_per_minute { get; private set; } = new(3, "Item loss prevention: Max Discord alerts per minute for login blocking. Set to 0 to disable Discord alerts.");
        public static ConfigProperty<long> db_slow_discord_max_alerts_per_minute { get; private set; } = new(5, "DB diagnostics: Max Discord alerts per minute for slow saves. 0 = disable.");
        public static ConfigProperty<long> db_slow_threshold_ms { get; private set; } = new(1000, "DB diagnostics: Item saves slower than this (ms) trigger warnings and Discord alerts.");
        public static ConfigProperty<long> db_queue_alert_threshold { get; private set; } = new(100, "DB diagnostics: Send Discord alert when database queue count exceeds this value. 0 = disable.");
        public static ConfigProperty<long> db_queue_discord_max_alerts_per_minute { get; private set; } = new(2, "DB diagnostics: Max Discord alerts per minute for high database queue. 0 = disable.");
        public static ConfigProperty<long> vitae_per_level { get; private set; } = new(5, "the number of vitae lost on death per level, for VPHardcore only");
        public static ConfigProperty<double> cantrip_drop_rate { get; private set; } = new(1.0, "Scales the chance for cantrips to drop in each tier. Defaults to 1.0, as per end of retail");
        public static ConfigProperty<double> cloak_cooldown_seconds { get; private set; } = new(5.0, "The number of seconds between possible cloak procs.");
        public static ConfigProperty<double> cloak_min_proc_base { get; private set; } = new(0, "The min proc chance of a cloak.");
        public static ConfigProperty<double> cloak_max_proc_base { get; private set; } = new(0.25, "The max proc chance of a cloak.");
        public static ConfigProperty<double> cloak_max_proc_damage_percentage { get; private set; } = new(0.30, "The damage percentage at which cloak proc chance plateaus.");
        public static ConfigProperty<bool> zc_cloak_procs_enabled { get; private set; } = new(true, "T11+ CLOAK PROCS (owner 2026-10-28): when TRUE, a cloak stamped ZcTier 11+ trades its retail proc for one of four defensive procs, picked by the proc it already carries - the 8 rings = Calming Breeze, the 3 Shrouds = Smoke Screen, the -200 weave = Artful Dodger, Cloaked in Skill = Asheron's Grace. Nothing on the cloak is rewritten, so FALSE puts every cloak back on its retail proc. Retail cloaks below T11 are never affected. See ZcCloakProcs.");
        public static ConfigProperty<double> zc_cloak_proc_chance { get; private set; } = new(0.02, "T11+ cloak procs: the chance (0.02 = 2%) on every hit the wearer takes - melee, missile or spell - regardless of the hit's size or the cloak's item level. A zone or tier Default can re-tune it with the Zone Control stat cloak_proc_chance.");
        public static ConfigProperty<double> zc_cloak_proc_cooldown { get; private set; } = new(7.0, "T11+ cloak procs: seconds between procs, per character. A zone or tier Default can re-tune it with the Zone Control stat cloak_proc_cooldown.");
        public static ConfigProperty<long> zc_cloak_breeze_heal { get; private set; } = new(500, "T11+ cloak procs: Calming Breeze heals this much health. Static - no buff, spell, rating or aug changes it. A zone or tier Default can re-tune it with the Zone Control stat cloak_breeze_heal.");
        public static ConfigProperty<long> zc_cloak_dodger_hits { get; private set; } = new(3, "T11+ cloak procs: Artful Dodger - how many of the following hits strike stamina instead of health. A zone or tier Default can re-tune it with the Zone Control stat cloak_dodger_hits.");
        public static ConfigProperty<double> zc_cloak_dodger_stamina_mult { get; private set; } = new(10.0, "T11+ cloak procs: Artful Dodger - stamina lost per point of damage it redirects (10 = a 500 hit costs 5,000 stamina). What stamina cannot cover goes to health at 1 for 1. A zone or tier Default can re-tune it with the Zone Control stat cloak_dodger_stamina_mult.");
        public static ConfigProperty<double> zc_cloak_dodger_window { get; private set; } = new(7.0, "T11+ cloak procs: Artful Dodger - seconds the redirected hits stay available after the proc. A zone or tier Default can re-tune it with the Zone Control stat cloak_dodger_window.");
        public static ConfigProperty<double> zc_cloak_grace_seconds { get; private set; } = new(2.0, "T11+ cloak procs: Asheron's Grace - seconds of protection from all damage. A zone or tier Default can re-tune it with the Zone Control stat cloak_grace_seconds.");
        public static ConfigProperty<double> minor_cantrip_drop_rate { get; private set; } = new(1.0, "Scales the chance for minor cantrips to drop, relative to other cantrip levels in the tier. Defaults to 1.0, as per end of retail");
        public static ConfigProperty<double> major_cantrip_drop_rate { get; private set; } = new(1.0, "Scales the chance for major cantrips to drop, relative to other cantrip levels in the tier. Defaults to 1.0, as per end of retail");
        public static ConfigProperty<double> epic_cantrip_drop_rate { get; private set; } = new(1.0, "Scales the chance for epic cantrips to drop, relative to other cantrip levels in the tier. Defaults to 1.0, as per end of retail");
        public static ConfigProperty<double> legendary_cantrip_drop_rate { get; private set; } = new(1.0, "Scales the chance for legendary cantrips to drop, relative to other cantrip levels in the tier. Defaults to 1.0, as per end of retail");
        public static ConfigProperty<double> advocate_fane_auto_bestow_level { get; private set; } = new(1, "the level that advocates are automatically bestowed by Advocate Fane if advocate_fane_auto_bestow is true");
        public static ConfigProperty<double> aetheria_drop_rate { get; private set; } = new(1.0, "Modifier for Aetheria drop rate, 1 being normal");

        // T11+ ZONE-KILL EXTRAS (owner 2026-10-24): T10-style mundane loot and essences on every Zone Control kill at variation
        // 11+, ADDED on top of the zone gear set - never counted in loot_drops_min / loot_drops_max or loot_slot_*. Made at tier 10.
        // Read live on every kill. No siphon lens here: the one per-death lens roll already covers these kills.
        public static ConfigProperty<double> zc_kill_extra_essence_chance { get; private set; } = new(0.01, "T11+ ZONE-KILL EXTRAS: chance per kill (0-1) of one T10 summoning essence at level 250 or 300. 0 = off.");
        public static ConfigProperty<double> zc_kill_extra_essence_250_share { get; private set; } = new(0.71, "T11+ ZONE-KILL EXTRAS: share (0-1) of extra essences made at level 250; the rest are level 300.");
        public static ConfigProperty<double> zc_kill_extra_mundane_chance { get; private set; } = new(0.25, "T11+ ZONE-KILL EXTRAS: chance per kill (0-1) of one mundane item - pyreal stack, mana stone, food/drink or lockpick, by the zc_kill_extra_weight_* weights. 0 = off.");
        public static ConfigProperty<double> zc_kill_extra_weight_pyreal { get; private set; } = new(0.25, "T11+ ZONE-KILL EXTRAS: relative weight of a pyreal stack (T10 range, 1,000-15,000) in the mundane pick. 0 = never.");
        public static ConfigProperty<double> zc_kill_extra_weight_manastone { get; private set; } = new(0.25, "T11+ ZONE-KILL EXTRAS: relative weight of a T10 mana stone in the mundane pick. 0 = never.");
        public static ConfigProperty<double> zc_kill_extra_weight_food { get; private set; } = new(0.25, "T11+ ZONE-KILL EXTRAS: relative weight of a T10 food/drink consumable (tonics and philtres) in the mundane pick. 0 = never.");
        public static ConfigProperty<double> zc_kill_extra_weight_lockpick { get; private set; } = new(0.25, "T11+ ZONE-KILL EXTRAS: relative weight of a T10 lockpick in the mundane pick. 0 = never.");
        public static ConfigProperty<bool> zc_kill_extra_aetheria_enabled { get; private set; } = new(true, "T11+ ZONE-KILL EXTRAS: when TRUE each kill also rolls aetheria at the T10 rate (2 pct x aetheria_drop_rate), made at tier 10.");
        public static ConfigProperty<double> chess_ai_start_time { get; private set; } = new(-1.0, "the number of seconds for the chess ai to start. defaults to -1 (disabled)");
        public static ConfigProperty<double> encounter_delay { get; private set; } = new(1800, "the number of seconds a generator profile for regions is delayed from returning to free slots");
        public static ConfigProperty<double> encounter_regen_interval { get; private set; } = new(600, "the number of seconds a generator for regions at which spawns its next set of objects");
        public static ConfigProperty<double> equipmentsetid_drop_rate { get; private set; } = new(1.0, "Modifier for EquipmentSetID drop rate, 1 being normal");
        public static ConfigProperty<double> fast_missile_modifier { get; private set; } = new(1.2, "The speed multiplier applied to fast missiles. Defaults to retail value of 1.2");
        public static ConfigProperty<double> hardcore_xp_multiplier { get; private set; } = new(0.05, "the number of vitae lost on death per level, for VPHardcore only");
        public static ConfigProperty<double> ignore_magic_armor_pvp_scalar { get; private set; } = new(1.0, "Scales the effectiveness of IgnoreMagicArmor (ie. hollow weapons) in pvp battles. 1.0 = full effectiveness / ignore all enchantments on armor (default), 0.5 = half effectiveness / use half enchantments from armor, 0.0 = no effectiveness / use full enchantments from armor");
        public static ConfigProperty<double> ignore_magic_resist_pvp_scalar { get; private set; } = new(1.0, "Scales the effectiveness of IgnoreMagicResist (ie. hollow weapons) in pvp battles. 1.0 = full effectiveness / ignore all resistances from life enchantments (default), 0.5 = half effectiveness / use half resistances from life enchantments, 0.0 = no effectiveness / use full resistances from life enchantments");
        public static ConfigProperty<double> luminance_modifier { get; private set; } = new(1.0, "Scales the amount of luminance received by players");
        public static ConfigProperty<double> lum_passup_mult { get; private set; } = new(0.5, "Scales the amount of luminance passed up in the chain");
        public static ConfigProperty<double> coin_clap_mult { get; private set; } = new(1.0, "Scales the amount of coins deposited during the clap command");
        public static ConfigProperty<double> coin_reward_mult { get; private set; } = new(1.0, "Scales the amount of coins earned through the Give emote");
        public static ConfigProperty<double> nether_resist_rating_scalar { get; private set; } = new(0.25, "Multiplier for nether resistance rating effectiveness. 1.0 = normal effectiveness, 0.25 = 75% less effective (default), 0.5 = half as effective");
        public static ConfigProperty<double> melee_max_angle { get; private set; } = new(0.0, "for melee players, the maximum angle before a TurnTo is required. retail appeared to have required a TurnTo even for the smallest of angle offsets.");
        public static ConfigProperty<double> mob_awareness_range { get; private set; } = new(1.0, "Scales the distance the monsters become alerted and aggro the players");
        public static ConfigProperty<double> pk_new_character_grace_period { get; private set; } = new(300, "the number of seconds, in addition to pk_respite_timer, that a player killer is set to non-player killer status after first exiting training academy");
        public static ConfigProperty<double> pk_respite_timer { get; private set; } = new(300, "the number of seconds that a player killer is set to non-player killer status after dying to another player killer");
        public static ConfigProperty<double> quest_lum_modifier { get; private set; } = new(1.0, "Scale multiplier for amount of quest luminance received by players.  Quest lum is also modified by 'luminance_modifier'.");
        public static ConfigProperty<double> quest_mindelta_rate { get; private set; } = new(1.0, "scales all quest min delta time between solves, 1 being normal");
        public static ConfigProperty<double> quest_xp_modifier { get; private set; } = new(1.0, "Scale multiplier for amount of quest XP received by players.  Quest XP is also modified by 'xp_modifier'.");
        public static ConfigProperty<double> rare_drop_rate_percent { get; private set; } = new(0.04, "Adjust the chance of a rare to spawn as a percentage. Default is 0.04, or 1 in 2,500. Max is 100, or every eligible drop.");
        public static ConfigProperty<double> spellcast_max_angle { get; private set; } = new(20.0, "for advanced player spell casting, the maximum angle to target release a spell projectile. retail seemed to default to value of around 20, although some players seem to prefer a higher 45 degree angle");
        public static ConfigProperty<double> trophy_drop_rate { get; private set; } = new(1.0, "Modifier for trophies dropped on creature death");
        public static ConfigProperty<double> unlocker_window { get; private set; } = new(10.0, "The number of seconds a player unlocking a chest has exclusive access to first opening the chest.");
        public static ConfigProperty<double> vendor_unique_rot_time { get; private set; } = new(300, "the number of seconds before unique items sold to vendors disappear");
        public static ConfigProperty<double> vitae_penalty { get; private set; } = new(0.05, "the amount of vitae penalty a player gets per death");
        public static ConfigProperty<double> vitae_penalty_max { get; private set; } = new(0.40, "the maximum vitae penalty a player can have");
        public static ConfigProperty<double> void_dot_duration_aug_effect { get; private set; } = new(0.1, "the scaling factor by which DoTs are scaled by aug levels");
        public static ConfigProperty<double> void_pvp_modifier { get; private set; } = new(0.5, "Scales the amount of damage players take from Void Magic. Defaults to 0.5, as per retail. For earlier content where DRR isn't as readily available, this can be adjusted for balance.");
        public static ConfigProperty<double> xp_modifier { get; private set; } = new(1.0, "scales the amount of xp received by players");
        public static ConfigProperty<double> xp_batch_window_seconds { get; private set; } = new(5.0, "collects xp into batches to send as groups of packets");
        public static ConfigProperty<double> melee_missile_aug_crit_modifier { get; private set; } = new(0.002, "the maximum crit damage bonus from melee and missile augs");
        public static ConfigProperty<double> finesse_attribute_multiplier { get; private set; } = new(1.5, "the multiplier applied to coordination for calculating finesse weapons attribute damage modifiers");
        public static ConfigProperty<double> light_attribute_multiplier { get; private set; } = new(1.0, "the multiplier applied to strength for calculating light weapons attribute damage modifiers");
        public static ConfigProperty<double> heavy_attribute_multiplier { get; private set; } = new(1.0, "the multiplier applied to strength for calculating heavy weapons attribute damage modifiers");
        public static ConfigProperty<double> twohanded_attribute_multiplier { get; private set; } = new(0.8, "the multiplier applied to strength for calculating two handed weapons attribute damage modifiers");
        public static ConfigProperty<double> missile_attribute_multiplier { get; private set; } = new(1.0, "the multiplier applied to coordination for calculating missile weapons attribute damage modifiers");
        public static ConfigProperty<double> crossbow_attribute_mod_factor { get; private set; } = new(0.011, "the attribute damage factor for a player's T11+ (weapon-scaled) crossbow used in a T11+ Zone Control zone (Zone Control on, not zone-locked): 1 + (coordination x missile_attribute_multiplier - 55) x this. Bows, every other crossbow (plain world, T10, Valley of Death, unstamped, zone-locked) and monsters use 0.008; atlatls and melee 0.011 (atlatls on strength). missile_attribute_multiplier applies to bows and crossbows, not atlatls. Default 0.011: about x1.37 per shot over 0.008 at T11+ coordination (~9,000; less at low coordination), about level with atlatls per second when coordination and strength are equal and missile_attribute_multiplier is 1. 0.008 restores the old behaviour; 0 removes the coordination bonus entirely; negative, above 1.0 or not a number is read as 0.008. Typos inside the range apply at once: 0.11 would give about 13.6x the bow factor's mod at T11+ coordination");
        public static ConfigProperty<double> new_life_aug_curve_pct { get; private set; } = new(0.0, "a value between 0 and 1 representing the amount of the new curve to apply. 0 means the old curve will be used, 1 means the new curve will be used, and 0.5 means the midpoint between the curves will be used.");
        public static ConfigProperty<double> life_aug_prot_tuning_constant { get; private set; } = new(0.0034597, "the tuning constant r used in the  (1.0 - (1.0 - r)^a) life aug scaling formula - controls the size of step for each augmentation, relative to remaining cap (0.0034597 means every 200 augs halves the remaining bonus)");
        public static ConfigProperty<double> life_aug_prot_max_bonus { get; private set; } = new(0.32, "the maximum bonus that the life aug scaling can approach at infinite augs - T8 protection spells provide 68% base, so a bonus above 32% makes it possible to achieve full protection");
        // Retired system's switch: since 2026-10-01 it gates only that system's own leftover code (PrestigeManager and its
        // callers). The endgame combat rules moved to zc_combat_rules_enabled.
        public static ConfigProperty<bool> prestige_systems_enabled { get; private set; } = new(true, "retired system's switch: gates only its own leftover code (tier boundaries, wisp/markers, kill/loot tier scaling - all inert below variation 1000). Endgame combat is zc_combat_rules_enabled.");

        // Zone Control endgame combat rules (owner 2026-10-01: moved off the retired system's switch, named for Zone
        // Control - T11 through T25 all use them). Gates the VARIATION-triggered paths of the %HP floor, the
        // attack-skill floor, vuln compression and monster damage-taken mitigation. Zone-authored stats
        // (percent_hp_base, vuln_cap, true_damage ...) work regardless.
        public static ConfigProperty<bool> zc_combat_rules_enabled { get; private set; } = new(true, "Zone Control endgame combat rules for monsters at variation 11+: the %HP floor (where it is the fallback), the attack-skill floor, vuln compression, crit compression (zc_crit_compress) and damage-taken mitigation. Zone-authored stats work regardless.");

        // No run and gun (owner 2026-11-23): see Player_Missile.cs LaunchMissile
        public static ConfigProperty<bool> missile_block_while_moving { get; private set; } = new(false, "if TRUE, a player's missile shot (bow, crossbow, atlatl, thrown weapon) is refused while a walk, run or strafe key is down (no run and gun); OFF = retail");

        // Crit compression (owner 2026-10-21): crits on Zone Control monsters follow a power curve set by the tier's
        // crit_damage_resist_rating row, instead of being divided by it - see Entity/CritCompression.cs
        public static ConfigProperty<bool> zc_crit_compress { get; private set; } = new(true, "if TRUE, a PLAYER's crit on a Zone Control monster (variation 11+) lands at the bigger of raw^p times a normal hit and the old Crit Damage Resist division, with p read from the monster's Crit Damage Resist so the stack its row was solved for still crits at zc_crit_target_ratio - never below today's crit, and at least zc_crit_floor_ratio times a normal hit (that floor capped at the target and at the un-resisted crit). Pets and monsters keep the old rule. Also needs zc_combat_rules_enabled. FALSE = Crit Damage Resist divides the crit as before (below BiS a crit can land under a normal hit).");
        public static ConfigProperty<double> zc_crit_target_ratio { get; private set; } = new(3.0, "the crit ratio the crit_damage_resist_rating rows were solved for (3 = the 2026-09-02 ruling, BiS crits at 3x a normal hit). Only read while zc_crit_compress is on; must stay what the rows were solved for. 1 or less = no compression (the old division).");
        public static ConfigProperty<double> zc_crit_floor_ratio { get; private set; } = new(1.5, "while zc_crit_compress is on: the smallest crit on a Zone Control monster, as a multiple of a normal hit (1.5 = half again). Never above zc_crit_target_ratio, and never above what the crit would do with no Crit Damage Resist. 0 = no floor.");

        // Percent-HP floor (owner 2026-10-01: an OPTION now, True Damage is the main mechanic)

        public static ConfigProperty<bool> zc_pcthp_enabled { get; private set; } = new(true, "master switch for the Zone Control percent-of-max-HP floor damage system. When on, variation>=zc_pcthp_min_variation monsters deal at least a %HP floor to player defenders.");
        public static ConfigProperty<long> zc_pcthp_min_variation { get; private set; } = new(11, "minimum Location.Variation a monster must have for the percent-HP floor damage system to apply. Values below 11 count as 11 (retail is never touched).");
        public static ConfigProperty<double> zc_pcthp_base { get; private set; } = new(0.0, "server-wide %HP floor for monsters at variation >= zc_pcthp_min_variation with no zone percent_hp_base, as a fraction of the player's max health (0.05 = 5%). 0 = off (owner 2026-10-01: %HP is an option - True Damage is the main mechanic; a zone opts in with percent_hp_base).");

        // True Damage defaults (owner 2026-10-01): a zone authors the amount (true_damage); these fill in what it leaves unset
        public static ConfigProperty<double> zc_true_damage_crit_mult { get; private set; } = new(2.0, "True Damage crit multiplier when the zone authors no crit_damage_rating. Crit Damage Resist shrinks only the bonus part.");
        public static ConfigProperty<double> zc_true_damage_variance { get; private set; } = new(0.15, "True Damage random +/- spread per hit when the zone authors no true_damage_variance (0.15 = +/-15%). 0 = the same amount every hit.");

        // Aug curves defaults (owner 2026-10-02): what a tier with aug_curves = 1 uses for any curve stat it leaves unset
        public static ConfigProperty<long> zc_aug_prot_start { get; private set; } = new(0, "aug curves: life augs where the protections curve starts (0 pct of the normal part removed).");
        public static ConfigProperty<long> zc_aug_prot_max { get; private set; } = new(10000, "aug curves: life augs where the protections curve reaches its cap.");
        public static ConfigProperty<double> zc_aug_prot_cap { get; private set; } = new(0.9, "aug curves: the most of the normal part life augs remove through protections (0.9 = 90 pct; never 1 - no immunity).");
        public static ConfigProperty<double> zc_aug_prot_bend { get; private set; } = new(1.0, "aug curves: protections curve shape (1 = straight line, <1 strong early, >1 late ramp).");
        public static ConfigProperty<long> zc_aug_armor_start { get; private set; } = new(0, "aug curves: item augs where the armor curve starts.");
        public static ConfigProperty<long> zc_aug_armor_max { get; private set; } = new(10000, "aug curves: item augs where the armor curve reaches its cap.");
        public static ConfigProperty<double> zc_aug_armor_cap { get; private set; } = new(0.9, "aug curves: the most of the normal part item augs remove through armor (0.9 = 90 pct; never 1).");
        public static ConfigProperty<double> zc_aug_armor_bend { get; private set; } = new(1.0, "aug curves: armor curve shape (1 = straight line).");
        public static ConfigProperty<double> zc_pcthp_tier_growth { get; private set; } = new(1.22, "geometric growth of the base floor per variation tier above zc_pcthp_min_variation. P = base * growth^(variation-min). 1.22 = +22% per tier (rising endgame that outpaces aug reduction).");
        public static ConfigProperty<double> zc_pcthp_boss_mult { get; private set; } = new(2.0, "multiplier applied to the %HP floor when the attacking monster is a boss (has PropertyBool.IsEmpowerSource).");
        public static ConfigProperty<double> zc_pcthp_crit_mult { get; private set; } = new(2.0, "multiplier applied to the %HP floor on a critical hit, so crits deal more than normal hits even when the floor dominates.");
        public static ConfigProperty<double> zc_pcthp_variance { get; private set; } = new(0.15, "random +/- spread applied to the %HP floor per hit so damage isn't identical every swing (0.15 = +/-15%). 0 = no variance (flat floor).");
        public static ConfigProperty<long> zc_pcthp_aug_threshold { get; private set; } = new(2000, "life-aug threshold: only life augs ABOVE this count reduce the %HP floor (effectiveAugs = max(0, lifeAugs - threshold)). the endgame is a fresh defensive climb from this baseline. Set to 2000 so the climb begins at 2k life augs; augs at or below 2000 give no relief on the floor.");
        public static ConfigProperty<double> zc_pcthp_reduction_cap { get; private set; } = new(0.95, "maximum fraction of the %HP floor that life augs can reduce, at infinite effective augs (0.95 = players always eat at least 5% of the floor).");
        public static ConfigProperty<double> zc_pcthp_reduction_r { get; private set; } = new(0.0002878, "tuning constant r in the floor's life-aug reduction curve cap*(1-(1-r)^effAugs). 0.0002878 ~= 90% of the cap reached by 8000 effective augs (~10k total).");
        public static ConfigProperty<long> zc_min_attack_skill { get; private set; } = new(75300, "attack-skill floor applied to variation>=zc_pcthp_min_variation monsters when they attack a player (melee/missile evade check). Ensures endgame mobs can land hits vs very high Effective Melee Defense. 75300 ~= reliably hits ~75k EMD. Set 0 to disable.");

        // Zone Control relief curves (2026-07-27, owner design): player-progression damage reduction applied to
        // AUTHORED endgame damage: life augs (incl. Triune) cut True Damage and the %HP floor; Damage Resist cuts
        // only the %HP floor; Crit Damage Resist cuts only the crit bonus. Each axis is a straight line:
        // 0% reduction at *_start, rising to *_cap (a fraction) at *_max, clamped at both ends; the axes
        // multiply. These are the server-wide defaults; zone stats relief_aug_*/relief_dr_*/relief_critdr_*
        // override them per zone. Supersedes the exponential zc_pcthp_aug_threshold/reduction_r/
        // reduction_cap trio (left defined but no longer read by the floor).
        public static ConfigProperty<long> zc_relief_aug_start { get; private set; } = new(2000, "life augs where relief begins on Zone Control monster damage (average T11 entrant sits here = 0% reduction).");
        public static ConfigProperty<long> zc_relief_aug_max { get; private set; } = new(10000, "life augs where the aug relief line reaches its cap.");
        public static ConfigProperty<double> zc_relief_aug_cap { get; private set; } = new(0.95, "maximum damage reduction from life augs (0.95 = 95% at zc_relief_aug_max; never immune).");
        public static ConfigProperty<long> zc_relief_dr_start { get; private set; } = new(400, "player Damage Resist rating where gear relief begins (normal T11 entrant ~400-600 = 0-9%).");
        public static ConfigProperty<long> zc_relief_dr_max { get; private set; } = new(1500, "player Damage Resist rating where the gear relief line reaches its cap.");
        public static ConfigProperty<double> zc_relief_dr_cap { get; private set; } = new(0.50, "maximum damage reduction from Damage Resist (0.50 = 50% at zc_relief_dr_max).");
        public static ConfigProperty<long> zc_relief_critdr_start { get; private set; } = new(50, "player Crit Damage Resist rating where crit-bonus relief begins (~50 = casual gear today).");
        public static ConfigProperty<long> zc_relief_critdr_max { get; private set; } = new(1000, "player Crit Damage Resist rating where the crit relief line reaches its cap.");
        public static ConfigProperty<double> zc_relief_critdr_cap { get; private set; } = new(0.50, "maximum reduction of the crit BONUS from Crit Damage Resist (at cap a 2x crit lands as 1.5x).");
        public static ConfigProperty<double> zc_relief_aug_bend { get; private set; } = new(1.0, "shape of the aug relief curve: relief = cap * t^bend (t = progress start->max). 1 = straight line, <1 = strong early relief tapering off, >1 = slow start ramping late.");
        public static ConfigProperty<double> zc_relief_dr_bend { get; private set; } = new(1.0, "shape of the Damage Resist relief curve (see zc_relief_aug_bend).");
        public static ConfigProperty<double> zc_relief_critdr_bend { get; private set; } = new(1.0, "shape of the Crit Damage Resist relief curve (see zc_relief_aug_bend).");

        // Zone Control monster vuln-defense system: compresses the vulnerability (Imperil) enchantment multiplier against variation>=zc_vuln_min_variation monsters so stacked vulns can't produce absurd damage. Only the vuln bonus is compressed; base damage, offensive augs, and weapon rending are untouched.
        public static ConfigProperty<bool> zc_vuln_enabled { get; private set; } = new(true, "master switch for the Zone Control monster vuln-compression system. When on, vulnerability (Imperil) enchantment multipliers against variation>=zc_vuln_min_variation monsters are compressed via a diminishing curve + cap. Together with zc_combat_rules_enabled it also gates the T11+ debuff compression (vuln / Imperil / void DoT bonuses), the DoT ticker, DoT Armor and the void-aug stamp on void DoTs.");
        public static ConfigProperty<long> zc_vuln_min_variation { get; private set; } = new(11, "minimum Location.Variation a monster must be spawned in for vuln compression to apply. Matches the v11 endgame convention. Values below 11 count as 11 (retail is never touched).");
        public static ConfigProperty<bool> zc_dot_spell_math { get; private set; } = new(true, "a player's void DoT on a Zone Control monster ticks as a spell hit (owner 2026-10-12): Slayer, Rend, Spell Armor Rend, Spell Armor, the rating rows and a crit rolled per tick, with the caster's side fixed at the cast. Off = the 2026-10-04 tick (DoT armor, no weapon card, no crit).");
        public static ConfigProperty<bool> zc_curse_damage_cut { get; private set; } = new(true, "a player's Destructive Curse on a Zone Control monster cuts everything that monster deals to players (owner 2026-10-13): by the zone stat curse_damage_cut, 25 pct when unset. Off = the Curse only deals its own damage.");
        public static ConfigProperty<long> zc_dot_cast_gesture { get; private set; } = new(0, "the cast gesture (a MotionCommand number) a player's hand-cast Corrosion / Corruption plays at a Zone Control monster (owner 2026-10-13). 0 = the spell's own gesture. 1073741874 = MagicThrowMissile. A number that is not a motion is ignored.");
        public static ConfigProperty<bool> zc_dot_direct { get; private set; } = new(true, "a player's hand-cast Corrosion / Corruption at a Zone Control monster lands like Destructive Curse (owner 2026-10-13): no bolt - it is on the target when the cast finishes, after a line-of-sight check and the usual resist roll. Corruption then lands on its one target only. Off = the retail bolts.");
        public static ConfigProperty<bool> zc_void_dot_home_clear { get; private set; } = new(true, "the moment a Zone Control monster gives up and turns back home, every void DoT on it (Corrosion, Corruption, Destructive Curse - any player, hand-cast or spread) comes off (owner 2026-10-17). Off = DoTs keep ticking while it walks home.");
        public static ConfigProperty<bool> zc_dot_landing_tick { get; private set; } = new(true, "a player's void DoT deals one tick the moment it lands on a Zone Control monster, instead of first damage at the next tick (owner 2026-10-13). Only for a DoT that is new on the monster from that caster - a re-cast that refreshes it deals none. Needs zc_dot_spell_math.");
        public static ConfigProperty<double> zc_void_weapon_lockout_seconds { get; private set; } = new(10.0, "seconds after a player's own void cast in which their melee and missile attacks are refused, in a Zone Control area (owner 2026-10-14). 0 = off, at most 600. Procs never start it; a weapon attack never locks void.");
        public static ConfigProperty<double> zc_void_war_lockout_seconds { get; private set; } = new(10.0, "seconds after a player's own void cast in which their war casts fail, in a Zone Control area (owner 2026-10-14; retail is 3-5 s, which still applies everywhere else and to war -> void). 0 = off (retail only), at most 600.");
        public static ConfigProperty<double> zc_dot_windup_speed { get; private set; } = new(1.0, "x the speed of the wind-up of a player's void DoT cast (Corrosion, Corruption, Destructive Curse) at a Zone Control monster (owner 2026-10-13). 1 = unchanged, about 3.6 s a cast against 1.7 s for a streak, which has no wind-up; about 5.8 = a 2.0 s cast. Never below 1.");
        public static ConfigProperty<double> zc_dot_recoil_seconds { get; private set; } = new(1.0, "seconds a player stays busy after a hand-cast Incantation void DoT (Corrosion, Corruption, Destructive Curse) at a T11+ Zone Control monster ends for any reason (landed, resisted, fizzled, out of range, target lost), before the next cast may start (owner 2026-11-02). Lower levels and caster items keep 1 s; PK players are unchanged (their recoil is the animation's length, not this flat wait). 1 = unchanged (the flat recoil every non-PK cast has); 0 = the next cast may start at once. Between 0 and 1; every other spell keeps 1 s. Needs zc_vuln_enabled and zc_combat_rules_enabled (the monster's compressed debuffs, from zc_vuln_min_variation up).");
        public static ConfigProperty<double> dot_tick_seconds { get; private set; } = new(5.0, "seconds between damage-over-time ticks (owner 2026-10-04). 5 = retail (the DoT ticks inside the 5 s heartbeat). Below 5, every T11+ Zone Control monster carrying a DoT gets its own ticker at this interval and each tick is scaled down to keep the same damage per second. Heals over time stay on the heartbeat. Players, pets and everything below T11 keep the retail heartbeat tick. Never faster than 0.5 s. Needs zc_vuln_enabled and zc_combat_rules_enabled.");
        public static ConfigProperty<double> void_dot_range_mult { get; private set; } = new(1.0, "cast range multiplier for every void curse cast on a MONSTER, any tier (Corrosion / Corruption / Destructive Curse / Festering / Weakening and lower levels), owner 2026-10-04. 1 = retail. Still capped at radar range (75 m).");
        public static ConfigProperty<double> void_curse_min_range { get; private set; } = new(0.0, "minimum cast range in metres for every void curse cast on a MONSTER, any tier (owner 2026-10-04: Destructive Curse's base range is very short). 0 = retail. Still capped at radar range (75 m).");
        public static ConfigProperty<double> zc_vuln_effectiveness { get; private set; } = new(0.35, "fraction of the vuln BONUS that lands against endgame monsters. effectiveVuln = 1 + (rawVuln - 1) * this. 0.35 = vulns are 35% as strong. 1.0 = uncompressed (vanilla). 0.0 = vulns do nothing.");
        public static ConfigProperty<double> zc_shield_max_block { get; private set; } = new(0.75, "most of the NORMAL part of a hit a player's shield can block against a Zone Control (T11+) monster's melee or missile attack, owner 2026-10-21. 0.75 = at least 25% of the normal damage gets through; True Damage is never blocked either way. Uncapped a geared shield blocked 98.8-99.4%. 1 = no cap. Retail / T10 monsters are never touched.");
        public static ConfigProperty<double> zc_vuln_cap { get; private set; } = new(1.5, "hard ceiling on the total vuln multiplier against endgame monsters, applied after the effectiveness compression. 1.5 = a monster can never take more than 1.5x damage from stacked vulns.");

        public static ConfigProperty<double> elemental_weakness_default_factor { get; private set; } = new(2.0, "default ELEMENTAL WEAKNESS multiplier used when a monster has PropertyInt.ElementalWeaknessMask set but no per-mob PropertyFloat.ElementalWeaknessFactor. 2.0 = the mob takes 2x damage from its weak element(s). Applied after mitigation as a relative reward for using the right element.");

        public static ConfigProperty<long> zonescale_bonus_currency_wcid { get; private set; } = new(0, "Zone Scaler: weenie class id of the CUSTOM TOKEN item injected onto corpses of zone-scaled mobs whose profile defines a bonus_currency amount. 0 = disabled (no token injected). Stack size = the profile's evaluated bonus_currency at the mob's tier.");


        // Zone Control master switch (owner 2026-08-23). ON = the T11-T25 ladder: gear resolves against the
        // per-tier Default layer, falling through to the LADDER constants (armour 1100 + 100/tier, core anchors
        // 1250 / 750, worn caps 2500 / 1500 / 2500). OFF = the FALLBACK set, which is T10 max-rolled gear
        // (armour 732, anchors 92 / 73, caps 92 / 73 / 211) - see ZoneFallback. Read live: flipping it re-resolves
        // every T11+ item on its next equip / login, both directions. Nothing authored in the zone store changes.
        public static ConfigProperty<bool> zonecontrol_enabled { get; private set; } = new(true, "master switch for Zone Control gear authoring. ON = the T11-T25 ladder (Defaults + ladder constants). OFF = the T10 max-rolled FALLBACK set for every zone-mutated item: armor level 732, core anchors 92/73, worn gear caps 92/73/211. Re-resolves existing items on equip/login.");

        // Zone Control monster damage-taken mitigation: multiplies ALL incoming damage (physical + magic) against variation>=min monsters by a
        // flat factor so endgame mobs are hard to kill via mitigation (not evasion). Rending-proof (applied after armor/resist). Read live.
        public static ConfigProperty<bool> zc_mob_dmg_taken_enabled { get; private set; } = new(true, "master switch for Zone Control monster damage-taken mitigation. When on, incoming damage against variation>=zc_mob_dmg_taken_min_variation monsters is scaled by zc_mob_dmg_taken_mult (bosses further by the boss factor).");
        public static ConfigProperty<long> zc_mob_dmg_taken_min_variation { get; private set; } = new(11, "minimum Location.Variation a monster must be spawned in for damage-taken mitigation to apply. Matches the v11 endgame convention. Values below 11 count as 11 (retail is never touched).");
        public static ConfigProperty<double> zc_mob_dmg_taken_mult { get; private set; } = new(0.25, "incoming-damage multiplier for endgame MINIONS. 0.25 = they take 25% of normal damage (4x effective HP). 1.0 = no mitigation. Lower = tankier. Read live per hit.");
        public static ConfigProperty<double> zc_mob_dmg_taken_boss_mult { get; private set; } = new(0.60, "EXTRA multiplier stacked on zc_mob_dmg_taken_mult for BOSSES (PropertyBool.IsEmpowerSource). 0.60 => boss takes mult*0.60 (e.g. 0.25*0.60 = 0.15 = ~6.7x effective HP). 1.0 = bosses same as minions.");
        public static ConfigProperty<double> zc_mob_dmg_taken_floor { get; private set; } = new(0.02, "hard minimum for the incoming-damage multiplier after all reductions, so mobs are never fully damage-immune. 0.02 = they always take at least 2% of normal damage.");

        // REMOVED 2026-07-30 (owner ruling): the v11_tier_* per-tier prestige scaling block
        // (v11_tier_enabled/_max/_hp_growth/_damage_rating_per_tier/_defense_per_tier/_attack_per_tier/
        // _vuln_per_tier) and v11_mob_dmg_taken_per_tier. It derived monster difficulty from the
        // variation NUMBER; Zone Control authors depth explicitly via per-variation Defaults instead.
        // It also never fired at the content variations (11-25) — GetTier is keyed on
        // PRESTIGE_VAR_OFFSET (1000) — while its descriptions claimed otherwise, which made it a live
        // trap for anyone tuning. Prestige keeps its own original linear HP/damage scaling.
        // See ZoneControl_Roadmap_2026-07-30.md §1.

        public static ConfigProperty<double> creature_variant_chance { get; private set; } = new(0.0001, "the chance that a creature variant (e.g. shiny) will spawn");
        public static ConfigProperty<double> siphon_lens_flawed_rate { get; private set; } = new(0.002, "drop rate for Flawed Siphon Lens in mundane roll (0.002 = ~1 in 1,000 kills)");
        public static ConfigProperty<double> siphon_lens_pristine_rate { get; private set; } = new(0.0008, "drop rate for Pristine Siphon Lens in mundane roll (0.0008 = ~1 in 2,500 kills)");
        public static ConfigProperty<double> siphon_lens_perfect_rate { get; private set; } = new(0.000333, "drop rate for Perfect Siphon Lens in mundane roll (0.000333 = ~1 in 6,000 kills)");
        public static ConfigProperty<bool> defense_scaling_melee_enabled { get; private set; } = new(false, "if TRUE, enables dynamic scaling for melee defense to prevent extreme evasion at high skill levels");
        public static ConfigProperty<bool> defense_scaling_missile_enabled { get; private set; } = new(false, "if TRUE, enables dynamic scaling for missile defense to prevent extreme evasion at high skill levels");
        public static ConfigProperty<bool> defense_scaling_magic_enabled { get; private set; } = new(false, "if TRUE, enables dynamic scaling for magic defense to prevent extreme evasion at high skill levels");
        public static ConfigProperty<double> defense_scaling_melee_agg { get; private set; } = new(0.75, "aggression factor for melee defense scaling (range 0.5-2.0, recommended: 0.75). Higher = lower evasion at high skills");
        public static ConfigProperty<double> defense_scaling_missile_agg { get; private set; } = new(0.75, "aggression factor for missile defense scaling (range 0.5-2.0, recommended: 0.75). Higher = lower evasion at high skills");
        public static ConfigProperty<double> defense_scaling_magic_agg { get; private set; } = new(1.75, "aggression factor for magic defense scaling (range 0.5-2.5, recommended: 1.75). Higher = lower evasion at high skills");
        public static ConfigProperty<bool> zc_low_tier_item_spell_resist { get; private set; } = new(true, "T11+ LOW-TIER PROC RESIST (owner 2026-10-06): when TRUE a monster Zone Control governs at variation 11+ ALWAYS resists a harmful PROC from gear below T11 - weapon Cast on Strike, jewelry and cloak procs. Hand-casts (any wand, bare hands) and gems are never affected. Shows the normal resist message; Overpower cannot land it. T11+ gear (ZcTier or WeaponAugScaleTier >= 11) lands normally; aetheria surges are exempt (no T11 aetheria exists). Retail variations never affected. See TierHitGate.BlockLowTierCast.");
        public static ConfigProperty<bool> zc_tier_hit_gate_enabled { get; private set; } = new(true, "T11+ HIT GATE: when TRUE a player's melee, missile and spell attacks MISS OUTRIGHT against a monster at variation 11+ unless their augmentation counters meet that tier's requirement (WeaponScalingTier MinWieldCreature / MinWieldAugs / MinWieldLife; the attack skills are never asked). All-or-nothing, no partial damage. Player -> monster only; monsters are never gated. Retail variations are never affected. Defaults TRUE since 2026-09-01 (owner): per-tier tuning depends on it - the gate, not the stat curve, is what guarantees a player cannot fight a tier they have not earned, so monster scaling only has to stay consistent with the aug ladder rather than track measured player power. Gates ONLY monsters Zone Control actually governs (ResolveForCreature), so ExemptFromZoneScaling still opts a vendor or quest NPC out.");

        // SET PIECES: how often a dropped armour piece gets an equipment set (EquipmentSetChance.RollsSetPiece). T7/T8 keep the retail table.
        public static ConfigProperty<double> zc_set_piece_chance_t9 { get; private set; } = new(0.50, "T9 LOOT: chance (0 to 1) that a dropped armour piece which can carry an equipment set gets one. 0.50 = 50 pct (before 2026-12-05 almost every T9 piece had a set: T9 profiles skipped the miss). 0 = no new set pieces, 1 = every eligible piece. Read when the item drops; items already dropped do not change. The loot profile's quality mod does not change it.");

        public static ConfigProperty<double> zc_set_piece_chance_t10 { get; private set; } = new(0.40, "T10 LOOT: chance (0 to 1) that a dropped armour piece which can carry an equipment set gets one. 0.40 = 40 pct (before 2026-12-05 about 46 pct: some T10 profiles always gave a set). 0 = no new set pieces, 1 = every eligible piece. Read when the item drops; items already dropped do not change. The loot profile's quality mod does not change it.");
        public static ConfigProperty<double> zc_set_piece_chance { get; private set; } = new(0.34, "T11+ LOOT: chance (0 to 1) that a dropped armour piece which can carry an equipment set gets one. 0.34 = 34 pct (the default; set it live, for example 0.25). 0 = no new set pieces, 1 = every eligible piece. Changes nothing else about the drop. Read when the item drops; items already dropped do not change. The loot profile's quality mod does not change it (before 2026-12-05 a profile with quality above the miss share always gave a set).");
        // T11+ RARES (owner 2026-10-08). A T11+ kill can upgrade ONE item of its own loot to a rare - no new item class. Two tiers, each
        // with its own odds; 0 = that tier is off, which is how both ship. All five are read live on every eligible kill, so a rate can
        // be tuned from the audit log without a restart. The odds were set from 20 characters farming around the clock at 300 kills an
        // hour (4,320,000 kills a month): 864000 gives about 5 Pristine a month, 2160000 about 2 Ascendant.
        public static ConfigProperty<long> zc_rare_pristine_odds { get; private set; } = new(0, "T11+ RARES, Pristine tier: 1 in N kills upgrades one item of the kill's loot to a Pristine item - max rolls for the tier it dropped in, never grows. 0 = off. 864000 is about 5 a month for 20 characters farming around the clock at 300 kills an hour.");
        public static ConfigProperty<long> zc_rare_ascendant_odds { get; private set; } = new(0, "T11+ RARES, Ascendant tier: 1 in N kills upgrades one item of the kill's loot to an Ascendant item - max rolls for a tier zc_rare_ascendant_tier_bonus above the tier it dropped in (never past tier 25), fixed for good, wielded with the requirements of the tier it dropped in. 0 = off. 2160000 is about 2 a month for 20 characters farming around the clock at 300 kills an hour.");
        public static ConfigProperty<long> zc_rare_ascendant_tier_bonus { get; private set; } = new(1, "T11+ RARES: how many tiers above the tier it dropped in an Ascendant item is made at, never past tier 25 (1 = a tier 11 kill gives a tier 12 item). Read when the item drops; items already dropped do not change. 0 = the tier it dropped in.");
        public static ConfigProperty<double> zc_rare_odds_one_tier_below { get; private set; } = new(0.40, "T11+ RARES: share of the rare odds kept when the killer farms ONE tier below the highest tier they qualify for that has a zone (0.40 = 40 pct of the normal chance). 1 = no penalty.");
        public static ConfigProperty<double> zc_rare_odds_two_tiers_below { get; private set; } = new(0.10, "T11+ RARES: share of the rare odds kept when the killer farms TWO tiers below the highest tier they qualify for that has a zone. Three or more tiers below never rolls a rare.");

        // T11+ RARES, exchange and bags (owner 2026-12-11, docs/RARE_EXCHANGE_PLAN.md). The Lugian Aetheria Hammer breaks rares
        // down into Sunforged Filings, the Sunforge Steward sells commissions for Filings, and a commission double-clicked makes a
        // new rare at the redeemer's own tier. Every fee is taken from banked pyreals first, then pyreal coins.
        // rare_filings_per_ingot and rare_smelt_fee DELETED 2026-12-17 (owner: no Sunforger, no Ingots; never on production).
        // Any stored config row is an ignored orphan.
        public static ConfigProperty<bool> rare_exchange_enabled { get; private set; } = new(true, "T11+ RARES exchange: master switch for breaking rares down with the Lugian Aetheria Hammer and redeeming commissions. FALSE = both refuse. The Steward's vendor list itself is ordinary vendor stock.");
        public static ConfigProperty<long> rare_filings_per_pristine { get; private set; } = new(1, "T11+ RARES exchange: Sunforged Filings a Pristine item breaks down into.");
        public static ConfigProperty<long> rare_filings_per_ascendant { get; private set; } = new(3, "T11+ RARES exchange: Sunforged Filings an Ascendant item breaks down into.");
        public static ConfigProperty<long> rare_breakdown_fee_pristine { get; private set; } = new(0L, "T11+ RARES exchange: pyreals to break down a Pristine item (Lugian Aetheria Hammer). 0 = free.");
        public static ConfigProperty<long> rare_breakdown_fee_ascendant { get; private set; } = new(0L, "T11+ RARES exchange: pyreals to break down an Ascendant item (Lugian Aetheria Hammer). 0 = free.");
        public static ConfigProperty<long> rare_commission_fee_pristine { get; private set; } = new(500_000_000L, "T11+ RARES exchange: pyreals to redeem a Pristine commission (double-click it). 0 = free.");
        public static ConfigProperty<long> rare_commission_fee_ascendant { get; private set; } = new(2_000_000_000L, "T11+ RARES exchange: pyreals to redeem an Ascendant commission (double-click it). 0 = free.");
        public static ConfigProperty<long> rare_bag_max_uses { get; private set; } = new(2, "T11+ RARES: salvage bags a rare can take in its life. Only the bags that swap properties (Bag of Exchange, Alteration, Reforging) work on a rare, and every new property lands at its maximum. 0 = rares refuse every bag.");
        public static ConfigProperty<long> rare_bag_fee { get; private set; } = new(250_000_000L, "T11+ RARES: pyreals per salvage bag used on a rare, on top of the bag. 0 = free.");

        // TIER DIP (owner 2026-10-24, locked): a T11+ kill is worth less to a player hunting below their own (aug-based) tier -
        // credit = max(floor, 1 - step x tiers below), 1 at or above own tier, never applied below T11. Scales Prestige Coins per
        // kill, kill-task credit and bounty kills; kill XP / luminance only when zc_tier_dip_xp_enabled is on. Read live. See TierRewardScale.
        public static ConfigProperty<bool> zc_tier_dip_enabled { get; private set; } = new(true, "TIER DIP: when TRUE a T11+ Zone Control kill made BELOW the killer's own tier (highest tier they can hit that has an enabled zone) gives less credit - Prestige Coins per kill, kill-task credit and bounty kills (XP / luminance only with zc_tier_dip_xp_enabled). FALSE = full credit everywhere. See /tierdip.");
        public static ConfigProperty<double> zc_tier_dip_step { get; private set; } = new(0.15, "TIER DIP: credit lost per tier hunted below your own tier (0.15 = 100 / 85 / 70 / 55 pct ...). 0 = no cut.");
        public static ConfigProperty<double> zc_tier_dip_floor { get; private set; } = new(0.0, "TIER DIP: the lowest credit a kill can fall to however far below your tier it is (0 = a kill far enough below gives nothing, 0.25 = never under 25 pct).");

        // PRESTIGE COINS PER KILL (owner 2026-10-24, locked): every T11+ Zone Control kill banks coins for the TOP DAMAGER (a pet's
        // owner) only: zone value x their tier-dip credit. Zone value = base at T11, x tier step for every tier above. Fractions are
        // carried on the character (PropertyFloat.PrestigeCoinFraction). Read live. See TierRewards / TierRewardScale.ZoneValue.
        public static ConfigProperty<double> zc_pcoin_kill_base { get; private set; } = new(0.05, "PRESTIGE COINS PER KILL: coins a T11 Zone Control kill banks for the top damager (or a pet's owner) before the tier dip - 0.05 = one coin per 20 kills. Fractions carry over on the character. 0 = off.");
        public static ConfigProperty<double> zc_pcoin_kill_tier_step { get; private set; } = new(1.20, "PRESTIGE COINS PER KILL: each zone tier above T11 is worth this much more per kill than the tier below it (1.20 = +20 pct per tier: T12 0.060, T13 0.072 at a 0.05 base).");

        // STAFF KILL RATES (2026-11-26): how long the hourly history in kill_rate_hour is kept. See KillRateHistory.
        public static ConfigProperty<long> kill_rate_history_days { get; private set; } = new(365, "STAFF KILL RATES: days of hourly kill rate history kept in the shard table kill_rate_hour (older rows are deleted once a day). 0 = keep everything.");

        // PRESTIGE COIN KILL CAP (falloff 2026-11-01; steps per coin hour 2026-11-17): a character's T11+ Zone Control coin kills
        // are counted per coin hour (60 minutes from their first coin kill; the next kill after it ends starts a new one). Of the
        // kills in an hour, the first zc_kill_cap_start pay in full; then every zc_kill_cap_interval kills the share is cut by
        // zc_kill_cap_reduction (each step keeps 1 - reduction of the step before), and past zc_kill_cap_max (when set) nothing is
        // paid until the hour ends. Defaults: kills 1-375 full, then 50 pct less every 75 kills (376-450 half, 451-525 a quarter,
        // 526-600 an eighth ...) with no stop - an hour can never pay more than 450 kills' worth (375 + 75). Prestige Coins only:
        // XP, loot, kill tasks and bounties are untouched. Counted in full-value kills (a below-tier kill counts as its tier-dip
        // credit), one count per character across every zone and tier. The Zone Control stats pcoin_falloff_kills_per_hour (the
        // zone's start; stretches the interval and max with it; 0 = off there) and pcoin_falloff_mult (the share each step keeps
        // there, 1 - reduction) re-tune it per zone or tier Default. Read live. See TierRewardScale.FalloffKill / TierRewards.
        public static ConfigProperty<double> zc_kill_cap_start { get; private set; } = new(375.0, "PRESTIGE COIN KILL CAP: kills a character can make in a coin hour (60 minutes from their first coin kill) at the full Prestige Coin rate - a kill below their own tier counts as its tier-dip credit. Past it the share is cut by zc_kill_cap_reduction every zc_kill_cap_interval kills. 0 = no kill cap, except in a zone whose Default authors pcoin_falloff_kills_per_hour above 0 (stretched from 375). A zone or tier Default can move it with the Zone Control stat pcoin_falloff_kills_per_hour, which stretches the interval and max with it. (Was zc_pcoin_falloff_kills_per_hour; the old name still works.)");
        public static ConfigProperty<double> zc_kill_cap_reduction { get; private set; } = new(0.5, "PRESTIGE COIN KILL CAP: how much of the share is cut at each interval past zc_kill_cap_start - each step keeps 1 minus this of the step before (0.5 = 50 pct less each time: 50, 25, 12.5 pct ...; 0.25 = 75, 56.25, 42.2 pct ...; 0 = full pay, up to zc_kill_cap_max if set; 1 = nothing past the start). (Replaces zc_pcoin_falloff_mult, the share kept: a stored value of it loads once as 1 - share.) A zone or tier Default can re-tune it with the Zone Control stat pcoin_falloff_mult, the share kept (1 - this).");
        public static ConfigProperty<double> zc_kill_cap_interval { get; private set; } = new(75.0, "PRESTIGE COIN KILL CAP: kills in each step past zc_kill_cap_start; each new step cuts the share by zc_kill_cap_reduction (75 = 50 pct less every 75 kills at a 0.5 reduction). 0 = one step: every kill past the start pays 1 - zc_kill_cap_reduction up to zc_kill_cap_max.");
        public static ConfigProperty<double> zc_kill_cap_max { get; private set; } = new(0.0, "PRESTIGE COIN KILL CAP: optional hard stop - kills past this many in a coin hour pay no Prestige Coins until the hour ends. 0 = no stop: the steps keep falling (with the defaults an hour never pays more than 450 kills' worth either way; a stop at 750 makes it 447.66).");

        // KILL-TASK CREDIT ON T11+ ZONE KILLS (owner 2026-10-24, locked): only for monsters Zone Control governs at T11+ - every other kill keeps
        // the stock kill-task code. Taggers get a full kill, non-damaging fellowship / Zone Share sharers the fellowship share, everyone x their
        // own tier-dip credit; progress is decimal and saved on the character (PropertyString.KillTaskFractions). See TierRewards.
        public static ConfigProperty<bool> zc_tier_dip_xp_enabled { get; private set; } = new(false, "TIER DIP for kill XP and luminance: when TRUE each player's share of a T11+ Zone Control kill's XP and luminance (killer, fellows and Zone Share members alike) is also multiplied by their tier-dip credit. FALSE (default) = XP and luminance are never cut. Coins and kill tasks follow zc_tier_dip_enabled alone.");
        // T10 DIP (owner 2026-12-03, "option A"): a T11+ player's kill XP and luminance from any kill that is NOT a T11+ Zone
        // Control kill (T10 and lower content) shrink by step x (own tier - 10), counting the own tier no higher than max_tier
        // (T11 keeps 90 pct, T15 and up 50 pct at the defaults). Each fellow / Zone Share member is cut by their OWN tier on the
        // share they receive; a member below T11 takes the KILLER's cut instead, so a sub-T11 mule cannot collect uncut shares.
        // Read live. See TierRewardScale.BelowZoneCredit.
        public static ConfigProperty<bool> zc_t10_dip_enabled { get; private set; } = new(false, "T10 DIP: when TRUE a T11+ player's kill XP and luminance from kills in T10 landblocks (Thaelaryn Island plus zc_t10_dip_extra_landblocks, variations 0-10; never rifts, other world content or T11+ zones) are cut by a growing step for each tier their own tier is above T10 (see zc_t10_dip_step; counted up to zc_t10_dip_max_tier). Fellowship and Zone Share shares are cut by the receiver's own tier; a receiver below T11 takes the killer's cut. FALSE (default) = no cut. See /tierdip.");
        public static ConfigProperty<double> zc_t10_dip_step { get; private set; } = new(0.03, "T10 DIP: the cut grows by this much more with each tier above T10: cut = step x n(n+1)/2 with n = own tier - 10 (0.03 = T11 keeps 97 pct, T12 91, T13 82, T14 70, T15 55; 0.02 = 98, 94, 88, 80, 70). 0 = no cut.");
        public static ConfigProperty<long> zc_t10_dip_max_tier { get; private set; } = new(15, "T10 DIP: the highest own tier the cut counts - players above it are cut as if they were this tier (15 = never more than a 45 pct cut at a 0.03 step). Below 11 = no cut.");
        public static ConfigProperty<string> zc_t10_dip_extra_landblocks { get; private set; } = new("", "T10 DIP: extra T10 landblocks off Thaelaryn Island whose kills the T10 dip also cuts, as hex landblock ids separated by commas or spaces (for example 01C9,EAE5). Empty (default) = Thaelaryn Island only.");
        // KILL LUMINANCE PER ZONE (owner 2026-12-06, 2026-12-28): in a zone whose kill luminance is off, a player with the augs and
        // Enlightenment for it (TierHitGate.RewardTier) banks no luminance from kills - their own share or a fellow's / Zone Share share -
        // and passes none of that up. Those kills still pay their fellows the usual share. This is the default for zones that have no
        // switch of their own (/zonecontrol luminance): zones above this tier are off. Read live. See LumBankRule.
        public static ConfigProperty<long> zc_lum_bank_max_tier { get; private set; } = new(15, "KILL LUMINANCE BY TIER: zones above this tier pay no kill luminance to players with the augs and Enlightenment for the first tier above it (15 = T16; their own kills, fellowship and Zone Share shares; none of it passes up). Fellows without them still get their usual share. Kills in lower zones, quests, items, allegiance pass-up and transfers pay as normal. 15 = zones T16 and up are off. 0 = no zone is off by itself. One zone can be switched on or off on its own: /zonecontrol luminance <zone> on|off|auto. See /tierdip.");
        public static ConfigProperty<bool> zc_kt_decimal_credit_enabled { get; private set; } = new(true, "T11+ KILL TASKS: when TRUE a kill of a T11+ Zone Control monster gives decimal kill-task credit - full for anyone who damaged it (pets count for the owner), the fellowship share for fellows / Zone Share members who did not, everyone x their tier-dip credit; capped at the task target, shown with decimals. FALSE = the stock kill-task rules for every kill. Other kills always use the stock rules.");

        // ITEM BOUNTIES (owner 2026-11-10, ItemBounties.cs; Bounty Ledger rework 2026-11-12): a bounty ITEM used on the player's
        // Bounty Ledger (item_bounty_ledger_wcid) starts in the character's lowest free bounty slot, #1 to #item_bounty_max_active;
        // the ledger opens as a book showing every bounty and its progress. Only that character's own kills in the bounty's tier or higher (or,
        // for a region bounty, in its region below T11) count; the reward is paid automatically. Confirmations are the same thing done
        // again (the same /bounty abandon, or a second use), never a popup: custom clients may not show popups. The rework replaced item_bounty_slots
        // ('rings,bracelets') with item_bounty_max_active. The LEDGER GROWS (owner 2026-12-04): one more slot at each step of
        // item_bounty_ledger_growth, counted per character from the last time their ledger grew, up to 10 slots in all. Each step
        // is a QUEST (owner 2026-12-04): the Projection of Silas (item_bounty_silas_wcid), seen only by that player, brings it and
        // comes back with the slot once it is done.
        // STACKS (owner 2026-12-04, fixed for CraftTool bounties 2026-12-05): bounty items stack to 1,000, one set of terms per stack;
        // at a character's first login the bounties it carries are combined into stacks, once (item_bounty_restack_at_login).
        public static ConfigProperty<bool> item_bounty_enabled { get; private set; } = new(true, "ITEM BOUNTIES: when TRUE a bounty item can be started (used on the Bounty Ledger; with ledgers off, double-clicked twice), bounties going count kills and pay out, and bounties drop from monsters. FALSE = starting is refused, no kill counts, nothing is paid out and no bounty drops from monsters (T11+ or regions); bounties already going are kept and resume when it is turned back on.");
        public static ConfigProperty<long> item_bounty_max_active { get; private set; } = new(4, "ITEM BOUNTIES: how many bounties a character can have going at once (slots #1 to #N), 1 to 10, before their Bounty Ledger grows (item_bounty_ledger_growth adds its slots on top, up to 10 in all). Lowering it never removes a bounty already going - it keeps counting and paying out - but no new one starts until the character is under the new cap.");
        public static ConfigProperty<string> item_bounty_ledger_growth { get; private set; } = new("100,500,1500,4000,10000,25000", "ITEM BOUNTIES: the Bounty Ledger grows one more bounty slot at each step, on top of item_bounty_max_active, up to 10 slots in all. Each step is a quest from the Projection of Silas (item_bounty_silas_wcid): he comes at a character's first completed bounty with the quest for the next slot, and once it is done he comes back with the slot and the next quest. Each number is how many bounties a character must complete for their next slot, counted from the moment Silas gives that quest - not in all: with the default, 100 completed bounties grow the 5th slot, then 500 more the 6th, 1,500 more the 7th, 4,000 more the 8th, 10,000 more the 9th and 25,000 more the 10th (41,100 in all). Later steps weigh more because each slot grown lets a player complete bounties faster: counted per slot held while earning it, each step takes at least twice the hunting of the one before. Comma-separated whole numbers above 0, without thousands separators; at most 9 steps are read. Empty = the ledger doesn't grow; an entry that isn't such a number stops it growing too, and is logged. Slots already grown are always kept, and so is each character's count toward the next one. A step lowered below a character's count is done at their next completed bounty. Edit: /modifystring item_bounty_ledger_growth 100,500,1500,4000,10000,25000");
        public static ConfigProperty<long> item_bounty_silas_wcid { get; private set; } = new(98760485, "ITEM BOUNTIES: the Projection of Silas's weenie (Database/Updates/World/2026-12-04-00-Projection-Of-Silas.sql), who brings each Bounty Ledger growth quest (item_bounty_ledger_growth) to one player: only that player can see him or use him. He appears at a character's next completed bounty with the quest for their next slot, follows them (across portals and logins) until they double-click him, then leaves; when the quest is done he comes back and follows them until they double-click him again, and their ledger grows. 0 (or a weenie missing from the world database) = no projection: the same quests start and the same slots grow at once, told by chat.");
        public static ConfigProperty<long> item_bounty_confirm_seconds { get; private set; } = new(60, "ITEM BOUNTIES: how long a confirmation stays open - typing the same /bounty abandon <#> again, and the second use that starts a bounty without a ledger, or on the ledger while standing below its tier, in another region, or where the tier dip leaves its kills nothing. After this the request expires and nothing changes. 10 to 600.");
        public static ConfigProperty<long> item_bounty_ledger_wcid { get; private set; } = new(98760483, "ITEM BOUNTIES: the Bounty Ledger's weenie (a Book; Database/Updates/World/2026-11-12-00-Bounty-Ledger.sql). A bounty used on the ledger starts; the ledger opens as a book with a page per bounty and its progress, and its description lists them. One is handed to any player with bounties and no ledger (when a bounty is used, and at login). 0 = no ledgers: a bounty is started with two double-clicks. Bounties a player carries switch over at their next login.");
        public static ConfigProperty<bool> item_bounty_restack_at_login { get; private set; } = new(true, "ITEM BOUNTIES: when TRUE, the bounties a character carries with the very same terms (target, tier, kill count, reward, place and name) are combined into stacks of up to 1,000 at its first login with this on - once per character: the ones carried from before bounties stacked were each a stack of 1. A bounty joins the first stack with the same terms and room for all of it, in the order the pack shows (the main pack, then each side pack); bounties with different terms are never combined, and nothing outside the character's packs (a house chest) is touched. It is done in the database in one step before the character loads - all of it or, if anything there changed meanwhile, none of it, tried again at the next login - and the player is told a few seconds after logging in. FALSE = bounties stay as they are carried; players can still drag them together, and a character not combined yet is combined at its first login after this is turned back on.");

        public static ConfigProperty<string> nolog_landblocks { get; private set; } = new("", "Overrides for the no-log landblock list (log out here, log back in at your lifestone). Comma-separated tokens, each [-]HEX[:base|all|<variation>] - e.g. \"016C:11, 0007:all, -0002\". A bare token or one starting '+' ADDS; one starting '-' SUPPRESSES, including entries from the built-in retail list. Variation omitted means base only; 'all' means base and every variation. Edit with /nolog rather than by hand.");
        public static ConfigProperty<bool> tiered_dungeons_enabled { get; private set; } = new(false, "TIERED DUNGEONS master switch (owner 2026-10-09). ON = a registered retail dungeon (the Colosseum, 0x00AF-0x00B4) can also be entered as a per-tier copy at variation 11+, built in memory from the retail spawn rows, with its own tier-tagged locks, timers and events. OFF = no tier copy is built or entered; a copy that is already occupied keeps its own tagged state and can still pay out. Retail (variation null) is never touched either way.");
        public static ConfigProperty<string> tiered_dungeon_tiers { get; private set; } = new("", "Tiers whose tiered dungeon copy exists, e.g. '11' or '11-15' or '11,13'. Empty = none. Each tier also needs its own Zone Control zone on the dungeon landblocks, or monsters spawn with retail stats.");
        public static ConfigProperty<string> tiered_dungeon_pay_table { get; private set; } = new("9:1,10:1,11:1,12:1,13:1,14:1,15:1,16:1,17:1,18:1", "Tiered Colosseum reward per claim: furthest room finished -> count of the reward item (room:count, comma separated; rooms are matched exactly, unlisted rooms pay nothing). With tiered_dungeon_reward_wcid 0 the counts are T11 Prestige Coins and each tier above T11 pays zc_pcoin_kill_tier_step times the tier below.");
        public static ConfigProperty<string> tiered_dungeon_pay_percents { get; private set; } = new("100,0,0", "Tiered Colosseum pay percent by how far the copy is below a player's tier: at tier, one below, two below. Further below pays nothing. A higher-tier helper lowers everyone's percent the same way, counted one tier kinder. Counts are rounded down, so with a count of 1 anything under 100 pays nothing.");
        public static ConfigProperty<long> tiered_dungeon_reward_wcid { get; private set; } = new(867530128, "Tiered Colosseum reward item given by the Arena Arbitrator (867530128 = QB Stipend), the same count on every tier. 0 = bank Prestige Coins instead, scaled by tier.");
        public static ConfigProperty<long> tiered_dungeon_reward_charges { get; private set; } = new(3, "Tiered Colosseum reward charges an account can hold, shared by its characters and all tiers; one claim spends one. Range 1-20. Runs themselves are unlimited.");
        public static ConfigProperty<double> tiered_dungeon_reward_refill_hours { get; private set; } = new(8, "Tiered Colosseum: hours for an account to regain one reward charge. Not a positive number = 8.");
        public static ConfigProperty<bool> tiered_dungeon_retail_resists { get; private set; } = new(true, "Tiered Colosseum (owner 2026-12-12): ON = arena monsters in a tier copy keep their own retail resists and armor-vs-type (golems, elementals, gromnies and so on resist and fear different damage types), ignoring the zone's resist_* and armor_vs_* stats. OFF = the zone's values apply, as in every other T11+ zone. Read per hit, so a change applies at once. Nothing outside the Colosseum tier copies is affected.");
        public static ConfigProperty<double> tiered_dungeon_room_health_ramp { get; private set; } = new(1.8, "Tiered Colosseum room ramp: monster health multiplier in the LAST room (18), rising in a straight line from x1 in the first room of a run (6). On top of the copy's own zone max_health. Stamped at spawn, so it applies to monsters spawned after a change. 1 = off. Range 0.1-10.");
        public static ConfigProperty<double> tiered_dungeon_damage_mult { get; private set; } = new(3.0, "Tiered Colosseum: how many times harder arena monsters hit than the same tier's zone numbers (everything they deal to players). Multiplies the zone/tier monster_damage_mult, so do not also set monster_damage_mult on a Colosseum zone. The room damage ramp stacks on top. Read live. 1 = same as the tier. Range 0.1-10; anything else = 1.");
        public static ConfigProperty<double> tiered_dungeon_room_damage_ramp { get; private set; } = new(1.0, "Tiered Colosseum room ramp: multiplier on everything a monster deals to players in the LAST room (18), rising in a straight line from x1 in the first room of a run (6). Stacks with tiered_dungeon_damage_mult, the zone's monster_damage_mult and per-monster damagemult. Read live. 1 = off (launch value: raise after deaths per room are logged). Range 0.1-10.");
        public static ConfigProperty<double> tiered_dungeon_min_room_tag_share { get; private set; } = new(0.25, "UNUSED since 2026-12-12: Tiered Colosseum rooms are credited when a player takes the room's exit portal, as in retail. Kept only so a stored value still loads.");
        // PERSONAL LIFESTONE (owner 2026-11-14): a carried item that raises an owner-only lifestone in front of the player for a
        // short time. See Player_PersonalLifestone.cs. All read live.
        public static ConfigProperty<bool> personal_lifestone_enabled { get; private set; } = new(true, "PERSONAL LIFESTONE: when FALSE the Personal Lifestone item refuses to work. Stones already standing still fade on their own.");
        public static ConfigProperty<long> personal_lifestone_cooldown_seconds { get; private set; } = new(72000, "PERSONAL LIFESTONE: real-time cooldown in seconds after a stone is raised (72000 = 20 hours; used within 0 - 31536000, one year). Per character, keeps running while logged out. Spent only when a stone actually appears.");
        public static ConfigProperty<long> personal_lifestone_lifetime_seconds { get; private set; } = new(120, "PERSONAL LIFESTONE: how long a raised stone stands before it deletes itself, in seconds (used within 1 - 86400, one day). An attune or tie made on it stays after it fades.");
        public static ConfigProperty<string> personal_lifestone_excluded_landblocks { get; private set; } = new("", "PERSONAL LIFESTONE: areas where the item cannot be used, on top of the built-in list (housing, apartments, Marketplace, jail, arenas). Comma-separated tokens, each [-]HEX[:base|all|<variation>] - the same grammar as nolog_landblocks. A '-' token removes a built-in entry. Variation omitted = base only; 'all' = base and every variation. The most specific token wins (a variation's or base's token beats an 'all' token; at one scope '-' beats '+'). Edit with /plstone rather than by hand.");
        public static ConfigProperty<bool> personal_lifestone_block_nolog_areas { get; private set; } = new(true, "PERSONAL LIFESTONE: when TRUE every no-log area (the /nolog list) also blocks the item.");
        public static ConfigProperty<bool> personal_lifestone_block_t10_vod { get; private set; } = new(false, "PERSONAL LIFESTONE: optional, OFF by default (owner 2026-11-19). When TRUE Thaelaryn Island (T10, LandblockCollections.ThaelarynIslandLandblocks) and the Valley of Death (ValleyOfDeathLandblocks) block the item in EVERY variation. FALSE = allowed there. A '-' token in personal_lifestone_excluded_landblocks still lifts one landblock. Toggle with /plstone t10vod on|off.");
        public static ConfigProperty<bool> personal_lifestone_block_dungeons { get; private set; } = new(false, "PERSONAL LIFESTONE: when TRUE the item only works outdoors - any indoor/dungeon cell refuses it. A landblock token in personal_lifestone_excluded_landblocks still blocks outdoors too.");

        public static ConfigProperty<string> content_folder { get; private set; } = new("Content", "for content creators to live edit weenies. defaults to Content folder found in same directory as ACE.Server.dll");
        public static ConfigProperty<long> content_template_export_wcid_start { get; private set; } = new(78790000, "@export-template / @et / @ed template: first wcid of the TEMPORARY export staging block. Automatic ids come only from [start, end] (the 7879 prefix; 7878 stays hand-authored), and @id / @import-sql / @import-json refuse a wcid inside it unless the word force is added. See docs/WCID_ALLOCATION_7878.md.");
        public static ConfigProperty<long> content_template_export_wcid_end { get; private set; } = new(78799999, "@export-template: last wcid of the export staging block (inclusive). Raise it when the block is used up; the tool never wraps around.");
        public static ConfigProperty<bool> content_template_export_auto_import { get; private set; } = new(true, "@export-template / @et: load the exported SQL straight into ace_world and drop the weenie from the cache, so it can be spawned at once with @ci / @create. Only exports inside the staging block are loaded; an explicit id outside it is loaded only with --force, so an overwrite cannot silently replace real content. A replaced weenie is always backed up to sql/weenies-backup first (restore with @import-template-backup).");
        public static ConfigProperty<bool> content_template_export_auto_discord { get; private set; } = new(true, "@export-template / @et: also send the exported file to the Discord exports channel, as @ed template does. Skipped when no exports channel is configured.");
        public static ConfigProperty<long> content_template_export_next_wcid { get; private set; } = new(0, "@export-template: persisted high-water mark, the next wcid an automatic export may hand out. Advanced and written to the shard database BEFORE each file is produced, so two exports made before either SQL file is loaded (the database still shows both ids free) can never receive the same id. Reset to 0 (or the block start) only when moving the block.");
        public static ConfigProperty<string> dat_older_warning_msg { get; private set; } = new("Your DAT files are incomplete.\nThis server does not support dynamic DAT updating at this time.\nPlease visit https://emulator.ac/how-to-play to download the complete DAT files.", "Warning message displayed (if show_dat_warning is true) to player if client attempts DAT download from server");
        public static ConfigProperty<string> dat_newer_warning_msg { get; private set; } = new("Your DAT files are newer than expected.\nPlease visit https://emulator.ac/how-to-play to download the correct DAT files.", "Warning message displayed (if show_dat_warning is true) to player if client connects to this server");
        public static ConfigProperty<string> popup_header { get; private set; } = new("Welcome to Asheron's Call!", "Welcome message displayed when you log in");
        public static ConfigProperty<string> popup_welcome { get; private set; } = new("To begin your training, speak to the Society Greeter. Walk up to the Society Greeter using the 'W' key, then double-click on her to initiate a conversation.", "Welcome message popup in training halls");
        public static ConfigProperty<string> popup_welcome_olthoi { get; private set; } = new("Welcome to the Olthoi hive! Be sure to talk to the Olthoi Queen to receive the Olthoi protections granted by the energies of the hive.", "Welcome message displayed on the first login for an Olthoi Player");
        public static ConfigProperty<string> popup_motd { get; private set; } = new("", "Popup message of the day");
        public static ConfigProperty<string> server_motd { get; private set; } = new("", "Server message of the day");

        // UCM Configuration
        public static ConfigProperty<double> ucm_jail_duration_seconds { get; private set; } = new(900.0, "The number of seconds a player who fails a UCM check is punished");
        public static ConfigProperty<double> ucm_jail_size { get; private set; } = new(30.0, "The lengths of the bounding box sides around the ucm jail center where a jailed player is allowed to move before being teleported back");
        public static ConfigProperty<string> ucm_check_fail_teleport_location { get; private set; } = new("", "The location to send a player to when failing a UCM check. If blank, the player will be sent to the lifestone.");
        public static ConfigProperty<string> ucm_check_jail_center_location { get; private set; } = new("", "The center location of the jail used for rubberbanding distance checks. If blank, uses ucm_check_fail_teleport_location.");
        public static ConfigProperty<string> ucm_jail_escape_exit_location { get; private set; } = new("0x016C0170 [23.380000 -51.130000 0.005000] 1.000000 0.000000 0.000000 0.000000", "Where a player who escapes the Jail Escape trial is put: inside the jail, past the UCM Shamers that pen in the jail spawn, free to walk out (95 m to the Portal to Town Network). Blank = the jail spawn (ucm_check_fail_teleport_location).");
        public static ConfigProperty<string> ucm_jail_escape_start_location { get; private set; } = new("0x00C00242 [80.000000 -10.000000 6.015000] 1.000000 0.000000 0.000000 0.000000", "The starting location coordinates of the jail escape trial (Variation is appended dynamically)");
        public static ConfigProperty<long> ucm_jail_escape_green_wcid { get; private set; } = new(0, "Weenie Class ID of a cloud left where the player stands when the Green Light starts in the Jail Escape trial. 0 = no cloud. The cloud does not follow the player; ucm_jail_escape_green_effect does. Green Cloud is 3110377.");
        public static ConfigProperty<long> ucm_jail_escape_yellow_wcid { get; private set; } = new(0, "Weenie Class ID of a cloud left where the player stands when the Yellow Light starts in the Jail Escape trial. 0 = no cloud. Never 28484 (Corrosive Cloud): it is a damage hotspot.");
        public static ConfigProperty<long> ucm_jail_escape_red_wcid { get; private set; } = new(0, "Weenie Class ID of a cloud left where the player stands when the Red Light starts in the Jail Escape trial. 0 = no cloud. Red Cloud is 525100026.");
        public static ConfigProperty<long> ucm_jail_escape_green_effect { get; private set; } = new((long)ACE.Entity.Enum.PlayScript.EnchantUpGreen, "PlayScript id played on the player throughout the Green Light of the Jail Escape trial (repeats every ucm_jail_escape_effect_repeat_seconds, so it moves with them). 0 = none. Default 0x3F EnchantUpGreen; other green ones: 0x0C AttribUpGreen, 0x18 SkillUpGreen, 0x31 ShieldUpGreen, 0x85 SpecialStateGreen.");
        public static ConfigProperty<long> ucm_jail_escape_yellow_effect { get; private set; } = new((long)ACE.Entity.Enum.PlayScript.EnchantUpYellow, "PlayScript id played on the player throughout the Yellow Light of the Jail Escape trial. 0 = none. Default 0x3D EnchantUpYellow; others: 0x0A AttribUpYellow, 0x16 SkillUpYellow, 0x2F ShieldUpYellow, 0x84 SpecialStateYellow.");
        public static ConfigProperty<long> ucm_jail_escape_red_effect { get; private set; } = new((long)ACE.Entity.Enum.PlayScript.EnchantUpRed, "PlayScript id played on the player throughout the Red Light of the Jail Escape trial. 0 = none. Default 0x39 EnchantUpRed; others: 0x06 AttribUpRed, 0x12 SkillUpRed, 0x2B ShieldUpRed, 0x82 SpecialStateRed.");
        public static ConfigProperty<double> ucm_jail_escape_effect_repeat_seconds { get; private set; } = new(2.0, "How often, in seconds, the current light's effect is replayed on the player during the Jail Escape trial. The effect is played once at every light change regardless.");
        public static ConfigProperty<double> ucm_jail_escape_green_light_min_seconds { get; private set; } = new(3.0, "Minimum duration of the Green Light phase of the Jail Escape trial.");
        public static ConfigProperty<double> ucm_jail_escape_green_light_max_seconds { get; private set; } = new(7.0, "Maximum duration of the Green Light phase of the Jail Escape trial.");
        public static ConfigProperty<double> ucm_jail_escape_yellow_light_seconds { get; private set; } = new(1.5, "Duration of the Yellow Light phase of the Jail Escape trial.");
        public static ConfigProperty<double> ucm_jail_escape_red_light_min_seconds { get; private set; } = new(2.0, "Minimum duration of the Red Light phase of the Jail Escape trial.");
        public static ConfigProperty<double> ucm_jail_escape_red_light_max_seconds { get; private set; } = new(4.0, "Maximum duration of the Red Light phase of the Jail Escape trial.");
        public static ConfigProperty<double> ucm_jail_escape_red_light_grace_seconds { get; private set; } = new(0.5, "Seconds after a Red Light starts in the Jail Escape trial before a held movement key counts as moving. Yellow is the warning to stop; this only covers the network delay of the key release.");
        public static ConfigProperty<double> ucm_jail_escape_swift_minutes { get; private set; } = new(6.0, "An escape from the Jail Escape trial faster than this many minutes earns the jail_escape_swift stamp (the Swift tier).");
        public static ConfigProperty<double> ucm_jail_escape_time_limit_minutes { get; private set; } = new(10.0, "How long, in minutes, a player has to reach the exit portal in the Jail Escape trial. The course is about 1860 m; a buffed runner needed 3m 22s with no catches (2026-10-16).");
        public static ConfigProperty<double> ucm_jail_escape_red_light_tolerance_meters { get; private set; } = new(6.0, "How far, in metres, a player may drift during a Red Light of the Jail Escape trial, measured from where they stood when the grace ended. Covers the slide after stopping and the position report from before they stopped that can land just after the grace. Tested 2026-10-16 with a 13 m/s runner: players who stopped drifted up to 3.8 m, one running through red 6.8-9.7 m.");
        public static ConfigProperty<long> ucm_check_timeout_seconds { get; private set; } = new(60, "The amount of time a player has to respond to a UCM check before failing to timeout.");
        public static ConfigProperty<long> ucm_check_combat_eligibility_seconds { get; private set; } = new(60, "A player is only eligible for a UCM check if they took a combat action in the prior N seconds.");
        public static ConfigProperty<long> ucm_check_cooldown_seconds { get; private set; } = new(3600 /* 60 min */, "The minimum amount of time in seconds between random UCM checks on a single player.");
        public static ConfigProperty<double> ucm_check_spawn_chance { get; private set; } = new(0.0000641782 /* 50% per 3 hours */, "The probability (0.0 to 1.0) per second to randomly trigger a UCM check. Chance for any period is = (1 - (1 - p) ^ seconds)");
        public static ConfigProperty<bool> ucm_advanced_math_enabled { get; private set; } = new(false, "While true, UCM checks ask an extremely hard math question instead of the simple one. Most players are expected to fail, so failures carry the shorter ucm_advanced_math_jail_seconds sentence.");
        public static ConfigProperty<double> ucm_advanced_math_jail_seconds { get; private set; } = new(60.0, "The number of seconds a player is jailed for failing an advanced math UCM check. Does not apply to the escalated bot detection stage, which uses ucm_jail_duration_seconds.");

        // Discord Configuration
        public static ConfigProperty<bool> discord_mirror_enabled { get; private set; } = new(true, "Master toggle for mirroring in-game chat (General/Trade/LFG/Society) to Discord.");

        // Connection History (portal page): why each connection ended, in plain words, for the player to look up
        public static ConfigProperty<bool> connection_history_enabled { get; private set; } = new(true, "Record why each connection ended (and stuck-loading rescues and server starts) in the shard table connection_event, shown to players on the portal's Connection History page. Read at startup. Use /modifybool connection_history_enabled <true|false>.");
        public static ConfigProperty<bool> connection_check_enabled { get; private set; } = new(false, "Connection History: offer the downloadable connection check (one-time links, one report per link, kept in memory). Also needs connection_check_exe_path and connection_check_exe_sha256, and an HTTPS portal. Use /modifybool connection_check_enabled <true|false>.");
        public static ConfigProperty<string> connection_check_exe_path { get; private set; } = new("", "Connection History: full path on the server of the released LeaftideCheck.exe from github.com/Schneebs/LeaftideConnectionCheck. It is only served to download, never run. Use /modifystring connection_check_exe_path <path>.");
        public static ConfigProperty<string> connection_check_exe_sha256 { get; private set; } = new("", "Connection History: the SHA-256 published with that release. The file is offered only if it matches. Use /modifystring connection_check_exe_sha256 <hash>.");
        public static ConfigProperty<bool> connection_test_stun_enabled { get; private set; } = new(false, "Connection History troubleshooter: answer STUN binding requests on connection_test_stun_port so the portal's browser check can tell whether game-style (UDP) traffic gets out of a player's network. Answer-only, rate-limited, no sessions. The port must be open in the host firewall. It starts with the server when this is true, and applies live: the responder starts or stops on the next Connection History page load. Use /modifybool connection_test_stun_enabled <true|false>.");
        public static ConfigProperty<long> connection_test_stun_port { get; private set; } = new(9050, "Connection History troubleshooter: UDP port for the STUN responder (connection_test_stun_enabled). Applies on the next Connection History page load. Use /modifylong connection_test_stun_port <port>.");
        public static ConfigProperty<string> connection_test_stun_host { get; private set; } = new("", "Connection History troubleshooter: host name or address the browser sends its STUN test to. Empty = the host the portal was opened on; set it to the game server's public name when the portal is served through a proxy or CDN that doesn't carry UDP. Applies live. Use /modifystring connection_test_stun_host <host>.");
        public static ConfigProperty<long> connection_history_retention_days { get; private set; } = new(14, "Connection History: days of connection_event rows kept; older rows are pruned once a day. Use /modifylong connection_history_retention_days <days>.");
        public static ConfigProperty<long> discord_audit_level { get; private set; } = new(1, "Controls Admin Audit logs. 0=None, 1=Info (Bans/Kicks), 2=Verbose (All commands).");
        public static ConfigProperty<long> discord_broadcast_level { get; private set; } = new(1, "Controls World Broadcasts. 0=None, 1=Info (@broadcast/@event), 2=Verbose.");
        public static ConfigProperty<long> discord_performance_level { get; private set; } = new(1, "Controls Performance Alerts. 0=None, 1=Info (Overload/Queue), 2=Verbose (ActionLag/SlowSave).");
        public static ConfigProperty<long> discord_server_status_channel { get; private set; } = new(0, "Discord channel id for server status posts: online, restart scheduled/cancelled, offline (planned or stopped on purpose), and back online after a crash. 0 = off. Use /modifylong discord_server_status_channel <channel id>.");
        public static ConfigProperty<bool> discord_invasion_posts { get; private set; } = new(true, "Post in the Discord events channel (Config.js Chat.EventsChannelId) when the weekly invasion outside Yaraq changes. Use /modifybool discord_invasion_posts <true|false>.");
        public static ConfigProperty<string> discord_invasion_last { get; private set; } = new("", "The last weekly invasion posted on Discord, so that a restart does not post it again. Set by the server.");
        public static ConfigProperty<long> discord_feedback_channel { get; private set; } = new(0, "Discord channel id for a staff post on every new bug report or idea sent through the web portal. 0 = off. Use /modifylong discord_feedback_channel <id>.");
        public static ConfigProperty<long> discord_ops_alert_channel { get; private set; } = new(0, "Discord channel id for staff alerts about server problems, e.g. an area where players keep getting stuck loading (stuck_area_*). 0 = off; the alert is still logged as [STUCK AREA]. Use /modifylong discord_ops_alert_channel <channel id>.");

        // Discord Roles (owner 2026-12-02): the web portal's Discord Roles page sets these; /modify* works too
        public static ConfigProperty<long> discord_event_role_id { get; private set; } = new(0, "Discord role id players give themselves with /event join (and drop with /event leave) or the Join/Leave Event buttons. 0 = off: the /event command is removed. Set it on the portal's Discord Roles page; a /modifylong change reaches /event within a minute.");
        public static ConfigProperty<long> discord_retired_dev_role_id { get; private set; } = new(0, "Discord role id for retired devs. Retiring someone on the portal's Discord Roles page gives this role and takes away every discord_active_dev_role_ids role. 0 = not set.");
        public static ConfigProperty<string> discord_active_dev_role_ids { get; private set; } = new("", "Comma-separated Discord role ids that mark an active dev (the first is the one 'make active' gives by default). Retiring someone takes all of them away. Empty = not set.");
        public static ConfigProperty<long> discord_role_log_channel { get; private set; } = new(0, "Discord channel id for the record of changes made on the portal's Discord Roles page. 0 = the admin audit channel (Config.js Chat.AdminAuditId).");
        public static ConfigProperty<string> discord_roles_admin_characters { get; private set; } = new("+Bananator,+Genji Glove,+Get Off My Lawn,+Faultless", "Characters whose accounts may use the portal's Discord Roles page (owner 2026-12-02); the account must also be an Admin account. Comma-separated, a leading + is optional. * = every Admin account; empty = nobody (the page is closed). Change: /modifystring discord_roles_admin_characters \"+Name One,+Name Two\"");

        // Player Reports (owner 2026-12-11): the web portal's Player Reports page sets these; /modify* works too
        public static ConfigProperty<bool> player_reports_enabled { get; private set; } = new(false, "Player Reports: make the report on its own once a day (at player_reports_hour_utc) from what players wrote on Discord, ranked by Claude, for the portal's Player Reports page (admins only). Needs Config.js Anthropic.ApiKey or the ANTHROPIC_API_KEY environment variable. The page's Run now button works either way. Use /modifybool player_reports_enabled <true|false>.");
        public static ConfigProperty<string> player_reports_channels { get; private set; } = new("general,feedback,in-game-general", "Player Reports: the Discord channels read, comma-separated names (a leading # is optional) or channel ids. Their open threads (and forum posts) are read too. Set it on the portal's Player Reports page.");
        public static ConfigProperty<long> player_reports_hour_utc { get; private set; } = new(11, "Player Reports: the UTC hour (0-23) the daily report is made. 11 = 6 AM US Eastern (7 AM in summer). Use /modifylong player_reports_hour_utc <0-23>.");
        public static ConfigProperty<long> player_reports_window_hours { get; private set; } = new(24, "Player Reports: how many hours of messages each report reads, back from when it is made (1-72). Use /modifylong player_reports_window_hours <hours>.");
        public static ConfigProperty<string> player_reports_model { get; private set; } = new("claude-sonnet-5-5", "Player Reports: the Claude model that writes and ranks the action items (e.g. claude-sonnet-5-5, claude-opus-5-5, claude-haiku-5-5). Use /modifystring player_reports_model <model id>.");
        public static ConfigProperty<long> player_reports_max_chars { get; private set; } = new(200000, "Player Reports: at most this many characters of Discord messages are sent to Claude per report (about 4 characters to a token; 200,000 is roughly 50,000 tokens). Past it, very short chatter, then messages with no sign of a problem, then the oldest are left out, with each channel given a fair share. Use /modifylong player_reports_max_chars <20000-2000000>.");
        public static ConfigProperty<long> player_reports_keep_days { get; private set; } = new(90, "Player Reports: days a report is kept (shard table player_report; it holds quotes of players' Discord messages). Older ones are deleted when a new one is saved. 0 = keep them all. Use /modifylong player_reports_keep_days <days>.");

        // Stuck area alert: many different players unable to finish loading the same landblock (2026-11-20 Qalaba'r)
        public static ConfigProperty<long> stuck_area_min_players { get; private set; } = new(5, "Stuck area alert: this many DIFFERENT players stuck loading (forced out of portal space) in the same landblock within stuck_area_window_minutes raises a [STUCK AREA] alert. 0 = off. On 2026-11-20 the busiest normal landblock reached 3 in 30 min; Qalaba'r reached 6. Use /modifylong stuck_area_min_players <n>.");
        public static ConfigProperty<long> stuck_area_window_minutes { get; private set; } = new(30, "Stuck area alert: the window, in minutes, the different players are counted over. Use /modifylong stuck_area_window_minutes <minutes>.");
        public static ConfigProperty<long> stuck_area_alert_cooldown_minutes { get; private set; } = new(60, "Stuck area alert: minutes before the same landblock can post a new Discord alert after it cleared. Use /modifylong stuck_area_alert_cooldown_minutes <minutes>.");
        public static ConfigProperty<long> stuck_area_clear_quiet_minutes { get; private set; } = new(20, "Stuck area alert: an area that alerted is called clear (an [OK] post in game and to Discord) once nobody has been stuck loading there for this many minutes. Use /modifylong stuck_area_clear_quiet_minutes <minutes>.");
        public static ConfigProperty<long> stuck_area_staff_reminder_minutes { get; private set; } = new(10, "Stuck area alert: in game, the alert goes to the Audit channel (staff only) when it starts, again every this many minutes while it is still happening, and once when it clears. 0 = no in-game posts. Use /modifylong stuck_area_staff_reminder_minutes <minutes>.");

        // Network Throttle Configuration
        public static ConfigProperty<long> net_max_packets_per_tick { get; private set; } = new(0, "Maximum UDP packets sent to a single client per server tick. 0 = unlimited (drain the whole queue each tick, matching base ACE) and is the default. A burst of CreateObject packets on landblock entry/teleport must not be trickled out over many ticks or objects pop in slowly. Set a positive value ONLY as an emergency throttle during mass-spawn incidents. Use /modifylong net_max_packets_per_tick <value>.");
        public static ConfigProperty<long> net_min_bundle_interval_ms { get; private set; } = new(5, "Minimum milliseconds between outbound network bundle flushes per session. Default: 5 (vanilla). Higher values pace packet flow during heavy events. Use /modifylong net_min_bundle_interval_ms <value>.");
        public static ConfigProperty<long> net_retransmit_warn_threshold { get; private set; } = new(75, "Log a RETRANSMIT warning when ACK prunes more than this many cached packets. Default: 75. Lower to 20 (vanilla) for stricter monitoring, or raise further during events with mass spawns. Use /modifylong net_retransmit_warn_threshold <value>.");

        public static ConfigProperty<long> teleport_create_object_delay_ms { get; private set; } = new(0, "Milliseconds after a teleport (including death->lifestone respawn) before the server sends CreateObject for surrounding objects. 0 = send immediately (no delay) and is the default. A positive value delays CreateObject to mitigate client/Decal crashes when objects arrive before the destination landblock has finished loading (the original behavior was 1000). Effective value is clamped to [0, 10000]. Use /modifylong teleport_create_object_delay_ms <value>.");

        public static ConfigProperty<bool> net_socket_buffer_enabled { get; private set; } = new(false, "If TRUE, overrides the OS default UDP send/receive buffer sizes on the server's listener sockets with net_socket_buffer_size, reducing dropped packets (and the resulting retransmits/disconnects) during outbound bursts. FALSE (default) = use OS defaults. Applied live within ~2s of toggling, no restart needed. Use /modifybool net_socket_buffer_enabled <true/false>.");
        public static ConfigProperty<long> net_socket_buffer_size { get; private set; } = new(4194304, "Send/receive buffer size in bytes applied to listener sockets when net_socket_buffer_enabled is TRUE. Default 4194304 (4 MB). The OS may clamp this to its own maximum; the actually-accepted size is logged. Effective value is clamped to [65536, 67108864]. Use /modifylong net_socket_buffer_size <value>.");

        /// <summary>If the client never sends LoginComplete after this many seconds in Teleporting state, the server forces materialize. 0=off. Stored value when &gt;0 is clamped to 15–3600s at runtime. Default 45. Use /modifylong portal_stuck_recovery_seconds.</summary>
        public static ConfigProperty<long> portal_stuck_recovery_seconds { get; private set; } = new(45, "Seconds without LoginComplete before server forces materialize. 0=off. When enabled, effective range 15–3600s. Default 45.");

        /// <summary>Optional forced logoff if still Teleporting after this many seconds. 0=disabled (default): recover only, no kick. When enabled, effective value is clamped 60–86400 and never below recovery+30s if recovery is on. Use /modifylong portal_stuck_kick_seconds.</summary>
        public static ConfigProperty<long> portal_stuck_kick_seconds { get; private set; } = new(0, "Seconds in Teleporting before forced logoff. 0=off (default). Set e.g. 600 only if you want a last-resort disconnect after recovery is disabled or insufficient.");

        private const long PortalStuckRecoveryMinSeconds = 15;
        private const long PortalStuckRecoveryMaxSeconds = 3600;
        private const long PortalStuckKickMinSeconds = 60;
        private const long PortalStuckKickMaxSeconds = 86400;

        /// <summary>0 = recovery disabled. Otherwise raw <see cref="portal_stuck_recovery_seconds"/> clamped to [15, 3600] so misconfiguration cannot fire every tick or stall for days.</summary>
        public static long PortalStuckRecoverySecondsEffective
        {
            get
            {
                var raw = portal_stuck_recovery_seconds.Value;
                if (raw <= 0)
                    return 0;
                return Math.Clamp(raw, PortalStuckRecoveryMinSeconds, PortalStuckRecoveryMaxSeconds);
            }
        }

        /// <summary>0 = kick disabled. Otherwise raw <see cref="portal_stuck_kick_seconds"/> clamped to [60, 86400]. If recovery is enabled, effective kick is at least recovery+30s so kick does not beat recovery.</summary>
        public static long PortalStuckKickSecondsEffective
        {
            get
            {
                var raw = portal_stuck_kick_seconds.Value;
                if (raw <= 0)
                    return 0;
                var clamped = Math.Clamp(raw, PortalStuckKickMinSeconds, PortalStuckKickMaxSeconds);
                var recovery = PortalStuckRecoverySecondsEffective;
                if (recovery > 0)
                    clamped = Math.Max(clamped, recovery + 30);
                return Math.Min(clamped, PortalStuckKickMaxSeconds);
            }
        }

        // ── Powerball System Configuration ───────────────────────────────────────────
        /// <summary>Master toggle for the weekly Powerball lottery. FALSE disables all purchases and draws.</summary>
        public static ConfigProperty<bool> powerball_enabled { get; private set; } = new(true, "If TRUE, the Powerball lottery system is active. Set FALSE to disable all ticket purchases and draws. Use /modifybool powerball_enabled.");

        /// <summary>Ticket price in banked luminance (default 5B = 5,000,000,000).</summary>
        public static ConfigProperty<long> powerball_ticket_price { get; private set; } = new(5_000_000_000L, "Banked luminance cost per Powerball ticket. Default 5B. Use /modifylong powerball_ticket_price.");

        /// <summary>Day of week for the weekly draw: 0=Sunday … 6=Saturday. Default 0 (Sunday).</summary>
        public static ConfigProperty<long> powerball_draw_day_of_week { get; private set; } = new(0L, "Day of week for the weekly Powerball draw (0=Sunday, 1=Monday, … 6=Saturday). Default 0. Use /modifylong powerball_draw_day_of_week.");

        /// <summary>Hour (UTC, 0–23) at which the weekly draw fires. Default 2 (2 AM UTC).</summary>
        public static ConfigProperty<long> powerball_draw_hour_utc { get; private set; } = new(2L, "Hour of the day (UTC, 0–23) when the weekly Powerball draw fires. Default 2 = 2 AM UTC. Use /modifylong powerball_draw_hour_utc.");

        // -- Dressing Room (2026-10-05) -------------------------------------------------------------
        /// <summary>Master switch for the Dressing Room. FALSE: every character is drawn in their real gear, attendants refuse, /look reports it closed. Saved looks are kept.</summary>
        public static ConfigProperty<bool> dressing_room_enabled { get; private set; } = new(false, "If TRUE, saved Dressing Room looks are drawn in place of real armour and clothing, and attendants lock in new looks. FALSE shows everyone in their real gear; saved looks are kept. A change shows on a character the next time their appearance is sent (equip change, relog, coming into view). Use /modifybool dressing_room_enabled.");

        /// <summary>Pyreals to lock in one piece in a wear slot that has never been locked before.</summary>
        public static ConfigProperty<long> dressing_room_fee_base { get; private set; } = new(100_000_000L, "Dressing Room: pyreals to lock in one piece in a wear slot never locked before, taken from banked pyreals first, then pyreal coins in the pack. 0 = free. Use /modifylong dressing_room_fee_base.");

        /// <summary>Fee multiplier for each earlier lock-in of the same wear slot on that character.</summary>
        public static ConfigProperty<double> dressing_room_fee_growth { get; private set; } = new(1.1, "Dressing Room: the fee for a piece is multiplied by this for every earlier lock-in of the same wear slot on that character. Below 1 is treated as 1 (no growth). Use /modifydouble dressing_room_fee_growth.");

        /// <summary>The most one piece can ever cost. 0 = no cap.</summary>
        public static ConfigProperty<long> dressing_room_fee_cap { get; private set; } = new(250_000_000L, "Dressing Room: the most one piece can cost however many times its slot has been locked. 0 = no cap. Use /modifylong dressing_room_fee_cap.");

        // -- Monster movement (2026-12-09) ----------------------------------------------------------
        /// <summary>A running melee monster that cannot come round to its target (in reach but not facing it, or circling it) stops and turns in place.</summary>
        public static ConfigProperty<bool> monster_melee_turn_in_reach { get; private set; } = new(true, "Monster movement: if TRUE, a running melee monster that cannot come round to its target stops its run and turns in place: at once when it is within weapon reach but not facing the target, when a run that brought it within 4 m of the target has since carried it 5 m further away (it overshot and is going round), and after 2 seconds pointing more than 45 degrees off a target within 30 m. Fixes fast monsters circling a player without swinging (a run only ends on arrival, and at speed they cannot turn tightly enough to arrive). FALSE = the old behaviour. Use /modifybool monster_melee_turn_in_reach.");

        /// <summary>Logs a melee monster that stays close to its target for a long time without attacking.</summary>
        public static ConfigProperty<bool> monster_circling_log { get; private set; } = new(true, "Monster movement: if TRUE, the server log gets one line (at most once a minute per monster) when a melee monster stays within 25 m of its target for 10 seconds without attacking, with its movement state, so circling and stuck monsters can be found without reproducing them. Logging only. Use /modifybool monster_circling_log.");

        // -- Item rename (2026-10-30) ---------------------------------------------------------------
        /// <summary>Master switch for @item-name. Requests already waiting can still be approved or denied (and refunded) when FALSE.</summary>
        public static ConfigProperty<bool> item_rename_enabled { get; private set; } = new(true, "Item rename: if TRUE, players can request a new name for a weapon or caster with @item-name, for staff approval on the portal's Name Approvals page. Waiting requests can still be reviewed when FALSE. Use /modifybool item_rename_enabled.");

        /// <summary>Pyreals charged when an @item-name request is made, refunded if it is denied.</summary>
        public static ConfigProperty<long> item_rename_fee { get; private set; } = new(12_500_000L, "Item rename: pyreals charged when an @item-name request is made (banked pyreals first, then pyreal coins in the pack), refunded to the bank if staff deny it. 12,500,000 = 50 MMD notes. 0 = free. Use /modifylong item_rename_fee.");

        // -- Player market (2026-12-08) -------------------------------------------------------------
        /// <summary>Master switch for the player market: listing, buying, deposits and claims. Off by default.</summary>
        public static ConfigProperty<bool> market_enabled { get; private set; } = new(false, "Player market: if TRUE, players can list and buy with /market and on the portal, and deposit, withdraw and claim in game. FALSE stops new listings, buys and deposits; withdrawals and claims follow market_withdraw_enabled. Use /modifybool market_enabled.");

        /// <summary>Lets money and items leave the market (withdraw, claim) while market_enabled is off, so a pause never traps anything.</summary>
        public static ConfigProperty<bool> market_withdraw_enabled { get; private set; } = new(true, "Player market: if TRUE, players can withdraw from their market wallet and claim items even while market_enabled is FALSE. Set FALSE to pause withdrawals and claims only; for a full freeze set both switches FALSE (as @marketadmin freeze and the books check do). Use /modifybool market_withdraw_enabled.");

        /// <summary>Sales tax as a fraction of the sale price, taken from the seller's proceeds in the sale's currency.</summary>
        public static ConfigProperty<double> market_tax_rate { get; private set; } = new(0.0, "Player market: sales tax as a fraction of the price (0 = none, 0.01 = 1%), taken from the seller's proceeds in the sale's currency. Rounded down; at least 1 when the rate is above 0. Use /modifydouble market_tax_rate.");

        /// <summary>The most active listings one account may have at once.</summary>
        public static ConfigProperty<long> market_max_listings_per_account { get; private set; } = new(25, "Player market: the most items one account may have for sale at once. Use /modifylong market_max_listings_per_account.");

        /// <summary>The most items one account may keep with the Market Broker (stashed, for sale or waiting to be collected).</summary>
        public static ConfigProperty<long> market_max_stash_per_account { get; private set; } = new(100, "Player market: the most items one account may keep with the Market Broker (stashed, for sale or waiting to be collected). Use /modifylong market_max_stash_per_account.");

        /// <summary>The lowest character level that may give items to the Market Broker (a hand-in rule).</summary>
        public static ConfigProperty<long> market_min_level { get; private set; } = new(50, "Player market: the lowest character level that may give items to the Market Broker. It is a hand-in rule: items already with the broker can be listed at any level. Use /modifylong market_min_level.");

        /// <summary>The longest a listing may run, in days.</summary>
        public static ConfigProperty<long> market_max_listing_days { get; private set; } = new(14, "Player market: the longest a listing may run, in days. Use /modifylong market_max_listing_days.");

        /// <summary>Seconds a brand-new buyout listing waits before anyone can buy it.</summary>
        public static ConfigProperty<long> market_new_listing_delay_seconds { get; private set; } = new(60, "Player market: seconds after posting before a listing can be bought, so nobody can snipe a mispriced listing the instant it appears. Never more than half a listing's run. Use /modifylong market_new_listing_delay_seconds.");
    }

    public static class PropertyManager
    {
        private static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod()!.DeclaringType);

        private static readonly Timer _workerThread = new(300000);

        /// <summary>
        /// Initializes the PropertyManager.
        /// Run this only once per server instance.
        /// </summary>
        public static void Initialize()
        {
            ServerConfig.LoadFromDb();

            if (Program.IsRunningInContainer && !ServerConfig.content_folder.HasValue)
                ServerConfig.SetValue("content_folder", "/ace/Content");

            // Subscribe the worker thread to  execute DoWork whenever it elapses.
            _workerThread.Elapsed += (source, e) => DoWork(skipIfBusy: true);
            _workerThread.AutoReset = true;
            _workerThread.Start();
        }

        /// <summary>
        /// Force syncs the variables with the database manually.
        /// Disables the timer so that the elapsed event cannot run during the update operation.
        /// </summary>
        public static void ResyncVariables()
        {
            _workerThread.Stop();
            DoWork();
            _workerThread.Start();
        }

        /// <summary>
        /// Stops updating the cached store from the database.
        /// </summary>
        public static void StopUpdating()
        {
            _workerThread?.Stop();
        }

        /// <summary>
        /// Flushes pending writes to the datbase, then refreshes our view to be consistent.
        /// </summary>
        private static void DoWork(bool skipIfBusy = false)
        {
            var startTime = DateTime.UtcNow;
            ServerConfig.FlushAndReload(skipIfBusy);
            log.Debug($"PropertyManager DoWork took {(DateTime.UtcNow - startTime).TotalMilliseconds:N0} ms");
        }
    }
}
