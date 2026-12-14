using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Managers;
using System;
using System.Linq;
using static Google.Protobuf.Compiler.CodeGeneratorResponse.Types;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        public double? ResistSlash
        {
            get => GetProperty(PropertyFloat.ResistSlash);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.ResistSlash); else SetProperty(PropertyFloat.ResistSlash, value.Value); }
        }

        public double? ResistPierce
        {
            get => GetProperty(PropertyFloat.ResistPierce);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.ResistPierce); else SetProperty(PropertyFloat.ResistPierce, value.Value); }
        }

        public double? ResistBludgeon
        {
            get => GetProperty(PropertyFloat.ResistBludgeon);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.ResistBludgeon); else SetProperty(PropertyFloat.ResistBludgeon, value.Value); }
        }

        public double? ResistFire
        {
            get => GetProperty(PropertyFloat.ResistFire);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.ResistFire); else SetProperty(PropertyFloat.ResistFire, value.Value); }
        }

        public double? ResistCold
        {
            get => GetProperty(PropertyFloat.ResistCold);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.ResistCold); else SetProperty(PropertyFloat.ResistCold, value.Value); }
        }

        public double? ResistAcid
        {
            get => GetProperty(PropertyFloat.ResistAcid);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.ResistAcid); else SetProperty(PropertyFloat.ResistAcid, value.Value); }
        }

        public double? ResistElectric
        {
            get => GetProperty(PropertyFloat.ResistElectric);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.ResistElectric); else SetProperty(PropertyFloat.ResistElectric, value.Value); }
        }

        public double? ResistHealthDrain
        {
            get => GetProperty(PropertyFloat.ResistHealthDrain);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.ResistHealthDrain); else SetProperty(PropertyFloat.ResistHealthDrain, value.Value); }
        }

        public double? ResistHealthBoost
        {
            get => GetProperty(PropertyFloat.ResistHealthBoost);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.ResistHealthBoost); else SetProperty(PropertyFloat.ResistHealthBoost, value.Value); }
        }

        public double? ResistStaminaDrain
        {
            get => GetProperty(PropertyFloat.ResistStaminaDrain);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.ResistStaminaDrain); else SetProperty(PropertyFloat.ResistStaminaDrain, value.Value); }
        }

        public double? ResistStaminaBoost
        {
            get => GetProperty(PropertyFloat.ResistStaminaBoost);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.ResistStaminaBoost); else SetProperty(PropertyFloat.ResistStaminaBoost, value.Value); }
        }

        public double? ResistManaDrain
        {
            get => GetProperty(PropertyFloat.ResistManaDrain);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.ResistManaDrain); else SetProperty(PropertyFloat.ResistManaDrain, value.Value); }
        }

        public double? ResistManaBoost
        {
            get => GetProperty(PropertyFloat.ResistManaBoost);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.ResistManaBoost); else SetProperty(PropertyFloat.ResistManaBoost, value.Value); }
        }

        public double? ResistNether
        {
            get => GetProperty(PropertyFloat.ResistNether);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.ResistNether); else SetProperty(PropertyFloat.ResistNether, value.Value); }
        }

        public bool NonProjectileMagicImmune
        {
            get => GetProperty(PropertyBool.NonProjectileMagicImmune) ?? false;
            set { if (!value) RemoveProperty(PropertyBool.NonProjectileMagicImmune); else SetProperty(PropertyBool.NonProjectileMagicImmune, value); }
        }

        public virtual float GetResistanceMod(DamageType damageType, WorldObject attacker, WorldObject weapon, float weaponResistanceMod = 1.0f)
        {
            var ignoreMagicResist = (weapon?.IgnoreMagicResist ?? false) || (attacker?.IgnoreMagicResist ?? false);

            // hollow weapons also ignore player natural resistances
            if (ignoreMagicResist)
            {
                if (!(attacker is Player) || !(this is Player) || ServerConfig.ignore_magic_resist_pvp_scalar.Value == 1.0)
                    return weaponResistanceMod;
            }

            // TODO(Ruggan): When rolled out, use the new curve exclusively.
            float newCurvePct = (float)Math.Clamp(GetProperty(PropertyFloat.LifeAugNewCurveAmount) ?? ServerConfig.new_life_aug_curve_pct.Value, 0.0, 1.0);
            float protModOld = EnchantmentManager.GetProtectionResistanceMod(damageType);
            float protModNew = EnchantmentManager.GetProtectionResistanceModNew(damageType);
            float protMod = protModOld + ((protModNew - protModOld) * newCurvePct);

            // Zone Control aug curves (owner 2026-10-02): a curves-on tier's monster (or its spell) hitting a player - the
            // protection at each spell's base strength x (1 - the tier's life curve) replaces the game's aug bonus
            if (this is Player curvePlayer && Creature.ZoneAugCurveProfile(attacker) is ACE.Server.Managers.ZoneScaling.EvaluatedProfile curveProfile)
                protMod = Creature.ZoneProtectionMod(curvePlayer, damageType, curveProfile);

            var vulnMod = EnchantmentManager.GetVulnerabilityResistanceMod(damageType);

            // Debuff compression (owner 2026-10-04, Creature_DebuffCompression.cs): on a T11+ monster the vuln leaves the resist
            // slot - the weapon's rend runs alone below - and comes back as a capped, life-aug-ramped bonus (x (1 + vuln)) at the
            // end, so it STACKS on rend. Replaces the retail-vuln compression block right below for these monsters - so the per-weenie
            // VulnCapOverride / VulnEffectivenessOverride and the zone vuln_cap / zc_vuln_* compression no longer apply to them.
            var debuffCompressed = ZcDebuffCompressed;
            var zcVulnBonus = 0f;
            if (debuffCompressed)
            {
                var zcBonus = GetZcDebuffBonus(damageType, false);
                zcVulnBonus = zcBonus.Vuln + zcBonus.Dot;   // the nether DoT bonus adds to the vuln's (owner 2026-10-04)
                vulnMod = 1.0f;
            }

            // Zone Scaler: resolve the winning zone profile for this monster once (null for players/exempt/non-endgame/
            // no-match). Consumers below prefer a profile-defined stat over the global zc_* setting. Global profile is
            // seeded DISABLED, so with no authored scope this is null and behavior is unchanged.
            var zoneProfile = ACE.Server.Managers.ZoneControl.ZoneControlManager.ResolveForCreature(this as Creature);

            // v11+ monster vuln-defense: compress the vuln (Imperil) multiplier so stacked vulns can't produce
            // absurd damage against endgame mobs. Only the vuln enchantment bonus is touched here (before the
            // weaponResistanceMod max below), so base damage, offensive augs, and weapon rending are unaffected.
            // Player defenders never hit this (the !(this is Player) check). Gate is the monster's instance
            // Variation (same convention as the v11+ percent-HP offense system) -> auto-applies to all v11+ mobs.
            if (vulnMod > 1.0f && ServerConfig.zc_vuln_enabled.Value && !(this is Player)
                && ((zoneProfile != null && zoneProfile.Has(ACE.Server.Managers.ZoneScaling.ZoneStat.VulnCap))
                    || (ServerConfig.zc_combat_rules_enabled.Value
                        && ACE.Server.Managers.VariationManager.GetEffectiveEndgameVariation(this) >= ACE.Server.Managers.VariationManager.EndgameGate(ServerConfig.zc_vuln_min_variation.Value))))
            {
                var vulnEff = GetProperty(PropertyFloat.VulnEffectivenessOverride) ?? ServerConfig.zc_vuln_effectiveness.Value;
                var vulnCap = GetProperty(PropertyFloat.VulnCapOverride) ?? ServerConfig.zc_vuln_cap.Value;
                if (zoneProfile != null && zoneProfile.Has(ACE.Server.Managers.ZoneScaling.ZoneStat.VulnCap))
                    vulnCap = zoneProfile.Get(ACE.Server.Managers.ZoneScaling.ZoneStat.VulnCap);

                // diminishing curve: only a fraction of the vuln bonus lands, then clamp to the cap
                vulnMod = 1.0f + (vulnMod - 1.0f) * (float)vulnEff;
                if (vulnMod > vulnCap)
                    vulnMod = (float)vulnCap;
                if (vulnMod < 1.0f)
                    vulnMod = 1.0f;
            }

            var naturalResistMod = GetNaturalResistance(damageType);

            // protection mod becomes either life protection or natural resistance,
            // whichever is more powerful (more powerful = lower value here)
            if (protMod > naturalResistMod)
                protMod = naturalResistMod;

            // does this stack with natural resistance?
            if (this is Player player)
            {
                var resistAug = player.GetAugmentationResistance(damageType);
                if (resistAug > 0)
                {
                    var augFactor = Math.Min(1.0f, resistAug * 0.1f);
                    protMod *= 1.0f - augFactor;
                }
            }

            // vulnerability mod becomes either life vuln or weapon resistance mod,
            // whichever is more powerful
            if (vulnMod < weaponResistanceMod)
                vulnMod = weaponResistanceMod;

            if (ignoreMagicResist)
            {
                // convert to additive space
                var addProt = -ModToRating(protMod);
                var addVuln = ModToRating(vulnMod);

                // scale
                addProt = IgnoreMagicResistScaled(addProt);
                addVuln = IgnoreMagicResistScaled(addVuln);

                protMod = GetNegativeRatingMod(addProt);
                vulnMod = GetPositiveRatingMod(addVuln);
            }

            var resistMod = protMod * vulnMod;

            // debuff compression: the vuln's capped bonus, on top of rend (every damage path that reads this method)
            if (debuffCompressed && zcVulnBonus > 0f)
                resistMod *= 1.0f + zcVulnBonus;

            // v11+ monster damage-taken mitigation: scale ALL incoming damage against endgame mobs by a flat factor so they are
            // hard to kill via mitigation (not evasion). Applied after armor/resist, so it is rending-proof. Bosses (IsEmpowerSource)
            // take even less. Player defenders never hit this (the !(this is Player) check). Gated by zc_combat_rules_enabled.
            // The zone damage_taken_mult stat that used to override this was REMOVED 2026-08-03 (owner):
            // redundant with damage_resist_rating.
            if (ServerConfig.zc_mob_dmg_taken_enabled.Value && !(this is Player)
                && ServerConfig.zc_combat_rules_enabled.Value
                && ACE.Server.Managers.VariationManager.GetEffectiveEndgameVariation(this) >= ACE.Server.Managers.VariationManager.EndgameGate(ServerConfig.zc_mob_dmg_taken_min_variation.Value))
            {
                var dmgMult = GetProperty(PropertyFloat.MobDmgTakenOverride) ?? ServerConfig.zc_mob_dmg_taken_mult.Value;

                if (GetProperty(PropertyBool.IsEmpowerSource) == true)
                    dmgMult *= ServerConfig.zc_mob_dmg_taken_boss_mult.Value;

                // Math.Clamp throws when min > max: a floor typed above 1 (or not finite) must not throw on every hit
                var dmgFloor = ServerConfig.zc_mob_dmg_taken_floor.Value;
                if (!double.IsFinite(dmgMult)) dmgMult = 1.0;   // a bad override or setting leaves damage unchanged, never NaN
                dmgMult = Math.Clamp(dmgMult, double.IsFinite(dmgFloor) ? Math.Clamp(dmgFloor, 0.0, 1.0) : 0.0, 1.0);

                resistMod *= (float)dmgMult;
            }

            // Per-monster ELEMENTAL WEAKNESS: if the incoming damage type is in the mob's weakness mask, multiply the
            // (post-mitigation) resistance mod so the right element does proportionally more. Independent of zone
            // scaling; a relative reward that stays meaningful even against heavily-mitigated endgame mobs. Unset
            // mask => no-op, so this changes nothing for existing mobs. Players never carry it.
            if (!(this is Player))
            {
                var weakMask = GetProperty(PropertyInt.ElementalWeaknessMask);
                if (weakMask.HasValue && weakMask.Value != 0 && ((DamageType)weakMask.Value & damageType) != 0)
                {
                    var weakFactor = GetProperty(PropertyFloat.ElementalWeaknessFactor) ?? ServerConfig.elemental_weakness_default_factor.Value;
                    if (weakFactor > 0)
                        resistMod *= (float)weakFactor;
                }
            }

            return resistMod;
        }

        public virtual float GetNaturalResistance(DamageType damageType)
        {
            // overridden for players
            return 1.0f;
        }

        /// <summary>Zone Control: a governed monster's zone profile can REPLACE a creature-level multiplier
        /// (resists / armor-vs-type). Returns the fallback when unprofiled — players and exempt mobs always
        /// resolve null, so this is a no-op for them. Tiered Colosseum arena monsters keep their own retail
        /// values while tiered_dungeon_retail_resists is on: read from the weenie itself, because a zone can also
        /// stamp the property onto the monster at spawn (prop <zone> float ResistFire ...).</summary>
        private double ZoneStatOr(string statKey, PropertyFloat property, double fallback)
        {
            if (ACE.Server.Managers.TieredDungeons.TieredDungeonRegistry.UsesRetailResists(this))
            {
                var weenie = ACE.Database.DatabaseManager.World.GetCachedWeenie(WeenieClassId);
                return weenie?.PropertiesFloat != null && weenie.PropertiesFloat.TryGetValue(property, out var retail) ? retail : 1.0;
            }
            var zp = ACE.Server.Managers.ZoneControl.ZoneControlManager.ResolveForCreature(this as Creature);
            return zp != null && zp.Has(statKey) ? zp.Get(statKey) : fallback;
        }

        public double GetArmorVsType(DamageType damageType)
        {
            switch (damageType)
            {
                case DamageType.Slash:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ArmorVsSlash, PropertyFloat.ArmorModVsSlash, GetProperty(PropertyFloat.ArmorModVsSlash) ?? 1.0f);
                case DamageType.Pierce:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ArmorVsPierce, PropertyFloat.ArmorModVsPierce, GetProperty(PropertyFloat.ArmorModVsPierce) ?? 1.0f);
                case DamageType.Bludgeon:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ArmorVsBludgeon, PropertyFloat.ArmorModVsBludgeon, GetProperty(PropertyFloat.ArmorModVsBludgeon) ?? 1.0f);
                case DamageType.Fire:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ArmorVsFire, PropertyFloat.ArmorModVsFire, GetProperty(PropertyFloat.ArmorModVsFire) ?? 1.0f);
                case DamageType.Cold:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ArmorVsCold, PropertyFloat.ArmorModVsCold, GetProperty(PropertyFloat.ArmorModVsCold) ?? 1.0f);
                case DamageType.Acid:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ArmorVsAcid, PropertyFloat.ArmorModVsAcid, GetProperty(PropertyFloat.ArmorModVsAcid) ?? 1.0f);
                case DamageType.Electric:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ArmorVsElectric, PropertyFloat.ArmorModVsElectric, GetProperty(PropertyFloat.ArmorModVsElectric) ?? 1.0f);
                case DamageType.Nether:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ArmorVsNether, PropertyFloat.ArmorModVsNether, GetProperty(PropertyFloat.ArmorModVsNether) ?? 1.0f);
                default:
                    return 1.0f;
            }
        }

        /// <summary>The creature-level resist multiplier for a type: the zone's value over the weenie's (1.0 neutral).</summary>
        private double GetResistMult(DamageType damageType)
        {
            switch (damageType)
            {
                case DamageType.Slash:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ResistSlash, PropertyFloat.ResistSlash, ResistSlash ?? 1.0);
                case DamageType.Pierce:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ResistPierce, PropertyFloat.ResistPierce, ResistPierce ?? 1.0);
                case DamageType.Bludgeon:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ResistBludgeon, PropertyFloat.ResistBludgeon, ResistBludgeon ?? 1.0);
                case DamageType.Fire:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ResistFire, PropertyFloat.ResistFire, ResistFire ?? 1.0);
                case DamageType.Cold:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ResistCold, PropertyFloat.ResistCold, ResistCold ?? 1.0);
                case DamageType.Acid:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ResistAcid, PropertyFloat.ResistAcid, ResistAcid ?? 1.0);
                case DamageType.Electric:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ResistElectric, PropertyFloat.ResistElectric, ResistElectric ?? 1.0);
                case DamageType.Nether:
                    return ZoneStatOr(ACE.Server.Managers.ZoneScaling.ZoneStat.ResistNether, PropertyFloat.ResistNether, ResistNether ?? 1.0);
                default:
                    return 1.0;
            }
        }

        /// <summary>
        /// The element(s) this monster is weakest to, as a mask; Undef when all are equal. Reads the monster's own numbers -
        /// zone resists and armor-vs-type over its weenie's, plus its weakness mask - with no attacker, so a vuln on it or the
        /// player's rend cannot change the answer (which is why this is not DamageEvent.GetWeakestElement).
        /// </summary>
        public DamageType GetWeakestElements()
        {
            var order = ACE.Server.Managers.ZoneControl.ZoneSlayerPool.ElementOrder;
            var resist = new double[order.Count];
            var armorVs = new double[order.Count];
            for (var i = 0; i < order.Count; i++)
            {
                resist[i] = GetResistMult(order[i]);
                armorVs[i] = GetArmorVsType(order[i]);
            }

            var zone = ACE.Server.Managers.ZoneControl.ZoneControlManager.ResolveForCreature(this);
            var baseArmor = zone != null && zone.Has(ACE.Server.Managers.ZoneScaling.ZoneStat.ArmorLevel)
                ? zone.Get(ACE.Server.Managers.ZoneScaling.ZoneStat.ArmorLevel)
                : Biota.PropertiesBodyPart != null && Biota.PropertiesBodyPart.Count > 0
                    ? Biota.PropertiesBodyPart.Values.Average(bp => bp.BaseArmor)
                    : ArmorLevel ?? 0;

            var weakMask = (DamageType)(GetProperty(PropertyInt.ElementalWeaknessMask) ?? 0);
            var weakFactor = GetProperty(PropertyFloat.ElementalWeaknessFactor) ?? ServerConfig.elemental_weakness_default_factor.Value;

            return ACE.Server.Managers.ZoneControl.ZoneSlayerPool.WeakestElements(resist, weakMask, weakFactor, armorVs, baseArmor);
        }

        public double GetResistanceMod(ResistanceType resistance, WorldObject attacker = null, WorldObject weapon = null, float weaponResistanceMod = 1.0f)
        {
            switch (resistance)
            {
                case ResistanceType.Slash:
                    return GetResistMult(DamageType.Slash) * GetResistanceMod(DamageType.Slash, attacker, weapon, weaponResistanceMod);
                case ResistanceType.Pierce:
                    return GetResistMult(DamageType.Pierce) * GetResistanceMod(DamageType.Pierce, attacker, weapon, weaponResistanceMod);
                case ResistanceType.Bludgeon:
                    return GetResistMult(DamageType.Bludgeon) * GetResistanceMod(DamageType.Bludgeon, attacker, weapon, weaponResistanceMod);
                case ResistanceType.Fire:
                    return GetResistMult(DamageType.Fire) * GetResistanceMod(DamageType.Fire, attacker, weapon, weaponResistanceMod);
                case ResistanceType.Cold:
                    return GetResistMult(DamageType.Cold) * GetResistanceMod(DamageType.Cold, attacker, weapon, weaponResistanceMod);
                case ResistanceType.Acid:
                    return GetResistMult(DamageType.Acid) * GetResistanceMod(DamageType.Acid, attacker, weapon, weaponResistanceMod);
                case ResistanceType.Electric:
                    return GetResistMult(DamageType.Electric) * GetResistanceMod(DamageType.Electric, attacker, weapon, weaponResistanceMod);
                case ResistanceType.Nether:
                    return GetResistMult(DamageType.Nether) * GetResistanceMod(DamageType.Nether, attacker, weapon, weaponResistanceMod) * GetNetherResistRatingMod();
                case ResistanceType.HealthBoost:
                    return (ResistHealthBoost ?? 1.0) * GetHealingRatingMod();
                case ResistanceType.HealthDrain:
                    return (ResistHealthDrain ?? 1.0) * GetNaturalResistance(DamageType.Health) * GetLifeResistRatingMod();
                case ResistanceType.StaminaBoost:
                    return (ResistStaminaBoost ?? 1.0) * GetHealingRatingMod();     // does healing rating affect these?
                case ResistanceType.StaminaDrain:
                    return (ResistStaminaDrain ?? 1.0) * GetNaturalResistance(DamageType.Stamina);
                case ResistanceType.ManaBoost:
                    return (ResistManaBoost ?? 1.0) * GetHealingRatingMod();
                case ResistanceType.ManaDrain:
                    return (ResistManaDrain ?? 1.0) * GetNaturalResistance(DamageType.Mana);
                default:
                    return 1.0;
            }
        }

        public double? HealthRate
        {
            get => GetProperty(PropertyFloat.HealthRate);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.HealthRate); else SetProperty(PropertyFloat.HealthRate, value.Value); }
        }

        public double? StaminaRate
        {
            get => GetProperty(PropertyFloat.StaminaRate);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.StaminaRate); else SetProperty(PropertyFloat.StaminaRate, value.Value); }
        }

        public double ResistSlashMod => (ResistSlash ?? 1.0) * EnchantmentManager.GetResistanceMod(DamageType.Slash);
        public double ResistPierceMod => (ResistPierce ?? 1.0) * EnchantmentManager.GetResistanceMod(DamageType.Pierce);
        public double ResistBludgeonMod => (ResistBludgeon ?? 1.0) * EnchantmentManager.GetResistanceMod(DamageType.Bludgeon);
        public double ResistFireMod => (ResistFire ?? 1.0) * EnchantmentManager.GetResistanceMod(DamageType.Fire);
        public double ResistColdMod => (ResistCold ?? 1.0) * EnchantmentManager.GetResistanceMod(DamageType.Cold);
        public double ResistAcidMod => (ResistAcid ?? 1.0) * EnchantmentManager.GetResistanceMod(DamageType.Acid);
        public double ResistElectricMod => (ResistElectric ?? 1.0) * EnchantmentManager.GetResistanceMod(DamageType.Electric);
        public double ResistNetherMod => (ResistNether ?? 1.0) * EnchantmentManager.GetResistanceMod(DamageType.Nether) * GetNetherResistRatingMod();

        public bool NoCorpse
        {
            get => GetProperty(PropertyBool.NoCorpse) ?? false;
            set { if (!value) RemoveProperty(PropertyBool.NoCorpse); else SetProperty(PropertyBool.NoCorpse, value); }
        }

        public bool TreasureCorpse
        {
            get => GetProperty(PropertyBool.TreasureCorpse) ?? false;
            set { if (!value) RemoveProperty(PropertyBool.TreasureCorpse); else SetProperty(PropertyBool.TreasureCorpse, value); }
        }

        public uint? DeathTreasureType
        {
            get => GetProperty(PropertyDataId.DeathTreasureType);
            set { if (!value.HasValue) RemoveProperty(PropertyDataId.DeathTreasureType); else SetProperty(PropertyDataId.DeathTreasureType, value.Value); }
        }

        public int? LuminanceAward
        {
            get => GetProperty(PropertyInt.LuminanceAward);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.LuminanceAward); else SetProperty(PropertyInt.LuminanceAward, value.Value); }
        }

        public bool AiImmobile
        {
            get => GetProperty(PropertyBool.AiImmobile) ?? false;
            set { if (!value) RemoveProperty(PropertyBool.AiImmobile); else SetProperty(PropertyBool.AiImmobile, value); }
        }

        public int? Overpower
        {
            get => GetProperty(PropertyInt.Overpower);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.Overpower); else SetProperty(PropertyInt.Overpower, value.Value); }
        }

        public int? OverpowerResist
        {
            get => GetProperty(PropertyInt.OverpowerResist);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.OverpowerResist); else SetProperty(PropertyInt.OverpowerResist, value.Value); }
        }

        public string KillQuest
        {
            get => GetProperty(PropertyString.KillQuest);
            set { if (value == null) RemoveProperty(PropertyString.KillQuest); else SetProperty(PropertyString.KillQuest, value); }
        }

        public string KillQuest2
        {
            get => GetProperty(PropertyString.KillQuest2);
            set { if (value == null) RemoveProperty(PropertyString.KillQuest2); else SetProperty(PropertyString.KillQuest2, value); }
        }

        public string KillQuest3
        {
            get => GetProperty(PropertyString.KillQuest3);
            set { if (value == null) RemoveProperty(PropertyString.KillQuest3); else SetProperty(PropertyString.KillQuest3, value); }
        }

        public FactionBits? Faction1Bits
        {
            get => (FactionBits?)GetProperty(PropertyInt.Faction1Bits);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.Faction1Bits); else SetProperty(PropertyInt.Faction1Bits, (int)value); }
        }

        public int? Faction2Bits
        {
            get => GetProperty(PropertyInt.Faction2Bits);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.Faction2Bits); else SetProperty(PropertyInt.Faction2Bits, value.Value); }
        }

        public int? Faction3Bits
        {
            get => GetProperty(PropertyInt.Faction3Bits);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.Faction3Bits); else SetProperty(PropertyInt.Faction3Bits, value.Value); }
        }

        public int? Hatred1Bits
        {
            get => GetProperty(PropertyInt.Hatred1Bits);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.Hatred1Bits); else SetProperty(PropertyInt.Hatred1Bits, value.Value); }
        }

        public int? Hatred2Bits
        {
            get => GetProperty(PropertyInt.Hatred2Bits);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.Hatred2Bits); else SetProperty(PropertyInt.Hatred2Bits, value.Value); }
        }

        public int? Hatred3Bits
        {
            get => GetProperty(PropertyInt.Hatred3Bits);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.Hatred3Bits); else SetProperty(PropertyInt.Hatred3Bits, value.Value); }
        }

        public int? SocietyRankCelhan
        {
            get => GetProperty(PropertyInt.SocietyRankCelhan);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.SocietyRankCelhan); else SetProperty(PropertyInt.SocietyRankCelhan, value.Value); }
        }

        public int? SocietyRankEldweb
        {
            get => GetProperty(PropertyInt.SocietyRankEldweb);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.SocietyRankEldweb); else SetProperty(PropertyInt.SocietyRankEldweb, value.Value); }
        }

        public int? SocietyRankRadblo
        {
            get => GetProperty(PropertyInt.SocietyRankRadblo);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.SocietyRankRadblo); else SetProperty(PropertyInt.SocietyRankRadblo, value.Value); }
        }

        public long? LuminanceAugmentCreatureCount
        {
            get => GetProperty(PropertyInt64.LumAugCreatureCount) ?? 0;
            set { if (!value.HasValue) RemoveProperty(PropertyInt64.LumAugCreatureCount); else SetProperty(PropertyInt64.LumAugCreatureCount, value.Value); }
        }

        public long? LuminanceAugmentItemCount
        {
            get => GetProperty(PropertyInt64.LumAugItemCount) ?? 0;
            set { if (!value.HasValue) RemoveProperty(PropertyInt64.LumAugItemCount); else SetProperty(PropertyInt64.LumAugItemCount, value.Value); }
        }

        public long? LuminanceAugmentLifeCount
        {
            get => GetProperty(PropertyInt64.LumAugLifeCount) ?? 0;
            set { if (!value.HasValue) RemoveProperty(PropertyInt64.LumAugLifeCount); else SetProperty(PropertyInt64.LumAugLifeCount, value.Value); }
        }

        // ── Augmentation counts: ONE stat per school (owner 2026-11-22, Triune retire) ─────────────
        //
        // Every augmentation a player has - bought with luminance, earned from kills, from an earned school gem, or moved
        // there from the retired Triune Weave / school charms at login (AugMove) - lives on the LumAug* count. After the move there is no
        // second counter. A character NOT moved yet (the move off, the settings unreadable) still
        // holds the old counter, so it is still added here, as before the retire - nobody's power changes in that window. The
        // move removes the old counters, so for a moved character this adds 0 (never counted twice).
        //
        // Buying with luminance still stops at the cap (EmoteManager.AugmentationCaps); kills and earned gems carry a count
        // past it (T15+). Nothing may ever clamp a LumAug count back to the cap.
        public long EffectiveCreatureAugCount => (LuminanceAugmentCreatureCount ?? 0) + UnmovedTriune;

        public long EffectiveItemAugCount => (LuminanceAugmentItemCount ?? 0) + UnmovedTriune;

        public long EffectiveLifeAugCount => (LuminanceAugmentLifeCount ?? 0) + UnmovedTriune;

        /// <summary>
        /// The Effective Creature / Item / Life counts above, read through any property getter - so a character that is offline
        /// (OfflinePlayer.GetProperty) is counted exactly as a loaded one. Same rule: the LumAug count plus an unmoved Triune.
        /// </summary>
        public static (long Creature, long Item, long Life) EffectiveCilCounts(Func<PropertyInt64, long?> get)
        {
            var triune = Math.Max(0, get(PropertyInt64.TriuneWeaveCount) ?? 0);
            return ((get(PropertyInt64.LumAugCreatureCount) ?? 0) + triune,
                    (get(PropertyInt64.LumAugItemCount) ?? 0) + triune,
                    (get(PropertyInt64.LumAugLifeCount) ?? 0) + triune);
        }

        public long EffectiveWarAugCount => (LuminanceAugmentWarCount ?? 0) + Unmoved(PropertyInt64.BattlemagesWrathCharmCount);

        public long EffectiveVoidAugCount => (LuminanceAugmentVoidCount ?? 0) + Unmoved(PropertyInt64.NetherVeilCharmCount);

        public long EffectiveMeleeAugCount => (LuminanceAugmentMeleeCount ?? 0) + Unmoved(PropertyInt64.CrashingSteelCharmCount);

        public long EffectiveMissileAugCount => (LuminanceAugmentMissileCount ?? 0) + Unmoved(PropertyInt64.TrueShotCharmCount);

        /// <summary>A retired counter still held (not moved yet): 0 for every moved character.</summary>
        private long Unmoved(PropertyInt64 retired) => Math.Max(0, GetProperty(retired) ?? 0);

        private long UnmovedTriune => Unmoved(PropertyInt64.TriuneWeaveCount);

        /// <summary>The luminance cap a school sits on before T15 growth (Creature 6,000; Item / Life / attack schools 4,000).</summary>
        public const long CreatureAugBase = 6000, SchoolAugBase = 4000;

        /// <summary>
        /// "Growth past T15" (owner 2026-11-22, the Triune safety net): the smallest of Creature - 6,000, Item - 4,000 and
        /// Life - 4,000, never below 0. For a character the login move touched while its bought counts sat at the caps this
        /// equals their old Triune Weave; GetInt64ForGate also reads the moved value itself, for one whose counts did not.
        /// </summary>
        public long GrowthPastT15 => Math.Max(0, Math.Min(EffectiveCreatureAugCount - CreatureAugBase,
            Math.Min(EffectiveItemAugCount - SchoolAugBase, EffectiveLifeAugCount - SchoolAugBase)));

        /// <summary>
        /// A gate's read of an Int64 stat (gear WieldRequirement.Int64Stat, quest emote InqInt64Stat, portal checks). The
        /// retired counters read what replaced them - Triune Weave = GrowthPastT15, a school charm = that school past 4,000 -
        /// and never less than the value the login move took (AugMove.MovedOld), so every gate the old counter opened stays
        /// open. A retired counter reads null when the character never held it and has nothing past the caps (as the unset
        /// property did, so a "no quality" test still works); every other property reads as stored.
        /// </summary>
        public long? GetInt64ForGate(PropertyInt64 prop)
        {
            long past;
            switch (prop)
            {
                case PropertyInt64.TriuneWeaveCount: past = GrowthPastT15; break;
                case PropertyInt64.BattlemagesWrathCharmCount: past = Math.Max(0, EffectiveWarAugCount - SchoolAugBase); break;
                case PropertyInt64.NetherVeilCharmCount: past = Math.Max(0, EffectiveVoidAugCount - SchoolAugBase); break;
                case PropertyInt64.CrashingSteelCharmCount: past = Math.Max(0, EffectiveMeleeAugCount - SchoolAugBase); break;
                case PropertyInt64.TrueShotCharmCount: past = Math.Max(0, EffectiveMissileAugCount - SchoolAugBase); break;
                // a school count (T16+ gear is stamped on these) reads as power does: a retired counter still held counts too
                case PropertyInt64.LumAugCreatureCount: return GetProperty(prop).HasValue || UnmovedTriune > 0 ? EffectiveCreatureAugCount : null;
                case PropertyInt64.LumAugItemCount: return GetProperty(prop).HasValue || UnmovedTriune > 0 ? EffectiveItemAugCount : null;
                case PropertyInt64.LumAugLifeCount: return GetProperty(prop).HasValue || UnmovedTriune > 0 ? EffectiveLifeAugCount : null;
                case PropertyInt64.LumAugWarCount: return GetProperty(prop).HasValue || Unmoved(PropertyInt64.BattlemagesWrathCharmCount) > 0 ? EffectiveWarAugCount : null;
                case PropertyInt64.LumAugVoidCount: return GetProperty(prop).HasValue || Unmoved(PropertyInt64.NetherVeilCharmCount) > 0 ? EffectiveVoidAugCount : null;
                case PropertyInt64.LumAugMeleeCount: return GetProperty(prop).HasValue || Unmoved(PropertyInt64.CrashingSteelCharmCount) > 0 ? EffectiveMeleeAugCount : null;
                case PropertyInt64.LumAugMissileCount: return GetProperty(prop).HasValue || Unmoved(PropertyInt64.TrueShotCharmCount) > 0 ? EffectiveMissileAugCount : null;
                default: return GetProperty(prop);
            }
            // a character not moved yet still holds the old counter itself; a moved one that holds it again (set after the move)
            // has both - the power counts both, so the gate adds them too
            var stored = GetProperty(prop);
            var moved = ACE.Server.Managers.ZoneControl.AugMove.MovedOld(this, prop);
            long? held = stored == null && moved == null ? null : Math.Max(0, stored ?? 0) + (moved ?? 0);
            if (held == null && past == 0)
                return null;
            return Math.Max(past, held ?? 0);
        }

        public long? LuminanceAugmentVoidCount
        {
            get => GetProperty(PropertyInt64.LumAugVoidCount) ?? 0;
            set { if (!value.HasValue) RemoveProperty(PropertyInt64.LumAugVoidCount); else SetProperty(PropertyInt64.LumAugVoidCount, value.Value); }
        }

        public long? LuminanceAugmentWarCount
        {
            get => GetProperty(PropertyInt64.LumAugWarCount) ?? 0;
            set { if (!value.HasValue) RemoveProperty(PropertyInt64.LumAugWarCount); else SetProperty(PropertyInt64.LumAugWarCount, value.Value); }
        }

        public long? LuminanceAugmentMeleeCount
        {
            get => GetProperty(PropertyInt64.LumAugMeleeCount) ?? 0;
            set { if (!value.HasValue) RemoveProperty(PropertyInt64.LumAugMeleeCount); else SetProperty(PropertyInt64.LumAugMeleeCount, value.Value); }
        }

        public long? LuminanceAugmentMissileCount
        {
            get => GetProperty(PropertyInt64.LumAugMissileCount) ?? 0;
            set { if (!value.HasValue) RemoveProperty(PropertyInt64.LumAugMissileCount); else SetProperty(PropertyInt64.LumAugMissileCount, value.Value); }
        }

        public long? LuminanceAugmentSummonCount
        {
            get => GetProperty(PropertyInt64.LumAugSummonCount) ?? 0;
            set { if (!value.HasValue) RemoveProperty(PropertyInt64.LumAugSummonCount); else SetProperty(PropertyInt64.LumAugSummonCount, value.Value); }
        }

        public long? LuminanceAugmentMeleeDefenseCount
        {
            get => GetProperty(PropertyInt64.LumAugMeleeDefenseCount) ?? 0;
            set { if (!value.HasValue) RemoveProperty(PropertyInt64.LumAugMeleeDefenseCount); else SetProperty(PropertyInt64.LumAugMeleeDefenseCount, value.Value); }
        }

        public long? LuminanceAugmentMissileDefenseCount
        {
            get => GetProperty(PropertyInt64.LumAugMissileDefenseCount) ?? 0;
            set { if (!value.HasValue) RemoveProperty(PropertyInt64.LumAugMissileDefenseCount); else SetProperty(PropertyInt64.LumAugMissileDefenseCount, value.Value); }
        }

        public long? LuminanceAugmentMagicDefenseCount
        {
            get => GetProperty(PropertyInt64.LumAugMagicDefenseCount) ?? 0;
            set { if (!value.HasValue) RemoveProperty(PropertyInt64.LumAugMagicDefenseCount); else SetProperty(PropertyInt64.LumAugMagicDefenseCount, value.Value); }
        }

        public bool CanEnrage
        {
            get => GetProperty(PropertyBool.CanEnrage) ?? false; // Default to false
            set { if (!value) RemoveProperty(PropertyBool.CanEnrage); else SetProperty(PropertyBool.CanEnrage, value); }
        }

        public bool CanGrapple
        {
            get => GetProperty(PropertyBool.CanGrapple) ?? false; // Default to false
            set { if (!value) RemoveProperty(PropertyBool.CanGrapple); else SetProperty(PropertyBool.CanGrapple, value); }
        }

        public bool CanAOE
        {
            get => GetProperty(PropertyBool.CanAOE) ?? false; // Default to false
            set { if (!value) RemoveProperty(PropertyBool.CanAOE); else SetProperty(PropertyBool.CanAOE, value); }
        }

        public FactionBits Society => Faction1Bits ?? FactionBits.None;
    }
}
