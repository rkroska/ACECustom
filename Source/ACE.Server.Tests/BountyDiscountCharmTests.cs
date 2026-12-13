using System;
using System.Globalization;
using System.Linq;

using ACE.Entity.Enum.Properties;
using ACE.Server.WorldObjects;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Block = ACE.Server.WorldObjects.CharmSettingsManager.BountyDiscountBlock;

namespace ACE.Server.Tests
{
    /// <summary>
    /// The Bounty Discount Charm (2026-12-13): levels 0-100; a week of Prestige Coins (40 an hour, 24 hours, 7 days = 6,720)
    /// reaches level 20 and each level costs 4 pct more than the one before; the cut starts small and ramps up by the same
    /// 4 pct a level, to half the kills at level 100 (a 5,000 kill bounty asks for 2,500). Pure: a fresh block in every test
    /// (the live one is never changed), no database, no world.
    /// </summary>
    [TestClass]
    public class BountyDiscountCharmTests
    {
        private static Block Fresh() => new Block();

        [TestMethod]
        public void Defaults_AreTheAgreedDesign()
        {
            var b = Fresh();
            Assert.IsTrue(b.Enabled);
            Assert.AreEqual(0, b.FirstLevel);
            Assert.AreEqual(100, b.TopLevel, "no level-20 cap");
            Assert.AreEqual(40L * 24 * 7, b.Coins20);
            Assert.AreEqual(1.04, b.CoinGrowth, 1e-12);
            Assert.AreEqual(50.0, b.Percent100, 1e-12);
            Assert.AreEqual(1.04, b.Ramp, 1e-12);
            Assert.AreEqual(279294L, b.MaxCoins);
        }

        [TestMethod]
        public void LevelTwenty_CostsExactlyCoins20_WhateverTheGrowth()
        {
            foreach (var growth in new[] { 1.0, 1.01, 1.02, 1.03, 1.04, 1.05, 1.1, 1.2 })
                foreach (var coins20 in new long[] { 1000, 5600, 6720, 10_000_000 })
                    Assert.AreEqual(coins20, Block.ReachTable(coins20, growth)[20], $"{coins20} coins at growth {growth}");
        }

        [TestMethod]
        public void Prices_RiseFourPercentALevel_ToLevel100()
        {
            var reach = Block.ReachTable(6720, 1.04);
            Assert.AreEqual(0L, reach[0]);
            Assert.AreEqual(226L, reach[1]);        // 6,720 x 0.04 / (1.04^20 - 1) = 225.7
            Assert.AreEqual(460L, reach[2]);
            Assert.AreEqual(2709L, reach[10]);
            Assert.AreEqual(6245L, reach[19]);
            Assert.AreEqual(7214L, reach[21]);
            Assert.AreEqual(34452L, reach[50]);
            Assert.AreEqual(279294L, reach[100]);   // about 41.6 weeks of the same farming
            for (var level = 2; level <= 100; level++)
            {
                var price = reach[level] - reach[level - 1];
                var before = reach[level - 1] - reach[level - 2];
                Assert.IsTrue(price >= 1 && price >= before - 1, $"price of level {level}: {price} after {before}");
            }

            // growth 1: every level the same, 336
            var flat = Block.ReachTable(6720, 1.0);
            for (var level = 0; level <= 100; level++)
                Assert.AreEqual(336L * level, flat[level], $"flat, level {level}");
        }

        [TestMethod]
        public void LevelFromCoins_IsExactAtEveryThreshold()
        {
            var b = Fresh();
            Assert.AreEqual(0, b.LevelFromCoins(0));
            Assert.AreEqual(0, b.LevelFromCoins(-5));
            for (var level = 1; level <= 100; level++)
            {
                Assert.AreEqual(level, b.LevelFromCoins(b.CoinsToReach(level)), $"at level {level}");
                Assert.AreEqual(level - 1, b.LevelFromCoins(b.CoinsToReach(level) - 1), $"one coin under level {level}");
            }
            Assert.AreEqual(100, b.LevelFromCoins(long.MaxValue), "never past level 100");
        }

        [TestMethod]
        public void LevelOneHundred_TakesAFiveThousandKillBountyToHalf()
        {
            var b = Fresh();
            Assert.AreEqual(5000, b.DiscountBasisPointsAt(100));
            Assert.AreEqual(2500, Block.DiscountedKills(5000, b.DiscountBasisPointsAt(100)));
            Assert.AreEqual(5000, Block.DiscountedKills(5000, b.DiscountBasisPointsAt(0)), "level 0 takes nothing off");
        }

        [TestMethod]
        public void TheCut_StartsSlow_AndRampsUp()
        {
            var b = Fresh();
            Assert.AreEqual(4, b.DiscountBasisPointsAt(1));       // 0.04 pct: a 5,000 kill bounty asks for 4,998
            Assert.AreEqual(49, b.DiscountBasisPointsAt(10));
            Assert.AreEqual(120, b.DiscountBasisPointsAt(20));    // a week of coins: 1.2 pct
            Assert.AreEqual(617, b.DiscountBasisPointsAt(50));
            Assert.AreEqual(2227, b.DiscountBasisPointsAt(80));
            Assert.AreEqual(3345, b.DiscountBasisPointsAt(90));
            Assert.AreEqual(4998, Block.DiscountedKills(5000, b.DiscountBasisPointsAt(1)));
            Assert.AreEqual(4692, Block.DiscountedKills(5000, b.DiscountBasisPointsAt(50)));

            // every level cuts more than the one before, and adds at least as much as the one before did (to 1 bp)
            for (var level = 1; level <= 100; level++)
                Assert.IsTrue(b.DiscountBasisPointsAt(level) > b.DiscountBasisPointsAt(level - 1), $"level {level}");
            for (var level = 2; level <= 100; level++)
            {
                var added = b.DiscountBasisPointsAt(level) - b.DiscountBasisPointsAt(level - 1);
                var before = b.DiscountBasisPointsAt(level - 1) - b.DiscountBasisPointsAt(level - 2);
                Assert.IsTrue(added >= before - 1, $"level {level} adds {added} after {before}");
            }
            Assert.IsTrue(b.DiscountBasisPointsAt(100) - b.DiscountBasisPointsAt(99) > 40 * b.DiscountBasisPointsAt(1), "the top levels give the most");
        }

        [TestMethod]
        public void DiscountFor_TakesLevelAndCutFromOneReadOfTheSettings()
        {
            var b = Fresh();
            Assert.AreEqual(0, b.DiscountFor(0, out var level));
            Assert.AreEqual(0, level);
            Assert.AreEqual(4, b.DiscountFor(226, out level));
            Assert.AreEqual(1, level);
            Assert.AreEqual(120, b.DiscountFor(6720, out level));
            Assert.AreEqual(20, level);
            Assert.AreEqual(5000, b.DiscountFor(279294, out level));
            Assert.AreEqual(100, level);

            b.TrySet("enabled", "off");
            Assert.AreEqual(0, b.DiscountFor(279294, out level), "switched off for everyone: no cut");
            Assert.AreEqual(0, level);
        }

        [TestMethod]
        public void EveryCoin_BuysTheSameCut_WhenRampIsThePriceGrowth()
        {
            var b = Fresh();
            for (var level = 0; level <= 100; level++)
            {
                var proportional = 5000.0 * b.CoinsToReach(level) / b.MaxCoins;
                Assert.IsTrue(Math.Abs(b.DiscountBasisPointsAt(level) - proportional) <= 1.0, $"level {level}: {b.DiscountBasisPointsAt(level)} bp against {proportional:0.00}");
            }
        }

        [TestMethod]
        public void RampOne_IsAStraightLine_AndNothingPassesNinetyPercent()
        {
            for (var level = 0; level <= 100; level++)
                Assert.AreEqual(50 * level, Block.DiscountBasisPoints(level, 50.0, 1.0), $"level {level}");
            Assert.AreEqual(9000, Block.DiscountBasisPoints(100, 99.0, 1.04));
            Assert.AreEqual(0, Block.DiscountBasisPoints(100, 0.0, 1.04));
            Assert.AreEqual(5000, Block.DiscountBasisPoints(150, 50.0, 1.04), "past 100 counts as 100");
        }

        [TestMethod]
        public void DiscountedKills_NeverCutsMoreThanItSays_AndLeavesAKill()
        {
            foreach (var bp in new[] { 0, 4, 49, 120, 617, 2227, 5000, 9000 })
                for (var kills = 1; kills <= 6000; kills += 7)
                {
                    var after = Block.DiscountedKills(kills, bp);
                    Assert.IsTrue(after >= 1 && after <= kills, $"{kills} kills, {bp} bp: {after}");
                    Assert.IsTrue((long)(kills - after) * 10000 <= (long)kills * bp, $"{kills} kills, {bp} bp: cut more than it says");
                    Assert.IsTrue(after == 1 || (long)(kills - after + 1) * 10000 > (long)kills * bp, $"{kills} kills, {bp} bp: rounded down by a whole kill");
                }
            Assert.AreEqual(1, Block.DiscountedKills(1, 9000));
            Assert.AreEqual(1000, Block.DiscountedKills(1000, 4), "0.4 of a kill off rounds to none");
        }

        [TestMethod]
        public void Settings_RefuseWhatTheyCannotTake_AndMaxLevelCanHoldEveryoneLower()
        {
            var b = Fresh();
            StringAssert.Contains(b.TrySet("maxlevel", "0"), "must be");
            StringAssert.Contains(b.TrySet("maxlevel", "101"), "must be");
            StringAssert.Contains(b.TrySet("percent100", "91"), "must be");
            StringAssert.Contains(b.TrySet("ramp", "0.9"), "must be");
            StringAssert.Contains(b.TrySet("ramp", "1.3"), "must be");
            StringAssert.Contains(b.TrySet("coingrowth", "0.9"), "must be");
            StringAssert.Contains(b.TrySet("coins20", "999"), "must be");
            Assert.IsNull(b.TrySet("nosuchkey", "1"));
            Assert.AreEqual(100, b.TopLevel);
            Assert.AreEqual(279294L, b.MaxCoins, "nothing changed");

            // held at 20: the curves stay as they are, nobody goes past it
            Assert.IsNotNull(b.TrySet("maxlevel", "20"));
            Assert.AreEqual(6720L, b.MaxCoins);
            Assert.AreEqual(20, b.LevelFromCoins(long.MaxValue));
            Assert.AreEqual(120, b.DiscountBasisPointsAt(100), "held to maxlevel");
            Assert.AreEqual(279294L, b.ProjectedCoinsToReach(100));

            // a quicker start keeps half the kills at level 100
            Assert.IsNotNull(b.TrySet("maxlevel", "100"));
            Assert.IsNotNull(b.TrySet("ramp", "1.02"));
            Assert.AreEqual(389, b.DiscountBasisPointsAt(20));
            Assert.AreEqual(5000, b.DiscountBasisPointsAt(100));
        }

        [TestMethod]
        public void Settings_RoundTripThroughTheirSavedRows()
        {
            var a = Fresh();
            a.TrySet("maxlevel", "60");
            a.TrySet("coins20", "5,600");
            a.TrySet("coingrowth", "1.035");
            a.TrySet("percent100", "45");
            a.TrySet("ramp", "1.025");
            a.TrySet("off", null);

            var b = Fresh();
            foreach (var (key, value) in a.GetAllRaw())
                b.ApplyRaw(key, value);
            CollectionAssert.AreEqual(a.GetAllRaw().ToList(), b.GetAllRaw().ToList());
            Assert.AreEqual(a.MaxCoins, b.MaxCoins);
            Assert.AreEqual(a.DiscountBasisPointsAt(60), b.DiscountBasisPointsAt(60));
            Assert.IsFalse(b.Enabled);

            b.Reset();
            CollectionAssert.AreEqual(Fresh().GetAllRaw().ToList(), b.GetAllRaw().ToList());

            // a saved row the checks refuse keeps the current value (and is logged)
            b.ApplyRaw("maxlevel", "500");
            b.ApplyRaw("ramp", "NaN");
            Assert.AreEqual(100, b.TopLevel);
            Assert.AreEqual(1.04, b.Ramp, 1e-12);
        }

        [TestMethod]
        public void Charm_IsWiredLikeTheOthers_ButIsNoCombatCharm()
        {
            var id = CharmAbilityRegistry.BountyDiscountAbilityId;
            Assert.AreEqual(id, CharmAbilityRegistry.GetAbilityIdForWCID(78780033));
            Assert.IsTrue(CharmAbilityRegistry.RegisteredIds.Contains(id));
            Assert.AreEqual("Bounty Discount", CharmAbilityRegistry.GetDisplayName(id));
            var sameId = typeof(CharmAbilityRegistry).GetFields()
                .Where(f => f.IsLiteral && f.FieldType == typeof(int) && f.Name.EndsWith("AbilityId"))
                .Count(f => (int)f.GetRawConstantValue() == id);
            Assert.AreEqual(1, sameId, "another ability on the same id would toggle the wrong player property");

            Assert.AreEqual(PropertyInt64.BountyDiscountCharmCoins, Player.CharmCoinsProperty(id));
            Assert.AreSame((object)CharmSettingsManager.BountyDiscount, (object)CharmSettingsManager.CoinLevelsFor(id));
            Assert.AreEqual(id, CharmSettingsManager.CoinLevelsAbilityId(Block.CharmName));
            Assert.IsNull(CharmSettingsManager.LeveledBlockFor(id), "no T11+ rule and no zone cap");
            Assert.AreEqual(0, CharmSettingsManager.LeveledAbilityId(Block.CharmName));
            Assert.IsTrue(CharmSettingsManager.ExportAll().ContainsKey(Block.CharmName), "exported and imported with the other charms");

            // the combat charms keep their 1-100 through the shared interface
            CharmSettingsManager.ICoinLevels armorBreaker = CharmSettingsManager.ArmorBreaker;
            Assert.AreEqual(1, armorBreaker.FirstLevel);
            Assert.AreEqual(100, armorBreaker.TopLevel);
        }

        [TestMethod]
        public void Texts_ReadForPlayers_InPlainAscii()
        {
            // {:N0} groups digits by the current culture - pin en-US so "226" and "4,998" match on any machine
            var culture = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            try
            {
                var b = Fresh();
                Assert.AreEqual("Level 0 (0% to 1)", Player.CharmLevelText(b, 0));
                Assert.AreEqual("Level 100 (max)", Player.CharmLevelText(b, 279294));
                Assert.AreEqual("Level 100 (max)", Player.CharmLevelText(b, 9_999_999));
                Assert.AreEqual("Put 226 Prestige Coins into your Bounty Discount Charm?\n\nCoins: 0 -> 226\nLevel 0 -> Level 1 (0% to 2)",
                    Player.CharmInfusionPromptText(b, 0, 226));
                StringAssert.EndsWith(Player.CharmInfusionPromptText(b, b.CoinsToReach(99), b.CoinsToReach(100) - b.CoinsToReach(99)), "Level 99 -> Level 100 (max)");
                Assert.IsNull(Player.CoinsToNextLevelText(b, 279294));
                Assert.AreEqual("Bounty Discount Charm - Level 0 (0% to 1) - 0 coins put in - 226 more coins to level 1", Player.CharmProgressText(b, 0));

                StringAssert.Contains(b.PlayerText(100), "50% fewer kills");
                StringAssert.Contains(b.PlayerText(100), "asks for 2,500");
                StringAssert.Contains(b.PlayerText(1), "0.04% fewer kills");
                StringAssert.Contains(b.PlayerText(0), "Level 0");
                foreach (var text in new[] { b.PlayerText(0), b.PlayerText(1), b.PlayerText(50), b.PlayerText(100), b.CurveText(), b.Dump(), b.Help() })
                    Assert.IsTrue(text.All(c => c < 128 && c != '\r'), $"not plain ASCII: {text}");

                b.TrySet("enabled", "off");
                StringAssert.Contains(b.PlayerText(100), "switched off");
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
            }
        }
    }
}
