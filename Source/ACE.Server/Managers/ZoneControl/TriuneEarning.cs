using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

using log4net;
using Newtonsoft.Json;

using ACE.Common;
using ACE.Database;
using ACE.Database.Models.Shard;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>One tier's Triune pace (owner 2026-11-01): a player killing FloorKph around the clock reaches the tier's Points in
    /// SlowWeeks; CeilingKph around the clock reaches it in FastWeeks; kills past the ceiling in a week earn nothing - except
    /// the T15+ attack skills, which keep the ceiling band's pace there (owner 2026-12-03, unless 'skillstop on').</summary>
    public class TriuneTierRow
    {
        public int Tier { get; set; }
        public double FloorKph { get; set; } = 200;
        public double CeilingKph { get; set; } = 400;
        public double SlowWeeks { get; set; } = 6;
        public double FastWeeks { get; set; } = 4;
        /// <summary>How far each of Creature / Item / Life climbs in this tier (= the rolls each school gets here; the next tier's
        /// gates ask this much more). Also each attack school gem's room at T15+: base + the summed Points of T15..this tier.</summary>
        public int Points { get; set; } = 500;
        /// <summary>School gems (owner 2026-11-01): weeks for one school to gain Points at floor pace / at ceiling pace.</summary>
        public double GemSlowWeeks { get; set; } = 4;
        public double GemFastWeeks { get; set; } = 2.5;
        /// <summary>The kill roll (owner 2026-11-28, AugRoll): 1 in this many own-tier kills adds +1 to one of the eight augs.
        /// T11-T14: every kill, instead of the weekly-band pool. T15+ (step 2, same night): the FIRST weekly band's odds (the
        /// first FloorKph x 168 kills of the week), instead of the Creature / Item / Life rewards and the attack-school gains.
        /// 0 = off (the old system as before).</summary>
        public double RollOdds { get; set; }
        /// <summary>T15+ kill roll: the SECOND weekly band's odds (the next (CeilingKph - FloorKph) x 168 kills); kills past the
        /// ceiling roll these odds for the attack skills only (owner 2026-12-03, AugRoll.SkillOnlyOddsFor; 'skillstop on' or
        /// 'rollattack 0' = nothing there). 0 = no rolls in band 2 or past it. Always 0 on T11-T14 (no bands there).</summary>
        public double RollOdds2 { get; set; }
        /// <summary>
        /// Creature / Item / Life on their own weekly pace (owner 2026-12-04: "change the rate at which creature item and life
        /// augs are awarded on T16 ... School aug rates should not be touched"; '/zonecontrol triune cilpace'). On a T15+ kill-roll
        /// tier they then earn the weekly band rewards (SlowWeeks / FastWeeks, as on a band tier) and the roll grows the attack
        /// skills only: a hit that picks Creature, Item or Life adds nothing (AugRoll.PickSkillOnly), so each attack skill keeps
        /// exactly the chance it had. No effect without the kill roll (a band tier paces them with SlowWeeks / FastWeeks already)
        /// or on T11-T14. Off by default (and in a store saved before it).
        /// </summary>
        public bool CilBands { get; set; }
    }

    /// <summary>
    /// Hunting rewards (owner 2026-11-01 as Triune earning; since 2026-11-22 augmentations straight onto the character, T11-T25).
    /// The store keeps its old name (zc_triune_earning) and the class its old one, so the stored config and every caller still
    /// line up. Rules:
    ///   - a T11+ Zone Control kill that pays XP or lum, credited to the TOP DAMAGER (a pet's kill counts for its owner);
    ///   - only at the player's OWN tier (the tier they are in) - one tier below earns nothing, no dip;
    ///   - per tier, two weekly bands: the first FloorKph x 168 kills pay Points / SlowWeeks between them, the next
    ///     (CeilingKph - FloorKph) x 168 kills pay Points / FastWeeks - Points / SlowWeeks, kills past that pay nothing - except
    ///     the T15+ attack skills, which keep the second band's pace there (owner 2026-12-03, SkillChance; 'skillstop on' =
    ///     they stop too);
    ///   - the week turns at a fixed local time (default Friday 12:00 US Eastern), checked lazily on the next kill;
    ///   - a whole reward (3 x that value, carried as a fraction in PropertyFloat.AugDripFraction) rolls ONE of Creature / Item /
    ///     Life among those with rolls left this tier (Points rolls each) and adds +1 straight onto its LumAug count - unless
    ///     that count is already at the tier's end, when the roll is lost (and still used up);
    ///   - T11-T14 earn with DripEnabled, T15-T25 with Enabled;
    ///   - T11-T14 (owner 2026-11-25) are the aug POOL instead (AugPool): each kill's value grows Creature, Item, Life and the
    ///     attack schools together, priced like the luminance NPC, schools at half - no rolls there;
    ///   - T15+ attack schools (owner 2026-11-25) gain +1 straight onto the aug at the gem pace (SchoolGems.AutoGain);
    ///   - the attack schools are War / Void / Melee / Missile and, since 2026-12-14, Summon: the same pool share, kill-roll
    ///     share, T15+ gains and gems;
    ///   - GemsAsLoot (owner 2026-12-04, '/zonecontrol triune gemloot on'): every gain above - the rewards, the kill roll, the
    ///     pool and the attack-school gains - drops as an earned gem in the top damager's corpse instead of the +1 (AugGems);
    ///   - a T15+ kill-roll tier with CilBands (owner 2026-12-04, '/zonecontrol triune cilpace'): Creature / Item / Life earn the
    ///     weekly band rewards above on their own pace, and the roll grows the attack skills only (their chance unchanged).
    /// Settings live in the shard config store (zc_triune_earning, JSON) and are edited with /zonecontrol triune. Off by default.
    /// The victim's thread reads the kill; the player's own thread reads and writes everything about the player.
    /// </summary>
    public static class TriuneEarning
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The first Triune tier (T15). Rows below it, from <see cref="DripMinTier"/>, are the T11-T14 aug drip.</summary>
        public const int MinTier = 15;
        public const int MaxTier = ZoneRare.MaxTier;
        /// <summary>T11-T14 aug drip (owner 2026-11-08): the same weekly bands, each point +1 Creature / Item / Life.</summary>
        public const int DripMinTier = 11;
        public const int DripMaxTier = MinTier - 1;
        /// <summary>The first row in the store (the drip's T11).</summary>
        public const int FirstTier = DripMinTier;

        public static bool IsDripTier(int tier) => tier >= DripMinTier && tier <= DripMaxTier;
        public const double HoursPerWeek = 168;
        private const string StoreKey = "zc_triune_earning";

        public class Config
        {
            public bool Enabled { get; set; }
            /// <summary>0 = Sunday ... 6 = Saturday (System.DayOfWeek).</summary>
            public int ResetDay { get; set; } = (int)DayOfWeek.Friday;
            public int ResetHour { get; set; } = 12;
            /// <summary>A system time zone id (Windows ids work on Windows and, with ICU, on Linux). Bad id = UTC.</summary>
            public string ResetTimeZone { get; set; } = "Eastern Standard Time";
            /// <summary>School gem drops (SchoolGems.cs) - their own switch; they share the weekly kill count with Triune.</summary>
            public bool GemsEnabled { get; set; }
            /// <summary>The bought (luminance) school aug a player needs before that school's gems drop or work.</summary>
            public int GemBaseCap { get; set; } = 4000;
            /// <summary>T11-T14 hunting rewards (owner 2026-11-08) - their own switch; T15-T25 use Enabled.</summary>
            public bool DripEnabled { get; set; }
            /// <summary>The aug ladder at T11 entry (owner 2026-10-02): Creature 4,000; Item, Life and the attack school 2,000.
            /// Each tier's Points sit on top: T11 ends at 4,500 / 2,500, T15 at 6,500 / 4,500, T25 at 11,500 / 9,500.</summary>
            public int DripBaseCreature { get; set; } = 4000;
            public int DripBaseItem { get; set; } = 2000;
            public List<TriuneTierRow> Tiers { get; set; } = new();
            /// <summary>'/zonecontrol triune move off': nobody is moved at login (a character still holding the old counters
            /// keeps them, counted in power, and earns nothing until moved).</summary>
            public bool MoveOff { get; set; }
            /// <summary>Hunting augs as gems ('gemloot', owner 2026-12-04): false (default) = every hunting gain adds +1 straight
            /// onto the aug; true = each one - a Creature / Item / Life reward, a kill-roll hit, a T11-T14 pool gain, a T15+
            /// attack-skill gain - drops as an earned gem of that aug in the top damager's corpse instead, at the same pace (AugGems).
            /// Until 2026-12-04 it switched only the T15+ attack-skill gains to corpse gems.</summary>
            public bool GemsAsLoot { get; set; }
            /// <summary>T11-T14 kill roll (AugRoll): the share of hits that go to the attack skills (War / Void / Melee / Missile /
            /// Summon, evenly); the rest go to Creature / Item / Life. 0.8 = 80% (owner 2026-11-28).</summary>
            public double RollAttackShare { get; set; } = 0.8;
            /// <summary>T11-T14 kill roll safety cap: own-tier kills that roll per character per clock hour (0 = no cap).</summary>
            public int RollMaxPerHour { get; set; } = 1000;
            /// <summary>T15+ attack skills past both weekly bands (owner 2026-12-03: "remove the stop on schools only, not the
            /// slowdown, just the hard stop"): false (default) = they keep the second band's pace for the rest of the week;
            /// true ('/zonecontrol triune skillstop on') = they stop with Creature / Item / Life until the week turns, the rule
            /// before. Creature / Item / Life always stop there.</summary>
            public bool SkillsStopWeekly { get; set; }
        }

        // limits for every number a command or a hand-edited store can set (review 2026-11-01: finite and bounded, never NaN /
        // Infinity / 1e308): kills an hour, weeks, points per tier, the bought school base
        public const double MinKph = 0.01, MaxKph = 100_000, MinWeeks = 0.1, MaxWeeks = 520;
        public const int MaxPoints = 100_000, MaxGemBaseCap = 1_000_000;

        private static readonly object _lock = new();
        // volatile: read outside the lock (Current's fast path, LoadFailed), written under it
        private static volatile Config _current;
        /// <summary>True while the stored JSON could not be read: the running settings stay, and no edit may save over the store.</summary>
        private static volatile bool _loadFailed;
        // bumped by every settings change (an edit, a reload): a player's next hunting update after one sends every number,
        // so a plugin never keeps the old bands. Per player: the revision their client last got in full.
        private static int _settingsRev;
        private static readonly ConditionalWeakTable<Player, StrongBox<int>> SentRev = new();
        // per player: the own tier's "Creature, Item and Life are full" as their client last got it in full - a kill that fills
        // the tier must send the zero skill rates at once, not on the next full push
        private static readonly ConditionalWeakTable<Player, StrongBox<bool>> SentTierDone = new();
        // per player: "an attack skill can still grow here" as their client last got it in full - a skill reaching its ceiling
        // (or bought up to the floor) must send the skill pace at once, not on the next full push
        private static readonly ConditionalWeakTable<Player, StrongBox<bool>> SentSkillsGrow = new();
        // per player: "the T15+ kill roll still rolls past both weekly bands" (AugRoll.RollsPastBands) as their client last got it
        // in full - the last attack skill reaching the tier's end must send the zero past-the-bands odds at once
        private static readonly ConditionalWeakTable<Player, StrongBox<bool>> SentRollsPastBands = new();
        // per player: "the roll adds nothing here" on a tier with Creature / Item / Life on a weekly pace of their own (every
        // attack skill at the tier's end) as their client last got it in full - its odds must leave the card at once
        private static readonly ConditionalWeakTable<Player, StrongBox<bool>> SentRollIdle = new();
        // per player: the own tier their client last got in full - the first push after moving up (a kill, a settings edit,
        // a login) sends the whole new tier, not only the kill count
        private static readonly ConditionalWeakTable<Player, StrongBox<int>> SentOwnTier = new();
        /// <summary>The stored settings could not be read (defaults or the last good copy are running).</summary>
        public static bool LoadFailed => _loadFailed;
        /// <summary>When a failed FIRST load is next retried on its own (a brief DB error must not leave earning off until a reload).</summary>
        private static DateTime _retryLoadAt;
        /// <summary>The failure was the first load (the defaults are running) - only then is the store re-read on its own.</summary>
        private static bool _firstLoadFailed;

        /// <summary>The resolved reset time zone, swapped as ONE reference so a reader never pairs a new zone with an old id.</summary>
        private sealed class ZoneCache { public string Id; public TimeZoneInfo Zone; }
        private static ZoneCache _zone;

        // ---- store ------------------------------------------------------------------------------------------------------

        /// <summary>The live config (loaded on first use). Never mutate it - edits go through Mutate.</summary>
        public static Config Current
        {
            get
            {
                var c = _current;
                if (c != null && !(_loadFailed && _firstLoadFailed && DateTime.UtcNow >= _retryLoadAt))
                    return c;
                lock (_lock)
                {
                    if (_current == null || (_loadFailed && _firstLoadFailed && DateTime.UtcNow >= _retryLoadAt))
                    {
                        // a retry that reads again is a settings change like an edit: the revision moves, so clients get every number
                        try { _current = Load(); _loadFailed = false; _firstLoadFailed = false; Interlocked.Increment(ref _settingsRev); }
                        catch (Exception ex)
                        {
                            // the defaults run (earning OFF) but are never saved over the store; retried once a minute
                            if (_current == null)
                                log.Error($"[TriuneEarning] load failed - defaults used (earning OFF), edits refused until the store reads again: {ex}");
                            _current ??= Normalize(new Config());
                            _loadFailed = true;
                            _firstLoadFailed = true;
                            _retryLoadAt = DateTime.UtcNow.AddMinutes(1);
                        }
                    }
                    return _current;
                }
            }
        }

        public static Config Defaults() => Normalize(new Config());

        /// <summary>Every tier T11..T25 present once, in order, with sane numbers.</summary>
        public static Config Normalize(Config cfg)
        {
            cfg ??= new Config();
            var rows = (cfg.Tiers ?? new List<TriuneTierRow>()).Where(r => r != null && r.Tier >= FirstTier && r.Tier <= MaxTier)
                .GroupBy(r => r.Tier).ToDictionary(g => g.Key, g => g.First());
            cfg.Tiers = new List<TriuneTierRow>();
            for (var t = FirstTier; t <= MaxTier; t++)
            {
                var d = DefaultRow(t);
                var r = rows.TryGetValue(t, out var have) ? have : d;
                r.Tier = t;
                r.FloorKph = InRange(r.FloorKph, MinKph, MaxKph, d.FloorKph);
                r.CeilingKph = InRange(r.CeilingKph, MinKph, MaxKph, Math.Min(MaxKph, r.FloorKph * 2));
                if (!(r.CeilingKph > r.FloorKph)) r.CeilingKph = Math.Min(MaxKph, r.FloorKph * 2);
                if (!(r.CeilingKph > r.FloorKph)) r.FloorKph = r.CeilingKph / 2;   // a floor at the top kph: the ceiling has no room above it
                r.SlowWeeks = InRange(r.SlowWeeks, MinWeeks, MaxWeeks, d.SlowWeeks);
                r.FastWeeks = InRange(r.FastWeeks, MinWeeks, MaxWeeks, Math.Min(d.FastWeeks, r.SlowWeeks));
                if (r.FastWeeks > r.SlowWeeks) r.FastWeeks = Math.Min(d.FastWeeks, r.SlowWeeks);
                r.Points = Math.Clamp(r.Points, 0, MaxPoints);
                r.GemSlowWeeks = InRange(r.GemSlowWeeks, MinWeeks, MaxWeeks, d.GemSlowWeeks);
                r.GemFastWeeks = InRange(r.GemFastWeeks, MinWeeks, MaxWeeks, Math.Min(d.GemFastWeeks, r.GemSlowWeeks));
                if (r.GemFastWeeks > r.GemSlowWeeks) r.GemFastWeeks = Math.Min(d.GemFastWeeks, r.GemSlowWeeks);
                // the kill roll: 0 = off, else 1 .. MaxOdds, on every tier; the band-2 odds are T15+ only (T11-T14 have no bands)
                r.RollOdds = AugRoll.CleanOdds(r.RollOdds);
                r.RollOdds2 = IsDripTier(t) ? 0 : AugRoll.CleanOdds(r.RollOdds2);
                cfg.Tiers.Add(r);
            }
            cfg.ResetDay = ((cfg.ResetDay % 7) + 7) % 7;
            cfg.ResetHour = Math.Clamp(cfg.ResetHour, 0, 23);
            if (string.IsNullOrWhiteSpace(cfg.ResetTimeZone)) cfg.ResetTimeZone = "UTC";
            cfg.GemBaseCap = Math.Clamp(cfg.GemBaseCap, 0, MaxGemBaseCap);
            cfg.DripBaseCreature = Math.Clamp(cfg.DripBaseCreature, 0, MaxGemBaseCap);
            cfg.DripBaseItem = Math.Clamp(cfg.DripBaseItem, 0, MaxGemBaseCap);
            cfg.RollAttackShare = InRange(cfg.RollAttackShare, 0, 1, 0.8) + 0.0;   // + 0.0: a stored -0 reads as 0 (never "-0%")
            cfg.RollMaxPerHour = Math.Clamp(cfg.RollMaxPerHour, 0, AugRoll.MaxPerHourLimit);
            return cfg;
        }

        /// <summary>
        /// A tier's default row. T15+ = the Triune pace (6 / 4 weeks, gems 4 / 2.5). T11-T14 = the aug pool pace (owner pick
        /// 2026-11-24, 1.5T of value a day): the 11-08 drip weeks scaled by the four schools' half-price share and by 2.2 / 1.5;
        /// fast = slow / 1.5. The gem weeks are not used there (the pool grows the schools).
        /// </summary>
        public static TriuneTierRow DefaultRow(int tier)
        {
            var (slow, fast) = tier switch
            {
                11 => (5.85, 3.90),
                12 => (9.03, 6.03),
                13 => (19.70, 13.14),
                14 => (28.98, 19.32),
                _ => (6.0, 4.0),
            };
            var drip = IsDripTier(tier);
            return new TriuneTierRow
            {
                Tier = tier,
                SlowWeeks = slow,
                FastWeeks = fast,
                GemSlowWeeks = drip ? slow : 4,
                GemFastWeeks = drip ? fast : 2.5,
            };
        }

        /// <summary>A finite value inside [min, max]; anything else (NaN, Infinity, out of range) becomes <paramref name="fallback"/>.</summary>
        public static double InRange(double v, double min, double max, double fallback) => double.IsFinite(v) && v >= min && v <= max ? v : fallback;

        private static Config Load()
        {
            string json = null;
            if (DatabaseManager.ShardConfig.StringExists(StoreKey))
                json = DatabaseManager.ShardConfig.GetString(StoreKey)?.Value;
            return string.IsNullOrWhiteSpace(json) ? Defaults() : Normalize(JsonConvert.DeserializeObject<Config>(json));
        }

        private static void SaveStore(Config cfg)
        {
            var jsonOut = JsonConvert.SerializeObject(cfg);
            if (DatabaseManager.ShardConfig.StringExists(StoreKey))
                DatabaseManager.ShardConfig.SaveString(new ConfigPropertiesString { Key = StoreKey, Value = jsonOut, Description = "Triune earning per tier (JSON)" });
            else
                DatabaseManager.ShardConfig.AddString(StoreKey, jsonOut, "Triune earning per tier (JSON)");
        }

        /// <summary>Edit a clone, save it, publish it. Returns the new config.</summary>
        public static Config Mutate(Action<Config> edit)
        {
            Config saved;
            lock (_lock)
            {
                _ = Current;
                if (_loadFailed)
                    throw new InvalidOperationException("the stored Triune settings could not be read - fix them, then /zonecontrol triune reload (nothing was saved)");
                var clone = Normalize(JsonConvert.DeserializeObject<Config>(JsonConvert.SerializeObject(Current)));
                edit(clone);
                clone = Normalize(clone);
                SaveStore(clone);
                _current = clone;
                Interlocked.Increment(ref _settingsRev);
                saved = clone;
            }
            PushAllOnline();
            return saved;
        }

        /// <summary>
        /// A settings edit or reload: every online T11+ client gets the new numbers now, each on its own thread - not at its next
        /// own-tier kill, which a switch turned off (drip off, say) would never come to. Always through the world queue: an edit
        /// typed at the server console runs on the console thread, where "on the player's thread" would read as true.
        /// </summary>
        private static void PushAllOnline()
        {
            WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.TriuneEarning_PushSettings, () =>
            {
                try
                {
                    foreach (var p in PlayerManager.GetAllOnline())
                    {
                        var player = p;
                        LandblockManager.RunOnThreadFor(player, ActionType.TriuneEarning_PushSettings, () =>
                        {
                            try
                            {
                                if (!player.IsLoggingOut && ReferenceEquals(PlayerManager.GetOnlinePlayer(player.Guid), player))
                                    PushHuntState(player, false);
                            }
                            catch (Exception ex)
                            {
                                log.Error($"[TriuneEarning] settings push to {player.Name}: {ex}");
                            }
                        });
                    }
                }
                catch (Exception ex)
                {
                    log.Error($"[TriuneEarning] settings push: {ex}");
                }
            }));
        }

        /// <summary>Re-reads the store. A failed read keeps the config that is running now and throws (the caller reports it).</summary>
        public static void Reload()
        {
            lock (_lock)
            {
                Config fresh;
                try { fresh = Load(); }
                catch
                {
                    // the running settings stay; no edit may now save over the unreadable store until a reload reads it
                    _ = Current;
                    _loadFailed = true;
                    throw;
                }
                _current = fresh;
                _loadFailed = false;
                _firstLoadFailed = false;
                Interlocked.Increment(ref _settingsRev);
            }
            PushAllOnline();
        }

        public static TriuneTierRow GetTier(int tier) => Current.Tiers.FirstOrDefault(r => r.Tier == tier);

        /// <summary>The configured reset time zone (cached; a bad id falls back to UTC with one warning).</summary>
        public static TimeZoneInfo ResetZone(Config cfg)
        {
            var id = cfg.ResetTimeZone?.Trim() ?? "UTC";
            var cached = _zone;
            if (cached != null && cached.Id == id)
                return cached.Zone;
            TimeZoneInfo tz;
            try { tz = TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (Exception ex) { log.Warn($"[TriuneEarning] time zone '{id}' not found ({ex.Message}) - weeks turn in UTC."); tz = TimeZoneInfo.Utc; }
            _zone = new ZoneCache { Id = id, Zone = tz };
            return tz;
        }

        // ---- pure rules (tested) ----------------------------------------------------------------------------------------

        public static double Band1Kills(TriuneTierRow r) => r.FloorKph * HoursPerWeek;
        public static double Band2Kills(TriuneTierRow r) => Math.Max(0, r.CeilingKph - r.FloorKph) * HoursPerWeek;

        /// <summary>Points per kill in the first band: a week of floor-pace kills pays Points / SlowWeeks.</summary>
        public static double Rate1(TriuneTierRow r)
        {
            var b = Band1Kills(r);
            return b > 0 && r.SlowWeeks > 0 ? r.Points / r.SlowWeeks / b : 0.0;
        }

        /// <summary>Points per kill in the second band: a week of ceiling-pace kills pays Points / FastWeeks in all.</summary>
        public static double Rate2(TriuneTierRow r)
        {
            var b = Band2Kills(r);
            if (!(b > 0) || !(r.FastWeeks > 0) || !(r.SlowWeeks > 0))
                return 0.0;
            return Math.Max(0, r.Points / r.FastWeeks - r.Points / r.SlowWeeks) / b;
        }

        /// <summary>One school's gem chance per kill in the first band: a week of floor-pace kills drops Points / GemSlowWeeks.</summary>
        public static double GemChance1(TriuneTierRow r)
        {
            var b = Band1Kills(r);
            return b > 0 && r.GemSlowWeeks > 0 ? Math.Min(1.0, r.Points / r.GemSlowWeeks / b) : 0.0;
        }

        /// <summary>One school's gem chance per kill in the second band: a week of ceiling-pace kills drops Points / GemFastWeeks.</summary>
        public static double GemChance2(TriuneTierRow r)
        {
            var b = Band2Kills(r);
            if (!(b > 0) || !(r.GemFastWeeks > 0) || !(r.GemSlowWeeks > 0))
                return 0.0;
            return Math.Min(1.0, Math.Max(0, r.Points / r.GemFastWeeks - r.Points / r.GemSlowWeeks) / b);
        }

        /// <summary>One school's gem chance on the next kill when <paramref name="killsBefore"/> kills are already counted this week.</summary>
        public static double GemChance(TriuneTierRow r, double killsBefore)
        {
            if (r == null) return 0.0;
            killsBefore = Math.Max(0, killsBefore);
            var b1 = Band1Kills(r);
            return Math.Min(1.0, GemChance1(r) * Overlap(killsBefore, 0, b1) + GemChance2(r) * Overlap(killsBefore, b1, b1 + Band2Kills(r)));
        }

        /// <summary>
        /// One attack skill's chance per kill past both weekly bands (owner 2026-12-03): the second band's chance for the rest
        /// of the week - the slowdown stays, the hard stop goes - or 0 with 'skillstop on' (SkillsStopWeekly). Creature / Item /
        /// Life (KillValue) still stop there.
        /// </summary>
        public static double SkillChancePastBands(Config cfg, TriuneTierRow r) => r == null || cfg == null || cfg.SkillsStopWeekly ? 0.0 : GemChance2(r);

        /// <summary>
        /// One attack skill's chance on the next kill when <paramref name="killsBefore"/> own-tier kills are already counted this
        /// week: the gem bands (GemChance), then SkillChancePastBands for every kill past them. What the T15+ skill gains and
        /// corpse gems roll.
        /// </summary>
        public static double SkillChance(Config cfg, TriuneTierRow r, double killsBefore)
        {
            if (r == null) return 0.0;
            killsBefore = Math.Max(0, killsBefore);
            var end = Band1Kills(r) + Band2Kills(r);
            return Math.Min(1.0, GemChance(r, killsBefore) + SkillChancePastBands(cfg, r) * Overlap(killsBefore, end, double.PositiveInfinity));
        }

        /// <summary>The school count a gem earned at <paramref name="tier"/> can raise a school to. T11-T14: the
        /// attack school follows the Item / Life ladder (T11 2,500 ... T14 4,000); T15+: the base cap + the Triune points.</summary>
        public static long GemCeiling(Config cfg, int tier) => IsDripTier(tier) ? DripCeiling(cfg, tier, cfg.DripBaseItem) : cfg.GemBaseCap + TierCap(cfg, tier);

        /// <summary>The school count a school needs before its gems drop or work at <paramref name="tier"/>:
        /// T11-T14 = that tier's entry on the Item / Life ladder; T15+ = the base cap (4,000).</summary>
        public static long GemFloor(Config cfg, int tier) => IsDripTier(tier) ? DripEntry(cfg, tier, cfg.DripBaseItem) : cfg.GemBaseCap;

        // ---- the augmentation ladder ------------------------------------------------------------------------------------

        /// <summary>Points summed over T11..<paramref name="tier"/> (every row from T11; below T11 = 0). One row's Points is how
        /// far each of Creature / Item / Life climbs in that tier: T11-T14 500 each, T15-T25 500 each.</summary>
        public static long DripPointsThrough(Config cfg, int tier)
        {
            long sum = 0;
            foreach (var r in cfg.Tiers)
                if (r.Tier >= FirstTier && r.Tier <= tier)
                    sum += r.Points;
            return sum;
        }

        /// <summary>The ladder value a school holds at <paramref name="tier"/>'s ENTRY (T11 = the base).</summary>
        public static long DripEntry(Config cfg, int tier, long baseValue) => baseValue + DripPointsThrough(cfg, tier - 1);

        /// <summary>Where a school's rewards stop at <paramref name="tier"/> (= the next tier's entry): Creature 4,500 at T11 ...
        /// 6,500 at T15 ... 11,500 at T25; Item / Life 2,500 at T11 ... 4,500 at T15 ... 9,500 at T25.</summary>
        public static long DripCeiling(Config cfg, int tier, long baseValue) => baseValue + DripPointsThrough(cfg, tier);

        public sealed class DripSchool
        {
            public string Name;
            /// <summary>The ONE stat (owner 2026-11-22): the LumAug count a reward adds to.</summary>
            public PropertyInt64 AugProperty;
            /// <summary>The rolls taken this tier on this school.</summary>
            public PropertyInt64 RollsProperty;
            public Func<Player, long> Count;
            public bool IsCreature;
        }

        /// <summary>The three schools a hunting reward feeds, one at random per reward.</summary>
        public static readonly DripSchool[] DripSchools =
        {
            new DripSchool { Name = "Creature", AugProperty = PropertyInt64.LumAugCreatureCount, RollsProperty = PropertyInt64.AugRollsCreature, Count = p => p.EffectiveCreatureAugCount, IsCreature = true },
            new DripSchool { Name = "Item",     AugProperty = PropertyInt64.LumAugItemCount,     RollsProperty = PropertyInt64.AugRollsItem,     Count = p => p.EffectiveItemAugCount },
            new DripSchool { Name = "Life",     AugProperty = PropertyInt64.LumAugLifeCount,     RollsProperty = PropertyInt64.AugRollsLife,     Count = p => p.EffectiveLifeAugCount },
        };

        public static long DripCeiling(Config cfg, int tier, DripSchool s) => DripCeiling(cfg, tier, s.IsCreature ? cfg.DripBaseCreature : cfg.DripBaseItem);

        /// <summary>
        /// The random roll (owner 2026-11-21): one reward goes to ONE school picked evenly from those with rolls left this tier.
        /// <paramref name="roll"/> is a uniform number in [0, 1). Returns the school's index, or -1 when every school has used
        /// its <paramref name="perSchool"/> rolls (nothing left to earn in this tier). Pure, tested.
        /// </summary>
        public static int PickSchool(long[] rollsTaken, long perSchool, double roll)
        {
            var open = new List<int>(rollsTaken.Length);
            for (var i = 0; i < rollsTaken.Length; i++)
                if (rollsTaken[i] < perSchool)
                    open.Add(i);
            if (open.Count == 0)
                return -1;
            var pick = (int)Math.Floor(Math.Clamp(roll, 0, 0.999999999) * open.Count);
            return open[Math.Min(pick, open.Count - 1)];
        }

        /// <summary>Does a roll on a school at <paramref name="count"/> add +1? Only below the tier's end - a roll on a full school is
        /// lost (it still uses up the roll). Pure, tested.</summary>
        public static bool RollAdds(long count, long tierEnd) => count < tierEnd;

        /// <summary>The rolls a moved Triune Weave counts as taken at the own tier (owner 2026-11-21): clamp(Triune - the Triune the
        /// tiers below it asked, 0, Points). Below T15 nothing (the T11-T14 rows never earned Triune). Pure, tested.</summary>
        public static long SeedRolls(Config cfg, int ownTier, long triune)
        {
            if (ownTier < MinTier)
                return 0;
            var row = cfg.Tiers.FirstOrDefault(r => r.Tier == ownTier);
            if (row == null)
                return 0;
            return Math.Clamp(triune - TierCap(cfg, ownTier - 1), 0, row.Points);
        }

        /// <summary>
        /// The seed for ONE school (review 2026-11-22): never more than the school actually climbed into the own tier,
        /// clamp(count - the tier's entry, 0, Points), and never more than the Triune seed above. A Triune holder whose bought
        /// count sat below its luminance cap (Triune gems had no cap check) is seeded only by how far that school really is,
        /// so its rolls can still carry it to the tier's end. Pure, tested.
        /// </summary>
        public static long SeedRolls(Config cfg, int ownTier, long triune, long count, long entryBase)
            => Math.Min(SeedRolls(cfg, ownTier, triune), Math.Max(0, count - DripEntry(cfg, ownTier, entryBase)));

        /// <summary>The rolls this player has taken on each school this tier (0 for a tier they have not earned in yet).</summary>
        public static long[] RollsTaken(Player player, int tier)
        {
            var current = (player.GetProperty(PropertyInt64.AugRollTier) ?? 0) == tier;
            return DripSchools.Select(s => current ? player.GetProperty(s.RollsProperty) ?? 0 : 0).ToArray();
        }

        /// <summary>True when every school has used this tier's rolls.</summary>
        public static bool RollsDone(Player player, TriuneTierRow row) => row == null || RollsTaken(player, row.Tier).All(r => r >= row.Points);

        /// <summary>The rolls a school at <paramref name="count"/> has used up by its count alone: how far it has climbed into a
        /// tier that starts at <paramref name="entry"/>, clamp(count - entry, 0, points). Pure, tested.</summary>
        public static long RollsClimbed(long count, long entry, long points) => Math.Clamp(count - entry, 0, Math.Max(0, points));

        /// <summary>
        /// Creature / Item / Life on their own pace beside the kill roll (CilBands, owner 2026-12-04): a school's rolls taken this
        /// tier are never fewer than how far its count has already climbed into the tier (RollsClimbed). What the kill roll added
        /// before the switch - or any other gain - counts as rolls taken, so the weekly rewards end exactly where each school's
        /// room ends and none is lost on a full school. Writes (and sends) a roll count only when it moves up; nothing for a
        /// character whose roll counts belong to another tier (EnsureRollTier moves them first).
        /// </summary>
        public static void SyncRollsToCounts(Player player, Config cfg, int tier, TriuneTierRow row)
        {
            if (player == null || cfg == null || row == null || (player.GetProperty(PropertyInt64.AugRollTier) ?? 0) != tier)
                return;
            var taken = RollsTaken(player, tier);
            for (var i = 0; i < DripSchools.Length; i++)
            {
                var s = DripSchools[i];
                var climbed = RollsClimbed(s.Count(player), DripEntry(cfg, tier, s.IsCreature ? cfg.DripBaseCreature : cfg.DripBaseItem), row.Points);
                if (climbed <= taken[i])
                    continue;
                player.SetProperty(s.RollsProperty, climbed);
                player.Session?.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt64(player, s.RollsProperty, climbed));
            }
        }

        /// <summary>
        /// Moves the roll counts to <paramref name="tier"/> when they belong to another tier (a new own tier starts with every
        /// roll unused). Returns true when it changed anything (the caller pushes the new state to the client).
        /// The part-way reward starts fresh only when the roll tier really moves between two tiers: a character with no roll
        /// tier yet keeps it (the Triune move carries one there before any tier is known - a kill, the hunting numbers or the
        /// move's own seed setting the first tier must not wipe it; /testchar clears both together).
        /// </summary>
        public static bool EnsureRollTier(Player player, int tier)
        {
            var prior = player.GetProperty(PropertyInt64.AugRollTier) ?? 0;
            if (prior == tier)
                return false;
            player.SetProperty(PropertyInt64.AugRollTier, tier);
            foreach (var s in DripSchools)
                player.RemoveProperty(s.RollsProperty);
            if (prior != 0)
            {
                player.RemoveProperty(PropertyFloat.AugDripFraction);
                AugPool.ClearCarries(player);   // the pool never banks across tiers
            }
            return true;
        }

        /// <summary>
        /// Is <paramref name="weekStart"/> a new week for a count stored under <paramref name="storedStart"/>? Only when nothing is
        /// stored, or at least a full week has passed since it (167 h - the week the clocks spring forward is an hour short). So
        /// no week is ever shorter than that: an admin moving the reset day / hour / zone never hands out a second band - the
        /// running count simply carries on to the first new boundary a full week after the stored one. A stored start a full week
        /// or more in the FUTURE (a server clock that ran fast, a hand edit) is no real week either - the count starts again rather
        /// than freezing until that date.
        /// </summary>
        public static bool IsNewWeek(long storedStart, long weekStart)
        {
            const long fullWeek = (long)((HoursPerWeek - 1) * 3600);
            return storedStart <= 0 || weekStart - storedStart >= fullWeek || storedStart - weekStart >= fullWeek;
        }

        /// <summary>This week's own-tier kills for a player, 0 when their stored count belongs to an earlier week or a lower tier.</summary>
        public static double WeekKills(Player player, Config cfg) => WeekKills(player, cfg, TierRewardScale.OwnTier(player));

        /// <summary>WeekKills at the own tier the caller already read (one read per operation: the count and the tier's bands
        /// always come from the same own tier).</summary>
        public static double WeekKills(Player player, Config cfg, int ownTier)
        {
            var weekStart = ToUnix(WeekStartUtc(cfg, DateTime.UtcNow));
            return IsNewWeek(player.GetProperty(PropertyInt64.TriuneWeekStart) ?? 0, weekStart) || !WeekCountHolds(player, ownTier) ? 0
                : player.GetProperty(PropertyFloat.TriuneWeekKills) ?? 0;
        }

        /// <summary>The T11-T14 kill roll's own-tier kills this week (not in WeekKills: they use up no band), at the own tier the
        /// caller already read.</summary>
        public static double WeekRollKills(Player player, Config cfg, int ownTier)
        {
            var weekStart = ToUnix(WeekStartUtc(cfg, DateTime.UtcNow));
            return IsNewWeek(player.GetProperty(PropertyInt64.TriuneWeekStart) ?? 0, weekStart) || !WeekCountHolds(player, ownTier) ? 0
                : player.GetProperty(PropertyFloat.TriuneWeekRollKills) ?? 0;
        }

        /// <summary>Do the stored week counts count at <paramref name="ownTier"/>? A count with no tier stored (kept from before
        /// 2026-12-06) is taken as the own tier's.</summary>
        private static bool WeekCountHolds(Player player, int ownTier)
        {
            var weekTier = player.GetProperty(PropertyInt64.TriuneWeekTier);
            return !weekTier.HasValue || WeekCountCarriesTo(weekTier.Value, ownTier);
        }

        /// <summary>Does a week count stored for <paramref name="weekTier"/> count at <paramref name="ownTier"/>? The count belongs
        /// to the highest own tier reached this week: at that tier and below it runs on (one budget - a tier switched off and on
        /// again gives no second set of bands); a higher tier starts its week at 0 (kills below it use up none of its bands).
        /// Known, accepted (staff-only): moved up and then a tier switched off the same week, the lower tier runs on from the
        /// higher tier's count - at most one more set of the lower tier's bands; one count per tier would be needed to close it.</summary>
        public static bool WeekCountCarriesTo(long weekTier, int ownTier) => ownTier <= weekTier;

        /// <summary>What the next kill is worth when <paramref name="killsBefore"/> own-tier kills are already counted this week.</summary>
        public static double KillValue(TriuneTierRow r, double killsBefore)
        {
            if (r == null) return 0.0;
            killsBefore = Math.Max(0, killsBefore);
            var b1 = Band1Kills(r);
            return Rate1(r) * Overlap(killsBefore, 0, b1) + Rate2(r) * Overlap(killsBefore, b1, b1 + Band2Kills(r));
        }

        /// <summary>
        /// The rewards the next kill is worth (owner 2026-11-21, random roll): each reward adds 1 to ONE school, so a tier holds
        /// 3 x Points rewards and the pace stays what it was when a point added 1 to all three - KillValue x 3. T15 at the defaults:
        /// 1 reward per ~134 kills in the first band, ~269 in the second.
        /// </summary>
        public static double RewardValue(TriuneTierRow r, double killsBefore) => KillValue(r, killsBefore) * DripSchools.Length;

        /// <summary>
        /// Do Creature / Item / Life earn the weekly band rewards on their own pace beside the kill roll on this row (owner
        /// 2026-12-04, CilBands)? Only on a T15+ tier with the kill roll on: there the roll then grows the attack skills only.
        /// A band tier paces them with SlowWeeks / FastWeeks anyway; T11-T14 are left as they are. Pure, tested.
        /// </summary>
        public static bool CilOnBands(TriuneTierRow r) => r != null && r.CilBands && AugRoll.IsOn(r) && !IsDripTier(r.Tier);

        /// <summary>The slow weeks a Creature / Item / Life pace set by its fast weeks alone gets: today's band shape (6 / 4).</summary>
        public const double CilSlowPerFast = 1.5;

        /// <summary>
        /// Does every kill of this row stay within what one kill can grant (MaxRewardsPerKill)? A pace far too quick for its bands
        /// (a 0.1-week pace on 0.01 / 0.02 kph bands, say) would be worth thousands of rewards a kill, and GrantRewards drops
        /// whole rewards past the limit - so such a pace is refused rather than saved (CodeRabbit #660). Pure, tested.
        /// </summary>
        public static bool RewardsFitOneKill(TriuneTierRow r) => r != null && Math.Max(Rate1(r), Rate2(r)) * DripSchools.Length <= MaxRewardsPerKill;

        /// <summary>Do this row's Creature / Item / Life rewards (GrantRewards) read its slow / fast weeks? A T15+ band tier, or a
        /// T15+ kill-roll tier with CilBands. (T11-T14 weeks pace the aug pool's value instead.) Pure, tested.</summary>
        public static bool CilRewardsReadWeeks(TriuneTierRow r) => r != null && !IsDripTier(r.Tier) && (!AugRoll.IsOn(r) || CilOnBands(r));

        /// <summary>Weeks in a month (365.25 / 12 / 7), for the months shown beside a pace.</summary>
        public const double WeeksPerMonth = 365.25 / 12 / 7;

        /// <summary>Kills per +1 for a per-kill chance (rounded, bounded like KillsPerReward; 0 when the chance is 0).</summary>
        public static long KillsPer(double chance)
        {
            if (!(chance > 0))
                return 0;
            var k = Math.Round(1.0 / chance);
            return k >= MaxKillsPerReward ? MaxKillsPerReward : Math.Max(1, (long)k);
        }

        /// <summary>The most kills per reward ever shown: a band that pays, but slower than this, shows this (never 0 = "no rewards").</summary>
        public const long MaxKillsPerReward = 1_000_000_000_000;

        /// <summary>Kills per reward in each band (rounded; 0 when the band pays nothing).</summary>
        public static long KillsPerReward(double pointRate)
        {
            if (!(pointRate > 0))
                return 0;
            // bounded BEFORE the cast: a tiny rate (two almost equal week values) would not fit in a long
            var k = Math.Round(1.0 / (pointRate * DripSchools.Length));
            return k >= MaxKillsPerReward ? MaxKillsPerReward : Math.Max(1, (long)k);   // a paying band is never "0" (= no rewards)
        }

        /// <summary>How much of the kill [k, k + 1) falls inside the band [from, to) - 1 inside, 0 outside, the share at an edge.</summary>
        private static double Overlap(double k, double from, double to) => Math.Max(0, Math.Min(k + 1, to) - Math.Max(k, from));

        /// <summary>Points summed over T15..tier (the old Triune ladder: T15 500 ... T25 5,500). Still the T15+ school gem room and
        /// the T15 roll seed.</summary>
        public static long TierCap(Config cfg, int tier)
        {
            long sum = 0;
            foreach (var r in cfg.Tiers)
                if (r.Tier >= MinTier && r.Tier <= tier)
                    sum += r.Points;
            return sum;
        }

        /// <summary>
        /// The UTC moment the current week began: the last <paramref name="day"/> at <paramref name="hour"/>:00 local time
        /// in <paramref name="tz"/> at or before <paramref name="utcNow"/>. Daylight saving moves the UTC hour, never the local one.
        /// </summary>
        public static DateTime WeekStartUtc(DateTime utcNow, DayOfWeek day, int hour, TimeZoneInfo tz)
        {
            tz ??= TimeZoneInfo.Utc;
            var utc = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
            var local = TimeZoneInfo.ConvertTimeFromUtc(utc, tz);
            var date = local.Date.AddDays(-(((int)local.DayOfWeek - (int)day + 7) % 7));
            // compared as UTC moments, never as local wall times: inside a fall-back overlap (or a 30 / 45 minute shift) the wall
            // clock can read "before the reset" after the reset has already happened
            var startUtc = BoundaryUtc(date, hour, tz);
            return startUtc > utc ? BoundaryUtc(date.AddDays(-7), hour, tz) : startUtc;
        }

        /// <summary>
        /// The UTC moment of <paramref name="hour"/>:00 local on <paramref name="date"/>. In a spring-forward gap: the first real
        /// moment after it (15-minute steps, for 30 / 45 minute zones). In a fall-back overlap (it happens twice): the FIRST one.
        /// </summary>
        private static DateTime BoundaryUtc(DateTime date, int hour, TimeZoneInfo tz)
        {
            var start = DateTime.SpecifyKind(date.Date.AddHours(hour), DateTimeKind.Unspecified);
            for (var guard = 0; guard < 16 && tz.IsInvalidTime(start); guard++)
                start = start.AddMinutes(15);
            return tz.IsAmbiguousTime(start)
                ? DateTime.SpecifyKind(start - tz.GetAmbiguousTimeOffsets(start).Max(), DateTimeKind.Utc)
                : TimeZoneInfo.ConvertTimeToUtc(start, tz);
        }

        public static DateTime WeekStartUtc(Config cfg, DateTime utcNow) => WeekStartUtc(utcNow, (DayOfWeek)cfg.ResetDay, cfg.ResetHour, ResetZone(cfg));

        /// <summary>The UTC moment the next week begins. Not WeekStartUtc + 7 days: across a daylight saving change that is an
        /// hour off the local reset time. A moment 8 days after this week's start always lies in the next week.</summary>
        public static DateTime NextWeekStartUtc(DateTime utcNow, DayOfWeek day, int hour, TimeZoneInfo tz)
            => WeekStartUtc(WeekStartUtc(utcNow, day, hour, tz).AddDays(8), day, hour, tz);

        public static DateTime NextWeekStartUtc(Config cfg, DateTime utcNow) => NextWeekStartUtc(utcNow, (DayOfWeek)cfg.ResetDay, cfg.ResetHour, ResetZone(cfg));

        public static long ToUnix(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

        // ---- the kill ---------------------------------------------------------------------------------------------------

        /// <summary>Is this tier's hunting reward switched on? T11-T14: the drip switch; T15-T25: the Triune earning switch.</summary>
        public static bool RewardsOn(Config cfg, int tier) => IsDripTier(tier) ? cfg.DripEnabled : cfg.Enabled && tier >= MinTier && tier <= MaxTier;

        /// <summary>Called once per creature death (Creature.OnDeath), on the victim's thread.</summary>
        public static void OnCreatureKilled(Creature victim)
        {
            try
            {
                if (victim == null || victim is Player || victim is Pet)
                    return;

                var cfg = Current;
                if (!cfg.Enabled && !cfg.GemsEnabled && !cfg.DripEnabled)   // the weekly count also paces the school gems
                    return;

                var killTier = TierRewardScale.KillTier(victim);
                if (killTier < DripMinTier)
                    return;
                // T11-T14 earn only with the drip on (the T15+ rewards and gems have their own switches)
                if (IsDripTier(killTier) ? !cfg.DripEnabled : !(cfg.Enabled || cfg.GemsEnabled))
                    return;

                var row = cfg.Tiers.FirstOrDefault(r => r.Tier == killTier);
                if (row == null || row.Points <= 0)
                    return;

                // only kills that pay kill XP or luminance (the bounty / coin rule): a summoned add or a no-XP spawn earns nothing
                if (!BountyManager.PaysBounty(victim))
                    return;

                // the ONLINE player, never the object the damage history remembers; mules and Olthoi earn nothing (as coins)
                var attacker = victim.DamageHistory.TopDamager?.TryGetPetOwnerOrAttacker() as Player;
                var player = attacker != null ? PlayerManager.GetOnlinePlayer(attacker.Guid) : null;
                if (player == null || !ReferenceEquals(player, attacker) || player.IsLoggingOut || player.IsMule || player.IsOlthoiPlayer)
                    return;

                // the victim goes along: with 'gemloot on' the credit hands this kill's gems to its corpse (AugGems.Hand)
                LandblockManager.RunOnThreadFor(player, ActionType.TriuneEarning_Credit, () => Credit(player, killTier, cfg, row, victim));
            }
            catch (Exception ex)
            {
                log.Error($"[TriuneEarning] OnCreatureKilled: {ex}");
            }
        }

        /// <summary>The player-thread half: own tier, the week, the band, the fraction, the rewards - and with 'gemloot on' the
        /// gems they drop, handed to the victim's corpse.</summary>
        private static void Credit(Player player, int killTier, Config cfg, TriuneTierRow row, Creature victim)
        {
            try
            {
                if (player.IsLoggingOut || !ReferenceEquals(PlayerManager.GetOnlinePlayer(player.Guid), player))
                    return;
                if (AugMove.AwaitsMove(player))
                    return;   // old counters not moved yet: nothing earned on them (the move adds them later)

                // the tier you are in: one tier below earns nothing
                if (TierRewardScale.OwnTier(player) != killTier)
                    return;

                // the week: a kill in a newer week starts the count again. The count goes on after a tier's rewards are all
                // taken - it also paces the school gems.
                var weekStart = ToUnix(WeekStartUtc(cfg, DateTime.UtcNow));
                var kills = player.GetProperty(PropertyFloat.TriuneWeekKills) ?? 0;
                var full = false;
                if (IsNewWeek(player.GetProperty(PropertyInt64.TriuneWeekStart) ?? 0, weekStart))
                {
                    // the start LAST: a save between these writes still holds last week's start, so the next kill or read sees
                    // the new week again and resets everything - never this week's start with last week's counts or tier
                    player.SetProperty(PropertyFloat.TriuneWeekKills, 0);
                    kills = 0;
                    if (player.GetProperty(PropertyFloat.TriuneWeekRollKills).HasValue)
                        player.SetProperty(PropertyFloat.TriuneWeekRollKills, 0);
                    player.SetProperty(PropertyInt64.TriuneWeekTier, killTier);   // the new week belongs to this tier
                    player.SetProperty(PropertyInt64.TriuneWeekStart, weekStart);
                    full = true;   // a new week: the reset time moves on
                }
                // the week's counts belong to the highest own tier reached this week (2026-12-06): a kill at a higher own tier (a
                // gate passed, a zone tier switched on) starts them again at 0, so kills at a lower tier use up none of its bands.
                // A kill at a lower own tier (a zone tier switched off) runs on in the same count under the higher tier, so a tier
                // switched off and on again gives no second set of bands (WeekCountCarriesTo). A count stored before this had no
                // tier: it is taken as this tier's (no reset - nobody gets a fresh week from the update)
                var weekTier = player.GetProperty(PropertyInt64.TriuneWeekTier);
                if (!weekTier.HasValue || !WeekCountCarriesTo(weekTier.Value, killTier))
                {
                    if (weekTier.HasValue)
                    {
                        kills = 0;
                        // stored with the tier: a save between here and the count below never pairs the new tier with the old count
                        player.SetProperty(PropertyFloat.TriuneWeekKills, 0);
                        if (player.GetProperty(PropertyFloat.TriuneWeekRollKills).HasValue)
                            player.SetProperty(PropertyFloat.TriuneWeekRollKills, 0);
                    }
                    player.SetProperty(PropertyInt64.TriuneWeekTier, killTier);
                    full = true;
                }

                var value = RewardValue(row, kills);
                var b1 = Band1Kills(row);
                var b2 = b1 + Band2Kills(row);
                var on = RewardsOn(cfg, killTier);
                var pool = IsDripTier(killTier);
                // the kill roll (2026-11-28): T11-T14 one chance every kill; T15+ the same roll inside the weekly bands (the
                // count BEFORE this kill picks the band), replacing the Creature / Item / Life rewards AND the attack-school gains
                var roll = on && AugRoll.IsOn(row);
                // a T15+ roll tier with Creature / Item / Life on their own weekly pace (owner 2026-12-04, 'cilpace'): the roll grows
                // the attack skills only, Creature / Item / Life earn the band rewards (the same weekly count, value above)
                var cilBands = on && CilOnBands(row);
                // the T11-T14 kill roll has no weekly bands: its kills do not count toward the week, so a player who moves up
                // mid-week starts T15 / T16 with the whole week's bands (a new week still stores its 0). They count on their own,
                // for the card's kill count and pace.
                var after = roll && pool ? kills : kills + 1;
                player.SetProperty(PropertyFloat.TriuneWeekKills, after);
                if (roll && pool)
                    player.SetProperty(PropertyFloat.TriuneWeekRollKills, (player.GetProperty(PropertyFloat.TriuneWeekRollKills) ?? 0) + 1);

                // a character moved while no own tier was known gets its roll seed before its first roll here (once)
                if (on && AugMove.SeedPending(player))
                    full = true;
                if (on && EnsureRollTier(player, killTier))
                    full = true;
                // hunting augs as gems (owner 2026-12-04, 'gemloot on'): every gain below drops a gem instead of the +1, and the
                // gains decide with the player's carried gems counted as used (AugGems.EarnCounts)
                var drop = cfg.GemsAsLoot ? new AugGems.Drop(killTier) : null;
                // Creature / Item / Life at the tier's end: the tier is done - no roll, no pool share (owner 2026-11-29). The T15+
                // attack-skill gain at the gem pace goes on (owner 2026-11-30): it only lands from the tier's floor (4,000) up
                var tierDone = AugRoll.TierDone(player, cfg, killTier, drop);
                if (roll)
                {
                    // past both T15+ weekly bands the roll goes on at the second band's odds for the attack skills only (owner
                    // 2026-12-03: "remove the stop on schools only, not the slowdown, just the hard stop")
                    var odds = AugRoll.OddsFor(row, pool, kills);
                    // inside the bands with Creature / Item / Life on their own pace: the same roll and pick, but only a hit that
                    // picks an attack skill adds (AugRoll.PickSkillOnly), so each skill keeps exactly the chance it had
                    if (odds >= 1)
                        AugRoll.Roll(player, cfg, killTier, row, odds, skillsOnly: cilBands, drop: drop);
                    else
                        AugRoll.Roll(player, cfg, killTier, row, AugRoll.SkillOnlyOddsFor(cfg, row, pool, kills), skillsOnly: true, drop: drop);
                    if (cilBands && !tierDone)
                    {
                        // what Creature / Item / Life already climbed here (the roll before the switch) counts as rolls taken, so
                        // the rewards end where each one's room ends
                        SyncRollsToCounts(player, cfg, killTier, row);
                        if (!RollsDone(player, row))
                            GrantRewards(player, cfg, killTier, row, value, drop);
                    }
                }
                else if (on && pool)
                {
                    if (!tierDone)
                        AugPool.Grant(player, cfg, killTier, row, kills, drop);   // T11-T14: all eight grow together
                }
                else if (on && !RollsDone(player, row))
                    GrantRewards(player, cfg, killTier, row, value, drop);
                // read again: this kill's reward may have just filled the tier
                tierDone = AugRoll.TierDone(player, cfg, killTier, drop);
                // T15+ attack skills: +1 straight onto the aug at the gem pace (the kill count BEFORE this kill, as the gem roll) -
                // not with the kill roll on, which grows them itself (no floor). Full Creature / Item / Life do not stop it
                // (owner 2026-11-30): the floor and the ceiling still do. Past both weekly bands it keeps the second band's pace
                // (owner 2026-12-03) unless 'skillstop' is on
                if (!pool && !roll)
                    SchoolGems.AutoGain(player, cfg, killTier, row, kills, drop);
                // this kill's gems to its corpse (or, if the corpse is already made, to the player)
                AugGems.Hand(player, victim, drop);
                // what the NEXT kill can earn, read after the hand-off: gems still on their way to the corpse count only once they
                // are picked up, gems handed straight to the pack count now (CodeRabbit #662)
                if (drop != null)
                    tierDone = AugRoll.TierDone(player, cfg, killTier);
                var canStillEarn = on && !tierDone && (pool || roll || !RollsDone(player, row));

                PushHuntState(player, full);

                // the T11-T14 kill roll has no weekly bands: no band lines
                if (roll && pool)
                    return;

                // the band line goes out after this kill's reward, so it reads in the order it happened. It covers the rewards
                // and the school gems alike (all ride the same weekly count) - and only a player who can still earn one of them
                // (read again: this kill may have just used the tier's last roll). The T15+ kill roll: only its own augs count.
                if (!canStillEarn && (roll || !SchoolGems.CanEarnAny(player, cfg, killTier)))
                    return;
                // Creature / Item / Life on their own pace beside the roll (owner 2026-12-04): one line at each band's end says
                // what both earn next
                if (cilBands)
                {
                    // only a kill that ends a band says anything (the open augs are read then, not on every kill)
                    var endsBoth = kills < b2 && after >= b2;
                    if (!endsBoth && !(kills < b1 && after >= b1))
                        return;
                    var storedC = player.GetProperty(PropertyInt64.TriuneWeekStart) ?? 0;
                    var openC = AugRoll.OpenMask(player, cfg, killTier);
                    if (endsBoth)
                    {
                        player.SendMessage(AugRoll.RollsPastBands(cfg, row, openC, AugPool.Counters)
                            ? $"Creature, Item and Life earn nothing more here until the week turns ({NextResetText(cfg, storedC)}). Attack skills keep the same chance."
                            : $"Your kills here earn no augmentations until the week turns ({NextResetText(cfg, storedC)}).", ChatMessageType.Broadcast);
                        return;
                    }
                    // the end of band 1: Creature / Item / Life at the second band's pace, the attack skills at its roll
                    var cilNow = Rate2(row) > 0 && !RollsDone(player, row);
                    var skillsNow = row.RollOdds2 >= 1 && AugRoll.AnySchoolOpen(openC, AugPool.Counters);
                    var until = $"until the week turns ({NextResetText(cfg, storedC)})";
                    player.SendMessage(cilNow && skillsNow ? $"Your kills here now earn Creature, Item and Life at {PoolPace(Rate1(row), Rate2(row))}, and the attack skills a 1 in {row.RollOdds2:N0} roll a kill, {until}."
                        : cilNow ? $"Your kills here now earn Creature, Item and Life at {PoolPace(Rate1(row), Rate2(row))} (nothing more for the attack skills) {until}."
                        : skillsNow ? $"Your kills here now earn only the attack skills, a 1 in {row.RollOdds2:N0} roll a kill, {until}."
                        : $"Your kills here earn no augmentations {until}.", ChatMessageType.Broadcast);
                    return;
                }
                // the T15+ kill roll with no band-2 odds: the first line already means "nothing more this week"
                // (and band 2's end says nothing again)
                if (roll && !(row.RollOdds2 >= 1))
                {
                    if (kills < b1 && after >= b1)
                        player.SendMessage($"Your kills here earn no augmentations until the week turns ({NextResetText(cfg, player.GetProperty(PropertyInt64.TriuneWeekStart) ?? 0)}).", ChatMessageType.Broadcast);
                    return;
                }
                var stored = player.GetProperty(PropertyInt64.TriuneWeekStart) ?? 0;
                // the end first: a kill that crosses both lines (an empty slow band) says the rewards stopped
                if (kills < b2 && after >= b2)
                {
                    // past both bands only Creature / Item / Life stop (owner 2026-12-03): the attack skills keep the second band's
                    // pace - unless 'skillstop' is on, band 2 gave them nothing, or none of them can grow here
                    var skillsGoOn = roll
                        ? AugRoll.RollsPastBands(cfg, row, AugRoll.OpenMask(player, cfg, killTier), AugPool.Counters)
                        : SkillChancePastBands(cfg, row) > 0 && SchoolGems.CanEarnAny(player, cfg, killTier);
                    if (!skillsGoOn)
                        player.SendMessage($"Your kills here earn no augmentations until the week turns ({NextResetText(cfg, stored)}).", ChatMessageType.Broadcast);
                    else if (canStillEarn)
                        player.SendMessage($"Creature, Item and Life earn nothing more here until the week turns ({NextResetText(cfg, stored)}). "
                            + (roll ? "Attack skills keep the same chance." : cfg.GemsAsLoot ? "Attack skill gems keep dropping at the same pace." : "Attack skills keep growing at the same pace."),
                            ChatMessageType.Broadcast);
                    // else only the attack skills were still earning here: they go on as they were, nothing to say
                }
                else if (kills < b1 && after >= b1)
                    // the T15+ kill roll: band 2 may be set faster or slower than band 1 - say its chance, not a direction
                    // only the attack skills can still gain (Creature / Item / Life full or their rewards used): their chances set the pace
                    player.SendMessage(roll
                        ? $"Your kills here now have a 1 in {row.RollOdds2:N0} chance each until the week turns ({NextResetText(cfg, stored)})."
                        : !canStillEarn ? (!(GemChance2(row) > 0) ? $"Your kills here earn no augmentations until the week turns ({NextResetText(cfg, stored)})."
                            : $"Your hunting now earns augmentations at {PoolPace(GemChance1(row), GemChance2(row))} until the week turns ({NextResetText(cfg, stored)}).")
                        : !(Rate2(row) > 0) ? $"Your kills here earn no augmentations until the week turns ({NextResetText(cfg, stored)})."
                        : $"Your hunting now earns augmentations at {PoolPace(Rate1(row), Rate2(row))} until the week turns ({NextResetText(cfg, stored)}).", ChatMessageType.Broadcast);
            }
            catch (Exception ex)
            {
                log.Error($"[TriuneEarning] Credit for {player?.Name}: {ex}");
            }
        }

        /// <summary>
        /// Adds one kill's value to the carried fraction; each whole reward rolls ONE school with rolls left this tier (owner
        /// 2026-11-21). Below the tier's end it adds +1 straight onto that school's LumAug count (one stat, owner 2026-11-22) with
        /// one chat line; at the end the roll is lost, silently, and still counts. The fraction is dropped once no roll is left.
        /// With 'gemloot on' (<paramref name="drop"/> given, owner 2026-12-04) a reward that would add drops a gem of that school
        /// instead, and "the tier's end" is read with the player's carried gems counted (AugGems.EarnCounts).
        /// </summary>
        private static void GrantRewards(Player player, Config cfg, int tier, TriuneTierRow row, double value, AugGems.Drop drop = null)
        {
            if (!(value > 0))
                return;

            var (whole, fraction) = TierRewardScale.AddCoins(player.GetProperty(PropertyFloat.AugDripFraction) ?? 0, value);
            // one kill never grants more than this: whole rewards past it are dropped (not carried), so an extreme pace setting
            // can never loop thousands of times and flood the client in one kill. The part-way fraction carries as always.
            whole = Math.Min(whole, MaxRewardsPerKill);
            if (fraction > 0)
                player.SetProperty(PropertyFloat.AugDripFraction, fraction);
            else
                player.RemoveProperty(PropertyFloat.AugDripFraction);

            var earn = drop != null && whole > 0 ? AugGems.EarnCounts(player, cfg, drop) : null;
            for (var n = 0; n < whole; n++)
            {
                var rolls = RollsTaken(player, tier);
                var i = PickSchool(rolls, row.Points, ThreadSafeRandom.Next(0.0f, 1.0f));
                if (i < 0)
                {
                    player.RemoveProperty(PropertyFloat.AugDripFraction);
                    break;
                }

                var s = DripSchools[i];
                var taken = rolls[i] + 1;
                player.SetProperty(s.RollsProperty, taken);
                player.Session?.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt64(player, s.RollsProperty, taken));

                var counter = AugGems.CounterOf(s.AugProperty);
                var count = earn != null ? earn[counter] : s.Count(player);
                if (!RollAdds(count, DripCeiling(cfg, tier, s)))
                    continue;   // lost on a full school: no line (owner 2026-11-21)

                if (drop != null)
                {
                    drop.Add(counter);   // a gem for the corpse instead of the +1
                    earn[counter]++;
                    continue;
                }

                // the stored count + 1: Count is the Effective count, which also adds a retired counter still held - writing that
                // back would fold the held counter in again at every reward
                var newCount = (player.GetProperty(s.AugProperty) ?? 0) + 1;
                player.SetProperty(s.AugProperty, newCount);
                AugPool.SendCount(player, s.AugProperty, newCount);
                player.SendMessage($"Your {s.Name} augmentations grow to {newCount:N0}.", ChatMessageType.Broadcast);
            }

            if (RollsDone(player, row))
                player.RemoveProperty(PropertyFloat.AugDripFraction);
        }

        /// <summary>The most whole rewards one kill grants (see GrantRewards; the default paces give one per ~134 kills).</summary>
        public const int MaxRewardsPerKill = 100;

        // ---- the client copy (a plugin reads these the way it reads banked luminance) ------------------------------------

        private static readonly PropertyInt64[] HuntProps =
        {
            PropertyInt64.AugRollTier, PropertyInt64.AugRollsCreature, PropertyInt64.AugRollsItem, PropertyInt64.AugRollsLife,
            PropertyInt64.AugHuntWeekKills, PropertyInt64.AugHuntWeekResetAt, PropertyInt64.AugHuntBand1Kills,
            PropertyInt64.AugHuntBand2Kills, PropertyInt64.AugHuntKillsPerReward1, PropertyInt64.AugHuntKillsPerReward2,
            PropertyInt64.AugHuntRollsPerSchool, PropertyInt64.AugPoolMode, PropertyInt64.AugPoolTargetCreature,
            PropertyInt64.AugPoolTargetItem, PropertyInt64.AugPoolTargetSchool, PropertyInt64.AugPoolSchoolFloor, PropertyInt64.AugPoolNeed,
            PropertyInt64.AugPoolValuePerKill1, PropertyInt64.AugPoolValuePerKill2, PropertyInt64.AugHuntKillsPerSchool1,
            PropertyInt64.AugHuntKillsPerSchool2, PropertyInt64.AugPoolEntryCreature, PropertyInt64.AugPoolEntryItem,
            PropertyInt64.AugPoolTierValue, PropertyInt64.AugRollAttackPermille, PropertyInt64.AugHuntSchoolsPastBands,
            PropertyInt64.AugHuntCilKillsPerReward1, PropertyInt64.AugHuntCilKillsPerReward2,
        };

        /// <summary>A number for the wire: rounded, NaN / Infinity / negative = 0, at most long.MaxValue / 2 (never a cast overflow).</summary>
        public static long ToWire(double v) => !double.IsFinite(v) || v <= 0 ? 0 : v >= long.MaxValue / 2 ? long.MaxValue / 2 : (long)Math.Round(v);

        /// <summary>The end of a "This tier so far" line: all eight full, or Creature / Item / Life full (the tier is done).</summary>
        private static string TierEndNote(Player player, TriuneEarning.Config cfg, int tier)
        {
            if (!AugPool.CanEarn(player, cfg, tier))
                return " All eight are full for this tier.";
            return AugRoll.TierDone(player, cfg, tier) ? " Creature, Item and Life are full for this tier: kills here add nothing more." : "";
        }

        /// <summary>Which augs a kill-roll hit most often lands on, from 'rollattack' (the attack skills' share of the hits); a
        /// full aug is never picked.</summary>
        private static string RollPickNote(Config cfg)
        {
            var pick = cfg.RollAttackShare > 0.5 ? ", most often an attack skill (War, Void, Melee, Missile or Summon)"
                : cfg.RollAttackShare < 0.5 ? ", most often Creature, Item or Life" : "";
            return pick + " (a full one is never picked)";
        }

        /// <summary>The per-school roll counts, in DripSchools order.</summary>
        private static readonly PropertyInt64[] RollProps = DripSchools.Select(s => s.RollsProperty).ToArray();

        /// <summary>
        /// Writes the "Hunting rewards" numbers onto the player and sends them to their client (owner 2026-11-22: a plugin can
        /// show the block live, like banked luminance). <paramref name="full"/> = every number (login, a new week, a new tier);
        /// otherwise only the kill count, which is all a plain kill changes (a reward sends its own roll count). The roll
        /// counts are moved to the own tier here too, so a plugin never shows another tier's rolls. <paramref name="send"/>
        /// false = only write them (at login, where the description that follows carries them - they are [SendOnLogin]).
        /// </summary>
        public static void PushHuntState(Player player, bool full, bool send = true)
        {
            if (player == null)
                return;
            // the revision BEFORE the settings: an edit publishes the settings first, then bumps the revision - read this way a
            // change between the two reads only costs one extra full update, never a stale one marked as sent
            var rev = Volatile.Read(ref _settingsRev);
            var cfg = Current;
            var own = TierRewardScale.OwnTier(player);
            // below T11 and never shown any: nothing to write (no rows of zeros on every retail character, every login)
            if (own < FirstTier && !player.GetProperty(PropertyInt64.AugHuntWeekKills).HasValue)
                return;
            var row = own >= FirstTier ? cfg.Tiers.FirstOrDefault(r => r.Tier == own) : null;
            // paused (old counters waiting for the move) shows as off: kills grant nothing then
            var on = row != null && row.Points > 0 && RewardsOn(cfg, own) && !AugMove.AwaitsMove(player);

            // the roll seed first (a character moved with no own tier known): setting the roll tier first would drop its part-way reward
            if (on && AugMove.SeedPending(player))
                full = true;
            if (on && EnsureRollTier(player, own))
                full = true;
            // the settings changed since this client last got every number: send them all again
            var sentRev = SentRev.GetValue(player, _ => new StrongBox<int>(rev - 1));
            if (sentRev.Value != rev)
                full = true;
            if (full)
                sentRev.Value = rev;
            var tierDone = own >= FirstTier && AugRoll.TierDone(player, cfg, own);
            var sentDone = SentTierDone.GetValue(player, _ => new StrongBox<bool>(tierDone));
            if (sentDone.Value != tierDone)
                full = true;
            sentDone.Value = tierDone;
            var sentTier = SentOwnTier.GetValue(player, _ => new StrongBox<int>(own));
            if (sentTier.Value != own)
                full = true;
            sentTier.Value = own;

            var pool = on && IsDripTier(own);
            // the kill roll (2026-11-28): mode 3, no value a kill; "kills per reward" 1 / 2 = the band odds (1 in N). T11-T14 have
            // no bands (band kills 0); T15+ send their two bands like the rewards did
            var rollAny = on && AugRoll.IsOn(row);
            var roll = pool && rollAny;
            var rollBands = rollAny && !pool;
            // the T11-T14 kill roll's kills count on their own (they use up no band): the card's count and pace read those
            var kills = (long)Math.Floor(roll ? WeekRollKills(player, cfg, own) : WeekKills(player, cfg, own));
            var values = new Dictionary<PropertyInt64, long> { [PropertyInt64.AugHuntWeekKills] = kills };
            var schools = row != null && row.Points > 0 && SchoolGems.GemsDropAt(cfg, own) && !AugMove.AwaitsMove(player);
            // the T15+ attack-skill pace: also with C/I/L full (owner 2026-11-30), only while a skill sits from the floor up to
            // under the ceiling (what AutoGain can grow)
            var skillsGrow = schools && !rollBands && SchoolGems.CanEarnAny(player, cfg, own);
            var sentGrow = SentSkillsGrow.GetValue(player, _ => new StrongBox<bool>(skillsGrow));
            if (sentGrow.Value != skillsGrow)
                full = true;
            sentGrow.Value = skillsGrow;
            // the T15+ kill roll past both bands rolls for the attack skills only (owner 2026-12-03): its odds go on the card only
            // while Roll would grant them (AugRoll.RollsPastBands: the tier not done and an attack skill still open)
            var rollsPast = rollBands && AugRoll.RollsPastBands(cfg, row, AugRoll.OpenMask(player, cfg, own), AugPool.Counters);
            var sentPast = SentRollsPastBands.GetValue(player, _ => new StrongBox<bool>(rollsPast));
            if (sentPast.Value != rollsPast)
                full = true;
            sentPast.Value = rollsPast;
            // Creature / Item / Life on a weekly pace of their own (owner 2026-12-04, 'cilpace'): the roll grows the attack skills
            // only, so with every one of them at the tier's end it adds nothing and its odds leave the card
            var rollIdle = rollBands && CilOnBands(row) && !AugRoll.AnySchoolOpen(AugRoll.OpenMask(player, cfg, own), AugPool.Counters);
            var sentIdle = SentRollIdle.GetValue(player, _ => new StrongBox<bool>(rollIdle));
            if (sentIdle.Value != rollIdle)
                full = true;
            sentIdle.Value = rollIdle;
            // the pool's need moves with every kill (and every luminance buy): sent each time, like the kill count
            if (pool)
                values[PropertyInt64.AugPoolNeed] = tierDone ? 0 : ToWire(AugPool.NeedLeft(player, cfg, own));   // C/I/L full: the tier is done
            if (full)
            {
                values[PropertyInt64.AugPoolMode] = rollAny ? 3 : pool ? 1 : on || schools ? 2 : 0;
                values[PropertyInt64.AugPoolTargetCreature] = own >= FirstTier ? DripCeiling(cfg, own, cfg.DripBaseCreature) : 0;
                values[PropertyInt64.AugPoolTargetItem] = own >= FirstTier ? DripCeiling(cfg, own, cfg.DripBaseItem) : 0;
                values[PropertyInt64.AugPoolTargetSchool] = pool || rollBands ? DripCeiling(cfg, own, cfg.DripBaseItem) : schools ? GemCeiling(cfg, own) : 0;
                values[PropertyInt64.AugPoolSchoolFloor] = !pool && !rollBands && schools ? GemFloor(cfg, own) : 0;   // the T15+ roll has no floor
                values[PropertyInt64.AugPoolEntryCreature] = own >= FirstTier ? DripEntry(cfg, own, cfg.DripBaseCreature) : 0;
                values[PropertyInt64.AugPoolEntryItem] = own >= FirstTier ? DripEntry(cfg, own, cfg.DripBaseItem) : 0;
                values[PropertyInt64.AugPoolTierValue] = pool ? ToWire(AugPool.TierValue(cfg, own)) : 0;
                values[PropertyInt64.AugRollAttackPermille] = rollAny ? ToWire(cfg.RollAttackShare * 1000) : 0;
                if (!pool)
                    values[PropertyInt64.AugPoolNeed] = 0;
                // C/I/L full: the pool takes no more kills (no value a kill, no ETA on the card)
                values[PropertyInt64.AugPoolValuePerKill1] = pool && !roll && !tierDone ? ToWire(AugPool.ValueOfRate(cfg, row, Rate1(row))) : 0;
                values[PropertyInt64.AugPoolValuePerKill2] = pool && !roll && !tierDone ? ToWire(AugPool.ValueOfRate(cfg, row, Rate2(row))) : 0;
                values[PropertyInt64.AugHuntKillsPerSchool1] = skillsGrow ? KillsPer(GemChance1(row)) : 0;
                values[PropertyInt64.AugHuntKillsPerSchool2] = skillsGrow ? KillsPer(GemChance2(row)) : 0;
                // past both weekly bands (owner 2026-12-03): the attack skills keep the second band's pace - kills per +1 per
                // school, or the T15+ kill roll's 1 in N (only a hit that picks an attack skill counts); 0 = they stop there too
                values[PropertyInt64.AugHuntSchoolsPastBands] = skillsGrow ? KillsPer(SkillChancePastBands(cfg, row))
                    : rollsPast ? ToWire(AugRoll.SkillOnlyOddsFor(cfg, row, false, double.PositiveInfinity)) : 0;
                var stored = player.GetProperty(PropertyInt64.TriuneWeekStart) ?? 0;
                values[PropertyInt64.AugHuntWeekResetAt] = ToUnix(NextResetUtc(cfg, stored, DateTime.UtcNow));
                // whole kills: a band end of 5.25 means kill 6 is the last at that band's odds (OddsFor reads kills BEFORE < end)
                values[PropertyInt64.AugHuntBand1Kills] = on && !roll ? ToWire(Math.Ceiling(Band1Kills(row))) : 0;
                values[PropertyInt64.AugHuntBand2Kills] = on && !roll ? ToWire(Math.Ceiling(Band1Kills(row) + Band2Kills(row))) : 0;
                // the random rolls are T15+ only: the pool tiers have none (the T11-T14 kill roll sends its 1 in N here)
                // C/I/L full: no chance left (the card shows the tier done)
                values[PropertyInt64.AugHuntKillsPerReward1] = tierDone ? 0 : rollAny ? (long)Math.Round(row.RollOdds) : on && !pool ? KillsPerReward(Rate1(row)) : 0;
                values[PropertyInt64.AugHuntKillsPerReward2] = tierDone ? 0 : rollBands ? (long)Math.Round(row.RollOdds2) : on && !pool ? KillsPerReward(Rate2(row)) : 0;
                // the kill roll with Creature / Item / Life on a weekly pace of their own (owner 2026-12-04, 'cilpace'): they take
                // rolls again (their rewards), and their band pace goes in its own two numbers (the roll's odds above then grow the
                // attack skills only); 0 = they ride the roll, or the tier is done
                var cilOwn = rollBands && CilOnBands(row) && !tierDone;
                values[PropertyInt64.AugHuntRollsPerSchool] = on && !pool && (!rollBands || CilOnBands(row)) ? row.Points : 0;
                values[PropertyInt64.AugHuntCilKillsPerReward1] = cilOwn ? KillsPerReward(Rate1(row)) : 0;
                values[PropertyInt64.AugHuntCilKillsPerReward2] = cilOwn ? KillsPerReward(Rate2(row)) : 0;
                if (rollIdle)
                {
                    values[PropertyInt64.AugHuntKillsPerReward1] = 0;
                    values[PropertyInt64.AugHuntKillsPerReward2] = 0;
                }
                values[PropertyInt64.AugRollTier] = player.GetProperty(PropertyInt64.AugRollTier) ?? 0;
                foreach (var s in DripSchools)
                    values[s.RollsProperty] = player.GetProperty(s.RollsProperty) ?? 0;
            }

            foreach (var (prop, v) in values)
            {
                // the roll counts and the roll tier are the real bookkeeping - written where they change; the rest is a copy
                if (prop != PropertyInt64.AugRollTier && Array.IndexOf(RollProps, prop) < 0)
                    player.SetProperty(prop, v);
                if (send)
                    player.Session?.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt64(player, prop, v));
            }

            // the eight aug counts the card draws: any that moved since this client last got it (a luminance buy, say)
            AugPool.SyncCounts(player, full, send);
        }

        // ---- text -------------------------------------------------------------------------------------------------------

        /// <summary>
        /// The next moment this player's count really starts again: the next boundary that is a new week for their stored start
        /// (after an admin moves the reset, the first new boundary can be too soon - IsNewWeek - and the one after it is theirs).
        /// <paramref name="storedStart"/> 0 = the server's next boundary. Callers pass the stored start even when the shown count is
        /// 0 (a tier rise zeroes the count, not the week); an old start is a new week at once and changes nothing.
        /// </summary>
        public static DateTime NextResetUtc(Config cfg, long storedStart, DateTime utcNow)
        {
            // a start that is no week any more (WeekKills' rule: a week or more from this week's start, either way) counts as none
            if (storedStart > 0 && IsNewWeek(storedStart, ToUnix(WeekStartUtc(cfg, utcNow))))
                storedStart = 0;
            var next = NextWeekStartUtc(cfg, utcNow);
            for (var i = 0; i < 3 && storedStart > 0 && !IsNewWeek(storedStart, ToUnix(next)); i++)
                next = NextWeekStartUtc(cfg, next);
            return next;
        }

        /// <summary>"Eastern" for "Eastern Standard Time", "UTC" for UTC - the zone as a player reads it.</summary>
        public static string ZoneShortName(string id)
        {
            id = id?.Trim() ?? "UTC";
            foreach (var tail in new[] { " Standard Time", " Daylight Time" })
                if (id.EndsWith(tail, StringComparison.OrdinalIgnoreCase))
                    return id.Substring(0, id.Length - tail.Length);
            return id;
        }

        /// <summary>"2 days 4 hours", "1 day", "3 hours 12 minutes", "8 minutes". Pure, tested.</summary>
        public static string LeftText(TimeSpan left)
        {
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            static string Part(int n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")}";
            if (left.TotalDays >= 1)
                return left.Hours > 0 ? $"{Part((int)left.TotalDays, "day")} {Part(left.Hours, "hour")}" : Part((int)left.TotalDays, "day");
            if (left.TotalHours >= 1)
                return left.Minutes > 0 ? $"{Part((int)left.TotalHours, "hour")} {Part(left.Minutes, "minute")}" : Part((int)left.TotalHours, "hour");
            return Part(Math.Max(1, (int)Math.Ceiling(left.TotalMinutes)), "minute");
        }

        /// <summary>"Friday 12:00 Eastern, in 2 days 4 hours" - the next reset in the configured zone (for this player's stored
        /// week, if given).</summary>
        public static string NextResetText(Config cfg, long storedStart = 0)
        {
            var (when, left) = NextResetParts(cfg, storedStart);
            return $"{when}, in {left}";
        }

        private static (string When, string Left) NextResetParts(Config cfg, long storedStart)
        {
            var now = DateTime.UtcNow;
            var next = NextResetUtc(cfg, storedStart, now);
            var local = TimeZoneInfo.ConvertTimeFromUtc(next, ResetZone(cfg));
            // the zone the week really turns in (an unknown id falls back to UTC - show UTC, not the bad id)
            return ($"{local.ToString("dddd H:mm", CultureInfo.InvariantCulture)} {ZoneShortName(ResetZone(cfg).Id)}", LeftText(next - now));
        }

        /// <summary>"1 reward per 134 kills", or "no rewards" for a band that pays nothing (never "1 reward per 0 kills").</summary>
        public static string RewardPace(double pointRate)
        {
            var k = KillsPerReward(pointRate);
            return k > 0 ? $"1 reward per {k:N0} kills" : "no rewards";
        }

        /// <summary>
        /// One line on a T15+ tier's Creature / Item / Life pace (owner 2026-12-04, '/zonecontrol triune cilpace'): on the kill
        /// roll with the attack skills, or a weekly pace of their own - the weeks around the clock at the ceiling (the quickest a
        /// tier can be finished) and at the floor, the rewards a week (all three, and each one's average), and each band's kills
        /// per reward. Plain ASCII, invariant numbers. Pure, tested.
        /// </summary>
        public static string CilPaceText(TriuneTierRow r)
        {
            if (r == null)
                return "";
            if (IsDripTier(r.Tier) && !AugRoll.IsOn(r))
                return FormattableString.Invariant($"T{r.Tier} Creature / Item / Life: in the aug pool with the attack skills - no pace of their own here.");
            if (AugRoll.IsOn(r) && !CilOnBands(r))
                return FormattableString.Invariant($"T{r.Tier} Creature / Item / Life: on the kill roll with the attack skills (1 in {r.RollOdds:N0}")
                    + (IsDripTier(r.Tier) || !(r.RollOdds2 >= 1) ? "" : FormattableString.Invariant($", then 1 in {r.RollOdds2:N0}"))
                    + (IsDripTier(r.Tier) ? ") - no weekly pace of their own here." : FormattableString.Invariant($") - no pace of their own ('cilpace {r.Tier} <weeks>' sets one)."));
            static string Pace(double rate)
            {
                var k = KillsPerReward(rate);
                return k > 0 ? FormattableString.Invariant($"1 reward per {k:N0} kills") : "no rewards";
            }
            var b1 = Band1Kills(r);
            var b2 = b1 + Band2Kills(r);
            // a week at the ceiling pace or more: the rewards in all are capped; each picks one of the three at random, so one aug
            // can get a little more or less than its average share in a week (CodeRabbit #660)
            var perWeek = r.FastWeeks > 0 ? r.Points / r.FastWeeks : 0.0;
            return FormattableString.Invariant($"T{r.Tier} Creature / Item / Life ")
                + (AugRoll.IsOn(r) ? "(own pace; the kill roll grows the attack skills only)" : "(weekly rewards)")
                + FormattableString.Invariant($": {r.Points:N0} each in the tier; up to {perWeek * DripSchools.Length:0.#} rewards a week in all, about {perWeek:0.#} each;")
                + FormattableString.Invariant($" around the clock at {r.CeilingKph:0.#} kph or more {r.FastWeeks:0.#} wk ({r.FastWeeks / WeeksPerMonth:0.0} months),")
                + FormattableString.Invariant($" at {r.FloorKph:0.#} kph {r.SlowWeeks:0.#} wk ({r.SlowWeeks / WeeksPerMonth:0.0} months);")
                + FormattableString.Invariant($" {Pace(Rate1(r))} to {b1:N0} kills a week, then {Pace(Rate2(r))} to {b2:N0}.");
        }

        /// <summary>One kill per point, rounded: "403".</summary>
        public static string KillsPerPoint(double rate) => rate > 0 ? Math.Round(1.0 / rate).ToString("N0", CultureInfo.InvariantCulture) : "-";

        /// <summary>"Creature 6,312 of 6,500", or "Creature 6,500 (full)" once nothing more can be earned there this tier
        /// (a school bought to the luminance cap can already sit past where the tier ends).</summary>
        internal static string SoFar(string school, long count, long end)
            => count >= end ? $"{school} {N0(count)} (full)" : $"{school} {N0(count)} of {N0(end)}";

        /// <summary>A count for /aug's progress lines: grouped with ',' whatever the server's culture (the client draws only
        /// ASCII - CodeRabbit #662).</summary>
        private static string N0(long n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// One aug in "This tier so far" with the gems the player carries: its applied <paramref name="count"/> against the tier's
        /// <paramref name="end"/>, and when carried gems still add to it (<paramref name="withGems"/> = the count once they are
        /// used, AugGems.EarnCounts) how much, and whether that fills the tier - they already count toward its end, so kills stop
        /// rolling for an aug they fill (CodeRabbit #662). Pure, tested.
        /// </summary>
        internal static string SoFarWithGems(string school, long count, long withGems, long end)
        {
            if (count >= end || withGems <= count)
                return SoFar(school, count, end);
            return $"{school} {N0(count)} of {N0(end)} (+{N0(withGems - count)} in your gems{(withGems >= end ? ": full" : "")})";
        }

        /// <summary>"This tier so far" for a weekly-reward tier's Creature, Item and Life: applied counts against their ends, with
        /// the player's own carried gems that still add shown apart (SoFarWithGems, CodeRabbit #662).</summary>
        internal static string DripSoFarLine(Player player, Config cfg, int tier)
        {
            var withGems = AugGems.EarnCounts(player, cfg);
            return string.Join(", ", DripSchools.Select(s =>
            {
                var count = s.Count(player);
                var i = AugGems.CounterOf(s.AugProperty);
                return SoFarWithGems(s.Name, count, i >= 0 ? withGems[i] : count, DripCeiling(cfg, tier, s));
            }));
        }

        /// <summary>"This tier so far" for /aug: every aug's applied count against the tier's end, with the player's own carried
        /// gems that still add shown apart (SoFarWithGems).</summary>
        internal static string SoFarLine(Player player, Config cfg, int tier)
        {
            var counters = AugPool.Counters;
            var withGems = AugGems.EarnCounts(player, cfg);
            return string.Join(", ", counters.Select((c, i) => SoFarWithGems(c.Name, c.Power(player), withGems[i], AugPool.Target(cfg, tier, c))));
        }

        /// <summary>
        /// Whether /aug shows the hunting-rewards block (StatusLines), owner 2026-12-11: only in the T11+ lands, where kills earn
        /// it (<paramref name="inEndgameZone"/>: ZoneControlManager.InEndgameZone). In a town or anywhere below T11 the block was
        /// noise in every /aug, the client mods' timed ones included. "/aug all" shows it anywhere. Pure, tested.
        /// </summary>
        public static bool ShowStatusLines(bool inEndgameZone, string[] parameters)
            => inEndgameZone
                || (parameters != null && parameters.Length > 0 && string.Equals(parameters[0]?.Trim(), "all", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The "Hunting rewards this week" block of /aug (owner-trimmed 2026-11-22), shown only in the T11+ lands or with
        /// "/aug all" (ShowStatusLines). Example at T15:
        ///   Hunting rewards this week:
        ///     Each reward adds 1 to Creature, Item or Life at random. Attack school gems drop on their own
        ///     Kills this week: 12,400
        ///       First 33,600 kills:    1 reward per 134 kills   &lt;- you are here (21,200 kills left)
        ///       After 33,600 kills:    1 reward per 269 kills
        ///       Beyond 67,200 kills:   no rewards until the week resets (attack skills keep growing)
        ///     Week resets Friday 12:00 Eastern (in 2 days 4 hours).
        ///     This tier so far: Creature 6,312 of 6,500, Item 4,298 of 4,500, Life 4,305 of 4,500.
        /// </summary>
        public static List<string> StatusLines(Player player)
        {
            var cfg = Current;
            var lines = new List<string>();
            var own = TierRewardScale.OwnTier(player);
            var row = own >= FirstTier ? cfg.Tiers.FirstOrDefault(r => r.Tier == own) : null;
            var on = row != null && row.Points > 0 && RewardsOn(cfg, own);
            var gems = row != null && row.Points > 0 && SchoolGems.GemsDropAt(cfg, own);

            if (own < FirstTier)
            {
                lines.Add("Hunting rewards: they start once you can fight in the T11 lands.");
                return lines;
            }
            if (!on && !gems)
            {
                lines.Add("Hunting rewards: none in these lands right now.");
                return lines;
            }
            if (AugMove.AwaitsMove(player))
            {
                lines.Add("Hunting rewards: paused for now - your augmentations are being brought up to date.");
                return lines;
            }

            var pool = on && IsDripTier(own);
            // a kill roll tier with Creature / Item / Life full (Enlightenment holds the player here): no chance left, no odds
            if (on && AugRoll.IsOn(row) && AugRoll.TierDone(player, cfg, own))
            {
                // full only once the gems the player carries are used: say so, the counts below are still the applied ones
                // (CodeRabbit #662)
                lines.Add(AugGems.CilFullWithoutGems(player, cfg, own)
                    ? "Hunting rewards: none here - Creature, Item and Life are full for this tier."
                    : "Hunting rewards: none here - the gems you carry fill Creature, Item and Life for this tier (/usegems uses them).");
                lines.Add($"  This tier so far: {SoFarLine(player, cfg, own)}.");
                return lines;
            }
            // the T11-T14 kill roll (2026-11-28): one chance a kill, no week
            if (pool && AugRoll.IsOn(row))
            {
                lines.Add("Hunting rewards:");
                lines.Add($"  Each kill here has a 1 in {row.RollOdds:N0} chance to add 1 to one of your eight augmentations{RollPickNote(cfg)}. No weekly limit.");
                lines.Add($"  This tier so far: {SoFarLine(player, cfg, own)}."
                    + TierEndNote(player, cfg, own));
                return lines;
            }
            // a T15+ roll tier with Creature / Item / Life on their own weekly pace (owner 2026-12-04, 'cilpace'): the band
            // rewards for them, the roll for the attack skills only
            if (on && CilOnBands(row))
            {
                var wkC = WeekKills(player, cfg, own);
                var c1 = Math.Ceiling(Band1Kills(row));   // whole kills (the same ends the card shows)
                var c2 = Math.Ceiling(Band1Kills(row) + Band2Kills(row));
                var openC = AugRoll.OpenMask(player, cfg, own);
                var pastC = AugRoll.RollsPastBands(cfg, row, openC, AugPool.Counters);
                // every attack skill at the tier's end: the roll adds nothing here any more (Roll's own skills-only check)
                var skillsC = AugRoll.AnySchoolOpen(openC, AugPool.Counters);
                lines.Add("Hunting rewards this week:");
                lines.Add("  Each reward adds 1 to Creature, Item or Life at random. Attack skills grow on the kill roll: a hit that picks Creature, Item or Life adds nothing.");
                lines.Add($"  Kills this week: {wkC:N0}");
                // the roll's 1 in N is per kill: a hit then picks one aug and adds only when that is an attack skill
                lines.Add($"    First {c1:N0} kills:    {RewardPace(Rate1(row))}; attack skills: "
                    + (!skillsC ? "full for this tier" : $"a 1 in {row.RollOdds:N0} roll a kill") + Here(wkC < c1, c1 - wkC));
                lines.Add($"    After {c1:N0} kills:    {RewardPace(Rate2(row))}; attack skills: "
                    + (!skillsC ? "full for this tier" : row.RollOdds2 >= 1 ? $"a 1 in {row.RollOdds2:N0} roll a kill" : "nothing") + Here(wkC >= c1 && wkC < c2, c2 - wkC));
                lines.Add($"    Beyond {c2:N0} kills:   no rewards until the week resets; attack skills: "
                    + (!skillsC ? "full for this tier" : pastC ? $"the same 1 in {row.RollOdds2:N0} roll a kill" : "nothing") + Here(wkC >= c2, 0));
                var startC = player.GetProperty(PropertyInt64.TriuneWeekStart) ?? 0;
                var (whenC, leftC) = NextResetParts(cfg, startC);
                lines.Add($"  Week resets {whenC} (in {leftC}).");
                lines.Add($"  This tier so far: {SoFarLine(player, cfg, own)}."
                    + TierEndNote(player, cfg, own));
                return lines;
            }
            // the T15+ kill roll (2026-11-28 step 2): the same roll inside the two weekly bands, no attack-skill floor
            if (on && AugRoll.IsOn(row))
            {
                var wk = WeekKills(player, cfg, own);
                var r1 = Math.Ceiling(Band1Kills(row));   // whole kills (the same ends the card shows)
                var r2 = Math.Ceiling(Band1Kills(row) + Band2Kills(row));
                var second = row.RollOdds2 >= 1;
                lines.Add("Hunting rewards this week:");
                lines.Add($"  Each kill can add 1 to one of your eight augmentations{RollPickNote(cfg)}.");
                lines.Add($"  Kills this week: {wk:N0}");
                lines.Add($"    First {r1:N0} kills:    a 1 in {row.RollOdds:N0} chance each{Here(wk < r1, r1 - wk)}");
                if (second)
                {
                    lines.Add($"    After {r1:N0} kills:    a 1 in {row.RollOdds2:N0} chance each{Here(wk >= r1 && wk < r2, r2 - wk)}");
                    // past both bands (owner 2026-12-03): the same roll goes on, but only a hit that picks an attack skill adds
                    var skillsPast = AugRoll.RollsPastBands(cfg, row, AugRoll.OpenMask(player, cfg, own), AugPool.Counters);
                    lines.Add($"    Beyond {r2:N0} kills:   "
                        + (skillsPast ? $"the same 1 in {row.RollOdds2:N0}, attack skills only (Creature, Item and Life wait for the reset)" : "nothing until the week resets")
                        + Here(wk >= r2, 0));
                }
                else
                    lines.Add($"    Beyond {r1:N0} kills:   nothing until the week resets{Here(wk >= r1, 0)}");
                var start = player.GetProperty(PropertyInt64.TriuneWeekStart) ?? 0;
                var (whenR, leftR) = NextResetParts(cfg, start);
                lines.Add($"  Week resets {whenR} (in {leftR}).");
                lines.Add($"  This tier so far: {SoFarLine(player, cfg, own)}."
                    + TierEndNote(player, cfg, own));
                return lines;
            }
            var schoolLine = cfg.GemsAsLoot ? "Attack skill gems drop on their own." : "Attack skills grow on their own.";
            lines.Add("Hunting rewards this week:");
            lines.Add(pool ? "  Your kills grow Creature, Item, Life and the five attack skills (War, Void, Melee, Missile, Summon) together, the ones furthest from the next tier the most. Kills stop adding once Creature, Item and Life are full."
                : on && gems ? "  Each reward adds 1 to Creature, Item or Life at random. " + schoolLine
                : on ? "  Each reward adds 1 to Creature, Item or Life at random."
                : "  " + schoolLine);

            var kills = WeekKills(player, cfg, own);
            var b1 = Math.Ceiling(Band1Kills(row));   // whole kills (the same ends the card shows)
            var b2 = Math.Ceiling(Band1Kills(row) + Band2Kills(row));
            lines.Add($"  Kills this week: {kills:N0}");
            if (pool)
            {
                lines.Add($"    First {b1:N0} kills:    full pace{Here(kills < b1, b1 - kills)}");
                lines.Add($"    After {b1:N0} kills:    {PoolPace(Rate1(row), Rate2(row))}{Here(kills >= b1 && kills < b2, b2 - kills)}");
                lines.Add($"    Beyond {b2:N0} kills:   nothing until the week resets{Here(kills >= b2, 0)}");
            }
            else if (on)
            {
                lines.Add($"    First {b1:N0} kills:    {RewardPace(Rate1(row))}{Here(kills < b1, b1 - kills)}");
                lines.Add($"    After {b1:N0} kills:    {RewardPace(Rate2(row))}{Here(kills >= b1 && kills < b2, b2 - kills)}");
                // the rewards stop there; the attack skills keep the second band's pace (owner 2026-12-03) unless 'skillstop' is on
                var skillsPast = gems && SkillChancePastBands(cfg, row) > 0 && SchoolGems.CanEarnAny(player, cfg, own);
                lines.Add($"    Beyond {b2:N0} kills:   no rewards until the week resets"
                    + (!skillsPast ? "" : cfg.GemsAsLoot ? " (attack skill gems keep dropping)" : " (attack skills keep growing)")
                    + Here(kills >= b2, 0));
            }
            var storedStart = player.GetProperty(PropertyInt64.TriuneWeekStart) ?? 0;
            var (when, left) = NextResetParts(cfg, storedStart);
            lines.Add($"  Week resets {when} (in {left}).");

            // each school's count against where this tier ends (owner 2026-11-22): always true, also after the own tier changed
            // and came back (the roll counts restart then, so "312 of 500 rolls" would read as 0 of 500 with only 188 to go)
            if (pool)
                lines.Add($"  This tier so far: {SoFarLine(player, cfg, own)}."
                    + TierEndNote(player, cfg, own));
            else if (on)
                lines.Add($"  This tier so far: {DripSoFarLine(player, cfg, own)}."
                    + (RollsDone(player, row) ? " This tier's rewards are all used." : ""));
            if (!pool && gems)
            {
                var floor = GemFloor(cfg, own);
                var ceiling = GemCeiling(cfg, own);
                lines.Add($"  Attack skills ({floor:N0} needed to grow here): {string.Join(", ", SchoolGems.Schools.Select(sc => SchoolSoFar(sc.Name, SchoolGems.Power(player, sc), floor, ceiling)))}."
                    + (!AugRoll.TierDone(player, cfg, own) ? ""
                        : SchoolGems.CanEarnAny(player, cfg, own) ? " Creature, Item and Life are full for this tier; attack skills still grow here."
                        : " Creature, Item and Life are full for this tier."));
            }

            return lines;
        }

        /// <summary>"two-thirds pace" etc. for the pool's second band, against the first.</summary>
        internal static string PoolPace(double rate1, double rate2)
        {
            if (!(rate2 > 0))
                return "nothing until the week resets";
            if (!(rate1 > 0))
                return "full pace";
            // band 2 may be set faster than band 1 too: "full pace" only when they are (about) the same
            var share = rate2 / rate1;
            return Math.Abs(share - 1) < 0.01 ? "full pace" : $"{Math.Round(share * 100):0} percent pace";
        }

        /// <summary>"War 4,120 of 4,500", "War 4,500 (full)", or "War 2,000 (below 4,000)".</summary>
        internal static string SchoolSoFar(string school, long count, long floor, long ceiling)
            => count < floor ? $"{school} {N0(count)} (below {N0(floor)})" : SoFar(school, count, ceiling);

        private static string Here(bool here, double left) => !here ? "" : left > 0 ? $"   <- you are here ({left:N0} kills left)" : "   <- you are here";
    }
}
