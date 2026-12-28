using ACE.Server.Managers.WeaponScaling;
using ACE.Server.Managers.ZoneControl;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Luminance bank cap (zc_lum_bank_max_tier, owner 2026-12-06): with the augs for a zone above the cap a player banks no luminance from kills there.
    /// Pure rule plus the reward-tier ladder it reads; no DB, no player.
    /// </summary>
    [TestClass]
    public class LumBankRuleTests
    {
        [TestMethod]
        public void Default_cap_15_stops_only_T16_augs_on_T16_kills()
        {
            for (var player = 0; player <= 25; player++)
                for (var kill = 0; kill <= 25; kill++)
                    Assert.AreEqual(player >= 16 && kill >= 16, LumBankRule.Blocks(player, kill, 15), $"T{player} augs, T{kill} kill");
        }

        [TestMethod]
        public void Zero_or_negative_cap_is_off()
        {
            Assert.IsFalse(LumBankRule.Blocks(25, 25, 0));
            Assert.IsFalse(LumBankRule.Blocks(25, 25, -1));
        }

        [TestMethod]
        public void Cap_moves_the_line()
        {
            Assert.IsFalse(LumBankRule.Blocks(20, 20, 20));
            Assert.IsFalse(LumBankRule.Blocks(21, 20, 20), "T21 augs still bank T20 kills");
            Assert.IsTrue(LumBankRule.Blocks(21, 21, 20));
            Assert.IsTrue(LumBankRule.Blocks(11, 11, 10), "a cap of 10 stops T11+ augs in T11+ zones");
        }

        [TestMethod]
        public void A_kill_outside_the_zones_always_banks()
        {
            Assert.IsFalse(LumBankRule.Blocks(25, 0, 5), "retail kill");
            Assert.IsFalse(LumBankRule.Blocks(25, TierRewardScale.BelowZoneTier, 5), "T10 kill, even under a cap below 10");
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
            Assert.IsFalse(LumBankRule.Blocks(t15AugsEnl325, 16, 15), "T15 augs, ENL 325: banks");
            Assert.IsTrue(LumBankRule.Blocks(t16AugsEnl325, 16, 15), "T16 augs, ENL 325: does not bank");
            Assert.IsFalse(LumBankRule.Blocks(t16AugsEnl300, 16, 15), "T16 augs short of ENL 325: still T15, banks");
        }
    }
}
