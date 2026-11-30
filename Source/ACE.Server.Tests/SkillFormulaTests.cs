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

        /// <summary>A player's crossbow takes the setting; a player's bow, any monster's crossbow and a bad setting keep BowMod.</summary>
        [TestMethod]
        public void BowAttributeFactor_OnlyAPlayersCrossbowTakesTheSetting()
        {
            Assert.AreEqual(0.011f, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, 0.011));
            Assert.AreEqual(0.009f, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, 0.009));
            Assert.AreEqual(SkillFormula.BowMod, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Bow, isPlayer: true, 0.011));
            Assert.AreEqual(SkillFormula.BowMod, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: false, 0.011));
            Assert.AreEqual(SkillFormula.BowMod, SkillFormula.BowAttributeFactor(null, isPlayer: true, 0.011));
            Assert.AreEqual(SkillFormula.BowMod, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, double.NaN));
            Assert.AreEqual(SkillFormula.BowMod, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, -0.01));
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
                Assert.AreEqual(oldBow, SkillFormula.GetAttributeMod(attribute, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Bow, isPlayer: true, 0.011)));
                Assert.AreEqual(oldDefault, SkillFormula.GetAttributeMod(attribute, isBow: false));
                Assert.AreEqual(oldDefault, SkillFormula.GetAttributeMod(attribute, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, 0.011)));
            }
        }

        /// <summary>Lab numbers (Og's twin, 2026-11-30): Coordination 8,982 gave bows 72.42; a crossbow at 0.011 gets 99.20 (x1.37).</summary>
        [TestMethod]
        public void GetAttributeMod_CrossbowAtTheAtlatlFactor()
        {
            var bow = SkillFormula.GetAttributeMod(8982, SkillFormula.BowMod);
            var crossbow = SkillFormula.GetAttributeMod(8982, SkillFormula.BowAttributeFactor(ACE.Entity.Enum.CombatStyle.Crossbow, isPlayer: true, 0.011));
            Assert.AreEqual(72.416f, bow, 0.001f);
            Assert.AreEqual(99.197f, crossbow, 0.001f);
            Assert.AreEqual(1.370f, crossbow / bow, 0.001f);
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
