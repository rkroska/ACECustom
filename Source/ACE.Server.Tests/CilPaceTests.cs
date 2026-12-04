using System.Linq;

using ACE.Server.Managers.ZoneControl;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Creature / Item / Life on a weekly pace of their own beside the T15+ kill roll (owner 2026-12-04, '/zonecontrol triune
    /// cilpace'): the T16 numbers asked for (no one out of the tier in under 5 months hunting around the clock), the attack
    /// skills untouched, the stored switch, and the rolls a school has already climbed. Pure rules.
    /// </summary>
    [TestClass]
    public class CilPaceTests
    {
        private static readonly AugPool.Counter[] Cs = AugPool.Counters;

        private static bool[] Open(params string[] names) => Cs.Select(c => names.Contains(c.Name)).ToArray();

        private static bool[] AllOpen() => Cs.Select(_ => true).ToArray();

        /// <summary>The live T16 row (2026-12-04): floor 250 / ceiling 500 kph, the roll 1 in 96 then 1 in 285.</summary>
        private static TriuneTierRow LiveT16() => new TriuneTierRow { Tier = 16, FloorKph = 250, CeilingKph = 500, RollOdds = 96, RollOdds2 = 285 };

        /// <summary>T16 after 'cilpace 16 23': Creature / Item / Life off the roll, fast 23 weeks, slow 1.5 x 23 = 34.5.</summary>
        private static TriuneTierRow PacedT16()
        {
            var r = LiveT16();
            r.CilBands = true;
            r.FastWeeks = 23;
            r.SlowWeeks = 23 * TriuneEarning.CilSlowPerFast;
            return r;
        }

        /// <summary>One school's points from a week of kills at a steady pace, kill by kill, the way Credit counts them.</summary>
        private static double Week(TriuneTierRow r, double kph)
        {
            var kills = (int)(kph * TriuneEarning.HoursPerWeek);
            var sum = 0.0;
            for (var k = 0; k < kills; k++)
                sum += TriuneEarning.KillValue(r, k);
            return sum;
        }

        [TestMethod]
        public void T16_At_23_Weeks_Takes_23_Weeks_Around_The_Clock()
        {
            var r = PacedT16();
            Assert.AreEqual(34.5, r.SlowWeeks, 1e-12);
            // a week at the 500 kph ceiling or faster: 500 / 23 for each of Creature, Item and Life, so the tier's 500 takes 23 weeks
            Assert.AreEqual(500.0 / 23, Week(r, 500), 1e-6);
            Assert.AreEqual(500.0 / 23, Week(r, 900), 1e-6, "kills past the ceiling still pay Creature / Item / Life nothing");
            // at the 250 kph floor: 34.5 weeks
            Assert.AreEqual(500.0 / 34.5, Week(r, 250), 1e-6);
            // what /aug and the command show
            Assert.AreEqual(966, TriuneEarning.KillsPerReward(TriuneEarning.Rate1(r)));
            Assert.AreEqual(1932, TriuneEarning.KillsPerReward(TriuneEarning.Rate2(r)));
        }

        [TestMethod]
        public void The_Attack_Skills_Keep_Every_Number()
        {
            // 'cilpace' sets slow / fast and the switch only: every number the attack skills read stays as it was
            var cfg = TriuneEarning.Defaults();
            var before = LiveT16();
            var after = PacedT16();
            foreach (var k in new double[] { 0, 41_999, 42_000, 83_999, 84_000, 1e7 })
            {
                Assert.AreEqual(AugRoll.OddsFor(before, false, k), AugRoll.OddsFor(after, false, k), $"band odds at kill {k}");
                Assert.AreEqual(AugRoll.SkillOnlyOddsFor(cfg, before, false, k), AugRoll.SkillOnlyOddsFor(cfg, after, false, k), $"past-band odds at kill {k}");
                Assert.AreEqual(TriuneEarning.SkillChance(cfg, before, k), TriuneEarning.SkillChance(cfg, after, k), $"band-tier skill chance at kill {k}");
            }
            // inside the bands a hit is picked exactly as before and kept only on an attack skill (PickSkillOnly): each skill lands
            // as often as it did, and Creature / Item / Life never grow on the roll
            const int n = 70_000;
            foreach (var open in new[] { AllOpen(), Open("Creature", "Item", "War", "Void"), Open("Life", "Melee", "Missile") })
            {
                var full = new int[Cs.Length];
                var only = new int[Cs.Length];
                for (var i = 0; i < n; i++)
                {
                    var roll = (i + 0.5) / n;
                    full[AugRoll.Pick(roll, open, Cs, cfg.RollAttackShare)]++;
                    var p = AugRoll.PickSkillOnly(roll, open, Cs, cfg.RollAttackShare);
                    if (p >= 0)
                        only[p]++;
                }
                for (var i = 0; i < Cs.Length; i++)
                    Assert.AreEqual(Cs[i].IsSchool ? full[i] : 0, only[i], Cs[i].Name);
            }
        }

        [TestMethod]
        public void A_Pace_Too_Quick_For_Its_Bands_Does_Not_Fit_One_Kill()
        {
            // what 'cilpace' refuses (CodeRabbit #660): one kill may grant at most MaxRewardsPerKill rewards
            Assert.IsTrue(TriuneEarning.RewardsFitOneKill(PacedT16()), "cilpace 16 23 on the live bands");
            Assert.IsTrue(TriuneEarning.RewardsFitOneKill(new TriuneTierRow { Tier = 15 }), "the default T15 row");
            var tiny = new TriuneTierRow { Tier = 16, FloorKph = 0.01, CeilingKph = 0.02, Points = 500, SlowWeeks = 0.15, FastWeeks = 0.1 };
            Assert.IsFalse(TriuneEarning.RewardsFitOneKill(tiny), "0.1 weeks on 0.01 / 0.02 kph bands: thousands of rewards a kill");
            tiny.SlowWeeks = tiny.FastWeeks = 520;
            Assert.IsTrue(TriuneEarning.RewardsFitOneKill(tiny), "the same bands at 520 weeks fit");
            Assert.IsFalse(TriuneEarning.RewardsFitOneKill(null));
        }

        [TestMethod]
        public void Own_Pace_Only_Beside_A_T15_Plus_Kill_Roll()
        {
            Assert.IsTrue(TriuneEarning.CilOnBands(PacedT16()));
            Assert.IsFalse(TriuneEarning.CilOnBands(LiveT16()), "off by default");
            var band = PacedT16();
            band.RollOdds = 0;
            Assert.IsFalse(TriuneEarning.CilOnBands(band), "a band tier paces Creature / Item / Life with slow / fast anyway");
            Assert.IsFalse(TriuneEarning.CilOnBands(new TriuneTierRow { Tier = 14, RollOdds = 342, CilBands = true }), "T11-T14 are left as they are");
            Assert.IsFalse(TriuneEarning.CilOnBands(null));
        }

        [TestMethod]
        public void The_Switch_Is_Stored_And_Off_In_An_Older_Store()
        {
            var cfg = TriuneEarning.Defaults();
            Assert.IsTrue(cfg.Tiers.All(r => !r.CilBands), "ships off");
            var t16 = cfg.Tiers.Single(r => r.Tier == 16);
            t16.CilBands = true;
            t16.RollOdds = 96;
            t16.RollOdds2 = 285;
            t16.SlowWeeks = 34.5;
            t16.FastWeeks = 23;
            var back = TriuneEarning.Normalize(Newtonsoft.Json.JsonConvert.DeserializeObject<TriuneEarning.Config>(Newtonsoft.Json.JsonConvert.SerializeObject(cfg)));
            var b16 = back.Tiers.Single(r => r.Tier == 16);
            Assert.IsTrue(b16.CilBands);
            Assert.AreEqual(34.5, b16.SlowWeeks, 1e-12);
            Assert.AreEqual(23, b16.FastWeeks, 1e-12);
            Assert.IsFalse(back.Tiers.Single(r => r.Tier == 17).CilBands);
            var old = TriuneEarning.Normalize(Newtonsoft.Json.JsonConvert.DeserializeObject<TriuneEarning.Config>(
                "{\"Enabled\":true,\"Tiers\":[{\"Tier\":16,\"FloorKph\":250,\"CeilingKph\":500,\"RollOdds\":96,\"RollOdds2\":285}]}"));
            Assert.IsFalse(old.Tiers.Single(r => r.Tier == 16).CilBands, "a store saved before reads as off: the roll covers all seven");
        }

        [TestMethod]
        public void Rolls_Climbed_Is_How_Far_A_School_Is_Into_The_Tier()
        {
            var cfg = TriuneEarning.Defaults();
            var creatureEntry = TriuneEarning.DripEntry(cfg, 16, cfg.DripBaseCreature);
            Assert.AreEqual(6500, creatureEntry);
            Assert.AreEqual(4500, TriuneEarning.DripEntry(cfg, 16, cfg.DripBaseItem));
            Assert.AreEqual(0, TriuneEarning.RollsClimbed(6500, creatureEntry, 500));
            Assert.AreEqual(100, TriuneEarning.RollsClimbed(6600, creatureEntry, 500));
            Assert.AreEqual(500, TriuneEarning.RollsClimbed(7000, creatureEntry, 500));
            Assert.AreEqual(500, TriuneEarning.RollsClimbed(9000, creatureEntry, 500), "never more than the tier's rolls");
            Assert.AreEqual(0, TriuneEarning.RollsClimbed(4000, creatureEntry, 500), "below the entry: none");
            Assert.AreEqual(0, TriuneEarning.RollsClimbed(6600, creatureEntry, 0), "no points: none");
        }

        [TestMethod]
        public void Synced_Rolls_Fill_Exactly_The_Room_Left()
        {
            // a player part-way through T16 on the roll when the pace is switched on: Creature 6,600, Item 4,500, Life 4,550. The
            // rolls start at what each climbed, so the rewards still to come are exactly the room left and none is lost
            var taken = new[] { TriuneEarning.RollsClimbed(6600, 6500, 500), TriuneEarning.RollsClimbed(4500, 4500, 500), TriuneEarning.RollsClimbed(4550, 4500, 500) };
            var room = taken.Select(t => 500 - t).ToArray();
            var got = new long[3];
            var rewards = 0;
            for (var k = 0; rewards <= 1500; k++)
            {
                var i = TriuneEarning.PickSchool(taken, 500, (k * 0.6180339887) % 1.0);
                if (i < 0)
                    break;
                taken[i]++;
                got[i]++;
                rewards++;
            }
            CollectionAssert.AreEqual(room, got);
            Assert.AreEqual(1350, rewards);
        }

        [TestMethod]
        public void The_Pace_Line_Reads_The_Numbers()
        {
            var cfg = TriuneEarning.Defaults();
            var text = TriuneEarning.CilPaceText(cfg, PacedT16());
            StringAssert.Contains(text, "T16 Creature / Item / Life (own pace; the kill roll grows the attack skills only)");
            // the rewards in all are capped a week; each picks one of the three at random, so "about" each (CodeRabbit #660)
            StringAssert.Contains(text, "500 each in the tier; up to 65.2 rewards a week in all, about 21.7 each;");
            StringAssert.Contains(text, "around the clock at 500 kph or more 23 wk (5.3 months),");
            StringAssert.Contains(text, "at 250 kph 34.5 wk (7.9 months);");
            StringAssert.Contains(text, "1 reward per 966 kills to 42,000 kills a week, then 1 reward per 1,932 kills to 84,000.");
            Assert.IsTrue(text.All(ch => ch >= 32 && ch < 127), "plain ASCII");
            StringAssert.Contains(TriuneEarning.CilPaceText(cfg, LiveT16()),
                "T16 Creature / Item / Life: on the kill roll with the attack skills (20% of its hits; 1 in 96, then 1 in 285)");
            var t15 = TriuneEarning.CilPaceText(cfg, new TriuneTierRow { Tier = 15 });
            StringAssert.Contains(t15, "T15 Creature / Item / Life (weekly rewards)");
            StringAssert.Contains(t15, "around the clock at 400 kph or more 4 wk (0.9 months),");
            StringAssert.Contains(t15, "1 reward per 134 kills to 33,600 kills a week, then 1 reward per 269 kills to 67,200.");
            StringAssert.Contains(TriuneEarning.CilPaceText(cfg, new TriuneTierRow { Tier = 12 }), "in the aug pool");
            Assert.AreEqual("", TriuneEarning.CilPaceText(cfg, null));
        }
    }
}
