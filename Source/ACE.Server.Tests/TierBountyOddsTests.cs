using System.Collections.Generic;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.Managers.ZoneScaling;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    [TestClass]
    public class TierBountyOddsTests
    {
        private static EvaluatedProfile Profile(double odds) => new EvaluatedProfile("t", 11, ZoneVariant.Minion,
            new Dictionary<string, double>(System.StringComparer.OrdinalIgnoreCase) { [ZoneStat.BountyOdds] = odds });

        [TestMethod]
        public void NoProfiles_DropNothing() => Assert.IsFalse(ZoneControlManager.AnyBountyOdds(new List<EvaluatedProfile>()));

        [TestMethod]
        public void EveryZoneOverriddenToZero_DropsNothing()
            => Assert.IsFalse(ZoneControlManager.AnyBountyOdds(new[] { Profile(0), Profile(0) }));

        [TestMethod]
        public void OneZoneWithOdds_Drops()
            => Assert.IsTrue(ZoneControlManager.AnyBountyOdds(new[] { Profile(0), Profile(100) }));
    }
}
