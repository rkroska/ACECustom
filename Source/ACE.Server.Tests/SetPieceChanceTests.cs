using ACE.Server.Factories.Tables;
using ACE.Server.Managers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>The T9 / T10 / T11+ set-piece drop chances (zc_set_piece_chance_t9, _t10, zc_set_piece_chance): the pure roll.</summary>
    [TestClass]
    public class SetPieceChanceTests
    {
        private static int Hits(double chance, double fallback = EquipmentSetChance.DefaultT11SetChance)
        {
            var hits = 0;
            for (var i = 0; i < 1000; i++)
                if (EquipmentSetChance.RollsSetPiece((i + 0.5f) / 1000f, chance, fallback))
                    hits++;
            return hits;
        }

        [TestMethod]
        public void Defaults_PerTier()
        {
            Assert.AreEqual(0.50, ServerConfig.zc_set_piece_chance_t9.Value);
            Assert.AreEqual(0.40, ServerConfig.zc_set_piece_chance_t10.Value);
            Assert.AreEqual(0.34, ServerConfig.zc_set_piece_chance.Value);
            Assert.AreEqual(EquipmentSetChance.DefaultT9SetChance, EquipmentSetChance.DefaultSetPieceChance(9));
            Assert.AreEqual(EquipmentSetChance.DefaultT10SetChance, EquipmentSetChance.DefaultSetPieceChance(10));
            Assert.AreEqual(EquipmentSetChance.DefaultT11SetChance, EquipmentSetChance.DefaultSetPieceChance(11));
            Assert.AreEqual(EquipmentSetChance.DefaultT11SetChance, EquipmentSetChance.DefaultSetPieceChance(25));
        }

        [TestMethod]
        public void EachTier_ReadsItsOwnSetting_T7T8UseTheRetailTable()
        {
            Assert.IsNull(EquipmentSetChance.SetPieceChanceSetting(7));
            Assert.IsNull(EquipmentSetChance.SetPieceChanceSetting(8));
            Assert.AreEqual(ServerConfig.zc_set_piece_chance_t9.Value, EquipmentSetChance.SetPieceChanceSetting(9));
            Assert.AreEqual(ServerConfig.zc_set_piece_chance_t10.Value, EquipmentSetChance.SetPieceChanceSetting(10));
            Assert.AreEqual(ServerConfig.zc_set_piece_chance.Value, EquipmentSetChance.SetPieceChanceSetting(11));
            Assert.AreEqual(ServerConfig.zc_set_piece_chance.Value, EquipmentSetChance.SetPieceChanceSetting(18));
        }

        [TestMethod]
        public void Chance_IsTheShare()
        {
            Assert.AreEqual(500, Hits(0.50));
            Assert.AreEqual(400, Hits(0.40));
            Assert.AreEqual(340, Hits(0.34));
            Assert.AreEqual(250, Hits(0.25));
            Assert.AreEqual(50, Hits(0.05));
        }

        [TestMethod]
        public void EndsAndBadValues()
        {
            Assert.AreEqual(0, Hits(0));
            Assert.AreEqual(0, Hits(-1));
            Assert.AreEqual(1000, Hits(1));
            Assert.AreEqual(1000, Hits(5));
            Assert.AreEqual(340, Hits(double.NaN, 0.34));
            Assert.AreEqual(500, Hits(double.NaN, 0.50));
        }
    }
}
