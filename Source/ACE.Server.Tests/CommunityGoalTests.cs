using System;

using ACE.Server.Managers.CommunityGoals;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace ACE.Server.Tests
{
    /// <summary>Community goals (CommunityGoalRules): how much counts, when timers run out, ids, setting values. Pure.</summary>
    [TestClass]
    public class CommunityGoalTests
    {
        [TestMethod]
        public void CountsStillCover_OnlyAdditionsMidRound()
        {
            var old = new CommunityGoal { Kind = GoalKind.Item, Wcids = new() { 1, 2 } };
            Assert.IsTrue(CommunityGoalRules.CountsStillCover(old, new CommunityGoal { Kind = GoalKind.Item, Wcids = new() { 2, 1, 3 } }), "adding an item is fine");
            Assert.IsFalse(CommunityGoalRules.CountsStillCover(old, new CommunityGoal { Kind = GoalKind.Item, Wcids = new() { 1 } }), "dropping one is not");
            Assert.IsFalse(CommunityGoalRules.CountsStillCover(old, new CommunityGoal { Kind = GoalKind.Quest, Quest = "x" }), "switching kind is not");
            var q = new CommunityGoal { Kind = GoalKind.Quest, Quest = "AlphaDone" };
            Assert.IsTrue(CommunityGoalRules.CountsStillCover(q, new CommunityGoal { Kind = GoalKind.Quest, Quest = "alphadone" }));
            Assert.IsFalse(CommunityGoalRules.CountsStillCover(q, new CommunityGoal { Kind = GoalKind.Quest, Quest = "BetaDone" }));
        }

        [TestMethod]
        public void Fits_GuardsTheBankBalance()
        {
            Assert.IsTrue(CommunityGoalRules.Fits(0, long.MaxValue));
            Assert.IsFalse(CommunityGoalRules.Fits(1, long.MaxValue));
            Assert.IsTrue(CommunityGoalRules.Fits(long.MaxValue - 5, 5));
            Assert.IsFalse(CommunityGoalRules.Fits(long.MaxValue - 5, 6));
        }

        [TestMethod]
        public void AcceptCount_TakesAllThatFits()
        {
            Assert.AreEqual(10, CommunityGoalRules.AcceptCount(progress: 0, target: 100, accountCount: 0, maxPerAccount: 0, offered: 10));
        }

        [TestMethod]
        public void AcceptCount_NeverPastTheTarget()
        {
            Assert.AreEqual(5, CommunityGoalRules.AcceptCount(95, 100, 0, 0, 50));
            Assert.AreEqual(0, CommunityGoalRules.AcceptCount(100, 100, 0, 0, 1));
            Assert.AreEqual(0, CommunityGoalRules.AcceptCount(120, 100, 0, 0, 1));
        }

        [TestMethod]
        public void AcceptCount_OncePerAccount()
        {
            // the owner's default for quest goals: each account counts once a round
            Assert.AreEqual(1, CommunityGoalRules.AcceptCount(0, 50, 0, 1, 1));
            Assert.AreEqual(1, CommunityGoalRules.AcceptCount(0, 50, 0, 1, 3));   // an Increment of 3 still counts 1
            Assert.AreEqual(0, CommunityGoalRules.AcceptCount(1, 50, 1, 1, 1));   // the same account again
        }

        [TestMethod]
        public void AcceptCount_AccountLimitAndTargetTogether()
        {
            Assert.AreEqual(20, CommunityGoalRules.AcceptCount(10, 100, 30, 50, 500));   // 20 left of the account's 50
            Assert.AreEqual(3, CommunityGoalRules.AcceptCount(97, 100, 0, 50, 500));     // 3 left of the target
        }

        [TestMethod]
        public void AcceptCount_BadInputCountsNothing()
        {
            Assert.AreEqual(0, CommunityGoalRules.AcceptCount(0, 100, 0, 0, 0));
            Assert.AreEqual(0, CommunityGoalRules.AcceptCount(0, 100, 0, 0, -5));
            Assert.AreEqual(0, CommunityGoalRules.AcceptCount(0, 0, 0, 0, 5));
            Assert.AreEqual(0, CommunityGoalRules.AcceptCount(0, 100, 7, 5, 5));   // account already past its limit
        }

        [TestMethod]
        public void Reached()
        {
            Assert.IsTrue(CommunityGoalRules.IsReached(100, 100));
            Assert.IsFalse(CommunityGoalRules.IsReached(99, 100));
            Assert.IsFalse(CommunityGoalRules.IsReached(0, 0));
        }

        [TestMethod]
        public void Milestones_NoRoundingDown()
        {
            // in game 2026-11-29: target 2, progress 0 -> 1 announced "75 percent" (2 * 75 / 100 = 1)
            Assert.IsFalse(CommunityGoalRules.CrossedPercent(0, 1, 2, 75));
            Assert.IsTrue(CommunityGoalRules.CrossedPercent(0, 1, 2, 50));
            Assert.IsTrue(CommunityGoalRules.CrossedPercent(1, 2, 2, 75));
            Assert.IsTrue(CommunityGoalRules.CrossedPercent(0, 100, 150, 50));
            Assert.IsFalse(CommunityGoalRules.CrossedPercent(100, 120, 150, 50), "already past it");
            Assert.IsFalse(CommunityGoalRules.CrossedPercent(0, 5, 0, 25));
        }

        [TestMethod]
        public void Window()
        {
            var start = new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc);
            Assert.IsFalse(CommunityGoalRules.WindowExpired(start, 0, start.AddDays(30)), "0 = no time limit");
            Assert.IsFalse(CommunityGoalRules.WindowExpired(start, 24, start.AddHours(23.9)));
            Assert.IsTrue(CommunityGoalRules.WindowExpired(start, 24, start.AddHours(24)));
            Assert.IsFalse(CommunityGoalRules.WindowExpired(null, 24, start));
        }

        [TestMethod]
        public void Due()
        {
            var t = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
            Assert.IsTrue(CommunityGoalRules.IsDue(t, t));
            Assert.IsFalse(CommunityGoalRules.IsDue(t, t.AddSeconds(-1)));
            Assert.IsFalse(CommunityGoalRules.IsDue(null, t));
        }

        [TestMethod]
        public void Ids()
        {
            Assert.IsTrue(CommunityGoalRules.IsValidId("gauntlet-50"));
            Assert.IsTrue(CommunityGoalRules.IsValidId("deewain_500"));
            Assert.IsFalse(CommunityGoalRules.IsValidId(""));
            Assert.IsFalse(CommunityGoalRules.IsValidId("Gauntlet"));
            Assert.IsFalse(CommunityGoalRules.IsValidId("has space"));
            Assert.IsFalse(CommunityGoalRules.IsValidId(new string('a', 33)));
        }

        [TestMethod]
        public void SaveIntent_CreateNeverOverwrites_EditNeverRecreates()
        {
            Assert.IsNotNull(CommunityGoalRules.SaveIntentProblem(true, true, "g1"));    // New goal on a taken id: refused
            Assert.IsNull(CommunityGoalRules.SaveIntentProblem(true, false, "g1"));      // New goal on a free id
            Assert.IsNull(CommunityGoalRules.SaveIntentProblem(false, true, "g1"));      // edit of an existing goal: unchanged
            Assert.IsNotNull(CommunityGoalRules.SaveIntentProblem(false, false, "g1"));  // edit of a deleted goal: refused
            Assert.IsNull(CommunityGoalRules.SaveIntentProblem(null, true, "g1"));       // no intent: as before
            Assert.IsNull(CommunityGoalRules.SaveIntentProblem(null, false, "g1"));
            foreach (var c in CommunityGoalRules.SaveIntentProblem(true, true, "g1"))
                Assert.IsTrue(c >= 32 && c < 127);
        }

        [TestMethod]
        public void SettingValues_RoundTrip()
        {
            Assert.IsTrue(CommunityGoalRules.TryParse("double", "2", out var d));
            Assert.AreEqual("2", CommunityGoalRules.Format(d));
            Assert.IsTrue(CommunityGoalRules.TryParse("double", "0.1", out d));
            Assert.AreEqual(0.1, (double)d);
            Assert.AreEqual("0.1", CommunityGoalRules.Format(d));

            Assert.IsTrue(CommunityGoalRules.TryParse("long", "60", out var l));
            Assert.AreEqual("60", CommunityGoalRules.Format(l));

            Assert.IsTrue(CommunityGoalRules.TryParse("bool", "TRUE", out var b));
            Assert.AreEqual("true", CommunityGoalRules.Format(b));
            Assert.IsTrue(CommunityGoalRules.TryParse("bool", "0", out b));
            Assert.AreEqual(false, b);
        }

        [TestMethod]
        public void SettingValues_Rejected()
        {
            Assert.IsFalse(CommunityGoalRules.TryParse("double", "NaN", out _));
            Assert.IsFalse(CommunityGoalRules.TryParse("double", "Infinity", out _));
            Assert.IsFalse(CommunityGoalRules.TryParse("double", "2,5", out _), "invariant culture only");
            Assert.IsFalse(CommunityGoalRules.TryParse("long", "1.5", out _));
            Assert.IsFalse(CommunityGoalRules.TryParse("bool", "yes", out _));
            Assert.IsFalse(CommunityGoalRules.TryParse("string", "x", out _));
            Assert.IsFalse(CommunityGoalRules.TryParse("double", null, out _));
        }

        [TestMethod]
        public void Span_IsPlainAscii()
        {
            Assert.AreEqual("1d 4h", CommunityGoalRules.Span(TimeSpan.FromHours(28)));
            Assert.AreEqual("3h 12m", CommunityGoalRules.Span(TimeSpan.FromMinutes(192)));
            Assert.AreEqual("45m", CommunityGoalRules.Span(TimeSpan.FromMinutes(45)));
            Assert.AreEqual("1m", CommunityGoalRules.Span(TimeSpan.FromSeconds(5)));
            Assert.AreEqual("1m", CommunityGoalRules.Span(TimeSpan.FromMinutes(-3)));
        }

        [TestMethod]
        public void Currencies()
        {
            foreach (var c in GoalCurrency.All)
            {
                Assert.IsTrue(GoalCurrency.IsValid(c));
                Assert.AreNotEqual(c, GoalCurrency.Display(c));
            }
            Assert.IsFalse(GoalCurrency.IsValid("pyreals"));
            Assert.IsFalse(GoalCurrency.IsValid(null));
        }

        [TestMethod]
        public void Store_LoadsCamelCaseToo()
        {
            // a mod switches Newtonsoft's global defaults to camelCase: a store written that way must still load
            var camel = new JsonSerializerSettings { ContractResolver = new CamelCasePropertyNamesContractResolver() };
            var store = new CommunityGoalStore();
            store.Goals.Add(new CommunityGoal { Id = "g1", Kind = GoalKind.Quest, Quest = "GauntletWinsCounter", Target = 50, MaxPerAccount = 1 });
            store.Goals[0].Contributors[42] = new GoalContributor { AccountId = 42, Count = 1, CharacterName = "Bob" };
            var json = JsonConvert.SerializeObject(store, camel);

            var back = JsonConvert.DeserializeObject<CommunityGoalStore>(json, new JsonSerializerSettings { ContractResolver = new DefaultContractResolver() });
            Assert.AreEqual("g1", back.Goals[0].Id);
            Assert.AreEqual(50, back.Goals[0].Target);
            Assert.AreEqual(1, back.Goals[0].Contributors[42].Count);
        }

        // ------------------------------------------------------------ settings goals: activation plan and restart recovery

        private static AppliedSetting Rec(bool written = false) => new() { Key = "k", Type = "double", Original = "1", Applied = "2", Written = written };

        [TestMethod]
        public void RecoverActive_LostWrite_PutsTheBonusBack()
        {
            Assert.AreEqual(ActiveRecovery.PutBonusBack, CommunityGoalRules.RecoverActive("1", Rec(written: false)));
        }

        [TestMethod]
        public void RecoverActive_AdminRevertAfterTheWrite_IsLeftAlone()
        {
            Assert.AreEqual(ActiveRecovery.LeftReverted, CommunityGoalRules.RecoverActive("1", Rec(written: true)));
        }

        [TestMethod]
        public void RecoverActive_OldRecordWithoutWritten_PutsTheBonusBack()
        {
            var a = Rec();
            a.Written = null;
            Assert.AreEqual(ActiveRecovery.PutBonusBack, CommunityGoalRules.RecoverActive("1", a));
        }

        /// <summary>A ends (K 2 -> 1), B takes K over (1 -> 3) in the same tick, crash before any write: the database holds
        /// A's 2. Restoring puts 1 back, then B's record (Original 1, not written) puts its 3 on.</summary>
        [TestMethod]
        public void Recover_HandOverBeforeAnyWrite_EndsOnTheNewBonus()
        {
            var aEnd = new AppliedSetting { Key = "k", Type = "double", Original = "1", Applied = "2" };
            var b = new AppliedSetting { Key = "k", Type = "double", Original = "1", Applied = "3" };
            Assert.AreEqual(RestoreRecovery.PutOriginalBack, CommunityGoalRules.RecoverRestoring("2", aEnd, heldByActiveGoal: true));
            Assert.AreEqual(ActiveRecovery.PutBonusBack, CommunityGoalRules.RecoverActive("1", b));
        }

        /// <summary>A (1 -> 2) and then B (1 -> 3) both ended before any write: whichever value the database holds, walking
        /// the kept entries in order ends on the old value 1.</summary>
        [TestMethod]
        public void RecoverRestoring_TwoEndsBeforeAnyWrite_EndOnTheOldValue()
        {
            var aEnd = new AppliedSetting { Key = "k", Type = "double", Original = "1", Applied = "2" };
            var bEnd = new AppliedSetting { Key = "k", Type = "double", Original = "1", Applied = "3" };
            foreach (var db in new[] { "2", "3" })
            {
                var current = db;
                foreach (var r in new[] { aEnd, bEnd })
                    if (CommunityGoalRules.RecoverRestoring(current, r, false) == RestoreRecovery.PutOriginalBack)
                        current = r.Original;
                Assert.AreEqual("1", current, $"database held {db}");
            }
        }

        [TestMethod]
        public void RecoverActive_BonusValueOrOtherValue_DoesNothing()
        {
            Assert.AreEqual(ActiveRecovery.Nothing, CommunityGoalRules.RecoverActive("2", Rec()));
            Assert.AreEqual(ActiveRecovery.Nothing, CommunityGoalRules.RecoverActive("3", Rec()));
            Assert.AreEqual(ActiveRecovery.Nothing, CommunityGoalRules.RecoverActive(null, Rec()));
        }

        [TestMethod]
        public void RecoverRestoring_CoversEachCase()
        {
            Assert.AreEqual(RestoreRecovery.PutOriginalBack, CommunityGoalRules.RecoverRestoring("2", Rec(), heldByActiveGoal: false));
            Assert.AreEqual(RestoreRecovery.Confirm, CommunityGoalRules.RecoverRestoring("1", Rec(), false));
            Assert.AreEqual(RestoreRecovery.Drop, CommunityGoalRules.RecoverRestoring("3", Rec(), false));
            Assert.AreEqual(RestoreRecovery.PutOriginalBack, CommunityGoalRules.RecoverRestoring("2", Rec(), heldByActiveGoal: true));
            Assert.AreEqual(RestoreRecovery.Drop, CommunityGoalRules.RecoverRestoring("1", Rec(), heldByActiveGoal: true));
            Assert.AreEqual(RestoreRecovery.Drop, CommunityGoalRules.RecoverRestoring(null, Rec(), false));
        }

        [TestMethod]
        public void PlanSettings_AllValid_RecordsOldValues()
        {
            var plan = CommunityGoalRules.PlanSettings(
                new[] { new GoalSetting { Key = "a", Value = "2" }, new GoalSetting { Key = "b", Value = "true" } },
                k => k == "a" ? "double" : "bool",
                (k, t) => k == "a" ? "1" : "false",
                out var bad);
            Assert.IsNull(bad);
            Assert.AreEqual(2, plan.Count);
            Assert.AreEqual("1", plan[0].Original);
            Assert.AreEqual("2", plan[0].Applied);
            Assert.AreEqual("false", plan[1].Original);
            Assert.AreEqual("true", plan[1].Applied);
            Assert.IsNull(plan[0].Written);
        }

        [TestMethod]
        public void PlanSettings_OneMissingSetting_PlansNothing()
        {
            var plan = CommunityGoalRules.PlanSettings(
                new[] { new GoalSetting { Key = "a", Value = "2" }, new GoalSetting { Key = "gone", Value = "3" } },
                k => k == "a" ? "double" : null,
                (k, t) => "1",
                out var bad);
            Assert.IsNull(plan);
            Assert.AreEqual("gone=3", bad);
        }

        [TestMethod]
        public void PlanSettings_BadValue_PlansNothing()
        {
            var plan = CommunityGoalRules.PlanSettings(new[] { new GoalSetting { Key = "a", Value = "abc" } }, k => "double", (k, t) => "1", out var bad);
            Assert.IsNull(plan);
            Assert.AreEqual("a=abc", bad);
        }

        [TestMethod]
        public void Store_RestoringAndWritten_RoundTrip()
        {
            var settings = new JsonSerializerSettings { ContractResolver = new DefaultContractResolver(), ObjectCreationHandling = ObjectCreationHandling.Replace };
            var store = new CommunityGoalStore();
            store.Restoring.Add(new AppliedSetting { Key = "k", Type = "double", Original = "1", Applied = "2", GoalId = "g1" });
            var back = JsonConvert.DeserializeObject<CommunityGoalStore>(JsonConvert.SerializeObject(store, settings), settings);
            Assert.AreEqual(1, back.Restoring.Count);
            Assert.AreEqual("g1", back.Restoring[0].GoalId);

            var old = JsonConvert.DeserializeObject<AppliedSetting>("{\"Key\":\"k\",\"Original\":\"1\",\"Applied\":\"2\"}", settings);
            Assert.IsNull(old.Written, "records stored before this change are told apart at startup");
        }
    }
}
