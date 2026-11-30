using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Server.WorldObjects;

namespace ACE.Server.Tests
{
    [TestClass]
    public class SkillFormulaTests
    {
        [TestMethod]
        public void FiftyFiftyIsAccurate()
        {
            var result = SkillCheck.GetSkillChance(100, 100);
            Assert.AreEqual(0.5d, result);
        }

        /// <summary>
        /// Portal combat calculator uses GetCombatSkillChancePreview — same sigmoid path as live combat helpers.
        /// Values below match Source/ACE.WebPortal/ClientApp/src/utils/combatCalc.ts computeChanceHit().
        /// </summary>
        [TestMethod]
        public void CombatPreview_MatchesPortalFormula_Unscaled()
        {
            var server = SkillCheck.GetCombatSkillChancePreview(100, 100, 0.03f, scalingEnabled: false, aggression: 1.0);
            var portal = PortalComputeChanceHit(100, 100, 0.03, scalingEnabled: false, aggression: 1.0);
            Assert.AreEqual(portal, server, 1e-10);
        }

        [TestMethod]
        public void CombatPreview_MatchesPortalFormula_WithScaling()
        {
            const int attack = 36525;
            const int defense = 35000;
            const double aggression = 0.75;

            var server = SkillCheck.GetCombatSkillChancePreview(attack, defense, 0.03f, scalingEnabled: true, aggression);
            var portal = PortalComputeChanceHit(attack, defense, 0.03, scalingEnabled: true, aggression);
            Assert.AreEqual(portal, server, 1e-6);
        }

        [TestMethod]
        public void CombatPreview_MagicFactor_MatchesPortalConfig()
        {
            Assert.AreEqual(0.07f, SkillCheck.GetScaledCombatBaseFactor("magic"));
            Assert.AreEqual(0.03f, SkillCheck.GetScaledCombatBaseFactor("melee"));
            Assert.AreEqual(0.07f, SkillCheck.GetUnscaledCombatFactor("magic", playerAttacksMonster: true));
            Assert.AreEqual(0.03f, SkillCheck.GetUnscaledCombatFactor("magic", playerAttacksMonster: false));
        }

        /// <summary>A player's T11+ crossbow in a T11+ zone takes the setting; a bow, a monster's crossbow, any out-of-scope crossbow and a bad setting keep BowMod.</summary>
        [TestMethod]
        public void BowAttributeFactor_OnlyAPlayersCrossbowTakesTheSetting()
        {
            Assert.AreEqual(0.011f, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, inScope: true, 0.011));
            Assert.AreEqual(0.009f, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, inScope: true, 0.009));
            Assert.AreEqual(SkillFormula.BowMod, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Bow, isPlayer: true, inScope: true, 0.011));
            Assert.AreEqual(SkillFormula.BowMod, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: false, inScope: true, 0.011));
            Assert.AreEqual(SkillFormula.BowMod, SkillFormula.BowAttributeFactor(null, isPlayer: true, inScope: true, 0.011));
            Assert.AreEqual(SkillFormula.BowMod, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, inScope: true, double.NaN));
            Assert.AreEqual(SkillFormula.BowMod, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, inScope: true, -0.01));
            // above the ceiling (CodeRabbit fork #5: 1e39 narrowed to +infinity): a typo, the bow factor; 0 and the ceiling itself are honoured
            Assert.AreEqual(SkillFormula.BowMod, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, inScope: true, 1e39));
            Assert.AreEqual(SkillFormula.BowMod, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, inScope: true, double.MaxValue));
            Assert.AreEqual(SkillFormula.BowMod, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, inScope: true, 1.0001));
            Assert.AreEqual(0f, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, inScope: true, 0.0));
            Assert.AreEqual(1f, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, inScope: true, SkillFormula.MaxCrossbowFactor));
            Assert.IsTrue(float.IsFinite(SkillFormula.GetAttributeMod(int.MaxValue, (float)SkillFormula.MaxCrossbowFactor)));
            // out of scope (plain world, T10 / VoD, unstamped, zone-locked, Zone Control off; owner 2026-11-30): the bow factor
            Assert.AreEqual(SkillFormula.BowMod, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, inScope: false, 0.011));
        }

        /// <summary>Both overloads give exactly the pre-change expression (float maths at 0.008f / 0.011f), so bows and atlatls don't move.</summary>
        [TestMethod]
        public void GetAttributeMod_Overloads_MatchThePreChangeExpressionExactly()
        {
            foreach (var attribute in new[] { 0, 54, 55, 56, 100, 455, 8982, 8914, 20000 })
            {
                var oldBow = Math.Max(1.0f + (attribute - 55) * 0.008f, 1.0f);
                var oldDefault = Math.Max(1.0f + (attribute - 55) * 0.011f, 1.0f);
                Assert.AreEqual(oldBow, SkillFormula.GetAttributeMod(attribute, isBow: true));
                Assert.AreEqual(oldBow, SkillFormula.GetAttributeMod(attribute, SkillFormula.BowMod));
                Assert.AreEqual(oldBow, SkillFormula.GetAttributeMod(attribute, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Bow, isPlayer: true, inScope: true, 0.011)));
                Assert.AreEqual(oldDefault, SkillFormula.GetAttributeMod(attribute, isBow: false));
                Assert.AreEqual(oldDefault, SkillFormula.GetAttributeMod(attribute, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, inScope: true, 0.011)));
            }
        }

        /// <summary>Lab numbers (Og's twin, 2026-11-30): Coordination 8,982 gave bows 72.42; a crossbow at 0.011 gets 99.20 (x1.37).</summary>
        [TestMethod]
        public void GetAttributeMod_CrossbowAtTheAtlatlFactor()
        {
            var bow = SkillFormula.GetAttributeMod(8982, SkillFormula.BowMod);
            var crossbow = SkillFormula.GetAttributeMod(8982, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, inScope: true, 0.011));
            Assert.AreEqual(72.416f, bow, 0.001f);
            Assert.AreEqual(99.197f, crossbow, 0.001f);
            Assert.AreEqual(1.370f, crossbow / bow, 0.001f);
        }

        private static ACE.Server.WorldObjects.MissileLauncher Crossbow(int? tier, int? quality)
        {
            var weenie = new ACE.Entity.Models.Weenie { WeenieClassId = 424270, ClassName = "TestScaledCrossbow", WeenieType = ACE.Entity.Enum.WeenieType.MissileLauncher };
            var w = new ACE.Server.WorldObjects.MissileLauncher(weenie, new ACE.Entity.ObjectGuid(0xF0004270));
            w.SetProperty(ACE.Entity.Enum.Properties.PropertyInt.AmmoType, (int)ACE.Entity.Enum.AmmoType.Bolt);
            if (tier.HasValue) w.SetProperty(ACE.Entity.Enum.Properties.PropertyInt.WeaponAugScaleTier, tier.Value);
            if (quality.HasValue) w.SetProperty(ACE.Entity.Enum.Properties.PropertyInt.WeaponAugScaleQuality, quality.Value);
            return w;
        }

        /// <summary>IsScaledLauncher: a stamped crossbow under an enabled config is scaled; scaling off, no stamp, no quality
        /// or an unknown tier is not, so the crossbow factor never reaches an unstamped launcher.</summary>
        [TestMethod]
        public void IsScaledLauncher_OnlyAStampedLauncherUnderEnabledScaling()
        {
            var on = ACE.Server.Managers.WeaponScaling.WeaponScalingManager.BuildDefaults();
            on.Enabled = true;
            var off = ACE.Server.Managers.WeaponScaling.WeaponScalingManager.BuildDefaults();
            off.Enabled = false;

            Assert.IsTrue(ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.IsScaledLauncher(Crossbow(15, 1000), on));
            Assert.IsFalse(ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.IsScaledLauncher(Crossbow(15, 1000), off));
            Assert.IsFalse(ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.IsScaledLauncher(Crossbow(null, null), on));
            Assert.IsFalse(ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.IsScaledLauncher(Crossbow(15, null), on));
            Assert.IsFalse(ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.IsScaledLauncher(Crossbow(99, 1000), on));
            Assert.IsFalse(ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.IsScaledLauncher(null, on));

            // a stamped weapon that is not a launcher never counts
            var sword = new ACE.Server.WorldObjects.MeleeWeapon(new ACE.Entity.Models.Weenie { WeenieClassId = 424271, ClassName = "TestScaledSword", WeenieType = ACE.Entity.Enum.WeenieType.MeleeWeapon }, new ACE.Entity.ObjectGuid(0xF0004271));
            sword.SetProperty(ACE.Entity.Enum.Properties.PropertyInt.WeaponType, (int)ACE.Entity.Enum.WeaponType.Sword);
            sword.SetProperty(ACE.Entity.Enum.Properties.PropertyInt.WeaponAugScaleTier, 15);
            sword.SetProperty(ACE.Entity.Enum.Properties.PropertyInt.WeaponAugScaleQuality, 1000);
            Assert.IsFalse(ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.IsScaledLauncher(sword, on));
        }

        /// <summary>AttributeValue: in range it is the old (int)Math.Round exactly; NaN and anything at or below 0 give 0;
        /// the top saturates; a huge negative product no longer wraps into a huge attribute mod.</summary>
        [TestMethod]
        public void AttributeValue_RoundsInRangeAndClampsTheEnds()
        {
            foreach (var raw in new[] { 0.4, 0.5, 1.5, 54.5, 455.0, 8981.6, 8982.4, 1e9 })
                Assert.AreEqual((int)Math.Round(raw), SkillFormula.AttributeValue(raw));
            Assert.AreEqual(0, SkillFormula.AttributeValue(double.NaN));
            Assert.AreEqual(0, SkillFormula.AttributeValue(-5.0));
            Assert.AreEqual(0, SkillFormula.AttributeValue(-1e12));
            Assert.AreEqual(int.MaxValue, SkillFormula.AttributeValue(1e12));
            Assert.AreEqual(int.MaxValue, SkillFormula.AttributeValue(double.PositiveInfinity));
            Assert.AreEqual(1.0f, SkillFormula.GetAttributeMod(SkillFormula.AttributeValue(-1e12), SkillFormula.DefaultMod));
        }

        /// <summary>Duplicate of combatCalc.ts computeChanceHit for cross-layer parity checks.</summary>
        private static double PortalComputeChanceHit(int attackSkill, int defenseSkill, double baseFactor, bool scalingEnabled, double aggression)
        {
            var f = baseFactor;
            if (scalingEnabled)
            {
                var avg = (attackSkill + defenseSkill) / 2.0;
                f *= Math.Pow(500.0 / Math.Max(500.0, avg), aggression);
            }

            var chance = 1.0 - 1.0 / (1.0 + Math.Exp(f * (attackSkill - defenseSkill)));
            return Math.Min(1.0, Math.Max(0.0, chance));
        }
    }
}
