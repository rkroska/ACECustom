using System;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Managers;
using ACE.Server.Network.GameMessages.Messages;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        // Ratings:
        // http://asheron.wikia.com/wiki/Rating

        private static float GetRatingMod(int rating)
        {
            if (rating == 0) return 1.0f;

            if (rating >= 0)
                return GetPositiveRatingMod(rating);
            else
                return GetNegativeRatingMod(-rating);
        }

        /// <summary>
        /// Returns a 1.xx rating modifier by default,
        /// or a 0.xx rating modifier if negative
        /// </summary>
        public static float GetPositiveRatingMod(int rating)
        {
            if (rating < 0) return GetNegativeRatingMod(-rating);

            // formula: (100 + rating) / 100 = 1.xx modifier
            var ratingMod = (100 + rating) / 100.0f;
            return ratingMod;
        }

        /// <summary>
        /// Returns a 0.xx rating modifier by default,
        /// or a 1.xx rating modifier if negative
        /// </summary>
        public static float GetNegativeRatingMod(int rating, bool allowBug = false)
        {
            if (rating < 0 && !allowBug)
                return GetPositiveRatingMod(-rating);

            if (allowBug)
            {
                // with the bug allowed for DRR reduction from void dots,
                // this method will produce unbalanced modifiers for negative ratings
                // as negative rating approaches -100, it ramps up in a curve to infinity, eventually getting a divide by 0 crash for -100
                // values less than -100 would produce negative multipliers, which would result in undefined behavior throughout the system,
                // such as negative damage numbers. even with the bug enabled, we still limit to -99 on the lower end to prevent system failure

                rating = Math.Max(rating, -99);
            }

            // formula: 100 / (100 + rating) = 0.xx modifier
            var ratingMod = 100.0f / (100 + rating);
            return ratingMod;
        }

        // - Damage rating - increases all damage done to a target, including critical hits
        // Formula: (100 + <total damage rating>) / 100 = 1.xx modifier to damage
        public static float GetDamageRating(int damageRating)
        {
            return GetPositiveRatingMod(damageRating);
        }

        // - Critical damage rating - increases critical hit damage done to a target
        // Formula: (100 + <total critical damage rating>) / 100 = 1.xx modifier to critical damage
        public static float GetCriticalDamageRating(int criticalDmgRating)
        {
            return GetPositiveRatingMod(criticalDmgRating);
        }

        // - Damage resistance rating - decreases the amount of all incoming damage, including critical hits
        // Formula: 100 / (100 + <total damage resistance rating>) = 0.xxx modifier to incoming damage
        public static float GetDamageResistanceRating(int damageResistanceRating)
        {
            return GetNegativeRatingMod(damageResistanceRating);
        }

        // - Critical damage resistance rating - decreases critical hit damage received
        // Formula: 100 / (100 + <total critical damage resistance rating>) = 0.xxx modifier to critical hit damage received
        public static float GetCriticalDamageResistanceRating(int criticalDmgResistanceRating)
        {
            return GetNegativeRatingMod(criticalDmgResistanceRating);
        }

        // - DoT resistance rating - decreases the effectiveness of damage over time (DoT) spells cast upon the user
        // Formula: 100 / (100 + <total DoT reduction rating> = 0.xxx modifier to outgoing incoming DoT attacks
        public static float GetDamageOverTimeResistanceRating(int dotResistanceRating)
        {
            return GetNegativeRatingMod(dotResistanceRating);
        }

        // - Health drain resistance rating - decreases the effect of drain spells cast upon the target
        // Formula: 100 / (100 + <total health drain resistance rating>) = 0.xxx modifier to incoming health drains
        public static float GetHealthDrainResistanceRating(int healthDrainResistRating)
        {
            return GetNegativeRatingMod(healthDrainResistRating);
        }

        // - Healing boost rating - increases the amount of health received from consumables, healing kits, and life magic
        // Formula: (100 + <total healing rating>) / 100 = 1.xx modifier to healing
        public static float GetHealingBoostRating(int healingBoostRating)
        {
            return GetPositiveRatingMod(healingBoostRating);
        }

        // - Aetheria Surge rating - increases the chance that Aetheria will surge
        // Formula: (100 + <aetheria surge rating>) / 100 = 1.xx modifier to Aetheria Surges
        public static float GetAetheriaSurgeRating(int aetheriaSurgeRating)
        {
            return GetPositiveRatingMod(aetheriaSurgeRating);
        }

        // - Mana charge rating - increases the amount of mana released from mana stones into magical items
        // Formula: (100 + <mana charge rating>) / 100 = 1.xx modifier to mana charges
        public static float GetManaChargeRating(int manaChargeRating)
        {
            return GetPositiveRatingMod(manaChargeRating);
        }

        // - Mana reduction rating - decreases the amount of mana consumed in equipped magical items
        // Formula: 100 / (100 + <mana reduction rating>) = 0.xxx modifier to magical item mana consumed
        public static float GetManaReductionRating(int manaReductionRating)
        {
            return GetNegativeRatingMod(manaReductionRating);
        }

        // - Damage reduction rating - debuff applied to decrease the effective damage rating of the target
        // Formula: 100 / (100 + <total damage reduction rating>) = 0.xxx modifier to outgoing damage
        public static float GetDamageReductionRating(int damageReductionRating)
        {
            return GetNegativeRatingMod(damageReductionRating);
        }

        // - Healing reduction rating - debuff applied to decrease the effective healing rate of the target
        // Formula: 100 / (100 + <total healing reduction rating>) = 0.xxx modifier to healing
        public static float GetHealingReductionRating(int healingReductionRating)
        {
            return GetNegativeRatingMod(healingReductionRating);
        }

        // - Damage resistance reduction rating - debuff applied to decrease the effective damage resistance rating of the target
        // Formula: 100 / (100 + <total damage resistance reduction rating>) = 0.xxx modifier to incoming damage
        public static float GetDamageResistanceReductionRating(int damageResistReduceRating)
        {
            return GetNegativeRatingMod(damageResistReduceRating);
        }

        // - Player Killer damage rating - increases all damage done to other players, including critical hits
        // Formula: (100 + <total PK damage rating> / 100 = 1.xx modifier to PK damage
        public static float GetPKDamageRating(int pkDamageRating)
        {
            return GetPositiveRatingMod(pkDamageRating);
        }

        // - Player Killer damage resistance rating - decreases all incoming damage done by other players, including critical hits
        // Formula: 100 / (100 + <total PK damage resistance rating>) = 0.xxx modifier to incoming PK damage
        public static float GetPKDamageResistanceRating(int pkDamageResistRating)
        {
            return GetNegativeRatingMod(pkDamageResistRating);
        }

        /// <summary>
        /// Converts a 1.xx modifier to a +x rating,
        /// or a 0.xx modifier to a -x rating.
        /// </summary>
        public static int ModToRating(float mod)
        {
            if (mod >= 1.0f)
                return (int)Math.Round(mod * 100 - 100);
            else
                return (int)Math.Round(-100 / mod + 100);
        }

        /// <summary>
        /// Returns a modifier to an implicitly negative rating (ie. damage resistance)
        /// </summary>
        public static int NegativeModToRating(float mod)
        {
            return -ModToRating(mod);
        }

        /// <summary>
        /// Combines rating modifiers additively
        /// </summary>
        /// <param name="mods">A list of rating modifiers</param>
        public static float AdditiveCombine(params float[] mods)
        {
            int totalRating = 0;

            foreach (var mod in mods)
                totalRating += ModToRating(mod);

            return GetRatingMod(totalRating);
        }

        /// <summary>Damage Rating for an attack of this type: the plain rating plus the T9+ style set
        /// (Soldier's melee / Archer's missile / Adept's spells) for that type only, sized as a percent on top.</summary>
        public int GetDamageRating(CombatType combatType)
        {
            var rating = GetDamageRating();
            return rating + GetSetStyleDamageRating(combatType, rating);
        }

        public int GetDamageRating()
        {
            // get from base properties (monsters)?
            var damageRating = DamageRating ?? 0;

            // Zone Control: an authored profile REPLACES the monster's weenie-base DamageRating
            // (null for players/exempt/non-endgame/no-match -> weenie base). Uniform with every other zone stat.
            // Enchantment/equipment/aug bonuses below still stack (all 0 for monsters).
            var zoneDr = ACE.Server.Managers.ZoneControl.ZoneControlManager.ResolveForCreature(this);
            if (zoneDr != null && zoneDr.Has(ACE.Server.Managers.ZoneScaling.ZoneStat.DamageRating))
                damageRating = (int)Math.Round(zoneDr.Get(ACE.Server.Managers.ZoneScaling.ZoneStat.DamageRating));

            // additive enchantments
            var enchantments = EnchantmentManager.GetRating(PropertyInt.DamageRating);

            // equipment ratings
            var equipment = GetEquippedItemsRatingSumCapped(PropertyInt.GearDamage, ACE.Server.Managers.ZoneScaling.ZoneStat.GearCapLine, 2500);

            // weakness as negative damage rating?
            // TODO: this should be factored in as a separate weakness rating...
            var weaknessRating = EnchantmentManager.GetRating(PropertyInt.WeaknessRating);

            var augBonus = 0;
            var lumAugBonus = 0;
            var enlightenmentBonus = 0;

            if (this is Player player)
            {
                augBonus = player.AugmentationDamageBonus * 3;
                lumAugBonus = player.LumAugDamageRating;
                enlightenmentBonus = Enlightenment.GetEnlightenmentRatingBonus(player.Enlightenment);
            }

            // heritage / weapon type bonus factored in elsewhere?
            var rating = damageRating + equipment + enchantments - weaknessRating + augBonus + lumAugBonus + enlightenmentBonus;

            if (this is Player strainPlayer)
            {
                var strain = PetPotency.GetBondStrainRating(strainPlayer);
                if (strain > 0)
                {
                    rating -= strain;
                    if (ServerConfig.pet_strain_debug_chat.Value && strainPlayer.Session != null)
                        strainPlayer.Session.Network.EnqueueSend(new GameMessageSystemChat(
                            $"[Bond Strain] −{strain:N0} damage rating ({rating:N0} effective).", ChatMessageType.System));
                }
            }

            return rating;
        }

        public int GetDamageResistRating(CombatType? combatType = null, bool directDamage = true)
        {
            // get from base properties (monsters)?
            var damageResistRating = DamageResistRating ?? 0;

            // Zone Control: an authored profile REPLACES the monster's weenie-base DRR
            // (null for players/exempt/non-endgame/no-match -> weenie base). Uniform with every other zone stat.
            // Enchantment/equipment bonuses below still stack (all 0 for monsters).
            var zoneDrr = ACE.Server.Managers.ZoneControl.ZoneControlManager.ResolveForCreature(this);
            // RANK LAYERS (2026-09-02 evening): the profile ResolveForCreature hands back is ALREADY the
            // monster's rank chain (Default row with its Leader / Boss / Regular row merged on top), so
            // one plain read replaces the day-old _leader/_boss twin branch that lived here.
            if (zoneDrr != null && zoneDrr.Has(ACE.Server.Managers.ZoneScaling.ZoneStat.DamageResistRating))
                damageResistRating = (int)Math.Round(zoneDrr.Get(ACE.Server.Managers.ZoneScaling.ZoneStat.DamageResistRating));

            // additive enchantments
            var enchantments = EnchantmentManager.GetRating(PropertyInt.DamageResistRating);

            // equipment ratings - worn sum HARD-CAPPED at gear_cap_dr (owner 2026-08-21: the cap means EXACTLY the cap;
            // the flat bands give 18 x 139 = 2502 at T25). Equipment term only; everything below stacks untouched.
            // CritDmgResist / CritResist / NetherResist cap at gear_cap_cdr, the Dmg / CritDmg / MaxHP / HealBoost
            // lines at gear_cap_line, all via GetEquippedItemsRatingSumCapped (Creature_Equipment).
            var equipment = GetEquippedItemsRatingSumCapped(PropertyInt.GearDamageResist, ACE.Server.Managers.ZoneScaling.ZoneStat.GearCapDr, 2500);

            // nether DoTs as negative DRR?
            // TODO: this should be factored in as a separate nether damage rating...
            // owner 2026-10-04: on a T11+ monster the void DoTs give the compressed bonus instead (Creature_DebuffCompression)
            var netherDotDamageRating = directDamage && !ZcDebuffCompressed ? EnchantmentManager.GetNetherDotDamageRating() : 0;

            var augBonus = 0;
            var lumAugBonus = 0;
            var specBonus = 0;

            if (this is Player player)
            {
                augBonus = player.AugmentationDamageReduction * 3;
                lumAugBonus = player.LumAugDamageReductionRating;
                specBonus = GetSpecDefenseBonus(combatType);
            }

            var total = damageResistRating + equipment + enchantments - netherDotDamageRating + augBonus + lumAugBonus + specBonus;

            // T9+ armour set bonus (Defender's): a percent less damage on top, outside the gear cap
            return total + GetSetRating(SetLine.DamageResist, total);
        }

        public float GetDamageResistRatingMod(CombatType? combatType = null, bool directDamage = true, DamageType damageType = DamageType.Undef)
        {
            // Zone Control DRR override is applied inside GetDamageResistRating (weenie-base replacement),
            // so appraisal and this mod both see the same zone value.
            var damageResistRating = GetDamageResistRating(combatType, directDamage);

            // T9+ armour set bonus: the proof sets take a percent off damage of their own element only, on top of
            // everything above (callers that know the incoming damage type pass it: DamageEvent, SpellProjectile)
            damageResistRating += GetSetElementResistRating(damageType, damageResistRating);

            var allowBug = ServerConfig.allow_negative_rating_curve.Value;

            return GetNegativeRatingMod(damageResistRating, allowBug);
        }

        public int GetSpecDefenseBonus(CombatType? combatType)
        {
            // https://asheron.fandom.com/wiki/Announcements_-_2013/02_-_Balance_of_Power

            // New bonus added to specialized defenses against damage of their respective attack type. (Applied in both PvE & PvP)

            // - Specialized Melee Defense skill now adds 1 Damage Rating Resist for every 60 pts against melee attacks
            // - Specialized Missile Defense skill now adds 1 Damage Rating Resist for every 50 pts against missile attacks
            // - Specialized Magic Defense skill now adds 1 Damage Rating Resist for every 50 pts against magic attacks

            // only applies to players
            if (combatType == null || !(this is Player player))
                return 0;

            var skill = GetDefenseSkill(combatType.Value);
            var creatureSkill = player.GetCreatureSkill(skill);

            // ensure defense skill is specialized
            if (creatureSkill.AdvancementClass != SkillAdvancementClass.Specialized)
                return 0;

            var divisor = skill == Skill.MeleeDefense ? 60 : 50;

            // floor?
            return (int)creatureSkill.Base / divisor;
        }

        public int GetCritRating()
        {
            // crit chance

            // get from base properties (monsters)?
            var critChanceRating = CritRating ?? 0;

            // additive enchantments
            var enchantments = EnchantmentManager.GetRating(PropertyInt.CritRating);

            // equipment ratings
            var equipment = GetEquippedItemsRatingSum(PropertyInt.GearCrit);

            // augmentations
            var augBonus = 0;

            if (this is Player player)
                augBonus = player.AugmentationCriticalExpertise;

            var total = critChanceRating + enchantments + equipment + augBonus;
            return total + GetSetRating(SetLine.Crit, total);   // + Swift set (crit chance points)
        }

        public int GetCritDamageRating()
        {
            // get from base properties (monsters)?
            var critDamageRating = CritDamageRating ?? 0;

            // additive enchantments
            var enchantments = EnchantmentManager.GetRating(PropertyInt.CritDamageRating);

            // equipment ratings
            var equipment = GetEquippedItemsRatingSumCapped(PropertyInt.GearCritDamage, ACE.Server.Managers.ZoneScaling.ZoneStat.GearCapLine, 2500);

            // augmentations
            var augBonus = 0;
            var lumAugBonus = 0;

            if (this is Player player)
            {
                augBonus = player.AugmentationCriticalPower * 3;
                lumAugBonus = player.LumAugCritDamageRating;
            }

            var total = critDamageRating + equipment + enchantments + augBonus + lumAugBonus;
            return total;   // Dexterous is not a rating: it multiplies the final crit (GetSetCritDamageMult)
        }

        public int GetCritResistRating()
        {
            // crit resist chance

            // get from base properties (monsters)?
            var critResistRating = CritResistRating ?? 0;

            // additive enchantments
            var enchantments = EnchantmentManager.GetRating(PropertyInt.CritResistRating);

            // equipment ratings
            var equipment = GetEquippedItemsRatingSumCapped(PropertyInt.GearCritResist, ACE.Server.Managers.ZoneScaling.ZoneStat.GearCapCdr, 1500);

            // no augs / lum augs?
            var total = critResistRating + enchantments + equipment;
            return total + GetSetRating(SetLine.CritResist, total);   // + Reinforced set
        }

        public int GetCritDamageResistRating()
        {
            // get from base properties (monsters)?
            var critDamageResistRating = CritDamageResistRating ?? 0;

            // additive enchantments
            var enchantments = EnchantmentManager.GetRating(PropertyInt.CritDamageResistRating);

            // equipment ratings
            var equipment = GetEquippedItemsRatingSumCapped(PropertyInt.GearCritDamageResist, ACE.Server.Managers.ZoneScaling.ZoneStat.GearCapCdr, 1500);

            var lumAugBonus = 0;
            if (this is Player player)
                lumAugBonus = player.LumAugCritReductionRating;

            var total = critDamageResistRating + equipment + enchantments + lumAugBonus;
            return total + GetSetRating(SetLine.CritDamageResist, total);   // + Hardened set
        }

        public int GetHealingBoostRating()
        {
            // get from base properties (monsters)?
            var healBoostRating = HealingBoostRating ?? 0;

            // additive enchantments
            var enchantments = EnchantmentManager.GetRating(PropertyInt.HealingBoostRating);

            // equipment ratings
            var equipment = GetEquippedItemsRatingSumCapped(PropertyInt.GearHealingBoost, ACE.Server.Managers.ZoneScaling.ZoneStat.GearCapLine, 2500);

            var lumAugBonus = 0;
            if (this is Player player)
                lumAugBonus = player.LumAugHealingRating;

            var total = healBoostRating + equipment + enchantments + lumAugBonus;
            return total + GetSetRating(SetLine.HealingBoost, total);   // + Wise set
        }

        public int GetHealingResistRating()
        {
            // debuff?
            var healResistRating = HealingResistRating ?? 0;

            // additive enchantments
            var enchantments = EnchantmentManager.GetRating(PropertyInt.HealingResistRating);

            return healResistRating + enchantments;
        }

        public float GetHealingRatingMod()
        {
            var boostMod = GetPositiveRatingMod(GetHealingBoostRating());
            var resistMod = GetNegativeRatingMod(GetHealingResistRating());

            return boostMod * resistMod;
        }

        public int GetLifeResistRating()
        {
            // only affects health drain?
            // only cast by Sigil of Perserverance (Aetheria)?

            // get from base properties (monsters)?
            var lifeResistRating = LifeResistRating ?? 0;

            // additive enchantments
            var enchantments = EnchantmentManager.GetRating(PropertyInt.LifeResistRating);

            return lifeResistRating + enchantments;
        }

        public float GetLifeResistRatingMod()
        {
            return GetNegativeRatingMod(GetLifeResistRating());
        }

        public int GetDotResistanceRating()
        {
            // get from base properties (monsters)?
            var dotResistRating = DotResistRating ?? 0;

            // additive enchantments
            var enchantments = EnchantmentManager.GetRating(PropertyInt.DotResistRating);

            return dotResistRating + enchantments;
        }

        public int GetNetherResistRating()
        {
            // get from base properties (monsters)?
            var netherResistRating = NetherResistRating ?? 0;

            // additive enchantments
            var enchantments = EnchantmentManager.GetRating(PropertyInt.NetherResistRating);

            // equipment ratings
            var equipment = GetEquippedItemsRatingSumCapped(PropertyInt.GearNetherResist, ACE.Server.Managers.ZoneScaling.ZoneStat.GearCapCdr, 1500);

            return netherResistRating + equipment + enchantments;   // Interlocking is added after the scalar (GetNetherResistRatingMod)
        }

        public float GetNetherResistRatingMod()
        {
            var netherResistRating = GetNetherResistRating();
            var scalar = ServerConfig.nether_resist_rating_scalar.Value;
            var scaledRating = (int)(netherResistRating * scalar);
            // + Interlocking set, on the SCALED rating so the full percent lands (nether_resist_rating_scalar would shrink it)
            scaledRating += GetSetRating(SetLine.NetherResist, scaledRating);
            var allowBug = ServerConfig.allow_negative_rating_curve.Value;
            return GetNegativeRatingMod(scaledRating, allowBug);
        }

        public int GetGearMaxHealth()
        {
            return GetEquippedItemsRatingSumCapped(PropertyInt.GearMaxHealth, ACE.Server.Managers.ZoneScaling.ZoneStat.GearCapLine, 2500);
        }

        public int GetPKDamageRating()
        {
            var pkDamageRating = PKDamageRating ?? 0;

            // additive enchantments?
            var enchantments = EnchantmentManager.GetRating(PropertyInt.PKDamageRating);

            // equipment ratings
            var equipment = GetEquippedItemsRatingSum(PropertyInt.GearPKDamageRating);

            return pkDamageRating + equipment + enchantments;
        }

        public int GetPKDamageResistRating()
        {
            var pkDamageResistRating = PKDamageResistRating ?? 0;

            // additive enchantments?
            var enchantments = EnchantmentManager.GetRating(PropertyInt.PKDamageResistRating);

            // equipment ratings
            var equipment = GetEquippedItemsRatingSum(PropertyInt.GearPKDamageResistRating);

            return pkDamageResistRating + equipment + enchantments;
        }

        public int GetGearPKDamageRating()
        {
            return GetEquippedItemsRatingSum(PropertyInt.GearPKDamageRating);
        }

        public int GetGearPKDamageResistRating()
        {
            return GetEquippedItemsRatingSum(PropertyInt.GearPKDamageResistRating);
        }

        public int GetItemManaReductionRating()
        {
            // only comes from luminance aug?
            var lumAugBonus = 0;

            if (this is Player player)
                lumAugBonus = player.LumAugItemManaUsage;

            return lumAugBonus;
        }

        public int GetManaChargeRating()
        {
            // only comes from luminance aug?
            var lumAugBonus = 0;

            if (this is Player player)
                lumAugBonus = player.LumAugItemManaGain;

            return lumAugBonus;
        }
    }
}
