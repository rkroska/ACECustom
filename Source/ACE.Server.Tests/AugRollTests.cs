using System;
using System.Linq;

using ACE.Server.Managers.ZoneControl;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// The T11-T14 kill roll (owner 2026-11-28, AugRoll): the 1 in N chance, the 80 / 20 pick between the attack skills and
    /// Creature / Item / Life, the re-roll to uncapped augs, the hourly safety cap and the stored settings. Pure rules.
    /// </summary>
    [TestClass]
    public class AugRollTests
    {
        [TestMethod]
        public void Hour_Cap_Survives_A_Clock_Put_Back_One_Hour_After_Another_Player_Rolled()
        {
            AugRoll.ClearHourCounts();
            var h = new DateTime(2026, 11, 29, 10, 15, 0, DateTimeKind.Utc);
            Assert.IsTrue(AugRoll.TakeHourSlot(1, 1, h), "A takes its one slot in hour H");
            Assert.IsTrue(AugRoll.TakeHourSlot(2, 1, h.AddHours(1)), "B rolls in H+1 (the hourly clean-up runs)");
            Assert.IsFalse(AugRoll.TakeHourSlot(1, 1, h), "the clock put back to H: A's slot is still taken");
            AugRoll.ClearHourCounts();
        }

        private static readonly AugPool.Counter[] Cs = AugPool.Counters;

        private static int Idx(string name) => Array.FindIndex(Cs, c => c.Name == name);

        private static bool[] Open(params string[] names) => Cs.Select(c => names.Contains(c.Name)).ToArray();

        private static bool[] AllOpen() => Cs.Select(_ => true).ToArray();

        [TestMethod]
        public void Hits_Is_One_In_N()
        {
            Assert.IsTrue(AugRoll.Hits(0.0, 154));
            Assert.IsTrue(AugRoll.Hits(1.0 / 154 - 1e-12, 154));
            Assert.IsFalse(AugRoll.Hits(1.0 / 154, 154));
            Assert.IsFalse(AugRoll.Hits(0.5, 154));
            Assert.IsTrue(AugRoll.Hits(0.999, 1));          // 1 in 1 = every kill
            Assert.IsFalse(AugRoll.Hits(0.0, 0));           // off
            Assert.IsFalse(AugRoll.Hits(0.0, double.NaN));
            Assert.IsFalse(AugRoll.Hits(0.0, double.PositiveInfinity));
        }

        [TestMethod]
        public void Weights_Are_80_To_The_Attack_Skills_Evenly()
        {
            // five attack skills since 2026-12-14 (Summon joined War / Void / Melee / Missile): 16% each
            Assert.AreEqual(0.16, AugRoll.Weight(Cs, Idx("Void"), 0.8), 1e-12);
            Assert.AreEqual(0.16, AugRoll.Weight(Cs, Idx("War"), 0.8), 1e-12);
            Assert.AreEqual(0.16, AugRoll.Weight(Cs, Idx("Summon"), 0.8), 1e-12);
            Assert.AreEqual(0.2 / 3, AugRoll.Weight(Cs, Idx("Creature"), 0.8), 1e-12);
            Assert.AreEqual(1.0, Enumerable.Range(0, Cs.Length).Sum(i => AugRoll.Weight(Cs, i, 0.8)), 1e-12);
            // a bad stored share falls back to 80%
            Assert.AreEqual(0.16, AugRoll.Weight(Cs, Idx("Melee"), double.NaN), 1e-12);
        }

        [TestMethod]
        public void Pick_Follows_The_Weights_When_All_Open()
        {
            // a fine sweep of the roll = the exact share each aug gets
            const int n = 100_000;
            var hits = new int[Cs.Length];
            for (var k = 0; k < n; k++)
                hits[AugRoll.Pick((k + 0.5) / n, AllOpen(), Cs, 0.8)]++;
            foreach (var name in new[] { "War", "Void", "Melee", "Missile", "Summon" })
                Assert.AreEqual(0.16, hits[Idx(name)] / (double)n, 0.001, name);
            foreach (var name in new[] { "Creature", "Item", "Life" })
                Assert.AreEqual(0.2 / 3, hits[Idx(name)] / (double)n, 0.001, name);
        }

        [TestMethod]
        public void A_Capped_Aug_Re_Rolls_To_The_Open_Ones()
        {
            // Void full: its 16% spreads over the other seven by their weights (War / Melee / Missile / Summon 0.16, the rest 0.0667)
            var open = AllOpen();
            open[Idx("Void")] = false;
            const int n = 100_000;
            var hits = new int[Cs.Length];
            for (var k = 0; k < n; k++)
                hits[AugRoll.Pick((k + 0.5) / n, open, Cs, 0.8)]++;
            Assert.AreEqual(0, hits[Idx("Void")]);
            Assert.AreEqual(0.16 / 0.84, hits[Idx("War")] / (double)n, 0.001);
            Assert.AreEqual(0.16 / 0.84, hits[Idx("Summon")] / (double)n, 0.001);
            Assert.AreEqual(0.2 / 3 / 0.84, hits[Idx("Life")] / (double)n, 0.001);

            // only Creature open: every hit goes there
            for (var k = 0; k < 100; k++)
                Assert.AreEqual(Idx("Creature"), AugRoll.Pick(k / 100.0, Open("Creature"), Cs, 0.8));
        }

        [TestMethod]
        public void Creature_Item_Life_Full_Stops_The_Roll()
        {
            // a T15 player (6,000 / 4,000 / 4,000) counted as T14 only for Enlightenment: C/I/L full at T14, skills open - no roll
            Assert.IsTrue(AugRoll.CilDone(Open("War", "Void", "Melee", "Missile", "Summon"), Cs));
            Assert.IsFalse(AugRoll.CilDone(Open("Life", "War"), Cs), "one of C/I/L still open: the roll goes on");
            Assert.IsFalse(AugRoll.CilDone(Open("Creature"), Cs));
            Assert.IsTrue(AugRoll.CilDone(Open(), Cs));
        }

        [TestMethod]
        public void All_Capped_Means_No_Pick()
        {
            Assert.AreEqual(-1, AugRoll.Pick(0.3, Open(), Cs, 0.8));
        }

        [TestMethod]
        public void A_100_Percent_Share_Still_Pays_The_Others_Once_The_Skills_Are_Full()
        {
            // rollattack 100 with every attack skill full: Creature / Item / Life share evenly, never a lost hit
            var open = Open("Creature", "Item", "Life");
            var seen = Enumerable.Range(0, 300).Select(k => AugRoll.Pick(k / 300.0, open, Cs, 1.0)).Distinct().OrderBy(i => i).ToArray();
            CollectionAssert.AreEquivalent(new[] { Idx("Creature"), Idx("Item"), Idx("Life") }, seen);
        }

        [TestMethod]
        public void Pick_At_The_Edges_Stays_Inside()
        {
            Assert.AreEqual(Array.FindIndex(AllOpen(), o => o), AugRoll.Pick(0.0, AllOpen(), Cs, 0.8));
            Assert.AreEqual(Cs.Length - 1, AugRoll.Pick(1.0, AllOpen(), Cs, 0.8));
            Assert.IsTrue(AugRoll.Pick(double.NaN, AllOpen(), Cs, 0.8) >= 0);
        }

        [TestMethod]
        public void Hourly_Cap_Counts_Kills_And_Turns_With_The_Hour()
        {
            AugRoll.ClearHourCounts();
            var t = new DateTime(2026, 11, 28, 10, 15, 0, DateTimeKind.Utc);
            const uint guid = 0x50000001;
            for (var k = 0; k < 3; k++)
                Assert.IsTrue(AugRoll.TakeHourSlot(guid, 3, t));
            Assert.IsFalse(AugRoll.TakeHourSlot(guid, 3, t));
            Assert.AreEqual(3, AugRoll.HourCount(guid, t));
            // another character has its own count
            Assert.IsTrue(AugRoll.TakeHourSlot(0x50000002, 3, t));
            // the next clock hour starts again
            Assert.IsTrue(AugRoll.TakeHourSlot(guid, 3, t.AddMinutes(45)));
            Assert.AreEqual(1, AugRoll.HourCount(guid, t.AddMinutes(45)));
            // the clock steps back an hour: it counts against the stored (later) hour, never a fresh start
            Assert.IsTrue(AugRoll.TakeHourSlot(guid, 3, t));
            Assert.AreEqual(2, AugRoll.HourCount(guid, t.AddMinutes(45)));
            Assert.IsTrue(AugRoll.TakeHourSlot(guid, 3, t));
            Assert.IsFalse(AugRoll.TakeHourSlot(guid, 3, t), "the stepped-back hour cannot reopen the cap");
            // the clock ran far forward and was put right: a stored hour more than one ahead starts fresh (no lockout)
            AugRoll.ClearHourCounts();
            for (var k = 0; k < 3; k++)
                Assert.IsTrue(AugRoll.TakeHourSlot(guid, 3, t.AddHours(5)));
            Assert.IsTrue(AugRoll.TakeHourSlot(guid, 3, t), "a stored hour 5 ahead must not lock the cap");
            Assert.AreEqual(1, AugRoll.HourCount(guid, t));
            // 0 = no cap
            for (var k = 0; k < 10; k++)
                Assert.IsTrue(AugRoll.TakeHourSlot(guid, 0, t));
            AugRoll.ClearHourCounts();
        }

        [TestMethod]
        public void Stored_Settings_Are_Bounded_And_T11_T14_Only()
        {
            var cfg = TriuneEarning.Defaults();
            Assert.AreEqual(0, cfg.Tiers.Single(r => r.Tier == 11).RollOdds);   // off by default: the pool as before
            Assert.AreEqual(0.8, cfg.RollAttackShare, 1e-12);
            Assert.AreEqual(1000, cfg.RollMaxPerHour);

            cfg.Tiers.Single(r => r.Tier == 11).RollOdds = 154;
            cfg.Tiers.Single(r => r.Tier == 12).RollOdds = 0.3;          // below 1 -> 1
            cfg.Tiers.Single(r => r.Tier == 13).RollOdds = double.NaN;   // bad -> off
            cfg.Tiers.Single(r => r.Tier == 14).RollOdds = 1e12;         // too big -> the max
            cfg.Tiers.Single(r => r.Tier == 15).RollOdds = 100;          // T15+ has it too (step 2): band 1
            cfg.Tiers.Single(r => r.Tier == 15).RollOdds2 = 300;         // band 2 - T15+ only
            cfg.Tiers.Single(r => r.Tier == 11).RollOdds2 = 300;         // T11-T14 have no bands -> 0
            cfg.RollAttackShare = 3;
            cfg.RollMaxPerHour = -5;
            cfg = TriuneEarning.Normalize(cfg);
            Assert.AreEqual(154, cfg.Tiers.Single(r => r.Tier == 11).RollOdds);
            Assert.AreEqual(1, cfg.Tiers.Single(r => r.Tier == 12).RollOdds);
            Assert.AreEqual(0, cfg.Tiers.Single(r => r.Tier == 13).RollOdds);
            Assert.AreEqual(AugRoll.MaxOdds, cfg.Tiers.Single(r => r.Tier == 14).RollOdds);
            Assert.AreEqual(100, cfg.Tiers.Single(r => r.Tier == 15).RollOdds);
            Assert.AreEqual(300, cfg.Tiers.Single(r => r.Tier == 15).RollOdds2);
            Assert.AreEqual(0, cfg.Tiers.Single(r => r.Tier == 11).RollOdds2);
            Assert.AreEqual(0, cfg.Tiers.Single(r => r.Tier == 16).RollOdds);   // off by default: the old T15+ rewards
            Assert.AreEqual(0.8, cfg.RollAttackShare, 1e-12);
            Assert.AreEqual(0, cfg.RollMaxPerHour);
            Assert.IsTrue(AugRoll.IsOn(cfg.Tiers.Single(r => r.Tier == 11)));
            Assert.IsFalse(AugRoll.IsOn(cfg.Tiers.Single(r => r.Tier == 13)));
        }

        [TestMethod]
        public void T15_Odds_Follow_The_Weekly_Bands()
        {
            // T15+ (step 2): floor 250 / ceiling 500 kph -> bands of 42,000 + 42,000 kills a week
            var row = new TriuneTierRow { Tier = 15, FloorKph = 250, CeilingKph = 500, RollOdds = 96, RollOdds2 = 285 };
            Assert.AreEqual(42_000, TriuneEarning.Band1Kills(row), 1e-9);
            Assert.AreEqual(96, AugRoll.OddsFor(row, false, 0));
            Assert.AreEqual(96, AugRoll.OddsFor(row, false, 41_999));
            Assert.AreEqual(285, AugRoll.OddsFor(row, false, 42_000));
            Assert.AreEqual(285, AugRoll.OddsFor(row, false, 83_999));
            Assert.AreEqual(0, AugRoll.OddsFor(row, false, 84_000));      // past the ceiling: the full roll stops (SkillOnlyOddsFor goes on)
            // no band-2 odds: nothing after band 1
            row.RollOdds2 = 0;
            Assert.AreEqual(0, AugRoll.OddsFor(row, false, 50_000));
            // T11-T14: no bands, the odds every kill however many kills
            var t11 = new TriuneTierRow { Tier = 11, RollOdds = 56 };
            Assert.AreEqual(56, AugRoll.OddsFor(t11, true, 10_000_000));
            // off
            Assert.AreEqual(0, AugRoll.OddsFor(new TriuneTierRow { Tier = 15 }, false, 0));
            Assert.AreEqual(0, AugRoll.CleanOdds(double.NaN));
            Assert.AreEqual(1, AugRoll.CleanOdds(0.4));
            // whole odds only: chat and the card show the same "1 in N" the roll uses
            Assert.AreEqual(1, AugRoll.CleanOdds(1.4));
            Assert.AreEqual(97, AugRoll.CleanOdds(96.6));
        }

        [TestMethod]
        public void T15_Has_No_Floor_A_Low_Skill_Still_Gets_Picked()
        {
            // the pick only asks "under the tier's end": a 1,000 Void at T16 (end 5,000, no 4,000 floor) is open like any other
            var cfg = TriuneEarning.Defaults();
            var open = AugRoll.OpenMask(Counts(c: 6500, i: 4500, l: 4500, war: 4500, voidc: 1000, melee: 4500, missile: 4500, summon: 4500), Targets(cfg, 16));
            Assert.IsTrue(open[Idx("Void")], "a 1,000 Void is under T16's end");
            Assert.IsFalse(AugRoll.CilDone(open, Cs));
            var hits = new int[Cs.Length];
            for (var k = 0; k < 10_000; k++)
                hits[AugRoll.Pick((k + 0.5) / 10_000, open, Cs, 0.8)]++;
            Assert.AreEqual(0.16, hits[Idx("Void")] / 10_000.0, 0.001, "the low Void gets its full 16%");
        }

        [TestMethod]
        public void A_Low_Summon_Is_Open_And_Picked_Like_The_Other_Skills()
        {
            // 2026-12-14: Summon is an attack school - a 1,250 Summon at T16 (end 5,000) is open and takes a skill's share
            var cfg = TriuneEarning.Defaults();
            var open = AugRoll.OpenMask(Counts(c: 6500, i: 4500, l: 4500, war: 5000, voidc: 5000, melee: 5000, missile: 5000, summon: 1250), Targets(cfg, 16));
            Assert.IsTrue(open[Idx("Summon")]);
            Assert.IsTrue(AugRoll.AnySchoolOpen(open, Cs));
            var hits = new int[Cs.Length];
            for (var k = 0; k < 10_000; k++)
                hits[AugRoll.Pick((k + 0.5) / 10_000, open, Cs, 0.8)]++;
            // the four full: Summon's 0.16 against Creature / Item / Life's 0.2 between them
            Assert.AreEqual(0.16 / 0.36, hits[Idx("Summon")] / 10_000.0, 0.001);
            // past the T15+ bands (skills only) a hit that picks Summon still adds
            Assert.AreEqual(Idx("Summon"), AugRoll.PickSkillOnly(0.999, open, Cs, 0.8));
        }

        private static long[] Counts(long c, long i, long l, long war, long voidc, long melee, long missile, long summon)
        {
            var by = new System.Collections.Generic.Dictionary<string, long> { ["Creature"] = c, ["Item"] = i, ["Life"] = l, ["War"] = war, ["Void"] = voidc, ["Melee"] = melee, ["Missile"] = missile, ["Summon"] = summon };
            return Cs.Select(x => by[x.Name]).ToArray();
        }

        private static long[] Targets(TriuneEarning.Config cfg, int tier) => Cs.Select(c => AugPool.Target(cfg, tier, c)).ToArray();

        [TestMethod]
        public void Open_Mask_Is_Under_The_Tiers_End()
        {
            // one short of the end = open, at the end = closed
            var t = Targets(TriuneEarning.Defaults(), 14);
            var open = AugRoll.OpenMask(t.Select(x => x - 1).ToArray(), t);
            Assert.IsTrue(open.All(o => o));
            Assert.IsTrue(AugRoll.OpenMask(t, t).All(o => !o));
        }

        [TestMethod]
        public void Tier_Ends_Are_The_Next_Gate()
        {
            // T14 ends at T15's gate (6,000 / 4,000 / 4,000, the skills on the Item ladder); T15 at 6,500 / 4,500; T16 at 7,000 / 5,000
            var cfg = TriuneEarning.Defaults();
            Assert.AreEqual(6000, AugPool.Target(cfg, 14, Cs[Idx("Creature")]));
            Assert.AreEqual(4000, AugPool.Target(cfg, 14, Cs[Idx("Life")]));
            Assert.AreEqual(4000, AugPool.Target(cfg, 14, Cs[Idx("Void")]));
            Assert.AreEqual(6500, AugPool.Target(cfg, 15, Cs[Idx("Creature")]));
            Assert.AreEqual(4500, AugPool.Target(cfg, 15, Cs[Idx("Item")]));
            Assert.AreEqual(4500, AugPool.Target(cfg, 15, Cs[Idx("War")]));
            Assert.AreEqual(7000, AugPool.Target(cfg, 16, Cs[Idx("Creature")]));
            Assert.AreEqual(5000, AugPool.Target(cfg, 16, Cs[Idx("Missile")]));
        }

        [TestMethod]
        public void Full_Creature_Item_Life_At_T14_Is_Done_Even_With_Skills_Open()
        {
            // owner 2026-11-29: a 6,000 / 4,000 / 4,000 player held at T14 by Enlightenment never farms the skills there
            var open = AugRoll.OpenMask(Counts(c: 6000, i: 4000, l: 4000, war: 2000, voidc: 3999, melee: 0, missile: 0, summon: 1000), Targets(TriuneEarning.Defaults(), 14));
            Assert.IsTrue(open[Idx("Void")] && open[Idx("War")] && open[Idx("Summon")], "the skills are still under the end");
            Assert.IsTrue(AugRoll.CilDone(open, Cs), "but the tier is done");
            // one Life short: the tier goes on
            open = AugRoll.OpenMask(Counts(c: 6000, i: 4000, l: 3999, war: 2000, voidc: 3999, melee: 0, missile: 0, summon: 1000), Targets(TriuneEarning.Defaults(), 14));
            Assert.IsFalse(AugRoll.CilDone(open, Cs));
        }

        [TestMethod]
        public void Normalize_Keeps_Band_2_Odds_At_T15_Plus_Only()
        {
            var cfg = new TriuneEarning.Config { Tiers = new System.Collections.Generic.List<TriuneTierRow>
            {
                new TriuneTierRow { Tier = 14, RollOdds = 342, RollOdds2 = 500 },
                new TriuneTierRow { Tier = 16, RollOdds = 96, RollOdds2 = 285 },
            } };
            cfg = TriuneEarning.Normalize(cfg);
            Assert.AreEqual(0, cfg.Tiers.Single(r => r.Tier == 14).RollOdds2);
            Assert.AreEqual(342, cfg.Tiers.Single(r => r.Tier == 14).RollOdds);
            Assert.AreEqual(96, cfg.Tiers.Single(r => r.Tier == 16).RollOdds);
            Assert.AreEqual(285, cfg.Tiers.Single(r => r.Tier == 16).RollOdds2);
        }

        [TestMethod]
        public void A_Stored_Minus_Zero_Share_Reads_As_Zero()
        {
            var cfg = TriuneEarning.Normalize(new TriuneEarning.Config { RollAttackShare = -0.0 });
            Assert.IsFalse(double.IsNegative(cfg.RollAttackShare));
            Assert.AreEqual("0%", $"{cfg.RollAttackShare * 100:0.#}%");
        }

        [TestMethod]
        public void Wire_Numbers_Never_Overflow()
        {
            Assert.AreEqual(0, TriuneEarning.ToWire(double.NaN));
            Assert.AreEqual(0, TriuneEarning.ToWire(double.PositiveInfinity));
            Assert.AreEqual(0, TriuneEarning.ToWire(-5));
            Assert.AreEqual(long.MaxValue / 2, TriuneEarning.ToWire(1e300));
            Assert.AreEqual(3, TriuneEarning.ToWire(2.6));
        }

        [TestMethod]
        public void Odds_At_A_Weeks_Start_Are_Band_1_And_Past_Both_Bands_Nothing()
        {
            // the week's count picks the band (Credit sets it to 0 when the week turns): 0 kills = band 1, past both = nothing
            var row = new TriuneTierRow { Tier = 16, FloorKph = 250, CeilingKph = 500, RollOdds = 96, RollOdds2 = 285 };
            var b1 = TriuneEarning.Band1Kills(row);
            Assert.AreEqual(0, AugRoll.OddsFor(row, false, b1 + TriuneEarning.Band2Kills(row)), "past both bands: the full roll stops (SkillOnlyOddsFor goes on)");
            Assert.AreEqual(96, AugRoll.OddsFor(row, false, 0), "the week turned: band 1 again");
        }

        [TestMethod]
        public void Old_Stored_Json_Without_The_Roll_Keeps_The_Pool()
        {
            var json = "{\"DripEnabled\":true,\"Tiers\":[{\"Tier\":11,\"SlowWeeks\":5.85,\"FastWeeks\":3.9,\"Points\":500}]}";
            var cfg = TriuneEarning.Normalize(Newtonsoft.Json.JsonConvert.DeserializeObject<TriuneEarning.Config>(json));
            Assert.IsFalse(AugRoll.IsOn(cfg.Tiers.Single(r => r.Tier == 11)));
            Assert.AreEqual(0.8, cfg.RollAttackShare, 1e-12);
            Assert.AreEqual(1000, cfg.RollMaxPerHour);
        }

        // -- T15+ past both weekly bands (owner 2026-12-03): the attack skills keep the second band's odds, Creature / Item /
        //    Life keep the stop --

        private static TriuneTierRow BandRollRow() => new TriuneTierRow { Tier = 16, FloorKph = 250, CeilingKph = 500, RollOdds = 96, RollOdds2 = 285 };

        [TestMethod]
        public void Past_Both_Bands_The_Skills_Keep_The_Second_Bands_Odds()
        {
            // floor 250 / ceiling 500 kph: the bands end at 42,000 and 84,000 kills
            var cfg = TriuneEarning.Defaults();
            var row = BandRollRow();
            Assert.AreEqual(0, AugRoll.SkillOnlyOddsFor(cfg, row, false, 0), "band 1: the full roll");
            Assert.AreEqual(0, AugRoll.SkillOnlyOddsFor(cfg, row, false, 83_999), "band 2: the full roll");
            Assert.AreEqual(285, AugRoll.SkillOnlyOddsFor(cfg, row, false, 84_000));
            Assert.AreEqual(285, AugRoll.SkillOnlyOddsFor(cfg, row, false, 10_000_000), "no hard stop");
            Assert.AreEqual(285, AugRoll.SkillOnlyOddsFor(cfg, row, false, double.PositiveInfinity), "the rest of the week (the card, /aug)");
            Assert.AreEqual(0, AugRoll.OddsFor(row, false, 84_000), "the full roll (Creature / Item / Life too) still stops");
            // every kill rolls one way or the other, never both, never neither
            foreach (var k in new double[] { 0, 41_999, 42_000, 83_999, 84_000, 1e9 })
                Assert.IsTrue((AugRoll.OddsFor(row, false, k) >= 1) != (AugRoll.SkillOnlyOddsFor(cfg, row, false, k) >= 1), $"kill {k}");
        }

        [TestMethod]
        public void The_Skills_Only_Roll_Is_Off_With_Skillstop_No_Band_2_Odds_No_Bands_Or_No_Roll()
        {
            var cfg = TriuneEarning.Defaults();
            cfg.SkillsStopWeekly = true;
            Assert.AreEqual(0, AugRoll.SkillOnlyOddsFor(cfg, BandRollRow(), false, 84_000), "'skillstop on' = the old hard stop");
            cfg.SkillsStopWeekly = false;
            var noBand2 = BandRollRow();
            noBand2.RollOdds2 = 0;
            Assert.AreEqual(0, AugRoll.SkillOnlyOddsFor(cfg, noBand2, false, 84_000), "no band-2 odds: nothing past it either");
            Assert.AreEqual(0, AugRoll.SkillOnlyOddsFor(cfg, BandRollRow(), true, 84_000), "T11-T14 have no bands (OddsFor rolls every kill)");
            Assert.AreEqual(0, AugRoll.SkillOnlyOddsFor(cfg, new TriuneTierRow { Tier = 16, RollOdds2 = 285 }, false, 1e9), "the roll off");
            Assert.AreEqual(0, AugRoll.SkillOnlyOddsFor(null, BandRollRow(), false, 84_000));
            Assert.AreEqual(0, AugRoll.SkillOnlyOddsFor(cfg, null, false, 84_000));
        }

        [TestMethod]
        public void A_Skills_Only_Hit_Keeps_Each_Skills_Band_2_Share_And_Loses_The_Rest()
        {
            // each open skill lands exactly as often as in band 2; a Creature / Item / Life pick adds nothing (no re-roll onto
            // the skills, which would speed them up past the bands)
            const int n = 70_000;
            foreach (var open in new[] { AllOpen(), Open("Item", "War", "Missile"), Open("Creature", "Void") })
            {
                var full = new int[Cs.Length];
                var only = new int[Cs.Length];
                var lost = 0;
                for (var k = 0; k < n; k++)
                {
                    var roll = (k + 0.5) / n;
                    full[AugRoll.Pick(roll, open, Cs, 0.8)]++;
                    var p = AugRoll.PickSkillOnly(roll, open, Cs, 0.8);
                    if (p < 0) lost++; else only[p]++;
                }
                for (var i = 0; i < Cs.Length; i++)
                    Assert.AreEqual(Cs[i].IsSchool ? full[i] : 0, only[i], Cs[i].Name);
                Assert.AreEqual(Enumerable.Range(0, Cs.Length).Where(i => !Cs[i].IsSchool).Sum(i => full[i]), lost);
            }
            Assert.AreEqual(-1, AugRoll.PickSkillOnly(0.3, Open("Creature", "Item", "Life"), Cs, 0.8), "no skill open: nothing");
            Assert.AreEqual(-1, AugRoll.PickSkillOnly(0.3, Open(), Cs, 0.8));
        }

        [TestMethod]
        public void Any_School_Open()
        {
            Assert.IsTrue(AugRoll.AnySchoolOpen(AllOpen(), Cs));
            Assert.IsTrue(AugRoll.AnySchoolOpen(Open("Missile"), Cs));
            Assert.IsTrue(AugRoll.AnySchoolOpen(Open("Creature", "Summon"), Cs), "Summon is an attack school (2026-12-14)");
            Assert.IsFalse(AugRoll.AnySchoolOpen(Open("Creature", "Item", "Life"), Cs));
            Assert.IsFalse(AugRoll.AnySchoolOpen(Open(), Cs));
        }

        [TestMethod]
        public void Rollattack_0_Has_No_Skills_Only_Roll()
        {
            // with no share for the attack skills every pick lands on Creature, Item or Life while one of them is open (and with
            // all three full the tier is done), so no hit past the bands could add: no odds there at all
            var cfg = TriuneEarning.Defaults();
            cfg.RollAttackShare = 0;
            Assert.AreEqual(0, AugRoll.SkillOnlyOddsFor(cfg, BandRollRow(), false, 84_000));
            const int n = 10_000;
            foreach (var open in new[] { AllOpen(), Open("Item", "War", "Missile"), Open("Life", "Void") })
                for (var k = 0; k < n; k++)
                    Assert.AreEqual(-1, AugRoll.PickSkillOnly((k + 0.5) / n, open, Cs, 0), $"roll {k}");
            cfg.RollAttackShare = 0.01;
            Assert.AreEqual(285, AugRoll.SkillOnlyOddsFor(cfg, BandRollRow(), false, 84_000), "any share at all: the odds go on");
        }

        [TestMethod]
        public void Rolls_Past_Bands_Only_While_Roll_Would_Grant_A_Skill()
        {
            // what /aug, the band-end chat line and the card read: Roll's own checks past the bands (owner 2026-12-03)
            var cfg = TriuneEarning.Defaults();
            var row = BandRollRow();
            Assert.IsTrue(AugRoll.RollsPastBands(cfg, row, AllOpen(), Cs));
            Assert.IsTrue(AugRoll.RollsPastBands(cfg, row, Open("Life", "Missile"), Cs), "one of C/I/L and one skill open");
            Assert.IsFalse(AugRoll.RollsPastBands(cfg, row, Open("War", "Void", "Melee", "Missile", "Summon"), Cs), "C/I/L full: the tier is done, Roll stops");
            Assert.IsTrue(AugRoll.RollsPastBands(cfg, row, Open("Item", "Summon"), Cs), "Summon is an attack school (2026-12-14)");
            Assert.IsFalse(AugRoll.RollsPastBands(cfg, row, Open("Creature", "Item", "Life"), Cs), "every skill at the tier's end");
            Assert.IsFalse(AugRoll.RollsPastBands(cfg, row, Open(), Cs));
            Assert.IsFalse(AugRoll.RollsPastBands(cfg, null, AllOpen(), Cs));
            var pool = BandRollRow();
            pool.Tier = 12;
            Assert.IsFalse(AugRoll.RollsPastBands(cfg, pool, AllOpen(), Cs), "T11-T14: no weekly bands");
            cfg.SkillsStopWeekly = true;
            Assert.IsFalse(AugRoll.RollsPastBands(cfg, row, AllOpen(), Cs), "'skillstop on'");
            cfg.SkillsStopWeekly = false;
            cfg.RollAttackShare = 0;
            Assert.IsFalse(AugRoll.RollsPastBands(cfg, row, AllOpen(), Cs), "'rollattack 0'");
        }
    }
}
