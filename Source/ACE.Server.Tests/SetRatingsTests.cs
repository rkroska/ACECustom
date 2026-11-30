using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Entity;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>T11+ armour set ratings (owner 2026-11-30, docs/T11_SET_RATINGS_DESIGN.md): the pure formula.</summary>
    [TestClass]
    public class SetRatingsTests
    {
        private static SetRatings.Settings Defaults()
            => SetRatings.Settings.Parse(2.0, 2.0, "0.25,0.5,0.75,1.0", "Dexterous=1.0,Swift=1.0");

        [TestMethod]
        public void TierScale_RunsFromOneAtT11ToTwoAtT25_AndClamps()
        {
            Assert.AreEqual(1.0, SetRatings.TierScale(11), 1e-9);
            Assert.AreEqual(2.0, SetRatings.TierScale(25), 1e-9);
            Assert.AreEqual(1.5, SetRatings.TierScale(18), 1e-9);
            Assert.AreEqual(1.0, SetRatings.TierScale(5), 1e-9);
            Assert.AreEqual(2.0, SetRatings.TierScale(40), 1e-9);
        }

        [TestMethod]
        public void CountFactor_UnderTwoIsZero_AboveListUsesLast()
        {
            var f = new[] { 0.25, 0.5, 0.75, 1.0 };
            Assert.AreEqual(0.0, SetRatings.CountFactor(1, f));
            Assert.AreEqual(0.25, SetRatings.CountFactor(2, f));
            Assert.AreEqual(1.0, SetRatings.CountFactor(5, f));
            Assert.AreEqual(1.0, SetRatings.CountFactor(9, f));
            Assert.AreEqual(5, SetRatings.MaxCountedPieces(f));
        }

        [TestMethod]
        public void Defenders_FullSet_MatchesTheDesignTable()
        {
            var s = Defaults();
            Assert.AreEqual(138, SetRatings.Bonus(EquipmentSet.Defenders, 5, 11, s));
            Assert.AreEqual(276, SetRatings.Bonus(EquipmentSet.Defenders, 5, 25, s));
            Assert.AreEqual(168, SetRatings.Bonus(EquipmentSet.Defenders, 5, 14, s));
            Assert.AreEqual(84, SetRatings.Bonus(EquipmentSet.Defenders, 3, 14, s));
            Assert.AreEqual(35, SetRatings.Bonus(EquipmentSet.Defenders, 2, 11, s));   // 34.5 rounds away from zero
        }

        [TestMethod]
        public void ProofSets_GiveDouble_DexterousAndSwift_GiveHalf()
        {
            var s = Defaults();
            Assert.AreEqual(276, SetRatings.Bonus(EquipmentSet.Lightningproof, 5, 11, s));
            Assert.AreEqual(69, SetRatings.Bonus(EquipmentSet.Dexterous, 5, 11, s));
            Assert.AreEqual(3, SetRatings.Bonus(EquipmentSet.Swift, 5, 11, s));
            Assert.AreEqual(6, SetRatings.Bonus(EquipmentSet.Swift, 5, 25, s));
            Assert.AreEqual(6, SetRatings.Bonus(EquipmentSet.Hearty, 5, 11, s));
        }

        [TestMethod]
        public void BelowT11_AndSetsWithNoLine_GiveNothing()
        {
            var s = Defaults();
            Assert.AreEqual(0, SetRatings.Bonus(EquipmentSet.Defenders, 5, 10, s));
            Assert.AreEqual(0, SetRatings.Bonus(EquipmentSet.Tinkers, 5, 20, s));
            Assert.AreEqual(0, SetRatings.Bonus(EquipmentSet.Crafters, 5, 20, s));
            Assert.AreEqual(0, SetRatings.Bonus(EquipmentSet.Defenders, 1, 20, s));
        }

        [TestMethod]
        public void SetTier_IsLowestOfTheHighestCountedPieces()
        {
            Assert.AreEqual(12, SetRatings.SetTier(new[] { 15, 12, 14 }, 5));
            // six pieces worn, five count: the T11 straggler is dropped
            Assert.AreEqual(14, SetRatings.SetTier(new[] { 15, 15, 14, 16, 14, 11 }, 5));
        }

        [TestMethod]
        public void Totals_GroupBySet_IgnorePreT11Pieces_AndSplitElements()
        {
            var worn = new List<(EquipmentSet, int)>
            {
                (EquipmentSet.Defenders, 14), (EquipmentSet.Defenders, 14), (EquipmentSet.Defenders, 14),
                (EquipmentSet.Defenders, 9),                                       // pre-T11: ignored
                (EquipmentSet.Coldproof, 11), (EquipmentSet.Coldproof, 11),
                (EquipmentSet.Soldiers, 12),                                       // one piece: group, no bonus
            };
            var t = SetRatings.Totals.Build(worn, Defaults());
            Assert.AreEqual(84, t.Get(SetLine.DamageResist));
            Assert.AreEqual(69, t.GetElement(DamageType.Cold));                   // 2 pc: 69 x 1 x 2 x 0.25 x 2
            Assert.AreEqual(0, t.GetElement(DamageType.Fire));
            Assert.AreEqual(69, t.GetElement(DamageType.Cold | DamageType.Slash)); // mixed damage still matches
            Assert.AreEqual(0, t.Get(SetLine.DamageMelee));
            Assert.AreEqual(3, t.Groups.Count);
            Assert.AreEqual(3, t.Groups.Single(g => g.Set == EquipmentSet.Defenders).Pieces);
        }

        [TestMethod]
        public void ParseOverrides_AcceptsNameVariants_AndSkipsJunk()
        {
            var m = SetRatings.ParseOverrides("Soldier's=1.5, defenders=0.5,  swift=1 ,Bogus=3, Hearty=x, Tinkers=2");
            Assert.AreEqual(1.5, m[EquipmentSet.Soldiers]);
            Assert.AreEqual(0.5, m[EquipmentSet.Defenders]);
            Assert.AreEqual(1.0, m[EquipmentSet.Swift]);
            Assert.IsFalse(m.ContainsKey(EquipmentSet.Hearty));
            Assert.IsFalse(m.ContainsKey(EquipmentSet.Tinkers));   // no line: not a set we size
            Assert.AreEqual(3, m.Count);
        }

        [TestMethod]
        public void ParseFactors_EmptyMeansNoSetCounts()
        {
            var s = SetRatings.Settings.Parse(2.0, 2.0, "", "");
            Assert.AreEqual(0, SetRatings.Bonus(EquipmentSet.Defenders, 5, 20, s));
            CollectionAssert.AreEqual(new[] { 0.5, 1.0 }, SetRatings.ParseFactors("0.5; 1.0, -2, nope").ToArray());
        }

        [TestMethod]
        public void Describe_IsPlainAscii()
        {
            foreach (var set in SetRatings.Lines.Keys)
            {
                var text = SetRatings.Describe(set, 123) + SetRatings.DisplayName(set);
                Assert.IsTrue(text.All(c => c < 128), $"{set}: {text}");
            }
        }
    }
}
