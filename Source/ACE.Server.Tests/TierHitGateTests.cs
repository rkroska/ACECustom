using System.Collections.Generic;
using System.Linq;

using ACE.Server.Managers.WeaponScaling;
using ACE.Server.Managers.ZoneControl;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// The "which tier is this player" helper built from the T11+ hit gate's own comparison
    /// (TierHitGate.MeetsTier / HighestTier). Pure counters and tier rows only - no DB, no player.
    /// The default ladder (one stat since the 2026-11-22 Triune retire): Creature 4,000 +500/tier (6,000 at T15, 11,000 at
    /// T25); Item and Life 2,000 +500/tier (4,000 at T15, 4,500 at T16, 9,000 at T25). Creature, Item and Life only (owner
    /// 2026-11-29: the attack skills are never asked); the reward tier also asks each tier's Enlightenment.
    /// </summary>
    [TestClass]
    public class TierHitGateTests
    {
        private static List<WeaponScalingTier> Rows() => WeaponScalingManager.BuildDefaults().Tiers;

        /// <summary>A player exactly at tier t's gates (Item and Life on the same +500 ladder).</summary>
        private static int At(int t, int creatureDelta = 0, int itemDelta = 0, int lifeDelta = 0, List<WeaponScalingTier> rows = null, int? enlightenment = null)
            => TierHitGate.HighestTier(
                WeaponScalingManager.DefaultMinWieldCreature(t) + creatureDelta,
                2000 + 500 * (t - 11) + itemDelta,
                WeaponScalingManager.DefaultMinWieldLife(t) + lifeDelta,
                rows ?? Rows(),
                enlightenment);

        [TestMethod]
        public void HighestTier_BelowT11_IsZero()
        {
            Assert.AreEqual(0, TierHitGate.HighestTier(3999, 2000, 0, Rows()), "one Creature aug short of T11");
            Assert.AreEqual(0, TierHitGate.HighestTier(4000, 1999, 2000, Rows()), "one Item aug short of T11");
            Assert.AreEqual(0, TierHitGate.HighestTier(4000, 2000, 1999, Rows()), "one Life aug short of T11");
            Assert.AreEqual(0, TierHitGate.HighestTier(0, 0, 0, Rows()));
        }

        [TestMethod]
        public void HighestTier_ExactBoundaries_T11ThroughT15_CreatureItemLifeOnly()
        {
            Assert.AreEqual(11, TierHitGate.HighestTier(4000, 2000, 2000, Rows()), "no attack skill asked (2026-11-29)");
            Assert.AreEqual(11, TierHitGate.HighestTier(4500, 2499, 2500, Rows()), "Item one short of T12");
            Assert.AreEqual(11, TierHitGate.HighestTier(4499, 2500, 2500, Rows()), "Creature one short of T12");
            Assert.AreEqual(11, TierHitGate.HighestTier(4500, 2500, 2499, Rows()), "Life one short of T12");
            Assert.AreEqual(12, TierHitGate.HighestTier(4500, 2500, 2500, Rows()));
            Assert.AreEqual(13, TierHitGate.HighestTier(5000, 3000, 3000, Rows()));
            Assert.AreEqual(14, TierHitGate.HighestTier(5500, 3500, 3500, Rows()));
            Assert.AreEqual(14, TierHitGate.HighestTier(6000, 4000, 3999, Rows()), "Life one short of T15");
            Assert.AreEqual(15, TierHitGate.HighestTier(6000, 4000, 4000, Rows()), "a T15 player whose skills are 0 is still T15");
            for (var t = 11; t <= 15; t++)
                Assert.AreEqual(t - 1 < 11 ? 0 : t - 1, At(t, lifeDelta: -1), $"Life one short of T{t}");
        }

        /// <summary>
        /// Held gems count for pay (owner 2026-12-05): TierHitGate.PayTier is this, with each of Creature, Item and Life raised by
        /// how far the player's own gems reach (AugGems.HeldCounts). A T15 player holding the gems that finish T15 is paid as T16,
        /// while the hit gate (used augs) still keeps them out of T16 until the gems are used.
        /// </summary>
        [TestMethod]
        public void Gems_That_Finish_A_Tier_Pay_As_The_Next_Tier_But_Never_Stand_In_For_Enlightenment()
        {
            var cfg = TriuneEarning.Defaults();
            long WithGems(int kind, long count, long gems, int tier = 15)
                => AugGems.Reach(count, new[] { (AugGems.Ceiling(cfg, tier, AugGems.Kinds[kind]), gems) });

            // 200 short in each of Creature / Item / Life, carrying the 200 T15 gems of each that finish T15
            Assert.AreEqual(15, TierHitGate.HighestTier(6300, 4300, 4300, Rows(), 325), "used augs alone: T15");
            Assert.AreEqual(15, TierHitGate.HighestTier(6300, 4300, 4300, Rows()), "the hit gate reads used augs: T16 is still shut");
            Assert.AreEqual(16, TierHitGate.HighestTier(WithGems(0, 6300, 200), WithGems(1, 4300, 200), WithGems(2, 4300, 200), Rows(), 325), "paid as T16");
            Assert.AreEqual(15, TierHitGate.HighestTier(WithGems(0, 6300, 199), WithGems(1, 4300, 200), WithGems(2, 4300, 200), Rows(), 325), "one Creature gem short: still T15");
            Assert.AreEqual(15, TierHitGate.HighestTier(WithGems(0, 6300, 200), WithGems(1, 4300, 200), WithGems(2, 4300, 200), Rows(), 324), "T16 also asks Enlightenment 325: gems never stand in for it");
            Assert.AreEqual(16, TierHitGate.HighestTier(WithGems(0, 6300, 9000), WithGems(1, 4300, 9000), WithGems(2, 4300, 9000), Rows(), 325), "T15 gems stop at T15's end: never T17");
            Assert.AreEqual(14, TierHitGate.HighestTier(WithGems(0, 5600, 400, 14), WithGems(1, 3600, 400, 14), WithGems(2, 3600, 399, 14), Rows(), 325), "T14: one Life gem short of T15");
        }

        [TestMethod]
        public void SchoolLadder_MatchesItemAndLife_AtEveryTier()
        {
            foreach (var r in Rows())
            {
                Assert.AreEqual(r.MinWieldAugs, r.MinWieldSkillCharm, $"T{r.Tier} school = Item");
                Assert.AreEqual(r.MinWieldLife, r.MinWieldSkillCharm, $"T{r.Tier} school = Life");
            }
            Assert.AreEqual(2000, WeaponScalingManager.DefaultMinWieldSchool(11));
            Assert.AreEqual(4000, WeaponScalingManager.DefaultMinWieldSchool(15));
            Assert.AreEqual(4500, WeaponScalingManager.DefaultMinWieldSchool(16));
            Assert.AreEqual(9000, WeaponScalingManager.DefaultMinWieldSchool(25));
            Assert.AreEqual(0, WeaponScalingManager.DefaultMinWieldSchool(10));
        }

        [TestMethod]
        public void Normalize_SeedsTheSchoolOnT11ToT15Rows_StoredBeforeTheUniformGate()
        {
            // a store saved while only T16+ asked a school: T11-T15 rows hold 0
            var cfg = WeaponScalingManager.BuildDefaults();
            foreach (var r in cfg.Tiers.Where(r => r.Tier < 16))
                r.MinWieldSkillCharm = 0;
            WeaponScalingManager.Normalize(cfg);
            Assert.AreEqual(2000, cfg.Tiers.Single(r => r.Tier == 11).MinWieldSkillCharm);
            Assert.AreEqual(4000, cfg.Tiers.Single(r => r.Tier == 15).MinWieldSkillCharm);
            Assert.AreEqual(4500, cfg.Tiers.Single(r => r.Tier == 16).MinWieldSkillCharm, "a folded T16 row is left as it is");

            // an UNFOLDED store (the old build's): T16's empty charm number folds to the default once, never seeded twice
            var old = WeaponScalingManager.BuildDefaults();
            old.TriuneFolded = false;
            var t16 = old.Tiers.Single(r => r.Tier == 16);
            (t16.MinWieldCreature, t16.MinWieldAugs, t16.MinWieldLife, t16.MinWieldTriune, t16.MinWieldSkillCharm) = (6000, 4000, 4000, 500, 0);
            foreach (var r in old.Tiers.Where(r => r.Tier < 16))
                r.MinWieldSkillCharm = 0;
            WeaponScalingManager.Normalize(old);
            Assert.AreEqual(4500, t16.MinWieldSkillCharm, "T16 with no charm number = the default, once");
            Assert.AreEqual(3500, old.Tiers.Single(r => r.Tier == 14).MinWieldSkillCharm);
        }

        [TestMethod]
        public void HighestTier_FromT16_CreatureItemLifeCount()
        {
            Assert.AreEqual(16, At(16));
            Assert.AreEqual(15, At(16, creatureDelta: -1), "Creature one short of T16");
            Assert.AreEqual(15, At(16, itemDelta: -1), "Item one short of T16");
            Assert.AreEqual(15, At(16, lifeDelta: -1), "Life one short of T16");
            Assert.AreEqual(20, At(20));
            Assert.AreEqual(24, At(25, lifeDelta: -1));
            Assert.AreEqual(25, At(25));
            Assert.AreEqual(25, TierHitGate.HighestTier(long.MaxValue, long.MaxValue, long.MaxValue, Rows()), "never past the top row");
        }

        [TestMethod]
        public void HighestTier_IsAContiguousClimb()
        {
            // T12's Item requirement is missed, so T13+ are never reached even with the Creature count for T15.
            Assert.AreEqual(11, TierHitGate.HighestTier(6000, 2000, 4000, Rows()));

            // a hole in the table stops the climb at the tier below it
            var gap = Rows().Where(r => r.Tier != 13).ToList();
            Assert.AreEqual(12, At(25, rows: gap));
        }

        [TestMethod]
        public void HighestTier_IgnoresRowsBelowT11_AndRowOrder()
        {
            // the stored table carries a T10 row; it must neither count as a tier nor block the climb
            var rows = Rows();
            rows.Add(new WeaponScalingTier { Tier = 10, Cap = 2000, MinWieldCreature = 999999 });
            rows.Reverse();
            Assert.AreEqual(12, TierHitGate.HighestTier(4500, 2500, 2500, rows));
        }

        [TestMethod]
        public void HighestTier_IgnoresRowsPastTheTopOfTheLadder()
        {
            // "/weaponscale tier add 26" is accepted; nobody becomes tier 26
            var rows = Rows();
            rows.Add(new WeaponScalingTier { Tier = 26, Cap = 10000, MinWieldCreature = 11500, MinWieldAugs = 9500, MinWieldLife = 9500, MinWieldSkillCharm = 9500 });
            Assert.AreEqual(25, TierHitGate.HighestTier(99999, 99999, 99999, rows));
        }

        [TestMethod]
        public void HighestTier_NullOrEmptyTable_IsZero()
        {
            Assert.AreEqual(0, TierHitGate.HighestTier(6000, 4000, 4000, null));
            Assert.AreEqual(0, TierHitGate.HighestTier(6000, 4000, 4000, new List<WeaponScalingTier>()));
        }

        [TestMethod]
        public void MeetsTier_SkipsRequirementsOfZero_AndRejectsNull()
        {
            var t11 = Rows().Single(r => r.Tier == 11);
            Assert.AreEqual(0, t11.MinWieldTriune, "no row asks for Triune any more");
            Assert.IsTrue(TierHitGate.MeetsTier(4000, 2000, 2000, t11));
            Assert.IsFalse(TierHitGate.MeetsTier(3999, 2000, 2000, t11));
            Assert.IsFalse(TierHitGate.MeetsTier(4000, 2000, 1999, t11), "a Life shortfall alone blocks T11 (parity, 2026-11-22)");
            Assert.IsFalse(TierHitGate.MeetsTier(4000, 2000, 2000, null));

            var t16 = Rows().Single(r => r.Tier == 16);
            Assert.AreEqual(0, t16.MinWieldTriune);
            Assert.IsTrue(TierHitGate.MeetsTier(6500, 4500, 4500, t16));
            Assert.IsFalse(TierHitGate.MeetsTier(6500, 4500, 4499, t16), "a Life shortfall alone blocks T16");

            // a row that asks for nothing is met by anyone
            Assert.IsTrue(TierHitGate.MeetsTier(0, 0, 0, new WeaponScalingTier { Tier = 11 }));
        }

        [TestMethod]
        public void Normalize_SeedsAnUnfoldedStoreOnTheOldLadders_BeforeTheFold()
        {
            // review 2026-11-22: an old-build store saved before MinWieldLife / MinWieldCreature existed holds 0 there. The
            // seed must be the OLD clamped ladder (6,000 / 4,000), so the fold adds the row's Triune only once.
            var old = WeaponScalingManager.BuildDefaults();
            old.TriuneFolded = false;
            var t16 = old.Tiers.Single(r => r.Tier == 16);
            var t25 = old.Tiers.Single(r => r.Tier == 25);
            (t16.MinWieldCreature, t16.MinWieldAugs, t16.MinWieldLife, t16.MinWieldTriune, t16.MinWieldSkillCharm) = (0, 4000, 0, 500, 500);
            (t25.MinWieldCreature, t25.MinWieldAugs, t25.MinWieldLife, t25.MinWieldTriune, t25.MinWieldSkillCharm) = (0, 4000, 0, 5000, 5000);
            WeaponScalingManager.Normalize(old);
            Assert.AreEqual((6500, 4500, 4500, 0, 4500), (t16.MinWieldCreature, t16.MinWieldAugs, t16.MinWieldLife, t16.MinWieldTriune, t16.MinWieldSkillCharm));
            Assert.AreEqual((11000, 9000, 9000, 0, 9000), (t25.MinWieldCreature, t25.MinWieldAugs, t25.MinWieldLife, t25.MinWieldTriune, t25.MinWieldSkillCharm));
        }

        [TestMethod]
        public void Normalize_OfTheRealOldStore_GivesTheUniformLadder()
        {
            // review 2026-11-22: the shape of the 11-09 live copy - no Creature / Life at all, Item 2000-4000 then 4000, T16+
            // Triune = school = 500 * (N - 15), T11-T15 school 0
            var old = WeaponScalingManager.BuildDefaults();
            old.TriuneFolded = false;
            foreach (var r in old.Tiers.Where(r => r.Tier >= 11))
            {
                r.MinWieldCreature = 0;
                r.MinWieldLife = 0;
                r.MinWieldAugs = r.Tier <= 15 ? 2000 + 500 * (r.Tier - 11) : 4000;
                r.MinWieldTriune = r.MinWieldSkillCharm = r.Tier <= 15 ? 0 : 500 * (r.Tier - 15);
            }
            WeaponScalingManager.Normalize(old);
            foreach (var r in old.Tiers.Where(r => r.Tier >= 11))
            {
                var step = 500 * (r.Tier - 11);
                Assert.AreEqual((4000 + step, 2000 + step, 2000 + step, 0, 2000 + step),
                    (r.MinWieldCreature, r.MinWieldAugs, r.MinWieldLife, r.MinWieldTriune, r.MinWieldSkillCharm), $"T{r.Tier}");
            }
        }

        [TestMethod]
        public void Normalize_SeedsAnUnfoldedRow_FromBeforeTheCharmGates_ThenFoldsIt()
        {
            // CodeRabbit 2026-11-22: a T16+ row saved before the 08-15 charm gates holds 0 Triune AND 0 charm - the old build
            // seeded both at load, so the fold must see them too (6,500 / 4,500 / 4,500 at T16, not 6,000 / 4,000 / 4,000)
            var old = WeaponScalingManager.BuildDefaults();
            old.TriuneFolded = false;
            var t16 = old.Tiers.Single(r => r.Tier == 16);
            (t16.MinWieldCreature, t16.MinWieldAugs, t16.MinWieldLife, t16.MinWieldTriune, t16.MinWieldSkillCharm) = (6000, 5000, 4000, 0, 0);
            WeaponScalingManager.Normalize(old);
            Assert.AreEqual((6500, 4500, 4500, 0, 4500), (t16.MinWieldCreature, t16.MinWieldAugs, t16.MinWieldLife, t16.MinWieldTriune, t16.MinWieldSkillCharm));

            // a folded store is never re-seeded (its rows hold 0 Triune on purpose)
            var folded = WeaponScalingManager.BuildDefaults();
            var f16 = folded.Tiers.Single(r => r.Tier == 16);
            var before = (f16.MinWieldCreature, f16.MinWieldAugs, f16.MinWieldLife, f16.MinWieldTriune, f16.MinWieldSkillCharm);
            WeaponScalingManager.Normalize(folded);
            Assert.AreEqual(before, (f16.MinWieldCreature, f16.MinWieldAugs, f16.MinWieldLife, f16.MinWieldTriune, f16.MinWieldSkillCharm));
        }

        [TestMethod]
        public void FoldTriune_MovesTheTriuneStepOntoAllThree()
        {
            // an old-style T16 row: Creature / Item / Life at the caps, 500 Triune, 500 charm
            var old = new WeaponScalingTier { Tier = 16, MinWieldCreature = 6000, MinWieldAugs = 4000, MinWieldLife = 4000, MinWieldTriune = 500, MinWieldSkillCharm = 500 };
            var t15 = new WeaponScalingTier { Tier = 15, MinWieldCreature = 6000, MinWieldAugs = 4000, MinWieldLife = 4000 };
            var noSchool = new WeaponScalingTier { Tier = 20, MinWieldCreature = 6000, MinWieldAugs = 4000, MinWieldLife = 4000, MinWieldTriune = 2500 };
            WeaponScalingManager.FoldTriune(new[] { old, t15, noSchool });

            Assert.AreEqual((6500, 4500, 4500, 0, 4500), (old.MinWieldCreature, old.MinWieldAugs, old.MinWieldLife, old.MinWieldTriune, old.MinWieldSkillCharm));
            Assert.AreEqual((6000, 4000, 4000, 0, 0), (t15.MinWieldCreature, t15.MinWieldAugs, t15.MinWieldLife, t15.MinWieldTriune, t15.MinWieldSkillCharm), "below T16 untouched");
            Assert.AreEqual(WeaponScalingManager.DefaultMinWieldSchool(20), noSchool.MinWieldSkillCharm, "no school number = the default");
            Assert.AreEqual((8500, 6500, 6500), (noSchool.MinWieldCreature, noSchool.MinWieldAugs, noSchool.MinWieldLife));
            Assert.AreEqual((500, 0, 2500), (old.FoldedTriune, t15.FoldedTriune, noSchool.FoldedTriune), "the fold keeps what it added (the tuning basis counts it once)");
        }


        [TestMethod]
        public void MinEnlightenment_IsTheEnvoysNumbers()
        {
            Assert.AreEqual(0, TierHitGate.MinEnlightenment(11));
            Assert.AreEqual(0, TierHitGate.MinEnlightenment(12));
            Assert.AreEqual(200, TierHitGate.MinEnlightenment(13));
            Assert.AreEqual(250, TierHitGate.MinEnlightenment(14));
            Assert.AreEqual(300, TierHitGate.MinEnlightenment(15));
            Assert.AreEqual(325, TierHitGate.MinEnlightenment(16));
            Assert.AreEqual(325, TierHitGate.MinEnlightenment(25), "T17+ ask nothing new");
        }

        [TestMethod]
        public void RewardTier_AlsoAsksEachTiersEnlightenment()
        {
            // the hit tier (no Enlightenment asked) and the reward tier (owner 2026-11-29: C/I/L + that tier's Enlightenment)
            Assert.AreEqual(15, At(15));
            Assert.AreEqual(15, At(15, enlightenment: 300));
            Assert.AreEqual(14, At(15, enlightenment: 299), "T15 C/I/L, Enlightenment short of T15");
            Assert.AreEqual(13, At(15, enlightenment: 249), "short of T14 too");
            Assert.AreEqual(12, At(15, enlightenment: 0), "T11-T12 ask none");
            Assert.AreEqual(16, At(16, enlightenment: 325));
            Assert.AreEqual(15, At(16, enlightenment: 324));
            Assert.AreEqual(25, At(25, enlightenment: 325), "T17+ ask no more than T16");
            Assert.AreEqual(14, At(14, enlightenment: 9999), "Enlightenment never lifts the tier past C/I/L");
        }
    }
}
