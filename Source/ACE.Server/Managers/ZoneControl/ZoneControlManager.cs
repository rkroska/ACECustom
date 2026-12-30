using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using log4net;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using ACE.Database;
using ACE.Database.Models.Shard;
using ACE.DatLoader;
using ACE.DatLoader.FileTypes;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Managers.ZoneScaling;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>
    /// Owns controlled ZONES: named landblock sets, each governing one world Variation, with a per-zone on/off
    /// toggle and a stat profile. A monster is governed when it stands on a zone's landblock AND its variation
    /// equals the zone's Variation. No prestige/tier/boss concepts — one DEFAULT stat set for all monsters in
    /// the zone, plus optional per-monster (WCID) overrides.
    ///
    /// Reuses the <see cref="ZoneScaling"/> models (<see cref="ZoneScalingProfile"/>, stat curves) purely as the
    /// stat payload; the "default variant" is the profile's minion slot (the boss slot is unused post-decouple).
    /// Consumers call <see cref="ResolveForCreature"/> and get a nullable <see cref="EvaluatedProfile"/>.
    /// </summary>
    public static partial class ZoneControlManager
    {
        private static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private const string StoreKey = "zonecontrol_data";

        /// <summary>"KillReward" as a JSON property name - the quoted token followed by optional whitespace and a colon.</summary>
        private static readonly Regex LegacyBountyKey = new Regex("\"KillReward\"(\\s*):", RegexOptions.Compiled);

        /// <summary>
        /// Neither build writes both keys, but a hand edit can leave ONE zone with a "KillReward" and a "Bounty" block; the old
        /// one is then renamed and its rewards merge into the new block's (Sanitize renumbers any clashing ids). Checked per
        /// zone, so zones that each carry only one of the two names - a store part-way through the rename - say nothing.
        /// </summary>
        internal static int CountBothBountyKeys(string json)   // internal: ZoneStoreCompatTests
        {
            try
            {
                return Newtonsoft.Json.Linq.JToken.Parse(json).SelectTokens("$..*").OfType<Newtonsoft.Json.Linq.JObject>()
                    .Count(o => o.Property("KillReward") != null && o.Property("Bounty") != null);
            }
            catch (JsonException)
            {
                return 0;   // the load itself reports a blob that does not parse
            }
        }

        private static void WarnIfBothBountyKeys(string json)
        {
            var both = CountBothBountyKeys(json);
            if (both > 0)
                log.Warn($"[ZoneControl] {both} zone(s) in the store have both a \"KillReward\" and a \"Bounty\" block - the old block is renamed and its rewards merge into the new one.");
        }

        /// <summary>The cantrip -> MODIFIER stat-key rename (2026-08-28). Stat keys are plain JSON
        /// dictionary keys inside the blob, so a stored blob written before the rename still carries
        /// cantrip_* keys; alias them to the modifier_* names before deserializing. The next save
        /// writes the new names and this becomes a no-op. Quoted-token replaces only - the exact
        /// old key in quotes - so nothing else in the blob can match.
        ///
        /// ALSO aliases the SERIALIZED PROFILE MEMBER names renamed in the identifier sweep
        /// (ZoneVariantProfile.CustomModifiers / CustomModifierBands / CustomModifierSlots, formerly
        /// CustomCantrip*): those C# property names ARE the blob's JSON keys, so without the alias a
        /// pre-rename blob's zone pools would silently deserialize to empty.
        ///
        /// AND the ControlledArea "KillReward" block, renamed "Bounty" 2026-09-26 (same shape), so zone bounties saved before
        /// the rename carry over. Only where "KillReward" is a KEY (followed by ':') - a zone or a note that happens to be
        /// named KillReward is left alone (review 2026-09-26 round 2).</summary>
        internal static string UpgradeLegacyStoreKeys(string json)   // internal: ZoneStoreCompatTests
        {
            json = LegacyBountyKey.Replace(json, "\"Bounty\"$1:");

            if (json.IndexOf("cantrip", StringComparison.OrdinalIgnoreCase) < 0)
                return json;
            return json
                .Replace("\"weapon_cantrip_chance\"", "\"weapon_modifier_chance\"")
                .Replace("\"armor_cantrip_chance\"", "\"armor_modifier_chance\"")
                .Replace("\"cantrip_lines_min\"", "\"modifier_lines_min\"")
                .Replace("\"cantrip_lines_max\"", "\"modifier_lines_max\"")
                .Replace("\"cantrip_lines_chance_1\"", "\"modifier_lines_chance_1\"")
                .Replace("\"cantrip_lines_chance_2\"", "\"modifier_lines_chance_2\"")
                .Replace("\"cantrip_lines_chance_3\"", "\"modifier_lines_chance_3\"")
                .Replace("\"cantrip_weight_trash\"", "\"modifier_weight_trash\"")
                .Replace("\"cantrip_weight_mid\"", "\"modifier_weight_mid\"")
                .Replace("\"cantrip_weight_chase\"", "\"modifier_weight_chase\"")
                // serialized ZoneVariantProfile member renames (2026-08-28 identifier sweep)
                .Replace("\"CustomCantrips\"", "\"CustomModifiers\"")
                .Replace("\"CustomCantripBands\"", "\"CustomModifierBands\"")
                .Replace("\"CustomCantripSlots\"", "\"CustomModifierSlots\"");
        }

        /// <summary>Variant instances begin at variation 11 (0 = normal world, 1..10 = retail layers).
        /// Bounded zones (player boundaries) are only allowed at variant instances — Zone Control's own
        /// constant, independent of any other system's tiering.
        ///
        /// SCOPE: the player-boundary minimum, and nothing else. It used to double as the endgame-content
        /// floor inside GetEffectiveVariation, which meant retuning the boundary rule would silently move a
        /// combat gate; that role now belongs to <see cref="VariationManager.EndgameMinVariation"/>. The two
        /// happen to share the value 11 — they are not required to.</summary>
        public const int MinBoundedVariation = 11;

        /// <summary>Top of the endgame variation band. Used ONLY to size the precomputed anchored-Default
        /// table (<see cref="GetAnchoredDefaultProfile"/>); it is the same 25 the three tier lerps in
        /// ZoneModifiers clamp to (TierScale / CatalogBandAt / WeaponBandAt), stated once here so the
        /// table cannot silently cover a narrower range than the ladders do.</summary>
        public const int MaxEndgameVariation = 25;

        // zone name (case-insensitive) -> zone
        private static readonly Dictionary<string, ControlledArea> _areas = new(StringComparer.OrdinalIgnoreCase);
        // RUNTIME zones (e.g. rift runs): live in the lock-free snapshot like any enabled zone, but are NEVER
        // persisted to the shard store and stay out of the admin display index / arealist.
        private static readonly Dictionary<string, ControlledArea> _runtimeAreas = new(StringComparer.OrdinalIgnoreCase);
        // landblock -> zones covering it (ALL zones incl. disabled; used by the locked display/diagnostic paths)
        private static readonly Dictionary<ushort, List<ControlledArea>> _areasByLandblock = new();
        // memo of evaluated bundles for the DISPLAY path (EvaluateForDisplay), keyed "zoneName|default"/"zoneName|w<wcid>"
        private static readonly Dictionary<string, EvaluatedProfile> _evalCache = new();

        // ── Lock-free read snapshot ──
        // The hot combat/effect resolve paths read this immutable snapshot with NO lock. It is rebuilt (copy-on-write)
        // under _lock on every mutation and atomically swapped in. Readers may briefly observe the previous snapshot
        // after an edit (same eventual-consistency the ~2s plugin sync already has) — never a torn/partial state.
        internal sealed class ZoneRef
        {
            public string Name;
            public int Variation;
            public int LandblockCount;                       // for most-specific tie-break
            public EvaluatedProfile Default;                 // precomputed default stat set (rank None) - kept for the callers that want the zone floor
            // RANK LAYERS (2026-09-02): the zone's stat set flattened for each rank (index = ZcRank),
            // and each per-WCID bucket merged onto each rank chain. A monster's rank is read once
            // per resolve (bucket PropBools first, then the creature's own bools) and indexes here.
            public EvaluatedProfile[] ByRank;                // [None, Regular, Leader, Boss]
            public Dictionary<uint, EvaluatedProfile[]> Wcid; // per-WCID, per rank
            public Dictionary<uint, ZcRank> WcidRank;        // the rank a bucket AUTHORS via its PropBools (None = not authored there)
            public HashSet<uint> ExemptWcids;                // master switch (2026-09-03): the zone does not govern these at all
            public HashSet<uint> ExemptGenerators;           // master switch per generator (2026-09-03): nor anything these spawn
            public ZoneEffects Effects;                      // immutable copy (readers never touch the live zone)
            public bool ZoneShare;                           // Zone Share (2026-09-23): the whole zone shares kills as one fellowship
            public bool? KillLuminance;                      // kill luminance switch (2026-12-28), null = zc_lum_bank_max_tier decides
            public BountyConfig Bounty;              // Bounty (2026-09-23): immutable copy
            public ZoneAppearance AppearanceDefault;         // cosmetic default (separate from stats)
            public Dictionary<uint, ZoneAppearance> AppearanceByWcid; // per-WCID cosmetic overlays
        }

        private sealed class Snapshot
        {
            public readonly HashSet<ushort> EnabledLandblocks;
            public readonly Dictionary<ushort, List<ZoneRef>> ByLandblock;   // ENABLED zones only
            // Player-boundary allowlists: variation -> union of landblocks of all BOUNDED zones at that
            // variation, ENABLED OR NOT (the boundary is independent of the zone's stat controls).
            // A variation with no entry has no Zone Control boundary (free roam / legacy fallback).
            public readonly Dictionary<int, HashSet<ushort>> BoundedLandblocksByVariation;
            // Terrain-override spawn redirection (owner 2026-07-21): variation -> lb -> override tag, and
            // variation -> tag -> member landblocks whose BASE (DAT) terrain is that tag (encounter donors).
            // Built for zones carrying overrides, ENABLED OR NOT (a mechanic of the zone's territory, like
            // the boundary). Consumed by Landblock.SpawnEncounters via RedirectEncountersForTerrainOverride.
            public readonly Dictionary<int, Dictionary<ushort, string>> TerrainOverridesByVariation;
            public readonly Dictionary<int, Dictionary<string, List<ushort>>> TerrainDonorsByVariation;
            public Snapshot(HashSet<ushort> enabled, Dictionary<ushort, List<ZoneRef>> byLb,
                Dictionary<int, HashSet<ushort>> boundedByVar,
                Dictionary<int, Dictionary<ushort, string>> terrOvByVar,
                Dictionary<int, Dictionary<string, List<ushort>>> terrDonorsByVar)
            {
                EnabledLandblocks = enabled;
                ByLandblock = byLb;
                BoundedLandblocksByVariation = boundedByVar;
                TerrainOverridesByVariation = terrOvByVar;
                TerrainDonorsByVariation = terrDonorsByVar;
            }
            public static readonly Snapshot Empty =
                new Snapshot(new HashSet<ushort>(), new Dictionary<ushort, List<ZoneRef>>(),
                    new Dictionary<int, HashSet<ushort>>(),
                    new Dictionary<int, Dictionary<ushort, string>>(),
                    new Dictionary<int, Dictionary<string, List<ushort>>>());
        }

        private static volatile Snapshot _snapshot = Snapshot.Empty;

        private static readonly object _lock = new object();
        private static volatile bool _initialized;

        private class Store
        {
            public List<ControlledArea> Areas { get; set; } = new();

            /// <summary>Per-VARIATION Defaults (2026-07-30): variation -> the baseline layer every zone at
            /// that variation inherits, per stat. Absent on older stores = no Defaults = prior behavior.</summary>
            public Dictionary<int, VariationDefault> VariationDefaults { get; set; } = new();

            /// <summary>Live stat resolution (2026-08-22): per-TIER ladder apply state. Absent / empty =
            /// version 0 everywhere = no apply has ever run. See <see cref="GetLadderVersion"/>.</summary>
            public Dictionary<int, LadderApply> LadderApplies { get; set; } = new();

            /// <summary>Per-MONSTER damage multipliers (owner 2026-10-03, "Damage Multiplier" in the Bestiary): wcid ->
            /// factor on ALL the damage that monster deals to players (melee + spells, normal + True Damage), at every
            /// tier and in every zone. Absent = 1.0. Evens out a slow swinger (the Kraken) or softens a monster.</summary>
            public Dictionary<uint, double> DamageMults { get; set; } = new();

            /// <summary>GEAR LOCK LANDBLOCKS (owner 2026-10-05): spots where T11+ gear is suppressed exactly like the two
            /// zone locks (weapons + worn gear), with the locks themselves off. Absent / empty = nowhere.</summary>
            public List<GearLockSpot> GearLockSpots { get; set; } = new();

            /// <summary>ZONE-WIDE BOUNTY (owner 2026-10-05): ONE bounty and ONE timer per character across every T11-T25 zone, so
            /// hopping tiers or zones cannot restart the cooldown. While on it replaces the per-zone bounties at v11+ (a room
            /// dungeon's own Bounty still wins inside the dungeon). Absent = off.</summary>
            public BountyConfig ZoneWideBounty { get; set; } = new();

            /// <summary>REGION BOUNTIES (owner 2026-10-07): one bounty per fixed outdoor region below T11 - Valley of Death and
            /// Thaelaryn Island (T10) - keyed by BountyRegions' key. Absent = off.</summary>
            public Dictionary<string, BountyConfig> RegionBounties { get; set; } = new();

            /// <summary>ITEM BOUNTY REWARD TABLES (owner 2026-11-10): named, weighted tables MYSTERY bounties roll from when they
            /// are done (/zonecontrol bountytable). Absent / empty = none (a mystery bounty can't be applied until its table
            /// exists).</summary>
            public Dictionary<string, BountyRewardTable> BountyRewardTables { get; set; } = new();

            /// <summary>ITEM BOUNTY DROP WEIGHTS PER PLACE (owner 2026-11-10): per bounty weenie (WCID), its live weight in each
            /// place's pool and its off switch (/zonecontrol bountyweight) - see <see cref="BountyPlaceWeights"/>. Absent = the
            /// weenie's own ItemBountyDropWeight in its own places. (An earlier draft's global "BountyDropWeights" key is
            /// ignored: it was never live.)</summary>
            public Dictionary<uint, BountyPlaceWeights> BountyPlaceWeights { get; set; } = new();

            /// <summary>ITEM BOUNTY KILL COUNTS (2026-12-06): per bounty weenie (WCID), the kill count new items get instead of the
            /// weenie's own - see <see cref="BountyKillRange"/>. Absent = the weenie's own count.</summary>
            public Dictionary<uint, BountyKillRange> BountyKills { get; set; } = new();

            /// <summary>ALLOWED PROCS (owner 2026-10-06): proc spell ids that T11+ monsters do NOT force-resist even from gear below
            /// T11 (TierHitGate.IsLowTierCast). Edited with /zonecontrol procallow and the plugin. Absent / empty = none allowed.</summary>
            public List<uint> AllowedProcSpells { get; set; } = new();
        }

        /// <summary>The highest variation a gear lock spot names (the command, SetGearLock and Load share it).</summary>
        public const int GearLockMaxVariation = 1000;

        /// <summary>One gear lock spot: a landblock (0x0001-0xFFFF) and a variation 0-<see cref="GearLockMaxVariation"/>, -1 = every variation.</summary>
        public class GearLockSpot
        {
            public int Landblock { get; set; }
            public int Variation { get; set; } = -1;
        }

        /// <summary>One `ladder apply` state for a tier. Version is a counter an item compares its
        /// ZcResolvedVersion against; AllowNerf = the last apply was passed --nerf, so re-resolution may
        /// LOWER a stamped value (default: apply only raises - owner policy, plan 7b).</summary>
        public class LadderApply
        {
            public int Version { get; set; }
            public bool AllowNerf { get; set; }
            public string AppliedBy { get; set; }
            public DateTime AppliedUtc { get; set; }
        }

        // tier -> ladder apply state. Guarded by _lock; read through the volatile copy below (hot equip path).
        private static readonly Dictionary<int, LadderApply> _ladderApplies = new();
        private static volatile Dictionary<int, LadderApply> _ladderSnapshot = new();

        // wcid -> damage multiplier. Guarded by _lock; read through the volatile copy (every monster hit on a player).
        private static readonly Dictionary<uint, double> _damageMults = new();
        private static volatile Dictionary<uint, double> _damageMultSnapshot = new();
        public const double DamageMultMin = 0.1, DamageMultMax = 10.0;

        // gear lock spots as keys ((variation + 1) << 16 | landblock; variation -1 = every variation -> high half 0).
        // Guarded by _lock; read through the volatile copy (every gear-power gate read, so the empty case must be free).
        private static readonly HashSet<uint> _gearLock = new();
        private static volatile HashSet<uint> _gearLockSnapshot = new();
        private static uint GearLockKey(int landblock, int variation) => ((uint)(variation + 1) << 16) | (uint)(landblock & 0xFFFF);

        // the zone-wide bounty. Guarded by _lock; read through the volatile copy (every kill in a T11+ zone).
        private static BountyConfig _zoneWideBounty = new();
        private static volatile BountyConfig _zoneWideBountySnapshot = new();

        /// <summary>
        /// REGION BOUNTIES (owner 2026-10-07: "We need both Valley of Death and T10 to allow bounties"): fixed outdoor regions
        /// below T11, each with its own bounty. The landblocks are the full-fellowship-share lists Fellowship.GetDistanceScalar
        /// already uses (LandblockCollections). Key = the command / store / wire name; never rename one (stored progress uses it).
        /// </summary>
        public static readonly (string Key, string Name, HashSet<ushort> Landblocks)[] BountyRegions =
        {
            ("vod", "Valley of Death", ACE.Server.Entity.LandblockCollections.ValleyOfDeathLandblocks),
            ("t10", "Thaelaryn Island", ACE.Server.Entity.LandblockCollections.ThaelarynIslandLandblocks),
        };

        // the region bounties by key. Guarded by _lock; read through the volatile copy (every kill in one of the regions).
        private static readonly Dictionary<string, BountyConfig> _regionBounties = new(StringComparer.OrdinalIgnoreCase);
        private static volatile Dictionary<string, BountyConfig> _regionBountySnapshot = new(StringComparer.OrdinalIgnoreCase);

        // item bounty reward tables by name. Guarded by _lock; read through the volatile copy (a mystery bounty applied or done).
        private static readonly Dictionary<string, BountyRewardTable> _bountyRewardTables = new(StringComparer.OrdinalIgnoreCase);
        private static volatile Dictionary<string, BountyRewardTable> _bountyRewardTableSnapshot = new(StringComparer.OrdinalIgnoreCase);

        // item bounty drop weights per place, by bounty WCID. Guarded by _lock; read through the volatile copy of deep copies
        // (a bounty drop roll), which is never changed once published.
        private static readonly Dictionary<uint, BountyPlaceWeights> _bountyPlaceWeights = new();
        private static volatile IReadOnlyDictionary<uint, BountyPlaceWeights> _bountyPlaceWeightSnapshot = new Dictionary<uint, BountyPlaceWeights>();

        // item bounty kill count overrides, by bounty WCID. Guarded by _lock; read through the volatile copy (every new bounty item).
        private static readonly Dictionary<uint, BountyKillRange> _bountyKills = new();
        private static volatile IReadOnlyDictionary<uint, BountyKillRange> _bountyKillSnapshot = new Dictionary<uint, BountyKillRange>();

        // allowed proc spell ids. Guarded by _lock; read through the volatile copy (every proc on a T11+ monster from old gear).
        private static readonly HashSet<uint> _procAllow = new();
        private static volatile HashSet<uint> _procAllowSnapshot = new();

        // variation -> Default layer. Guarded by _lock; copied into the lock-free snapshot at rebuild.
        private static readonly Dictionary<int, VariationDefault> _variationDefaults = new();

        // variation -> the ANCHORED, toggle-applied Default stat layer that ITEMS resolve against
        // (2026-09-01). Rebuilt under _lock in RebuildIndexes, published volatile, read lock-free on the
        // equip path. See GetAnchoredDefaultProfile for why this exists.
        private static volatile Dictionary<int, ZoneVariantProfile> _anchoredDefaults = new();

        // The endgame tiers (variations 11-25) that have at least one ENABLED saved zone with a landblock, ascending
        // (T11+ rares, 2026-10-08). Rebuilt under _lock in RebuildIndexes and published volatile as a fresh array that
        // is never written again, so the per-kill rare roll reads it with no lock and no scan. See EnabledZoneTiers.
        private static volatile int[] _enabledZoneTiers = Array.Empty<int>();

        #region init / persistence

        /// <summary>Public init hook for boot-time callers outside the command surface (e.g. landblock load
        /// deriving its boundary perimeter): guarantees the shard store has been loaded and the lock-free
        /// snapshot published. Cheap after the first call (volatile bool check).</summary>
        public static void EnsureLoaded() => EnsureInitialized();

        private static void EnsureInitialized()
        {
            if (_initialized)
                return;

            lock (_lock)
            {
                if (_initialized)
                    return;

                // Load() is atomic (build-then-commit), so a failure here leaves whatever was already
                // loaded untouched - on first init that is genuinely empty, on a /zonecontrol reload it
                // is the previous good state. Either way the store on disk is never overwritten by a
                // half-read, because Save() only ever writes what a successful Load built.
                try { Load(); }
                catch (Exception ex) { log.Error($"ZoneControlManager: failed to load store; keeping the previously loaded zones ({_areas.Count} zone(s)). {ex}"); }

                _initialized = true;
            }
        }

        /// <summary>
        /// Read the store and swap it in ATOMICALLY (owner 2026-08-23). The live collections are not
        /// touched until the read AND the parse have both succeeded, so a DB blip mid-reload leaves the
        /// zones exactly as they were instead of emptying them.
        ///
        /// This matters more than it looks: every mutation calls <see cref="Save"/>, which serializes
        /// whatever is in memory. Under the old clear-then-read order, a failed reload left memory empty
        /// AND the caller swallowed the exception ("starting empty"), so the next zone edit would write
        /// that empty store straight over the real one in the shard DB. Silent, and unrecoverable without
        /// a backup. Build first, commit last - the throw escapes and the previous state survives.
        /// </summary>
        private static void Load()
        {
            string json = null;
            if (DatabaseManager.ShardConfig.StringExists(StoreKey))
                json = DatabaseManager.ShardConfig.GetString(StoreKey)?.Value;

            // Headroom readout at every start (2026-09-02): the store is one TEXT/MEDIUMTEXT cell, and a
            // full cell fails every later edit. Say how full it is, and shout if the column is still TEXT.
            {
                var bytes = json == null ? 0 : System.Text.Encoding.UTF8.GetByteCount(json);
                var cap = StoreValueCapacity();
                if (cap > 0 && cap < 1_000_000)
                    log.Warn($"[ZoneControl] config_properties_string.value is still a {cap:N0}-byte column (TEXT); the store is {bytes:N0} bytes. " +
                             "Apply DatabaseSetupScripts/Updates/Shard/2026-09-02-00-ZoneControl-Store-Value-MediumText.sql (or run the ALTER) before it fills.");
                else if (cap > 0)
                    log.Info($"[ZoneControl] store loaded: {bytes:N0} bytes of {cap:N0} column capacity.");
                if (cap > 0 && bytes > cap * 0.8)
                    log.Warn($"[ZoneControl] store is at {bytes * 100.0 / cap:0} pct of the column - the next edits may fail to save.");
            }

            if (!string.IsNullOrWhiteSpace(json))
            {
                if (LegacyBountyKey.IsMatch(json))
                    WarnIfBothBountyKeys(json);
                json = UpgradeLegacyStoreKeys(json);
            }

            var store = string.IsNullOrWhiteSpace(json)
                ? new Store()
                : (JsonConvert.DeserializeObject<Store>(json) ?? new Store());

            // ── build into locals; nothing live is disturbed if any of this throws ──
            var areas = new Dictionary<string, ControlledArea>(StringComparer.OrdinalIgnoreCase);
            var variationDefaults = new Dictionary<int, VariationDefault>();
            var ladderApplies = new Dictionary<int, LadderApply>();

            foreach (var a in store.Areas)
            {
                if (a == null || string.IsNullOrWhiteSpace(a.Name)) continue;
                a.Landblocks ??= new HashSet<ushort>();
                a.TerrainOverrides ??= new Dictionary<ushort, string>();
                a.Profile ??= new ZoneScalingProfile();
                a.Profile.WcidOverrides ??= new Dictionary<uint, ZoneVariantProfile>();   // an imported store may carry an explicit null map
                a.Effects ??= new ZoneEffects();
                a.AppearanceDefault ??= new ZoneAppearance();
                a.AppearanceByWcid ??= new Dictionary<uint, ZoneAppearance>();
                MigrateAppearanceProps(a);
                areas[a.Name] = a;
            }

            // Per-variation Defaults. Absent on pre-2026-07-30 stores -> empty -> zones resolve exactly as before.
            if (store.VariationDefaults != null)
            {
                foreach (var kv in store.VariationDefaults)
                {
                    if (kv.Value == null) continue;
                    kv.Value.Profile ??= new ZoneVariantProfile();
                    kv.Value.Effects ??= new ZoneEffects();
                    kv.Value.Appearance ??= new ZoneAppearance();
                    variationDefaults[kv.Key] = kv.Value;
                }
            }

            if (store.LadderApplies != null)
                foreach (var kv in store.LadderApplies)
                    if (kv.Value != null)
                        ladderApplies[kv.Key] = kv.Value;

            var damageMults = new Dictionary<uint, double>();
            if (store.DamageMults != null)
                foreach (var kv in store.DamageMults)
                    if (kv.Value >= DamageMultMin && kv.Value <= DamageMultMax && kv.Value != 1.0)
                        damageMults[kv.Key] = kv.Value;

            var gearLock = new HashSet<uint>();
            if (store.GearLockSpots != null)
                foreach (var g in store.GearLockSpots)
                {
                    if (g != null && g.Landblock > 0 && g.Landblock <= 0xFFFF && g.Variation >= -1 && g.Variation <= GearLockMaxVariation)
                        gearLock.Add(GearLockKey(g.Landblock, g.Variation));
                    else if (g != null)
                        log.Warn($"[ZoneControl] gear lock spot {g.Landblock:X4} variation {g.Variation} is out of range - dropped (the next save removes it)");
                }

            var zoneWideBounty = store.ZoneWideBounty ?? new BountyConfig();
            var regionBounties = new Dictionary<string, BountyConfig>(StringComparer.OrdinalIgnoreCase);
            if (store.RegionBounties != null)
                foreach (var kv in store.RegionBounties)
                    if (kv.Value != null && FindBountyRegion(kv.Key) != null)
                        regionBounties[kv.Key.ToLowerInvariant()] = kv.Value.Clone();
            var rewardTables = new Dictionary<string, BountyRewardTable>(StringComparer.OrdinalIgnoreCase);
            if (store.BountyRewardTables != null)
                foreach (var kv in store.BountyRewardTables)
                {
                    // lower-cased BEFORE the check (names are stored lower case; a hand edit with "Mystery" is kept, as "mystery")
                    var key = (kv.Key ?? "").Trim().ToLowerInvariant();
                    if (kv.Value != null && IsValidRewardTableName(key))
                        rewardTables[key] = kv.Value.Clone();
                    else
                        log.Warn($"[ZoneControl] bounty reward table '{kv.Key}' has an invalid name or no data - dropped (the next save removes it)");
                }
            var placeWeights = new Dictionary<uint, BountyPlaceWeights>();
            if (store.BountyPlaceWeights != null)
                foreach (var kv in store.BountyPlaceWeights)
                {
                    if (kv.Key == 0 || kv.Value == null) continue;
                    var entry = kv.Value.Clone();
                    entry.Sanitize(IsBountyPlaceKey);   // an unknown place (a hand edit) is dropped, weights held to the cap
                    if (!entry.IsEmpty) placeWeights[kv.Key] = entry;
                }
            var killCounts = ValidBountyKills(store.BountyKills, BountyManager.MaxKills,
                (wcid, r) => log.Warn($"[ZoneControl] bounty kill count for {wcid} is out of range ({r.Min}-{r.Max}) - dropped (the next save removes it)"));
            var procAllow = new HashSet<uint>((store.AllowedProcSpells ?? new List<uint>()).Where(id => id != 0));

            // ── commit: from here on nothing can throw ──
            _areas.Clear();
            foreach (var kv in areas) _areas[kv.Key] = kv.Value;
            _variationDefaults.Clear();
            foreach (var kv in variationDefaults) _variationDefaults[kv.Key] = kv.Value;
            _ladderApplies.Clear();
            foreach (var kv in ladderApplies) _ladderApplies[kv.Key] = kv.Value;
            _evalCache.Clear();
            _ladderSnapshot = new Dictionary<int, LadderApply>(_ladderApplies);
            _damageMults.Clear();
            foreach (var kv in damageMults) _damageMults[kv.Key] = kv.Value;
            _damageMultSnapshot = new Dictionary<uint, double>(_damageMults);
            _gearLock.Clear();
            foreach (var k in gearLock) _gearLock.Add(k);
            _gearLockSnapshot = new HashSet<uint>(_gearLock);
            _zoneWideBounty = zoneWideBounty;
            _zoneWideBountySnapshot = zoneWideBounty.Clone();
            _regionBounties.Clear();
            foreach (var kv in regionBounties) _regionBounties[kv.Key] = kv.Value;
            _regionBountySnapshot = CloneRegionBounties();
            _bountyRewardTables.Clear();
            foreach (var kv in rewardTables) _bountyRewardTables[kv.Key] = kv.Value;
            _bountyRewardTableSnapshot = CloneBountyRewardTables();
            _bountyPlaceWeights.Clear();
            foreach (var kv in placeWeights) _bountyPlaceWeights[kv.Key] = kv.Value;
            _bountyPlaceWeightSnapshot = CloneBountyPlaceWeights();
            _bountyKills.Clear();
            foreach (var kv in killCounts) _bountyKills[kv.Key] = kv.Value;
            _bountyKillSnapshot = CloneBountyKills();
            _procAllow.Clear();
            foreach (var id in procAllow) _procAllow.Add(id);
            _procAllowSnapshot = new HashSet<uint>(_procAllow);

            RebuildIndexes();
            ResetSavedSections();
        }

        /// <summary>One-time carry-over: Phase 1 stamped appearance through the generic prop pipe (PaletteTemplate
        /// int 3, Shade float 12, DefaultScale float 39, Translucency float 76, CreatureVariant int 9038). Move any
        /// such props out of the stat/prop buckets into the dedicated appearance layer so cosmetic edits no longer
        /// ride the per-WCID stat bucket. Idempotent: after the move there are no appearance-id props left to find.</summary>
        private static void MigrateAppearanceProps(ControlledArea a)
        {
            MigrateAppearancePropsFromVariant(a.Profile.Minion, a.AppearanceDefault);

            List<uint> emptiedStatBuckets = null;
            foreach (var kv in a.Profile.WcidOverrides)
            {
                if (kv.Value == null) continue;
                if (!a.AppearanceByWcid.TryGetValue(kv.Key, out var ap) || ap == null)
                    a.AppearanceByWcid[kv.Key] = ap = new ZoneAppearance();

                var moved = MigrateAppearancePropsFromVariant(kv.Value, ap);

                // If pulling the appearance props emptied this per-WCID STAT bucket entirely, drop it so the mob
                // resolves to the zone default again — a lingering empty bucket would otherwise keep detaching it
                // from scaling (the very coupling this split removes, for data authored under Phase 1).
                if (moved && VariantIsEmpty(kv.Value))
                    (emptiedStatBuckets ??= new List<uint>()).Add(kv.Key);

                if (ap.IsEmpty)
                    a.AppearanceByWcid.Remove(kv.Key); // never created an appearance override we didn't need
            }
            if (emptiedStatBuckets != null)
                foreach (var w in emptiedStatBuckets)
                    a.Profile.WcidOverrides.Remove(w);
        }

        private static bool MigrateAppearancePropsFromVariant(ZoneScaling.ZoneVariantProfile vp, ZoneAppearance ap)
        {
            var moved = false;
            if (vp?.PropInts != null)
            {
                if (vp.PropInts.TryGetValue(3, out var pal)) { ap.PaletteTemplate ??= (int)pal; vp.PropInts.Remove(3); moved = true; }
                if (vp.PropInts.TryGetValue(9038, out var shiny)) { ap.Shiny ??= shiny != 0; vp.PropInts.Remove(9038); moved = true; }
            }
            if (vp?.PropFloats != null)
            {
                if (vp.PropFloats.TryGetValue(12, out var shade)) { ap.Shade ??= shade; vp.PropFloats.Remove(12); moved = true; }
                if (vp.PropFloats.TryGetValue(39, out var scale)) { ap.Scale ??= scale; vp.PropFloats.Remove(39); moved = true; }
                if (vp.PropFloats.TryGetValue(76, out var trans)) { ap.Translucency ??= trans; vp.PropFloats.Remove(76); moved = true; }
            }
            return moved;
        }

        /// <summary>True when a stat/prop variant bucket carries nothing at all — used to prune a per-WCID bucket
        /// that held only appearance props before migration moved them to the appearance layer.</summary>
        private static bool VariantIsEmpty(ZoneScaling.ZoneVariantProfile vp)
        {
            return (vp.Stats == null || vp.Stats.Count == 0)
                && (vp.BodyParts == null || vp.BodyParts.Count == 0)
                && (vp.PropInts == null || vp.PropInts.Count == 0)
                && (vp.PropInt64s == null || vp.PropInt64s.Count == 0)
                && (vp.PropFloats == null || vp.PropFloats.Count == 0)
                && (vp.PropBools == null || vp.PropBools.Count == 0)
                && (vp.CustomModifiers == null || vp.CustomModifiers.Count == 0)
                && (vp.CustomModifierBands == null || vp.CustomModifierBands.Count == 0)
                && (vp.CustomModifierSlots == null || vp.CustomModifierSlots.Count == 0)
                && (vp.CustomSpecials == null || vp.CustomSpecials.Count == 0)
                && (vp.CustomWeaponCards == null || vp.CustomWeaponCards.Count == 0)
                && (vp.CurrencyDrops == null || vp.CurrencyDrops.Count == 0)
                && (vp.SpellRules == null || vp.SpellRules.Count == 0);
        }

        /// <summary>
        /// Capacity of config_properties_string.value in bytes (2026-09-02): TEXT = 65,535, MEDIUMTEXT =
        /// 16,777,215. Read once from information_schema; -1 when the query fails (logged, never fatal).
        /// WHY: the store JSON hit 62,843 bytes on a TEXT column that night and the next write failed
        /// with ERROR 1406 - a plugin edit would have thrown the same way with nobody watching, and on a
        /// non-strict SQL mode it would have TRUNCATED the JSON silently. Save() refuses to write past
        /// the capacity; Load() logs the headroom at every start.
        /// </summary>
        private static long _storeCapacity = long.MinValue;   // MinValue = not queried yet
        private static long StoreValueCapacity()
        {
            if (_storeCapacity != long.MinValue) return _storeCapacity;
            try
            {
                using var ctx = new ACE.Database.Models.Shard.ShardDbContext();
                var rows = ctx.Database.SqlQueryRaw<long>(
                    "SELECT CAST(CHARACTER_OCTET_LENGTH AS SIGNED) AS `Value` FROM information_schema.COLUMNS " +   // OCTET: Save() compares UTF-8 BYTES (review 2026-09-03)
                    "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'config_properties_string' AND COLUMN_NAME = 'value'")
                    .AsEnumerable().ToList();
                _storeCapacity = rows.Count > 0 ? rows[0] : -1;
            }
            catch (Exception ex)
            {
                log.Warn($"[ZoneControl] could not read config_properties_string.value capacity: {ex.Message}");
                _storeCapacity = -1;
            }
            return _storeCapacity;
        }

        /// <summary>The live store as JSON, exactly what Save writes (settings transfer, /settings export).</summary>
        public static string ExportStoreJson()
        {
            EnsureInitialized();
            lock (_lock)
                return JsonConvert.SerializeObject(BuildStore());
        }

        /// <summary>Replaces the whole store with a settings-transfer one (/settings import ... apply): checks it reads as a
        /// store and fits the column BEFORE anything is written, then saves and reloads it live under one hold of _lock (no
        /// Zone Control edit can land in between and overwrite it). The reload is the same build-first load the server start
        /// uses; if it fails, the previous store is written back, the previous zones keep running and the error is thrown.</summary>
        public static void ImportStoreJson(string json)
        {
            // logged like any save: every part the import changed, as one batch (a plain reload would only reset the baseline)
            lock (_lock)
            {
                EnsureInitialized();
                var before = _savedSections;
                ImportStoreJsonCore(json);
                var after = _savedSections;
                ZoneControlChangeLog.RecordSections(DiffSections(before, after), ZoneControlChangeLog.CurrentActor, null, "settings import");
            }
        }

        /// <summary>The import itself, not logged: <see cref="RevertSection"/> logs its own entry around it.</summary>
        private static void ImportStoreJsonCore(string json)
        {
            json = UpgradeLegacyStoreKeys(json ?? "");
            var parsed = JsonConvert.DeserializeObject<Store>(json);
            if (parsed == null)
                throw new FormatException("the Zone Control part does not read as a store.");
            if (parsed.Areas == null)
                throw new FormatException("the Zone Control part has no areas list.");
            var bytes = System.Text.Encoding.UTF8.GetByteCount(json);
            lock (_lock)
            {
                var cap = StoreValueCapacity();
                if (cap > 0 && bytes > cap)
                    throw new InvalidOperationException($"Zone Control store is {bytes:N0} bytes; the DB column holds {cap:N0}. Widen config_properties_string.value to MEDIUMTEXT first.");
                var previous = DatabaseManager.ShardConfig.GetString(StoreKey);   // null = this server has no store row yet
                WriteStore(previous != null, json);
                try { Reload(); }
                catch (Exception ex)
                {
                    // put the shard back exactly as it was - the old value, or no row at all - so a restart never loads
                    // the import that just failed; a failed restore is logged and the reload error still goes up
                    try
                    {
                        if (previous != null) WriteStore(true, previous.Value);
                        else DatabaseManager.ShardConfig.RemoveString(StoreKey);
                    }
                    catch (Exception restoreEx)
                    {
                        log.Error($"[ZoneControl] settings import failed to reload ({ex.GetBaseException().Message}) AND the previous store could not be put back: {restoreEx.GetBaseException().Message}. Check the {StoreKey} row before the next restart.");
                    }
                    throw;
                }
            }
            log.Info($"[ZoneControl] store replaced by a settings import ({bytes:N0} bytes) and reloaded.");
        }

        private static void WriteStore(bool exists, string json)
        {
            if (exists)
                DatabaseManager.ShardConfig.SaveString(new ConfigPropertiesString { Key = StoreKey, Value = json, Description = "Zone Control store (JSON)" });
            else
                DatabaseManager.ShardConfig.AddString(StoreKey, json, "Zone Control store (JSON)");
        }

        private static Store BuildStore() => new Store
        {
            Areas = _areas.Values.ToList(),
            VariationDefaults = new Dictionary<int, VariationDefault>(_variationDefaults),
            LadderApplies = new Dictionary<int, LadderApply>(_ladderApplies),
            DamageMults = new Dictionary<uint, double>(_damageMults),
            GearLockSpots = _gearLock.OrderBy(k => k).Select(k => new GearLockSpot { Landblock = (int)(k & 0xFFFF), Variation = (int)(k >> 16) - 1 }).ToList(),
            ZoneWideBounty = _zoneWideBounty,
            RegionBounties = new Dictionary<string, BountyConfig>(_regionBounties),
            BountyRewardTables = new Dictionary<string, BountyRewardTable>(_bountyRewardTables),
            BountyPlaceWeights = _bountyPlaceWeights.ToDictionary(kv => kv.Key, kv => kv.Value.Clone()),
            BountyKills = _bountyKills.ToDictionary(kv => kv.Key, kv => kv.Value.Clone()),
            AllowedProcSpells = _procAllow.OrderBy(x => x).ToList(),
        };

        private static void Save()
        {
            var store = BuildStore();
            _ladderSnapshot = new Dictionary<int, LadderApply>(_ladderApplies);
            var jsonOut = JsonConvert.SerializeObject(store);

            // SIZE GUARD (2026-09-02): never hand the DB a value it cannot hold. The in-memory store keeps
            // the edit (so the operator sees their number) but the DB keeps the LAST GOOD store, and the
            // log says exactly why. The fix is the shard update 2026-09-02-00-ZoneControl-Store-Value-MediumText.sql.
            var bytes = System.Text.Encoding.UTF8.GetByteCount(jsonOut);
            var cap = StoreValueCapacity();
            if (cap > 0 && bytes > cap)
            {
                log.Error($"[ZoneControl] STORE NOT SAVED: {bytes:N0} bytes exceeds config_properties_string.value capacity {cap:N0}. " +
                          "Widen the column (ALTER TABLE config_properties_string MODIFY value MEDIUMTEXT) and re-save. The edit is in memory only until then.");
                { _evalCache.Clear(); RebuildIndexes(); throw new InvalidOperationException($"Zone Control store is {bytes:N0} bytes; the DB column holds {cap:N0}. Widen config_properties_string.value to MEDIUMTEXT."); }   // keep the snapshot in step with the in-memory edit (review 2026-09-03 H3)
            }
            if (cap > 0 && bytes > cap * 0.8)
                log.Warn($"[ZoneControl] store is {bytes:N0} of {cap:N0} bytes ({bytes * 100.0 / cap:0} pct of the column). Widen the column before it fills.");

            try
            {
                if (DatabaseManager.ShardConfig.StringExists(StoreKey))
                    DatabaseManager.ShardConfig.SaveString(new ConfigPropertiesString { Key = StoreKey, Value = jsonOut, Description = "Zone Control store (JSON)" });
                else
                    DatabaseManager.ShardConfig.AddString(StoreKey, jsonOut, "Zone Control store (JSON)");
            }
            catch (Exception ex)
            {
                log.Error($"[ZoneControl] STORE SAVE FAILED ({bytes:N0} bytes, column capacity {cap:N0}): {ex.GetBaseException().Message}");
                throw;
            }
            // logged only once the store is really written; a failed write leaves the baseline alone, so the next good save logs it
            LogSavedSections(store);
            _evalCache.Clear();
            RebuildIndexes();
        }

        /// <summary>Called under _lock after any load/mutation. Rebuilds the locked display index AND the immutable
        /// lock-free read snapshot, then atomically publishes the snapshot.</summary>
        private static void RebuildIndexes()
        {
            // (1) Display index: every zone (incl. disabled), holding live ControlledArea refs (locked readers only).
            _areasByLandblock.Clear();
            foreach (var area in _areas.Values)
                foreach (var lb in area.Landblocks)
                {
                    if (!_areasByLandblock.TryGetValue(lb, out var list))
                        _areasByLandblock[lb] = list = new List<ControlledArea>();
                    list.Add(area);
                }

            // (2) Lock-free snapshot: ENABLED zones only, fully precomputed + copied so readers touch nothing mutable.
            var enabledLbs = new HashSet<ushort>();
            var byLb = new Dictionary<ushort, List<ZoneRef>>();
            var boundedByVar = new Dictionary<int, HashSet<ushort>>();
            var terrOvByVar = new Dictionary<int, Dictionary<ushort, string>>();
            var terrDonorsByVar = new Dictionary<int, Dictionary<string, List<ushort>>>();
            var enabledTiers = new SortedSet<int>();
            foreach (var area in _areas.Values)
            {
                // Boundary allowlist: union the landblocks of every BOUNDED zone per variation —
                // INDEPENDENT of Enabled (owner 2026-07-21): the wall stays up while the zone's stat
                // controls are off. Enabled governs stats/mechanics/loot; Bounded governs the boundary.
                // Runtime zones (rifts) are deliberately excluded — they never bound players.
                if (area.Bounded)
                {
                    if (!boundedByVar.TryGetValue(area.Variation, out var set))
                        boundedByVar[area.Variation] = set = new HashSet<ushort>();
                    set.UnionWith(area.Landblocks);
                }

                // Terrain-override spawn redirection (owner 2026-07-21, independent of Enabled): record
                // this zone's overrides and, for zones that HAVE overrides, classify every member block's
                // BASE terrain once (DatManager caches the reads) as the donor index — "mark a block
                // obsidian and it draws its encounter camps from the zone's real obsidian blocks".
                if (area.TerrainOverrides is { Count: > 0 })
                {
                    if (!terrOvByVar.TryGetValue(area.Variation, out var ovMap))
                        terrOvByVar[area.Variation] = ovMap = new Dictionary<ushort, string>();
                    foreach (var kv in area.TerrainOverrides)
                        ovMap[kv.Key] = kv.Value;

                    if (!terrDonorsByVar.TryGetValue(area.Variation, out var donorMap))
                        terrDonorsByVar[area.Variation] = donorMap = new Dictionary<string, List<ushort>>();
                    foreach (var lb in area.Landblocks)
                    {
                        var baseTag = ClassifyLandblockTerrain(lb);
                        if (string.IsNullOrEmpty(baseTag)) continue;
                        if (!donorMap.TryGetValue(baseTag, out var list))
                            donorMap[baseTag] = list = new List<ushort>();
                        if (!list.Contains(lb)) list.Add(lb);
                    }
                }

                if (!area.Enabled)
                    continue;

                // a tier "has a zone" when a saved, enabled zone at that variation covers at least one landblock.
                // Runtime zones (3) are left out on purpose: a rift run coming and going must not move a player's
                // own tier - and with it their rare odds - from one kill to the next.
                if (area.Variation >= MinBoundedVariation && area.Variation <= MaxEndgameVariation && area.Landblocks.Count > 0)
                    enabledTiers.Add(area.Variation);

                var zr = BuildZoneRef(area);
                foreach (var lb in area.Landblocks)
                {
                    enabledLbs.Add(lb);
                    if (!byLb.TryGetValue(lb, out var list))
                        byLb[lb] = list = new List<ZoneRef>();
                    list.Add(zr);
                }
            }
            _enabledZoneTiers = enabledTiers.ToArray();       // volatile publish

            // (3) Runtime zones (never persisted, not in the display index): same snapshot treatment as (2).
            foreach (var area in _runtimeAreas.Values)
            {
                if (!area.Enabled)
                    continue;

                var zr = BuildZoneRef(area);
                foreach (var lb in area.Landblocks)
                {
                    enabledLbs.Add(lb);
                    if (!byLb.TryGetValue(lb, out var list))
                        byLb[lb] = list = new List<ZoneRef>();
                    list.Add(zr);
                }
            }

            // (4) Anchored Default profiles for ITEM resolution. Built for the whole endgame band, not just
            // the authored variations: a v20 zone with no Default of its own still has to resolve items
            // against v11's anchor board, which is exactly the case that was falling through to the ladder.
            var anchored = new Dictionary<int, ZoneVariantProfile>();
            for (var v = MinBoundedVariation; v <= MaxEndgameVariation; v++)
                AddAnchored(anchored, v);
            foreach (var v in _variationDefaults.Keys)        // authored outside the band (none today) still resolves
                AddAnchored(anchored, v);
            _anchoredDefaults = anchored;                     // volatile publish

            var previous = _snapshot;
            _snapshot = new Snapshot(enabledLbs, byLb, boundedByVar, terrOvByVar, terrDonorsByVar); // volatile publish

            // Boundary perimeter upkeep: markers spawn at landblock load, so when a mutation changes any
            // variation's bounded union, already-loaded landblocks at that variation must re-derive their
            // lantern perimeter. Refresh only enqueues per-landblock actions (no locks taken), so calling
            // it here under _lock is safe.
            foreach (var v in previous.BoundedLandblocksByVariation.Keys.Union(boundedByVar.Keys))
            {
                previous.BoundedLandblocksByVariation.TryGetValue(v, out var before);
                boundedByVar.TryGetValue(v, out var after);
                var changed = before == null ? after != null : (after == null || !before.SetEquals(after));
                if (changed)
                    LandblockManager.EnqueueRefreshLoadedZoneBoundaryMarkers(v);
            }
        }

        /// <summary>Register (or replace) a RUNTIME zone: participates in lock-free resolution exactly like an
        /// enabled saved zone, but is never written to the shard store and never appears in admin listings.
        /// Used by transient systems (rift runs). Caller must remove it again via <see cref="RemoveRuntimeZone"/>.</summary>
        public static void RegisterRuntimeZone(ControlledArea area)
        {
            if (area == null || string.IsNullOrWhiteSpace(area.Name))
                return;

            EnsureInitialized();
            lock (_lock)
            {
                area.Landblocks ??= new HashSet<ushort>();
                area.Profile ??= new ZoneScalingProfile();
                area.Effects ??= new ZoneEffects();
                area.Bounded = false; // runtime zones (rift runs) never bound players
                _runtimeAreas[area.Name] = area;
                RebuildIndexes();
            }
        }

        /// <summary>Remove a runtime zone registered via <see cref="RegisterRuntimeZone"/>. No-op if absent.</summary>
        public static void RemoveRuntimeZone(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return;

            EnsureInitialized();
            lock (_lock)
            {
                if (_runtimeAreas.Remove(name))
                    RebuildIndexes();
            }
        }

        /// <summary>
        /// Build the immutable per-zone read record. THIS is where the Default layer is applied: the
        /// <c>VariationDefault -&gt; zone -&gt; wcid</c> merge happens once here, at snapshot-build time, and the
        /// result is a fully-resolved <see cref="EvaluatedProfile"/> per bucket. The combat hot path therefore
        /// stays exactly one dictionary lookup with ZERO per-hit merge cost — the whole point of doing it here.
        ///
        /// Runtime zones (rifts, negative variations) get no Default: <see cref="DefaultFor"/> returns null for
        /// any variation without an authored entry, and rift variations never have one.
        /// </summary>
        private static ZoneRef BuildZoneRef(ControlledArea area)
        {
            var def = DefaultFor(area.Variation);

            // RANK LAYERS (2026-09-02): one flattened chain per rank. Each layer is flattened for the
            // rank FIRST (ForRank), then the layers merge in scope order - tier Default (with the v11
            // anchor under it) -> zone -> per-WCID bucket - so a zone's Default row beats a tier's
            // rank row (owner D2). Effects/Appearance below stay on the variation's own Default.
            var byRank = new EvaluatedProfile[ZoneRank.All.Length];
            var wcid = new Dictionary<uint, EvaluatedProfile[]>();
            var wcidRank = new Dictionary<uint, ZcRank>();
            foreach (var kv in area.Profile.WcidOverrides)
            {
                wcid[kv.Key] = new EvaluatedProfile[ZoneRank.All.Length];
                wcidRank[kv.Key] = ZoneRank.FromPropBools(kv.Value?.PropBools);
            }
            // A rank that NO layer in this zone's chain authors (tier Default, its v11 anchor, the zone
            // layer; buckets never carry Ranks) flattens to exactly the Default row, so its profiles are
            // ALIASED to the None ones instead of re-merged - the rank rewrite made every Save ~4x the
            // work under _lock for zones that author no rank row at all (review 2026-09-04 M3).
            // EvaluatedProfile is immutable, so sharing the reference is safe. ZoneRank.All lists None first.
            var ownDefault = def?.Profile;
            var anchorDefault = area.Variation > 11 ? DefaultFor(11)?.Profile : null;
            var zoneMinion = area.Profile.Minion;
            bool RankAuthored(ZcRank r) => r == ZcRank.None
                || ownDefault?.RankLayer(r) != null
                || anchorDefault?.RankLayer(r) != null
                || zoneMinion?.RankLayer(r) != null;
            foreach (var rank in ZoneRank.All)
            {
                if (!RankAuthored(rank))
                {
                    byRank[(int)rank] = byRank[(int)ZcRank.None];
                    foreach (var kv in area.Profile.WcidOverrides)
                        wcid[kv.Key][(int)rank] = wcid[kv.Key][(int)ZcRank.None];
                    continue;
                }
                var defProfile = AnchoredDefaultProfileFor(area.Variation, rank);
                var zoneLayer = area.Profile.Minion?.ForRank(rank);
                byRank[(int)rank] = EvaluateVariant(area.Name, ZoneVariantProfile.Merge(defProfile, zoneLayer));
                // per-WCID = the rank chain + that monster's bucket (per stat, NOT a wholesale replacement)
                foreach (var kv in area.Profile.WcidOverrides)
                    wcid[kv.Key][(int)rank] = EvaluateVariant(area.Name, ZoneVariantProfile.Merge(defProfile, zoneLayer, kv.Value));
            }

            // appearance layers the same way: Default -> zone -> wcid, per field
            var apZone = ZoneAppearance.Merge(def?.Appearance, area.AppearanceDefault) ?? new ZoneAppearance();
            var apWcid = new Dictionary<uint, ZoneAppearance>();
            if (area.AppearanceByWcid != null)
                foreach (var kv in area.AppearanceByWcid)
                {
                    if (kv.Value == null || kv.Value.IsEmpty) continue;
                    apWcid[kv.Key] = kv.Value.Clone();
                }

            return new ZoneRef
            {
                Name = area.Name,
                Variation = area.Variation,
                LandblockCount = area.Landblocks.Count,
                Default = byRank[(int)ZcRank.None],
                ByRank = byRank,
                Wcid = wcid,
                WcidRank = wcidRank,
                ExemptWcids = area.Profile.ExemptWcids != null ? new HashSet<uint>(area.Profile.ExemptWcids) : new HashSet<uint>(),
                ExemptGenerators = area.Profile.ExemptGenerators != null ? new HashSet<uint>(area.Profile.ExemptGenerators) : new HashSet<uint>(),
                Effects = ZoneEffects.Merge(def?.Effects, area.Effects),
                ZoneShare = area.ZoneShare,
                KillLuminance = area.KillLuminance,
                Bounty = area.Bounty?.Clone(),
                AppearanceDefault = apZone,
                AppearanceByWcid = apWcid,
            };
        }

        /// <summary>Flatten a variant profile's stat curves to an immutable EvaluatedProfile (flat: tier 1 = base).
        /// Body-part overrides and prop stamps are deep-COPIED so lock-free readers never touch the live
        /// (admin-mutable) dictionaries.</summary>
        private static EvaluatedProfile EvaluateVariant(string zoneName, ZoneVariantProfile variantProfile)
        {
            var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            Dictionary<int, ZoneBodyPart> bodyParts = null;
            Dictionary<int, long> propInts = null, propInt64s = null;
            Dictionary<int, double> propFloats = null;
            Dictionary<int, bool> propBools = null;
            List<int> customModifiers = null;
            Dictionary<int, ModifierBand> modifierBands = null;
            List<ZoneCurrencyDrop> currencyDrops = null;
            List<ZoneSpellRule> spellRules = null;

            if (variantProfile != null)
            {
                foreach (var kvp in variantProfile.Stats)
                    values[kvp.Key] = kvp.Value.Evaluate(1);

                // STAT OFF-FLAGS (2026-08-29): a merged toggle of FALSE makes the stat evaluate as
                // ABSENT - Has() misses, every consumer falls back - which is what lets a zone or a
                // single WCID exempt itself from a stat its tier Default authors. Applied here, once,
                // so all three published shapes (zone default, per-wcid, display) agree.
                if (variantProfile.StatToggles is { Count: > 0 })
                    foreach (var kvp in variantProfile.StatToggles)
                        if (!kvp.Value)
                            values.Remove(kvp.Key);

                if (variantProfile.BodyParts is { Count: > 0 })
                {
                    bodyParts = new Dictionary<int, ZoneBodyPart>(variantProfile.BodyParts.Count);
                    foreach (var kvp in variantProfile.BodyParts)
                        if (kvp.Value != null && !kvp.Value.IsEmpty)
                            bodyParts[kvp.Key] = kvp.Value.Clone();
                }

                if (variantProfile.PropInts is { Count: > 0 }) propInts = new Dictionary<int, long>(variantProfile.PropInts);
                if (variantProfile.PropInt64s is { Count: > 0 }) propInt64s = new Dictionary<int, long>(variantProfile.PropInt64s);
                if (variantProfile.PropFloats is { Count: > 0 }) propFloats = new Dictionary<int, double>(variantProfile.PropFloats);
                if (variantProfile.PropBools is { Count: > 0 }) propBools = new Dictionary<int, bool>(variantProfile.PropBools);
                if (variantProfile.CustomModifiers is { Count: > 0 }) customModifiers = new List<int>(variantProfile.CustomModifiers);

                if (variantProfile.CustomModifierBands is { Count: > 0 })
                {
                    modifierBands = new Dictionary<int, ModifierBand>(variantProfile.CustomModifierBands.Count);
                    foreach (var kvp in variantProfile.CustomModifierBands)
                        if (kvp.Value != null)
                            modifierBands[kvp.Key] = kvp.Value.Clone();
                }

                if (variantProfile.CurrencyDrops is { Count: > 0 })
                {
                    currencyDrops = new List<ZoneCurrencyDrop>(variantProfile.CurrencyDrops.Count);
                    foreach (var d in variantProfile.CurrencyDrops)
                        if (d != null && d.Wcid != 0)
                            currencyDrops.Add(d.Clone());
                }

                if (variantProfile.SpellRules is { Count: > 0 })
                {
                    spellRules = new List<ZoneSpellRule>(variantProfile.SpellRules.Count);
                    foreach (var r in variantProfile.SpellRules)
                        if (r != null && r.SpellId != 0)
                            spellRules.Add(r.Clone());
                }
            }

            return new EvaluatedProfile(zoneName, 1, ZoneVariant.Minion, values, bodyParts, propInts, propInt64s, propFloats, propBools, customModifiers, currencyDrops, spellRules, modifierBands,
                variantProfile?.CustomModifierSlots, variantProfile?.CustomSpecials, variantProfile?.CustomWeaponCards);
        }

        // CopyEffects removed 2026-07-30 — ZoneEffects.Merge(default, zone) both layers AND clones.

        /// <summary>The authored Default layer for a variation, or null when none exists (which is every
        /// variation until one is authored, and always for rift/runtime negative variations). Call under
        /// _lock, or from RebuildIndexes which already holds it.</summary>
        private static VariationDefault DefaultFor(int variation)
            => _variationDefaults.TryGetValue(variation, out var d) ? d : null;

        /// <summary>
        /// The Default STAT layer stack for a variation (owner 2026-08-30, the per-tier authoring
        /// toggle): for endgame variations ABOVE 11, the v11 Default is the ANCHOR LAYER
        /// underneath the variation's own Default. v11 holds the whole T11/T25 anchor board
        /// (GetT lerps its base/_t25 pairs by tier), and a per-tier Default's flat values SHADOW
        /// the lerp per stat (ZoneVariantProfile.Merge's shadow rule). Before this, a T12+ zone
        /// merged DefaultFor(itsOwnVariation) alone - null in practice - so the anchors authored
        /// on v11 never reached it at all (the gap found 2026-08-30: the anchored model only ever
        /// worked at v11). v11 itself and retail variations (10 and below) are unchanged: one
        /// layer, no anchor underlay. STATS ONLY - Effects/Appearance keep reading the
        /// variation's own Default.
        /// </summary>
        private static ZoneVariantProfile AnchoredDefaultProfileFor(int variation, ZcRank rank = ZcRank.None)
            => AnchoredDefault(variation, rank, v => DefaultFor(v)?.Profile);

        /// <summary>The body of <see cref="AnchoredDefaultProfileFor"/> with the Default rows supplied by the caller, so the change preview
        /// can run the exact same stack over an edited copy of one Default (ZoneControlManager.Preview.cs).</summary>
        private static ZoneVariantProfile AnchoredDefault(int variation, ZcRank rank, Func<int, ZoneVariantProfile> defaults)
        {
            // RANK LAYERS (2026-09-02): each Default is flattened for the rank BEFORE the anchor merge,
            // so the tier's own Default row beats the v11 anchor's rank row (owner D2, applied between
            // tiers exactly as between tier and zone). For rank None this is the pre-existing stack.
            var own = defaults(variation)?.ForRank(rank);
            if (variation <= 11)
                return own;
            var anchor = defaults(11)?.ForRank(rank);
            if (anchor == null)
                return own;
            if (own == null)
                return anchor;
            return ZoneVariantProfile.Merge(anchor, own);
        }

        #endregion

        #region resolution / public API

        /// <summary>
        /// The variation Zone Control resolves a world object on: its real Location variation, except that an
        /// object carrying ForceEndgameSystems is treated as standing at its EndgameForcedVariation (floored to
        /// v11), so a test dummy in the normal world can still be governed by a variant zone.
        ///
        /// Delegates to <see cref="VariationManager.GetEffectiveEndgameVariation"/> — the shared endgame-layer
        /// resolver. This used to be a private copy floored on <see cref="MinBoundedVariation"/>, with an
        /// identical copy in PrestigeManager; the two drifted apart when the prestige offset moved and broke
        /// the ForceEndgameSystems test hook (2026-07-30). Kept as a named method because it is Zone Control's
        /// own vocabulary and has 9 call sites here and in the command surface.
        /// </summary>
        public static int GetEffectiveVariation(WorldObject wo) => VariationManager.GetEffectiveEndgameVariation(wo);

        /// <summary>
        /// The single gate on "may Zone Control touch this creature at all". Every creature-facing resolver
        /// below calls it, so the answer cannot drift between them.
        ///
        /// Players are out because zones scale MONSTERS. Pets are out by owner ruling 2026-08-25: "we can not
        /// have ZoneControl over riding pets in anyway." A <see cref="CombatPet"/> is a non-Player Creature, so
        /// it used to resolve like any monster - and because an authored profile REPLACES the weenie-base value
        /// (Creature_Rating.GetDamageRating / GetDamageResistRating), a zone that authored damage_rating or
        /// damage_resist_rating silently discarded everything the pet's bond level had earned it. Testing
        /// <c>is Pet</c> catches CombatPet too (CombatPet : Pet : Creature) and covers pet weenies that do not
        /// exist yet - none of the 72 combat-pet weenies carried ExemptFromZoneScaling, so the data-side flag
        /// would have to be maintained forever. Bond bonuses, potency and the pet mitigation curves are the
        /// pet system's own ladder and are not Zone Control's to re-price.
        /// </summary>
        private static bool IsZoneScalingExempt(Creature creature)
            => creature == null
            || creature is Player
            || creature is Pet
            || ExemptBoolOf(creature);   // cached bool read - no biota lock on the per-hit path (2026-09-04)

        /// <summary>
        /// A key for the zone governing this creature (name + variation), or null when none does: the same answer loot and
        /// combat get, so an exempt monster or generator and any pet have no key. FindZoneRef alone would miss the creature's
        /// own exempt bool and pets. Used by ZoneSlayerPool.
        /// </summary>
        public static string ZoneKeyFor(Creature creature)
        {
            if (IsZoneScalingExempt(creature))
                return null;
            var best = FindZoneRef(creature);
            return best == null ? null : $"{best.Name}|{best.Variation}";
        }

        /// <summary>
        /// The zone profile for a COMBAT-MODEL read (True Damage, the damage multiplier, aug curves, Spell Armor, DoT armor /
        /// multipliers, the debuff bonus, the Shrapnel / Agony immunity): <see cref="ResolveForCreature"/>, but null while
        /// zonecontrol_enabled is OFF - RULING 1, "fully inert", like every other combat gate (CodeRabbit #539: the damage
        /// multiplier still applied with it off).
        /// </summary>
        public static EvaluatedProfile ResolveCombatProfile(Creature creature)
            => ServerConfig.zonecontrol_enabled.Value ? ResolveForCreature(creature) : null;

        /// <summary>
        /// Resolves the winning zone for a creature and evaluates its stat profile. Returns null when the
        /// creature should NOT be zone-controlled: it's a player, it's a pet, it's exempt, no enabled zone
        /// covers its landblock, or no covering zone's Variation matches the creature's current variation.
        /// </summary>
        public static EvaluatedProfile ResolveForCreature(Creature creature)
        {
            if (IsZoneScalingExempt(creature))
                return null;

            var best = FindZoneRef(creature);
            if (best == null)
                return null;

            var rank = RankOf(best, creature);
            return best.Wcid.TryGetValue(creature.WeenieClassId, out var wp) ? wp[(int)rank] : best.ByRank[(int)rank];
        }

        /// <summary>The winning ZoneRef for a creature from the lock-free snapshot, or null: no enabled zone
        /// covers its landblock, or none at its variation. Most-specific (fewest landblocks) wins.</summary>
        private static ZoneRef FindZoneRef(Creature creature)
        {
            // Fully lock-free: read the immutable published snapshot (no _lock, no EnsureInitialized on the hot path).
            var snap = _snapshot;
            var landblock = creature.Location?.LandblockId.Landblock ?? 0;

            // Hot-path fast bail: most monsters are in landblocks with no enabled zone (O(1), no lock).
            if (!snap.EnabledLandblocks.Contains(landblock) || !snap.ByLandblock.TryGetValue(landblock, out var list))
                return null;

            var effVar = GetEffectiveVariation(creature);
            // never retail (owner 2026-10-04, review): a zone left on v0-v10 from before setvar / create refused it governs
            // nothing - Zone Control combat, loot, effects and looks stay off retail monsters
            if (effVar < VariationManager.EndgameMinVariation)
                return null;

            ZoneRef best = null;
            foreach (var zr in list)
            {
                if (zr.Variation != effVar)
                    continue;
                // most-specific wins: fewer landblocks (a one-block dungeon beats a multi-block region)
                if (best == null || zr.LandblockCount < best.LandblockCount)
                    best = zr;
            }
            // MASTER SWITCH (owner 2026-09-03): a WCID the winning zone exempts is UNGOVERNED here - every
            // caller (stats, props, effects, hit gate) sees "no zone" for it.
            if (best != null && best.ExemptWcids.Contains(creature.WeenieClassId))
                return null;
            // ... and so is anything spawned by an exempt GENERATOR, however deep the generator chain
            // (owner 2026-09-03: "exempt wins from either side"). Spawns carry their generator link
            // (GeneratorProfile.Spawn sets obj.Generator), so this is a short pointer walk, no lookups.
            if (best != null && best.ExemptGenerators.Count > 0)
            {
                var g = creature.Generator;
                for (var depth = 0; g != null && depth < 8; depth++, g = g.Generator)
                    if (best.ExemptGenerators.Contains(g.WeenieClassId))
                        return null;
            }
            return best;
        }

        /// <summary>
        /// A monster's RANK for stat resolution (2026-09-02): the zone's per-WCID bucket decides when it
        /// authors a rank bool (so a dev can rank a retail mob inside one zone without touching its
        /// weenie, and so the FIRST spawn already resolves ranked - the bucket bools are stamped onto
        /// the creature only AFTER the stamped stats, ZoneSpawnScaler:123-129); else the creature's own
        /// bools (weenie-baked, or stamped by an earlier spawn); else None = the Default row only.
        /// </summary>
        private static ZcRank RankOf(ZoneRef zr, Creature creature)
        {
            if (zr.WcidRank.TryGetValue(creature.WeenieClassId, out var authored) && authored != ZcRank.None)
                return authored;
            return RankFromCreatureBools(creature);
        }

        /// <summary>The creature's own rank bools, read ONCE per creature (review 2026-09-04 M2): the
        /// three GetProperty(PropertyBool) calls this used to make each took the biota lock on the per-hit
        /// resolve path. Cached on the Creature; any write to 50047-50050 through SetProperty /
        /// RemoveProperty drops the cache (WorldObject_Properties.InvalidateZcBoolCache).</summary>
        private static ZcRank RankFromCreatureBools(WorldObject wo)
        {
            if (wo is Creature c)
            {
                if (c.ZcRankCache < 0) ReadZcBools(c);
                return (ZcRank)c.ZcRankCache;
            }
            ReadZcBoolsRaw(wo, out var rank, out _);
            return rank;
        }

        private static bool ExemptBoolOf(Creature c)
        {
            if (c.ZcExemptCache < 0) ReadZcBools(c);
            return c.ZcExemptCache == 1;
        }

        private static void ReadZcBools(Creature c)
        {
            ReadZcBoolsRaw(c, out var rank, out var exempt);
            c.ZcRankCache = (int)rank;
            c.ZcExemptCache = exempt ? 1 : 0;
        }

        /// <summary>One read-lock pass over the biota's bools for the four Zone Control flags. Boss beats
        /// Leader beats Regular when more than one is set - the order the old read sites used.</summary>
        private static void ReadZcBoolsRaw(WorldObject wo, out ZcRank rank, out bool exempt)
        {
            rank = ZcRank.None;
            exempt = false;
            var bools = wo.Biota?.PropertiesBool;
            if (bools == null || bools.Count == 0)
                return;
            wo.BiotaDatabaseLock.EnterReadLock();
            try
            {
                if (bools.TryGetValue(PropertyBool.ExemptFromZoneScaling, out var e) && e) exempt = true;
                if (bools.TryGetValue((PropertyBool)ZoneStat.BoolIsZcBoss, out var b) && b) rank = ZcRank.Boss;
                else if (bools.TryGetValue((PropertyBool)ZoneStat.BoolIsZcLeader, out var l) && l) rank = ZcRank.Leader;
                else if (bools.TryGetValue((PropertyBool)ZoneStat.BoolIsZcMinion, out var m) && m) rank = ZcRank.Regular;
            }
            finally
            {
                wo.BiotaDatabaseLock.ExitReadLock();
            }
        }

        /// <summary>The rank a LIVE creature resolves at, with its source: "zone" (the bucket authors it),
        /// "weenie" (the creature's own bool), or "none". For the KILLXP log line and mobcheck.</summary>
        public static (ZcRank Rank, string Source) ResolveRankForCreature(Creature creature)
        {
            var zr = creature != null && !IsZoneScalingExempt(creature) ? FindZoneRef(creature) : null;
            if (zr != null && zr.WcidRank.TryGetValue(creature.WeenieClassId, out var authored) && authored != ZcRank.None)
                return (authored, "zone");
            var own = creature != null ? RankFromCreatureBools(creature) : ZcRank.None;
            return (own, own == ZcRank.None ? "none" : "weenie");
        }

        /// <summary>The rank a WCID resolves at inside a zone, for display paths (payload, show, mobcheck)
        /// where no live creature exists: bucket PropBools, else the WEENIE's bools, else None.</summary>
        public static (ZcRank Rank, string Source) ResolveRankForWcid(ControlledArea area, uint wcid)
        {
            if (area?.Profile?.WcidOverrides != null
                && area.Profile.WcidOverrides.TryGetValue(wcid, out var bucket))
            {
                var authored = ZoneRank.FromPropBools(bucket?.PropBools);
                if (authored != ZcRank.None) return (authored, "zone");
            }
            var weenie = DatabaseManager.World.GetCachedWeenie(wcid);
            if (weenie != null)
            {
                if (weenie.GetProperty((PropertyBool)ZoneStat.BoolIsZcBoss) == true) return (ZcRank.Boss, "weenie");
                if (weenie.GetProperty((PropertyBool)ZoneStat.BoolIsZcLeader) == true) return (ZcRank.Leader, "weenie");
                if (weenie.GetProperty((PropertyBool)ZoneStat.BoolIsZcMinion) == true) return (ZcRank.Regular, "weenie");
            }
            return (ZcRank.None, "none");
        }

        /// <summary>
        /// Resolves the winning zone's DEFAULT stat profile for a creature, ignoring any per-WCID
        /// override bucket. 🔴 STALE-RATIONALE WARNING (2026-08-29): the old justification — "a
        /// per-WCID override REPLACES the whole default profile" — has been wrong since the merge
        /// went PER-STAT on 2026-07-30, and reading zone-policy knobs through here silently ignores
        /// per-WCID authoring (that bug bit the relief curves; they read ResolveForCreature now).
        /// Remaining caller: Player_Combat.ZcSpecialKnob, where zone-level-only IS the intent
        /// (player-gear special knobs found via the opposing monster).
        /// </summary>
        public static EvaluatedProfile ResolveZoneDefaultForCreature(Creature creature)
        {
            if (IsZoneScalingExempt(creature))
                return null;

            var best = FindZoneRef(creature);
            if (best == null)
                return null;
            // zone-level for the creature's RANK (2026-09-02): still ignores its per-WCID bucket, which
            // is this method's whole point, but a Leader reads the zone's Leader row like everyone else.
            return best.ByRank[(int)RankOf(best, creature)];
        }

        /// <summary>
        /// Resolves the winning zone's DEFAULT stat profile for a PLAYER standing somewhere - the
        /// player-side twin of <see cref="ResolveZoneDefaultForCreature"/> (same landblock + variation
        /// gating, same most-specific-wins, no per-WCID bucket). Used for the gear_cap_* knobs: the
        /// caller falls back to its C# default when this is null, so a knob read through here applies
        /// everywhere and a zone merely re-tunes it. Lock-free snapshot read; safe on the rating hot path.
        /// </summary>
        public static EvaluatedProfile ResolveZoneDefaultForPlayer(Player player)
            => GoverningZoneRef(player)?.Default;

        /// <summary>
        /// The Default row of the zone that governs this creature - the same zone <see cref="ResolveForCreature"/> picks, but the
        /// zone-level row only: no rank row and no per-WCID bucket. For knobs that are about the KILLER rather than the monster,
        /// so a Boss row or a wcid bucket can never re-tune them by accident (the Prestige Coin falloff, 2026-11-01). Null when
        /// the creature is not governed - including a player, a pet or an ExemptFromZoneScaling creature, exactly as
        /// ResolveForCreature. That is safe for the falloff: TierRewardScale.KillTier is 0 for those same creatures, so their
        /// kills pay no Prestige Coins and never reach it (CodeRabbit #595). Lock-free snapshot read.
        /// </summary>
        public static EvaluatedProfile ResolveZoneDefaultRowForCreature(Creature creature)
        {
            if (IsZoneScalingExempt(creature))
                return null;

            return FindZoneRef(creature)?.Default;
        }

        /// <summary>
        /// The enabled zone that governs where this object stands, at its effective variation: most-specific wins (the zone
        /// with the fewest landblocks), as everywhere else. Null when no enabled zone covers the spot. Lock-free snapshot read.
        /// The one copy of the "governing zone" walk - the player gear caps, Zone Share and Bounty all go through it.
        /// </summary>
        private static ZoneRef GoverningZoneRef(WorldObject wo)
        {
            if (wo == null)
                return null;

            var snap = _snapshot;
            var landblock = wo.Location?.LandblockId.Landblock ?? 0;
            if (!snap.EnabledLandblocks.Contains(landblock) || !snap.ByLandblock.TryGetValue(landblock, out var list))
                return null;

            var effVar = GetEffectiveVariation(wo);

            ZoneRef best = null;
            foreach (var zr in list)
            {
                if (zr.Variation != effVar)
                    continue;
                if (best == null || zr.LandblockCount < best.LandblockCount)
                    best = zr;
            }

            return best;
        }

        /// <summary>
        /// The zone that governs this spot for Zone Share / Bounty: as <see cref="GoverningZoneRef"/>, but never below the
        /// endgame floor (v11) and never while the Zone Control master switch is off. Retail - every variation under 11 - is
        /// out of reach by construction, however a zone was authored (review 2026-09-24: the owner's never-touch-retail rule).
        /// </summary>
        private static ZoneRef EndgameZoneRef(WorldObject wo)
        {
            if (wo == null || !ServerConfig.zonecontrol_enabled.Value)
                return null;

            if (GetEffectiveVariation(wo) < VariationManager.EndgameMinVariation)
                return null;

            return GoverningZoneRef(wo);
        }

        /// <summary>True when this object stands in an enabled Zone Control zone at an endgame layer (v11+, <see cref="EndgameZoneRef"/>),
        /// with Zone Control on - the same test Zone Share and the zone-wide bounty use. Lock-free snapshot read.</summary>
        /// <param name="wo">The object (usually a player).</param>
        /// <returns>True inside a v11+ Zone Control zone.</returns>
        public static bool InEndgameZone(WorldObject wo) => EndgameZoneRef(wo) != null;

        /// <summary>
        /// Zone Share (owner 2026-09-23): the name of the Zone Share zone this player stands in, or null. The zone that
        /// governs the spot decides - most-specific wins, as everywhere else - so a small zone inside a bigger one shares only
        /// when the small one has Zone Share on. Enabled zones at v11+ only, and nothing while the Zone Control master switch
        /// is off. Lock-free snapshot read.
        /// </summary>
        public static string ResolveZoneShareZone(Player player)
        {
            var best = EndgameZoneRef(player);
            return best != null && best.ZoneShare ? best.Name : null;
        }

        /// <summary>
        /// The kill luminance switch (owner 2026-12-28) of the zone this object stands in and that zone's tier, or null outside
        /// every enabled v11+ zone. Most-specific zone wins. A creature the zone does not govern (an exempt WCID, generator or
        /// flag) still stands in it. Not tied to the Zone Control master switch: the zone's lum_award is paid without it too, so
        /// switching it off must not open the luminance of the top zones (review 2026-12-28). Lock-free snapshot read.
        /// </summary>
        public static (int Tier, bool? Switch)? ResolveKillLuminance(WorldObject wo)
        {
            if (wo == null || GetEffectiveVariation(wo) < VariationManager.EndgameMinVariation)
                return null;
            var best = GoverningZoneRef(wo);
            return best == null ? null : (best.Variation, best.KillLuminance);
        }

        /// <summary>
        /// THE WEAPON ZONE LOCK (owner 2026-08-30, "only allow T11-T25 weapons to work in specific
        /// zones ... an 'allow anywhere' then flip to 'Only in Authored areas'"): true when this
        /// weapon's CUSTOM power - aug-scaling terms, modifier cards, procs - must be suppressed
        /// for this swing. Option A was ruled: the weapon still swings and lands at its BASE T11
        /// stats (the authored fallback), it just loses everything Zone Control stamped on top.
        ///
        /// The gate: server toggle ON (zc_weapon_zone_lock, default OFF = allow anywhere, live
        /// flip) + wielder is a PLAYER (monsters are never gated) + the weapon is ZC-stamped
        /// (ZcTier 11+; retail items never carry the stamp, so they can never be suppressed) +
        /// the player is NOT inside an enabled authored area at their effective variation
        /// (ResolveZoneDefaultForPlayer == null - lock-free snapshot read, rating-hot-path safe).
        /// Also suppressed, lock on or off: a GEAR LOCK spot (InGearLockSpot, 2026-10-05).
        ///
        /// Read at every card/scaling COMBAT site; appraisal deliberately stays ungated - the
        /// panel describes the item, the lock describes the location.
        /// </summary>
        public static bool WeaponPowerSuppressed(WorldObject weapon, Creature wielder)
        {
            if (!(wielder is Player player) || weapon == null)
                return false;
            // Config gates FIRST (review 2026-09-04): this runs at every card / scaling read site per swing,
            // and the ZcTier read below takes the item's biota lock. In the default configuration (Zone
            // Control on, lock off) the answer is "not suppressed" without touching the item at all.
            var zcOn = ServerConfig.zonecontrol_enabled.Value;
            var lockOn = ServerConfig.zc_weapon_zone_lock.Value;
            // the gear lock list (2026-10-05) can suppress with the lock OFF - an empty list keeps this free
            if (zcOn && !lockOn && _gearLockSnapshot.Count == 0)
                return false;
            if ((weapon.GetProperty(ACE.Entity.Enum.Properties.PropertyInt.ZcTier) ?? 0) < 11)
                return false;
            // MASTER SWITCH (owner 2026-08-30, "weapons need same treatment"): Zone Control OFF
            // suppresses every ZC weapon's custom power EVERYWHERE - armor already dropped to its
            // T10 fallback pricing on this toggle via live stat resolution, but weapon cards and
            // scaling never had a fallback ladder, so the toggle silently skipped them. Base
            // weapon stats are the fallback, same as the zone lock.
            if (!zcOn)
                return true;
            if (InGearLockSpot(player))
                return true;
            return lockOn && ResolveZoneDefaultForPlayer(player) == null;
        }

        /// <summary>
        /// THE ARMOR ZONE LOCK (owner 2026-08-30, "do the same for armor"): true when this
        /// PLAYER's worn ZC gear must stop contributing its Modifier LINES - the 50200-block
        /// props (attributes, vitals pct, life on hit, spell duration, the slot specials) and
        /// the ZC portion of the Gear* rating sums. Base armor stats (AL, protections,
        /// Reinforced rank - frozen into the piece at drop) stay, mirroring the weapon rule's
        /// base-stats fallback. Per-WEARER, not per-item: the caches isolate the ZC portion at
        /// equip time (only ZcTier 11+ items feed it), so the read-time test needs no item.
        /// Also suppressed, lock on or off: a GEAR LOCK spot (InGearLockSpot, 2026-10-05) - but only while Zone Control is on.
        /// NOTE: the master zonecontrol_enabled toggle is NOT part of this gate - armor already
        /// re-prices onto the T10 fallback ladder when that is off (live stat resolution), and
        /// zeroing lines on top would double-punish (the gear lock spots included).
        /// </summary>
        public static bool WornPowerSuppressed(Creature wearer)
        {
            var lockOn = ServerConfig.zc_armor_zone_lock.Value;
            if (!lockOn && _gearLockSnapshot.Count == 0)
                return false;
            if (!(wearer is Player player))
                return false;
            if (ServerConfig.zonecontrol_enabled.Value && InGearLockSpot(player))
                return true;
            return lockOn && ResolveZoneDefaultForPlayer(player) == null;
        }

        /// <summary>DISPLAY ONLY (owner 2026-10-10): the Marketplace and the apartment landblocks (the mule spots,
        /// LandblockCollections.ConnectionExemptLandblocks). An item panel read there shows a T11+ item's OWN values, not
        /// the zone-locked ones, so gear can be compared and traded where it is muled. Combat and the wearer's real
        /// ratings stay locked there - only the appraisal read sites ask this. Nothing while Zone Control is off.</summary>
        public static bool InLockDisplayExemptSpot(Player player)
        {
            if (!ServerConfig.zonecontrol_enabled.Value)
                return false;
            var loc = player?.Location;
            return loc != null && ACE.Server.Entity.LandblockCollections.ConnectionExemptLandblocks.Contains((ushort)loc.LandblockId.Landblock);
        }

        /// <summary><see cref="WeaponPowerSuppressed"/> for an item panel: false in a display-exempt spot.</summary>
        public static bool WeaponPowerSuppressedForDisplay(WorldObject weapon, Creature holder)
            => WeaponPowerSuppressed(weapon, holder) && !InLockDisplayExemptSpot(holder as Player);

        /// <summary><see cref="WornPowerSuppressed"/> for an item panel: false in a display-exempt spot.</summary>
        public static bool WornPowerSuppressedForDisplay(Creature holder)
            => WornPowerSuppressed(holder) && !InLockDisplayExemptSpot(holder as Player);

        /// <summary>True while ANY power gate can suppress something: Zone Control off, a zone lock on, or a gear lock spot listed.
        /// Config only - a hot path asks this before reading anything off an item.</summary>
        public static bool AnyPowerGate => !ServerConfig.zonecontrol_enabled.Value || ServerConfig.zc_weapon_zone_lock.Value
                                           || ServerConfig.zc_armor_zone_lock.Value || _gearLockSnapshot.Count > 0;

        /// <summary>GEAR LOCK LANDBLOCKS (owner 2026-10-05): true when the player stands in a listed landblock - at that
        /// variation, or a landblock listed for every variation. Lock-free; an empty list returns before touching anything.
        /// Feeds both power gates above, so a listed spot suppresses T11+ weapons AND worn gear exactly like the zone locks.</summary>
        public static bool InGearLockSpot(Player player)
        {
            var spots = _gearLockSnapshot;
            if (spots.Count == 0) return false;
            var loc = player?.Location;
            if (loc == null) return false;
            var lb = loc.LandblockId.Landblock;
            return spots.Contains(GearLockKey(lb, -1)) || spots.Contains(GearLockKey(lb, GetEffectiveVariation(player)));
        }

        /// <summary>`/zonecontrol gearlock add|remove`: one spot (variation -1 = every variation). Persists. Returns false
        /// when nothing changed.</summary>
        public static bool SetGearLock(int landblock, int variation, bool on)
        {
            if (landblock <= 0 || landblock > 0xFFFF)
                throw new ArgumentOutOfRangeException(nameof(landblock), landblock, "landblock 0001-FFFF");
            if (variation < -1 || variation > GearLockMaxVariation)
                throw new ArgumentOutOfRangeException(nameof(variation), variation, $"variation -1 (any) or 0-{GearLockMaxVariation}");
            EnsureInitialized();
            lock (_lock)
            {
                var key = GearLockKey(landblock, variation);
                if (on ? !_gearLock.Add(key) : !_gearLock.Remove(key)) return false;
                _gearLockSnapshot = new HashSet<uint>(_gearLock);
                Save();
                return true;
            }
        }

        /// <summary>The gear lock spots, sorted - (landblock, variation), variation -1 = every variation.</summary>
        public static List<(int Landblock, int Variation)> ListGearLock()
        {
            EnsureInitialized();
            return _gearLockSnapshot.Select(k => ((int)(k & 0xFFFF), (int)(k >> 16) - 1)).OrderBy(e => e.Item1).ThenBy(e => e.Item2).ToList();
        }

        /// <summary>Is this item ZC-stamped gear (ZcTier 11+) - the cache-build test that feeds
        /// the ZC-only rating portion the armor zone lock subtracts.</summary>
        public static bool IsZcGear(WorldObject wo)
            => (wo?.GetProperty(ACE.Entity.Enum.Properties.PropertyInt.ZcTier) ?? 0) >= 11;

        // =====================================================================================
        // THE CANONICAL ENDGAME GATE (owner rulings 2026-09-10)
        // =====================================================================================
        // WHY THIS EXISTS: the T11 series (#510-#513) was meant to change only variation 11-25,
        // but seven separate sites each decided for themselves whether to gate, and several did
        // not. The base world (variation_Id NULL/0 - 78,101 creature placements against 822 at
        // v11) took a ~1.6x monster magic crit, a doubled crit frequency, a player crit-imbue
        // kill, an uncapped player crit, a halved monster proc rate, and - with the master toggle
        // OFF - a 211-point cap applied to max health that stopped players healing entirely.
        //
        // EVERY T11 behavior should ask one of the FOUR methods below, so the next change cannot
        // quietly escape and an audit is close to a single grep.
        //
        // Two sites in this commit deliberately do NOT call them, and both are documented in place:
        // SpellProjectile's arc-band guard keys off the already-computed `endgameCrit` local (so the
        // band and the crit model can never disagree), and Hotspot tests ZcDamageImmune directly
        // because Cheat Death is player-carried and must hold regardless of where the pad sits.
        // Grep for `endgameCrit`, `endgameCast` and `zcProc` as well as the method names.
        //
        // RULING 1 - "fully inert": zonecontrol_enabled OFF means every gate below returns false, so
        // no COMBAT-MODEL behavior in this series applies. A kill switch that still imposes its own
        // numbers is not a kill switch. It also supersedes the 2026-08-23 "the T10 fallback cap wins
        // outright" ruling for the WORN-GEAR CAPS specifically - that is what capped GearMaxHealth
        // (hit points) with CapLine (a rating-line ceiling) and stranded players below their own max.
        //
        // 🔴 SCOPE, corrected after review - do NOT read this as "the whole fallback set is gone".
        // With the toggle OFF, ZoneStatResolver STILL applies the rest of ZoneFallback to ZC-stamped
        // ITEMS: Band (which also covers the Always Rolled resists) and ArmorLevel 732 (:456, :469). That
        // is item re-pricing, which is the fallback's actual job and is deliberately untouched here.
        // Only the CAP half went inert. The two are easy to conflate and an earlier version of this
        // comment did exactly that.
        //
        // RULING 2 - the gate is SPLIT, by whose behavior is being decided:
        //   MONSTERS gate by LOCATION, behind a hard floor at variation 11. A monster never leaves
        //   its zone, so the location test is both free and exact. "Retail" means EVERY variation
        //   below 11 (owner 2026-09-10) - the base world AND v1-v5 - not just variation_Id 0.
        //   PLAYERS gate by GEAR STAMP. A player carries their gear across zone borders; gating
        //   them by location would flip their own damage numbers mid-fight at the boundary.
        //   Retail gear never carries ZcTier, so a base-world player on retail gear takes the
        //   pre-series path in every case - which is exactly the restore target.

        /// <summary>
        /// Monster half of the endgame gate: does this CREATURE play by T11-25 rules?
        /// Location-based - true only for a non-player creature inside an enabled authored zone
        /// at variation 11 or above. Always false when the master toggle is off, and false for a
        /// creature carrying ExemptFromZoneScaling (pets are NOT exempt here - see the body).
        /// </summary>
        public static bool EndgameRulesApplyToMonster(Creature creature)
        {
            if (!ServerConfig.zonecontrol_enabled.Value)
                return false;
            if (creature == null || creature is Player)
                return false;

            // FindZoneRef, NOT ResolveForCreature (fixed 2026-09-10 after review). ResolveForCreature
            // bails on IsZoneScalingExempt, which is true for every Pet - but that exemption answers
            // "may a zone RE-PRICE this creature's stats", a DIFFERENT question from "which combat
            // model applies". Routing the gate through it made the T11 crit model permanently false
            // for every pet in every zone: a T25 player summoning a pet inside a v22 zone had the
            // pet silently drop the summoner's lum-aug crit flat (CombatPet copies the summoner's
            // LuminanceAugmentMelee/MissileCount) and revert to the double-roll proc scan.
            //
            // Order matters for cost: FindZoneRef opens with a lock-free O(1)
            // snap.EnabledLandblocks.Contains bail, so the ~78k base-world placements return here
            // without touching a biota lock.
            //
            // CORRECTION 2026-09-10 (second review): an earlier version of this comment claimed the
            // floor runs after the bail "because GetEffectiveVariation takes a lock". That is FALSE -
            // FindZoneRef already calls GetEffectiveVariation itself when the landblock matches, so by
            // the time we reach the floor the read has happened either way. The floor below is
            // therefore REDUNDANT for correctness today (FindZoneRef only matches a zone whose
            // Variation equals the creature's, and nothing is authored below v11) and is kept purely
            // as the owner's belt-and-braces guarantee that authoring a zone at v5 can never promote
            // its monsters. It is a cheap cached-path read, not a second lock.
            //
            // KNOWN LIMITATION (pre-existing, not introduced here): because an authored enabled zone
            // is required, PropertyBool.ForceEndgameSystems alone cannot make a test dummy in an
            // ordinary landblock take the endgame path. Dummy-based testing of T11 combat needs the
            // dummy inside an enabled zone at its variation.
            if (FindZoneRef(creature) == null)
                return false;

            // EXPLICIT PER-MONSTER OPT-OUT (review 2026-09-11). Bypassing IsZoneScalingExempt above
            // was only meant to keep PETS on the endgame model; it also skipped the weenie bool
            // ExemptFromZoneScaling, which is documented as the global "leave this creature alone"
            // switch (a vendor or quest NPC standing inside a v11+ zone) and which TierHitGate already
            // honours. Re-check just that bool here, after the lock-free landblock bail so the base
            // world never pays for it. Pets are deliberately NOT excluded - see the note above.
            if (ExemptBoolOf(creature))
                return false;

            // HARD VARIATION FLOOR (owner 2026-09-10): "retail" is EVERY variation under 11, not
            // just the base world - v1-v5 are retail content and must never pick up T11 rules.
            // Today no zone is authored below v11, so this is belt-and-braces: authoring a zone at
            // v5 must NOT silently promote its monsters.
            return GetEffectiveVariation(creature) >= VariationManager.EndgameMinVariation;
        }

        /// <summary>
        /// Player half of the endgame gate: does this ITEM carry T11-25 rules?
        /// Gear-stamp based, so a player's numbers do not change because they crossed a border.
        /// Always false when the master toggle is off. A null item (an unarmed swing, a wandless
        /// cast) is retail by definition - there is no stamp to honour.
        /// </summary>
        public static bool EndgameRulesApplyToPlayerGear(WorldObject item)
        {
            if (!ServerConfig.zonecontrol_enabled.Value)
                return false;
            return IsZcGear(item);
        }

        /// <summary>
        /// The combat-site convenience: picks the correct half of the split for whoever is acting.
        /// Pass the weapon/caster actually used for the attack (null for unarmed or wandless).
        /// This is the call nearly every damage site should make.
        /// </summary>
        public static bool EndgameRulesApply(Creature actor, WorldObject weapon)
            => actor is Player player
                // zone lock (owner 2026-10-07): a ZC weapon the lock holds IS T10 gear for that swing / cast - the retail crit
                // and proc rules, not the endgame ones (the endgame crit folds the luminance flat into the crit base, which
                // put locked crits at ~27x a normal hit against ~10-17x for real T10 weapons)
                ? EndgameRulesApplyToPlayerGear(weapon) && !WeaponPowerSuppressed(weapon, player)
                : EndgameRulesApplyToMonster(actor);

        /// <summary>
        /// Placed-content half of the gate: for a non-creature world object (a hotspot, a trap) whose
        /// behavior is a property of WHERE IT SITS rather than of who walks into it. Variation floor
        /// only - placed content resolves no creature profile. Always false when the toggle is off.
        /// </summary>
        public static bool EndgameRulesApplyToPlacedContent(WorldObject wo)
        {
            if (!ServerConfig.zonecontrol_enabled.Value)
                return false;
            if (wo == null)
                return false;
            return GetEffectiveVariation(wo) >= VariationManager.EndgameMinVariation;
        }

        /// <summary>The appraisal line both weapon and armor panels pin while their power is
        /// suppressed for the examiner (wording owner-approved 2026-08-30). ONE constant so the
        /// two panels can never drift.</summary>
        public const string ZoneLockedAppraisalLine = "- Zone Locked (Power Reduced)";

        /// <summary>Resolves a creature's COSMETIC appearance from the governing zone: the zone default overlaid by
        /// this monster's per-WCID entry (per-WCID non-null fields win). Returns null when no enabled zone governs
        /// the creature at its variation, or the zone defines no appearance. INDEPENDENT of the stat resolution —
        /// a per-WCID appearance never creates a stat bucket, so it can't detach the mob from zone stat scaling.</summary>
        public static ZoneAppearance ResolveAppearanceForCreature(Creature creature)
        {
            if (IsZoneScalingExempt(creature))
                return null;

            var snap = _snapshot;
            var landblock = creature.Location?.LandblockId.Landblock ?? 0;
            if (!snap.EnabledLandblocks.Contains(landblock) || !snap.ByLandblock.TryGetValue(landblock, out var list))
                return null;

            var effVar = GetEffectiveVariation(creature);
            // never retail (owner 2026-10-04, review): a zone left on v0-v10 from before setvar / create refused it governs
            // nothing - Zone Control combat, loot, effects and looks stay off retail monsters
            if (effVar < VariationManager.EndgameMinVariation)
                return null;

            ZoneRef best = null;
            foreach (var zr in list)
            {
                if (zr.Variation != effVar) continue;
                if (best == null || zr.LandblockCount < best.LandblockCount) best = zr;
            }
            if (best == null) return null;

            best.AppearanceByWcid.TryGetValue(creature.WeenieClassId, out var wcidAp);
            var merged = ZoneAppearance.Merge(best.AppearanceDefault, wcidAp);
            return merged != null && !merged.IsEmpty ? merged : null;
        }

        /// <summary>
        /// Resolves the winning zone's player EFFECTS for a player standing somewhere. Mirrors
        /// <see cref="ResolveForCreature"/>'s landblock + variation gating, but: (a) it's FOR players, and
        /// (b) it only considers zones whose <see cref="ZoneEffects.AnyActive"/> is true, so a stat-only zone
        /// never wins effect resolution. Returns null when no enabled, effect-authoring zone covers the player.
        /// Hot-path safe: bails on the lockless enabled-landblock set before touching the lock.
        /// </summary>
        public static ZoneEffects ResolveEffectsForPlayer(Player player)
        {
            if (player == null)
                return null;

            // RULING 1 (added 2026-09-10): zonecontrol_enabled OFF means fully inert. This resolver had
            // NO master-toggle check, so with Zone Control off a player standing in an area whose
            // Effects carry SuppressEnabled still had zone effects applied to them - most visibly
            // SuppressProdigal, which strips Prodigal Regeneration / Rejuvenation / Mana Renewal out of
            // the regen enchantment mod in Creature_Vitals.VitalHeartBeat. Tou Tou (v11, 90 landblocks)
            // authors exactly that, so the kill switch did not stop it. Also gates the DoT / slow /
            // charm effects and the regen tuner, all of which are Zone Control features by definition.
            if (!ServerConfig.zonecontrol_enabled.Value)
                return null;

            // Fully lock-free: read the immutable published snapshot.
            var snap = _snapshot;
            var landblock = player.Location?.LandblockId.Landblock ?? 0;

            // Hot-path fast bail: most players are in landblocks with no enabled zone (O(1), no lock).
            if (!snap.EnabledLandblocks.Contains(landblock) || !snap.ByLandblock.TryGetValue(landblock, out var list))
                return null;

            // Use the same effective-variation the monster resolver + here-readout use, so a zone that governs
            // monsters at variation N also applies effects at variation N (no split-brain).
            var effVar = GetEffectiveVariation(player);

            ZoneRef best = null;
            foreach (var zr in list)
            {
                if (zr.Variation != effVar)
                    continue;
                if (zr.Effects == null || !zr.Effects.AnyActive)
                    continue;
                // most-specific wins: fewer landblocks (a one-block dungeon beats a multi-block region)
                if (best == null || zr.LandblockCount < best.LandblockCount)
                    best = zr;
            }

            return best?.Effects;
        }

        /// <summary>True when at least one BOUNDED zone exists at this variation — enabled or not (the
        /// boundary is independent of the zone's stat controls). Lock-free; safe on hot per-player paths.
        /// When true, <see cref="IsLandblockAllowed"/> is Zone Control's boundary authority for the
        /// variation (enforced by the player tick's CheckZoneBoundary — standalone, independent of any
        /// other boundary system).</summary>
        public static bool HasBoundedZonesAt(int? variation)
        {
            if (!variation.HasValue)
                return false;
            return _snapshot.BoundedLandblocksByVariation.ContainsKey(variation.Value);
        }

        /// <summary>Player-boundary allowlist check: a landblock is allowed at a variation when no bounded zone
        /// exists there (free roam), or it belongs to any bounded zone at that variation (union; enabled
        /// or not). Lock-free snapshot read.</summary>
        public static bool IsLandblockAllowed(int? variation, ushort landblock)
        {
            if (!variation.HasValue)
                return true;
            if (!_snapshot.BoundedLandblocksByVariation.TryGetValue(variation.Value, out var allowed))
                return true;
            return allowed.Contains(landblock);
        }

        /// <summary>
        /// Terrain-override encounter redirection (owner 2026-07-21). When a zone overrides this
        /// landblock's terrain at this variation, the block's encounter spawns are drawn from the
        /// zone's DONOR blocks — members whose real DAT terrain matches the override tag — so marking
        /// a grass block "obsidian" makes it spawn the zone's obsidian camps. The block's own row
        /// POSITIONS are kept (known-good spots); only the generator WCIDs are substituted. A block
        /// with no rows of its own imports a random donor block's full layout. Returns the original
        /// list untouched when no override applies or no donor exists. Lock-free snapshot read +
        /// cached DB reads — safe from the landblock init task. Independent of Enabled.
        /// </summary>
        public static List<Database.Models.World.Encounter> RedirectEncountersForTerrainOverride(
            ushort landblock, int? variationId, List<Database.Models.World.Encounter> own)
        {
            if (!variationId.HasValue)
                return own;

            var snap = _snapshot;
            if (!snap.TerrainOverridesByVariation.TryGetValue(variationId.Value, out var ovMap) ||
                !ovMap.TryGetValue(landblock, out var tag))
                return own;

            if (!snap.TerrainDonorsByVariation.TryGetValue(variationId.Value, out var donorMap) ||
                !donorMap.TryGetValue(tag, out var donorLbs) || donorLbs.Count == 0)
                return own;

            // donor pool: every encounter row on the zone's true-<tag> blocks (weighted naturally by
            // how often a generator appears there); the target block never donates to itself
            var pool = new List<Database.Models.World.Encounter>();
            foreach (var dlb in donorLbs)
            {
                if (dlb == landblock) continue;
                var rows = DatabaseManager.World.GetCachedEncountersByLandblock(dlb);
                if (rows != null) pool.AddRange(rows);
            }
            if (pool.Count == 0)
                return own;

            var result = new List<Database.Models.World.Encounter>();
            if (own is { Count: > 0 })
            {
                // keep this block's own spawn spots, swap what spawns there
                foreach (var e in own)
                    result.Add(new Database.Models.World.Encounter
                    {
                        Landblock = e.Landblock,
                        CellX = e.CellX,
                        CellY = e.CellY,
                        WeenieClassId = pool[Common.ThreadSafeRandom.Next(0, pool.Count - 1)].WeenieClassId,
                    });
            }
            else
            {
                // no encounters of its own: import a random donor block's full layout
                var donor = donorLbs[Common.ThreadSafeRandom.Next(0, donorLbs.Count - 1)];
                var rows = DatabaseManager.World.GetCachedEncountersByLandblock(donor);
                if (rows == null || rows.Count == 0)
                    return own;
                foreach (var e in rows)
                    result.Add(new Database.Models.World.Encounter
                    {
                        Landblock = landblock,
                        CellX = e.CellX,
                        CellY = e.CellY,
                        WeenieClassId = e.WeenieClassId,
                    });
            }

            log.Debug($"[ZoneControl] terrain override '{tag}' redirected {result.Count} encounter(s) on 0x{landblock:X4} v{variationId} ({donorLbs.Count} donor block(s))");
            return result;
        }

        /// <summary>True when the weenie carries a generator table (a camp/spawn generator).</summary>
        private static bool IsGeneratorWeenie(uint wcid)
        {
            var weenie = DatabaseManager.World.GetCachedWeenie(wcid);
            return weenie?.PropertiesGenerator is { Count: > 0 };
        }

        /// <summary>
        /// Terrain-override redirection for PLACED generator instances — the live path on this server
        /// (encounter_spawn_base_layer_only=true keeps world encounters off explicit variations, so
        /// variant-zone camps come from per-variation landblock_instance generators). When a zone
        /// overrides this landblock's terrain at this variation, every STANDALONE generator instance
        /// on the block (no links, not a link child — quest chains and NPCs are never touched) keeps
        /// its position and instance guid but has its generator weenie substituted with a random pick
        /// from the zone's donor blocks (members whose real DAT terrain matches the override tag).
        /// Cached rows are cloned, never mutated. Returns the original list untouched when no override
        /// applies or no donor pool exists. Lock-free; safe from the landblock init path.
        /// </summary>
        public static List<Database.Models.World.LandblockInstance> RedirectInstancesForTerrainOverride(
            ushort landblock, int? variationId, List<Database.Models.World.LandblockInstance> own)
        {
            if (own == null || own.Count == 0 || !variationId.HasValue)
                return own;

            var snap = _snapshot;
            if (!snap.TerrainOverridesByVariation.TryGetValue(variationId.Value, out var ovMap) ||
                !ovMap.TryGetValue(landblock, out var tag))
                return own;

            if (!snap.TerrainDonorsByVariation.TryGetValue(variationId.Value, out var donorMap) ||
                !donorMap.TryGetValue(tag, out var donorLbs) || donorLbs.Count == 0)
                return own;

            // donor pool: standalone generator instances on the zone's true-<tag> blocks at this same
            // variation (duplicates kept - a generator common on donor blocks should be common here)
            var pool = new List<uint>();
            foreach (var dlb in donorLbs)
            {
                if (dlb == landblock) continue;
                var rows = DatabaseManager.World.GetCachedInstancesByLandblock(dlb, variationId);
                if (rows == null) continue;
                foreach (var r in rows)
                    if (!r.IsLinkChild && r.LandblockInstanceLink.Count == 0 && IsGeneratorWeenie(r.WeenieClassId))
                        pool.Add(r.WeenieClassId);
            }
            if (pool.Count == 0)
                return own;

            // Prefer generators NAMED for the tag ("T11 Tou Tou Obsidian Generator" for obsidian):
            // real blocks are rarely terrain-pure - F75C carries Land gens on its grassy fringes, so
            // an unfiltered donor pool leaked ~half off-theme camps (owner report 2026-07-21). Falls
            // back to the full donor pool when nothing is named for the tag (e.g. the generic "Land"
            // generators covering grass/dirt/rock).
            var themed = new List<uint>();
            foreach (var wcid in pool)
            {
                var name = DatabaseManager.World.GetCachedWeenie(wcid)?.GetName();
                if (name != null && name.IndexOf(tag, StringComparison.OrdinalIgnoreCase) >= 0)
                    themed.Add(wcid);
            }
            var themedPool = themed.Count > 0;
            if (themedPool)
                pool = themed;

            var result = new List<Database.Models.World.LandblockInstance>(own.Count);
            var swapped = 0;
            foreach (var r in own)
            {
                if (r.IsLinkChild || r.LandblockInstanceLink.Count > 0 || !IsGeneratorWeenie(r.WeenieClassId))
                {
                    result.Add(r);
                    continue;
                }

                result.Add(new Database.Models.World.LandblockInstance
                {
                    Guid = r.Guid,
                    Landblock = r.Landblock,
                    WeenieClassId = pool[Common.ThreadSafeRandom.Next(0, pool.Count - 1)],
                    ObjCellId = r.ObjCellId,
                    OriginX = r.OriginX, OriginY = r.OriginY, OriginZ = r.OriginZ,
                    AnglesW = r.AnglesW, AnglesX = r.AnglesX, AnglesY = r.AnglesY, AnglesZ = r.AnglesZ,
                    VariationId = r.VariationId,
                });
                swapped++;
            }

            if (swapped > 0)
                log.Info($"[ZoneControl] terrain override '{tag}': swapped {swapped} generator instance(s) on 0x{landblock:X4} v{variationId} " +
                         $"({(themedPool ? "themed" : "unfiltered")} pool {pool.Count} from {donorLbs.Count} donor block(s))");
            return result;
        }

        /// <summary>Names of bounded zones at a variation, enabled or not (for command echoes / the
        /// plugin's shared-travel-space line). Locked display path — human-paced callers only.</summary>
        public static List<string> BoundedZoneNamesAt(int variation)
        {
            EnsureInitialized();
            lock (_lock)
            {
                return _areas.Values
                    .Where(a => a.Bounded && a.Variation == variation)
                    .Select(a => a.Name)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }

        /// <summary>Evaluates a zone's profile: the default stat set, or a per-WCID override if one exists for
        /// this creature (a full replacement, not layered). Stats are flat (no tier curve).</summary>
        private static EvaluatedProfile Evaluate(ControlledArea area, uint? wcid = null)
        {
            var hasWcidOverride = wcid.HasValue && area.Profile.WcidOverrides.ContainsKey(wcid.Value);
            // RANK LAYERS (2026-09-02): a WCID evaluates on ITS rank's chain (bucket bools, else weenie
            // bools); the bare zone evaluates on the Default row. Cache is per rank as well.
            var rank = wcid.HasValue ? ResolveRankForWcid(area, wcid.Value).Rank : ZcRank.None;
            var cacheKey = area.Name + "|" + (hasWcidOverride ? "w" + wcid.Value : "default") + "|r" + (int)rank;

            lock (_lock)
            {
                if (_evalCache.TryGetValue(cacheKey, out var cached))
                    return cached;

                // Same layering the combat snapshot uses, so the GUI/command readout matches what a mob
                // actually gets: v11 anchors -> VariationDefault -> zone -> wcid, each flattened for the
                // rank first, merged per stat.
                var defProfile = AnchoredDefaultProfileFor(area.Variation, rank);
                var zoneLayer = area.Profile.Minion?.ForRank(rank);
                var variantProfile = hasWcidOverride
                    ? ZoneVariantProfile.Merge(defProfile, zoneLayer, area.Profile.WcidOverrides[wcid.Value])
                    : ZoneVariantProfile.Merge(defProfile, zoneLayer);

                var eval = EvaluateVariant(area.Name, variantProfile);
                _evalCache[cacheKey] = eval;
                return eval;
            }
        }

        /// <summary>
        /// The fully-layered profile for a zone (and optionally one WCID), as a live-shaped
        /// <see cref="ZoneVariantProfile"/> rather than a flattened <see cref="EvaluatedProfile"/> — so callers
        /// that need the authored <see cref="StatCurve"/> (the plugin sync payload, command readouts) see the
        /// SAME numbers combat resolves. Merges VariationDefault -&gt; zone -&gt; wcid. Null if no such zone.
        /// </summary>
        public static ZoneVariantProfile ResolveProfileForDisplay(string name, uint? wcid = null)
            => ResolveProfileForDisplayCore(name, wcid);

        /// <summary>
        /// D8 (2026-10-04): the EVALUATED profile a kill of <paramref name="rank"/> reads in this zone - built exactly as the
        /// snapshot builds ZoneRef.ByRank (each layer flattened for the rank, then merged), but for any zone, enabled or not.
        /// The plugin's Salvage Bags tab shows these per-rank values; the merged rows it gets otherwise cannot reproduce the
        /// per-layer rule (a layer's own Default beats a lower layer's rank row). Null if no such zone.
        /// </summary>
        public static EvaluatedProfile ResolveZoneRankForDisplay(string name, ZcRank rank)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var area = FindArea(name);
                if (area == null)
                    return null;
                // the SAME cache key Evaluate uses for a zone-wide (no per-monster bucket) profile of this rank - the same
                // computation, so the two share one entry; _evalCache is cleared on every save. The [[ZC]] push rebuilds
                // its payload every 2 s, so this must not re-merge four profiles each time (review 2026-10-04).
                var cacheKey = area.Name + "|default|r" + (int)rank;
                if (_evalCache.TryGetValue(cacheKey, out var cached))
                    return cached;
                var defProfile = AnchoredDefaultProfileFor(area.Variation, rank);
                var zoneLayer = area.Profile.Minion?.ForRank(rank);
                var eval = EvaluateVariant(area.Name, ZoneVariantProfile.Merge(defProfile, zoneLayer));
                _evalCache[cacheKey] = eval;
                return eval;
            }
        }

        private static ZoneVariantProfile ResolveProfileForDisplayCore(string name, uint? wcid)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var area = FindArea(name);
                if (area == null)
                    return null;

                // Bare zone: the UNFLATTENED merge, Ranks kept, so the plugin's tier / zone grids can show
                // the Regular / Leader / Boss rows (AppendRankRows). A --wcid target: the SAME chain combat
                // resolves for that monster (2026-09-03) - every layer flattened for ITS rank first, so a
                // Leader's Damage Resist reads the Leader row, not the Default row.
                if (!wcid.HasValue)
                {
                    // UNFLATTENED on purpose: AnchoredDefaultProfileFor goes through ForRank, which CLEARS Ranks, so the
                    // tier Default's Regular / Leader / Boss rows never reached the zone-scope grid (review 2026-09-03).
                    // Merge folds Ranks recursively, so the tier's rank rows survive under the zone's own.
                    var tierOwn = DefaultFor(area.Variation)?.Profile;
                    var tierAnchor = area.Variation > 11 ? DefaultFor(11)?.Profile : null;
                    return ZoneVariantProfile.Merge(tierAnchor, tierOwn, area.Profile.Minion);
                }

                var rank = ResolveRankForWcid(area, wcid.Value).Rank;
                var defProfile = AnchoredDefaultProfileFor(area.Variation, rank);
                var zoneLayer = area.Profile.Minion?.ForRank(rank);
                if (area.Profile.WcidOverrides.TryGetValue(wcid.Value, out var bucket))
                    return ZoneVariantProfile.Merge(defProfile, zoneLayer, bucket);

                return ZoneVariantProfile.Merge(defProfile, zoneLayer);
            }
        }

        /// <summary>Which layer a stat's winning value came from, for provenance readouts:
        /// "wcid" / "zone" / "default vN", or null when nothing authors it. Most specific wins.</summary>
        public static string ResolveStatSource(string name, uint? wcid, string stat, ZcRank zoneRank = ZcRank.None)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var area = FindArea(name);
                if (area == null || string.IsNullOrEmpty(stat))
                    return null;

                if (wcid.HasValue
                    && area.Profile.WcidOverrides.TryGetValue(wcid.Value, out var bucket)
                    && bucket?.Stats != null && bucket.Stats.ContainsKey(stat))
                    return "wcid";

                // RANK LAYERS (2026-09-02): the WCID's rank row on a layer sits ABOVE that layer's
                // Default row and BELOW the next more-local layer (owner D2). Same order as ForRank+Merge.
                // zoneRank: the rank row being viewed when there is no monster to take a rank from (the portal's rank tabs)
                var rank = wcid.HasValue ? ResolveRankForWcid(area, wcid.Value).Rank : zoneRank;
                var rankKey = ZoneRank.Key(rank);
                static bool Authors(ZoneVariantProfile p, string s) => p?.Stats != null && p.Stats.ContainsKey(s);
                static bool AuthorsRank(ZoneVariantProfile p, string key, string s)
                    => p?.Ranks != null && p.Ranks.TryGetValue(key, out var r) && Authors(r, s);

                if (rank != ZcRank.None && AuthorsRank(area.Profile.Minion, rankKey, stat))
                    return "zone " + rankKey;
                if (Authors(area.Profile.Minion, stat))
                    return "zone";

                var def = DefaultFor(area.Variation);
                if (rank != ZcRank.None && AuthorsRank(def?.Profile, rankKey, stat))
                    return "default v" + area.Variation + " " + rankKey;
                if (Authors(def?.Profile, stat))
                    return "default v" + area.Variation;

                // the v11 anchor layer rides under every 12+ Default (AnchoredDefaultProfileFor)
                if (area.Variation > 11)
                {
                    var anchor = DefaultFor(11);
                    if (rank != ZcRank.None && AuthorsRank(anchor?.Profile, rankKey, stat))
                        return "default v11 (anchor) " + rankKey;
                    if (Authors(anchor?.Profile, stat))
                        return "default v11 (anchor)";
                }

                return null;
            }
        }

        /// <summary>The Default-layer twin of <see cref="ResolveStatSource"/>: which row of a variation's Default stack a stat's
        /// value comes from, or null when nothing authors it.</summary>
        public static string ResolveDefaultStatSource(int variation, ZcRank rank, string stat)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var rankKey = ZoneRank.Key(rank);
                static bool Authors(ZoneVariantProfile p, string s) => p?.Stats != null && p.Stats.ContainsKey(s);
                static bool AuthorsRank(ZoneVariantProfile p, string key, string s)
                    => p?.Ranks != null && p.Ranks.TryGetValue(key, out var r) && Authors(r, s);

                var own = DefaultFor(variation)?.Profile;
                if (rank != ZcRank.None && AuthorsRank(own, rankKey, stat))
                    return "default v" + variation + " " + rankKey;
                if (Authors(own, stat))
                    return "default v" + variation;

                if (variation > 11)
                {
                    var anchor = DefaultFor(11)?.Profile;
                    if (rank != ZcRank.None && AuthorsRank(anchor, rankKey, stat))
                        return "default v11 (anchor) " + rankKey;
                    if (Authors(anchor, stat))
                        return "default v11 (anchor)";
                }
                return null;
            }
        }

        /// <summary>A stat's whole stack for a zone (optionally one monster's bucket) or a tier Default: every row that could set it,
        /// what each one holds, and which wins. Null when the zone does not exist. Built under the lock, so the rows cannot move
        /// while it reads them; the result holds copies only. Same row order as <see cref="ResolveStatSource"/> and the merge.</summary>
        public static ZoneStatLadder BuildStatLadder(ZoneStatTarget target, string stat)
        {
            EnsureInitialized();
            lock (_lock)
            {
                if (target.IsDefault)
                {
                    var anchorDefault = target.Variation > 11 ? DefaultFor(11)?.Profile : null;
                    var stack = ZoneStatLadderBuilder.TierStack(target.Variation, target.Rank, anchorDefault, DefaultFor(target.Variation)?.Profile);
                    return ZoneStatLadderBuilder.Build(stat, stack);
                }

                var area = FindArea(target.Zone);
                if (area == null)
                    return null;
                var rank = target.Wcid.HasValue ? ResolveRankForWcid(area, target.Wcid.Value).Rank : target.Rank;
                ZoneVariantProfile bucket = null;
                if (target.Wcid.HasValue)
                    area.Profile.WcidOverrides.TryGetValue(target.Wcid.Value, out bucket);
                var zoneStack = ZoneStatLadderBuilder.ZoneStack(area.Name, area.Variation, rank, target.Wcid,
                    area.Variation > 11 ? DefaultFor(11)?.Profile : null, DefaultFor(area.Variation)?.Profile, area.Profile.Minion, bucket);
                return ZoneStatLadderBuilder.Build(stat, zoneStack);
            }
        }

        /// <summary>A variation's Default stack (v11 anchor under it, flattened for the rank, toggles applied) evaluated for display.
        /// Unlike <see cref="EvaluateTierDefault"/> this takes a rank and covers variations outside the endgame band.</summary>
        public static EvaluatedProfile EvaluateDefaultForDisplay(int variation, ZcRank rank)
        {
            EnsureInitialized();
            lock (_lock)
                return EvaluateVariant($"T{variation} Default", AnchoredDefaultProfileFor(variation, rank));
        }

        /// <summary>Evaluate a zone's profile for display/inspection, ignoring the enabled flag. Null if no such zone.</summary>
        public static EvaluatedProfile EvaluateForDisplay(string name, uint? wcid = null)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var area = FindArea(name);
                return area != null ? Evaluate(area, wcid) : null;
            }
        }

        /// <summary>
        /// The zone that ACTUALLY governs a spot: enabled, its Variation matches <paramref name="variation"/>, and
        /// most-specific (fewest landblocks) among the candidates — the same rule <see cref="ResolveForCreature"/>
        /// uses. Returns null if nothing governs here. Use for the GUI "governed by" readout so it reflects the real
        /// winner rather than just any covering zone.
        /// </summary>
        public static ControlledArea ResolveWinnerForLocation(ushort landblock, int variation)
        {
            EnsureInitialized();
            lock (_lock)
            {
                ControlledArea best = null;
                if (_areasByLandblock.TryGetValue(landblock, out var list))
                {
                    foreach (var area in list)
                    {
                        if (!area.Enabled || area.Variation != variation)
                            continue;
                        if (best == null || area.Landblocks.Count < best.Landblocks.Count)
                            best = area;
                    }
                }
                return best;
            }
        }

        /// <summary>Zones whose landblock set contains <paramref name="landblock"/> (for "here"/diagnostics).</summary>
        public static IReadOnlyList<ControlledArea> AreasCovering(ushort landblock)
        {
            EnsureInitialized();
            lock (_lock)
            {
                return _areasByLandblock.TryGetValue(landblock, out var list) ? list.ToList() : new List<ControlledArea>();
            }
        }

        #endregion

        #region mutation

        /// <summary>Zone lookup: case-insensitive, and accepts underscores in place of spaces so a typed
        /// my_zone finds "My Zone" (names may contain spaces; commands without quotes can't). Call under _lock.</summary>
        private static ControlledArea FindArea(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;
            if (_areas.TryGetValue(name, out var a))
                return a;
            if (name.IndexOf('_') >= 0 && _areas.TryGetValue(name.Replace('_', ' '), out a))
                return a;
            return null;
        }

        public static void UpsertArea(ControlledArea area)
        {
            EnsureInitialized();
            lock (_lock)
            {
                area.Landblocks ??= new HashSet<ushort>();
                area.Profile ??= new ZoneScalingProfile();
                area.Effects ??= new ZoneEffects();
                _areas[area.Name] = area;
                Save();
            }
        }

        /// <summary>
        /// Atomically read-modify-write a zone: runs <paramref name="mutate"/> on the live zone object while
        /// holding the manager lock, then persists. Use this for any change that mutates the zone's Profile or
        /// Effects, so two admins editing the same zone at once can't race on the underlying dictionaries.
        /// The mutate callback must only touch the passed <see cref="ControlledArea"/> (no re-entrant manager
        /// calls). Returns false if the zone doesn't exist.
        /// </summary>
        public static bool MutateArea(string name, Action<ControlledArea> mutate)
            => MutateAreaIf(name, a => { mutate(a); return true; });

        /// <summary>As <see cref="MutateArea"/>, but only saves when <paramref name="mutate"/> returns true, so a refused edit
        /// does not rewrite the store. Returns false if the zone doesn't exist.</summary>
        public static bool MutateAreaIf(string name, Func<ControlledArea, bool> mutate)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var a = FindArea(name);
                if (a == null)
                    return false;
                a.Landblocks ??= new HashSet<ushort>();
                a.Profile ??= new ZoneScalingProfile();
                a.Effects ??= new ZoneEffects();
                if (mutate(a))
                    Save();
                return true;
            }
        }

        /// <summary>Runs <paramref name="read"/> on the live zone under the manager lock and returns what it built, for callers off the
        /// game thread that walk a zone's dictionaries. The callback must copy what it keeps. Null if the zone doesn't exist.</summary>
        public static T ReadArea<T>(string name, Func<ControlledArea, T> read) where T : class
        {
            EnsureInitialized();
            lock (_lock)
            {
                var a = FindArea(name);
                return a == null ? null : read(a);
            }
        }

        /// <summary>Runs <paramref name="read"/> over every live zone under the manager lock. The callback must copy what it keeps.</summary>
        public static T ReadAreas<T>(Func<IEnumerable<ControlledArea>, T> read)
        {
            EnsureInitialized();
            lock (_lock)
                return read(_areas.Values);
        }

        /// <summary>Runs <paramref name="read"/> on a variation's live Default (null when none is authored) under the manager lock.
        /// The callback must copy what it keeps.</summary>
        public static T ReadVariationDefault<T>(int variation, Func<VariationDefault, T> read)
        {
            EnsureInitialized();
            lock (_lock)
                return read(DefaultFor(variation));
        }

        // ── per-variation Defaults (2026-07-30) ──

        /// <summary>Read-only snapshot of a variation's Default, or null when none is authored.
        /// RAW - the variation's OWN layer, with no v11 anchor underneath and no StatToggles applied.
        /// That is what the authoring/display surface wants (an editor must show what is actually stored
        /// on the row being edited, not a merged view). Anything that has to answer "what does an item at
        /// this tier resolve to" wants <see cref="GetAnchoredDefaultProfile"/> instead.</summary>
        public static VariationDefault GetVariationDefault(int variation)
        {
            EnsureInitialized();
            lock (_lock)
                return DefaultFor(variation);
        }

        /// <summary>
        /// The Default stat layer an ITEM at this tier resolves against: <see cref="AnchoredDefaultProfileFor"/>
        /// (v11 anchor board under the variation's own Default) with StatToggles applied, i.e. the same
        /// numbers the creature path already sees. Null only for variations outside the endgame band.
        ///
        /// WHY (2026-09-01): ZoneStatResolver read the RAW <see cref="GetVariationDefault"/> at five sites.
        /// Since exactly one Default is authored (v11), that returned null at every tier 12-25, so item
        /// re-resolution silently fell through to the hardcoded ladder while DROPS - which read the zone's
        /// evaluated profile, anchor already merged in by <see cref="BuildZoneRef"/> - used the authored
        /// board. A T25 armour line therefore dropped on band (14,69) and resolved on (28,138): a clean 2x
        /// on first equip, written with SET semantics and saved, with the appraisal text baked at drop
        /// disagreeing forever. This is the resolve-side twin of the 2026-08-30 anchor fix, which only ever
        /// covered the creature path.
        ///
        /// Lock-free by design: precomputed in <see cref="RebuildIndexes"/> and published volatile, because
        /// the equip path reads it once per armour line (up to 11) plus twice per weapon card.
        /// </summary>
        public static ZoneVariantProfile GetAnchoredDefaultProfile(int variation)
        {
            EnsureInitialized();
            return _anchoredDefaults.TryGetValue(variation, out var p) ? p : null;
        }

        /// <summary>
        /// The tier Default as a drop would read it when its zone adds nothing of its own: <see cref="GetAnchoredDefaultProfile"/>
        /// flattened by the same <see cref="EvaluateVariant"/> the zone snapshot uses, so it carries everything a zone profile
        /// does - stats, line bands, slot rules, special and weapon-card toggles. For callers that make a T11+ item with no
        /// monster and no zone behind it (the `/zcrare` dev mint). EMPTY, never null, when nothing is authored for the tier.
        /// Lock-free: the anchored profile is a published copy that is never written again.
        /// </summary>
        public static EvaluatedProfile EvaluateTierDefault(int tier)
            => EvaluateVariant($"T{tier} Default", GetAnchoredDefaultProfile(tier));

        /// <summary>
        /// The endgame tiers (11-25) that have at least one ENABLED saved zone, ascending (T11+ rares, 2026-10-08) - what
        /// ZoneRare.OwnTier needs to tell "the highest tier this player qualifies for" from "the highest one they can
        /// actually farm". Lock-free: a published array, replaced whole on every zone edit and never written in place.
        /// No EnsureInitialized on purpose - the caller is the per-kill loot path, which only gets here after a zone
        /// profile resolved (so the store is loaded); a command calls <see cref="EnsureLoaded"/> first.
        /// </summary>
        public static IReadOnlyList<int> EnabledZoneTiers => _enabledZoneTiers;

        /// <summary>Build one entry of the anchored-Default table. Call under _lock (RebuildIndexes holds it).
        /// StatToggles are applied here EXACTLY as <see cref="EvaluateVariant"/> applies them for the creature
        /// path - a merged toggle of FALSE removes the stat outright, so every consumer falls back - which is
        /// what makes the documented per-stat opt-out ("the only way to exempt a zone/monster from an
        /// inherited Default") finally true on the item side as well. Note the twin is NOT removed, matching
        /// EvaluateVariant: toggling off one box of an anchored pair leaves the surviving _t25 twin, and the
        /// two paths must agree even where the rule is odd.</summary>
        private static void AddAnchored(Dictionary<int, ZoneVariantProfile> into, int variation)
        {
            if (into.ContainsKey(variation))
                return;
            var merged = AnchoredDefaultProfileFor(variation);
            if (merged == null)
                return;
            // Merge() always allocates a fresh profile, but AnchoredDefaultProfileFor short-circuits to a
            // LIVE layer when only one exists - copy before removing anything, or a toggle would mutate the
            // authored store.
            merged = ZoneVariantProfile.Merge(merged);
            if (merged.StatToggles is { Count: > 0 })
                foreach (var kv in merged.StatToggles)
                    if (!kv.Value)
                        merged.Stats.Remove(kv.Key);
            into[variation] = merged;
        }

        // ── live stat resolution: ladder apply versions (2026-08-22) ──

        /// <summary>Lock-free: the ladder apply state for a tier (version 0 / no nerf when never applied).
        /// Called on every equip of a ZC-lined piece, so no lock and no init side effects beyond the first call.</summary>
        public static LadderApply GetLadderVersion(int tier)
        {
            EnsureInitialized();
            return _ladderSnapshot.TryGetValue(tier, out var la) ? la : new LadderApply();
        }

        /// <summary>Every tier with an apply on record, ascending.</summary>
        public static List<KeyValuePair<int, LadderApply>> ListLadderVersions()
        {
            EnsureInitialized();
            return _ladderSnapshot.OrderBy(kv => kv.Key).ToList();
        }

        /// <summary>`/zonecontrol ladder apply`: bump the version for one tier (or every tier 11-25 when
        /// tier is null) so existing items re-resolve against the live ladder on their next equip.
        /// allowNerf = the --nerf flag; without it re-resolution never lowers a stamped value.
        /// Returns the tiers bumped. Persists immediately.</summary>
        public static List<int> BumpLadder(int? tier, bool allowNerf, string by)
        {
            EnsureInitialized();
            var bumped = new List<int>();
            lock (_lock)
            {
                var tiers = tier.HasValue ? new[] { tier.Value } : Enumerable.Range(11, 15).ToArray();
                foreach (var t in tiers)
                {
                    _ladderApplies.TryGetValue(t, out var cur);
                    _ladderApplies[t] = new LadderApply
                    {
                        Version = (cur?.Version ?? 0) + 1,
                        AllowNerf = allowNerf,
                        AppliedBy = by,
                        AppliedUtc = DateTime.UtcNow,
                    };
                    bumped.Add(t);
                }
                Save();
            }
            return bumped;
        }

        // ── per-monster damage multipliers (owner 2026-10-03) ──

        /// <summary>Lock-free: the damage multiplier for a monster wcid, 1.0 when none is set.</summary>
        public static double GetDamageMult(uint wcid)
        {
            EnsureInitialized();
            return _damageMultSnapshot.TryGetValue(wcid, out var m) ? m : 1.0;
        }

        /// <summary>The factor on a monster's damage to a PLAYER: its multiplier when the monster is governed by Zone
        /// Control (an enabled zone resolves it - never retail), else 1.0. Called on every monster hit / spell on a
        /// player, so the empty-map case returns before any resolve.</summary>
        public static float MonsterDamageMultFor(Creature attacker, Creature defender) => MonsterDamageMultForKind(attacker, defender, null);

        /// <summary>MonsterDamageMultFor plus the monster archetype's dial for this attack kind (2026-10-20): missile hits x
        /// archetype_missile_damage_mult, spell hits x archetype_magic_damage_mult. A separate name, not an overload, so the
        /// 2-argument method keeps its exact shape for the test mods that bind it by name.</summary>
        public static float MonsterDamageMultForKind(Creature attacker, Creature defender, CombatType? kind)
        {
            if (!ServerConfig.zonecontrol_enabled.Value || attacker == null || attacker is Player || defender is not Player) return 1f;
            var profile = ResolveCombatProfile(attacker);
            if (profile == null) return 1f;

            // the monster's own multiplier (`damagemult <wcid>`), then the zone / tier / rank one (stat monster_damage_mult,
            // owner 2026-10-05: "a zone wide damage multi") - they stack
            var m = _damageMultSnapshot.TryGetValue(attacker.WeenieClassId, out var own) ? own : 1.0;
            if (profile.Has(ZoneStat.MonsterDamageMult))
            {
                var zone = profile.Get(ZoneStat.MonsterDamageMult);
                if (double.IsFinite(zone) && zone >= DamageMultMin && zone <= DamageMultMax)
                    m *= zone;
            }
            // a player's Destructive Curse on the monster cuts what it deals (owner 2026-10-13) - every path that comes
            // through here: swings with their True Damage, spells, harm, drain, its DoT ticks on a player
            m *= attacker.GetZcCurseDamageDealtMod(profile);
            // monster archetypes (2026-10-20): a rolled bow user's missile hits / caster's spell hits get their own dial
            m *= attacker.ZcArchetypeDamageMult(profile, kind);
            // tiered dungeons (owner 2026-11-11): later rooms of a tier copy hit harder (x1 everywhere else)
            m *= ACE.Server.Managers.TieredDungeons.TieredDungeonRegistry.RoomDamageMult(attacker);
            return (float)m;
        }

        /// <summary>The factor on damage a Zone Control MONSTER takes, from any attacker (stat monster_damage_taken_mult, owner
        /// 2026-10-05: the defense twin of monster_damage_mult). 1.0 for players, combat pets, retail monsters and when unset.
        /// Same bounds as the damage multiplier; an out-of-range stored value is ignored rather than applied.</summary>
        public static float MonsterDamageTakenMultFor(Creature defender)
        {
            if (!ServerConfig.zonecontrol_enabled.Value || defender == null || defender is Player || defender is CombatPet) return 1f;
            var profile = ResolveCombatProfile(defender);
            if (profile == null || !profile.Has(ZoneStat.MonsterDamageTakenMult)) return 1f;
            var m = profile.Get(ZoneStat.MonsterDamageTakenMult);
            return double.IsFinite(m) && m >= DamageMultMin && m <= DamageMultMax ? (float)m : 1f;
        }

        /// <summary>The four player attack types a Zone Control monster can be tuned against (owner 2026-10-12: "option 1,
        /// monster side setting per attack type").</summary>
        public enum ZcAttackKind { None, Melee, Missile, War, Void }

        /// <summary>Which of the four a player's SPELL is: its school's - except a Cast on Strike proc, which counts as the
        /// weapon that fired it (owner 2026-10-12: "tie it to the weapon"). A melee or missile weapon's proc is that weapon's
        /// type; a jewelry proc is whatever the wearer wields (bare hands = melee); a wand's proc is the spell's school.
        /// None for a monster, a pet, or a school that is neither war nor void.</summary>
        public static ZcAttackKind AttackKindOfSpell(ACE.Server.WorldObjects.Creature caster, ACE.Server.WorldObjects.WorldObject launcher,
            ACE.Server.Entity.Spell spell, bool fromProc)
        {
            if (!(caster is ACE.Server.WorldObjects.Player player) || spell == null)
                return ZcAttackKind.None;
            if (fromProc)
            {
                var weapon = launcher;
                if (!(weapon is ACE.Server.WorldObjects.MeleeWeapon) && !(weapon is ACE.Server.WorldObjects.MissileLauncher) && !(weapon is ACE.Server.WorldObjects.Caster))
                    weapon = player.GetEquippedWeapon() ?? player.GetEquippedWand();
                if (weapon is ACE.Server.WorldObjects.MissileLauncher)
                    return ZcAttackKind.Missile;
                if (!(weapon is ACE.Server.WorldObjects.Caster))
                    return ZcAttackKind.Melee;
            }
            return spell.School == ACE.Entity.Enum.MagicSchool.WarMagic ? ZcAttackKind.War
                 : spell.School == ACE.Entity.Enum.MagicSchool.VoidMagic ? ZcAttackKind.Void
                 : ZcAttackKind.None;
        }

        /// <summary><see cref="MonsterDamageTakenMultFor(Creature)"/> x the setting for that attack type
        /// (melee_ / missile_ / war_ / void_damage_taken_mult). Same gates and bounds; unset or None = the overall one alone.</summary>
        public static float MonsterDamageTakenMultFor(Creature defender, ZcAttackKind kind)
        {
            var m = MonsterDamageTakenMultFor(defender);
            if (kind == ZcAttackKind.None || !ServerConfig.zonecontrol_enabled.Value || defender == null || defender is Player || defender is CombatPet)
                return m;
            var stat = kind == ZcAttackKind.Melee ? ZoneStat.MeleeDamageTakenMult
                     : kind == ZcAttackKind.Missile ? ZoneStat.MissileDamageTakenMult
                     : kind == ZcAttackKind.War ? ZoneStat.WarDamageTakenMult
                     : ZoneStat.VoidDamageTakenMult;
            var profile = ResolveCombatProfile(defender);
            if (profile == null || !profile.Has(stat))
                return m;
            var v = profile.Get(stat);
            return double.IsFinite(v) && v >= DamageMultMin && v <= DamageMultMax ? (float)(m * v) : m;
        }

        /// <summary>`/zonecontrol damagemult`: set (or clear with null / 1.0) one monster's multiplier. Persists.</summary>
        public static void SetDamageMult(uint wcid, double? value)
        {
            // the same bounds Load keeps, so no caller can store a value a restart would drop (NaN, Infinity, out of range)
            if (value.HasValue && (!double.IsFinite(value.Value) || value.Value < DamageMultMin || value.Value > DamageMultMax))
                throw new ArgumentOutOfRangeException(nameof(value), value, $"damage multiplier must be {DamageMultMin}-{DamageMultMax}");
            EnsureInitialized();
            lock (_lock)
            {
                if (value == null || value.Value == 1.0) _damageMults.Remove(wcid);
                else _damageMults[wcid] = value.Value;
                _damageMultSnapshot = new Dictionary<uint, double>(_damageMults);
                Save();
            }
        }

        /// <summary>Every monster with a multiplier, by wcid.</summary>
        public static List<KeyValuePair<uint, double>> ListDamageMults()
        {
            EnsureInitialized();
            return _damageMultSnapshot.OrderBy(kv => kv.Key).ToList();
        }

        /// <summary>Variations that currently have an authored Default, ascending.</summary>
        public static List<int> ListVariationDefaults()
        {
            EnsureInitialized();
            lock (_lock)
                return _variationDefaults.Keys.OrderBy(v => v).ToList();
        }

        /// <summary>
        /// Atomically read-modify-write a variation's Default, creating it on first touch, then persist and
        /// republish the snapshot (so every zone at that variation picks the change up live). Mirrors
        /// <see cref="MutateArea"/>. Prunes the entry again if the mutation left it empty.
        /// </summary>
        public static void MutateVariationDefault(int variation, Action<VariationDefault> mutate)
            => MutateVariationDefaultIf(variation, d => { mutate(d); return true; });

        /// <summary>As <see cref="MutateVariationDefault"/>, but only saves when <paramref name="mutate"/> returns true, so a refused
        /// edit does not rewrite the store. A Default this call had to create is dropped again if it stays empty.</summary>
        public static void MutateVariationDefaultIf(int variation, Func<VariationDefault, bool> mutate)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var created = !_variationDefaults.TryGetValue(variation, out var def) || def == null;
                if (created)
                    _variationDefaults[variation] = def = new VariationDefault();

                def.Profile ??= new ZoneVariantProfile();
                def.Effects ??= new ZoneEffects();
                def.Appearance ??= new ZoneAppearance();

                var changed = mutate(def);

                // an empty Default goes after an edit that left it empty, or when this call made it; a refused edit leaves a stored
                // (even empty) Default alone, as the shard still holds it (review 2026-11-19)
                if ((changed || created) && def.IsEmpty && string.IsNullOrWhiteSpace(def.Notes))
                    _variationDefaults.Remove(variation);

                if (changed)
                    Save();
            }
        }

        /// <summary>Drop a variation's Default entirely. Returns false when there wasn't one.</summary>
        public static bool ClearVariationDefault(int variation)
        {
            EnsureInitialized();
            lock (_lock)
            {
                if (!_variationDefaults.Remove(variation))
                    return false;
                Save();
                return true;
            }
        }

        /// <summary>Deep-copy one variation's Default over another (seed v12 from v11, then tweak).
        /// Returns false when the source has no Default.</summary>
        public static bool CopyVariationDefault(int from, int to)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var src = DefaultFor(from);
                if (src == null)
                    return false;

                _variationDefaults[to] = new VariationDefault
                {
                    // Merge against nothing = a clean deep copy with every nested value cloned
                    Profile = ZoneVariantProfile.Merge(src.Profile),
                    Effects = src.Effects?.Clone() ?? new ZoneEffects(),
                    Appearance = src.Appearance?.Clone() ?? new ZoneAppearance(),
                    Notes = src.Notes,
                };
                Save();
                return true;
            }
        }

        public static bool RemoveArea(string name)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var a = FindArea(name);
                if (a == null) return false;
                _areas.Remove(a.Name);
                Save();
                return true;
            }
        }

        /// <summary>Rename a zone. Returns false if the old name is missing or the new name is taken by a
        /// DIFFERENT zone (renaming a zone to a different casing of its own name is allowed).</summary>
        public static bool RenameArea(string oldName, string newName)
        {
            EnsureInitialized();
            lock (_lock)
            {
                if (string.IsNullOrWhiteSpace(newName))
                    return false;
                var area = FindArea(oldName);
                if (area == null)
                    return false;
                if (_areas.TryGetValue(newName, out var clash) && !ReferenceEquals(clash, area))
                    return false;
                _areas.Remove(area.Name);
                area.Name = newName;
                _areas[newName] = area;
                Save();
                return true;
            }
        }

        public static bool SetEnabled(string name, bool enabled)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var a = FindArea(name);
                if (a == null) return false;
                a.Enabled = enabled;
                Save();
                return true;
            }
        }

        public static bool SetBounded(string name, bool bounded)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var a = FindArea(name);
                if (a == null) return false;
                a.Bounded = bounded;
                Save();
                return true;
            }
        }

        /// <summary>
        /// Bounty for a zone (owner 2026-09-23): applies one edit to the zone's CURRENT settings under the store lock and
        /// saves - read, change and write in one step, so two admins' edits each touch only their own reward and neither
        /// writes back an old copy over the other. <paramref name="edit"/> returns why it refused (nothing is saved then), or
        /// null. Returns the settings as they now are (null for no such zone), and the refusal.
        /// </summary>
        public static BountyConfig EditBounty(string name, Func<BountyConfig, string> edit, out string refused, int minVariation = 0)
        {
            refused = null;
            EnsureInitialized();
            lock (_lock)
            {
                var a = FindArea(name);
                if (a == null) return null;
                // checked here, under the lock that commits the edit: a variation change can't slip in between (review 2026-11-19)
                if (a.Variation < minVariation)
                {
                    refused = $"Bounty needs variation {minVariation}+ - '{a.Name}' is on v{a.Variation}, a retail layer. Nothing changed.";
                    return (a.Bounty ?? new BountyConfig()).Clone();
                }
                var cfg = (a.Bounty ?? new BountyConfig()).Clone();
                refused = edit(cfg);
                if (refused != null)
                    return (a.Bounty ?? new BountyConfig()).Clone();
                a.Bounty = cfg;
                Save();
                return cfg.Clone();
            }
        }

        /// <summary>
        /// Every enabled zone with an active Bounty, sorted by name - /bounty list (owner 2026-09-27). Lock-free snapshot read.
        /// Zones at the endgame layers only (EndgameZoneRef's floor), and none while the Zone Control master switch is off. It
        /// does not re-check where a zone would actually decide a kill: a zone wholly covered by smaller zones, or lying only
        /// inside a Vaulted Dungeon (whose own setting wins), is still listed. No such zone exists today (2026-09-27).
        /// </summary>
        public static List<(string Name, BountyConfig Reward)> ActiveZoneBounties()
        {
            var list = new List<(string Name, BountyConfig Reward)>();
            if (!ServerConfig.zonecontrol_enabled.Value)
                return list;

            var seen = new HashSet<ZoneRef>();   // a zone is listed under each of its landblocks: once each
            foreach (var refs in _snapshot.ByLandblock.Values)
                foreach (var zone in refs)
                    if (seen.Add(zone) && zone.Bounty != null && zone.Bounty.Active && zone.Variation >= VariationManager.EndgameMinVariation)
                        list.Add((zone.Name, zone.Bounty));

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        /// <summary>The ZONE-WIDE bounty (owner 2026-10-05) when it is on and this object stands in an enabled Zone Control zone at
        /// v11+ (EndgameZoneRef - also nothing while the master switch is off), else null. Lock-free snapshot read.</summary>
        public static BountyConfig ResolveZoneWideBounty(WorldObject wo)
        {
            var cfg = _zoneWideBountySnapshot;
            if (cfg == null || !cfg.Active)
                return null;
            return EndgameZoneRef(wo) != null ? cfg : null;
        }

        /// <summary>ALLOWED PROCS (owner 2026-10-06): true = this proc spell is never force-resisted for being on gear below T11.
        /// Lock-free snapshot read.</summary>
        public static bool IsProcAllowed(uint spellId) => _procAllowSnapshot.Contains(spellId);

        public static List<uint> ListProcAllow()
        {
            EnsureInitialized();
            return _procAllowSnapshot.OrderBy(x => x).ToList();
        }

        /// <summary>Adds (on) or removes a proc spell id from the allow list; false when nothing changed.</summary>
        public static bool SetProcAllow(uint spellId, bool on)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var changed = on ? _procAllow.Add(spellId) : _procAllow.Remove(spellId);
                if (!changed) return false;
                _procAllowSnapshot = new HashSet<uint>(_procAllow);
                Save();
                return true;
            }
        }

        /// <summary>A copy of the zone-wide bounty's settings (for /zonecontrol zonebounty show and the plugin wire).</summary>
        public static BountyConfig GetZoneWideBounty()
        {
            EnsureInitialized();
            return (_zoneWideBountySnapshot ?? new BountyConfig()).Clone();
        }

        /// <summary>One locked read-change-write of the zone-wide bounty (the same shape as EditBounty for a zone).</summary>
        public static BountyConfig EditZoneWideBounty(Func<BountyConfig, string> edit, out string refused)
        {
            refused = null;
            EnsureInitialized();
            lock (_lock)
            {
                var cfg = (_zoneWideBounty ?? new BountyConfig()).Clone();
                refused = edit(cfg);
                if (refused != null)
                    return (_zoneWideBounty ?? new BountyConfig()).Clone();
                _zoneWideBounty = cfg;
                _zoneWideBountySnapshot = cfg.Clone();
                Save();
                return cfg.Clone();
            }
        }

        /// <summary>A deep copy of the region bounties for the volatile snapshot. Call under _lock.</summary>
        private static Dictionary<string, BountyConfig> CloneRegionBounties()
        {
            var copy = new Dictionary<string, BountyConfig>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _regionBounties) copy[kv.Key] = kv.Value.Clone();
            return copy;
        }

        /// <summary>The region (BountyRegions) a key names, or null for an unknown key.</summary>
        public static (string Key, string Name, HashSet<ushort> Landblocks)? FindBountyRegion(string key)
        {
            foreach (var r in BountyRegions)
                if (string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase))
                    return r;
            return null;
        }

        /// <summary>
        /// ITEM BOUNTIES (owner 2026-11-10): the BountyRegions key ("vod", "t10") of the region this object stands in, below
        /// T11 only - the same area ResolveRegionBounty uses - whether or not that region's own bounty is on. Null elsewhere,
        /// and everywhere while Zone Control is off (zonecontrol_enabled, as ResolveRegionBounty): region item bounties then
        /// neither drop nor count, and applied ones wait. The cheap landblock test runs first: most deaths are nowhere near.
        /// </summary>
        public static string BountyRegionAt(WorldObject wo)
            => ServerConfig.zonecontrol_enabled.Value ? RegionAt(wo) : null;

        /// <summary>
        /// The BountyRegions key ("vod", "t10") of the region this object stands in, below T11 only; null elsewhere. The same
        /// area as <see cref="BountyRegionAt"/> without the zonecontrol_enabled switch: staff kill rates count T10 kills
        /// whether or not Zone Control is on, as they count T11+ kills (TierRewardScale.KillTier ignores the switch too).
        /// </summary>
        public static string RegionAt(WorldObject wo)
        {
            if (wo?.Location == null)
                return null;
            var landblock = (ushort)wo.Location.Landblock;
            // the variation (a property read) only for objects inside a region: most deaths are nowhere near one
            return RegionOfLandblock(landblock) == null ? null : RegionKey(landblock, GetEffectiveVariation(wo));
        }

        /// <summary>The BountyRegions key whose landblocks hold <paramref name="landblock"/>, at any variation; null if none.</summary>
        private static string RegionOfLandblock(ushort landblock)
        {
            foreach (var r in BountyRegions)
                if (r.Landblocks.Contains(landblock))
                    return r.Key;
            return null;
        }

        /// <summary>
        /// The region rule on its own: the BountyRegions key of <paramref name="landblock"/> at
        /// <paramref name="effectiveVariation"/>, or null - outside every region, or at an endgame variation (T11+), where the
        /// landblock belongs to a tier, not a region.
        /// </summary>
        internal static string RegionKey(ushort landblock, int effectiveVariation)
            => effectiveVariation >= VariationManager.EndgameMinVariation ? null : RegionOfLandblock(landblock);

        /// <summary>
        /// Whether a kill at <paramref name="variation"/> can roll a tier bounty at all. A kill's profile comes from the enabled
        /// zone that governs it (the Default is already merged into it), so only those zones count - each rank, and each
        /// per-monster bucket - and a Default alone, overridden to zero everywhere, drops nothing.
        /// </summary>
        public static bool TierBountyCanDrop(int variation)
        {
            EnsureInitialized();
            return TierBountyCanDrop(variation, _snapshot.ByLandblock.Values);
        }

        /// <summary>
        /// The gate over the enabled zones of each landblock (the test seam). Only the zone that WINS a landblock counts (fewest
        /// landblocks, as FindZoneRef picks it), a zone's Default alone never counts, and a per-monster bucket of a monster the
        /// zone exempts is skipped (that monster is ungoverned).
        /// </summary>
        internal static bool TierBountyCanDrop(int variation, IEnumerable<IEnumerable<ZoneRef>> zonesByLandblock)
        {
            var winners = new HashSet<ZoneRef>();
            foreach (var list in zonesByLandblock)
            {
                ZoneRef best = null;
                foreach (var z in list)
                    if (z.Variation == variation && (best == null || z.LandblockCount < best.LandblockCount))
                        best = z;
                if (best != null)
                    winners.Add(best);
            }
            return AnyBountyOdds(winners.SelectMany(z => (z.ByRank ?? Array.Empty<EvaluatedProfile>())
                .Concat((z.Wcid ?? new Dictionary<uint, EvaluatedProfile[]>()).Where(kv => z.ExemptWcids == null || !z.ExemptWcids.Contains(kv.Key))
                    .SelectMany(kv => kv.Value))));
        }

        /// <summary>True when any of the profiles has item bounty odds of 1 in N kills or better (N at least 1).</summary>
        internal static bool AnyBountyOdds(IEnumerable<EvaluatedProfile> profiles)
            => profiles.Any(p => p != null && ZoneStatResolver.OddsToInt(p.Get(ZoneStat.BountyOdds, 0.0)) > 0);

        /// <summary>ITEM BOUNTIES: a region's item bounty drop odds (1 in N kills; 0 = none drop), from the snapshot.</summary>
        public static int RegionItemBountyOdds(string key)
            => key != null && _regionBountySnapshot.TryGetValue(key, out var cfg) ? cfg.ItemBountyOdds : 0;

        // ── Item bounty reward tables (owner 2026-11-10: mystery rewards live in Zone Control, not in the weenie) ──

        // \z, not $: "$" would also accept a name ending in a newline
        private static readonly System.Text.RegularExpressions.Regex RewardTableNameRegex =
            new(@"^[a-z0-9_-]{1,32}(\.[a-z0-9_-]{1,8})?\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// A reward table name: 1-32 of a-z, 0-9, '_' and '-' (lower case), optionally followed by ".place" - a tier t11-t25
        /// ("t15") or a bounty region key ("vod") - for the table that overrides the base one at that place. Any other
        /// suffix is refused: a typo ("mystery.t51") would make a table no bounty ever reads.
        /// </summary>
        public static bool IsValidRewardTableName(string name)
        {
            if (string.IsNullOrEmpty(name) || !RewardTableNameRegex.IsMatch(name))
                return false;
            var dot = name.IndexOf('.');
            return dot < 0 || IsBountyPlaceKey(name[(dot + 1)..]);
        }

        /// <summary>A place an item bounty counts in: "t11".."t25" or a BountyRegions key ("vod", "t10").</summary>
        internal static bool IsBountyPlaceKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            if (FindBountyRegion(key) != null) return true;
            return key.Length == 3 && key[0] == 't' && int.TryParse(key.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var tier)
                && tier >= 11 && tier <= 25;
        }

        /// <summary>
        /// The table a bounty naming <paramref name="name"/> rolls from at <paramref name="placeKey"/> ("t15", "vod"):
        /// "name.place" when it has an entry that can be chosen, else "name" when it has one, else null. With
        /// <paramref name="payable"/>, an entry counts only if it passes (an item that can be made), so a place table with
        /// nothing payable never hides a good base table. Pure, for tests.
        /// </summary>
        internal static (string Name, BountyRewardTable Table)? ResolveRewardTable(IReadOnlyDictionary<string, BountyRewardTable> tables, string name, string placeKey,
            Func<BountyRewardEntry, bool> payable = null)
        {
            if (tables == null || string.IsNullOrEmpty(name))
                return null;
            bool Usable(BountyRewardTable t) => t != null && t.Valid.Any(e => payable == null || payable(e));
            if (!string.IsNullOrEmpty(placeKey) && tables.TryGetValue(name + "." + placeKey, out var placed) && Usable(placed))
                return (name + "." + placeKey, placed);
            return tables.TryGetValue(name, out var table) && Usable(table) ? (name, table) : null;
        }

        /// <summary>
        /// ITEM BOUNTIES: the live reward table (a copy) a mystery bounty naming <paramref name="name"/> rolls from at
        /// <paramref name="placeKey"/>, or null when there is none with an entry that can be chosen (and passes
        /// <paramref name="payable"/>, when given). Lock-free snapshot read.
        /// </summary>
        public static (string Name, BountyRewardTable Table)? ResolveBountyRewardTable(string name, string placeKey, Func<BountyRewardEntry, bool> payable = null)
        {
            var found = ResolveRewardTable(_bountyRewardTableSnapshot, (name ?? "").Trim().ToLowerInvariant(), (placeKey ?? "").Trim().ToLowerInvariant(), payable);
            return found.HasValue ? (found.Value.Name, found.Value.Table.Clone()) : null;
        }

        /// <summary>Every reward table's name and a copy, ordered by name (for /zonecontrol bountytable list).</summary>
        public static List<(string Name, BountyRewardTable Table)> ListBountyRewardTables()
        {
            EnsureInitialized();
            return _bountyRewardTableSnapshot.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, kv.Value.Clone())).ToList();
        }

        /// <summary>A copy of one reward table, or null when there is none by that name.</summary>
        public static BountyRewardTable GetBountyRewardTable(string name)
        {
            EnsureInitialized();
            return _bountyRewardTableSnapshot.TryGetValue((name ?? "").Trim(), out var table) ? table.Clone() : null;
        }

        /// <summary>
        /// One locked read-change-write of a reward table, made when it doesn't exist yet (the same shape as
        /// EditRegionBounty): <paramref name="edit"/> returns null to keep its change, or the refusal shown to the admin.
        /// Saves the store. Returns a copy of the table as it is now (null when refused before it existed).
        /// </summary>
        public static BountyRewardTable EditBountyRewardTable(string name, Func<BountyRewardTable, string> edit, out string refused)
        {
            refused = null;
            EnsureInitialized();
            name = (name ?? "").Trim().ToLowerInvariant();
            if (!IsValidRewardTableName(name))
            {
                refused = $"'{name}' isn't a table name: a-z, 0-9, _ and - (up to 32), optionally .t15 or .vod for one place.";
                return null;
            }
            lock (_lock)
            {
                var table = _bountyRewardTables.TryGetValue(name, out var current) ? current.Clone() : new BountyRewardTable();
                refused = edit(table);
                if (refused != null)
                    return current?.Clone();
                table.Sanitize();
                _bountyRewardTables[name] = table;
                _bountyRewardTableSnapshot = CloneBountyRewardTables();
                Save();
                return table.Clone();
            }
        }

        /// <summary>Deletes a whole reward table; false when there was none by that name. Saves the store.</summary>
        public static bool DeleteBountyRewardTable(string name)
        {
            EnsureInitialized();
            lock (_lock)
            {
                if (!_bountyRewardTables.Remove((name ?? "").Trim().ToLowerInvariant()))
                    return false;
                _bountyRewardTableSnapshot = CloneBountyRewardTables();
                Save();
                return true;
            }
        }

        /// <summary>
        /// ITEM BOUNTIES: every bounty's per-place drop weights and off switch, as last saved - a snapshot of deep copies that
        /// is never changed once published (treat it as read-only). Lock-free (a bounty drop roll reads it).
        /// </summary>
        public static IReadOnlyDictionary<uint, BountyPlaceWeights> BountyPlaceWeightSnapshot()
        {
            EnsureInitialized();
            return _bountyPlaceWeightSnapshot;
        }

        /// <summary>
        /// One locked read-change-write of a bounty's per-place weights (the same shape as EditBountyRewardTable):
        /// <paramref name="edit"/> changes a copy and returns null to keep it, or the refusal shown to the admin.
        /// <paramref name="before"/> is a copy of the weights before the edit. An entry left with nothing set is removed.
        /// Saves the store. Returns a copy of the weights as they are now (empty when nothing is set).
        /// </summary>
        public static BountyPlaceWeights EditBountyPlaceWeights(uint wcid, Func<BountyPlaceWeights, string> edit, out BountyPlaceWeights before, out string refused)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var current = _bountyPlaceWeights.TryGetValue(wcid, out var have) ? have.Clone() : new BountyPlaceWeights();
                before = current.Clone();
                refused = edit(current);
                if (refused != null)
                    return before;

                current.Sanitize(IsBountyPlaceKey);
                if (current.IsEmpty)
                    _bountyPlaceWeights.Remove(wcid);
                else
                    _bountyPlaceWeights[wcid] = current;
                _bountyPlaceWeightSnapshot = CloneBountyPlaceWeights();
                Save();
                return current.Clone();
            }
        }

        /// <summary>
        /// ITEM BOUNTIES: every bounty's kill count override, as last saved - deep copies, never changed once published. Lock-free
        /// (every new bounty item reads it).
        /// </summary>
        public static IReadOnlyDictionary<uint, BountyKillRange> BountyKillSnapshot()
        {
            EnsureInitialized();
            return _bountyKillSnapshot;
        }

        /// <summary>One bounty's kill count override, or null when it uses its weenie's own count.</summary>
        public static BountyKillRange BountyKillsFor(uint wcid)
            => wcid != 0 && BountyKillSnapshot().TryGetValue(wcid, out var r) ? r : null;

        /// <summary>
        /// Sets (<paramref name="range"/>) or clears (null) one bounty's kill count override and saves the store, which logs it
        /// as part "bounty:kills" (so History can revert it). <paramref name="expected"/> is the override the editor saw (null =
        /// none): checked under the lock, so two people saving at once can't both pass. <paramref name="conflict"/> = refused for
        /// that. Returns the refusal, or null when saved.
        /// </summary>
        public static string EditBountyKills(uint wcid, BountyKillRange range, BountyKillRange expected, out bool conflict)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var refused = ApplyBountyKillEdit(_bountyKills, wcid, range, expected, BountyManager.MaxKills, Save, out conflict);
                // published only once stored: new items made while the save runs (or after it fails) keep the old count
                if (refused == null) _bountyKillSnapshot = CloneBountyKills();
                return refused;
            }
        }

        /// <summary>
        /// The stored kill count overrides that are still usable: a zero id, a missing range or one outside 1..
        /// <paramref name="maxKills"/> (a hand edit, or a lower cap since) is dropped and reported to <paramref name="dropped"/>.
        /// Deep copies.
        /// </summary>
        internal static Dictionary<uint, BountyKillRange> ValidBountyKills(IDictionary<uint, BountyKillRange> stored, int maxKills,
            Action<uint, BountyKillRange> dropped = null)
        {
            var valid = new Dictionary<uint, BountyKillRange>();
            if (stored == null) return valid;
            foreach (var kv in stored)
            {
                if (kv.Key == 0 || kv.Value == null) continue;
                if (kv.Value.IsValid(maxKills)) valid[kv.Key] = kv.Value.Clone();
                else dropped?.Invoke(kv.Key, kv.Value);
            }
            return valid;
        }

        /// <summary>
        /// The body of <see cref="EditBountyKills"/> on <paramref name="kills"/> (call under _lock): checks the editor saw the
        /// current override, sets or clears it, then runs <paramref name="save"/>. A save that throws puts the override back as
        /// it was and rethrows (left in memory, a retry would be refused as "already its kill count" and never reach the DB).
        /// Returns the refusal, or null when changed and saved.
        /// </summary>
        internal static string ApplyBountyKillEdit(Dictionary<uint, BountyKillRange> kills, uint wcid, BountyKillRange range,
            BountyKillRange expected, int maxKills, Action save, out bool conflict)
        {
            var before = kills.TryGetValue(wcid, out var have) ? have.Clone() : null;
            conflict = before?.Min != expected?.Min || before?.Max != expected?.Max;
            if (conflict)
                return "Someone changed this bounty's kill count since the page loaded. Nothing was changed; the page shows the current count.";
            if (range != null && !range.IsValid(maxKills))
                return $"Kills: 1 to {maxKills:N0}, the lowest no more than the highest.";
            if (range == null)
            {
                if (before == null) return "That bounty already uses its own kill count.";
                kills.Remove(wcid);
            }
            else
            {
                if (before != null && before.Min == range.Min && before.Max == range.Max) return "That is already its kill count.";
                kills[wcid] = range.Clone();
            }
            try
            {
                save();
            }
            catch
            {
                if (before == null) kills.Remove(wcid);
                else kills[wcid] = before;
                throw;
            }
            return null;
        }

        /// <summary>A deep copy of the kill count overrides for the volatile snapshot. Call under _lock (or while loading).</summary>
        private static IReadOnlyDictionary<uint, BountyKillRange> CloneBountyKills()
            => _bountyKills.ToDictionary(kv => kv.Key, kv => kv.Value.Clone());

        /// <summary>A deep copy of the per-place weights for the volatile snapshot. Call under _lock (or while loading).</summary>
        private static IReadOnlyDictionary<uint, BountyPlaceWeights> CloneBountyPlaceWeights()
            => _bountyPlaceWeights.ToDictionary(kv => kv.Key, kv => kv.Value.Clone());

        /// <summary>A deep copy of the reward tables for the volatile snapshot. Call under _lock (or while loading).</summary>
        private static Dictionary<string, BountyRewardTable> CloneBountyRewardTables()
        {
            var copy = new Dictionary<string, BountyRewardTable>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _bountyRewardTables)
                copy[kv.Key] = kv.Value.Clone();
            return copy;
        }

        /// <summary>
        /// REGION BOUNTY (owner 2026-10-07): the active region bounty where this object stands - Valley of Death or Thaelaryn
        /// Island - or null. Below T11 only (a v11+ copy of those landblocks belongs to the Zone Control zones and their bounties),
        /// and nothing while the Zone Control master switch is off, like every other Bounty. Lock-free snapshot read.
        /// </summary>
        public static (string Key, string Name, BountyConfig Reward)? ResolveRegionBounty(WorldObject wo)
        {
            var snap = _regionBountySnapshot;
            if (snap.Count == 0 || wo?.Location == null || !ServerConfig.zonecontrol_enabled.Value)
                return null;
            if (GetEffectiveVariation(wo) >= VariationManager.EndgameMinVariation)
                return null;

            var landblock = (ushort)wo.Location.Landblock;
            foreach (var r in BountyRegions)
                if (r.Landblocks.Contains(landblock) && snap.TryGetValue(r.Key, out var cfg) && cfg.Active)
                    return (r.Key, r.Name, cfg);
            return null;
        }

        /// <summary>Every active region bounty, in BountyRegions order (for /bounty list).</summary>
        public static List<(string Key, string Name, BountyConfig Reward)> ActiveRegionBounties()
        {
            var list = new List<(string Key, string Name, BountyConfig Reward)>();
            if (!ServerConfig.zonecontrol_enabled.Value)
                return list;
            var snap = _regionBountySnapshot;
            foreach (var r in BountyRegions)
                if (snap.TryGetValue(r.Key, out var cfg) && cfg.Active)
                    list.Add((r.Key, r.Name, cfg));
            return list;
        }

        /// <summary>A copy of one region bounty's settings (for /zonecontrol regionbounty show and the plugin wire).</summary>
        public static BountyConfig GetRegionBounty(string key)
        {
            EnsureInitialized();
            return _regionBountySnapshot.TryGetValue(key ?? "", out var cfg) ? cfg.Clone() : new BountyConfig();
        }

        /// <summary>One locked read-change-write of a region bounty (the same shape as EditZoneWideBounty).</summary>
        public static BountyConfig EditRegionBounty(string key, Func<BountyConfig, string> edit, out string refused)
        {
            refused = null;
            EnsureInitialized();
            key = (key ?? "").ToLowerInvariant();
            // only a region the loader keeps (CodeRabbit 2026-10-07): an unknown key would save, then vanish on the next load
            if (FindBountyRegion(key) == null)
            {
                refused = $"unknown region '{key}'.";
                return new BountyConfig();
            }
            lock (_lock)
            {
                var cfg = _regionBounties.TryGetValue(key, out var current) ? current.Clone() : new BountyConfig();
                refused = edit(cfg);
                if (refused != null)
                    return current?.Clone() ?? new BountyConfig();
                _regionBounties[key] = cfg;
                _regionBountySnapshot = CloneRegionBounties();
                Save();
                return cfg.Clone();
            }
        }

        /// <summary>
        /// Bounty (owner 2026-09-23): the governing zone's reward where this object stands - its name and settings - or
        /// null. Same rules as Zone Share: the most specific zone decides, enabled zones at v11+ only, nothing while the master
        /// switch is off. Asked for both the killer and the victim (they must be in the same area). Lock-free snapshot read.
        /// </summary>
        public static (string Name, BountyConfig Reward)? ResolveBounty(WorldObject wo)
        {
            var best = EndgameZoneRef(wo);
            if (best?.Bounty == null || !best.Bounty.Active)
                return null;

            return (best.Name, best.Bounty);
        }

        /// <summary>Zone Share on/off for a zone (owner 2026-09-23). Save() rebuilds the snapshot the kill hooks read.</summary>
        public static bool SetZoneShare(string name, bool zoneShare)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var a = FindArea(name);
                if (a == null) return false;
                a.ZoneShare = zoneShare;
                Save();
                return true;
            }
        }

        /// <summary>Set a zone's kill luminance switch (owner 2026-12-28): true = on, false = off, null = the tier rule
        /// (zc_lum_bank_max_tier). Null = saved, else why nothing was changed. <paramref name="expected"/> is the switch the editor
        /// was looking at (LumBankRule.SwitchText), null = not checked. Save() rebuilds the snapshot the kill reads.</summary>
        public static string SetKillLuminance(string name, bool? on, string expected = null)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var a = FindArea(name);
                if (a == null)
                    return $"No zone '{name}'. Nothing changed.";
                if (a.Variation < VariationManager.EndgameMinVariation || a.Variation > ZoneRare.MaxTier)
                    return $"The luminance switch is for T{VariationManager.EndgameMinVariation}-T{ZoneRare.MaxTier} zones - '{a.Name}' is on v{a.Variation}, where kills always pay luminance. Nothing changed.";
                var now = LumBankRule.SwitchText(a.KillLuminance);
                if (expected != null && !expected.Equals(now, StringComparison.OrdinalIgnoreCase))
                    return $"The luminance switch of '{a.Name}' changed since you loaded it: it is now {now}. Nothing changed.";
                var was = a.KillLuminance;
                a.KillLuminance = on;
                try { Save(); }
                catch
                {
                    // not stored: the switch goes back, in the zone and in the snapshot the kill reads, so nothing shows a value that is not there
                    a.KillLuminance = was;
                    RebuildIndexes();
                    throw;
                }
                return null;
            }
        }

        public static bool SetVariation(string name, int variation)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var a = FindArea(name);
                if (a == null) return false;
                var (wasVariation, wasLuminance) = (a.Variation, a.KillLuminance);
                // the kill luminance switch was set for the old tier: a zone moved to another one follows that tier's own rule
                if (a.Variation != variation)
                    a.KillLuminance = null;
                a.Variation = variation;
                try { Save(); }
                catch
                {
                    // not stored: the zone stays on its old tier with its own switch, as SetKillLuminance does
                    (a.Variation, a.KillLuminance) = (wasVariation, wasLuminance);
                    RebuildIndexes();
                    throw;
                }
                return true;
            }
        }

        /// <summary>Set (tag non-null/non-empty) or clear (tag null/empty) a manual terrain override for one
        /// landblock. Returns false only when the zone doesn't exist. Display-only — no snapshot rebuild needed,
        /// but Save() persists it to the shard store so it survives restarts and shows on every client.</summary>
        public static bool SetTerrainOverride(string name, ushort landblock, string tag)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var a = FindArea(name);
                if (a == null) return false;
                a.TerrainOverrides ??= new Dictionary<ushort, string>();
                if (string.IsNullOrEmpty(tag))
                    a.TerrainOverrides.Remove(landblock);
                else
                    a.TerrainOverrides[landblock] = tag;
                Save();
                return true;
            }
        }

        public static bool AddLandblock(string name, ushort landblock)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var a = FindArea(name);
                if (a == null) return false;
                a.Landblocks.Add(landblock);
                Save();
                return true;
            }
        }

        public static bool RemoveLandblock(string name, ushort landblock)
        {
            EnsureInitialized();
            lock (_lock)
            {
                var a = FindArea(name);
                if (a == null) return false;
                var changed = a.Landblocks.Remove(landblock);
                if (changed) Save();
                return changed;
            }
        }

        public static ControlledArea GetArea(string name)
        {
            EnsureInitialized();
            lock (_lock)
            {
                return FindArea(name);
            }
        }

        /// <summary>A copy of an area's landblocks taken under the manager lock - the area object is live, and addlb / removelb
        /// change its set while a caller iterates it.</summary>
        public static List<ushort> SnapshotLandblocks(ControlledArea area)
        {
            if (area == null) return new List<ushort>();
            lock (_lock)
                return area.Landblocks.ToList();
        }

        public static IReadOnlyList<ControlledArea> ListAreas()
        {
            EnsureInitialized();
            lock (_lock)
            {
                return _areas.Values.ToList();
            }
        }

        /// <summary>Distinct Creature WCIDs spawnable in a zone's landblocks at its variation (for the plugin's
        /// per-monster override dropdown).</summary>
        public static List<(uint Wcid, string Name, bool IsMonster)> GetAreaMobs(string name)
        {
            EnsureInitialized();
            ControlledArea area;
            lock (_lock)
            {
                area = FindArea(name);
                if (area == null)
                    return new List<(uint, string, bool)>();
            }
            return GetLandblockMobs(area.Landblocks, area.Variation);
        }

        /// <summary>Which of a zone's WCIDs carry a per-monster override, for the plugin's roster badges.
        /// Bit 1 = stat/prop override (a non-empty WcidOverrides bucket - the full standalone stat set),
        /// bit 2 = appearance override. A WCID absent from the map runs on the zone defaults.</summary>
        public static Dictionary<uint, int> GetAreaMobOverrideFlags(string name)
        {
            EnsureInitialized();
            var flags = new Dictionary<uint, int>();
            lock (_lock)
            {
                var area = FindArea(name);
                if (area == null)
                    return flags;

                foreach (var kv in area.Profile.WcidOverrides)
                    if (kv.Value != null && !VariantIsEmpty(kv.Value))
                        flags[kv.Key] = 1;

                if (area.AppearanceByWcid != null)
                    foreach (var kv in area.AppearanceByWcid)
                        if (kv.Value != null && !kv.Value.IsEmpty)
                            flags[kv.Key] = flags.TryGetValue(kv.Key, out var f) ? f | 2 : 2;
            }
            return flags;
        }

        /// <summary>Re-reads the store from the shard (e.g. after out-of-band edits). Load is build-then-commit, so on a failure
        /// the previous zones keep running - and the error is thrown, so the caller never reports a reload that did not happen.
        /// Also makes the item bounty drop table re-read on its next roll.</summary>
        public static void Reload()
        {
            lock (_lock)
            {
                _questRows = null;   // quest registry re-reads from ace_world on next pull
                Load();
                _initialized = true;
            }
            // /zonecontrol reload and /settings import come through here: a bounty the newly loaded per-place weights give a
            // weight joins the item bounty drop table on the next roll, not at the 5-minute refresh
            ItemBounties.InvalidateDropTable();
        }

        // ── Quest registry (plugin "Quests" tab) ──
        // Authored rows live in ace_world.zonecontrol_quest (one row per quest; each content wave's SQL
        // artifact appends its own rows). The registry is display data only — stamps/emotes/KillQuest props
        // are the real quest machinery. NPC coords are resolved from landblock_instance by npc_wcid so
        // moving an NPC never stales the tab, and "wired" flags rows whose stamp or NPC is missing.

        public sealed class ZoneQuestRow
        {
            public string Zone;
            public string QuestKey;       // counter stamp; empty = planned-only row
            public string CompletedKey;   // cooldown stamp
            public string Title;
            public string Category;       // kill | collect | story | boss | event
            public string Wave;           // plan key (B1, A3, ...) for grouping/sorting
            public string NpcName;
            public uint NpcWcid;
            public string Objective;
            public string Targets;        // '~'-separated display list
            public int Count;
            public int RepeatHours;
            public string Reward;
            public string Stage;          // planned | testing | live
            public int SortOrder;
            // resolved at load:
            public string LandblockHex = "";   // NPC's landblock, "F659"
            public string Coords = "";         // NPC map coords, "30.3S, 94.9E"
            public bool Wired = true;          // stamp exists (if keyed) AND npc placed (if wcid set)
        }

        private static List<ZoneQuestRow> _questRows;   // guarded by _lock; null = load on next request

        /// <summary>Registry rows for one zone, sort_order then wave. Loads (and bootstraps the table) lazily.</summary>
        public static List<ZoneQuestRow> GetZoneQuests(string zoneName)
        {
            List<ZoneQuestRow> rows;
            lock (_lock)
            {
                if (_questRows == null)
                    _questRows = LoadQuestRegistry();
                rows = _questRows;
            }
            var area = GetArea(zoneName);
            var name = area?.Name ?? zoneName;
            return rows.Where(q => string.Equals(q.Zone, name, StringComparison.OrdinalIgnoreCase))
                       .OrderBy(q => q.SortOrder)
                       .ThenBy(q => q.Wave, StringComparer.OrdinalIgnoreCase)
                       .ToList();
        }

        private static List<ZoneQuestRow> LoadQuestRegistry()
        {
            var result = new List<ZoneQuestRow>();
            try
            {
                using var ctx = new ACE.Database.Models.World.WorldDbContext();
                var conn = ctx.Database.GetDbConnection();
                if (conn.State != System.Data.ConnectionState.Open)
                    ctx.Database.OpenConnection();

                using (var create = conn.CreateCommand())
                {
                    create.CommandText = @"CREATE TABLE IF NOT EXISTS `zonecontrol_quest` (
                        `id`            INT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
                        `zone`          VARCHAR(64)  NOT NULL,
                        `quest_key`     VARCHAR(64)  NULL,
                        `completed_key` VARCHAR(64)  NULL,
                        `title`         VARCHAR(64)  NOT NULL,
                        `category`      VARCHAR(16)  NOT NULL,
                        `wave`          VARCHAR(16)  NULL,
                        `npc_name`      VARCHAR(64)  NULL,
                        `npc_wcid`      INT UNSIGNED NULL,
                        `objective`     VARCHAR(255) NOT NULL,
                        `targets`       VARCHAR(255) NULL,
                        `count`         INT          NULL,
                        `repeat_hours`  INT          NULL,
                        `reward`        VARCHAR(128) NULL,
                        `stage`         VARCHAR(16)  NOT NULL DEFAULT 'planned',
                        `sort_order`    INT          NOT NULL DEFAULT 0,
                        `notes`         VARCHAR(255) NULL,
                        KEY `idx_zone` (`zone`)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;";
                    create.ExecuteNonQuery();
                }

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT `zone`, `quest_key`, `completed_key`, `title`, `category`, `wave`, " +
                                      "`npc_name`, `npc_wcid`, `objective`, `targets`, `count`, `repeat_hours`, " +
                                      "`reward`, `stage`, `sort_order` FROM `zonecontrol_quest`";
                    using var rdr = cmd.ExecuteReader();
                    while (rdr.Read())
                    {
                        result.Add(new ZoneQuestRow
                        {
                            Zone         = rdr.IsDBNull(0)  ? "" : rdr.GetString(0),
                            QuestKey     = rdr.IsDBNull(1)  ? "" : rdr.GetString(1),
                            CompletedKey = rdr.IsDBNull(2)  ? "" : rdr.GetString(2),
                            Title        = rdr.IsDBNull(3)  ? "" : rdr.GetString(3),
                            Category     = rdr.IsDBNull(4)  ? "" : rdr.GetString(4),
                            Wave         = rdr.IsDBNull(5)  ? "" : rdr.GetString(5),
                            NpcName      = rdr.IsDBNull(6)  ? "" : rdr.GetString(6),
                            NpcWcid      = rdr.IsDBNull(7)  ? 0u : Convert.ToUInt32(rdr.GetValue(7)),
                            Objective    = rdr.IsDBNull(8)  ? "" : rdr.GetString(8),
                            Targets      = rdr.IsDBNull(9)  ? "" : rdr.GetString(9),
                            Count        = rdr.IsDBNull(10) ? 0  : Convert.ToInt32(rdr.GetValue(10)),
                            RepeatHours  = rdr.IsDBNull(11) ? 0  : Convert.ToInt32(rdr.GetValue(11)),
                            Reward       = rdr.IsDBNull(12) ? "" : rdr.GetString(12),
                            Stage        = rdr.IsDBNull(13) ? "planned" : rdr.GetString(13),
                            SortOrder    = rdr.IsDBNull(14) ? 0  : Convert.ToInt32(rdr.GetValue(14)),
                        });
                    }
                }

                // Resolve NPC placement (coords + landblock) once per distinct wcid; prefer the base(NULL)
                // row, else the lowest variation — coordinates are identical across mirrored rows.
                var placements = new Dictionary<uint, (string lb, string co)>();
                foreach (var wcid in result.Where(r => r.NpcWcid != 0).Select(r => r.NpcWcid).Distinct())
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT `obj_Cell_Id`, `origin_X`, `origin_Y`, `origin_Z` FROM `landblock_instance` " +
                                      "WHERE `weenie_Class_Id` = @w ORDER BY (`variation_Id` IS NULL) DESC, `variation_Id` LIMIT 1";
                    var p = cmd.CreateParameter();
                    p.ParameterName = "@w";
                    p.Value = wcid;
                    cmd.Parameters.Add(p);
                    using var rdr = cmd.ExecuteReader();
                    if (rdr.Read())
                    {
                        var cell = Convert.ToUInt32(rdr.GetValue(0));
                        var pos = new ACE.Entity.Position(cell,
                            Convert.ToSingle(rdr.GetValue(1)), Convert.ToSingle(rdr.GetValue(2)), Convert.ToSingle(rdr.GetValue(3)),
                            0f, 0f, 0f, 1f);
                        var co = ACE.Server.Entity.PositionExtensions.GetMapCoordStr(pos) ?? "";
                        placements[wcid] = (((ushort)(cell >> 16)).ToString("X4"), co);
                    }
                }

                foreach (var q in result)
                {
                    var stampOk = string.IsNullOrEmpty(q.QuestKey) || DatabaseManager.World.GetCachedQuest(q.QuestKey) != null;
                    var npcOk = q.NpcWcid == 0 || placements.ContainsKey(q.NpcWcid);
                    if (q.NpcWcid != 0 && placements.TryGetValue(q.NpcWcid, out var pl))
                    {
                        q.LandblockHex = pl.lb;
                        q.Coords = pl.co;
                    }
                    // planned rows aren't expected to be wired yet — only flag testing/live rows
                    q.Wired = string.Equals(q.Stage, "planned", StringComparison.OrdinalIgnoreCase) || (stampOk && npcOk);
                }
            }
            catch (Exception ex)
            {
                log.Error($"[ZONECONTROL] LoadQuestRegistry failed: {ex.Message}");
            }
            return result;
        }

        #endregion

        #region mob enumeration

        private const int MaxGeneratorDepth = 6;

        /// <summary>Distinct Creature WCIDs reachable (through any number of nested generator layers) on the
        /// given landblocks at a specific variation, sorted by name. A live landblock at variation N loads
        /// strictly VariationId==N; placed WCIDs are frequently GENERATOR weenies whose real spawns live in
        /// nested PropertiesGenerator, so we walk that tree (depth-capped, cycle-safe) to actual Creature weenies.</summary>
        private static List<(uint Wcid, string Name, bool IsMonster)> GetLandblockMobs(IEnumerable<ushort> landblocks, int variation)
        {
            var seen = new Dictionary<uint, (string Name, bool IsMonster, string Type)>();
            var visited = new HashSet<uint>();
            foreach (var lb in landblocks)
            {
                var instances = DatabaseManager.World.GetCachedInstancesByLandblock(lb, variation);
                foreach (var inst in instances)
                    ExpandGeneratorTree(inst.WeenieClassId, seen, visited, 0);
            }

            return seen.Select(kv => (kv.Key, kv.Value.Name, kv.Value.IsMonster))
                .OrderBy(kv => kv.Item2, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void ExpandGeneratorTree(uint wcid, Dictionary<uint, (string Name, bool IsMonster, string Type)> seen, HashSet<uint> visited, int depth)
        {
            if (depth > MaxGeneratorDepth || !visited.Add(wcid))
                return;

            var weenie = DatabaseManager.World.GetCachedWeenie(wcid);
            if (weenie == null)
                return;

            if (weenie.WeenieType == WeenieType.Creature)
            {
                if (!seen.ContainsKey(wcid))
                    seen[wcid] = (weenie.GetName() ?? ("wcid " + wcid), IsMonsterWeenie(weenie), GetCreatureTypeName(weenie));
                // no return: creature-generators (Kingpin-style boss anchors) host their trash ring
                // in their own generator profiles - walk them too or ring mobs never list
            }

            if (weenie.PropertiesGenerator != null)
                foreach (var g in weenie.PropertiesGenerator)
                    ExpandGeneratorTree(g.WeenieClassId, seen, visited, depth + 1);
        }

        /// <summary>The weenie's CreatureType enum name ("" when unset/invalid) — the survey's "Types" column.</summary>
        private static string GetCreatureTypeName(Weenie weenie)
        {
            if (weenie.PropertiesInt == null || !weenie.PropertiesInt.TryGetValue(PropertyInt.CreatureType, out var ct) || ct == 0)
                return "";
            var typed = (CreatureType)ct;
            return Enum.IsDefined(typeof(CreatureType), typed) ? typed.ToString() : "";
        }

        // ── Per-landblock survey (Territory tab) ──
        // DB-backed (landblock_instance rows + weenie cache via the same generator-tree walk as the Monsters
        // tab), so UNLOADED landblocks survey fine. Human-paced admin path — never called from combat.

        public sealed class SurveyCreatureRow
        {
            public uint Wcid;
            public string Name;
            public string Type;
            public bool IsMonster;
        }

        public sealed class SurveyPlacedRow
        {
            public uint Wcid;
            public string Name;
            public int Count;
        }

        public sealed class SurveyRow
        {
            public ushort Landblock;
            public int Generators;                       // placed instances carrying a generator table
            public List<SurveyCreatureRow> Creatures;    // distinct creatures reachable on this landblock
            public List<SurveyPlacedRow> PlacedGenerators; // the generator instances, grouped by wcid
            public string Terrain;                       // EFFECTIVE terrain shown on the map (override ?? DAT), "" if unknown
            public string TerrainBase;                   // raw DAT-derived terrain (what "Auto/clear" reverts to), "" if unknown
        }

        /// <summary>The terrain tags the survey/plugin understand — the nine <see cref="ClassifyLandblockTerrain"/>
        /// buckets. Used to validate manual terrain overrides.</summary>
        public static readonly string[] TerrainTags =
            { "water", "beach", "obsidian", "snow", "ice", "swamp", "grass", "dirt", "rock" };

        /// <summary>Dominant terrain category of a landblock, read LIVE from the cell DAT (the same terrain the
        /// physics engine loads). Classifies the 81 terrain vertices via <see cref="LandDefs.TerrainType"/> into
        /// nine buckets — water 0x10-0x14, beach/sand 0x0A-0x0C, obsidian 0x06, snow 0x0F, ice 0x02, swamp 0x04,
        /// grass {0x01,0x03,0x09}, dirt {0x05,0x07,0x08}, else rock {0x00,0x0D,0x0E} — and returns the dominant.
        /// (Previously everything non-water/beach/obsidian collapsed to one "land" tag, so normal grassy/rocky
        /// zones rendered a single flat green; the finer buckets let the map actually differentiate blocks.)
        /// "" when the block isn't in the dat. Cached by DatManager, so repeated survey reads are cheap.</summary>
        public static string ClassifyLandblockTerrain(ushort landblock)
        {
            CellLandblock cl;
            try { cl = DatManager.CellDat.ReadFromDat<CellLandblock>(((uint)landblock << 16) | 0xFFFF); }
            catch { return ""; }
            if (cl?.Terrain == null || cl.Terrain.Count == 0) return "";

            int water = 0, beach = 0, obsidian = 0, snow = 0, ice = 0, swamp = 0, grass = 0, dirt = 0, rock = 0;
            foreach (var raw in cl.Terrain)
            {
                var tt = (raw >> 2) & 0x1F;   // TerrainType lives in bits 2-6 (same decode as LandblockStruct)
                switch (tt)
                {
                    case 0x10: case 0x11: case 0x12: case 0x13: case 0x14: water++; break;    // running/standing/sea water
                    case 0x0A: case 0x0B: case 0x0C: beach++; break;                          // sand: yellow/grey/rock-strewn
                    case 0x06: obsidian++; break;                                             // obsidian plain (volcanic)
                    case 0x0F: snow++; break;                                                 // snow
                    case 0x02: ice++; break;                                                  // ice
                    case 0x04: swamp++; break;                                                // marsh / sparse swamp
                    case 0x01: case 0x03: case 0x09: grass++; break;                          // grassland / lush / patchy grass
                    case 0x05: case 0x07: case 0x08: dirt++; break;                           // mud-rich / packed / patchy dirt
                    default: rock++; break;                                                   // barren/sedimentary/semi-barren rock (0,D,E)
                }
            }

            // Dominant category wins; ties resolve toward the more "notable" terrain (listed first) so a block
            // that is, say, half grass / half water reads as water rather than washing back into a green sea.
            var buckets = new (string Tag, int Count)[]
            {
                ("water", water), ("obsidian", obsidian), ("swamp", swamp), ("ice", ice), ("snow", snow),
                ("beach", beach), ("rock", rock), ("dirt", dirt), ("grass", grass),
            };
            var bestTag = ""; var bestN = 0;
            foreach (var b in buckets)
                if (b.Count > bestN) { bestN = b.Count; bestTag = b.Tag; }
            return bestN == 0 ? "" : bestTag;
        }

        /// <summary>Per-landblock content survey of a zone at its variation. Null when the zone doesn't exist.
        /// One row per member landblock (ordered), each with distinct reachable creatures (name/type/monster)
        /// and the placed generator instances grouped by wcid.</summary>
        public static List<SurveyRow> SurveyArea(string name)
        {
            EnsureInitialized();
            List<ushort> lbs;
            int variation;
            Dictionary<ushort, string> terrainOverrides;
            lock (_lock)
            {
                var area = FindArea(name);
                if (area == null)
                    return null;
                lbs = area.Landblocks.OrderBy(x => x).ToList();
                variation = area.Variation;
                // Snapshot the overrides so the (lock-free) survey loop below reads a stable copy.
                terrainOverrides = area.TerrainOverrides != null
                    ? new Dictionary<ushort, string>(area.TerrainOverrides)
                    : new Dictionary<ushort, string>();
            }

            var rows = new List<SurveyRow>(lbs.Count);
            foreach (var lb in lbs)
            {
                var seen = new Dictionary<uint, (string Name, bool IsMonster, string Type)>();
                var visited = new HashSet<uint>();
                var placed = new Dictionary<uint, SurveyPlacedRow>();
                var gens = 0;

                var instances = DatabaseManager.World.GetCachedInstancesByLandblock(lb, variation);
                foreach (var inst in instances)
                {
                    ExpandGeneratorTree(inst.WeenieClassId, seen, visited, 0);

                    var weenie = DatabaseManager.World.GetCachedWeenie(inst.WeenieClassId);
                    if (weenie?.PropertiesGenerator is { Count: > 0 })
                    {
                        gens++;
                        if (placed.TryGetValue(inst.WeenieClassId, out var row))
                            row.Count++;
                        else
                            placed[inst.WeenieClassId] = new SurveyPlacedRow
                            {
                                Wcid = inst.WeenieClassId,
                                Name = weenie.GetName() ?? ("wcid " + inst.WeenieClassId),
                                Count = 1,
                            };
                    }
                }

                var baseTerrain = ClassifyLandblockTerrain(lb);
                rows.Add(new SurveyRow
                {
                    Landblock = lb,
                    Generators = gens,
                    Creatures = seen
                        .Select(kv => new SurveyCreatureRow { Wcid = kv.Key, Name = kv.Value.Name, Type = kv.Value.Type, IsMonster = kv.Value.IsMonster })
                        .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                    PlacedGenerators = placed.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                    // TerrainBase = the raw DAT terrain (what clearing an override reverts to); Terrain = the
                    // effective value shown on the map (a manual override wins). Both are display-only.
                    TerrainBase = baseTerrain,
                    Terrain = terrainOverrides.TryGetValue(lb, out var ov) && !string.IsNullOrEmpty(ov)
                        ? ov
                        : baseTerrain,
                });
            }

            return rows;
        }

        /// <summary>Distinct placed generator wcids (+ placement counts) across a zone's landblocks at
        /// the zone's variation — the plugin Generator Settings discovery list ([[ZCL]], genlist).
        /// Lean sibling of <see cref="SurveyArea"/>: no creature-tree expansion. Null = no such zone.</summary>
        public static List<SurveyPlacedRow> GetPlacedGenerators(string name)
        {
            EnsureInitialized();
            List<ushort> lbs;
            int variation;
            lock (_lock)
            {
                var area = FindArea(name);
                if (area == null)
                    return null;
                lbs = area.Landblocks.OrderBy(x => x).ToList();
                variation = area.Variation;
            }

            var placed = new Dictionary<uint, SurveyPlacedRow>();
            foreach (var lb in lbs)
                AccumulatePlacedGenerators(lb, variation, placed);
            return placed.Values.OrderBy(p => p.Wcid).ToList();
        }

        /// <summary>Same scan for one landblock — genlist's fallback when the player is outside any zone.</summary>
        public static List<SurveyPlacedRow> GetPlacedGeneratorsForLandblock(ushort landblock, int variation)
        {
            var placed = new Dictionary<uint, SurveyPlacedRow>();
            AccumulatePlacedGenerators(landblock, variation, placed);
            return placed.Values.OrderBy(p => p.Wcid).ToList();
        }

        private static void AccumulatePlacedGenerators(ushort lb, int variation, Dictionary<uint, SurveyPlacedRow> placed)
        {
            var instances = DatabaseManager.World.GetCachedInstancesByLandblock(lb, variation);
            foreach (var inst in instances)
            {
                var weenie = DatabaseManager.World.GetCachedWeenie(inst.WeenieClassId);
                if (!(weenie?.PropertiesGenerator is { Count: > 0 }))
                    continue;
                if (placed.TryGetValue(inst.WeenieClassId, out var row))
                    row.Count++;
                else
                    placed[inst.WeenieClassId] = new SurveyPlacedRow
                    {
                        Wcid = inst.WeenieClassId,
                        Name = weenie.GetName() ?? ("wcid " + inst.WeenieClassId),
                        Count = 1,
                    };
            }
        }

        /// <summary>Mirrors Creature.IsMonster (Attackable || TargetingTactic != None) at the weenie level.</summary>
        private static bool IsMonsterWeenie(Weenie weenie)
        {
            var attackable = weenie.PropertiesBool != null && weenie.PropertiesBool.TryGetValue(PropertyBool.Attackable, out var a) ? a : true;
            if (attackable)
                return true;
            var tactic = weenie.PropertiesInt != null && weenie.PropertiesInt.TryGetValue(PropertyInt.TargetingTactic, out var t) ? t : 0;
            return tactic != 0;
        }

        #endregion
    }
}
