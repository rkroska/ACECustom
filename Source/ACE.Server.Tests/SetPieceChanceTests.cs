using ACE.Server.Factories.Tables;
using ACE.Server.Managers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>The T11+ set-piece drop chance (zc_set_piece_chance): the pure roll.</summary>
    [TestClass]
    public class SetPieceChanceTests
    {
        private static int Hits(double chance, float quality)
        {
            var hits = 0;
            for (var i = 0; i < 1000; i++)
                if (EquipmentSetChance.RollsT11Set((i + 0.5f) / 1000f, chance, quality))
                    hits++;
            return hits;
        }

        [TestMethod]
        public void Default_IsTheOldFixedRate()
        {
            Assert.AreEqual(0.34, EquipmentSetChance.DefaultT11SetChance);
            Assert.AreEqual(EquipmentSetChance.DefaultT11SetChance, ServerConfig.zc_set_piece_chance.Value);
            Assert.AreEqual(340, Hits(0.34, 0f));
            Assert.AreEqual(340, Hits(0.34, 0.3f));
        }

        [TestMethod]
        public void LoweredChance_LowersTheShare()
        {
            Assert.AreEqual(100, Hits(0.10, 0.3f));
            Assert.AreEqual(50, Hits(0.05, 0.3f));
        }

        [TestMethod]
        public void HighQualityProfile_WinsOnlyAboveTheMissShare()
        {
            Assert.AreEqual(1000, Hits(0.34, 0.75f));
            Assert.AreEqual(100, Hits(0.10, 0.75f));
        }

        [TestMethod]
        public void EndsAndBadValues()
        {
            Assert.AreEqual(0, Hits(0, 1f));
            Assert.AreEqual(0, Hits(-1, 0.8f));
            Assert.AreEqual(1000, Hits(1, 0f));
            Assert.AreEqual(1000, Hits(5, 0f));
            Assert.AreEqual(340, Hits(double.NaN, 0f));
        }
    }
}
