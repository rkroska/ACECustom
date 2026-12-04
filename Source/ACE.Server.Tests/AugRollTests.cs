using System;
using System.Linq;

using ACE.Server.Managers.ZoneControl;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// The T11-T14 kill roll (owner 2026-11-28, AugRoll): the 1 in N chance, the pick among the augs still under the tier's end
    /// (owner 2026-12-03: weighted by the luminance price, 2 for the cheapest to 1 for the dearest; the 80 / 20 attack-skill
    /// share is retired), the re-roll to uncapped augs, the hourly safety cap and the stored settings. Pure rules.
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
        public void The_Even_Share_Is_Five_Of_Eight_To_The_Schools()
        {
            // what the plugin page (rattack=) gets where the retired 'rollattack' went: the four attack skills and Summon (a school
            // since 2026-12-03) out of eight, all at one price (the real pick leans to the cheaper augs: CostWeights)
            Assert.AreEqual(8, Cs.Length);
            Assert.AreEqual(5, Cs.Count(c => c.IsSchool));
            Assert.AreEqual(5.0 / 8, AugRoll.EvenAttackShare, 1e-12);
            Assert.AreEqual(625, TriuneEarning.ToWire(AugRoll.EvenAttackShare * 1000));
        }

        [TestMethod]
        public void Every_Aug_Is_Equally_Likely_When_All_Are_Open()
        {
            // the pick with no weights (all at one price): a fine sweep of the roll = the exact share each aug gets, 1 in 8 each
            const int n = 80_000;
            var hits = new int[Cs.Length];
            for (var k = 0; k < n; k++)
                hits[AugRoll.Pick((k + 0.5) / n, AllOpen())]++;
            foreach (var c in Cs)
                Assert.AreEqual(n / 8, hits[Idx(c.Name)], c.Name);
        }

        [TestMethod]
        public void A_Capped_Aug_Re_Rolls_To_The_Open_Ones()
        {
            // Void full: the other seven share every hit, 1 in 7 each
            var open = AllOpen();
            open[Idx("Void")] = false;
            const int n = 70_000;
            var hits = new int[Cs.Length];
            for (var k = 0; k < n; k++)
                hits[AugRoll.Pick((k + 0.5) / n, open)]++;
            Assert.AreEqual(0, hits[Idx("Void")]);
            foreach (var c in Cs.Where(c => c.Name != "Void"))
                Assert.AreEqual(n / 7, hits[Idx(c.Name)], c.Name);

            // only Creature open: every hit goes there
            for (var k = 0; k < 100; k++)
                Assert.AreEqual(Idx("Creature"), AugRoll.Pick(k / 100.0, Open("Creature")));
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
            Assert.AreEqual(-1, AugRoll.Pick(0.3, Open()));
        }

        [TestMethod]
        public void With_The_Skills_Full_Creature_Item_Life_Share_Every_Hit()
        {
            // every attack skill and Summon full: Creature / Item / Life share evenly, never a lost hit
            var open = Open("Creature", "Item", "Life");
            var seen = Enumerable.Range(0, 300).Select(k => AugRoll.Pick(k / 300.0, open)).Distinct().OrderBy(i => i).ToArray();
            CollectionAssert.AreEquivalent(new[] { Idx("Creature"), Idx("Item"), Idx("Life") }, seen);
        }

        [TestMethod]
        public void Pick_At_The_Edges_Stays_Inside()
        {
            Assert.AreEqual(Array.FindIndex(AllOpen(), o => o), AugRoll.Pick(0.0, AllOpen()));
            Assert.AreEqual(Cs.Length - 1, AugRoll.Pick(1.0, AllOpen()));
            Assert.AreEqual(Cs.Length - 1, AugRoll.Pick(0.9999999999, AllOpen()));
            Assert.AreEqual(0, AugRoll.Pick(double.NaN, AllOpen()), "a bad roll reads as 0");
            Assert.AreEqual(0, AugRoll.Pick(-3, AllOpen()));
            Assert.AreEqual(Idx("Life"), AugRoll.Pick(1.0, Open("Creature", "Life")), "the top edge = the last open aug");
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
            Assert.AreEqual(1000, cfg.RollMaxPerHour);

            cfg.Tiers.Single(r => r.Tier == 11).RollOdds = 154;
            cfg.Tiers.Single(r => r.Tier == 12).RollOdds = 0.3;          // below 1 -> 1
            cfg.Tiers.Single(r => r.Tier == 13).RollOdds = double.NaN;   // bad -> off
            cfg.Tiers.Single(r => r.Tier == 14).RollOdds = 1e12;         // too big -> the max
            cfg.Tiers.Single(r => r.Tier == 15).RollOdds = 100;          // T15+ has it too (step 2): band 1
            cfg.Tiers.Single(r => r.Tier == 15).RollOdds2 = 300;         // band 2 - T15+ only
            cfg.Tiers.Single(r => r.Tier == 11).RollOdds2 = 300;         // T11-T14 have no bands -> 0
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
            var open = AugRoll.OpenMask(Counts(c: 6500, i: 4500, l: 4500, war: 4500, voidc: 1000, melee: 4500, missile: 4500, summon: 1250), Targets(cfg, 16));
            Assert.IsTrue(open[Idx("Void")], "a 1,000 Void is under T16's end");
            Assert.IsTrue(open[Idx("Summon")], "a 1,250 Summon too");
            Assert.IsFalse(AugRoll.CilDone(open, Cs));
            var hits = new int[Cs.Length];
            for (var k = 0; k < 8_000; k++)
                hits[AugRoll.Pick((k + 0.5) / 8_000, open)]++;
            Assert.AreEqual(1_000, hits[Idx("Void")], "the low Void gets its full 1 in 8");
            Assert.AreEqual(1_000, hits[Idx("Summon")], "the low Summon gets its full 1 in 8");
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
            Assert.IsTrue(open[Idx("Void")] && open[Idx("War")] && open[Idx("Summon")], "the skills and Summon are still under the end");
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
        public void A_Store_With_The_Retired_Share_Still_Reads_And_Drops_It()
        {
            // saved while 'rollattack' existed (2026-11-28 until this change): RollAttackShare is in the JSON - the rest reads as
            // stored, the share is gone at the next save
            var json = "{\"DripEnabled\":true,\"RollAttackShare\":0.8,\"RollMaxPerHour\":500,\"Tiers\":[{\"Tier\":11,\"RollOdds\":56}]}";
            var cfg = TriuneEarning.Normalize(Newtonsoft.Json.JsonConvert.DeserializeObject<TriuneEarning.Config>(json));
            Assert.IsTrue(cfg.DripEnabled);
            Assert.AreEqual(500, cfg.RollMaxPerHour);
            Assert.AreEqual(56, cfg.Tiers.Single(r => r.Tier == 11).RollOdds);
            Assert.IsFalse(Newtonsoft.Json.JsonConvert.SerializeObject(cfg).Contains("RollAttackShare"));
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
                    full[AugRoll.Pick(roll, open)]++;
                    var p = AugRoll.PickSkillOnly(roll, open, Cs);
                    if (p < 0) lost++; else only[p]++;
                }
                for (var i = 0; i < Cs.Length; i++)
                    Assert.AreEqual(Cs[i].IsSchool ? full[i] : 0, only[i], Cs[i].Name);
                Assert.AreEqual(Enumerable.Range(0, Cs.Length).Where(i => !Cs[i].IsSchool).Sum(i => full[i]), lost);
            }
            Assert.AreEqual(-1, AugRoll.PickSkillOnly(0.3, Open("Creature", "Item", "Life"), Cs), "no skill open: nothing");
            Assert.AreEqual(-1, AugRoll.PickSkillOnly(0.3, Open(), Cs));
            // all eight open: a skills-only hit counts 5 times in 8 (each school 1 in 8, as in band 2)
            var counted = Enumerable.Range(0, 8_000).Count(k => AugRoll.PickSkillOnly((k + 0.5) / 8_000, AllOpen(), Cs) >= 0);
            Assert.AreEqual(5_000, counted);
        }

        // -- the price weights (owner 2026-12-03: "I want the cheaper augs to drop more often but not over shadow the other augs
        //    that would be more expensive to raise") --

        /// <summary>Shadowfell's counts at T14 (2026-11-30 /aug; Item and War from Rampart 2026-12-01).</summary>
        private static long[] ShadowT14() => Counts(c: 5738, i: 3786, l: 3693, war: 3532, voidc: 172, melee: 3001, missile: 2251, summon: 1000);

        [TestMethod]
        public void Price_Weights_Run_From_2_For_The_Cheapest_To_1_For_The_Dearest()
        {
            // next +1 at these counts: Void 0.22B (cheapest), Summon 1.65B, Missile 9.46B, Melee 50.4B, War 59.3B, Life 112.4B,
            // Creature 134.3B, Item 149.9B (dearest)
            var w = AugRoll.CostWeights(ShadowT14(), AllOpen(), Cs);
            Assert.AreEqual(2.0, w[Idx("Void")], 1e-9);
            Assert.AreEqual(1.0, w[Idx("Item")], 1e-9);
            Assert.AreEqual(1.990449, w[Idx("Summon")], 1e-5);
            Assert.AreEqual(1.938313, w[Idx("Missile")], 1e-5);
            Assert.AreEqual(1.664674, w[Idx("Melee")], 1e-5);
            Assert.AreEqual(1.605095, w[Idx("War")], 1e-5);
            Assert.AreEqual(1.251074, w[Idx("Life")], 1e-5);
            Assert.AreEqual(1.104605, w[Idx("Creature")], 1e-5);
            // the schools are the cheap ones here: 73% of the hits (even pick 62.5%)
            Assert.AreEqual(0.732705, AugRoll.SchoolShare(w, AllOpen(), Cs), 1e-5);
        }

        [TestMethod]
        public void Price_Weights_Stay_Within_2_To_1_And_Follow_The_Price()
        {
            var rnd = new Random(20261203);
            for (var run = 0; run < 2_000; run++)
            {
                var counts = Cs.Select(_ => (long)rnd.Next(0, 6_001)).ToArray();
                var open = Cs.Select(_ => rnd.Next(0, 4) > 0).ToArray();
                var w = AugRoll.CostWeights(counts, open, Cs);
                var prices = Cs.Select((c, i) => AugPool.Price(c, counts[i])).ToArray();
                var openIdx = Enumerable.Range(0, Cs.Length).Where(i => open[i]).ToArray();
                foreach (var i in Enumerable.Range(0, Cs.Length).Where(i => !open[i]))
                    Assert.AreEqual(0.0, w[i], "a full aug weighs nothing");
                foreach (var i in openIdx)
                {
                    Assert.IsTrue(w[i] >= AugRoll.DearWeight - 1e-12 && w[i] <= AugRoll.CheapWeight + 1e-12, $"run {run}: {Cs[i].Name} {w[i]}");
                    foreach (var j in openIdx)
                        if (prices[i] < prices[j])
                            Assert.IsTrue(w[i] >= w[j], $"run {run}: the cheaper {Cs[i].Name} weighs less than {Cs[j].Name}");
                }
                if (openIdx.Length > 1 && openIdx.Select(i => prices[i]).Distinct().Count() > 1)
                {
                    Assert.AreEqual(AugRoll.CheapWeight, openIdx.Max(i => w[i]), 1e-12);
                    Assert.AreEqual(AugRoll.DearWeight, openIdx.Min(i => w[i]), 1e-12);
                }
            }
        }

        [TestMethod]
        public void One_Price_Or_One_Open_Aug_Is_An_Even_Pick()
        {
            // War, Melee and Missile share the luminance rule: at one count they cost the same
            var counts = Counts(c: 5000, i: 3000, l: 3000, war: 2600, voidc: 3000, melee: 2600, missile: 2600, summon: 3000);
            var w = AugRoll.CostWeights(counts, Open("War", "Melee", "Missile"), Cs);
            foreach (var name in new[] { "War", "Melee", "Missile" })
                Assert.AreEqual(AugRoll.DearWeight, w[Idx(name)], name);
            Assert.AreEqual(0.0, w[Idx("Void")]);
            w = AugRoll.CostWeights(counts, Open("Life"), Cs);
            Assert.AreEqual(AugRoll.DearWeight, w[Idx("Life")]);
            Assert.IsTrue(AugRoll.CostWeights(counts, Open(), Cs).All(x => x == 0));
        }

        [TestMethod]
        public void The_Weighted_Pick_Follows_The_Weights()
        {
            var open = AllOpen();
            var w = AugRoll.CostWeights(ShadowT14(), open, Cs);
            var total = w.Sum();
            const int n = 200_000;
            var hits = new int[Cs.Length];
            for (var k = 0; k < n; k++)
                hits[AugRoll.Pick((k + 0.5) / n, open, w)]++;
            for (var i = 0; i < Cs.Length; i++)
                Assert.AreEqual(w[i] / total, hits[i] / (double)n, 0.0005, Cs[i].Name);
            // never more than twice as often as the dearest
            Assert.IsTrue(hits.Max() <= 2 * hits.Min() + 2);
            // a full aug is never picked, and the rest share by weight
            open[Idx("Void")] = false;
            w = AugRoll.CostWeights(ShadowT14(), open, Cs);
            Assert.IsTrue(Enumerable.Range(0, 10_000).All(k => AugRoll.Pick((k + 0.5) / 10_000, open, w) != Idx("Void")));
            Assert.AreEqual(2.0, w[Idx("Summon")], 1e-9, "Summon is the cheapest open aug once Void is full");
            // bad weights read as an even pick, and a roll at the edges stays inside
            Assert.AreEqual(Idx("Creature"), AugRoll.Pick(0.0, AllOpen(), new double[Cs.Length]));
            Assert.AreEqual(Cs.Length - 1, AugRoll.Pick(1.0, AllOpen(), w.Select(_ => double.NaN).ToArray()));
            Assert.AreEqual(Idx("Summon"), AugRoll.Pick(1.0, AllOpen(), AugRoll.CostWeights(ShadowT14(), AllOpen(), Cs)));
        }

        [TestMethod]
        public void School_Share_And_The_Skills_Only_Pick_Follow_The_Weights()
        {
            Assert.AreEqual(5.0 / 8, AugRoll.SchoolShare(null, AllOpen(), Cs), 1e-12, "the even pick");
            Assert.AreEqual(0.0, AugRoll.SchoolShare(null, Open(), Cs));
            Assert.AreEqual(1.0, AugRoll.SchoolShare(null, Open("War", "Summon"), Cs));
            // past the T15+ bands a skills-only hit counts exactly when the weighted pick lands on a school
            var w = AugRoll.CostWeights(ShadowT14(), AllOpen(), Cs);
            const int n = 100_000;
            var counted = Enumerable.Range(0, n).Count(k => AugRoll.PickSkillOnly((k + 0.5) / n, AllOpen(), Cs, w) >= 0);
            Assert.AreEqual(AugRoll.SchoolShare(w, AllOpen(), Cs), counted / (double)n, 0.0005);
            for (var k = 0; k < 1_000; k++)
            {
                var roll = (k + 0.5) / 1_000;
                var full = AugRoll.Pick(roll, AllOpen(), w);
                Assert.AreEqual(Cs[full].IsSchool ? full : -1, AugRoll.PickSkillOnly(roll, AllOpen(), Cs, w));
            }
        }

        [TestMethod]
        public void Aug_Shows_The_Players_Own_Weights()
        {
            // owner 2026-12-03: "Add in where players can see their own weights when doing /aug"
            Assert.AreEqual("Creature 1.10 (8.8%), Item 1.00 (8.0%), Life 1.25 (10.0%), War 1.61 (12.8%), Void 2.00 (15.9%), "
                + "Melee 1.66 (13.3%), Missile 1.94 (15.4%), Summon 1.99 (15.9%)", AugRoll.WeightsText(ShadowT14(), AllOpen(), Cs));
            // an aug at the tier's end shows as full and the rest share the hits; one price is an even pick
            var counts = Counts(c: 5000, i: 3000, l: 3000, war: 2600, voidc: 3000, melee: 2600, missile: 2600, summon: 3000);
            Assert.AreEqual("Creature full, Item full, Life full, War 1.00 (33.3%), Void full, Melee 1.00 (33.3%), Missile 1.00 (33.3%), Summon full",
                AugRoll.WeightsText(counts, Open("War", "Melee", "Missile"), Cs));
            Assert.AreEqual(string.Join(", ", Cs.Select(c => c.Name + " full")), AugRoll.WeightsText(counts, Open(), Cs));
            // it reaches the AC client: plain 7-bit ASCII with a dot for decimals, whatever the server's culture
            var saved = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
                var text = AugRoll.WeightsText(ShadowT14(), AllOpen(), Cs);
                StringAssert.StartsWith(text, "Creature 1.10 (8.8%), Item 1.00 (8.0%)");
                Assert.IsTrue(text.All(ch => ch >= 32 && ch < 127), text);
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = saved;
            }
        }

        [TestMethod]
        public void Aug_Offers_No_Odds_Once_The_Tier_Is_Done()
        {
            // Roll stops once Creature, Item and Life are at the tier's end (CilDone), so /aug offers no weights there, whatever
            // schools are still open (and no skills-only odds past the bands: RollsPastBands, below)
            var counts = Counts(c: 5000, i: 3000, l: 3000, war: 2600, voidc: 3000, melee: 2600, missile: 2600, summon: 3000);
            var done = Open("War", "Melee", "Missile");
            Assert.AreEqual("none, this tier is done", AugRoll.ShownWeights(counts, done, Cs));

            // while Creature, Item or Life is open the weights show
            var open = Open("Creature", "War");
            var shown = AugRoll.ShownWeights(counts, open, Cs);
            StringAssert.StartsWith(shown, "Creature ");
            StringAssert.Contains(shown, "%");
            Assert.AreEqual(AugRoll.WeightsText(ShadowT14(), AllOpen(), Cs), AugRoll.ShownWeights(ShadowT14(), AllOpen(), Cs));
        }

        [TestMethod]
        public void Rolls_Past_Bands_Only_While_Roll_Would_Grant_A_Skill()
        {
            // what /aug, the band-end chat line and the card read: Roll's own checks past the bands (owner 2026-12-03)
            var cfg = TriuneEarning.Defaults();
            var row = BandRollRow();
            Assert.IsTrue(AugRoll.RollsPastBands(cfg, row, AllOpen(), Cs));
            Assert.IsTrue(AugRoll.RollsPastBands(cfg, row, Open("Life", "Missile"), Cs), "one of C/I/L and one skill open");
            Assert.IsTrue(AugRoll.RollsPastBands(cfg, row, Open("Item", "Summon"), Cs), "Summon is a school (owner 2026-12-03)");
            Assert.IsFalse(AugRoll.RollsPastBands(cfg, row, Open("War", "Void", "Melee", "Missile", "Summon"), Cs), "C/I/L full: the tier is done, Roll stops");
            Assert.IsFalse(AugRoll.RollsPastBands(cfg, row, Open("Creature", "Item", "Life"), Cs), "every school at the tier's end");
            Assert.IsFalse(AugRoll.RollsPastBands(cfg, row, Open(), Cs));
            Assert.IsFalse(AugRoll.RollsPastBands(cfg, null, AllOpen(), Cs));
            var pool = BandRollRow();
            pool.Tier = 12;
            Assert.IsFalse(AugRoll.RollsPastBands(cfg, pool, AllOpen(), Cs), "T11-T14: no weekly bands");
            var noBand2 = BandRollRow();
            noBand2.RollOdds2 = 0;
            Assert.IsFalse(AugRoll.RollsPastBands(cfg, noBand2, AllOpen(), Cs), "no second-band odds: nothing past the bands");
            cfg.SkillsStopWeekly = true;
            Assert.IsFalse(AugRoll.RollsPastBands(cfg, row, AllOpen(), Cs), "'skillstop on'");
        }

        [TestMethod]
        public void Any_School_Open()
        {
            Assert.IsTrue(AugRoll.AnySchoolOpen(AllOpen(), Cs));
            Assert.IsTrue(AugRoll.AnySchoolOpen(Open("Missile"), Cs));
            Assert.IsTrue(AugRoll.AnySchoolOpen(Open("Creature", "Summon"), Cs), "Summon is a school (owner 2026-12-03)");
            Assert.IsFalse(AugRoll.AnySchoolOpen(Open("Creature", "Item", "Life"), Cs));
            Assert.IsFalse(AugRoll.AnySchoolOpen(Open(), Cs));
        }
    }
}
