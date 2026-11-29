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
    }
}
