using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>
    /// The kill roll (owner 2026-11-28). T11-T14: replaces the weekly-band aug pool on a tier whose row has RollOdds set.
    /// T15+ (step 2, same night: "Starting at T15 and beyond, we remove the floor"): the same roll replaces the Creature / Item /
    /// Life rewards and the attack-school gains (no 4,000 floor), inside the tier's two weekly kill bands (RollOdds, then
    /// RollOdds2) - the bands keep each tier at 6-8 weeks; a player who skipped buying skills climbs slower while
    /// the 80% catches those skills up (the owner's penalty), and no spec is locked in. Past both bands (owner 2026-12-03: "remove
    /// the stop on schools only, not the slowdown, just the hard stop") the RollOdds2 roll goes on for the attack skills only -
    /// a hit that picks Creature / Item / Life is lost, so each skill keeps its band-2 chance and Creature / Item / Life still stop
    /// (SkillOnlyOddsFor; '/zonecontrol triune skillstop on' or 'rollattack 0' = nothing past the bands, as before).
    ///   - each own-tier kill (top damager, the same kills the pool counts) has a 1 in RollOdds chance to add +1 to ONE of the
    ///     eight augs - no weekly bands, no weekly limit;
    ///   - the pick is weighted to the attack skills (War / Void / Melee / Missile and, since 2026-12-14, Summon share
    ///     Config.RollAttackShare, default 80%, evenly) over Creature / Item / Life (the rest, evenly);
    ///   - every aug still stops at the tier's end (AugPool.Target = the next tier's gate); a pick that lands on an aug at its
    ///     end re-rolls among those still under it (owner 2026-11-28: "Re-roll to uncapped"); all eight there = nothing;
    ///   - a safety cap: only the first Config.RollMaxPerHour own-tier kills each clock hour roll (0 = no cap). Not a balance
    ///     dial - the norm (350-650 kph) never reaches the default 1,000.
    /// Plan behind the numbers: C:\AI\Tier_Progression_Scripts\lum_free25_skills_warprice_2026-11-28.js (flat 25% free, 7 months).
    /// </summary>
    public static class AugRoll
    {
        public const double MaxOdds = 10_000_000;
        public const int MaxPerHourLimit = 1_000_000;

        /// <summary>Is the kill roll on for this tier row (instead of the T11-T14 pool / the T15+ rewards and school gains)?</summary>
        public static bool IsOn(TriuneTierRow row) => row != null && row.RollOdds >= 1;

        // ---- pure rules (tested) ----------------------------------------------------------------------------------------

        /// <summary>A stored odds value: 0 = off, else a whole 1 .. MaxOdds (NaN / Infinity / negative = off, below 1 = 1;
        /// rounded, so the chat, the card and the roll all show and use the same "1 in N").</summary>
        public static double CleanOdds(double odds) => !double.IsFinite(odds) || odds <= 0 ? 0 : Math.Round(Math.Clamp(odds, 1, MaxOdds));

        /// <summary>
        /// The odds for the next kill. T11-T14 (<paramref name="noBands"/>): always the row's odds. T15+ (step 2, owner
        /// 2026-11-28): the week's count BEFORE this kill picks the band - the first FloorKph x 168 kills roll at RollOdds, the
        /// next (CeilingKph - FloorKph) x 168 at RollOdds2, past that nothing (0; the attack skills go on there at SkillOnlyOddsFor).
        /// </summary>
        public static double OddsFor(TriuneTierRow row, bool noBands, double killsBefore)
        {
            if (!IsOn(row))
                return 0;
            if (noBands)
                return row.RollOdds;
            var b1 = TriuneEarning.Band1Kills(row);
            if (killsBefore < b1)
                return row.RollOdds;
            return killsBefore < b1 + TriuneEarning.Band2Kills(row) ? row.RollOdds2 : 0;
        }

        /// <summary>
        /// T15+ past both weekly bands (owner 2026-12-03): the odds of the skills-only roll for the next kill - the second band's
        /// odds (RollOdds2) once the week's count BEFORE this kill has passed both bands, where OddsFor gives 0. Only a hit that
        /// picks an attack skill counts (PickSkillOnly), so each skill keeps its band-2 chance and Creature / Item / Life keep the
        /// weekly stop. 0 inside the bands, on T11-T14 (<paramref name="noBands"/>), with the roll off or no band-2 odds, with
        /// 'skillstop on' (Config.SkillsStopWeekly), and with 'rollattack 0': the attack skills then weigh nothing in the pick
        /// while Creature, Item or Life is open, and with all three full the tier is done (CilDone), so no hit could add.
        /// </summary>
        public static double SkillOnlyOddsFor(TriuneEarning.Config cfg, TriuneTierRow row, bool noBands, double killsBefore)
        {
            if (noBands || !IsOn(row) || cfg == null || cfg.SkillsStopWeekly || !(cfg.RollAttackShare > 0) || !(row.RollOdds2 >= 1))
                return 0;
            return killsBefore >= TriuneEarning.Band1Kills(row) + TriuneEarning.Band2Kills(row) ? row.RollOdds2 : 0;
        }

        /// <summary>Does a uniform <paramref name="roll"/> in [0, 1) hit a 1 in <paramref name="odds"/> chance?</summary>
        public static bool Hits(double roll, double odds) => odds >= 1 && double.IsFinite(odds) && roll >= 0 && roll * odds < 1;

        /// <summary>One counter's pick weight: the attack share split over the attack skills, the rest over the others.</summary>
        public static double Weight(AugPool.Counter[] counters, int i, double attackShare)
        {
            var attack = 0;
            foreach (var c in counters)
                if (c.IsSchool) attack++;
            var others = counters.Length - attack;
            attackShare = Math.Clamp(double.IsFinite(attackShare) ? attackShare : 0.8, 0, 1);
            if (counters[i].IsSchool)
                return attack > 0 ? attackShare / attack : 0;
            return others > 0 ? (1 - attackShare) / others : 0;
        }

        /// <summary>
        /// The aug a hit goes to: a uniform <paramref name="roll"/> in [0, 1) over the weights of the counters still OPEN (under
        /// the tier's end) - the re-roll to uncapped, done as one pick. -1 when none is open. When every open counter has weight 0
        /// (a 0% or 100% share leaving only the other group open) the open ones share evenly, so a hit is never lost while any
        /// aug can still grow.
        /// </summary>
        public static int Pick(double roll, bool[] open, AugPool.Counter[] counters, double attackShare)
        {
            var total = 0.0;
            var openCount = 0;
            for (var i = 0; i < counters.Length; i++)
                if (open[i]) { total += Weight(counters, i, attackShare); openCount++; }
            if (openCount == 0)
                return -1;
            roll = Math.Clamp(double.IsFinite(roll) ? roll : 0, 0, 1);
            var even = !(total > 0);
            var x = roll * (even ? openCount : total);
            var last = -1;
            for (var i = 0; i < counters.Length; i++)
            {
                if (!open[i]) continue;
                last = i;
                x -= even ? 1 : Weight(counters, i, attackShare);
                if (x < 0) return i;
            }
            return last;   // a roll at the very top edge (floating point)
        }

        /// <summary>
        /// The aug a skills-only hit goes to (past the T15+ week's bands, SkillOnlyOddsFor; and every hit on a tier whose Creature /
        /// Item / Life earn on a weekly pace of their own, TriuneEarning.CilOnBands): the usual pick over the open augs (Pick), kept
        /// only when it lands on an attack skill; -1 = lost (a Creature / Item / Life pick, or nothing open). No re-roll onto the
        /// skills: each open skill keeps exactly the share it has in the full roll.
        /// </summary>
        public static int PickSkillOnly(double roll, bool[] open, AugPool.Counter[] counters, double attackShare)
        {
            var pick = Pick(roll, open, counters, attackShare);
            return pick >= 0 && counters[pick].IsSchool ? pick : -1;
        }

        /// <summary>True when at least one attack skill is still OPEN (under the tier's end).</summary>
        public static bool AnySchoolOpen(bool[] open, AugPool.Counter[] counters)
        {
            for (var i = 0; i < counters.Length; i++)
                if (open[i] && counters[i].IsSchool)
                    return true;
            return false;
        }

        /// <summary>
        /// Does the T15+ kill roll still roll past both weekly bands for these augs (owner 2026-12-03)? Only with odds there
        /// (SkillOnlyOddsFor), the tier not done (Roll stops once Creature / Item / Life are full, CilDone) and an attack skill
        /// still open (Roll's skills-only check). /aug, the band-end chat line and the client card offer those odds only then.
        /// Pure; <paramref name="open"/> in the order of <paramref name="counters"/> (OpenMask).
        /// </summary>
        public static bool RollsPastBands(TriuneEarning.Config cfg, TriuneTierRow row, bool[] open, AugPool.Counter[] counters)
            => row != null && SkillOnlyOddsFor(cfg, row, TriuneEarning.IsDripTier(row.Tier), double.PositiveInfinity) >= 1
                && !CilDone(open, counters) && AnySchoolOpen(open, counters);

        /// <summary>
        /// Which counters are still OPEN: under this tier's end (count below target). Pure; the same order as
        /// <paramref name="counts"/> and <paramref name="targets"/> (AugPool.Counters).
        /// </summary>
        public static bool[] OpenMask(long[] counts, long[] targets)
        {
            var open = new bool[counts.Length];
            for (var i = 0; i < counts.Length; i++)
                open[i] = counts[i] < targets[i];
            return open;
        }

        /// <summary>The player's open counters at this tier (each aug's count against AugPool.Target). While gems drop ('gemloot
        /// on') the count holds the player's own carried gems and this kill's <paramref name="drop"/> so far (AugGems.EarnCounts).</summary>
        public static bool[] OpenMask(Player player, TriuneEarning.Config cfg, int tier, AugGems.Drop drop = null)
        {
            var counters = AugPool.Counters;
            return OpenMask(AugGems.EarnCounts(player, cfg, drop), counters.Select(c => AugPool.Target(cfg, tier, c)).ToArray());
        }

        /// <summary>
        /// True when Creature, Item and Life are all at this tier's end (none open). The roll then stops (owner 2026-11-29: "a
        /// player that has 6k/4k/4k C/I/L in T15 can no longer drop down to farm skill augs"). Normally the player is already the
        /// next tier by then; a player held back only by Enlightenment (TierHitGate.RewardTier) would otherwise get every hit
        /// re-rolled onto the attack skills.
        /// </summary>
        public static bool CilDone(bool[] open, AugPool.Counter[] counters)
        {
            for (var i = 0; i < counters.Length; i++)
                if (open[i] && !counters[i].IsSchool)
                    return false;
            return true;
        }

        /// <summary>
        /// The tier is done for this player: Creature, Item and Life at its end (CilDone - also true when all eight are). Kills
        /// here then add nothing - no kill roll, no T11-T14 pool share, no T15+ attack-skill gain or gem (owner 2026-11-29).
        /// </summary>
        public static bool TierDone(Player player, TriuneEarning.Config cfg, int tier, AugGems.Drop drop = null) => CilDone(OpenMask(player, cfg, tier, drop), AugPool.Counters);

        /// <summary>The clock hour (UTC) a moment falls in.</summary>
        public static long HourOf(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds() / 3600;

        // ---- the hourly safety cap (per character, kept in memory: a server restart starts every hour again) -------------

        private static readonly ConcurrentDictionary<uint, (long Hour, int Count)> HourKills = new();
        private static long _prunedHour;

        /// <summary>Takes one of this hour's roll slots; false once <paramref name="maxPerHour"/> kills already rolled this hour.</summary>
        public static bool TakeHourSlot(uint guid, int maxPerHour, DateTime utcNow)
        {
            if (maxPerHour <= 0)
                return true;
            var hour = HourOf(utcNow);
            // once an hour: forget the characters that rolled two or more hours ago (logged off, moved on), so the map never
            // grows. The previous hour stays: a clock put back one hour still finds its slots taken
            if (Interlocked.Exchange(ref _prunedHour, hour) != hour)
                foreach (var kv in HourKills)
                    if (kv.Value.Hour < hour - 1)
                        HourKills.TryRemove(kv);   // only if unchanged since read: a slot taken this hour stays
            var allowed = false;
            HourKills.AddOrUpdate(guid,
                _ => { allowed = true; return (hour, 1); },
                (_, have) =>
                {
                    // an older hour - or a stored hour more than one ahead (the clock ran far forward, then was put right): a fresh
                    // start, or the player would roll nothing until real time caught up
                    if (have.Hour < hour || have.Hour > hour + 1) { allowed = true; return (hour, 1); }
                    // the same hour, or the clock stepped back up to an hour: count against the stored (later) hour, never a fresh start
                    if (have.Count < maxPerHour) { allowed = true; return (have.Hour, have.Count + 1); }
                    allowed = false;
                    return have;
                });
            return allowed;
        }

        /// <summary>Kills that rolled this hour (tests).</summary>
        public static int HourCount(uint guid, DateTime utcNow) => HourKills.TryGetValue(guid, out var v) && v.Hour == HourOf(utcNow) ? v.Count : 0;

        /// <summary>Tests only: forget the hourly counts.</summary>
        public static void ClearHourCounts() => HourKills.Clear();

        // ---- the player (player thread) ---------------------------------------------------------------------------------

        /// <summary>One own-tier kill on a roll tier at <paramref name="odds"/> (OddsFor): the hourly cap, the chance, the pick,
        /// +1 onto the aug and one chat line. Odds below 1 roll nothing. <paramref name="skillsOnly"/> (a T15+ kill past the week's
        /// bands, at SkillOnlyOddsFor; or any kill on a tier whose Creature / Item / Life earn on a weekly pace of their own,
        /// TriuneEarning.CilOnBands, owner 2026-12-04): only a pick that lands on an attack skill adds (PickSkillOnly). With
        /// 'gemloot on' (<paramref name="drop"/> given, owner 2026-12-04) the hit drops a gem of the picked aug instead of the +1,
        /// and the open augs are read with the player's carried gems counted.</summary>
        public static void Roll(Player player, TriuneEarning.Config cfg, int tier, TriuneTierRow row, double odds, bool skillsOnly = false, AugGems.Drop drop = null)
        {
            if (!IsOn(row) || !(odds >= 1))
                return;

            var counters = AugPool.Counters;
            var open = OpenMask(player, cfg, tier, drop);
            if (CilDone(open, counters))
                return;   // Creature / Item / Life at the tier's end (or all eight): the tier is done, the attack skills are never
                          // farmed here (and no hour slot used)
            if (skillsOnly && !AnySchoolOpen(open, counters))
                return;   // past the week's bands only the attack skills can gain: all five at the tier's end = nothing (no hour slot)

            if (!TakeHourSlot(player.Guid.Full, cfg.RollMaxPerHour, DateTime.UtcNow))
                return;
            if (!Hits(ThreadSafeRandom.Next(0.0f, 1.0f), odds))
                return;

            var pickRoll = ThreadSafeRandom.Next(0.0f, 1.0f);
            var pick = skillsOnly ? PickSkillOnly(pickRoll, open, counters, cfg.RollAttackShare) : Pick(pickRoll, open, counters, cfg.RollAttackShare);
            if (pick < 0)
                return;

            if (drop != null)
            {
                drop.Add(pick);   // a gem for the corpse instead of the +1
                return;
            }

            var c = counters[pick];
            var stored = (player.GetProperty(c.AugProperty) ?? 0) + 1;
            player.SetProperty(c.AugProperty, stored);
            AugPool.SendCount(player, c.AugProperty, stored);
            player.SendMessage($"Your {c.Name} augmentations grow to {stored:N0}.", ChatMessageType.Broadcast);
        }
    }
}
