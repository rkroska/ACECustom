using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>
    /// The T11-T14 aug pool (owner 2026-11-25, design doc "T11+ Aug Pool Design"). Own-tier kills inside the weekly bands add
    /// luminance VALUE; each kill's value is split over eight counters - Creature, Item, Life, War, Void, Melee, Missile and
    /// (since 2026-12-14) Summon - in proportion to the value each still needs to reach this tier's target, so all eight reach
    /// it on the same day:
    ///   - an aug's value = the luminance NPC's price at the player's real count (same base, percent and x4 / x8 / x16 / x24 steps);
    ///     Creature, Item and Life count in full, each attack school (Summon is one) at HALF;
    ///   - the target = the next tier's gate (Creature 4,000 + 500 a tier from T11, the rest 2,000 + 500 a tier);
    ///   - worked out live from the counts on every kill (luminance bought after tier entry shortens the time at once);
    ///   - a counter at or past its target drops out; nothing banks past it (its carry is dropped), and the carries start again
    ///     when the own tier changes.
    /// A kill's value = the tier's standard value (every counter from the tier's entry to its target) x the share of the tier's
    /// points the weekly bands pay for that kill, so a standard player takes the row's slow / fast weeks per tier.
    /// The luminance NPC itself is untouched: this class only reads its price rule.
    /// </summary>
    public static class AugPool
    {
        // ---- the client copy of the eight aug counts (owner 2026-11-25: the Augmentations card) ------------------------
        // The counts are [SendOnLogin]; after that every change goes out once: a grant sends its own, and each kill's hunting
        // update (TriuneEarning.PushHuntState) sends any count that moved some other way (a luminance buy, a staff edit).
        private static readonly ConditionalWeakTable<Player, long[]> SentCounts = new();

        private static long[] Sent(Player player) => SentCounts.GetValue(player, _ => Enumerable.Repeat(-1L, Counters.Length).ToArray());

        /// <summary>Sends one aug count to the player's client and notes it as sent.</summary>
        public static void SendCount(Player player, PropertyInt64 prop, long value)
        {
            var i = Array.FindIndex(Counters, c => c.AugProperty == prop);
            if (i >= 0)
                Sent(player)[i] = value;
            player.Session?.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt64(player, prop, value));
        }

        /// <summary>
        /// Sends each of the eight counts that differs from what this client last got (all of them when <paramref name="full"/>).
        /// <paramref name="send"/> false = only note them (at login the description carries them).
        /// </summary>
        public static void SyncCounts(Player player, bool full, bool send)
        {
            var sent = Sent(player);
            for (var i = 0; i < Counters.Length; i++)
            {
                var v = player.GetProperty(Counters[i].AugProperty) ?? 0;
                if (!full && sent[i] == v)
                    continue;
                sent[i] = v;
                if (send)
                    player.Session?.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt64(player, Counters[i].AugProperty, v));
            }
        }

        /// <summary>An attack school's share of its luminance price in the pool (owner 2026-11-24: half price).</summary>
        public const double SchoolWeight = 0.5;

        /// <summary>The most augs one counter can gain from one kill (a school far behind fills fast at low counts).</summary>
        public const int MaxBuysPerKill = 10_000;

        public sealed class Counter
        {
            public string Name;
            public PropertyInt64 AugProperty;
            public PropertyFloat CarryProperty;
            /// <summary>The count as power and the gates read it (the stored count plus a retired counter still held).</summary>
            public Func<Player, long> Power;
            /// <summary>The luminance NPC's price rule for this aug: (Base + n x Base x (1 + Pct)) x the step multiplier.</summary>
            public double Base, Pct;
            public long X4, X8, X16, X24;
            public bool IsCreature, IsSchool;
            public double Weight => IsSchool ? SchoolWeight : 1.0;
        }

        /// <summary>The eight counters, with the luminance NPC's prices (owner 2026-11-24; the NPC reads the same numbers from its
        /// gems' emotes - change both together). Summon (2026-12-14) is an attack school like War / Void / Melee / Missile: the
        /// same half price here, the same ladder, the same kill-roll share and the same T15+ gains and gems.</summary>
        public static readonly Counter[] Counters =
        {
            new Counter { Name = "Creature", AugProperty = PropertyInt64.LumAugCreatureCount, CarryProperty = PropertyFloat.AugPoolCarryCreature, Power = p => p.EffectiveCreatureAugCount,
                Base = 750_000, Pct = 0.3, X4 = 2750, X8 = 4000, X16 = 4750, X24 = 5250, IsCreature = true },
            new Counter { Name = "Item", AugProperty = PropertyInt64.LumAugItemCount, CarryProperty = PropertyFloat.AugPoolCarryItem, Power = p => p.EffectiveItemAugCount,
                Base = 1_000_000, Pct = 0.65, X4 = 1250, X8 = 2000, X16 = 3000, X24 = 3500 },
            new Counter { Name = "Life", AugProperty = PropertyInt64.LumAugLifeCount, CarryProperty = PropertyFloat.AugPoolCarryLife, Power = p => p.EffectiveLifeAugCount,
                Base = 975_000, Pct = 0.95, X4 = 1000, X8 = 2000, X16 = 3000, X24 = 3750 },
            new Counter { Name = "War", AugProperty = PropertyInt64.LumAugWarCount, CarryProperty = PropertyFloat.AugPoolCarryWar, Power = p => p.EffectiveWarAugCount,
                Base = 750_000, Pct = 0.4, X4 = 1750, X8 = 2500, X16 = 3000, X24 = 3750, IsSchool = true },
            new Counter { Name = "Void", AugProperty = PropertyInt64.LumAugVoidCount, CarryProperty = PropertyFloat.AugPoolCarryVoid, Power = p => p.EffectiveVoidAugCount,
                Base = 800_000, Pct = 0.6, X4 = 1750, X8 = 2500, X16 = 3000, X24 = 3750, IsSchool = true },
            new Counter { Name = "Melee", AugProperty = PropertyInt64.LumAugMeleeCount, CarryProperty = PropertyFloat.AugPoolCarryMelee, Power = p => p.EffectiveMeleeAugCount,
                Base = 750_000, Pct = 0.4, X4 = 1750, X8 = 2500, X16 = 3000, X24 = 3750, IsSchool = true },
            new Counter { Name = "Missile", AugProperty = PropertyInt64.LumAugMissileCount, CarryProperty = PropertyFloat.AugPoolCarryMissile, Power = p => p.EffectiveMissileAugCount,
                Base = 750_000, Pct = 0.4, X4 = 1750, X8 = 2500, X16 = 3000, X24 = 3750, IsSchool = true },
            // the luminance NPC's Summon gem 2003001: 1,000,000 / 0.65 with Item's steps (EmoteManager "Summon"). No retired
            // charm was ever moved onto it, so its power is the stored count
            new Counter { Name = "Summon", AugProperty = PropertyInt64.LumAugSummonCount, CarryProperty = PropertyFloat.AugPoolCarrySummon, Power = p => p.LuminanceAugmentSummonCount ?? 0,
                Base = 1_000_000, Pct = 0.65, X4 = 1250, X8 = 2000, X16 = 3000, X24 = 3500, IsSchool = true },
        };

        public static readonly PropertyFloat[] CarryProps = Counters.Select(c => c.CarryProperty).ToArray();

        // ---- pure rules (tested) ----------------------------------------------------------------------------------------

        /// <summary>The step multiplier at count <paramref name="n"/> (1, 4, 8, 16 or 24).</summary>
        public static double Multiplier(Counter c, long n) => n >= c.X24 ? 24 : n >= c.X16 ? 16 : n >= c.X8 ? 8 : n >= c.X4 ? 4 : 1;

        /// <summary>The luminance NPC's price of the aug bought at count <paramref name="n"/> (taking it to n + 1).</summary>
        public static double Price(Counter c, long n)
        {
            n = Math.Max(0, n);
            return (c.Base + n * (c.Base * (1 + c.Pct))) * Multiplier(c, n);
        }

        /// <summary>The summed price of the augs bought at counts [from, to) - closed form, one arithmetic series per step.</summary>
        public static double SumPrice(Counter c, long from, long to)
        {
            from = Math.Max(0, from);
            if (to <= from)
                return 0.0;
            long[] edges = { 0, c.X4, c.X8, c.X16, c.X24, long.MaxValue };
            double[] mults = { 1, 4, 8, 16, 24 };
            var slope = c.Base * (1 + c.Pct);
            var total = 0.0;
            for (var i = 0; i < mults.Length; i++)
            {
                var lo = Math.Max(from, edges[i]);
                var hi = Math.Min(to, edges[i + 1]);
                if (hi <= lo)
                    continue;
                double count = hi - lo;
                var sumN = (lo + (double)hi - 1) * count / 2.0;
                total += mults[i] * (c.Base * count + slope * sumN);
            }
            return total;
        }

        /// <summary>The pool value a counter still needs from <paramref name="count"/> to <paramref name="target"/> (schools at half).</summary>
        public static double Need(Counter c, long count, long target) => c.Weight * SumPrice(c, count, target);

        /// <summary>The ladder base a counter climbs from (Creature 4,000; the rest 2,000 at T11 entry).</summary>
        public static long LadderBase(TriuneEarning.Config cfg, Counter c) => c.IsCreature ? cfg.DripBaseCreature : cfg.DripBaseItem;

        /// <summary>Where a counter stops at <paramref name="tier"/> (= the next tier's gate).</summary>
        public static long Target(TriuneEarning.Config cfg, int tier, Counter c) => TriuneEarning.DripCeiling(cfg, tier, LadderBase(cfg, c));

        /// <summary>Where a counter starts at <paramref name="tier"/> (= this tier's gate).</summary>
        public static long Entry(TriuneEarning.Config cfg, int tier, Counter c) => TriuneEarning.DripEntry(cfg, tier, LadderBase(cfg, c));

        /// <summary>The standard tier value: every counter from the tier's entry to its target, schools at half (T11 about 65.9T).</summary>
        public static double TierValue(TriuneEarning.Config cfg, int tier) => Counters.Sum(c => Need(c, Entry(cfg, tier, c), Target(cfg, tier, c)));

        /// <summary>The luminance value a points-per-kill rate is worth at this row's tier (0 for a row with no points).</summary>
        public static double ValueOfRate(TriuneEarning.Config cfg, TriuneTierRow row, double pointRate)
            => row == null || row.Points <= 0 || !(pointRate > 0) ? 0.0 : pointRate / row.Points * TierValue(cfg, row.Tier);

        /// <summary>The value the next kill adds when <paramref name="killsBefore"/> own-tier kills are already counted this week.</summary>
        public static double KillValue(TriuneEarning.Config cfg, TriuneTierRow row, double killsBefore)
            => ValueOfRate(cfg, row, TriuneEarning.KillValue(row, killsBefore));

        /// <summary>
        /// One kill's spend (pure, tested). Each counter below its target gets the kill's value x (its remaining need / the total
        /// remaining need) added to its carry, then buys +1 while the carry covers its next aug. A counter that reaches its
        /// target drops its carry (nothing banks). Returns how many augs each counter gained; <paramref name="counts"/> and
        /// <paramref name="carries"/> are updated in place.
        /// </summary>
        public static long[] Spend(double value, long[] counts, double[] carries, long[] targets, Counter[] counters)
        {
            var n = counters.Length;
            var gained = new long[n];
            if (!(value > 0) || !double.IsFinite(value))
                return gained;

            var net = new double[n];
            var total = 0.0;
            for (var i = 0; i < n; i++)
            {
                if (counts[i] >= targets[i])
                {
                    carries[i] = 0;
                    continue;
                }
                var carry = double.IsFinite(carries[i]) && carries[i] > 0 ? carries[i] : 0.0;
                carries[i] = carry;
                net[i] = Math.Max(0, Need(counters[i], counts[i], targets[i]) - carry);
                total += net[i];
            }
            // every open counter still spends its own carry, even when no new value goes to it (its carry already covers its
            // need - a kill that hit MaxBuysPerKill leaves that): skipping it would leave that counter stuck below its target
            for (var i = 0; i < n; i++)
            {
                if (counts[i] >= targets[i])
                    continue;
                var c = counters[i];
                var carry = carries[i] + (total > 0 ? value * (net[i] / total) : 0.0);
                while (counts[i] < targets[i] && gained[i] < MaxBuysPerKill)
                {
                    var price = c.Weight * Price(c, counts[i]);
                    if (carry < price)
                        break;
                    carry -= price;
                    counts[i]++;
                    gained[i]++;
                }
                // a kill worth more than the rest of the tier (MaxBuysPerKill stopped it) keeps only what the rest costs: the
                // excess must not fund augs past a target an admin raises later
                carries[i] = counts[i] >= targets[i] ? 0.0 : Math.Min(carry, Need(c, counts[i], targets[i]));
            }
            return gained;
        }

        // ---- the player (player thread) ---------------------------------------------------------------------------------

        private static long[] Targets(TriuneEarning.Config cfg, int tier) => Counters.Select(c => Target(cfg, tier, c)).ToArray();

        /// <summary>The value this player still needs to fill all eight to the tier's targets (with 'gemloot on', counting the
        /// player's carried gems as used: AugGems.EarnCounts).</summary>
        public static double NeedLeft(Player player, TriuneEarning.Config cfg, int tier)
        {
            var counts = AugGems.EarnCounts(player, cfg);
            var total = 0.0;
            for (var i = 0; i < Counters.Length; i++)
            {
                var c = Counters[i];
                var need = Need(c, counts[i], Target(cfg, tier, c)) - (player.GetProperty(c.CarryProperty) ?? 0);
                if (need > 0)
                    total += need;
            }
            return total;
        }

        /// <summary>True while at least one counter is below this tier's target (carried gems counted while gems drop).</summary>
        public static bool CanEarn(Player player, TriuneEarning.Config cfg, int tier)
        {
            var counts = AugGems.EarnCounts(player, cfg);
            return Counters.Where((c, i) => counts[i] < Target(cfg, tier, c)).Any();
        }

        /// <summary>Drops every carry (the own tier changed, or a reset).</summary>
        public static void ClearCarries(Player player)
        {
            foreach (var p in CarryProps)
                player.RemoveProperty(p);
        }

        /// <summary>
        /// One own-tier kill on a pool tier: adds its value, writes every gain straight onto the aug (stored count + gain - the
        /// power count also holds a retired counter, which is never written back) and sends one chat line for the kill. With
        /// 'gemloot on' (<paramref name="drop"/> given, owner 2026-12-04) every gain drops as gems instead, priced and capped with
        /// the player's carried gems counted as used (AugGems.EarnCounts).
        /// </summary>
        public static void Grant(Player player, TriuneEarning.Config cfg, int tier, TriuneTierRow row, double killsBefore, AugGems.Drop drop = null)
        {
            var value = KillValue(cfg, row, killsBefore);
            if (!(value > 0))
                return;

            var counts = AugGems.EarnCounts(player, cfg, drop);
            var carries = Counters.Select(c => player.GetProperty(c.CarryProperty) ?? 0).ToArray();
            var gained = Spend(value, counts, carries, Targets(cfg, tier), Counters);

            var grew = new List<(string Name, long Count)>();
            for (var i = 0; i < Counters.Length; i++)
            {
                var c = Counters[i];
                if (carries[i] > 0)
                    player.SetProperty(c.CarryProperty, carries[i]);
                else
                    player.RemoveProperty(c.CarryProperty);

                if (gained[i] <= 0)
                    continue;
                if (drop != null)
                {
                    drop.Add(i, gained[i]);   // gems for the corpse instead of the gains
                    continue;
                }
                var stored = (player.GetProperty(c.AugProperty) ?? 0) + gained[i];
                player.SetProperty(c.AugProperty, stored);
                SendCount(player, c.AugProperty, stored);
                grew.Add((c.Name, stored));
            }

            if (grew.Count == 1)
                player.SendMessage($"Your {grew[0].Name} augmentations grow to {grew[0].Count:N0}.", ChatMessageType.Broadcast);
            else if (grew.Count > 1)
                player.SendMessage($"Your augmentations grow: {string.Join(", ", grew.Select(g => $"{g.Name} {g.Count:N0}"))}.", ChatMessageType.Broadcast);
        }
    }
}
