using System;
using System.Linq;

using ACE.Entity.Enum.Properties;
using ACE.Server.Managers.ZoneControl;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// The T11-T14 aug pool (owner 2026-11-24/25, design doc "T11+ Aug Pool Design"): the luminance NPC's price rule, the tier
    /// value, the even split and the no-banking rule. Pure rules - no DB, no world.
    /// </summary>
    [TestClass]
    public class AugPoolTests
    {
        [TestMethod]
        public void Spend_Keeps_No_More_Carry_Than_The_Rest_Of_The_Tier_Costs()
        {
            var counters = AugPool.Counters;
            var counts = counters.Select(c => c.IsCreature ? 4000L : 2000L).ToArray();
            var targets = counts.Select(n => n + 2 * AugPool.MaxBuysPerKill).ToArray();   // more than one kill may buy
            var carries = new double[counters.Length];
            // far more than the whole tier is worth in one kill: MaxBuysPerKill stops each counter, the carry must not bank the rest
            AugPool.Spend(1e30, counts, carries, targets, counters);
            for (var i = 0; i < counters.Length; i++)
                Assert.IsTrue(carries[i] <= AugPool.Need(counters[i], counts[i], targets[i]) + 1e-6,
                    $"{counters[i].Name}: carry {carries[i]:E3} over the rest of the tier {AugPool.Need(counters[i], counts[i], targets[i]):E3}");
        }

        [TestMethod]
        public void Pool_Pace_Says_Full_Only_When_The_Bands_Match()
        {
            Assert.AreEqual("full pace", TriuneEarning.PoolPace(10, 10));
            Assert.AreEqual("full pace", TriuneEarning.PoolPace(10, 9.95));
            Assert.AreEqual("67 percent pace", TriuneEarning.PoolPace(3, 2));
            Assert.AreEqual("150 percent pace", TriuneEarning.PoolPace(2, 3), "a faster band 2 is not 'full pace'");
            Assert.AreEqual("nothing until the week resets", TriuneEarning.PoolPace(10, 0));
        }

        private static AugPool.Counter C(string name) => AugPool.Counters.Single(c => c.Name == name);

        private static long[] Targets(TriuneEarning.Config cfg, int tier) => AugPool.Counters.Select(c => AugPool.Target(cfg, tier, c)).ToArray();

        private static long[] Entries(TriuneEarning.Config cfg, int tier) => AugPool.Counters.Select(c => AugPool.Entry(cfg, tier, c)).ToArray();

        [TestMethod]
        public void Price_Is_The_Luminance_NPC_Rule()
        {
            // Creature at 4,000: (750,000 + 4,000 x 750,000 x 1.3) x 8
            Assert.AreEqual((750_000 + 4000.0 * 750_000 * 1.3) * 8, AugPool.Price(C("Creature"), 4000), 1);
            // just under and at each step
            Assert.AreEqual(1, AugPool.Multiplier(C("Item"), 1249));
            Assert.AreEqual(4, AugPool.Multiplier(C("Item"), 1250));
            Assert.AreEqual(8, AugPool.Multiplier(C("Life"), 2000));
            Assert.AreEqual(16, AugPool.Multiplier(C("War"), 3000));
            Assert.AreEqual(24, AugPool.Multiplier(C("Void"), 3750));
            Assert.AreEqual(24, AugPool.Multiplier(C("Creature"), 5250));
            Assert.AreEqual(16, AugPool.Multiplier(C("Creature"), 5249));
        }

        [TestMethod]
        public void Summed_Price_Matches_A_Count_By_Count_Sum_Across_Every_Step()
        {
            foreach (var c in AugPool.Counters)
            {
                foreach (var (from, to) in new[] { (0L, 6000L), (1249L, 1251L), (1999L, 4001L), (3500L, 3501L), (4000L, 4000L), (4500L, 4000L) })
                {
                    var loop = 0.0;
                    for (var n = from; n < to; n++)
                        loop += AugPool.Price(c, n);
                    Assert.AreEqual(loop, AugPool.SumPrice(c, from, to), Math.Max(1, loop * 1e-12), $"{c.Name} {from}..{to}");
                }
            }
        }

        [TestMethod]
        public void Tier_Values_Match_The_Design_Doc()
        {
            // C/I/L full + the schools at half, from each tier's gate to the next. The design doc's four schools gave
            // 58.5 / 91.1 / 201.8 / 297.3 T; Summon (owner 2026-12-03, priced like Item, at half) adds 7.4 / 9.1 / 21.5 / 37.1 T
            var cfg = TriuneEarning.Defaults();
            var expected = new[] { (11, 65.9), (12, 100.5), (13, 222.8), (14, 334.1) };
            foreach (var (tier, t) in expected)
                Assert.AreEqual(t, AugPool.TierValue(cfg, tier) / 1e12, 0.6, $"T{tier}");
            // T11 to T15 in all: about 723T (649T without Summon)
            Assert.AreEqual(723, Enumerable.Range(11, 4).Sum(t => AugPool.TierValue(cfg, t)) / 1e12, 2);
            // Summon's own share is exactly half of Item's (the same price rule, the same ladder)
            foreach (var tier in new[] { 11, 12, 13, 14 })
                Assert.AreEqual(AugPool.Need(C("Item"), AugPool.Entry(cfg, tier, C("Item")), AugPool.Target(cfg, tier, C("Item"))) / 2,
                    AugPool.Need(C("Summon"), AugPool.Entry(cfg, tier, C("Summon")), AugPool.Target(cfg, tier, C("Summon"))), 1, $"T{tier}");
        }

        [TestMethod]
        public void Summon_Is_The_Eighth_Counter_A_School_Priced_Like_Its_Gem()
        {
            // owner 2026-12-03: Summon joins the schools - the Summon gem 2003001 (1,000,000 / 0.65, Item's steps), half price in
            // the pool, the attack schools' Item / Life ladder
            var s = C("Summon");
            Assert.AreEqual(8, AugPool.Counters.Length);
            Assert.IsTrue(s.IsSchool);
            Assert.IsFalse(s.IsCreature);
            Assert.AreEqual(AugPool.SchoolWeight, s.Weight);
            Assert.AreEqual(PropertyInt64.LumAugSummonCount, s.AugProperty);
            Assert.AreEqual(PropertyFloat.AugPoolCarrySummon, s.CarryProperty);
            Assert.AreEqual(AugPool.Counters.Length, AugPool.CarryProps.Distinct().Count(), "every counter has its own carry");
            Assert.AreEqual(AugPool.Counters.Length, AugPool.Counters.Select(c => c.AugProperty).Distinct().Count());
            // aug n costs (1,000,000 + n x 1,650,000) x the step: x4 from 1,250, x8 from 2,000, x16 from 3,000, x24 from 3,500
            Assert.AreEqual(1_000_000 + 1249 * 1_650_000.0, AugPool.Price(s, 1249), 1);
            Assert.AreEqual((1_000_000 + 1250 * 1_650_000.0) * 4, AugPool.Price(s, 1250), 1);
            Assert.AreEqual(8, AugPool.Multiplier(s, 2000));
            Assert.AreEqual(16, AugPool.Multiplier(s, 3000));
            Assert.AreEqual(24, AugPool.Multiplier(s, 3500));
            // the same ladder as the attack schools: T11 2,000 -> 2,500 ... T14 -> 4,000, T16 -> 5,000
            var cfg = TriuneEarning.Defaults();
            Assert.AreEqual(2000, AugPool.Entry(cfg, 11, s));
            Assert.AreEqual(2500, AugPool.Target(cfg, 11, s));
            Assert.AreEqual(4000, AugPool.Target(cfg, 14, s));
            Assert.AreEqual(5000, AugPool.Target(cfg, 16, s));
            foreach (var tier in new[] { 11, 13, 15, 20 })
                Assert.AreEqual(AugPool.Target(cfg, tier, C("War")), AugPool.Target(cfg, tier, s), $"T{tier}");
        }

        [TestMethod]
        public void Targets_Are_The_Next_Tiers_Gate()
        {
            var cfg = TriuneEarning.Defaults();
            Assert.AreEqual(4500, AugPool.Target(cfg, 11, C("Creature")));
            Assert.AreEqual(2500, AugPool.Target(cfg, 11, C("Void")));
            Assert.AreEqual(2000, AugPool.Entry(cfg, 11, C("Life")));
            Assert.AreEqual(6000, AugPool.Target(cfg, 14, C("Creature")));
            Assert.AreEqual(4000, AugPool.Target(cfg, 14, C("Missile")));
        }

        /// <summary>Kills until every counter reaches its target at a flat value per kill; also the kill each one got there.</summary>
        private static (int Kills, int[] DoneAt) Run(long[] counts, long[] targets, double perKill, int maxKills = 5_000_000)
        {
            var carries = new double[counts.Length];
            var doneAt = new int[counts.Length];
            for (var i = 0; i < counts.Length; i++)
                doneAt[i] = counts[i] >= targets[i] ? 0 : -1;
            for (var k = 1; k <= maxKills; k++)
            {
                AugPool.Spend(perKill, counts, carries, targets, AugPool.Counters);
                for (var i = 0; i < counts.Length; i++)
                    if (doneAt[i] < 0 && counts[i] >= targets[i])
                        doneAt[i] = k;
                if (doneAt.All(d => d >= 0))
                    return (k, doneAt);
            }
            return (-1, doneAt);
        }

        [TestMethod]
        public void A_Standard_Player_Fills_All_Eight_Together()
        {
            var cfg = TriuneEarning.Defaults();
            foreach (var tier in new[] { 11, 14 })
            {
                var perKill = AugPool.TierValue(cfg, tier) / 20_000;   // the whole tier in about 20,000 kills
                var (kills, doneAt) = Run(Entries(cfg, tier), Targets(cfg, tier), perKill);
                Assert.IsTrue(kills > 0, $"T{tier} finishes");
                Assert.AreEqual(20_000, kills, 200, $"T{tier}: the tier's value pays the tier");
                // no counter stalls: every one reaches its target within the last 2 percent of the tier
                foreach (var d in doneAt)
                    Assert.IsTrue(d >= kills * 0.98, $"T{tier}: a counter finished at kill {d} of {kills}");
            }
        }

        [TestMethod]
        public void A_School_At_Zero_Catches_Up_In_The_Same_Tier()
        {
            var cfg = TriuneEarning.Defaults();
            var counts = Entries(cfg, 11);
            for (var i = 0; i < counts.Length; i++)
                if (AugPool.Counters[i].IsSchool && AugPool.Counters[i].Name != "War")
                    counts[i] = 0;
            var perKill = AugPool.TierValue(cfg, 11) / 20_000;
            var (kills, doneAt) = Run(counts, Targets(cfg, 11), perKill);
            Assert.IsTrue(kills > 0);
            // the cheap low augs cost a little extra time, then every counter lands together (Summon at 0 too: ~23,160 kills)
            Assert.IsTrue(kills < 20_000 * 1.2, $"T11 with four schools at 0 took {kills} kills");
            foreach (var d in doneAt)
                Assert.IsTrue(d >= kills * 0.98);
        }

        [TestMethod]
        public void A_Counter_At_Its_Target_Gets_Nothing_And_Keeps_No_Carry()
        {
            var cfg = TriuneEarning.Defaults();
            var counts = Entries(cfg, 11);
            var targets = Targets(cfg, 11);
            counts[0] = targets[0];   // Creature bought to the target with luminance
            var carries = new double[counts.Length];
            carries[0] = 5e9;
            var gained = AugPool.Spend(AugPool.TierValue(cfg, 11) / 1000, counts, carries, targets, AugPool.Counters);
            Assert.AreEqual(0, gained[0]);
            Assert.AreEqual(targets[0], counts[0]);
            Assert.AreEqual(0, carries[0], "nothing banks on a full counter");
            Assert.IsTrue(Enumerable.Range(1, counts.Length - 1).All(i => gained[i] > 0 || carries[i] > 0), "the value goes to the others");
        }

        [TestMethod]
        public void Nothing_Banks_Once_All_Eight_Are_Full()
        {
            var cfg = TriuneEarning.Defaults();
            var counts = Targets(cfg, 12);
            var carries = new double[counts.Length];
            var gained = AugPool.Spend(1e15, counts, carries, Targets(cfg, 12), AugPool.Counters);
            Assert.IsTrue(gained.All(g => g == 0));
            Assert.IsTrue(carries.All(c => c == 0));
            // a huge kill value fills every counter to its target, never past it
            counts = Entries(cfg, 12);
            carries = new double[counts.Length];
            AugPool.Spend(1e18, counts, carries, Targets(cfg, 12), AugPool.Counters);
            CollectionAssert.AreEqual(Targets(cfg, 12), counts);
            Assert.IsTrue(carries.All(c => c == 0));
        }

        [TestMethod]
        public void A_Carry_That_Covers_Its_Need_Still_Buys()
        {
            // a counter whose carry already covers the rest of its need gets no new value (its net need is 0), but it must
            // still spend that carry - before, a kill with every open counter like that bought nothing, ever again
            var cfg = TriuneEarning.Defaults();
            var targets = Targets(cfg, 11);
            var counts = targets.Select(t => t - 1).ToArray();
            var carries = new double[counts.Length];
            for (var i = 0; i < counts.Length; i++)
                carries[i] = AugPool.Need(AugPool.Counters[i], counts[i], targets[i]) * 2;
            var gained = AugPool.Spend(1, counts, carries, targets, AugPool.Counters);
            Assert.IsTrue(gained.All(g => g == 1), string.Join(",", gained));
            CollectionAssert.AreEqual(targets, counts);
            Assert.IsTrue(carries.All(c => c == 0), "a filled counter keeps no carry");
        }

        [TestMethod]
        public void A_Bad_Value_Or_Carry_Never_Mints_Augs()
        {
            var cfg = TriuneEarning.Defaults();
            var counts = Entries(cfg, 11);
            var carries = Enumerable.Repeat(double.NaN, counts.Length).ToArray();
            Assert.IsTrue(AugPool.Spend(double.NaN, counts, carries, Targets(cfg, 11), AugPool.Counters).All(g => g == 0));
            Assert.IsTrue(AugPool.Spend(-5, counts, carries, Targets(cfg, 11), AugPool.Counters).All(g => g == 0));
            Assert.IsTrue(AugPool.Spend(double.PositiveInfinity, counts, carries, Targets(cfg, 11), AugPool.Counters).All(g => g == 0));
            // a NaN carry reads as 0
            AugPool.Spend(1e6, counts, carries, Targets(cfg, 11), AugPool.Counters);
            Assert.IsTrue(carries.All(c => double.IsFinite(c) && c >= 0));
        }

        [TestMethod]
        public void A_Floor_Pace_Week_Pays_The_Tier_In_The_Slow_Weeks()
        {
            // 200 kph around the clock = the first band (33,600 kills a week): the tier's value in SlowWeeks
            var cfg = TriuneEarning.Defaults();
            foreach (var tier in new[] { 11, 12, 13, 14 })
            {
                var row = cfg.Tiers.Single(r => r.Tier == tier);
                var week = 0.0;
                for (var k = 0; k < 33_600; k++)
                    week += AugPool.KillValue(cfg, row, k);
                Assert.AreEqual(AugPool.TierValue(cfg, tier) / row.SlowWeeks, week, week * 1e-6, $"T{tier}");
                // past both bands a kill adds nothing
                Assert.AreEqual(0, AugPool.KillValue(cfg, row, 67_200));
            }
        }

        [TestMethod]
        public void Kills_Per_Chance_Is_Rounded_And_Bounded()
        {
            Assert.AreEqual(0, TriuneEarning.KillsPer(0));
            Assert.AreEqual(0, TriuneEarning.KillsPer(double.NaN));
            Assert.AreEqual(4, TriuneEarning.KillsPer(0.25));
            Assert.AreEqual(1, TriuneEarning.KillsPer(1));
            Assert.AreEqual(TriuneEarning.MaxKillsPerReward, TriuneEarning.KillsPer(1e-30));
        }
    }
}
