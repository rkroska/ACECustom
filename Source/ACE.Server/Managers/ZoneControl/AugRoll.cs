using System;
using System.Collections.Concurrent;
using System.Globalization;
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
    /// their share of the hits catches those skills up (the owner's penalty), and no spec is locked in. Past both bands (owner
    /// 2026-12-03: "remove the stop on schools only, not the slowdown, just the hard stop") the RollOdds2 roll goes on for the
    /// schools only - a hit that picks Creature / Item / Life is lost, so each school keeps its band-2 chance and Creature /
    /// Item / Life still stop (SkillOnlyOddsFor; '/zonecontrol triune skillstop on' = nothing past the bands, as before).
    ///   - each own-tier kill (top damager, the same kills the pool counts) has a 1 in RollOdds chance to add +1 to ONE of the
    ///     eight augs (Summon is the eighth since 2026-12-03, a school like War / Void / Melee / Missile) - no weekly bands, no
    ///     weekly limit;
    ///   - the pick is weighted by price (owner 2026-12-03: "create a weight system for the augs based on how much lum it would
    ///     cost the player to increase it", "I want the cheaper augs to drop more often but not over shadow the other augs that
    ///     would be more expensive to raise"): each aug still under the tier's end weighs from CheapWeight (2, the cheapest one
    ///     to raise with luminance) down to DearWeight (1, the dearest), by the luminance price of its next +1 (CostWeights). The
    ///     80 / 20 attack-skill share of 2026-11-28 ('rollattack', Config.RollAttackShare) is retired;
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
        /// next (CeilingKph - FloorKph) x 168 at RollOdds2, past that nothing (0; the schools go on there at SkillOnlyOddsFor).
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
        /// picks a school (an attack skill or Summon) counts (PickSkillOnly), so each keeps its band-2 chance and Creature /
        /// Item / Life keep the weekly stop. 0 inside the bands, on T11-T14 (<paramref name="noBands"/>), with the roll off or
        /// no band-2 odds, and with 'skillstop on' (Config.SkillsStopWeekly).
        /// </summary>
        public static double SkillOnlyOddsFor(TriuneEarning.Config cfg, TriuneTierRow row, bool noBands, double killsBefore)
        {
            if (noBands || !IsOn(row) || cfg == null || cfg.SkillsStopWeekly || !(row.RollOdds2 >= 1))
                return 0;
            return killsBefore >= TriuneEarning.Band1Kills(row) + TriuneEarning.Band2Kills(row) ? row.RollOdds2 : 0;
        }

        /// <summary>Does a uniform <paramref name="roll"/> in [0, 1) hit a 1 in <paramref name="odds"/> chance?</summary>
        public static bool Hits(double roll, double odds) => odds >= 1 && double.IsFinite(odds) && roll >= 0 && roll * odds < 1;

        /// <summary>The pick weight of the cheapest open aug and of the dearest (owner 2026-12-03: the cheaper augs drop more often
        /// "but not over shadow the other augs" - at most 2 to 1).</summary>
        public const double CheapWeight = 2.0, DearWeight = 1.0;

        /// <summary>
        /// Each open aug's pick weight (owner 2026-12-03): the luminance price of its next +1 at the player's count (AugPool.Price,
        /// the luminance NPC's rule), placed on a straight line from CheapWeight (the cheapest open aug) down to DearWeight (the
        /// dearest open aug). A cheaper aug drops more often, never more than twice as often as any other. Closed augs weigh 0;
        /// open augs all at one price weigh DearWeight each (an even pick). Pure; the order of <paramref name="counters"/>.
        /// </summary>
        public static double[] CostWeights(long[] counts, bool[] open, AugPool.Counter[] counters)
        {
            var weights = new double[counters.Length];
            var prices = new double[counters.Length];
            double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
            for (var i = 0; i < counters.Length; i++)
            {
                if (!open[i])
                    continue;
                prices[i] = AugPool.Price(counters[i], counts[i]);
                lo = Math.Min(lo, prices[i]);
                hi = Math.Max(hi, prices[i]);
            }
            for (var i = 0; i < counters.Length; i++)
            {
                if (!open[i])
                    continue;
                weights[i] = hi > lo && double.IsFinite(hi - lo)
                    ? CheapWeight - (CheapWeight - DearWeight) * (prices[i] - lo) / (hi - lo)
                    : DearWeight;
            }
            return weights;
        }

        /// <summary>The player's counts as the gates read them (stored + a retired counter still held), AugPool.Counters order.</summary>
        public static long[] Counts(Player player) => AugPool.Counters.Select(c => c.Power(player)).ToArray();

        /// <summary>The aug a hit goes to with every open aug as likely (Pick with no weights).</summary>
        public static int Pick(double roll, bool[] open) => Pick(roll, open, null);

        /// <summary>
        /// The aug a hit goes to: a uniform <paramref name="roll"/> in [0, 1) over the <paramref name="weights"/> (CostWeights) of
        /// the counters still OPEN (under the tier's end) - the re-roll to uncapped, done as one pick. No weights (null), or none
        /// above 0, = every open aug as likely. -1 when none is open, so a hit is never lost while any aug can still grow.
        /// </summary>
        public static int Pick(double roll, bool[] open, double[] weights)
        {
            var openCount = 0;
            var total = 0.0;
            for (var i = 0; i < open.Length; i++)
                if (open[i]) { openCount++; total += WeightAt(weights, i); }
            if (openCount == 0)
                return -1;
            roll = Math.Clamp(double.IsFinite(roll) ? roll : 0, 0, 1);
            if (!(total > 0))
            {
                var k = Math.Min(openCount - 1, (int)(roll * openCount));   // the k-th open aug; a roll of exactly 1 = the last one
                for (var i = 0; i < open.Length; i++)
                {
                    if (!open[i]) continue;
                    if (k == 0) return i;
                    k--;
                }
                return -1;   // not reached: k < openCount
            }
            var x = roll * total;
            var last = -1;
            for (var i = 0; i < open.Length; i++)
            {
                var w = open[i] ? WeightAt(weights, i) : 0.0;
                if (!(w > 0)) continue;   // closed, or a weight that cannot be picked
                last = i;
                x -= w;
                if (x < 0) return i;
            }
            return last;   // a roll at the very top edge (floating point)
        }

        /// <summary>A usable weight: finite and above 0, else 0 (null weights = 0 everywhere: the even pick).</summary>
        private static double WeightAt(double[] weights, int i) => weights != null && double.IsFinite(weights[i]) && weights[i] > 0 ? weights[i] : 0.0;

        /// <summary>
        /// The schools' (attack skills and Summon) share of a hit under <paramref name="weights"/> (null = the even pick) over the
        /// open augs; 0 when none is open. The Augs card's AugRollAttackPermille.
        /// </summary>
        public static double SchoolShare(double[] weights, bool[] open, AugPool.Counter[] counters)
        {
            double schools = 0, all = 0;
            for (var i = 0; i < counters.Length; i++)
            {
                if (!open[i])
                    continue;
                var w = weights == null ? 1.0 : WeightAt(weights, i);
                all += w;
                if (counters[i].IsSchool)
                    schools += w;
            }
            return all > 0 ? schools / all : 0.0;
        }

        /// <summary>The player's schools' share of a kill-roll hit right now (their prices and open augs at this tier).</summary>
        public static double SchoolShare(Player player, TriuneEarning.Config cfg, int tier)
        {
            var counts = Counts(player);
            var open = OpenMask(counts, AugPool.Counters.Select(c => AugPool.Target(cfg, tier, c)).ToArray());
            return SchoolShare(CostWeights(counts, open, AugPool.Counters), open, AugPool.Counters);
        }

        /// <summary>
        /// The player's own pick weights as /aug shows them (owner 2026-12-03: "Add in where players can see their own weights
        /// when doing /aug"): each aug's weight (CostWeights) and the chance a hit lands on it, or "full" for an aug at the
        /// tier's end - "Creature 1.10 (8.8%), Item 1.00 (8.0%), ... Summon 1.99 (15.9%)". Plain ASCII in any server culture.
        /// Pure; the order of <paramref name="counters"/>.
        /// </summary>
        public static string WeightsText(long[] counts, bool[] open, AugPool.Counter[] counters)
        {
            var weights = CostWeights(counts, open, counters);
            var total = 0.0;
            for (var i = 0; i < counters.Length; i++)
                if (open[i]) total += WeightAt(weights, i);
            var parts = new string[counters.Length];
            for (var i = 0; i < counters.Length; i++)
            {
                var w = open[i] ? WeightAt(weights, i) : 0.0;
                parts[i] = !(w > 0) || !(total > 0)
                    ? counters[i].Name + " full"
                    : $"{counters[i].Name} {w.ToString("0.00", CultureInfo.InvariantCulture)} ({(100 * w / total).ToString("0.0", CultureInfo.InvariantCulture)}%)";
            }
            return string.Join(", ", parts);
        }

        /// <summary>
        /// What /aug shows for these weights: WeightsText, or "none, this tier is done" once Creature, Item and Life are at the
        /// tier's end - Roll adds nothing more then (CilDone), so no chance per hit is offered. Pure.
        /// </summary>
        public static string ShownWeights(long[] counts, bool[] open, AugPool.Counter[] counters) =>
            CilDone(open, counters) ? "none, this tier is done" : WeightsText(counts, open, counters);

        /// <summary>The player's own pick weights at this tier as /aug shows them (ShownWeights over their counts and open augs).</summary>
        public static string WeightsText(Player player, TriuneEarning.Config cfg, int tier)
        {
            var counts = Counts(player);
            return ShownWeights(counts, OpenMask(counts, AugPool.Counters.Select(c => AugPool.Target(cfg, tier, c)).ToArray()), AugPool.Counters);
        }

        /// <summary>
        /// The schools' share of the hits (War, Void, Melee, Missile, Summon) while all eight augs are open at one price: 5 of 8.
        /// Sent as the plugin page's rattack= where the retired 'rollattack' share went; the real pick leans to the cheaper augs
        /// (CostWeights, the page's rcost=).
        /// </summary>
        public static double EvenAttackShare => (double)AugPool.Counters.Count(c => c.IsSchool) / AugPool.Counters.Length;

        /// <summary>
        /// The aug a skills-only hit goes to (past the T15+ week's bands, SkillOnlyOddsFor): the usual pick over the open augs
        /// (Pick), kept only when it lands on a school (an attack skill or Summon); -1 = lost (a Creature / Item / Life pick, or
        /// nothing open). No re-roll onto the schools: each open one keeps exactly the share it has in the second band.
        /// </summary>
        public static int PickSkillOnly(double roll, bool[] open, AugPool.Counter[] counters, double[] weights = null)
        {
            var pick = Pick(roll, open, weights);
            return pick >= 0 && counters[pick].IsSchool ? pick : -1;
        }

        /// <summary>True when at least one school (an attack skill or Summon) is still OPEN (under the tier's end).</summary>
        public static bool AnySchoolOpen(bool[] open, AugPool.Counter[] counters)
        {
            for (var i = 0; i < counters.Length; i++)
                if (open[i] && counters[i].IsSchool)
                    return true;
            return false;
        }

        /// <summary>
        /// Does the T15+ kill roll still roll past both weekly bands for these augs (owner 2026-12-03)? Only with odds there
        /// (SkillOnlyOddsFor), the tier not done (Roll stops once Creature / Item / Life are full, CilDone) and a school (an
        /// attack skill or Summon) still open (Roll's skills-only check). /aug, the band-end chat line and the client card offer
        /// those odds only then. Pure; <paramref name="open"/> in the order of <paramref name="counters"/> (OpenMask).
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

        /// <summary>The player's open counters at this tier (each aug's count against AugPool.Target).</summary>
        public static bool[] OpenMask(Player player, TriuneEarning.Config cfg, int tier)
        {
            return OpenMask(Counts(player), AugPool.Counters.Select(c => AugPool.Target(cfg, tier, c)).ToArray());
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
        public static bool TierDone(Player player, TriuneEarning.Config cfg, int tier) => CilDone(OpenMask(player, cfg, tier), AugPool.Counters);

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
        /// +1 onto the aug and one chat line. Odds below 1 roll nothing. <paramref name="skillsOnly"/> (a T15+ kill past the
        /// week's bands, at SkillOnlyOddsFor): only a pick that lands on a school (an attack skill or Summon) adds
        /// (PickSkillOnly).</summary>
        public static void Roll(Player player, TriuneEarning.Config cfg, int tier, TriuneTierRow row, double odds, bool skillsOnly = false)
        {
            if (!IsOn(row) || !(odds >= 1))
                return;

            var counters = AugPool.Counters;
            var counts = Counts(player);
            var open = OpenMask(counts, counters.Select(c => AugPool.Target(cfg, tier, c)).ToArray());
            if (CilDone(open, counters))
                return;   // Creature / Item / Life at the tier's end (or all eight): the tier is done, the attack skills are never
                          // farmed here (and no hour slot used)
            if (skillsOnly && !AnySchoolOpen(open, counters))
                return;   // past the week's bands only the schools can gain: all five at the tier's end = nothing (no hour slot)

            if (!TakeHourSlot(player.Guid.Full, cfg.RollMaxPerHour, DateTime.UtcNow))
                return;
            if (!Hits(ThreadSafeRandom.Next(0.0f, 1.0f), odds))
                return;

            // the cheaper an aug is to raise with luminance, the likelier (CostWeights: 2 for the cheapest open aug, 1 the dearest)
            var weights = CostWeights(counts, open, counters);
            var pickRoll = ThreadSafeRandom.Next(0.0f, 1.0f);
            var pick = skillsOnly ? PickSkillOnly(pickRoll, open, counters, weights) : Pick(pickRoll, open, weights);
            if (pick < 0)
                return;

            var c = counters[pick];
            var stored = (player.GetProperty(c.AugProperty) ?? 0) + 1;
            player.SetProperty(c.AugProperty, stored);
            AugPool.SendCount(player, c.AugProperty, stored);
            player.SendMessage($"Your {c.Name} augmentations grow to {stored:N0}.", ChatMessageType.Broadcast);
        }
    }
}
