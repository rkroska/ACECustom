using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Command.Handlers;
using ACE.Server.Managers.Bonuses;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>Bonus engine (2026-12-02): multiplier stacking, caps, tiers, rounding, rotation picks, milestones, the converter check.</summary>
    [TestClass]
    [DoNotParallelize]
    public class BonusEngineTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

        private static BonusSourceEntry Src(string key, BonusReward r, double m, double startH = -1, double endH = 1) => new()
        {
            Key = key,
            Name = key,
            Kind = BonusSource.Manual,
            StartUtc = Now.AddHours(startH),
            EndUtc = Now.AddHours(endH),
            Mults = BonusSourceEntry.MultsFrom(new[] { new BonusRule { Reward = r, Mult = m } }),
        };

        private static void Publish(bool enabled, double cap, params BonusSourceEntry[] src) => Publish(enabled, cap, null, src);

        private static void Publish(bool enabled, double cap, long[] caps, params BonusSourceEntry[] src)
        {
            BonusEngine.ResetForTests();
            BonusEngine.Clock = () => Now;
            BonusEngine.Publish(new BonusEngine.Snapshot
            {
                Enabled = enabled,
                Cap = cap,
                Sources = src,
                AccountCaps = caps ?? new long[BonusRewards.Count],
                BountyTokens = new HashSet<uint> { 300101211 },
            });
        }

        [TestCleanup]
        public void Cleanup() => BonusEngine.ResetForTests();

        // ------------------------------------------------------------ Mult

        [TestMethod]
        public void Mult_SourcesMultiply_AndCapClamps()
        {
            var a = Src("a", BonusReward.KillLum, 2);
            var b = Src("b", BonusReward.KillLum, 1.5);
            Assert.AreEqual(3.0, BonusRules.Mult(new[] { a, b }, true, 3, BonusReward.KillLum, 12, Now), 1e-9);
            var c = Src("c", BonusReward.KillLum, 2);
            Assert.AreEqual(3.0, BonusRules.Mult(new[] { a, c }, true, 3, BonusReward.KillLum, 12, Now), 1e-9, "2 x 2 capped at 3");
            Assert.AreEqual(4.0, BonusRules.Mult(new[] { a, c }, true, 5, BonusReward.KillLum, 12, Now), 1e-9);
        }

        [TestMethod]
        public void Mult_OtherRewardsUntouched()
        {
            var a = Src("a", BonusReward.KillLum, 2);
            Assert.AreEqual(1.0, BonusRules.Mult(new[] { a }, true, 3, BonusReward.PCoins, 12, Now));
        }

        [TestMethod]
        public void Mult_T11PlusOnlyForKillRewards()
        {
            foreach (var r in new[] { BonusReward.KillLum, BonusReward.PCoins, BonusReward.Luck, BonusReward.BountyKills, BonusReward.BountyDrops })
            {
                var a = Src("a", r, 2);
                Assert.AreEqual(1.0, BonusRules.Mult(new[] { a }, true, 3, r, 10, Now), $"{r} at T10");
                Assert.AreEqual(2.0, BonusRules.Mult(new[] { a }, true, 3, r, 11, Now), $"{r} at T11");
            }
            var q = Src("q", BonusReward.QuestLum, 2);
            Assert.AreEqual(2.0, BonusRules.Mult(new[] { q }, true, 3, BonusReward.QuestLum, 0, Now), "quest rewards have no tier gate");
        }

        [TestMethod]
        public void Mult_OnlyWhileLive()
        {
            var future = Src("f", BonusReward.KillLum, 2, startH: 1, endH: 2);
            var past = Src("p", BonusReward.KillLum, 2, startH: -2, endH: -1);
            var endsNow = Src("e", BonusReward.KillLum, 2, startH: -2, endH: 0);
            Assert.AreEqual(1.0, BonusRules.Mult(new[] { future, past, endsNow }, true, 3, BonusReward.KillLum, 12, Now));
        }

        [TestMethod]
        public void Mult_EngineOffIsOne()
        {
            var a = Src("a", BonusReward.KillLum, 2);
            Assert.AreEqual(1.0, BonusRules.Mult(new[] { a }, false, 3, BonusReward.KillLum, 12, Now));
            Publish(false, 3, a);
            Assert.AreEqual(1.0, BonusEngine.Mult(BonusReward.KillLum, 12));
            Assert.AreEqual(100, BonusEngine.Apply(BonusReward.KillLum, 12, 100, 1));
            Assert.AreEqual(100.5, BonusEngine.ApplyFractional(BonusReward.PCoins, 12, 100.5, 1));
            Assert.AreEqual(1, BonusEngine.LuckRolls(false, 12));
        }

        [TestMethod]
        public void MultsFrom_IgnoresBadValues()
        {
            var m = BonusSourceEntry.MultsFrom(new[]
            {
                new BonusRule { Reward = BonusReward.Shiny, Mult = double.NaN },
                new BonusRule { Reward = BonusReward.Clap, Mult = -2 },
                new BonusRule { Reward = BonusReward.Bounty, Mult = 2 },
            });
            Assert.AreEqual(1.0, m[(int)BonusReward.Shiny]);
            Assert.AreEqual(1.0, m[(int)BonusReward.Clap]);
            Assert.AreEqual(2.0, m[(int)BonusReward.Bounty]);
        }

        // ------------------------------------------------------------ rounding / apply / caps

        [TestMethod]
        public void RandomRound_Bounds()
        {
            Assert.AreEqual(2, BonusRules.RandomRound(2.5, 0.6));
            Assert.AreEqual(3, BonusRules.RandomRound(2.5, 0.4));
            Assert.AreEqual(0, BonusRules.RandomRound(double.NaN, 0));
            Assert.AreEqual(0, BonusRules.RandomRound(-1, 0));
            Assert.AreEqual(4, BonusRules.RandomRound(4, 0));
        }

        [TestMethod]
        public void RandomRound_MeanIsRight()
        {
            var rng = new Random(7);
            long sum = 0;
            const int n = 200000;
            for (var i = 0; i < n; i++)
                sum += BonusRules.RandomRound(1.3, rng.NextDouble());
            Assert.AreEqual(1.3, sum / (double)n, 0.01);
        }

        [TestMethod]
        public void Apply_AccountCapLimitsTheExtraOnly()
        {
            Assert.AreEqual(200, BonusRules.Apply(100, 2, 0, 0, 0.5, out var e1));
            Assert.AreEqual(100, e1);
            Assert.AreEqual(130, BonusRules.Apply(100, 2, 50, 20, 0.5, out var e2));
            Assert.AreEqual(30, e2);
            Assert.AreEqual(100, BonusRules.Apply(100, 2, 50, 60, 0.5, out var e3), "cap spent = plain amount, never less");
            Assert.AreEqual(0, e3);
            Assert.AreEqual(100, BonusRules.Apply(100, 1, 0, 0, 0.5, out _));
            Assert.AreEqual(0, BonusRules.Apply(0, 2, 0, 0, 0.5, out _));
        }

        [TestMethod]
        public void Engine_Apply_TracksExtraPerAccountAndCaps()
        {
            var caps = new long[BonusRewards.Count];
            caps[(int)BonusReward.Clap] = 150;
            Publish(true, 3, caps, Src("ev", BonusReward.Clap, 2));
            BonusEngine.Roll = () => 0.5;
            Assert.AreEqual(200, BonusEngine.Apply(BonusReward.Clap, 99, 100, 1));
            Assert.AreEqual(150, BonusEngine.Apply(BonusReward.Clap, 99, 100, 1), "only 50 extra left");
            Assert.AreEqual(100, BonusEngine.Apply(BonusReward.Clap, 99, 100, 1));
            Assert.AreEqual(200, BonusEngine.Apply(BonusReward.Clap, 99, 100, 2), "another account has its own cap");
            var sum = BonusEngine.PaidSummaries().Single();
            Assert.AreEqual("ev", sum.EventKey);
            Assert.AreEqual(250, sum.Total);
            Assert.AreEqual(2, sum.Accounts);
            Assert.AreEqual(1u, sum.TopAccountId);
            var dirty = BonusEngine.TakeDirtyPaid();
            Assert.AreEqual(2, dirty.Count);
            Assert.IsNull(BonusEngine.TakeDirtyPaid());
        }

        [TestMethod]
        public void Engine_ApplyLum_RoundsToNearest()
        {
            Publish(true, 3, Src("ev", BonusReward.KillLum, 1.5));
            BonusEngine.Roll = () => 0.99; // must not matter for lum
            Assert.AreEqual(2, BonusEngine.ApplyLum(BonusReward.KillLum, 12, 1, 1)); // 1.5 -> 2
            Assert.AreEqual(5, BonusEngine.ApplyLum(BonusReward.KillLum, 12, 3, 1)); // 4.5 -> 5
            Assert.AreEqual(1301, BonusEngine.ApplyLum(BonusReward.KillLum, 12, 867, 1)); // 1300.5 -> 1301
            Assert.AreEqual(3, BonusEngine.ApplyLum(BonusReward.KillLum, 10, 3, 1), "T10 kill = x1");
        }

        [TestMethod]
        public void Engine_ApplyFractional_KeepsFraction()
        {
            Publish(true, 3, Src("ev", BonusReward.PCoins, 2));
            BonusEngine.Roll = () => 0.0;
            Assert.AreEqual(2.5, BonusEngine.ApplyFractional(BonusReward.PCoins, 12, 1.25, 7), 1e-9);
            Assert.AreEqual(1.25, BonusEngine.ApplyFractional(BonusReward.PCoins, 10, 1.25, 7), 1e-9);
        }

        [TestMethod]
        public void Engine_ExtraCountedAgainstEarliestBoostingSource()
        {
            var early = Src("early", BonusReward.Bounty, 1.5, startH: -5);
            var late = Src("late", BonusReward.Bounty, 1.5, startH: -1);
            var other = Src("other", BonusReward.KillLum, 2, startH: -9);
            Publish(true, 3, other, early, late);
            BonusEngine.Roll = () => 0.5;
            BonusEngine.Apply(BonusReward.Bounty, 99, 100, 1);
            Assert.AreEqual("early", BonusEngine.PaidSummaries().Single().EventKey);
        }

        [TestMethod]
        public void LuckRolls_Stack()
        {
            Publish(true, 3, Src("luck", BonusReward.Luck, 2));
            Assert.AreEqual(2, BonusEngine.LuckRolls(false, 12));
            Assert.AreEqual(3, BonusEngine.LuckRolls(true, 12), "QB 15k deeds luck + luck week = best of 3");
            Assert.AreEqual(2, BonusEngine.LuckRolls(true, 10), "T10: deeds luck only");
            Assert.AreEqual(1, BonusEngine.LuckRolls(false, 10));
        }

        [TestMethod]
        public void BountyTokens_FromSnapshot()
        {
            Publish(true, 3);
            Assert.IsTrue(BonusEngine.IsBountyToken(300101211));
            Assert.IsFalse(BonusEngine.IsBountyToken(12345));
        }

        // ------------------------------------------------------------ rotation

        [TestMethod]
        public void PickWeek_ForcedWins()
        {
            var weeks = BonusRules.DefaultWeeks();
            Assert.AreEqual("shiny", BonusRules.PickWeek(weeks, "shiny", true, "shiny", 0.1).Id);
        }

        [TestMethod]
        public void PickWeek_ForcedDisabledWeek_IsNotPicked()
        {
            var weeks = BonusRules.DefaultWeeks();
            var w = BonusRules.PickWeek(weeks, null, false, "clap", 0.1);
            Assert.IsNotNull(w);
            Assert.AreNotEqual("clap", w.Id, "a disabled week never runs, even when forced");
            Assert.IsTrue(w.Enabled);
        }

        [TestMethod]
        public void Describe_LuckAtX1_ReadsOff()
        {
            Assert.AreEqual("Loot luck (T11+, one extra roll) (off)", BonusRules.Describe(new[] { new BonusRule { Reward = BonusReward.Luck, Mult = 1 } }));
            Assert.AreEqual("Loot luck (T11+, one extra roll)", BonusRules.Describe(new[] { new BonusRule { Reward = BonusReward.Luck, Mult = 2 } }));
        }

        [TestMethod]
        public void Engine_ApplyFractional_ChargesExactExtraAgainstCap()
        {
            var caps = new long[BonusRewards.Count];
            caps[(int)BonusReward.PCoins] = 1;
            Publish(true, 3, caps, Src("ev", BonusReward.PCoins, 2));
            BonusEngine.Roll = () => 0.99;   // the old random rounding counted 0 for every 0.25 here
            for (var i = 0; i < 4; i++)
                Assert.AreEqual(0.5, BonusEngine.ApplyFractional(BonusReward.PCoins, 12, 0.25, 7), 1e-9, $"grant {i + 1}");
            Assert.AreEqual(0.25, BonusEngine.ApplyFractional(BonusReward.PCoins, 12, 0.25, 7), 1e-9, "the cap of 1 is used up");
            var row = BonusEngine.TakeDirtyPaid().Single();
            Assert.AreEqual(1, row.extra);
        }

        [TestMethod]
        public void Engine_ApplyFractional_StoredCounterRoundsUp()
        {
            Publish(true, 3, Src("ev", BonusReward.PCoins, 2));
            BonusEngine.ApplyFractional(BonusReward.PCoins, 12, 0.25, 7);
            Assert.AreEqual(1, BonusEngine.TakeDirtyPaid().Single().extra, "0.25 extra is stored as 1: a restart can only be stricter");
            BonusEngine.ApplyFractional(BonusReward.PCoins, 12, 0.25, 7);
            Assert.IsNull(BonusEngine.TakeDirtyPaid(), "0.5 still rounds up to 1: nothing new to write");
        }

        [TestMethod]
        public void Engine_CappedRewardsStayX1UntilCountersLoad()
        {
            var caps = new long[BonusRewards.Count];
            caps[(int)BonusReward.Clap] = 150;
            Publish(true, 3, caps, Src("ev", BonusReward.Clap, 2), Src("ev2", BonusReward.KillLum, 2));
            BonusEngine.PaidSeeded = false;
            BonusEngine.Roll = () => 0.5;
            Assert.AreEqual(100, BonusEngine.Apply(BonusReward.Clap, 99, 100, 1), "capped: x1 until bonus_paid is read");
            Assert.AreEqual(200, BonusEngine.Apply(BonusReward.KillLum, 12, 100, 1), "uncapped rewards are not held back");
            BonusEngine.SeedPaid(new[] { (new BonusEngine.PaidKey("ev", 1, BonusReward.Clap), 150L) });
            BonusEngine.PaidSeeded = true;
            Assert.AreEqual(100, BonusEngine.Apply(BonusReward.Clap, 99, 100, 1), "the stored counter already used the cap");
        }

        [TestMethod]
        public void AsciiLines_KeepsNewlinesAndIndent_DropsTheRest()
        {
            Assert.AreEqual("  Wek  x2\nnext", BonusRules.AsciiLines("  Wéek — x2\r\nnext ★"));
            Assert.AreEqual(5, BonusRules.AsciiLines("abcdefgh", 5).Length);
        }

        [TestMethod]
        public void ItemBountyTokens_DefaultsOn_AndRoundTrips()
        {
            var old = Newtonsoft.Json.JsonConvert.DeserializeObject<BonusStore>("{\"Exclusions\":{\"BountyTokenWcids\":[1]}}", BonusManager.JsonSettings);
            Assert.IsTrue(old.Exclusions.ItemBountyTokens, "a store saved before the setting keeps today's behaviour");
            old.Exclusions.ItemBountyTokens = false;
            var back = Newtonsoft.Json.JsonConvert.DeserializeObject<BonusStore>(BonusManager.Serialize(old), BonusManager.JsonSettings);
            Assert.IsFalse(back.Exclusions.ItemBountyTokens);
            BonusEngine.ResetForTests();
            Assert.IsTrue(BonusEngine.ItemBountyTokensBoosted);
            BonusEngine.Publish(new BonusEngine.Snapshot { Enabled = true, ItemBountyTokens = false });
            Assert.IsFalse(BonusEngine.ItemBountyTokensBoosted);
        }

        [TestMethod]
        public void StoreBytes_CountsUtf8()
        {
            Assert.AreEqual(3, BonusManager.StoreBytes("abc"));
            Assert.AreEqual(4, BonusManager.StoreBytes("éé"), "two non-ASCII letters are 4 bytes, not 2 chars");
        }

        [TestMethod]
        public void PickWeek_NoRepeat_AndWeights()
        {
            var weeks = BonusRules.DefaultWeeks();
            var rng = new Random(3);
            var counts = new Dictionary<string, int>();
            for (var i = 0; i < 60000; i++)
            {
                var w = BonusRules.PickWeek(weeks, "kill-lum", true, null, rng.NextDouble());
                Assert.AreNotEqual("kill-lum", w.Id);
                counts[w.Id] = counts.GetValueOrDefault(w.Id) + 1;
            }
            Assert.AreEqual(9, counts.Count);
            // mutation weight 0.25 vs 1 for the others: about a quarter as often
            var ratio = counts["mutation"] / (double)counts["shiny"];
            Assert.AreEqual(0.25, ratio, 0.05);
        }

        [TestMethod]
        public void DefaultWeeks_DiscordReview()
        {
            var w = BonusRules.DefaultWeeks().ToDictionary(x => x.Id);
            Assert.AreEqual(1.5, w["kill-lum"].Rules[0].Mult);
            Assert.AreEqual(1.5, w["pcoins"].Rules[0].Mult);
            Assert.AreEqual(BonusReward.BountyKills, w["bounty-kills"].Rules[0].Reward);
            Assert.AreEqual(1.5, w["bounty-kills"].Rules[0].Mult, "owner 2026-12-02");
            Assert.AreEqual(2.0, w["bounty-drops"].Rules[0].Mult);
            Assert.AreEqual(BonusReward.BountyDrops, w["bounty-drops"].Rules[0].Reward);
            Assert.IsFalse(w["clap"].Enabled, "clap week off: AFK abuse");
            Assert.IsFalse(w["bounty"].Enabled, "bounty reward week off: saved-up turn-ins");
            Assert.IsFalse(BonusRewards.IsAmount(BonusReward.BountyKills));
            var rng = new Random(5);
            for (var i = 0; i < 5000; i++)
            {
                var pick = BonusRules.PickWeek(w.Values.ToList(), null, true, null, rng.NextDouble()).Id;
                Assert.IsTrue(pick != "clap" && pick != "bounty", pick);
            }
        }

        [TestMethod]
        public void PickWeek_DisabledAndEmptySkipped()
        {
            var weeks = BonusRules.DefaultWeeks();
            foreach (var w in weeks)
                w.Enabled = w.Id == "clap";
            Assert.AreEqual("clap", BonusRules.PickWeek(weeks, "clap", true, null, 0.7).Id, "only one left: repeat allowed");
            weeks.Single(w => w.Id == "clap").Enabled = false;
            Assert.IsNull(BonusRules.PickWeek(weeks, null, true, null, 0.7));
        }

        [TestMethod]
        public void LastBoundary_MondayMidnight()
        {
            var s = new RotationSchedule { StartDow = 1, StartHourUtc = 0 };
            // 2026-12-02 is a Wednesday
            Assert.AreEqual(new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc), BonusRules.LastBoundary(s, Now));
            var mondayMidnight = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
            Assert.AreEqual(mondayMidnight, BonusRules.LastBoundary(s, mondayMidnight));
            Assert.AreEqual(mondayMidnight.AddDays(-7), BonusRules.LastBoundary(s, mondayMidnight.AddSeconds(-1)));
        }

        [TestMethod]
        public void CrossedMilestone_HighestCrossed()
        {
            var p = new[] { 10, 50, 90 };
            Assert.AreEqual(10, BonusRules.CrossedMilestone(9, 10, 100, p));
            Assert.AreEqual(0, BonusRules.CrossedMilestone(10, 11, 100, p), "already past 10");
            Assert.AreEqual(50, BonusRules.CrossedMilestone(5, 60, 100, p), "jumped two: only the highest");
            Assert.AreEqual(90, BonusRules.CrossedMilestone(899, 900, 1000, p));
            Assert.AreEqual(0, BonusRules.CrossedMilestone(90, 100, 100, p), "100 is the 'reached' post, not a milestone");
            Assert.AreEqual(0, BonusRules.CrossedMilestone(0, 5, 0, p));
        }

        // ------------------------------------------------------------ validation / text

        [TestMethod]
        public void ValidateRules_Cases()
        {
            Assert.IsNull(BonusRules.ValidateRules(new[] { new BonusRule { Reward = BonusReward.KillLum, Mult = 2 } }, 3));
            Assert.IsNotNull(BonusRules.ValidateRules(new BonusRule[0], 3));
            Assert.IsNotNull(BonusRules.ValidateRules(new[] { new BonusRule { Reward = BonusReward.KillLum, Mult = 4 } }, 3));
            Assert.IsNotNull(BonusRules.ValidateRules(new[] { new BonusRule { Reward = BonusReward.KillLum, Mult = 0.5 } }, 3));
            Assert.IsNotNull(BonusRules.ValidateRules(new[] { new BonusRule { Reward = BonusReward.KillLum, Mult = 2 }, new BonusRule { Reward = BonusReward.KillLum, Mult = 2 } }, 3));
        }

        [TestMethod]
        public void TextIsAscii()
        {
            foreach (var w in BonusRules.DefaultWeeks())
            {
                var t = w.Name + w.Description + BonusRules.Describe(w.Rules);
                Assert.IsTrue(t.All(c => c >= 32 && c < 127), t);
            }
            Assert.AreEqual("ab - c", BonusRules.Ascii("a\u2014b - c\r"));
            Assert.AreEqual("Ok", BonusRules.Ascii("O\u2713k"));
        }

        [TestMethod]
        public void ParseRules_Command()
        {
            var r = BonusCommands.ParseRules("KillLum=2,shiny=3", out var err);
            Assert.IsNull(err);
            Assert.AreEqual(2, r.Count);
            Assert.AreEqual(BonusReward.Shiny, r[1].Reward);
            BonusCommands.ParseRules("Nope=2", out err);
            Assert.IsNotNull(err);
            BonusCommands.ParseRules("", out err);
            Assert.IsNotNull(err);
        }

        // ------------------------------------------------------------ store

        [TestMethod]
        public void Store_RoundTrip_PascalCaseEnumsAsStrings()
        {
            var s = BonusManager.Normalize(new BonusStore { Weeks = null });
            s.Events.Add(new BonusEvent { Id = "x", Name = "X", Source = BonusSource.Manual, Rules = new() { new BonusRule { Reward = BonusReward.Shiny, Mult = 3 } } });
            var json = BonusManager.Serialize(s);
            StringAssert.Contains(json, "\"Shiny\"", "enums are stored as names");
            StringAssert.Contains(json, "\"Weeks\"");
            var back = BonusManager.Normalize(Newtonsoft.Json.JsonConvert.DeserializeObject<BonusStore>(json, BonusManager.JsonSettings));
            Assert.AreEqual(12, back.Weeks.Count);
            Assert.AreEqual(BonusReward.Shiny, back.Events[0].Rules[0].Reward);
            Assert.IsFalse(back.Rotation.Enabled, "rotation starts off");
            Assert.IsTrue(back.Enabled);
            Assert.AreEqual(3.0, back.Cap);
        }

        [TestMethod]
        public void Store_RoundTrip_DoesNotGrowPrefilledLists()
        {
            // found in game 2026-12-02: Newtonsoft's default Reuse appended the stored GoalPercents to the model's 10/50/90,
            // so the list grew by 3 on every save + load
            var s = BonusManager.Normalize(new BonusStore());
            for (var i = 0; i < 4; i++)
                s = BonusManager.Normalize(Newtonsoft.Json.JsonConvert.DeserializeObject<BonusStore>(BonusManager.Serialize(s), BonusManager.JsonSettings));
            CollectionAssert.AreEqual(new List<int> { 10, 50, 90 }, s.Announce.GoalPercents);
            Assert.AreEqual(2, s.Exclusions.BountyTokenWcids.Count);

            // a store already saved with repeats heals on load
            var dup = new BonusStore();
            dup.Announce.GoalPercents = new List<int> { 10, 50, 90, 10, 50, 90 };
            CollectionAssert.AreEqual(new List<int> { 10, 50, 90 }, BonusManager.Normalize(dup).Announce.GoalPercents);
        }

        [TestMethod]
        public void Store_EmptiedWeekList_StaysEmpty()
        {
            // review 2026-12-02: Normalize re-seeded the presets whenever the list was empty, so an admin could not clear it
            var s = BonusManager.Normalize(new BonusStore { Weeks = new List<RotationWeek>() });
            s = BonusManager.Normalize(Newtonsoft.Json.JsonConvert.DeserializeObject<BonusStore>(BonusManager.Serialize(s), BonusManager.JsonSettings));
            Assert.AreEqual(0, s.Weeks.Count);
            Assert.AreEqual(12, BonusManager.Normalize(new BonusStore { Weeks = null }).Weeks.Count, "a store with no list gets the presets");
        }

        [TestMethod]
        public void Store_Normalize_FixesNullsAndCap()
        {
            var s = BonusManager.Normalize(new BonusStore { Weeks = null, Events = null, Announce = null, Exclusions = null, Cap = 99 });
            Assert.AreEqual(BonusRules.MaxCap, s.Cap);
            Assert.AreEqual(12, s.Weeks.Count);
            Assert.IsNotNull(s.Events);
            CollectionAssert.AreEqual(new List<int> { 10, 50, 90 }, s.Announce.GoalPercents);
            Assert.IsNotNull(s.Exclusions.AddNpcs);
            s = BonusManager.Normalize(new BonusStore { Cap = double.NaN });
            Assert.AreEqual(1.0, s.Cap);
        }

        // ------------------------------------------------------------ converter check

        private static BonusQuestRules.EmoteRow Row(uint npc, uint set = 0, EmoteType act = 0, long? stat = null, long amount = 0, uint wcid = 0) =>
            new() { Npc = npc, SetItem = set, ActionType = (uint)act, Stat = stat, Amount = amount, ActionWcid = wcid };

        private static readonly HashSet<uint> Attuned = new() { 500, 501 };
        private static readonly HashSet<uint> VendorSold = new() { 600 };

        [TestMethod]
        public void Classify_QuestNpc_IsNotConverter()
        {
            // takes an attuned quest item, gives lum + coins
            var v = BonusQuestRules.Classify(new[]
            {
                Row(1, set: 500, act: EmoteType.AwardLuminance, amount: 1000),
                Row(1, set: 500, act: EmoteType.Give, wcid: 300004),
            }, Attuned, VendorSold);
            Assert.IsFalse(v[1].Converter);
            Assert.AreEqual(2, v[1].Rewards.Count);
        }

        [TestMethod]
        public void Classify_TradeableHandIn_IsConverter()
        {
            var v = BonusQuestRules.Classify(new[] { Row(2, set: 777, act: EmoteType.AwardLuminance, amount: 5) }, Attuned, VendorSold);
            Assert.IsTrue(v[2].Converter, "777 is not attuned = tradeable");
            v = BonusQuestRules.Classify(new[] { Row(3, set: 600, act: EmoteType.Give, wcid: 300003) }, new HashSet<uint> { 600 }, VendorSold);
            Assert.IsTrue(v[3].Converter, "vendor-sold even when attuned");
            v = BonusQuestRules.Classify(new[] { Row(4, set: 300004, act: EmoteType.Give, wcid: 300000) }, Attuned, VendorSold);
            Assert.IsTrue(v[4].Converter, "coin in, token out");
        }

        [TestMethod]
        public void Classify_TakeItemsAndStatDebits_AreConverters()
        {
            var v = BonusQuestRules.Classify(new[]
            {
                Row(5, act: EmoteType.TakeItems, wcid: 300003),
                Row(5, act: EmoteType.Give, wcid: 300000),
                Row(6, act: EmoteType.DecrementInt64Stat, stat: 9020, amount: 100),
                Row(6, act: EmoteType.IncrementInt64Stat, stat: 50602, amount: 1),
                Row(7, act: EmoteType.IncrementInt64Stat, stat: 9020, amount: -100),
                Row(7, act: EmoteType.AwardLuminance, amount: 10),
                Row(8, act: EmoteType.SpendLuminance, amount: 10),
                Row(8, act: EmoteType.Give, wcid: 300004),
            }, Attuned, VendorSold);
            Assert.IsTrue(v[5].Converter, "TakeItems coins");
            Assert.IsTrue(v[6].Converter, "stat debit");
            Assert.IsTrue(v[7].Converter, "negative increment");
            Assert.IsTrue(v[8].Converter, "spends luminance");
        }

        [TestMethod]
        public void Classify_RewardOnly_AndInputOnly_NotConverters()
        {
            var v = BonusQuestRules.Classify(new[]
            {
                Row(9, act: EmoteType.IncrementInt64Stat, stat: 9005, amount: 50),
                Row(10, act: EmoteType.TakeItems, wcid: 777),
                Row(11, act: EmoteType.TakeItems, wcid: 500),
                Row(11, act: EmoteType.Give, wcid: 300004),
            }, Attuned, VendorSold);
            Assert.IsFalse(v[9].Converter);
            Assert.IsFalse(v[10].Converter, "takes but gives no currency");
            Assert.IsFalse(v[11].Converter, "takes an attuned quest item");
        }

        [TestMethod]
        public void WhyNot_HandListsWin()
        {
            var ex = new ExclusionSettings { AddNpcs = new() { 42 }, AllowNpcs = new() { 43 } };
            StringAssert.Contains(BonusQuestRules.WhyNot(42, ex), "excluded");
            Assert.IsNull(BonusQuestRules.WhyNot(43, ex));
        }
    }
}
