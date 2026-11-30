using System;
using System.Collections.Generic;
using System.Text;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;

namespace ACE.Server.WorldObjects
{
    public class SkillFormula
    {
        // everything else: melee weapons (including finesse), thrown weapons, atlatls
        public static readonly float DefaultMod = 0.011f;

        // bows and crossbows
        public static readonly float BowMod = 0.008f;

        public static readonly float ArmorMod = 200.0f / 3.0f;

        public static float GetAttributeMod(int currentSkill, bool isBow = false)
        {
            var factor = isBow ? BowMod : DefaultMod;

            return GetAttributeMod(currentSkill, factor);
        }

        /// <summary>
        /// The attribute damage mod at an explicit factor: max(1 + (attribute - 55) x factor, 1). The bool overload above
        /// is this at BowMod / DefaultMod, bit for bit (the factor is applied as a float either way).
        /// </summary>
        public static float GetAttributeMod(int currentSkill, float factor)
        {
            return Math.Max(1.0f + (currentSkill - 55) * factor, 1.0f);
        }

        /// <summary>
        /// The attribute factor for a bow or crossbow shot (Coordination x missile_attribute_multiplier). ILT (owner
        /// 2026-11-30): a PLAYER's crossbow uses <paramref name="crossbowFactor"/> (server setting
        /// crossbow_attribute_mod_factor, default 0.011 = the atlatl's DefaultMod). Per shot a crossbow equals a bow
        /// (same weapon-scaling grade table), but its Reload -> Ready link is 1.26 s against the bow's 0.74 s, so at the
        /// bow factor it did 65-80% of a bow's damage per second while atlatls (Strength at 0.011) did 87-108%. Bows and
        /// every non-player crossbow keep BowMod. A setting that is not finite or is negative falls back to BowMod.
        /// </summary>
        public static float BowAttributeFactor(CombatStyle? style, bool isPlayer, double crossbowFactor)
        {
            if (style == CombatStyle.Crossbow && isPlayer && double.IsFinite(crossbowFactor) && crossbowFactor >= 0)
                return (float)crossbowFactor;

            return BowMod;
        }

        /// <summary>
        /// Converts AL from an additive linear value
        /// to a scaled damage multiplier
        /// </summary>
        public static float CalcArmorMod(float armorLevel)
        {
            if (armorLevel > 0)
                return ArmorMod / (armorLevel + ArmorMod);
            else if (armorLevel < 0)
                return 1.0f - armorLevel / ArmorMod;
            else
                return 1.0f;
        }
    }
}
