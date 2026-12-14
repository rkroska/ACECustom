using ACE.Server.Managers.WeaponScaling;
using ACE.Server.Managers.ZoneControl;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Luminance bank cap (zc_lum_bank_max_tier, owner 2026-12-06): above the cap a player banks no award luminance.
    /// Pure rule plus the reward-tier ladder it reads; no DB, no player.
    /// </summary>
    [TestClass]
    public class LumBankRuleTests
    {
        [TestMethod]
        public void Default_cap_15_banks_through_T15_and_stops_at_T16()
        {
            Assert.IsFalse(LumBankRule.Blocks(0, 15), "below T11 always banks");
            Assert.IsFalse(LumBankRule.Blocks(10, 15));
            for (var t = 11; t <= 15; t++)
                Assert.IsFalse(LumBankRule.Blocks(t, 15), $"T{t} banks");
            for (var t = 16; t <= 25; t++)
                Assert.IsTrue(LumBankRule.Blocks(t, 15), $"T{t} does not bank");
        }

        [TestMethod]
        public void Zero_or_negative_cap_is_off()
        {
            Assert.IsFalse(LumBankRule.Blocks(25, 0));
            Assert.IsFalse(LumBankRule.Blocks(25, -1));
        }

        [TestMethod]
        public void Cap_moves_the_line()
        {
            Assert.IsFalse(LumBankRule.Blocks(20, 20));
            Assert.IsTrue(LumBankRule.Blocks(21, 20));
            Assert.IsTrue(LumBankRule.Blocks(11, 10), "a cap of 10 stops every T11+ player");
        }

        /// <summary>
        /// The folded ladder (WeaponScalingManager defaults, the same numbers the live server loads): T16 asks Creature 6,500
        /// and Item / Life 4,500 plus Enlightenment 325. T15 augs with ENL 325 stay T15 and bank; T16 augs bank only with
        /// less than ENL 325. Matches the 2026-12-06 in-game test (+Admin Test One at 6000/4000/4000 = T15, 6500/4500/4500 = T16).
        /// </summary>
        [TestMethod]
        public void T16_needs_its_own_augs_and_Enlightenment_325()
        {
            var rows = WeaponScalingManager.BuildDefaults().Tiers;

            var t15AugsEnl325 = TierHitGate.HighestTier(6000, 4000, 4000, rows, 325);
            var t16AugsEnl325 = TierHitGate.HighestTier(6500, 4500, 4500, rows, 325);
            var t16AugsEnl300 = TierHitGate.HighestTier(6500, 4500, 4500, rows, 300);

            Assert.AreEqual(15, t15AugsEnl325);
            Assert.AreEqual(16, t16AugsEnl325);
            Assert.AreEqual(15, t16AugsEnl300);
            Assert.IsFalse(LumBankRule.Blocks(t15AugsEnl325, 15), "T15 augs, ENL 325: banks");
            Assert.IsTrue(LumBankRule.Blocks(t16AugsEnl325, 15), "T16 augs, ENL 325: does not bank");
            Assert.IsFalse(LumBankRule.Blocks(t16AugsEnl300, 15), "T16 augs short of ENL 325: still T15, banks");
        }

        /// <summary>An offline patron (allegiance pass-up) is read from stored properties: same tier as a loaded player.</summary>
        [TestMethod]
        public void Offline_record_reads_the_same_tier()
        {
            var rows = WeaponScalingManager.BuildDefaults().Tiers;
            var t16 = new System.Collections.Generic.Dictionary<ACE.Entity.Enum.Properties.PropertyInt64, long>
            {
                [ACE.Entity.Enum.Properties.PropertyInt64.LumAugCreatureCount] = 6500,
                [ACE.Entity.Enum.Properties.PropertyInt64.LumAugItemCount] = 4500,
                [ACE.Entity.Enum.Properties.PropertyInt64.LumAugLifeCount] = 4500,
            };
            long? Get(ACE.Entity.Enum.Properties.PropertyInt64 p) => t16.TryGetValue(p, out var v) ? v : null;

            Assert.AreEqual(16, LumBankRule.StoredRewardTier(Get, 325, rows));
            Assert.AreEqual(15, LumBankRule.StoredRewardTier(Get, 300, rows));
            Assert.AreEqual(0, LumBankRule.StoredRewardTier(_ => null, 0, rows), "an empty record is below T11");
        }
    }
}
