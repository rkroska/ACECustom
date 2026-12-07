using System.Linq;

using ACE.Server.Controllers;
using ACE.Server.Managers.ZoneControl;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// The T11+ guide (/api/t11-guide) describes each tier's hunting augs the way TriuneEarning / AugRoll decide them, and
    /// reads the Bounty Ledger steps from the live setting. Pure rules: no server state.
    /// </summary>
    [TestClass]
    public class TierGuideControllerTests
    {
        private static TriuneEarning.Config Cfg(bool pool, bool hunting, bool gems, params TriuneTierRow[] rows)
        {
            var cfg = TriuneEarning.Defaults();
            cfg.DripEnabled = pool;
            cfg.Enabled = hunting;
            cfg.GemsEnabled = gems;
            cfg.Tiers = rows.ToList();
            return cfg;
        }

        [TestMethod]
        public void AugMode_PoolTierWithoutRoll_IsPool()
        {
            var row = new TriuneTierRow { Tier = 12 };
            Assert.AreEqual("pool", TierGuideController.AugMode(Cfg(true, false, false, row), row, 12));
        }

        [TestMethod]
        public void AugMode_PoolTierOff_IsOff()
        {
            var row = new TriuneTierRow { Tier = 12, RollOdds = 50 };
            Assert.AreEqual("off", TierGuideController.AugMode(Cfg(false, true, true, row), row, 12));
        }

        [TestMethod]
        public void AugMode_RollOddsSet_IsRoll()
        {
            var t13 = new TriuneTierRow { Tier = 13, RollOdds = 80 };
            var t16 = new TriuneTierRow { Tier = 16, RollOdds = 96, RollOdds2 = 285 };
            var cfg = Cfg(true, true, false, t13, t16);
            Assert.AreEqual("roll", TierGuideController.AugMode(cfg, t13, 13));
            Assert.AreEqual("roll", TierGuideController.AugMode(cfg, t16, 16));
        }

        [TestMethod]
        public void AugMode_T15PlusWithoutRoll_IsBands_OrGemsOnly()
        {
            var row = new TriuneTierRow { Tier = 17 };
            Assert.AreEqual("bands", TierGuideController.AugMode(Cfg(true, true, false, row), row, 17));
            Assert.AreEqual("gems", TierGuideController.AugMode(Cfg(true, false, true, row), row, 17));
            Assert.AreEqual("off", TierGuideController.AugMode(Cfg(true, false, false, row), row, 17));
        }

        [TestMethod]
        public void AugMode_LeftoverRollOddsWithRewardsOff_StillShowsGems()
        {
            var row = new TriuneTierRow { Tier = 17, RollOdds = 80 };
            Assert.AreEqual("gems", TierGuideController.AugMode(Cfg(true, false, true, row), row, 17));
            Assert.AreEqual("off", TierGuideController.AugMode(Cfg(true, false, false, row), row, 17));
        }

        [TestMethod]
        public void AugMode_ZeroPoints_IsOff()
        {
            var row = new TriuneTierRow { Tier = 17, Points = 0, RollOdds = 80 };
            Assert.AreEqual("off", TierGuideController.AugMode(Cfg(true, true, true, row), row, 17));
        }

        [TestMethod]
        public void AugMode_NoRow_IsOff()
        {
            Assert.AreEqual("off", TierGuideController.AugMode(Cfg(true, true, true), null, 18));
        }

        [TestMethod]
        public void ParseSteps_SkipsJunk()
        {
            CollectionAssert.AreEqual(new long[] { 100, 500, 1500 }, TierGuideController.ParseSteps(" 100, 500 ,x,-4,0,1500").ToArray());
            Assert.AreEqual(0, TierGuideController.ParseSteps(null).Count);
        }

        [TestMethod]
        public void CharmLevelsFor_StopsAtMaxLevelAndIncludesIt()
        {
            CollectionAssert.AreEqual(new[] { 1, 10, 25, 50, 60 }, TierGuideController.CharmLevelsFor(60));
            CollectionAssert.AreEqual(new[] { 1, 10, 25, 50, 75, 100 }, TierGuideController.CharmLevelsFor(100));
            CollectionAssert.AreEqual(new[] { 1 }, TierGuideController.CharmLevelsFor(1));
        }
    }
}
