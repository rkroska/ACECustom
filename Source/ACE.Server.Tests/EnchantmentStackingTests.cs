using ACE.Entity.Models;
using ACE.Server.Entity;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Enchantment stacking. Prod (2026-12-25): 2.7M enchantment rows, armor with 1,200+ layers of the same bane from the same
    /// caster. A recast refreshes only when the new cast's power equals the stored one. The new cast carries the caster's aug
    /// level, but a bane cast on an item is stored WITHOUT an aug stamp (AugmentationLevelWhenCast null), so 400 + augs never
    /// equalled the stored 400 and every recast made a new layer. A caster with zero augs refreshed, as retail does.
    /// </summary>
    [TestClass]
    public class EnchantmentStackingTests
    {
        private const int BanePower = 400;
        private const long CasterAugs = 4105;

        private static PropertiesEnchantmentRegistry Stored(int power, long? stampedAug) => new PropertiesEnchantmentRegistry
        {
            PowerLevel = (uint)power,
            AugmentationLevelWhenCast = stampedAug,
        };

        [TestMethod]
        public void UnstampedBane_RecastByAugmentedCaster_IsTheSamePower()
        {
            // the prod case: bane on armor, stored with no aug stamp, recast by a caster with 4105 augs
            Assert.AreEqual(0, AddEnchantmentResult.ComparePower(BanePower, CasterAugs, Stored(BanePower, null)));
        }

        [TestMethod]
        public void UnstampedBane_RecastByZeroAugCaster_IsTheSamePower()
        {
            Assert.AreEqual(0, AddEnchantmentResult.ComparePower(BanePower, 0, Stored(BanePower, null)));
        }

        [TestMethod]
        public void UnstampedEntry_StrongerStoredSpell_StillSurpassesTheAugmentedCast()
        {
            // a power-500 spell must not lose its rank because the other caster has augs
            Assert.IsTrue(AddEnchantmentResult.ComparePower(BanePower, CasterAugs, Stored(500, null)) < 0);
        }

        [TestMethod]
        public void UnstampedEntry_WeakerStoredSpell_IsSurpassed()
        {
            Assert.IsTrue(AddEnchantmentResult.ComparePower(BanePower, CasterAugs, Stored(300, null)) > 0);
        }

        [TestMethod]
        public void StampedEntry_SameAugLevel_IsTheSamePower()
        {
            // Impenetrability: stamped, so a recast at the same aug level refreshes
            Assert.AreEqual(0, AddEnchantmentResult.ComparePower(BanePower, CasterAugs, Stored(BanePower, CasterAugs)));
        }

        [TestMethod]
        public void StampedEntry_HigherAugLevel_Surpasses()
        {
            // unchanged: an aug gained since the stamp still makes a new, stronger layer
            Assert.IsTrue(AddEnchantmentResult.ComparePower(BanePower, CasterAugs + 1, Stored(BanePower, CasterAugs)) > 0);
        }

        [TestMethod]
        public void StampedEntry_LowerAugLevel_IsSurpassed()
        {
            Assert.IsTrue(AddEnchantmentResult.ComparePower(BanePower, CasterAugs - 1, Stored(BanePower, CasterAugs)) < 0);
        }

        [TestMethod]
        public void StampedZero_ZeroAugCaster_IsTheSamePower()
        {
            Assert.AreEqual(0, AddEnchantmentResult.ComparePower(BanePower, 0, Stored(BanePower, 0)));
        }
    }
}
