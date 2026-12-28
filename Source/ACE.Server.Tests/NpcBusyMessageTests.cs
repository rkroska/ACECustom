using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Entity.Enum;
using ACE.Entity.Models;
using ACE.Server.WorldObjects.Managers;

namespace ACE.Server.Tests
{
    /// <summary>
    /// The "is busy right now" line (2026-12-27): which objects can say it, and which click or answer it is for. That a dropped
    /// click sends it, and that a second click during the talk one's own click started does not, needs a running world and is tested in game.
    /// </summary>
    [TestClass]
    public class NpcBusyMessageTests
    {
        private static PropertiesEmote Set(EmoteCategory category, string quest, params PropertiesEmoteAction[] actions)
            => new PropertiesEmote { Category = category, Quest = quest, Probability = 1, PropertiesEmoteAction = actions.ToList() };

        private static PropertiesEmoteAction Step(EmoteType type, int? amount = null)
            => new PropertiesEmoteAction { Type = (uint)type, Delay = 0, Extent = 1, Message = null, TestString = null, Amount = amount };

        [TestMethod]
        [DataRow(EmoteType.Give)]
        [DataRow(EmoteType.AwardLuminance)]
        [DataRow(EmoteType.StampQuest)]
        [DataRow(EmoteType.UpdateQuest)]
        [DataRow(EmoteType.IncrementQuest)]
        [DataRow(EmoteType.StampFellowQuest)]
        [DataRow(EmoteType.UpdateFellowQuest)]
        [DataRow(EmoteType.SetQuestCompletions)]
        [DataRow(EmoteType.SetQuestBitsOn)]
        [DataRow(EmoteType.EraseQuest)]
        [DataRow(EmoteType.RemoveVitaePenalty)]
        [DataRow(EmoteType.Enlightenment)]
        [DataRow(EmoteType.AwardTieredDungeonPay)]
        [DataRow(EmoteType.StartDynamicQuest)]
        [DataRow(EmoteType.StartDynamicBounty)]
        [DataRow(EmoteType.AwardLevelProportionalXP)]
        [DataRow(EmoteType.CreateTreasure)]
        [DataRow(EmoteType.AddCharacterTitle)]
        [DataRow(EmoteType.TeachSpell)]
        public void HandsOutRewards_AnyRewardStep_InAnySet(EmoteType reward)
        {
            // the reward is seldom in the Use set itself: that one turns, asks for the quest and branches
            var use = Set(EmoteCategory.Use, null, Step(EmoteType.TurnToTarget), Step(EmoteType.InqQuest));
            var branch = Set(EmoteCategory.QuestFailure, "Q", Step(EmoteType.Tell), Step(reward));

            Assert.IsTrue(EmoteManager.HandsOutRewards(new[] { use, branch }));
        }

        [TestMethod]
        public void HandsOutRewards_NotForChatOnly()
        {
            var use = Set(EmoteCategory.Use, null, Step(EmoteType.Motion), Step(EmoteType.TurnToTarget), Step(EmoteType.Tell), Step(EmoteType.TakeItems));

            Assert.IsFalse(EmoteManager.HandsOutRewards(new[] { use }));
            Assert.IsFalse(EmoteManager.HandsOutRewards(new[] { Set(EmoteCategory.Use, null) }));
            Assert.IsFalse(EmoteManager.HandsOutRewards(new PropertiesEmote[0]));
            Assert.IsFalse(EmoteManager.HandsOutRewards(null));
        }

        /// <summary>A negative XP step takes XP: no reward.</summary>
        [TestMethod]
        public void HandsOutRewards_XpOnlyWhenPaid()
        {
            Assert.IsTrue(EmoteManager.HandsOutRewards(new[] { Set(EmoteCategory.Use, null, Step(EmoteType.AwardXP, 100)) }));
            Assert.IsFalse(EmoteManager.HandsOutRewards(new[] { Set(EmoteCategory.Use, null, Step(EmoteType.AwardXP, -100)) }));
        }

        [TestMethod]
        public void HasSet_TheCategory_AndForAnAnswerItsQuestion()
        {
            var sets = new[] { Set(EmoteCategory.Use, null), Set(EmoteCategory.TestSuccess, "Ready") };

            Assert.IsTrue(EmoteManager.HasSet(sets, EmoteCategory.Use, null));
            Assert.IsFalse(EmoteManager.HasSet(sets, EmoteCategory.Activation, null));

            Assert.IsTrue(EmoteManager.HasSet(sets, EmoteCategory.TestSuccess, "ready"));
            Assert.IsFalse(EmoteManager.HasSet(sets, EmoteCategory.TestSuccess, "Other"));
            Assert.IsFalse(EmoteManager.HasSet(sets, EmoteCategory.TestFailure, "Ready"));   // no set for a No: nothing was lost
            Assert.IsFalse(EmoteManager.HasSet(null, EmoteCategory.Use, null));
        }

        /// <summary>A No that only gets a farewell loses nothing. One that goes on to something else does, and so does any Yes.</summary>
        [TestMethod]
        public void HasSet_ANoThatOnlyGetsAFarewell()
        {
            var farewell = new[] { Step(EmoteType.TurnToTarget), Step(EmoteType.Motion), Step(EmoteType.Tell) };

            Assert.IsFalse(EmoteManager.HasSet(new[] { Set(EmoteCategory.TestFailure, "Q", farewell) }, EmoteCategory.TestFailure, "Q"));
            Assert.IsTrue(EmoteManager.HasSet(new[] { Set(EmoteCategory.TestSuccess, "Q", farewell) }, EmoteCategory.TestSuccess, "Q"));
            Assert.IsTrue(EmoteManager.HasSet(new[] { Set(EmoteCategory.TestFailure, "Q", Step(EmoteType.Tell), Step(EmoteType.InqYesNo)) }, EmoteCategory.TestFailure, "Q"));
        }

        /// <summary>A password has to match. A set for any text is reached by a tell, but plain talk nearby is not for it.</summary>
        [TestMethod]
        [DataRow(EmoteCategory.ReceiveTalkDirect, true)]
        [DataRow(EmoteCategory.HearChat, false)]
        public void HasSet_Speech(EmoteCategory category, bool anyTextCounts)
        {
            var password = new[] { Set(category, "Encapsulated") };

            Assert.IsTrue(EmoteManager.HasSet(password, category, "encapsulated"));
            Assert.IsFalse(EmoteManager.HasSet(password, category, "hello"));
            Assert.AreEqual(anyTextCounts, EmoteManager.HasSet(new[] { Set(category, null) }, category, "hello"));
        }
    }
}
