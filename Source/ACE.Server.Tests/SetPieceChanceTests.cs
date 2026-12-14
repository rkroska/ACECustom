using System;

using ACE.Database.Models.World;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Models;
using ACE.Server.Factories.Entity;
using ACE.Server.Factories.Tables;
using ACE.Server.Managers;
using ACE.Server.WorldObjects;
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

        private static Clothing OuterArmor()
        {
            var weenie = new ACE.Entity.Models.Weenie { WeenieClassId = 424260, ClassName = "TestSetChanceHelm", WeenieType = WeenieType.Clothing };
            var wo = new Clothing(weenie, new ObjectGuid(0xF0004260));
            wo.ArmorLevel = 100;
            wo.ClothingPriority = (CoverageMask)CoverageMaskHelper.Outerwear;
            return wo;
        }

        private static int RollHits(int tier, float quality)
        {
            var wo = OuterArmor();
            var profile = new TreasureDeath { Tier = tier, LootQualityMod = quality };
            var roll = new TreasureRoll();
            var hits = 0;
            for (var i = 0; i < 60; i++)
                if (EquipmentSetChance.Roll(wo, profile, roll) != null)
                    hits++;
            return hits;
        }

        /// <summary>Roll itself: T9 / T10 / T11+ follow their own live chance whatever the profile's quality, T7/T8 keep the retail table.</summary>
        [TestMethod]
        public void Roll_TierWiring()
        {
            var keys = new[] { "zc_set_piece_chance_t9", "zc_set_piece_chance_t10", "zc_set_piece_chance" };
            var original = new[] { ServerConfig.zc_set_piece_chance_t9.Value, ServerConfig.zc_set_piece_chance_t10.Value, ServerConfig.zc_set_piece_chance.Value };
            void SetAll(double v) { foreach (var k in keys) Assert.IsTrue(ServerConfig.SetValue(k, v, markModified: false)); }
            try
            {
                SetAll(0);
                foreach (var tier in new[] { 9, 10, 11, 14 })
                    Assert.AreEqual(0, RollHits(tier, 1.0f), $"tier {tier}: chance 0 gives no set even from a quality 1.0 profile");
                Assert.AreEqual(60, RollHits(8, 1.0f), "tier 8 keeps the retail table (quality 1.0 always wins), whatever the live chances");

                SetAll(1);
                foreach (var tier in new[] { 9, 10, 11, 14 })
                    Assert.AreEqual(60, RollHits(tier, 0f), $"tier {tier}: chance 1 gives a set from a quality 0 profile");
                Assert.IsTrue(RollHits(8, 0f) < 60, "tier 8 does not follow the live chance of 1");

                // each tier reads only its own setting
                Assert.IsTrue(ServerConfig.SetValue("zc_set_piece_chance_t10", 0.0, markModified: false));
                Assert.AreEqual(60, RollHits(9, 0f));
                Assert.AreEqual(0, RollHits(10, 0f));
                Assert.AreEqual(60, RollHits(11, 0f));
            }
            finally
            {
                for (var i = 0; i < keys.Length; i++)
                    ServerConfig.SetValue(keys[i], original[i], markModified: false);
            }
        }
    }
}
