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

        /// <summary>
        /// An attribute x a server attribute multiplier, rounded to the int the attribute mod takes: Math.Round as before for
        /// every value in range, but 0 for NaN or anything at or below 0 (the mod is 1 there either way) and int.MaxValue at
        /// the top. Without it a large negative multiplier saturated the cast to int.MinValue and (attribute - 55) wrapped to a
        /// huge positive bonus.
        /// </summary>
        /// <param name="raw">The attribute times its multiplier.</param>
        /// <returns>The rounded attribute, 0 to int.MaxValue.</returns>
        public static int AttributeValue(double raw)
        {
            if (double.IsNaN(raw) || raw <= 0)
                return 0;
            var rounded = Math.Round(raw);
            return rounded >= int.MaxValue ? int.MaxValue : (int)rounded;
        }

        /// <summary>The attribute damage mod at the retail factor: BowMod for a bow shot, DefaultMod for everything else.</summary>
        /// <param name="currentSkill">The attribute value the attack uses (already multiplied by any server attribute multiplier).</param>
        /// <param name="isBow">True for the bow factor (0.008), false for the default (0.011).</param>
        /// <returns>max(1 + (attribute - 55) x factor, 1).</returns>
        public static float GetAttributeMod(int currentSkill, bool isBow = false)
        {
            var factor = isBow ? BowMod : DefaultMod;

            return GetAttributeMod(currentSkill, factor);
        }

        /// <summary>
        /// The attribute damage mod at an explicit factor: max(1 + (attribute - 55) x factor, 1). The bool overload above
        /// is this at BowMod / DefaultMod, bit for bit (the factor is applied as a float either way).
        /// </summary>
        /// <param name="currentSkill">The attribute value the attack uses.</param>
        /// <param name="factor">Damage per attribute point above 55.</param>
        /// <returns>max(1 + (attribute - 55) x factor, 1).</returns>
        public static float GetAttributeMod(int currentSkill, float factor)
        {
            return Math.Max(1.0f + (currentSkill - 55) * factor, 1.0f);
        }

        /// <summary>
        /// The attribute factor for a bow or crossbow shot (Coordination x missile_attribute_multiplier). ILT (owner
        /// 2026-11-30): a PLAYER's crossbow uses <paramref name="crossbowFactor"/> (server setting
        /// crossbow_attribute_mod_factor, default 0.011 = the atlatl's DefaultMod). On weapon-scaled (T11+ Zone Control)
        /// launchers a crossbow shot equals a bow shot (one grade table for every launcher family), but its Reload -> Ready
        /// link is 1.26 s against the bow's 0.74 s, so at the bow factor it did 65-80% of a bow's damage per second while
        /// atlatls (Strength at 0.011) did 87-108%. The quiver ammo (quarrel 53 vs arrow 40) adds only ~0.5% per shot under
        /// Blood Drinker x the launcher mod. Owner 2026-11-30: T11+ crossbows in T11+ zones only (<paramref name="inScope"/>:
        /// weapon-scaled, not suppressed by the weapon zone lock, the player in an enabled v11+ Zone Control zone with Zone
        /// Control on: ZoneControlManager.InEndgameZone), so the plain world, T10 / Valley of Death, unstamped launchers and zone-locked weapons keep retail
        /// balance. Bows, every non-player crossbow and every other crossbow keep BowMod. PvP included. A setting outside
        /// 0 to <see cref="MaxCrossbowFactor"/> (negative, above the ceiling, or not a number) falls back to BowMod: the
        /// ceiling keeps the float factor and the final modifier finite at any attribute (CodeRabbit, fork #5: 1e39 narrowed
        /// to +infinity). "Crossbow" is the weapon's combat style, the same classifier as WorldObject.IsBow
        /// (in the world data every WeaponType-9 launcher and every bolt-ammo launcher has it).
        /// </summary>
        /// <param name="style">The weapon's DefaultCombatStyle.</param>
        /// <param name="isPlayer">True when the attacker is a player.</param>
        /// <param name="inScope">True for a weapon-scaled crossbow, Zone Control on, unlocked, in a Zone Control zone.</param>
        /// <param name="crossbowFactor">The crossbow_attribute_mod_factor setting.</param>
        /// <returns>The factor for <see cref="GetAttributeMod(int, float)"/>.</returns>
        public static float BowAttributeFactor(CombatStyle? style, bool isPlayer, bool inScope, double crossbowFactor)
        {
            if (style == CombatStyle.Crossbow && isPlayer && inScope && double.IsFinite(crossbowFactor)
                && crossbowFactor >= 0 && crossbowFactor <= MaxCrossbowFactor)
                return (float)crossbowFactor;

            return BowMod;
        }

        /// <summary>The highest crossbow_attribute_mod_factor honoured (about 91x the 0.011 default). At any int attribute the mod stays
        /// below 1 + 2^31 x 1.0, a finite float; a larger setting is treated as a typo and falls back to BowMod.</summary>
        public const double MaxCrossbowFactor = 1.0;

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
