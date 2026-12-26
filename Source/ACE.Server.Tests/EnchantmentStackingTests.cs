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
    /// The fix covers that case only: an item or creature enchantment, the same spell, stored unstamped (a bane on an item, a buff on another player). Everything else compares as before.
    /// </summary>
    [TestClass]
    public class EnchantmentStackingTests
    {
        private const int BanePower = 400;
        private const int AcidBane = 4391;
        private const int BladeBane = 4393;
        private const long CasterAugs = 4105;

        private static PropertiesEnchantmentRegistry Stored(int spellId, int power, long? stampedAug) => new PropertiesEnchantmentRegistry
        {
            SpellId = spellId,
            PowerLevel = (uint)power,
            AugmentationLevelWhenCast = stampedAug,
        };

        private static int Compare(long augs, int spellId, bool itemOrCreatureSchool, PropertiesEnchantmentRegistry entry)
            => AddEnchantmentResult.ComparePower(BanePower, augs, spellId, itemOrCreatureSchool, entry);

        [TestMethod]
        public void UnstampedBane_RecastByAugmentedCaster_IsTheSamePower()
        {
            // the prod case: bane on armor, stored with no aug stamp, recast by a caster with 4105 augs
            Assert.AreEqual(0, Compare(CasterAugs, AcidBane, true, Stored(AcidBane, BanePower, null)));
        }

        [TestMethod]
        public void UnstampedBane_RecastByZeroAugCaster_IsTheSamePower()
        {
            Assert.AreEqual(0, Compare(0, AcidBane, true, Stored(AcidBane, BanePower, null)));
        }

        [TestMethod]
        public void UnstampedBane_OtherSpellStronger_StillOutranksTheAugmentedCast()
        {
            // a different spell keeps the old comparison: the caster's augs count, so 400 + 4105 beats a stored 500
            Assert.IsTrue(Compare(CasterAugs, AcidBane, true, Stored(BladeBane, 500, null)) > 0);
        }

        [TestMethod]
        public void UnstampedEntry_DifferentSpell_KeepsTheOldComparison()
        {
            // e.g. Impenetrability (stamped, so it carries augs) against an unstamped power-900 shadow armor entry:
            // it must keep beating it (the code comment in EnchantmentManager.BuildEntry), not rank below it
            Assert.IsTrue(Compare(CasterAugs, 4407, true, Stored(5000, 900, null)) > 0);
        }

        [TestMethod]
        public void UnstampedEntry_SameSpellOtherSchool_KeepsTheOldComparison()
        {
            // e.g. a Void DoT on a non-compressed target: unchanged, the caster's augs still make it surpass
            Assert.IsTrue(Compare(CasterAugs, 6000, false, Stored(6000, BanePower, null)) > 0);
        }

        [TestMethod]
        public void UnstampedEntry_WeakerStoredSpell_IsSurpassed()
        {
            Assert.IsTrue(Compare(CasterAugs, AcidBane, true, Stored(BladeBane, 300, null)) > 0);
        }

        [TestMethod]
        public void UnstampedCreatureBuffOnAnother_RecastByAugmentedCaster_IsTheSamePower()
        {
            // Strength Other (creature school, cast on another player): stored unstamped, the caster's augs must not break the match
            Assert.AreEqual(0, Compare(CasterAugs, 1346, true, Stored(1346, 400, null)));
        }

        [TestMethod]
        public void StampedEntry_SameAugLevel_IsTheSamePower()
        {
            // Impenetrability: stamped, so a recast at the same aug level refreshes
            Assert.AreEqual(0, Compare(CasterAugs, 4407, true, Stored(4407, BanePower, CasterAugs)));
        }

        [TestMethod]
        public void StampedEntry_HigherAugLevel_Surpasses()
        {
            // unchanged: an aug gained since the stamp still makes a new, stronger layer
            Assert.IsTrue(Compare(CasterAugs + 1, 4407, true, Stored(4407, BanePower, CasterAugs)) > 0);
        }

        [TestMethod]
        public void StampedEntry_LowerAugLevel_IsSurpassed()
        {
            Assert.IsTrue(Compare(CasterAugs - 1, 4407, true, Stored(4407, BanePower, CasterAugs)) < 0);
        }

        [TestMethod]
        public void StampedZero_ZeroAugCaster_IsTheSamePower()
        {
            Assert.AreEqual(0, Compare(0, AcidBane, true, Stored(AcidBane, BanePower, 0)));
        }

        [TestMethod]
        public void PickRefresh_TakesTheNewestLayerOfTheSameCaster()
        {
            // an old unstamped layer (L1) and a newer stamped one (L2) from the same caster, both the same power: refresh L2,
            // or the first-match removal of the stamped layer's expiry drops the fresh one
            var l1 = new PropertiesEnchantmentRegistry { CasterObjectId = 7, LayerId = 1 };
            var l2 = new PropertiesEnchantmentRegistry { CasterObjectId = 7, LayerId = 2 };
            Assert.AreSame(l2, AddEnchantmentResult.PickRefresh(new[] { l1, l2 }, 7));
            Assert.AreSame(l2, AddEnchantmentResult.PickRefresh(new[] { l2, l1 }, 7));
        }

        [TestMethod]
        public void PickRefresh_IgnoresOtherCastersAndReturnsNullWhenNone()
        {
            var other = new PropertiesEnchantmentRegistry { CasterObjectId = 9, LayerId = 5 };
            var mine = new PropertiesEnchantmentRegistry { CasterObjectId = 7, LayerId = 1 };
            Assert.AreSame(mine, AddEnchantmentResult.PickRefresh(new[] { mine, other }, 7));
            Assert.IsNull(AddEnchantmentResult.PickRefresh(new[] { other }, 7));
        }
    }
}
