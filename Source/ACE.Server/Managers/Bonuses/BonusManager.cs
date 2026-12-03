using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using log4net;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

using ACE.Database;
using ACE.Database.Models.Shard;
using ACE.Entity.Enum;
using ACE.Server.Managers.CommunityGoals;
using ACE.Server.Network.GameMessages.Messages;

namespace ACE.Server.Managers.Bonuses
{
    /// <summary>
    /// The bonus engine's store and clock (docs/BONUS_ENGINE_PLAN.md): one JSON string in the shard config (StoreKey) holding the
    /// master switch, cap, rotation schedule and weeks, timed events, announcements and exclusions. Community goal bonuses live on
    /// the goals (CommunityGoalManager publishes them here), so there is one store per thing and nothing to reconcile.
    ///
    /// Tick (world thread, every 30 s): starts this week's rotation event when a boundary passes (picked once, persisted before
    /// it is announced), announces starts / ends, prunes old events, flushes the bonus-extra counters. Every edit is logged in
    /// bonus_change_log with the store before and after.
    /// </summary>
    public static class BonusManager
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(BonusManager));

        public const string StoreKey = "bonus_engine";
        public const int MaxStoreBytes = 60 * 1024;
        private const double TickSeconds = 30;
        private static readonly TimeSpan KeepEndedEvents = TimeSpan.FromDays(2);

        private static readonly object _lock = new();
        private static BonusStore _store = new();
        private static bool _loaded;
        private static bool _loadFailed;
        private static bool _dirty;
        private static DateTime _lastTick = DateTime.MinValue;
        private static volatile BonusSourceEntry[] _goalSources = Array.Empty<BonusSourceEntry>();
        /// <summary>Goal bonus key -> last time it was live (under _lock): finished goal counters leave memory after KeepEndedEvents.</summary>
        private static readonly Dictionary<string, DateTime> _goalSeen = new(StringComparer.Ordinal);
        private static DateTime _lastForget = DateTime.MinValue;
        private static int _seeding;

        // Explicit settings: a mod (CustomClothingBase) changes Newtonsoft's GLOBAL defaults to camelCase, so the store never
        // relies on them. Rewards are stored by name.
        internal static readonly JsonSerializerSettings JsonSettings = new()
        {
            ContractResolver = new DefaultContractResolver(),
            Formatting = Formatting.None,
            DateTimeZoneHandling = DateTimeZoneHandling.Utc,
            NullValueHandling = NullValueHandling.Include,
            // Replace, not Newtonsoft's default Reuse: the models pre-fill some lists (GoalPercents 10/50/90, the bounty token
            // wcids), and Reuse APPENDS the stored values to them, so every load + save doubled those lists.
            ObjectCreationHandling = ObjectCreationHandling.Replace,
            Converters = { new StringEnumConverter() },
        };

        public static bool LoadFailed => _loadFailed;

        // ================================================================== load / save

        public static void Initialize()
        {
            lock (_lock)
            {
                // capped rewards stay x1 until the stored counters are in memory (the tick retries a failed read). Set before
                // Load so a failed store keeps the gate shut until a later load works and its counters are read.
                BonusEngine.PaidSeeded = false;
                Load();
                if (_loadFailed)
                    return;
            }
            SeedPaid();
            BonusQuestRules.RecomputeAsync();
        }

        /// <summary>Reads the stored per-account counters of the live events and goals. Until it works, capped rewards pay x1.</summary>
        private static void SeedPaid()
        {
            if (System.Threading.Interlocked.Exchange(ref _seeding, 1) == 1)
                return;
            try
            {
                List<string> keys;
                lock (_lock)
                {
                    // an unreadable store has no events to seed: reading nothing must not open the cap gate
                    if (_loadFailed)
                        return;
                    keys = _store.Events.Select(e => e.Id).Concat(_goalSources.Select(g => g.Key)).ToList();
                }
                BonusEngine.SeedPaid(BonusDb.LoadPaid(keys));
                BonusEngine.PaidSeeded = true;
            }
            catch (Exception ex)
            {
                log.Error($"[Bonus] could not read bonus_paid (capped rewards stay x1 until it works; retrying): {ex.GetBaseException().Message}");
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _seeding, 0);
            }
        }

        /// <summary>The store's size as the database stores it (UTF-8 bytes), not its UTF-16 length.</summary>
        internal static int StoreBytes(string json) => Encoding.UTF8.GetByteCount(json ?? "");

        private static void Load()
        {
            _loaded = true;
            _loadFailed = false;
            try
            {
                string json = null;
                if (DatabaseManager.ShardConfig.StringExists(StoreKey))
                    json = DatabaseManager.ShardConfig.GetString(StoreKey)?.Value;
                if (string.IsNullOrWhiteSpace(json))
                {
                    _store = Normalize(new BonusStore { Weeks = null });   // first start: seed the preset weeks
                    _dirty = true;
                }
                else
                    _store = Normalize(JsonConvert.DeserializeObject<BonusStore>(json, JsonSettings));
            }
            catch (Exception ex)
            {
                // never seed over an unreadable store: the engine stays at x1 until it is fixed and reloaded
                _loadFailed = true;
                _store = new BonusStore();
                log.Error($"[Bonus] the stored bonus engine ({StoreKey}) could not be read; all bonuses are x1 until fixed and reloaded: {ex.Message}");
            }
            try
            {
                PublishLocked();
            }
            catch (Exception ex)
            {
                // a store that reads but cannot be published (bad rules) is treated like an unreadable one
                _loadFailed = true;
                _store = new BonusStore { Enabled = false };
                log.Error($"[Bonus] the stored bonus engine ({StoreKey}) could not be applied; all bonuses are x1 until fixed and reloaded: {ex.Message}");
                PublishLocked();
            }
        }

        internal static BonusStore Normalize(BonusStore s)
        {
            s ??= new BonusStore();
            s.AccountCaps = new Dictionary<string, long>(s.AccountCaps ?? new(), StringComparer.OrdinalIgnoreCase);
            s.Rotation ??= new RotationSchedule();
            // only a store with no week list at all gets the presets; an admin who emptied the list keeps it empty
            s.Weeks ??= BonusRules.DefaultWeeks();
            foreach (var w in s.Weeks)
                w.Rules ??= new List<BonusRule>();
            s.Events ??= new List<BonusEvent>();
            foreach (var e in s.Events)
                e.Rules ??= new List<BonusRule>();
            s.Announce ??= new AnnounceSettings();
            s.Announce.GoalPercents ??= new List<int> { 10, 50, 90 };
            s.Exclusions ??= new ExclusionSettings();
            s.Exclusions.AddNpcs ??= new List<uint>();
            s.Exclusions.AllowNpcs ??= new List<uint>();
            s.Exclusions.BountyTokenWcids ??= new List<uint>();
            // heal stores saved before ObjectCreationHandling.Replace, where these lists grew by repeats on every save
            s.Announce.GoalPercents = s.Announce.GoalPercents.Distinct().OrderBy(p => p).ToList();
            s.Exclusions.AddNpcs = s.Exclusions.AddNpcs.Distinct().ToList();
            s.Exclusions.AllowNpcs = s.Exclusions.AllowNpcs.Distinct().ToList();
            s.Exclusions.BountyTokenWcids = s.Exclusions.BountyTokenWcids.Distinct().ToList();
            if (!double.IsFinite(s.Cap) || s.Cap < 1) s.Cap = 1;
            if (s.Cap > BonusRules.MaxCap) s.Cap = BonusRules.MaxCap;
            return s;
        }

        internal static string Serialize(BonusStore s) => JsonConvert.SerializeObject(s, JsonSettings);

        /// <summary>False when the store was not written (unreadable store, too big, or a database error).</summary>
        private static bool Save()
        {
            if (_loadFailed)
                return false;
            var json = Serialize(_store);
            var bytes = StoreBytes(json);
            if (bytes > MaxStoreBytes)
            {
                log.Error($"[Bonus] NOT SAVED: the bonus store is {bytes:N0} bytes, over the {MaxStoreBytes:N0} limit. Remove old events or weeks.");
                return false;
            }
            try
            {
                if (DatabaseManager.ShardConfig.StringExists(StoreKey))
                    DatabaseManager.ShardConfig.SaveString(new ConfigPropertiesString { Key = StoreKey, Value = json, Description = "Bonus engine (JSON, BonusManager)" });
                else
                    DatabaseManager.ShardConfig.AddString(StoreKey, json, "Bonus engine (JSON, BonusManager)");
                _dirty = false;
                return true;
            }
            catch (Exception ex)
            {
                log.Error($"[Bonus] could not save the bonus store: {ex.GetBaseException().Message}");
                return false;
            }
        }

        private static void EnsureLoaded()
        {
            if (!_loaded)
                Load();
        }

        // ================================================================== snapshot

        /// <summary>CommunityGoalManager calls this whenever a goal's bonus starts, ends or changes.</summary>
        public static void SetGoalSources(IEnumerable<BonusSourceEntry> sources)
        {
            _goalSources = (sources ?? Enumerable.Empty<BonusSourceEntry>()).ToArray();
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                foreach (var g in _goalSources)
                    _goalSeen[g.Key] = now;
                PublishLocked();
            }
        }

        private static void PublishLocked()
        {
            if (_loadFailed)
            {
                BonusEngine.Publish(new BonusEngine.Snapshot { Enabled = false });
                return;
            }
            var caps = new long[BonusRewards.Count];
            foreach (var kv in _store.AccountCaps)
                if (BonusRewards.TryParse(kv.Key, out var r))
                    caps[(int)r] = Math.Max(0, kv.Value);
            var sources = _store.Events
                .Where(e => !e.EndedEarly || e.EndUtc > e.StartUtc)
                .Select(e => new BonusSourceEntry { Key = e.Id, Name = e.Name, Kind = e.Source, StartUtc = e.StartUtc, EndUtc = e.EndUtc, Mults = BonusSourceEntry.MultsFrom(e.Rules) })
                .Concat(_goalSources)
                .OrderBy(s => s.StartUtc).ThenBy(s => s.Key, StringComparer.Ordinal)
                .ToArray();
            BonusEngine.Publish(new BonusEngine.Snapshot
            {
                Enabled = _store.Enabled,
                Cap = _store.Cap,
                Sources = sources,
                AccountCaps = caps,
                BountyTokens = new HashSet<uint>(_store.Exclusions.BountyTokenWcids),
                ItemBountyTokens = _store.Exclusions.ItemBountyTokens,
            });
        }

        // ================================================================== tick

        public static void Tick()
        {
            var now = DateTime.UtcNow;
            if ((now - _lastTick).TotalSeconds < TickSeconds)
                return;
            _lastTick = now;

            if (!BonusEngine.PaidSeeded)
                Task.Run(SeedPaid);

            var messages = new List<string>();
            lock (_lock)
            {
                EnsureLoaded();
                if (_loadFailed)
                    return;

                RotationStep(now, messages);

                // (event, start flag before, end flag before): a marker that fails to save is put back and its message held,
                // so a restart before the retry never announces the same start or end twice
                var marked = new List<(BonusEvent e, bool start, bool end)>();
                foreach (var e in _store.Events)
                {
                    var before = (e, e.StartAnnounced, e.EndAnnounced);
                    if (!e.StartAnnounced && e.StartUtc <= now)
                    {
                        e.StartAnnounced = true;
                        _dirty = true;
                        if (e.EndUtc > now)
                            messages.Add(StartText(e, now));
                        else
                            e.EndAnnounced = true; // started and ended while the server was down: say nothing
                    }
                    if (e.StartAnnounced && !e.EndAnnounced && e.EndUtc <= now)
                    {
                        e.EndAnnounced = true;
                        _dirty = true;
                        messages.Add($"[Bonus] {e.Name} has ended.");
                        log.Info($"[Bonus] event {e.Id} ({e.Name}) ended");
                    }
                    if (e.StartAnnounced != before.Item2 || e.EndAnnounced != before.Item3)
                        marked.Add(before);
                }

                // ended events leave the store after a while (the change log keeps them)
                var old = _store.Events.Where(e => e.EndAnnounced && now - e.EndUtc > KeepEndedEvents).ToList();
                if (old.Count > 0)
                {
                    foreach (var e in old)
                        _store.Events.Remove(e);
                    _dirty = true;
                    ForgetOldCounters(now);
                    var json = JsonConvert.SerializeObject(old, JsonSettings);
                    Task.Run(() => BonusDb.LogChange("server", "prune-events", $"{old.Count} ended event(s) removed from the store", json, null));
                    PublishLocked();
                }
                else if (now - _lastForget > TimeSpan.FromHours(1))
                    ForgetOldCounters(now);   // goal rounds end without any event being pruned

                if (_dirty && !Save() && marked.Count > 0)
                {
                    foreach (var (e, start, end) in marked)
                    {
                        e.StartAnnounced = start;
                        e.EndAnnounced = end;
                    }
                    messages.Clear();
                }
            }

            FlushPaid();

            // master switch off = every multiplier x1: don't tell players a bonus started or ended
            if (BonusEngine.Current.Enabled)
                foreach (var m in messages)
                    Announce(m);
        }

        /// <summary>Under _lock: drops in-memory counters of events no longer stored and goal rounds over for KeepEndedEvents.</summary>
        private static void ForgetOldCounters(DateTime now)
        {
            _lastForget = now;
            foreach (var k in _goalSeen.Where(kv => now - kv.Value > KeepEndedEvents).Select(kv => kv.Key).ToList())
                _goalSeen.Remove(k);
            var keep = new HashSet<string>(_store.Events.Select(e => e.Id).Concat(_goalSources.Select(g => g.Key)).Concat(_goalSeen.Keys), StringComparer.Ordinal);
            BonusEngine.ForgetEvents(k => keep.Contains(k));
        }

        /// <summary>One rotation pick per boundary; after downtime only the current week is picked. Under _lock.</summary>
        private static void RotationStep(DateTime now, List<string> messages)
        {
            var r = _store.Rotation;
            if (!r.Enabled || r.DurationHours <= 0)
                return;
            var boundary = BonusRules.LastBoundary(r, now);
            if (r.LastBoundaryUtc.HasValue && r.LastBoundaryUtc.Value >= boundary)
                return;

            var end = boundary.AddHours(Math.Min(r.DurationHours, BonusRules.MaxHours));
            var (oldBoundary, oldLast, oldNext) = (r.LastBoundaryUtc, r.LastWeekId, r.NextPickId);
            r.LastBoundaryUtc = boundary;
            _dirty = true;
            if (end <= now)
                return;
            // a schedule edit mid-week moves the boundary while the current week is still running: let that week finish
            // instead of starting a second one beside it (the next pick comes at the following boundary)
            if (_store.Events.Any(e => e.Source == BonusSource.Rotation && !e.EndedEarly && e.StartUtc <= now && e.EndUtc > now))
                return;

            var week = BonusRules.PickWeek(_store.Weeks, r.LastWeekId, r.NoRepeat, r.NextPickId, BonusEngine.Roll());
            r.NextPickId = null;
            if (week == null)
            {
                log.Warn("[Bonus] rotation: no enabled week to pick");
                return;
            }
            r.LastWeekId = week.Id;
            var ev = new BonusEvent
            {
                Id = $"rot-{boundary:yyyyMMddHH}-{week.Id}",
                Name = week.Name,
                Source = BonusSource.Rotation,
                SourceId = week.Id,
                Rules = week.Rules.Select(x => new BonusRule { Reward = x.Reward, Mult = x.Mult }).ToList(),
                StartUtc = boundary,
                EndUtc = end,
                StartedBy = "rotation",
            };
            var replaced = _store.Events.Where(e => e.Id == ev.Id).ToList();
            _store.Events.RemoveAll(e => e.Id == ev.Id);
            _store.Events.Add(ev);
            // persisted before anyone hears about it, so a crash never picks a second week for the same boundary; a failed
            // save undoes the pick (nothing published) and the next tick tries again
            if (!Save())
            {
                _store.Events.Remove(ev);
                _store.Events.AddRange(replaced);
                (r.LastBoundaryUtc, r.LastWeekId, r.NextPickId) = (oldBoundary, oldLast, oldNext);
                log.Error($"[Bonus] rotation pick {week.Id} for {boundary:u} not saved - not started, retrying next tick");
                return;
            }
            log.Info($"[Bonus] rotation picked {week.Id} for {boundary:u} - {end:u}");
            PublishLocked();
            var json = JsonConvert.SerializeObject(ev, JsonSettings);
            Task.Run(() => BonusDb.LogChange("rotation", "rotation-pick", $"{week.Name} ({week.Id})", null, json));
        }

        private static string StartText(BonusEvent e, DateTime now)
        {
            var desc = BonusRules.Describe(e.Rules);
            return $"[Bonus] {e.Name} has started! {desc} for {CommunityGoalRules.Span(e.EndUtc - now)}.";
        }

        private static void FlushPaid()
        {
            var rows = BonusEngine.TakeDirtyPaid();
            if (rows == null)
                return;
            Task.Run(() =>
            {
                if (!BonusDb.SavePaid(rows))
                    BonusEngine.ReturnDirty(rows.Select(x => x.key));
            });
        }

        // ================================================================== announcements

        /// <summary>In game (ASCII broadcast) and on Discord (the configured channel, 0 = none).</summary>
        public static void Announce(string message)
        {
            var text = BonusRules.Ascii(message, 400);
            if (string.IsNullOrEmpty(text))
                return;
            AnnounceSettings a;
            lock (_lock)
                a = _store.Announce;
            log.Info(text);
            if (a == null || a.InGame)
                foreach (var p in PlayerManager.GetAllOnline())
                    p.Session?.Network.EnqueueSend(new GameMessageSystemChat(text, ChatMessageType.Broadcast));
            PostDiscord(a, text);
        }

        /// <summary>Discord only (community goal messages are already broadcast in game by their own manager).</summary>
        public static void AnnounceDiscordOnly(string message)
        {
            AnnounceSettings a;
            lock (_lock)
                a = _store.Announce;
            PostDiscord(a, message);
        }

        private static void PostDiscord(AnnounceSettings a, string text)
        {
            if (a == null || a.DiscordChannelId == 0 || !DiscordChatManager.IsDiscordConnectionEnabled)
                return;
            var channel = a.DiscordChannelId;
            Task.Run(async () =>
            {
                try
                {
                    await DiscordChatManager.SendDiscordChannelMessageAsync(text, channel);
                }
                catch (Exception ex)
                {
                    log.Warn($"[Bonus] Discord post failed: {ex.GetBaseException().Message}");
                }
            });
        }

        public static List<int> GoalPercents()
        {
            lock (_lock)
                return (_store.Announce?.GoalPercents ?? new List<int> { 10, 50, 90 }).Where(p => p > 0 && p < 100).Distinct().OrderBy(p => p).ToList();
        }

        // ================================================================== edits

        /// <summary>
        /// Runs an edit on a copy of the store: null from the edit = keep it (validated, saved, logged, published), else the error
        /// and nothing changes.
        /// </summary>
        public static string Edit(string actor, string action, string detail, Func<BonusStore, string> edit, Action<List<string>> after = null)
        {
            var messages = new List<string>();
            string oldJson, newJson;
            lock (_lock)
            {
                EnsureLoaded();
                if (_loadFailed)
                    return "The stored bonus engine could not be read - see the server log, fix it, then reload.";
                oldJson = Serialize(_store);
                var copy = Normalize(JsonConvert.DeserializeObject<BonusStore>(oldJson, JsonSettings));
                var error = edit(copy);
                if (error != null)
                    return error;
                copy = Normalize(copy);
                newJson = Serialize(copy);
                if (newJson == oldJson)
                    return null;
                if (StoreBytes(newJson) > MaxStoreBytes)
                    return $"Too big to save ({StoreBytes(newJson):N0} bytes, limit {MaxStoreBytes:N0}). Remove old events or weeks.";
                var previous = _store;
                _store = copy;
                if (!Save())
                {
                    _store = previous;
                    return "Could not save to the database - nothing changed. See the server log.";
                }
                PublishLocked();
                after?.Invoke(messages);
            }
            Task.Run(() => BonusDb.LogChange(actor, action, detail, oldJson, newJson));
            foreach (var m in messages)
                Announce(m);
            return null;
        }

        public static string Reload(string actor)
        {
            bool failed;
            lock (_lock)
            {
                // the reloaded store may hold events whose counters are not in memory: gate capped rewards until they are read
                BonusEngine.PaidSeeded = false;
                Load();
                failed = _loadFailed;
            }
            if (!failed)
                Task.Run(SeedPaid);
            Task.Run(() => BonusDb.LogChange(actor, "reload", null, null, null));
            return failed ? "Still unreadable - see the server log." : null;
        }

        /// <summary>A manual event that starts now. Returns the error or null; the id comes back in <paramref name="id"/>.</summary>
        public static string StartManual(string actor, string name, List<BonusRule> rules, double hours, out string id)
        {
            var newId = $"man-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N").Substring(0, 4)}";
            id = newId;
            name = BonusRules.Ascii(name, 64);
            if (string.IsNullOrWhiteSpace(name))
                return "Give the event a name.";
            if (!double.IsFinite(hours) || hours <= 0 || hours > BonusRules.MaxHours)
                return $"Hours must be above 0 and at most {BonusRules.MaxHours:0}.";
            var cleanName = name;
            return Edit(actor, "event-start", $"{cleanName}: {BonusRules.Describe(rules)} for {hours:0.##}h", s =>
            {
                var err = BonusRules.ValidateRules(rules, s.Cap);
                if (err != null)
                    return err;
                var now = DateTime.UtcNow;
                s.Events.Add(new BonusEvent
                {
                    Id = newId,
                    Name = cleanName,
                    Source = BonusSource.Manual,
                    Rules = rules.Select(r => new BonusRule { Reward = r.Reward, Mult = r.Mult }).ToList(),
                    StartUtc = now,
                    EndUtc = now.AddHours(hours),
                    StartedBy = actor,
                    StartAnnounced = true,
                });
                return null;
            }, m =>
            {
                var e = _store.Events.First(x => x.Id == newId);
                m.Add(StartText(e, DateTime.UtcNow));
            });
        }

        public static string EndEvent(string actor, string id) => Edit(actor, "event-end", id, s =>
        {
            var e = s.Events.FirstOrDefault(x => x.Id == id);
            if (e == null) return $"No event {id}.";
            var now = DateTime.UtcNow;
            if (e.EndUtc <= now) return $"{e.Name} has already ended.";
            e.EndUtc = now < e.StartUtc ? e.StartUtc : now;
            e.EndedEarly = true;
            return null;
        });

        public static string ExtendEvent(string actor, string id, double hours) => Edit(actor, "event-extend", $"{id} +{hours:0.##}h", s =>
        {
            var e = s.Events.FirstOrDefault(x => x.Id == id);
            if (e == null) return $"No event {id}.";
            if (!double.IsFinite(hours) || hours == 0 || Math.Abs(hours) > BonusRules.MaxHours) return "Hours must be between -720 and 720 and not 0.";
            var now = DateTime.UtcNow;
            if (e.EndUtc <= now) return $"{e.Name} has already ended.";
            var end = e.EndUtc.AddHours(hours);
            if (end <= now) return "That would end it in the past; use End instead.";
            if ((end - e.StartUtc).TotalHours > BonusRules.MaxHours * 2) return "An event can run at most 60 days.";
            e.EndUtc = end;
            return null;
        });

        /// <summary>Kill switch: every live or upcoming event ends now.</summary>
        public static string EndAll(string actor) => Edit(actor, "end-all", "kill switch", s =>
        {
            var now = DateTime.UtcNow;
            foreach (var e in s.Events.Where(e => e.EndUtc > now))
            {
                e.EndUtc = now < e.StartUtc ? e.StartUtc : now;
                e.EndedEarly = true;
            }
            return null;
        });

        // ================================================================== reading

        public static BonusStore Snapshot()
        {
            lock (_lock)
            {
                EnsureLoaded();
                return JsonConvert.DeserializeObject<BonusStore>(Serialize(_store), JsonSettings);
            }
        }

        public sealed class EffectiveRow
        {
            public string Reward { get; set; }
            public string Label { get; set; }
            public double Effective { get; set; }
            public List<SourcePart> Parts { get; set; } = new();
        }

        public sealed class SourcePart
        {
            public string Key { get; set; }
            public string Name { get; set; }
            public string Kind { get; set; }
            public double Mult { get; set; }
            public DateTime EndUtc { get; set; }
        }

        /// <summary>Per reward: every live source's part and the effective (capped) value, for the Live tab and /bonus.</summary>
        public static List<EffectiveRow> Effective(int tier = 99)
        {
            var snap = BonusEngine.Current;
            var now = DateTime.UtcNow;
            var rows = new List<EffectiveRow>();
            foreach (var r in BonusRewards.All)
            {
                var row = new EffectiveRow
                {
                    Reward = r.ToString(),
                    Label = BonusRewards.Label(r),
                    Effective = BonusRules.Mult(snap.Sources, snap.Enabled, snap.Cap, r, Math.Max(tier, BonusRewards.MinTier(r)), now),
                };
                foreach (var s in snap.Sources)
                    if (s.IsLive(now) && s.Mults[(int)r] != 1.0)
                        row.Parts.Add(new SourcePart { Key = s.Key, Name = s.Name, Kind = s.Kind, Mult = s.Mults[(int)r], EndUtc = s.EndUtc });
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>Live sources only (never upcoming ones), for the public panel and /bonus.</summary>
        public static List<BonusSourceEntry> LiveSources()
        {
            var now = DateTime.UtcNow;
            var snap = BonusEngine.Current;
            if (!snap.Enabled)
                return new List<BonusSourceEntry>();
            return snap.Sources.Where(s => s.IsLive(now)).ToList();
        }

        /// <summary>The live bonuses as client lines (ASCII), for /bonus.</summary>
        public static List<string> PlayerLines()
        {
            var now = DateTime.UtcNow;
            var lines = new List<string>();
            var snap = BonusEngine.Current;
            foreach (var s in LiveSources())
            {
                var parts = BonusRewards.All.Where(r => s.Mults[(int)r] > 1.0)
                    .Select(r => BonusRewards.IsFlag(r) ? BonusRewards.Label(r) : $"{BonusRewards.Label(r)} x{s.Mults[(int)r]:0.##}");
                lines.Add($"{s.Name}: {string.Join(", ", parts)} - ends in {CommunityGoalRules.Span(s.EndUtc - now)}.");
            }
            if (lines.Count > 1)
                lines.Add($"Bonuses stack up to x{snap.Cap:0.##} in total.");
            return lines;
        }
    }
}
