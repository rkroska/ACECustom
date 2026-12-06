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

        // one landblock holding these zones
        private static IEnumerable<IEnumerable<ZoneControlManager.ZoneRef>> One(params ZoneControlManager.ZoneRef[] zones) => new[] { zones };

        private static ZoneControlManager.ZoneRef Zone(int variation, double defaultOdds, double zoneOdds, double? monsterOdds = null)
        {
            var z = new ZoneControlManager.ZoneRef
            {
                Name = "z", Variation = variation, Default = Profile(defaultOdds),
                ByRank = new[] { Profile(zoneOdds), Profile(zoneOdds), Profile(zoneOdds), Profile(zoneOdds) },
            };
            if (monsterOdds.HasValue)
                z.Wcid = new Dictionary<uint, EvaluatedProfile[]> { [1] = new[] { Profile(monsterOdds.Value) } };
            return z;
        }

        [TestMethod]
        public void PositiveDefault_EveryZoneOverriddenToZero_DropsNothing()
            => Assert.IsFalse(ZoneControlManager.TierBountyCanDrop(11, One(Zone(11, 100, 0), Zone(11, 100, 0))));

        [TestMethod]
        public void ZeroDefault_ZoneOverrideEnablesIt_Drops()
            => Assert.IsTrue(ZoneControlManager.TierBountyCanDrop(11, One(Zone(11, 0, 100))));

        [TestMethod]
        public void MonsterBucketWithOdds_Drops()
            => Assert.IsTrue(ZoneControlManager.TierBountyCanDrop(11, One(Zone(11, 0, 0, 50))));

        [TestMethod]
        public void ZoneThatNeverWinsALandblock_DoesNotCount()
        {
            var wide = Zone(11, 0, 100); wide.LandblockCount = 2;
            var a = Zone(11, 0, 0); a.LandblockCount = 1;
            var b = Zone(11, 0, 0); b.LandblockCount = 1;
            // the wide zone covers two landblocks, and a smaller zone beats it on each
            Assert.IsFalse(ZoneControlManager.TierBountyCanDrop(11, new[] { new[] { wide, a }, new[] { wide, b } }));
            // it wins one landblock: it counts
            Assert.IsTrue(ZoneControlManager.TierBountyCanDrop(11, new[] { new[] { wide, a }, new[] { wide } }));
        }

        [TestMethod]
        public void ExemptMonsterBucket_DoesNotCount()
        {
            var z = Zone(11, 0, 0, 50);
            z.ExemptWcids = new HashSet<uint> { 1 };
            Assert.IsFalse(ZoneControlManager.TierBountyCanDrop(11, One(z)));
        }

        [TestMethod]
        public void OtherTiersZones_DoNotCount()
            => Assert.IsFalse(ZoneControlManager.TierBountyCanDrop(11, One(Zone(12, 0, 100))));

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
