using System;
using System.Globalization;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.WorldObjects;

namespace ACE.Server.Tests
{
    /// <summary>
    /// T11+ weapon card ranges (owner 2026-12-11): each graded card's Property Details line ends with the range the card rolls at
    /// the weapon's tier. The range is grade 0 to grade 1000 on the band the grade resolves against, with a Bandit Hilt's share on
    /// Biting Strike and Crushing Blow; the text prints each end in the line's own number format and a shared unit once. Bands
    /// come from the built-in ladder (statsFetched with null stats), so no zone store or database is needed.
    /// </summary>
    [TestClass]
    public class WeaponCardRangeTests
    {
        private const double Eps = 1e-9;

        /// <summary>Percent with no space before the sign ("38%"), whatever the machine's culture.</summary>
        private static readonly NumberFormatInfo Percent = NoSpacePercent();

        private static NumberFormatInfo NoSpacePercent()
        {
            var nfi = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
            nfi.PercentPositivePattern = 1;   // "n%"
            nfi.PercentNegativePattern = 1;   // "-n%"
            return nfi;
        }

        /// <summary>The cards a weapon line shows with a value - Cast on Strike keeps its line as it is.</summary>
        private static readonly ZoneStatResolver.WeaponSpecial[] GradedCards =
        {
            ZoneStatResolver.SpecBite, ZoneStatResolver.SpecArmorRend, ZoneStatResolver.SpecRendPower, ZoneStatResolver.SpecSlayer,
            ZoneStatResolver.SpecShieldCleave, ZoneStatResolver.SpecCrush, ZoneStatResolver.SpecSpellArmorRend,
        };

        private static MeleeWeapon Sword(int tier, string record)
        {
            var weenie = new Weenie { WeenieClassId = 424270, ClassName = "TestCardRangeSword", WeenieType = WeenieType.MeleeWeapon };
            var w = new MeleeWeapon(weenie, new ObjectGuid(0xF0004270));
            if (tier > 0)
                w.SetProperty(PropertyInt.WeaponAugScaleTier, tier);
            if (record != null)
                w.SetProperty(PropertyString.ZcModifiers, record);
            return w;
        }

        private static string Record(params (int Key, int Grade)[] cards)
            => string.Join(";", cards.Select(c => FormattableString.Invariant($"{c.Key}:{c.Grade}")));   // "-11:500": the record is invariant

        private static (double Lo, double Hi) Ladder(ZoneStatResolver.WeaponSpecial ws, int tier, bool hilt = false)
            => ZoneStatResolver.CardDisplayBand(ws, tier, hilt, null, statsFetched: true);

        private static double Clamp(double v, ZoneModifiers.WeaponBand b) => Math.Clamp(v, b.Lo, b.Hi);

        // ---- the text ----

        [TestMethod]
        public void CardBandText_PrintsASharedUnitOnce()
        {
            Assert.AreEqual(" [38-46%]", ZoneStatResolver.CardBandText(0.3786, 0.4571, v => v.ToString("P0", Percent)));
            Assert.AreEqual(" [65.4-71.4%]", ZoneStatResolver.CardBandText(0.6543, 0.7143, v => v.ToString("P1", Percent)));
            Assert.AreEqual(" [214-295%]", ZoneStatResolver.CardBandText(2.1429, 2.95, v => v.ToString("P0", Percent)));
        }

        [TestMethod]
        public void CardBandText_AddsTheUnitOfAMultiplierLine()
        {
            Func<double, string> multiplier = v => v.ToString("0.##", CultureInfo.InvariantCulture);
            Assert.AreEqual(" [2.11-2.67x]", ZoneStatResolver.CardBandText(2.1071, 2.6714, multiplier, "x"));
            Assert.AreEqual(" [3-4.1x]", ZoneStatResolver.CardBandText(3.0, 4.1, multiplier, "x"));
        }

        [TestMethod]
        public void CardBandText_KeepsTheCulturesOwnPercentForm()
        {
            // the invariant culture writes "38 %": the shared " %" is printed once, after the high end
            Assert.AreEqual(" [38-46 %]", ZoneStatResolver.CardBandText(0.3786, 0.4571, v => v.ToString("P0", CultureInfo.InvariantCulture)));
        }

        [TestMethod]
        public void CardBandText_FlatBandShowsBothEnds()
        {
            // an authored one-box pin is an exact value: the range still reads like the armour lines' "[min-max]"
            Assert.AreEqual(" [40-40%]", ZoneStatResolver.CardBandText(0.40, 0.40, v => v.ToString("P0", Percent)));
        }

        [TestMethod]
        public void CardBandText_EachEndPrintsAsTheLineWouldPrintThatValue()
        {
            // grade 0 and grade 1000 on the band print exactly as the range's two ends
            foreach (var ws in GradedCards)
                foreach (var tier in new[] { 11, 15, 25 })
                {
                    var (lo, hi) = ZoneStatResolver.WeaponResolveBand(ws, tier, null, statsFetched: true);
                    var band = Ladder(ws, tier);
                    Func<double, string> format = v => v.ToString("P1", Percent);
                    var expected = " [" + format(ZoneStatResolver.CardValue(ws, lo, hi, 0)).TrimEnd('%') + "-"
                        + format(ZoneStatResolver.CardValue(ws, lo, hi, ZoneStatResolver.GradeMax)) + "]";
                    Assert.AreEqual(expected, ZoneStatResolver.CardBandText(band.Lo, band.Hi, format), $"{ws.Name} T{tier}");
                }
        }

        // ---- the range ----

        [TestMethod]
        public void CardDisplayBand_IsGradeZeroToGradeMaxOnTheBand()
        {
            foreach (var ws in GradedCards)
                foreach (var tier in new[] { 11, 15, 20, 25 })
                {
                    var (lo, hi) = ZoneStatResolver.WeaponResolveBand(ws, tier, null, statsFetched: true);
                    var band = Ladder(ws, tier);
                    Assert.AreEqual(ZoneStatResolver.CardValue(ws, lo, hi, 0), band.Lo, Eps, $"{ws.Name} T{tier} low");
                    Assert.AreEqual(ZoneStatResolver.CardValue(ws, lo, hi, ZoneStatResolver.GradeMax), band.Hi, Eps, $"{ws.Name} T{tier} high");
                    Assert.IsTrue(band.Lo <= band.Hi, $"{ws.Name} T{tier} order");
                }
        }

        [TestMethod]
        public void CardDisplayBand_FollowsTheLadderAnchors()
        {
            foreach (var ws in GradedCards)
            {
                var b = ws.Band;
                var t11 = Ladder(ws, 11);
                Assert.AreEqual(Clamp(b.Min, b), t11.Lo, Eps, $"{ws.Name} T11 low");
                Assert.AreEqual(Clamp(b.Max, b), t11.Hi, Eps, $"{ws.Name} T11 high");
                var t25 = Ladder(ws, 25);
                Assert.AreEqual(Clamp(b.Min25, b), t25.Lo, Eps, $"{ws.Name} T25 low");
                Assert.AreEqual(Clamp(b.Max25, b), t25.Hi, Eps, $"{ws.Name} T25 high");
            }
        }

        [TestMethod]
        public void CardDisplayBand_BanditHiltShiftsBitingStrikeAndCrushingBlowOnly()
        {
            foreach (var ws in GradedCards)
            {
                var plain = Ladder(ws, 15);
                var hilted = Ladder(ws, 15, hilt: true);
                var share = ws == ZoneStatResolver.SpecBite ? ZoneLootMutator.BanditHiltCritFrequencyBonus
                    : ws == ZoneStatResolver.SpecCrush ? ZoneLootMutator.BanditHiltCritMultiplierBonus
                    : 0.0;
                Assert.AreEqual(plain.Lo + share, hilted.Lo, Eps, $"{ws.Name} low");
                Assert.AreEqual(plain.Hi + share, hilted.Hi, Eps, $"{ws.Name} high");
            }
        }

        // ---- the weapon ----

        [TestMethod]
        public void CardDisplayBands_HoldsEachRecordedCardAtTheWeaponsTier()
        {
            // Biting Strike and Slayer recorded on a T15 sword, plus an armour key (28, Damage Rating) that is not a weapon card
            var sword = Sword(15, Record((ZoneStatResolver.WeaponBiteKey, 500), (ZoneStatResolver.WeaponSlayerKey, 900), (28, 700)));
            var bands = ZoneStatResolver.CardDisplayBands(sword, null, statsFetched: true);
            Assert.AreEqual(2, bands.Count);
            Assert.AreEqual(Ladder(ZoneStatResolver.SpecBite, 15), bands[PropertyFloat.CriticalFrequency]);
            Assert.AreEqual(Ladder(ZoneStatResolver.SpecSlayer, 15), bands[PropertyFloat.SlayerDamageBonus]);
        }

        [TestMethod]
        public void CardDisplayBands_KeyedByTheLinesProperty()
        {
            var sword = Sword(20, Record(
                (ZoneStatResolver.WeaponArmorRendKey, 100), (ZoneStatResolver.WeaponRendPowerKey, 200), (ZoneStatResolver.WeaponShieldCleaveKey, 300),
                (ZoneStatResolver.WeaponCrushKey, 400), (ZoneStatResolver.WeaponSpellArmorRendKey, 500)));
            var bands = ZoneStatResolver.CardDisplayBands(sword, null, statsFetched: true);
            Assert.AreEqual(5, bands.Count);
            Assert.AreEqual(Ladder(ZoneStatResolver.SpecArmorRend, 20), bands[(PropertyFloat)ZoneLootMutator.ArmorRendOverridePropId]);
            Assert.AreEqual(Ladder(ZoneStatResolver.SpecRendPower, 20), bands[(PropertyFloat)ZoneLootMutator.RendingModOverridePropId]);
            Assert.AreEqual(Ladder(ZoneStatResolver.SpecShieldCleave, 20), bands[PropertyFloat.IgnoreShield]);
            Assert.AreEqual(Ladder(ZoneStatResolver.SpecCrush, 20), bands[PropertyFloat.CriticalMultiplier]);
            Assert.AreEqual(Ladder(ZoneStatResolver.SpecSpellArmorRend, 20), bands[PropertyFloat.ZcSpellArmorRend]);
        }

        [TestMethod]
        public void CardDisplayBands_EmptyWithoutAWeaponCard()
        {
            Assert.AreEqual(0, ZoneStatResolver.CardDisplayBands(Sword(15, null), null, statsFetched: true).Count);
            Assert.AreEqual(0, ZoneStatResolver.CardDisplayBands(Sword(15, "28:700;31:400"), null, statsFetched: true).Count);
        }

        [TestMethod]
        public void CardDisplayBands_AnUntieredRecordUsesT11()
        {
            // as Compute and OverMaxCards: a record with no tier stamp resolves at T11
            var bands = ZoneStatResolver.CardDisplayBands(Sword(0, Record((ZoneStatResolver.WeaponCrushKey, 300))), null, statsFetched: true);
            Assert.AreEqual(Ladder(ZoneStatResolver.SpecCrush, 11), bands[PropertyFloat.CriticalMultiplier]);
        }

        [TestMethod]
        public void CardDisplayBands_ABanditHiltSwordShiftsItsBitingStrike()
        {
            var sword = Sword(15, Record((ZoneStatResolver.WeaponBiteKey, 500), (ZoneStatResolver.WeaponSlayerKey, 500)));
            sword.SetProperty(PropertyFloat.ManaStoneDestroyChance, 0.5);
            sword.SetProperty(PropertyBool.Ivoryable, true);
            sword.SetProperty(PropertyInt.WieldSkillType2, 46);
            sword.SetProperty(PropertyInt.WieldRequirements2, 8);
            Assert.IsTrue(ZoneLootMutator.HasBanditHilt(sword));
            var bands = ZoneStatResolver.CardDisplayBands(sword, null, statsFetched: true);
            Assert.AreEqual(Ladder(ZoneStatResolver.SpecBite, 15, hilt: true), bands[PropertyFloat.CriticalFrequency]);
            Assert.AreEqual(Ladder(ZoneStatResolver.SpecSlayer, 15), bands[PropertyFloat.SlayerDamageBonus]);
        }
    }
}
