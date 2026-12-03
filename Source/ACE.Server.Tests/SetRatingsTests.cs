using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Entity;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>T9+ armour set bonuses (owner 2026-11-30, percent, docs/T11_SET_RATINGS_DESIGN.md): the pure formula.</summary>
    [TestClass]
    public class SetRatingsTests
    {
        private static SetRatings.Settings Defaults() => SetRatings.Settings.Parse("0.25,0.5,0.75,1.0", "");

        private static float Pos(int r) => (100 + r) / 100f;      // Creature.GetPositiveRatingMod
        private static float Neg(int r) => 100f / (100 + r);      // Creature.GetNegativeRatingMod

        [TestMethod]
        public void FullSetPercents_MatchTheOwnerTable()
        {
            var s = Defaults();
            Assert.AreEqual(10, SetRatings.Pct(EquipmentSet.Soldiers, 5, s));
            Assert.AreEqual(10, SetRatings.Pct(EquipmentSet.Defenders, 5, s));
            Assert.AreEqual(12, SetRatings.Pct(EquipmentSet.Dexterous, 5, s));
            Assert.AreEqual(5, SetRatings.Pct(EquipmentSet.Swift, 5, s));
            Assert.AreEqual(10, SetRatings.Pct(EquipmentSet.Hearty, 5, s));
            Assert.AreEqual(20, SetRatings.Pct(EquipmentSet.Lightningproof, 5, s));
            Assert.AreEqual(0, SetRatings.Pct(EquipmentSet.Tinkers, 5, s));
            Assert.AreEqual(0, SetRatings.Pct(EquipmentSet.Crafters, 5, s));
        }

        [TestMethod]
        public void PieceCounts_GiveAQuarterPerPieceFromTwo()
        {
            var s = Defaults();
            Assert.AreEqual(0, SetRatings.Pct(EquipmentSet.Defenders, 1, s));
            Assert.AreEqual(2.5, SetRatings.Pct(EquipmentSet.Defenders, 2, s), 1e-9);
            Assert.AreEqual(5, SetRatings.Pct(EquipmentSet.Defenders, 3, s), 1e-9);
            Assert.AreEqual(7.5, SetRatings.Pct(EquipmentSet.Defenders, 4, s), 1e-9);
            Assert.AreEqual(10, SetRatings.Pct(EquipmentSet.Defenders, 9, s), 1e-9);
            Assert.AreEqual(5, SetRatings.MaxCountedPieces(s.CountFactors));
        }

        [TestMethod]
        public void PositiveLines_GiveThePercentWhateverTheRatingAlreadyIs()
        {
            foreach (var r in new[] { 0, 36, 134, 864, 1414 })   // T9 .. T13+ median damage ratings (2026-11-30 pull)
            {
                var x = SetRatings.ToRating(SetLine.DamageMelee, 10, r);
                Assert.AreEqual(1.10, Pos(r + x) / Pos(r), 0.006, $"R={r}");
            }
        }

        [TestMethod]
        public void NegativeLines_TakeThePercentOffWhateverTheRatingAlreadyIs()
        {
            foreach (var r in new[] { 0, 50, 400, 1228 })
            {
                var x = SetRatings.ToRating(SetLine.DamageResist, 10, r);
                Assert.AreEqual(0.90, Neg(r + x) / Neg(r), 0.005, $"R={r}");
            }
            // proof (20%) stacks multiplicatively on top of Defender's (10%): 0.9 x 0.8
            var dr = 400;
            var withDef = dr + SetRatings.ToRating(SetLine.DamageResist, 10, dr);
            var withProof = withDef + SetRatings.ToRating(SetLine.ElementResist, 20, withDef);
            Assert.AreEqual(0.72, Neg(withProof) / Neg(dr), 0.005);
        }

        [TestMethod]
        public void CritChance_IsPoints_AndReductionsAreHeldUnder90()
        {
            Assert.AreEqual(3, SetRatings.ToRating(SetLine.Crit, 3, 500));
            // Dexterous (owner 2026-12-02) is no rating: it multiplies the final crit, after crit compression
            Assert.AreEqual(SetLineKind.FinalCrit, SetRatings.KindOf(SetLine.CritDamage));
            Assert.AreEqual(0, SetRatings.ToRating(SetLine.CritDamage, 12, 400));
            Assert.AreEqual(900, SetRatings.ToRating(SetLine.DamageResist, 99, 0));   // held at 90% less
            Assert.AreEqual(0, SetRatings.ToRating(SetLine.DamageResist, 0, 300));
            // deeply negative rating: the retail curve clamps at -99, so the bonus starts from the clamp and never makes damage worse
            var deep = SetRatings.ToRating(SetLine.DamageResist, 10, -500);
            Assert.IsTrue(deep >= 0 && -500 + deep >= -99, $"deep={deep}");
        }

        [TestMethod]
        public void PieceTier_ReadsT9AndT10FromWhatLootStamps()
        {
            Assert.AreEqual(14, SetRatings.PieceTier(14, 0, 0, 0));
            Assert.AreEqual(10, SetRatings.PieceTier(0, 750, 0, 0));
            Assert.AreEqual(10, SetRatings.PieceTier(0, 0, 725, 0));
            Assert.AreEqual(10, SetRatings.PieceTier(0, 0, 0, 7));
            Assert.AreEqual(9, SetRatings.PieceTier(0, 550, 0, 3));
            Assert.AreEqual(9, SetRatings.PieceTier(0, 500, 0, 0));
            Assert.AreEqual(9, SetRatings.PieceTier(0, 0, 0, 3));
            Assert.AreEqual(0, SetRatings.PieceTier(0, 180, 0, 2));   // T8
            Assert.AreEqual(0, SetRatings.PieceTier(0, 150, 0, 0));   // T7
            Assert.AreEqual(0, SetRatings.PieceTier(0, 0, 0, 0));
        }

        [TestMethod]
        public void Totals_GroupBySet_IgnoreBelowT9_AndSplitElements()
        {
            var worn = new List<(EquipmentSet, int)>
            {
                (EquipmentSet.Defenders, 9), (EquipmentSet.Defenders, 14), (EquipmentSet.Defenders, 10),
                (EquipmentSet.Defenders, 0),                                       // below T9: ignored
                (EquipmentSet.Coldproof, 11), (EquipmentSet.Coldproof, 9),
                (EquipmentSet.Soldiers, 12),                                       // one piece: group, no bonus
                (EquipmentSet.Tinkers, 12), (EquipmentSet.Tinkers, 12),            // no line: ignored
            };
            var t = SetRatings.Totals.Build(worn, Defaults());
            Assert.AreEqual(5, t.Get(SetLine.DamageResist), 1e-9);
            Assert.AreEqual(5, t.GetElement(DamageType.Cold), 1e-9);               // 2 pc of 20%
            Assert.AreEqual(0, t.GetElement(DamageType.Fire));
            Assert.AreEqual(5, t.GetElement(DamageType.Cold | DamageType.Slash), 1e-9);
            Assert.AreEqual(0, t.Get(SetLine.DamageMelee));
            Assert.AreEqual(3, t.Groups.Count);
            Assert.AreEqual(3, t.Groups.Single(g => g.Set == EquipmentSet.Defenders).Pieces);
        }

        [TestMethod]
        public void ParseOverrides_AcceptsNameVariantsAndPercentSigns_AndSkipsJunk()
        {
            var m = SetRatings.ParseOverrides("Soldier's=12, defenders=8%,  swift=4 ,Bogus=3, Hearty=x, Tinkers=2");
            Assert.AreEqual(12, m[EquipmentSet.Soldiers]);
            Assert.AreEqual(8, m[EquipmentSet.Defenders]);
            Assert.AreEqual(4, m[EquipmentSet.Swift]);
            Assert.IsFalse(m.ContainsKey(EquipmentSet.Hearty));
            Assert.IsFalse(m.ContainsKey(EquipmentSet.Tinkers));
            Assert.AreEqual(3, m.Count);
            var s = SetRatings.Settings.Parse("0.25,0.5,0.75,1.0", "Hearty=8");
            Assert.AreEqual(8, SetRatings.Pct(EquipmentSet.Hearty, 5, s));
        }

        [TestMethod]
        public void ParseFactors_EmptyMeansNoSetCounts()
        {
            var s = SetRatings.Settings.Parse("", "");
            Assert.AreEqual(0, SetRatings.Pct(EquipmentSet.Defenders, 5, s));
            CollectionAssert.AreEqual(new[] { 0.5, 1.0 }, SetRatings.ParseFactors("0.5; 1.0, -2, nope").ToArray());
        }

        [TestMethod]
        public void Describe_IsPlainAscii()
        {
            foreach (var set in SetRatings.Lines.Keys)
            {
                var text = SetRatings.Describe(set, 7.5) + SetRatings.DisplayName(set);
                Assert.IsTrue(text.All(c => c < 128), $"{set}: {text}");
            }
            Assert.AreEqual("20% less lightning damage taken", SetRatings.Describe(EquipmentSet.Lightningproof, 20));
            Assert.AreEqual("+2.5% damage with melee attacks", SetRatings.Describe(EquipmentSet.Soldiers, 2.5));
        }

        // Creature.GetPositiveRatingMod including its negative branch
        private static double PosFull(int r) => r >= 0 ? (100 + r) / 100.0 : 100.0 / (100 - r);

        [TestMethod]
        public void DamageSet_GivesTheFullPercent_EvenOnANegativeDamageRating()
        {
            // CodeRabbit PR 648: a debuffed (negative) Damage Rating used to get less than the stated percent
            foreach (var r in new[] { -40, -20, -5, 0, 30, 200 })
            {
                var extra = SetRatings.ToRating(SetLine.DamageMelee, 10, r);
                Assert.AreEqual(1.10, PosFull(r + extra) / PosFull(r), 0.01, $"base rating {r}");
            }
        }

        [TestMethod]
        public void FullSetPct_UsesTheLastCountFactor()
        {
            // CodeRabbit PR 648: the appraisal "Full set" line must match what a full set gives when the factors are tuned
            var s = SetRatings.Settings.Parse("0.25,0.5,0.75,0.9", "");
            var max = SetRatings.MaxCountedPieces(s.CountFactors);
            Assert.AreEqual(9.0, SetRatings.Pct(EquipmentSet.Soldiers, max, s), 1e-9);
        }

        [TestMethod]
        public void NegativeResist_UsesTheConsumersCurve()
        {
            // CodeRabbit PR 648: allow_negative_rating_curve off reads R < 0 as (100 - R) / 100; -50 DRR + 10% must give 1.50 -> 1.35
            static double Rev(int r) => r >= 0 ? 100.0 / (100 + r) : (100.0 - r) / 100.0;
            foreach (var r in new[] { -80, -50, -10, 0, 40 })
            {
                var x = SetRatings.ToRating(SetLine.DamageResist, 10, r, retailNegativeCurve: false);
                Assert.AreEqual(0.90, Rev(r + x) / Rev(r), 0.01, $"R={r}");
            }
            Assert.AreEqual(15, SetRatings.ToRating(SetLine.DamageResist, 10, -50, retailNegativeCurve: false));
            // retail curve (on): 100 / (100 + R) everywhere above -100
            foreach (var r in new[] { -50, -10 })
            {
                var x = SetRatings.ToRating(SetLine.DamageResist, 10, r);
                Assert.AreEqual(0.90, Neg(r + x) / Neg(r), 0.02, $"R={r}");
            }
        }

        [TestMethod]
        public void Describe_ShowsTheCappedReduction()
        {
            // CodeRabbit PR 648: ToRating holds reductions at 90%, so the ID panel must not promise more
            Assert.AreEqual("90% less damage taken", SetRatings.Describe(EquipmentSet.Defenders, 95));
            Assert.AreEqual("85% less damage taken", SetRatings.Describe(EquipmentSet.Defenders, 85));
            Assert.AreEqual("+95% damage with melee attacks", SetRatings.Describe(EquipmentSet.Soldiers, 95));
        }

        [TestMethod]
        public void RetailCurve_StartsFromTheClampAtMinus99()
        {
            // CodeRabbit PR 648: GetNegativeRatingMod(allowBug) clamps at -99; -150 DRR + 50% must land on -98 (mod 100 -> 50)
            Assert.AreEqual(52, SetRatings.ToRating(SetLine.DamageResist, 50, -150));
            Assert.AreEqual(1, SetRatings.ToRating(SetLine.DamageResist, 50, -99));
            foreach (var r in new[] { -60, 0, 400 })
            {
                var basis = 100.0 + r;
                Assert.AreEqual((int)System.Math.Round(basis * 0.1 / 0.9, System.MidpointRounding.AwayFromZero),
                    SetRatings.ToRating(SetLine.DamageResist, 10, r), $"R={r}");
            }
        }
    }
}
