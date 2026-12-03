using System.Linq;

using ACE.Server.WorldObjects.Managers;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>TellQuestStampsLeft: which stamps a GrantRandomQuestStamp message offers, and the text the player is told.</summary>
    [TestClass]
    public class QuestStampsLeftTests
    {
        [TestMethod]
        public void Offered_PlainList()
        {
            CollectionAssert.AreEqual(new[] { "A", "B" }, EmoteManager.GetOfferedQuestStamps("A, B,"));
        }

        [TestMethod]
        public void Offered_SkipsPrefixes()
        {
            CollectionAssert.AreEqual(new[] { "A", "B" }, EmoteManager.GetOfferedQuestStamps("REFUND:987100|A,B"));
            CollectionAssert.AreEqual(new[] { "A", "B" }, EmoteManager.GetOfferedQuestStamps("TAKE:987100|A,B"));
            CollectionAssert.AreEqual(new[] { "A", "B" }, EmoteManager.GetOfferedQuestStamps(" TAKE:987100:2| REFUND:987100|A,B"));
        }

        [TestMethod]
        public void Offered_CountsADuplicateOnce()
        {
            Assert.AreEqual(1, EmoteManager.GetOfferedQuestStamps("Dynamic_1_D,Dynamic_1_d").Count);
        }

        [TestMethod]
        public void Offered_KeepsPipesInsideNames()
        {
            CollectionAssert.AreEqual(new[] { "A|x", "B" }, EmoteManager.GetOfferedQuestStamps("REFUND:1|A|x,B"));
        }

        [TestMethod]
        public void Offered_EmptyWhenNoUsableList()
        {
            foreach (var message in new[] { null, "", "  ", "TAKE:1", "REFUND:1", "REFUND:1|", "REFUND:1|TAKE:1|A" })
                Assert.IsFalse(EmoteManager.GetOfferedQuestStamps(message).Any(), message);
        }

        [TestMethod]
        public void Text_FillsInBothCounts()
        {
            Assert.AreEqual("412 of 1,542 left", EmoteManager.FormatQuestStampsLeft("%qsl of %qsm left", "all %qsm", 412, 1542));
        }

        [TestMethod]
        public void Text_NoneLeft()
        {
            Assert.AreEqual("all 1,542", EmoteManager.FormatQuestStampsLeft("%qsl of %qsm left", "all %qsm", 0, 1542));
        }

        [TestMethod]
        public void Text_NoneLeft_WithoutItsOwnLine()
        {
            Assert.AreEqual("0 of 1,542 left", EmoteManager.FormatQuestStampsLeft("%qsl of %qsm left", null, 0, 1542));
        }
    }
}
