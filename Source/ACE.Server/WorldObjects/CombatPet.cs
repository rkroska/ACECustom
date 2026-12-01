using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;

using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Common;
using ACE.Server.Entity;
using ACE.Server.Managers;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects.Managers;

using log4net;

namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// Summonable monsters combat AI
    /// </summary>
    public partial class CombatPet : Pet
    {
        private static readonly ILog RecallBlockDbgLog = LogManager.GetLogger(typeof(CombatPet));

        /// <summary>
        /// Combat pets override <see cref="HandleFindTarget"/> and bypass the base 5s NextFindTarget gate.
        /// Throttle idle acquisition scans so we do not fight monster MoveTo vs idle follow every tick.
        /// </summary>
        private double nextCombatPetIdleAcquireTargetTime;

        private const double CombatPetIdleAcquireTargetCooldownSec = 0.75;

        private double _nextOwnerFollowResumeTime;

        private WeakReference<PetDevice> _summoningDevice;
        private ObjectGuid _summoningDeviceGuid = ObjectGuid.Invalid;

        /// <summary>
        /// The PetDevice that summoned this CombatPet (best-effort, in-memory).
        /// </summary>
        // Adult values captured at summon; ApplyMaturity derives the current juvenile values from these.
        private int? matureDamageRating, matureDamageResistRating, matureCritRating, matureCritDamageRating, matureCritResistRating, matureCritDamageResistRating;
        private uint matureHealthBase;
        private int matureMutHp;

        /// <summary>Outgoing damage multiplier from maturity (1.0 for an adult). Read by DamageEvent.</summary>
        public float MaturityDamageMult { get; private set; } = 1.0f;
        private float? matureScale;
        private bool maturityCaptured;

        /// <summary>
        /// Must run before Init (which enters the world): records the adult scale, then shrinks and
        /// renames a juvenile so the create packet and physics object already carry the small size.
        /// </summary>
        public void PrepareMaturityForSummon(PetDevice device)
        {
            if (device == null || !ServerConfig.pet_maturity_enabled.Value)
                return;

            // Capture the adult scale before shrinking. A null ObjScale means "1.0", and must be stored
            // as such: leaving it null let Init capture the already-shrunk value as the adult size.
            matureScale = ObjScale ?? 1.0f;
            if (!device.IsJuvenile)
                return;

            ObjScale = (float)((matureScale ?? 1.0f) * device.MaturityScaleMult);
            Name = device.MaturityStageName + " " + (Name ?? "");
        }

        /// <summary>
        /// Sets this pet's ratings, vitality bonus, size and name from its essence's current maturity.
        /// Called once at summon and again on every growth stage while summoned. A grown pet is
        /// healed to full and re-sent to nearby clients so the new size shows immediately.
        /// </summary>
        public void ApplyMaturity(PetDevice device, bool grew)
        {
            if (device == null || !maturityCaptured)
                return;

            var maturityEnabled = ServerConfig.pet_maturity_enabled.Value;
            var strength = maturityEnabled ? device.MaturityStrengthMult : 1.0;
            var scaleMult = maturityEnabled ? device.MaturityScaleMult : 1.0;

            // Half-up, like ScaleRating below: bare Math.Round is banker's rounding, which turns a
            // x0.5 juvenile step on an odd rating into a silent 1-point loss (29 -> 14, not 15).
            int? Scaled(int? v) => v.HasValue ? (int)Math.Round(v.Value * strength, MidpointRounding.AwayFromZero) : null;
            DamageRating = Scaled(matureDamageRating);
            DamageResistRating = Scaled(matureDamageResistRating);
            CritRating = Scaled(matureCritRating);
            CritDamageRating = Scaled(matureCritDamageRating);
            CritResistRating = Scaled(matureCritResistRating);
            CritDamageResistRating = Scaled(matureCritDamageResistRating);

            // Everything is a flat percentage of the adult: max health (base included), outgoing
            // damage, and the ratings above.
            var adultHealth = (double)matureHealthBase + matureMutHp;
            Health.StartingValue = (uint)Math.Max(1, Math.Min(uint.MaxValue, Math.Round(adultHealth * strength, MidpointRounding.AwayFromZero)));
            if (grew)
                Health.Current = Health.MaxValue;
            else if (Health.Current > Health.MaxValue)
                Health.Current = Health.MaxValue;

            MaturityDamageMult = (float)strength;

            var newScale = (float)((matureScale ?? 1.0f) * scaleMult);
            if (Math.Abs((ObjScale ?? 1.0f) - newScale) > 0.001f)
            {
                ObjScale = newScale;
                // Keep the server-side physics body in step with the visual, or reach, collision and
                // cylinder distances stay at the old size until the next summon.
                PhysicsObj?.SetScaleStatic(newScale);
            }

            // Name: "<Owner>'s <Stage> <Creature>" while growing, plain once adult. Strip any previous
            // stage tag first so a grown pet does not stack "Adolescent Whelp".
            var name = StripMaturityStageTag(Name, PetDevice.AllMaturityStageNames());
            if (maturityEnabled && device.IsJuvenile)
            {
                var tag = device.MaturityStageName + " ";
                var idx = name.IndexOf("'s ", StringComparison.Ordinal);
                name = idx >= 0 ? name.Insert(idx + 3, tag) : tag + name;
            }
            Name = name;

            if (grew && CurrentLandblock != null)
            {
                EnqueueBroadcast(new GameMessageUpdateObject(this));
                PlayParticleEffect(PlayScript.LevelUp, Guid);
            }
        }

        /// <summary>
        /// Removes the growth-stage tag ApplyMaturity inserts - and only that. The tag goes straight after
        /// the first "'s " (the owner prefix) or at the very start, so only that position is checked: a stage
        /// word anywhere else ("Gromnie Whelp", or an approved custom name) is part of the name and stays.
        /// Loops so a stacked tag left by older builds ("Adolescent Whelp") is removed as well.
        /// </summary>
        public static string StripMaturityStageTag(string name, IEnumerable<string> stageNames)
        {
            if (string.IsNullOrEmpty(name))
                return "";

            var ownerPrefix = name.IndexOf("'s ", StringComparison.Ordinal);
            var at = ownerPrefix >= 0 ? ownerPrefix + 3 : 0;
            var stages = new List<string>(stageNames ?? Array.Empty<string>());

            bool stripped;
            do
            {
                stripped = false;
                foreach (var stage in stages)
                {
                    var tag = stage + " ";
                    if (name.Length - at >= tag.Length && string.CompareOrdinal(name, at, tag, 0, tag.Length) == 0)
                    {
                        name = name.Remove(at, tag.Length);
                        stripped = true;
                    }
                }
            } while (stripped);

            return name;
        }

        public PetDevice TryGetSummoningDevice()
        {
            if (_summoningDevice == null)
                return null;

            _summoningDevice.TryGetTarget(out var device);
            return device;
        }

        /// <summary>
        /// This pet's bond level for bond scaling by tier (DamageEvent): the summoning essence's bond, read live so bond
        /// gained during a fight counts at once. 0 when bond is off, the essence is gone, or it is not attuned.
        /// </summary>
        public int GetBondLevelForTierScaling()
        {
            if (!ServerConfig.pet_bond_enabled.Value)
                return 0;

            var device = TryGetSummoningDevice();
            if (device == null || !device.IsCombatPetDevice() || !device.IsPetBondAttuned)
                return 0;

            var capRaw = (int)ServerConfig.pet_bond_level_cap.Value;
            var cap = capRaw <= 0 ? int.MaxValue : Math.Max(1, capRaw);
            return Math.Clamp(device.PetBondLevel ?? 0, 0, cap);
        }

        /// <summary>
        /// The GUID of the PetDevice that summoned this CombatPet.
        /// </summary>
        public ObjectGuid SummoningDeviceGuid => _summoningDeviceGuid;

        /// <summary>
        /// Diminishing-returns damage multiplier from summon augs (1.0 = no extra mitigation).
        /// Shared math for spell-projectile and melee/missile paths.
        /// </summary>
        private float GetSummonAugMitigationMultiplier(bool enabled, double maxRedRaw, double scaleRaw)
        {
            if (!enabled)
                return 1.0f;

            var maxRed = (float)maxRedRaw;
            if (maxRed <= 0)
                return 1.0f;

            maxRed = Math.Clamp(maxRed, 0f, 0.999f);

            var scale = scaleRaw;
            if (scale <= 0)
                return 1.0f;

            var aug = LuminanceAugmentSummonCount ?? 0;
            if (aug <= 0)
                return 1.0f;

            var towardCap = 1.0 - Math.Exp(-aug / scale);
            var reduction = maxRed * towardCap;
            return (float)(1.0 - reduction);
        }

        /// <summary>
        /// Diminishing-returns mitigation multiplier from the bond level on the summoning essence.
        /// This is intended to help combat pets keep up with endgame creature damage without changing monster tuning.
        /// </summary>
        private float GetBondMitigationMultiplier(bool enabled, double maxRedRaw, double scaleRaw)
        {
            if (!enabled || !ServerConfig.pet_bond_enabled.Value)
                return 1.0f;

            var maxRed = (float)maxRedRaw;
            if (maxRed <= 0)
                return 1.0f;

            maxRed = Math.Clamp(maxRed, 0f, 0.999f);

            var scale = scaleRaw;
            if (scale <= 0)
                return 1.0f;

            var device = TryGetSummoningDevice();
            if (device == null || !device.IsCombatPetDevice() || !device.IsPetBondAttuned)
                return 1.0f;

            var capRaw = (int)ServerConfig.pet_bond_level_cap.Value;
            var cap = capRaw <= 0 ? int.MaxValue : Math.Max(1, capRaw);

            var bond = device.PetBondLevel ?? 0;
            if (bond < 0)
                bond = 0;
            if (bond > cap)
                bond = cap;

            if (bond <= 0)
                return 1.0f;

            var towardCap = 1.0 - Math.Exp(-bond / scale);
            var reduction = maxRed * towardCap;
            return (float)(1.0 - reduction);
        }

        /// <summary>
        /// Multiplier applied to harmful spell projectile damage (after normal resists/absorb).
        /// Uses <see cref="LuminanceAugmentSummonCount"/> (copied from owner at summon) with diminishing returns; asymptotic cap from ServerConfig.
        /// </summary>
        public float GetSpellProjectileDamageTakenMultiplier()
        {
            return GetSummonAugMitigationMultiplier(
                ServerConfig.pet_combat_summon_aug_spell_mitigation_enabled.Value,
                ServerConfig.pet_combat_summon_aug_spell_mitigation_max.Value,
                ServerConfig.pet_combat_summon_aug_spell_mitigation_scale.Value);
        }

        /// <summary>
        /// Multiplier applied to melee/missile damage computed via <see cref="ACE.Server.Entity.DamageEvent"/> (after armor/resist pipeline).
        /// Independent toggles from spell projectile mitigation.
        /// </summary>
        public float GetPhysicalDamageTakenMultiplier()
        {
            // Multiply independent mitigations: e.g. 30% bond mitigation + 30% aug mitigation => 0.7 * 0.7 = 0.49 (51% total).
            var augMult = GetSummonAugMitigationMultiplier(
                ServerConfig.pet_combat_summon_aug_physical_mitigation_enabled.Value,
                ServerConfig.pet_combat_summon_aug_physical_mitigation_max.Value,
                ServerConfig.pet_combat_summon_aug_physical_mitigation_scale.Value);

            var bondMult = GetBondMitigationMultiplier(
                ServerConfig.pet_bond_physical_mitigation_enabled.Value,
                ServerConfig.pet_bond_physical_mitigation_max.Value,
                ServerConfig.pet_bond_physical_mitigation_scale.Value);

            var globalMult = (float)ServerConfig.pet_combat_physical_damage_taken_multiplier.Value;
            if (globalMult <= 0 || float.IsNaN(globalMult) || float.IsInfinity(globalMult))
                globalMult = 1.0f;

            return augMult * bondMult * globalMult;
        }

        // Store augmentation bonuses directly (not as enchantments)
        private float _itemAugAttackMod = 0f;
        private float _itemAugDefenseMod = 0f;
        private int _itemAugDamageBonus = 0;
        private int _itemAugArmorBonus = 0;
        private float _lifeAugProtectionRating = 0f;

        // Store all imbued effects from PetDevice (gem)
        private ImbuedEffectType _gemImbuedEffects = ImbuedEffectType.Undef;
        
        // Track where we applied imbued effects so we can remove them on resummon
        private WorldObject _previousImbuedTarget = null;
        private ImbuedEffectType _previousImbuedEffects = ImbuedEffectType.Undef;

        /// <summary>Unix time until which owner leash / idle follow recall is suppressed (after taking damage).</summary>
        private double _ownerFollowRecallBlockedUntilUnix;

        // Public getters for debug command
        public float ItemAugAttackMod => _itemAugAttackMod;
        public float ItemAugDefenseMod => _itemAugDefenseMod;
        public int ItemAugDamageBonus => _itemAugDamageBonus;
        public int ItemAugArmorBonus => _itemAugArmorBonus;
        public float LifeAugProtectionRating => _lifeAugProtectionRating;
        public ImbuedEffectType GemImbuedEffects => _gemImbuedEffects;

        public bool PotencyApplied { get; set; }

        /// <summary>
        /// Checks if the pet has a specific imbued effect from the gem
        /// </summary>
        public bool HasGemImbuedEffect(ImbuedEffectType type)
        {
            return _gemImbuedEffects.HasFlag(type);
        }

        /// <summary>
        /// A new biota be created taking all of its values from weenie.
        /// </summary>
        public CombatPet(Weenie weenie, ObjectGuid guid) : base(weenie, guid)
        {
            SetEphemeralValues();
        }

        /// <summary>
        /// Restore a WorldObject from the database.
        /// </summary>
        public CombatPet(Biota biota) : base(biota)
        {
            SetEphemeralValues();
        }

        private void SetEphemeralValues()
        {
            _meleeMotionDpsFactor = 1f;
            RadarBehavior = ACE.Entity.Enum.RadarBehavior.ShowAlways;
        }

        /// <summary>
        /// Per-hit melee damage multiplier so expected melee DPS matches the summon weenie baseline
        /// (accounts for motion-table swing length and attack-frame count). See <see cref="ConfigureMeleeMotionDpsNormalization"/>.
        /// </summary>
        private float _meleeMotionDpsFactor = 1f;

        internal float MeleeMotionDpsFactor => _meleeMotionDpsFactor;

        public override void Destroy(bool raiseNotifyOfDestructionEvent = true, bool fromLandblockUnload = false, bool enqueueDatabaseRemove = true)
        {
            RemoveAiDebugThrottleKeysForCombatPet(Guid.Full);

            // Clean up imbued effects before destroying the pet
            // This ensures effects are removed even if the pet is destroyed without being resummoned
            if (_previousImbuedTarget != null && _previousImbuedEffects != ImbuedEffectType.Undef)
            {
                RemoveImbuedEffectsFromWorldObject(_previousImbuedTarget, _previousImbuedEffects);
                _previousImbuedTarget = null;
                _previousImbuedEffects = ImbuedEffectType.Undef;
            }

            base.Destroy(raiseNotifyOfDestructionEvent, fromLandblockUnload, enqueueDatabaseRemove);
        }

        /// <summary>
        /// Effective luminance spell-duration aug count for the combat pet lifespan bonus (must stay aligned with appraisal).
        /// Used only from <see cref="CombatPet.Init"/> and combat-pet appraisal on <see cref="PetDevice"/>.
        /// </summary>
        internal static long GetLifespanBonusEffectiveDurationAugCount(Player player, long summonAugCount)
        {
            var durationCount = player?.LuminanceAugmentSpellDurationCount ?? 0;
            if (ServerConfig.pet_combat_lifespan_duration_aug_ignore_summon_cap.Value)
                return durationCount;
            return Math.Min(summonAugCount, durationCount);
        }

        public override bool? Init(Player player, PetDevice petDevice)
        {
            // Before Pet.Init -> EnterWorld: weenie defaults are creature/gold on radar; clients never get a later blip update unless we set this now so the create packet includes RadarBlipColor.
            this.RadarColor = ACE.Entity.Enum.RadarColor.Pink;

            var success = base.Init(player, petDevice);

            if (success == null || !success.Value)
                return success;

            // Track which PetDevice summoned this CombatPet for bond XP attribution.
            if (petDevice != null)
            {
                _summoningDeviceGuid = petDevice.Guid;
                _summoningDevice = new WeakReference<PetDevice>(petDevice);
            }

            // Clear cached augmentation and gem imbue state between summons
            // This prevents old values from persisting when resummoning with different augs/gems
            _itemAugAttackMod = 0f;
            _itemAugDefenseMod = 0f;
            _itemAugDamageBonus = 0;
            _itemAugArmorBonus = 0;
            _lifeAugProtectionRating = 0f;
            _gemImbuedEffects = ImbuedEffectType.Undef;
            
            // Remove previously applied imbued effects from the previous target
            if (_previousImbuedTarget != null && _previousImbuedEffects != ImbuedEffectType.Undef)
            {
                RemoveImbuedEffectsFromWorldObject(_previousImbuedTarget, _previousImbuedEffects);
                _previousImbuedTarget = null;
                _previousImbuedEffects = ImbuedEffectType.Undef;
            }

            SetCombatMode(CombatMode.Melee);
            MonsterState = State.Awake;
            IsAwake = true;

            var bondMaxHealthBonus = 0;

            // Copy ratings from the summoning essence (Gear* on PetDevice). Only overwrite each combat rating when
            // that Gear* is present; assigning null would RemoveProperty and wipe the creature weenie defaults.
            if (petDevice != null)
            {
                static int ScaleRating(int value, double multRaw)
                {
                    var mult = multRaw;
                    if (mult <= 0 || double.IsNaN(mult) || double.IsInfinity(mult))
                        mult = 1.0;
                    var scaled = (long)Math.Round(value * mult, MidpointRounding.AwayFromZero);
                    if (scaled > int.MaxValue) return int.MaxValue;
                    if (scaled < int.MinValue) return int.MinValue;
                    return (int)scaled;
                }

                if (petDevice.GearDamage.HasValue)
                    DamageRating = petDevice.GearDamage;
                if (petDevice.GearDamageResist.HasValue)
                    DamageResistRating = petDevice.GearDamageResist;
                if (petDevice.GearCritDamage.HasValue)
                    CritDamageRating = petDevice.GearCritDamage;
                if (petDevice.GearCritDamageResist.HasValue)
                    CritDamageResistRating = petDevice.GearCritDamageResist;
                if (petDevice.GearCrit.HasValue)
                    CritRating = petDevice.GearCrit;
                if (petDevice.GearCritResist.HasValue)
                    CritResistRating = petDevice.GearCritResist;

                // Dynamically evaluate mutated ratings from breeding properties on spawn
                var dmgStep = (int)ServerConfig.pet_breeding_damage_mutation_step.Value;
                var drStep = (int)ServerConfig.pet_breeding_dr_mutation_step.Value;
                var critStep = (int)ServerConfig.pet_breeding_crit_mutation_step.Value;

                var dmgMuts = petDevice.GetProperty(PropertyInt.PetMutDamageCount) ?? ((petDevice.GetProperty(PropertyInt.PetMutDamageRating) ?? 0) / Math.Max(1, dmgStep));
                var drMuts = petDevice.GetProperty(PropertyInt.PetMutDamageResistCount) ?? ((petDevice.GetProperty(PropertyInt.PetMutDamageResistRating) ?? 0) / Math.Max(1, drStep));
                var critMuts = petDevice.GetProperty(PropertyInt.PetMutCritCount) ?? ((petDevice.GetProperty(PropertyInt.PetMutCritRating) ?? 0) / Math.Max(1, critStep));

                var mutDmg = dmgMuts * dmgStep;
                var mutDr = drMuts * drStep;
                var mutCrit = critMuts * critStep;
                var mutCritDmg = (int)Math.Round(mutDmg * 0.8);
                var mutCritResist = (int)Math.Round(mutDr * 0.8);
                var mutCritDmgResist = (int)Math.Round(mutDr * 0.6);

                if (mutDmg > 0) DamageRating = (DamageRating ?? 0) + mutDmg;
                if (mutDr > 0) DamageResistRating = (DamageResistRating ?? 0) + mutDr;
                if (mutCrit > 0) CritRating = (CritRating ?? 0) + mutCrit;
                if (mutCritDmg > 0) CritDamageRating = (CritDamageRating ?? 0) + mutCritDmg;
                if (mutCritResist > 0) CritResistRating = (CritResistRating ?? 0) + mutCritResist;
                if (mutCritDmgResist > 0) CritDamageResistRating = (CritDamageResistRating ?? 0) + mutCritDmgResist;


                if (ServerConfig.pet_bond_enabled.Value && petDevice.IsCombatPetDevice() && petDevice.IsPetBondAttuned)
                {
                    var capRaw = (int)ServerConfig.pet_bond_level_cap.Value;
                    var cap = capRaw <= 0 ? int.MaxValue : Math.Max(1, capRaw);

                    var bondLevel = petDevice.PetBondLevel ?? 0;
                    if (bondLevel < 0)
                        bondLevel = 0;
                    if (bondLevel > cap)
                        bondLevel = cap;

                    PetDevice.GetBondCombatStatBonuses(bondLevel, cap, out var bondDr, out var bondCdr, out var bondD, out var bondCd, out bondMaxHealthBonus);

                    DamageResistRating = (DamageResistRating ?? 0) + bondDr;
                    CritDamageResistRating = (CritDamageResistRating ?? 0) + bondCdr;
                    DamageRating = (DamageRating ?? 0) + bondD;
                    CritDamageRating = (CritDamageRating ?? 0) + bondCd;
                }

                // Apply configurable rating multipliers at summon-time so tuning can be done live via /modifydouble + resummon.
                if (DamageRating.HasValue)
                    DamageRating = ScaleRating(DamageRating.Value, ServerConfig.pet_combat_rating_mult_damage.Value);
                if (DamageResistRating.HasValue)
                    DamageResistRating = ScaleRating(DamageResistRating.Value, ServerConfig.pet_combat_rating_mult_damage_resist.Value);
                if (CritDamageRating.HasValue)
                    CritDamageRating = ScaleRating(CritDamageRating.Value, ServerConfig.pet_combat_rating_mult_crit_damage.Value);
                if (CritDamageResistRating.HasValue)
                    CritDamageResistRating = ScaleRating(CritDamageResistRating.Value, ServerConfig.pet_combat_rating_mult_crit_damage_resist.Value);
                if (CritRating.HasValue)
                    CritRating = ScaleRating(CritRating.Value, ServerConfig.pet_combat_rating_mult_crit.Value);
                if (CritResistRating.HasValue)
                    CritResistRating = ScaleRating(CritResistRating.Value, ServerConfig.pet_combat_rating_mult_crit_resist.Value);
            }

            // Adult (fully grown) ratings, captured so maturity can rescale them live as the pet grows.
            matureDamageRating = DamageRating;
            matureDamageResistRating = DamageResistRating;
            matureCritRating = CritRating;
            matureCritDamageRating = CritDamageRating;
            matureCritResistRating = CritResistRating;
            matureCritDamageResistRating = CritDamageResistRating;

            // copy augmentation counts from player (for damage scaling)
            // Each non-summon track is capped by summoning aug count: effective = min(summon, owner track).
            // With 0 summoning augs, all of these stay 0.
            var summonAugCount = (long)(player.LuminanceAugmentSummonCount ?? 0);

            LuminanceAugmentSummonCount = summonAugCount;

            // Effective counts, so a growth charm reaches the pet the same way it reaches its owner -
            // the Item and Life tracks below already inherit that way. Still capped by summoning:
            // a charm raises the ceiling the pet can inherit UP TO, it does not bypass the cap.
            LuminanceAugmentMeleeCount = Math.Min(summonAugCount, player.EffectiveMeleeAugCount);
            LuminanceAugmentMissileCount = Math.Min(summonAugCount, player.EffectiveMissileAugCount);
            LuminanceAugmentWarCount = Math.Min(summonAugCount, player.EffectiveWarAugCount);
            LuminanceAugmentVoidCount = Math.Min(summonAugCount, player.EffectiveVoidAugCount);
            // Match Creature_Combat.GetEffectiveDefenseSkill: flat +MeleeD/+MissileD luminance aug counts (capped like other tracks).
            LuminanceAugmentMeleeDefenseCount = Math.Min(summonAugCount, player.LuminanceAugmentMeleeDefenseCount ?? 0);
            LuminanceAugmentMissileDefenseCount = Math.Min(summonAugCount, player.LuminanceAugmentMissileDefenseCount ?? 0);

            // Apply summoning augmentation bonuses: +attributes / +skills scaled by luminance Summon aug count × pet_combat_summon_aug_benefit_multiplier (default 1 = +1 per aug).
            var benefitMult = Math.Clamp(ServerConfig.pet_combat_summon_aug_benefit_multiplier.Value, 0.0, 10.0);
            var augBonusPoints = (int)Math.Round(summonAugCount * benefitMult, MidpointRounding.AwayFromZero);
            if (augBonusPoints > 0)
            {
                // Apply to all 6 attributes (Base and Current via StartingValue).
                var allAttributes = new[]
                {
                    PropertyAttribute.Strength,
                    PropertyAttribute.Endurance,
                    PropertyAttribute.Coordination,
                    PropertyAttribute.Quickness,
                    PropertyAttribute.Focus,
                    PropertyAttribute.Self
                };

                foreach (var attr in allAttributes)
                {
                    var creatureAttr = Attributes[attr];
                    creatureAttr.StartingValue = (uint)(creatureAttr.StartingValue + augBonusPoints);
                }

                foreach (var skill in SkillHelper.ValidSkills)
                {
                    var creatureSkill = GetCreatureSkill(skill);
                    if (creatureSkill != null)
                        creatureSkill.InitLevel = (uint)(creatureSkill.InitLevel + augBonusPoints);
                }
            }

            // Store item augmentation bonuses directly (not as enchantments), capped by summoning aug count.
            var itemAugCount = player.EffectiveItemAugCount;
            var itemAugEffective = Math.Min(summonAugCount, itemAugCount);
            if (itemAugEffective > 0)
            {
                // Calculate weapon attack/defense mod: +0.20 base + (I × scaling factor)
                var itemAugPercentage = GetItemAugPercentageRating(itemAugEffective);
                _itemAugAttackMod = 0.20f + itemAugPercentage;
                _itemAugDefenseMod = 0.20f + itemAugPercentage;

                // Calculate base damage: +20 × (1 + I × scaling factor)
                _itemAugDamageBonus = (int)(20.0f * (1.0f + itemAugPercentage));

                // Synthetic effective AL (armor pipeline only): tunable toward player-like buffed AL without scaling pet offense.
                var legacyArmor = 200.0 + 200.0 * itemAugPercentage;
                var armorMult = Math.Max(0.0, ServerConfig.pet_combat_item_aug_synthetic_armor_multiplier.Value);
                var linearArmor = Math.Max(0.0, ServerConfig.pet_combat_item_aug_synthetic_armor_per_effective_aug.Value) * itemAugEffective;
                var combinedArmor = legacyArmor * armorMult + linearArmor;
                var armorCap = ServerConfig.pet_combat_item_aug_synthetic_armor_max.Value;
                if (armorCap > 0 && combinedArmor > armorCap)
                    combinedArmor = armorCap;

                combinedArmor = Math.Clamp(combinedArmor, 0.0, int.MaxValue);
                _itemAugArmorBonus = (int)Math.Round(combinedArmor);
            }
            // Note: If itemAugEffective is 0, _itemAug* fields remain at 0 (already reset above)

            // Combat pet missile weapons: ensure Split Arrows is disabled so the pet can only attack one target per shot.
            // Split arrows are implemented in Creature_Missile via the weapon's SplitArrows/SplitArrowCount properties.
            var missileWeapon = GetEquippedMissileWeapon();
            if (missileWeapon != null)
            {
                missileWeapon.SplitArrows = false;
                missileWeapon.SplitArrowCount = 0;
                missileWeapon.SplitArrowRange = 0.0;
                missileWeapon.SplitArrowDamageMultiplier = 1.0;
            }

            // Store life augmentation protection rating directly (not as enchantments), capped by summoning aug count.
            var lifeAugCount = player.EffectiveLifeAugCount;
            var lifeAugEffective = Math.Min(summonAugCount, lifeAugCount);
            if (lifeAugEffective > 0)
            {
                // Calculate protection rating using diminishing returns formula
                _lifeAugProtectionRating = GetLifeAugProtectRating(lifeAugEffective);
            }
            // Note: If lifeAugEffective is 0, _lifeAugProtectionRating remains at 0 (already reset above)

            // Apply all imbued effects from PetDevice (gem) to the summon's weapon or body
            // This includes armor rending and all damage-type rending (slash, pierce, bludgeon, fire, cold, acid, electric, nether)
            // Note: Defense imbues (Melee Defense, Missile Defense, Magic Defense) are excluded
            if (petDevice != null)
            {
                var gemImbuedEffects = RecipeManager.GetImbuedEffects(petDevice);
                
                // Exclude defense imbues (Melee Defense, Missile Defense, Magic Defense)
                var excludedDefenseImbues = ImbuedEffectType.MeleeDefense | ImbuedEffectType.MissileDefense | ImbuedEffectType.MagicDefense;
                var filteredImbuedEffects = gemImbuedEffects & ~excludedDefenseImbues;
                
                _gemImbuedEffects = filteredImbuedEffects;

                if (filteredImbuedEffects != ImbuedEffectType.Undef)
                {
                    // Try to apply to weapon first
                    var weapon = GetEquippedMeleeWeapon();
                    WorldObject target = weapon ?? (WorldObject)this;
                    
                    // Apply imbued effects to the weapon or creature
                    ApplyImbuedEffectsToWorldObject(target, filteredImbuedEffects);
                    
                    // Track where we applied effects so we can remove them on resummon
                    _previousImbuedTarget = target;
                    _previousImbuedEffects = filteredImbuedEffects;
                }
                // Note: If filteredImbuedEffects is Undef, _gemImbuedEffects remains Undef (already reset above)
            }

            if (petDevice != null && ServerConfig.pet_apply_capture_source_damage_type.Value)
            {
                var capDtResolved = PetDevice.TryResolveCapturedSourceDamageTypeForCombatPet(petDevice);
                if (capDtResolved.HasValue)
                {
                    var dt = capDtResolved.Value;

                    // Both hands. A capture skin can bring two weapons across, and the pet alternates between
                    // them each swing, so stamping only one left the other on its original element and the pet
                    // hit with two different damage types. forceMainHand because Init runs while the stance is
                    // still NonCombat, where GetEquippedMeleeWeapon() answers for whichever hand is next.
                    var mainHand = GetEquippedMeleeWeapon(forceMainHand: true);
                    var offHand = GetDualWieldWeapon();

                    if (mainHand != null)
                        mainHand.SetProperty(PropertyInt.DamageType, (int)dt);
                    if (offHand != null)
                        offHand.SetProperty(PropertyInt.DamageType, (int)dt);

                    // Genuinely unarmed - no melee weapon and no launcher - so the melee path would fall
                    // through to the creature's own body parts and ignore the captured element entirely.
                    // That is how a "Cold Dire Mattie Essence" ended up hitting for Electric: the Mattekar look
                    // brings no weapons, so the Moar's Electric body parts decided the damage while the name
                    // said Cold. OutgoingDamageTypeOverride is read by Monster_Combat.GetDamageType ahead of
                    // the body-part fallback, so it is what actually carries a captured element onto an
                    // unarmed pet. DamageType is still set for appraisal and any non-melee reader.
                    if (GetEquippedWeapon() == null)
                    {
                        SetProperty(PropertyInt.DamageType, (int)dt);
                        SetProperty(PropertyInt.OutgoingDamageTypeOverride, (int)dt);
                    }
                }
            }

            // are CombatPets supposed to attack monsters that are in the same faction as the pet owner?
            // if not, there are a couple of different approaches to this
            // the easiest way for the code would be to simply set Faction1Bits for the CombatPet to match the pet owner's
            // however, retail pcaps did not contain Faction1Bits for CombatPets

            ConfigureMeleeMotionDpsNormalization();

            // doing this the easiest way for the code here, and just removing during appraisal
            Faction1Bits = player.Faction1Bits;

            if (bondMaxHealthBonus > 0)
                Health.StartingValue = (uint)Math.Min(uint.MaxValue, (ulong)Health.StartingValue + (uint)bondMaxHealthBonus);

            // Vitality follows the same count x step evaluation as the combat ratings, so retuning
            // pet_breeding_vitality_mutation_step rescales existing pets. Legacy devices fall back to the
            // stored bonus, then to a raw Vitality value set before mutation counts existed.
            var vitStep = (int)ServerConfig.pet_breeding_vitality_mutation_step.Value;
            var vitMuts = petDevice.GetProperty(PropertyInt.PetMutVitalityCount)
                ?? ((petDevice.GetProperty(PropertyInt.PetMutVitality)
                     ?? petDevice.GetProperty(PropertyInt.Vitality)
                     ?? 0) / Math.Max(1, vitStep));

            var mutHP = vitMuts * vitStep;
            matureHealthBase = Health.StartingValue;
            matureMutHp = Math.Max(0, mutHP);
            if (!matureScale.HasValue)
                matureScale = ObjScale;
            maturityCaptured = true;

            // Applies the vitality bonus (scaled down for a juvenile), the juvenile size and name.
            ApplyMaturity(petDevice, grew: false);


            // Lifespan vs TimeToRot (stock ACE): WorldObject.IsDecayable() returns false when Lifespan is set, so landblock
            // TimeToRot decay does not run — heartbeat Lifespan drives despawn in that case. Pet templates often duplicate both;
            // extending both keeps TimeToRot meaningful if Lifespan is ever omitted and avoids mismatched DB tuning surprises.
            // Unlimited clears both so neither timer despawns the pet.
            // Lifespan bonus logic runs only here (CombatPet summon Init); appraisal mirrors it on PetDevice only.
            if (ServerConfig.pet_combat_unlimited_lifespan.Value)
            {
                TimeToRot = -1;
                Lifespan = null;
            }
            else
            {
                var perAug = ServerConfig.pet_summon_lifespan_seconds_per_aug.Value;
                var perDurationAug = ServerConfig.pet_combat_lifespan_seconds_per_duration_aug.Value;
                var durationAugEffective = GetLifespanBonusEffectiveDurationAugCount(player, summonAugCount);

                var extraSeconds = 0.0;
                if (summonAugCount > 0 && perAug > 0)
                    extraSeconds += summonAugCount * perAug;
                if (durationAugEffective > 0 && perDurationAug > 0)
                    extraSeconds += durationAugEffective * perDurationAug;

                if (extraSeconds > 0)
                {
                    var bonusRounded = (int)Math.Round(extraSeconds);
                    if (bonusRounded > 0)
                    {
                        var tr = TimeToRot;
                        if (tr.HasValue && tr.Value > 0)
                            TimeToRot = tr.Value + bonusRounded;

                        var ls = Lifespan;
                        if (ls.HasValue && ls.Value > 0)
                        {
                            var sum = (long)ls.Value + bonusRounded;
                            Lifespan = sum > int.MaxValue ? int.MaxValue : (int)sum;
                        }
                    }
                }
            }

            // Ensure pet spawns at full health
            Health.Current = Health.MaxValue;
            Stamina.Current = Stamina.MaxValue;
            Mana.Current = Mana.MaxValue;

            PetPotency.ApplyBodyPartPotencyScaling(this, petDevice);

            return true;
        }

        /// <summary>
        /// When the combat pet deals physical damage (melee, cleave, or missile), arms the same recall/stow block as incoming damage.
        /// When <see cref="ServerConfig.pet_combat_damage_debug_chat"/> is enabled, tells the owner about hits and evades.
        /// </summary>
        internal static void TryNotifyOwnerOutgoingPhysical(CombatPet pet, WorldObject target, float damage, DamageType damageType, string channel, bool evaded = false)
        {
            if (pet != null && !evaded)
            {
                var dealt = (uint)Math.Max(0, Math.Round(damage));
                if (dealt > 0)
                    pet.ApplyOwnerFollowRecallBlockFromDamage(dealt, $"OutgoingPhysical:{channel}");
            }

            if (!ServerConfig.pet_combat_damage_debug_chat.Value || pet == null) return;

            var owner = pet.P_PetOwner;
            if (owner?.Session == null) return;

            var tname = target?.Name ?? "?";

            if (evaded)
            {
                owner.Session.Network.EnqueueSend(new GameMessageSystemChat(
                    $"[Pet] {pet.Name} {channel} evaded by {tname}.", ChatMessageType.System));
                return;
            }

            var dmg = (uint)Math.Max(0, Math.Round(damage));
            if (dmg == 0) return;

            owner.Session.Network.EnqueueSend(new GameMessageSystemChat(
                $"[Pet] {pet.Name} {channel} hit {tname} for {dmg} ({damageType}).", ChatMessageType.System));
        }

        /// <summary>
        /// When <see cref="ServerConfig.pet_combat_damage_debug_chat"/> is enabled, tells the owner the pet took damage from a spell projectile (health only).
        /// </summary>
        internal static void TryNotifyOwnerIncomingSpell(CombatPet pet, WorldObject source, DamageType damageType, uint damage, string spellName)
        {
            if (!ServerConfig.pet_combat_damage_debug_chat.Value || pet == null || damage == 0) return;

            var owner = pet.P_PetOwner;
            if (owner?.Session == null) return;

            var src = source?.Name ?? "?";
            var spell = string.IsNullOrEmpty(spellName) ? "?" : spellName;
            owner.Session.Network.EnqueueSend(new GameMessageSystemChat(
                $"[Pet] {pet.Name} took {damage} {damageType} from {src} ({spell}).", ChatMessageType.System));
        }

        /// <summary>True while <see cref="ServerConfig.pet_combat_recall_block_after_damage_seconds"/> window is active after damage.</summary>
        public bool IsOwnerFollowRecallBlocked()
        {
            var sec = ServerConfig.pet_combat_recall_block_after_damage_seconds.Value;
            if (sec <= 0)
                return false;

            return Time.GetUnixTime() < _ownerFollowRecallBlockedUntilUnix;
        }

        /// <summary>Seconds left in the recall/stow block, or 0 if none.</summary>
        public double GetRecallBlockRemainingSeconds()
        {
            var rem = _ownerFollowRecallBlockedUntilUnix - Time.GetUnixTime();
            return rem > 0 ? rem : 0;
        }

        /// <summary>
        /// Blocks stowing a combat pet by reusing its essence (or a passive essence that would dismiss it) while
        /// <see cref="ServerConfig.pet_combat_recall_block_after_damage_seconds"/> is active. Also delays catch-up follow while still engaged at short range;
        /// does not suppress owner-recall target drop when the owner kites away.
        /// </summary>
        public static bool TryDenyOwnerStowFromRecallBlock(Player player, CombatPet pet, string debugTag)
        {
            if (player?.Session == null || pet == null || !pet.IsOwnerFollowRecallBlocked())
                return false;

            var rem = pet.GetRecallBlockRemainingSeconds();
            var secShow = Math.Max(1, (int)Math.Ceiling(rem));
            player.Session.Network.EnqueueSend(new GameMessageSystemChat(
                $"Your pet was in combat recently; you cannot recall it for about {secShow} more second(s).",
                ChatMessageType.System));
            TraceRecallBlockStatic(pet, debugTag, $"essence_stow_denied remaining~{rem:F1}s");
            return true;
        }

        /// <summary>
        /// Arms owner follow/leash recall suppression after combat pet HP loss or after the pet deals damage (same timer).
        /// Call from <see cref="TakeDamage"/>, spell projectile hits on the pet, and <see cref="TryNotifyOwnerOutgoingPhysical"/>.
        /// </summary>
        public void ApplyOwnerFollowRecallBlockFromDamage(uint dealt, string sourceTag)
        {
            if (dealt == 0)
                return;

            var blockSec = ServerConfig.pet_combat_recall_block_after_damage_seconds.Value;
            if (blockSec > 0)
            {
                var now = Time.GetUnixTime();
                _ownerFollowRecallBlockedUntilUnix = now + blockSec;

                if (ServerConfig.pet_combat_recall_block_debug.Value)
                    TraceRecallBlock(sourceTag, $"armed dealt={dealt} blockSec={blockSec} untilUnix={_ownerFollowRecallBlockedUntilUnix:F0} now={now:F0}");
            }
            else if (ServerConfig.pet_combat_recall_block_debug.Value)
                TraceRecallBlock(sourceTag, $"skipped_recall_block_seconds_is_0 dealt={dealt}");

            TryRefreshCombatEssenceSharedCooldownRingFromDamage();
        }

        /// <summary>
        /// Refreshes the summoning essence SharedCooldown ring after combat (outgoing or incoming damage).
        /// Duration is <see cref="ServerConfig.pet_combat_essence_damage_cooldown_ring_seconds"/> capped by
        /// <see cref="PetDevice.GetEssenceSharedCooldownCapSeconds"/> (essence <see cref="PropertyFloat.CooldownDuration"/> or 45s).
        /// Independent of recall-block duration and of <see cref="ServerConfig.pet_combat_recall_block_device_cooldown_visual"/>.
        /// </summary>
        private void TryRefreshCombatEssenceSharedCooldownRingFromDamage()
        {
            var ringSec = (float)ServerConfig.pet_combat_essence_damage_cooldown_ring_seconds.Value;
            if (ringSec <= 0)
                return;

            var owner = P_PetOwner;
            if (owner?.EnchantmentManager == null || SummoningDeviceGuid == ObjectGuid.Invalid)
                return;

            var device = owner.FindObject(SummoningDeviceGuid.Full, Player.SearchLocations.Everywhere) as PetDevice;
            device ??= TryGetSummoningDevice();
            if (device?.CooldownId == null)
                return;

            var cap = PetDevice.GetEssenceSharedCooldownCapSeconds(device);
            var duration = Math.Min(ringSec, cap);

            if (ServerConfig.pet_combat_recall_block_debug.Value && duration < ringSec)
                TraceRecallBlock("EssenceRingCap", $"ringSec={ringSec} cappedTo={duration:F1}");

            owner.EnchantmentManager.StartOrRefreshItemCooldown(device.Guid.Full, device.CooldownId.Value, duration);
        }

        internal static void TraceRecallBlockStatic(CombatPet pet, string stage, string detail)
        {
            if (pet == null || !ServerConfig.pet_combat_recall_block_debug.Value)
                return;

            pet.TraceRecallBlock(stage, detail);
        }

        private static readonly ConcurrentDictionary<string, double> AiDebugLastLogByKey = new();
        private const double AiDebugThrottleSec = 0.25;

        /// <summary> Drop AI-console throttle rows for this pet GUID so idle-debug maps do not leak after despawn. </summary>
        private static void RemoveAiDebugThrottleKeysForCombatPet(uint petGuidFull)
        {
            var prefix = $"{petGuidFull:X8}:";
            foreach (var key in AiDebugLastLogByKey.Keys.ToArray())
            {
                if (key.StartsWith(prefix, StringComparison.Ordinal))
                    AiDebugLastLogByKey.TryRemove(key, out _);
            }
        }

        internal static bool IsAiDebugConsoleEnabled =>
            ServerConfig.pet_combat_debug_follow_ai_console.Value;

        /// <summary>Movement/follow tick spam is omitted even when AI console debug is on; use target/scan stages instead.</summary>
        private static bool ShouldEmitAiDebugConsoleLine(string stage, string detail)
        {
            switch (stage)
            {
                case "move":
                case "follow":
                case "idle_follow":
                case "aggro":
                    return false;
                case "engaged":
                    if (detail.Contains("action=Movement", StringComparison.Ordinal)
                        || detail.Contains("action=AttackNotReady", StringComparison.Ordinal)
                        || detail.Contains("action=StartTurn", StringComparison.Ordinal)
                        || detail.Contains("action=MissileMovement", StringComparison.Ordinal)
                        || detail.Contains("firstUpdate IsAnimating", StringComparison.Ordinal))
                        return false;
                    return true;
                default:
                    return true;
            }
        }

        /// <summary>Verbose stdout trace when <see cref="ServerConfig.pet_combat_debug_follow_ai_console"/> is TRUE (targeting/leash only; not per-tick movement).</summary>
        internal static void DebugAiConsole(CombatPet pet, string stage, string detail, bool force = false)
        {
            if (pet == null || !IsAiDebugConsoleEnabled)
                return;

            if (!ShouldEmitAiDebugConsoleLine(stage, detail))
                return;

            if (!force)
            {
                var key = $"{pet.Guid.Full:X8}:{stage}";
                var now = Timers.RunningTime;
                if (AiDebugLastLogByKey.TryGetValue(key, out var last) && now - last < AiDebugThrottleSec)
                    return;
                AiDebugLastLogByKey[key] = now;
            }

            Console.WriteLine($"[CombatPetAI] [{stage}] {pet.Name} 0x{pet.Guid.Full:X8} | {detail} | {FormatAiSnapshot(pet)}");
        }

        /// <summary>Legacy one-line helper; logs under stage "follow" (not throttled).</summary>
        internal static void DebugFollowAiConsole(CombatPet pet, string detail) =>
            DebugAiConsole(pet, "follow", detail, force: true);

        internal static string FormatAiSnapshot(CombatPet pet)
        {
            var ownerDist = pet.P_PetOwner != null ? pet.GetCylinderDistance(pet.P_PetOwner) : -1f;
            var atk = pet.AttackTarget as Creature;
            var atkName = atk?.Name ?? "none";
            var atkDist = atk != null ? pet.GetDistanceToTarget() : -1f;
            var recallDefer = pet.ShouldDeferCombatPetTargetAcquisitionForOwnerCatchup();
            var hardLeashDefer = pet.IsBeyondCombatHardLeashFromOwner();
            return
                $"state={pet.MonsterState} awake={pet.IsAwake} moving={pet.IsMoving} turning={pet.IsTurning} anim={pet.IsAnimating} " +
                $"atk={atkName} atkDist={atkDist:F1} ownerDist={ownerDist:F1} recallBlock={pet.IsOwnerFollowRecallBlocked()} recallDefer={recallDefer} hardLeashDefer={hardLeashDefer} " +
                $"curAtk={pet.CurrentAttack} maxRng={pet.MaxRange:F1} emoteBusy={pet.EmoteManager.IsBusy}";
        }

        private void DebugLogNearbyMonsterScan(List<Creature> candidates)
        {
            if (!IsAiDebugConsoleEnabled)
                return;

            var visible = PhysicsObj?.ObjMaint?.GetVisibleTargetsValuesOfTypeCreature();
            if (visible == null)
            {
                DebugAiConsole(this, "scan",
                    $"visible=0 candidates={candidates.Count} (ObjMaint or visible list unavailable)");
                return;
            }

            var leashRadius = (float)ServerConfig.pet_combat_leash_radius_m.Value;
            var leashEnabled = leashRadius > 0;

            var dead = 0;
            var notAttackable = 0;
            var hidden = 0;
            var factionSkip = 0;
            var leashSkip = 0;

            foreach (var creature in visible)
            {
                if (creature.IsDead)
                {
                    dead++;
                    continue;
                }

                if (!creature.Attackable)
                {
                    notAttackable++;
                    continue;
                }

                if (creature.Visibility)
                {
                    hidden++;
                    continue;
                }

                if (SameFaction(creature) && !creature.HasRetaliateTarget(P_PetOwner) && !creature.HasRetaliateTarget(this))
                {
                    factionSkip++;
                    continue;
                }

                if (leashEnabled && !IsCreatureWithinCombatTargetLeash(creature, leashRadius))
                    leashSkip++;
            }

            var nearestName = candidates.Count > 0 ? candidates[0].Name : "n/a";
            var nearestOwnerDist = -1f;
            var nearestPetDist = -1f;
            if (candidates.Count == 0 && leashEnabled && P_PetOwner?.PhysicsObj != null)
            {
                void noteNearest(Creature creature)
                {
                    if (creature.IsDead || !creature.Attackable || creature.Visibility)
                        return;
                    if (SameFaction(creature) && !creature.HasRetaliateTarget(P_PetOwner) && !creature.HasRetaliateTarget(this))
                        return;

                    var petDist = GetCylinderDistance(creature);
                    var ownerDist = creature.GetCylinderDistance(P_PetOwner);
                    if (nearestPetDist < 0 || petDist < nearestPetDist)
                        nearestPetDist = petDist;
                    if (nearestOwnerDist < 0 || ownerDist < nearestOwnerDist)
                        nearestOwnerDist = ownerDist;
                }

                foreach (var creature in visible)
                    noteNearest(creature);

                var ownerVisible = P_PetOwner.PhysicsObj.ObjMaint.GetVisibleTargetsValuesOfTypeCreature();
                if (ownerVisible != null)
                {
                    foreach (var creature in ownerVisible)
                        noteNearest(creature);
                }
            }

            var nearestDistNote = candidates.Count == 0 && nearestPetDist >= 0
                ? $" nearestPet={nearestPetDist:F1}m nearestOwner={nearestOwnerDist:F1}m leash={leashRadius:F0} tether={GetCombatPetOwnerTetherM():F0}"
                : string.Empty;

            DebugAiConsole(this, "scan",
                $"visible={visible.Count} candidates={candidates.Count} filt dead={dead} !atk={notAttackable} hidden={hidden} faction={factionSkip} leash={leashSkip} nearest={nearestName}{nearestDistNote}");
        }

        private void TraceRecallBlock(string sourceTag, string detail)
        {
            if (!ServerConfig.pet_combat_recall_block_debug.Value)
                return;

            var msg =
                $"[PetRecallBlock] {sourceTag}: pet={Name} (0x{Guid.Full:X8}) blockedUntil={_ownerFollowRecallBlockedUntilUnix:F0} now={Time.GetUnixTime():F0} isBlocked={IsOwnerFollowRecallBlocked()} cfgSec={ServerConfig.pet_combat_recall_block_after_damage_seconds.Value} | {detail}";
            RecallBlockDbgLog.Info(msg);
        }

        public override uint TakeDamage(WorldObject source, DamageType damageType, float amount, bool crit = false)
        {
            var dealt = base.TakeDamage(source, damageType, amount, crit);

            // Lethal damage: Creature.TakeDamage calls Die() before returning; CombatPet.Die applies death cooldown on the essence.
            // Do not run recall-block + 5s ring refresh after that — it would replace the death cooldown (same CooldownId/caster).
            if (dealt > 0 && !IsDead)
                ApplyOwnerFollowRecallBlockFromDamage(dealt, "TakeDamage");

            if (dealt > 0 && !IsDead && ServerConfig.pet_combat_damage_debug_chat.Value)
            {
                var owner = P_PetOwner;
                if (owner?.Session != null)
                {
                    var src = source?.Name ?? "periodic effect";
                    owner.Session.Network.EnqueueSend(new GameMessageSystemChat(
                        $"[Pet] {Name} took {dealt} {damageType} from {src}.", ChatMessageType.System));
                }
            }

            return dealt;
        }

        public override void OnMoveComplete(WeenieError status)
        {
            if (IsAiDebugConsoleEnabled)
                DebugAiConsole(this, "move", $"OnMoveComplete status={status}", force: true);

            // Idle follow uses Pet.MoveToObject (not monster chase). Monster OnMoveComplete drops IsMoving on cancel and never retries.
            if (AttackTarget == null && ServerConfig.pet_combat_follow_owner_when_idle.Value)
            {
                if (status != WeenieError.None)
                {
                    // Kiting owner invalidates MoveToObject; SlowTick (~1 Hz) re-issues follow — do not retry here (double cancel).
                    IsMoving = false;
                    return;
                }

                PhysicsObj.CachedVelocity = Vector3.Zero;
                IsMoving = false;

                if (P_PetOwner?.PhysicsObj != null && GetCylinderDistance(P_PetOwner) > PetFollowMinDistance)
                    TryResumeOwnerFollowAfterMoveInterrupt();
                return;
            }

            base.OnMoveComplete(status);
        }

        private void TryResumeOwnerFollowAfterMoveInterrupt()
        {
            if (P_PetOwner?.PhysicsObj == null || AttackTarget != null)
                return;

            if (GetCylinderDistance(P_PetOwner) <= PetFollowMinDistance)
                return;

            if (Timers.RunningTime < _nextOwnerFollowResumeTime)
                return;

            _nextOwnerFollowResumeTime = Timers.RunningTime + 0.5;
            StartFollowPetOwner();
        }

        /// <summary>
        /// True when <paramref name="creature"/> is in the owner's leash bubble.
        /// </summary>
        private bool IsOwnerAdjacentCombatTarget(Creature creature, float leashRadius)
        {
            return leashRadius > 0 && P_PetOwner?.PhysicsObj != null
                && creature.GetCylinderDistance(P_PetOwner) <= leashRadius;
        }

        /// <summary>
        /// Owner-local targets beyond the pet's visual cylinder may still be acquired when the pet is in the owner's leash bubble (run-through spawns).
        /// When the pet has lagged behind, require normal visual range so it does not peel off on ObjMaint ghosts 30m+ away.
        /// </summary>
        private bool CanAcquireTargetBeyondPetVisualRange(Creature creature, float leashRadius)
        {
            if (!IsOwnerAdjacentCombatTarget(creature, leashRadius))
                return false;

            return GetCylinderDistance(P_PetOwner) <= leashRadius;
        }

        /// <summary>
        /// Max distance the pet may be from its owner while acquiring or fighting.
        /// Uses <see cref="ServerConfig.pet_combat_owner_recall_distance_m"/> when set, else <see cref="ServerConfig.pet_combat_leash_radius_m"/>.
        /// </summary>
        internal static float GetCombatPetOwnerTetherM()
        {
            var recall = (float)ServerConfig.pet_combat_owner_recall_distance_m.Value;
            if (recall > 0)
                return recall;

            var leash = (float)ServerConfig.pet_combat_leash_radius_m.Value;
            return leash > 0 ? leash : 0f;
        }

        /// <summary>
        /// True when the pet is farther from its owner than <see cref="GetCombatPetOwnerTetherM"/>.
        /// Matches <see cref="Monster_Tick"/> owner-tether drop; blocks target acquire while catching up.
        /// </summary>
        public bool IsBeyondCombatHardLeashFromOwner()
        {
            var tetherM = GetCombatPetOwnerTetherM();
            if (tetherM <= 0 || P_PetOwner?.PhysicsObj == null)
                return false;

            return GetCylinderDistance(P_PetOwner) > tetherM;
        }

        /// <summary>
        /// Foe is eligible if within <paramref name="leashRadius"/> of the pet or the owner.
        /// Owner proximity uses leash only (not recall tether — tether limits pet-to-owner distance, not how far from you a mob can be).
        /// </summary>
        private bool IsCreatureWithinCombatTargetLeash(Creature creature, float leashRadius)
        {
            if (GetCylinderDistance(creature) <= leashRadius)
                return true;

            return P_PetOwner?.PhysicsObj != null && creature.GetCylinderDistance(P_PetOwner) <= leashRadius;
        }

        /// <summary>
        /// When owner-recall is enabled, do not start or continue local targeting while the pet is still
        /// farther from its owner than the recall distance (same band as <see cref="Monster_Tick"/> uses to drop combat).
        /// Otherwise the pet ping-pongs between monster chase and idle follow every tick.
        /// </summary>
        private bool ShouldDeferCombatPetTargetAcquisitionForOwnerCatchup()
        {
            if (!ServerConfig.pet_combat_follow_owner_when_idle.Value)
                return false;

            var recall = ServerConfig.pet_combat_owner_recall_distance_m.Value;
            if (recall <= 0 || P_PetOwner?.PhysicsObj == null)
                return false;

            return GetCylinderDistance(P_PetOwner) > (float)recall;
        }

        private bool ShouldDeferCombatPetTargetAcquisition()
        {
            if (!IsBeyondCombatHardLeashFromOwner())
                return false;

            var leash = (float)ServerConfig.pet_combat_leash_radius_m.Value;
            if (leash <= 0 || P_PetOwner?.PhysicsObj == null)
                return true;

            // Owner is in a mob pile — allow acquire while pet catches up (owner_recall still drops if kite too far).
            foreach (var creature in P_PetOwner.PhysicsObj.ObjMaint.GetVisibleTargetsValuesOfTypeCreature())
            {
                if (creature == null || creature.IsDead || !creature.Attackable || creature.Visibility)
                    continue;

                if (SameFaction(creature) && !creature.HasRetaliateTarget(P_PetOwner) && !creature.HasRetaliateTarget(this))
                    continue;

                if (creature.GetCylinderDistance(P_PetOwner) <= leash)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Prefer mobs within the owner's leash bubble whenever any exist in the merged candidate set.
        /// Avoids chasing spawns deep on the pet's visibility cylinder while the owner has pulled ahead (the old pet-vs-owner distance gate let those long picks happen once separation exceeded 2× leash).
        /// </summary>
        private List<Creature> PreferOwnerLocalMonstersWhenOwnerNearby(List<Creature> monsters, float leashRadius)
        {
            if (leashRadius <= 0 || P_PetOwner?.PhysicsObj == null || monsters.Count == 0)
                return monsters;

            var ownerLocal = new List<Creature>();
            foreach (var creature in monsters)
            {
                if (creature.GetCylinderDistance(P_PetOwner) <= leashRadius)
                    ownerLocal.Add(creature);
            }

            if (ownerLocal.Count == 0)
                return monsters;

            // Pet lagging behind owner: only keep owner-local mobs the pet can actually reach this tick.
            if (GetCylinderDistance(P_PetOwner) > leashRadius)
            {
                var petReach = new List<Creature>();
                var maxPetRange = Math.Max(leashRadius, (float)Math.Sqrt(VisualAwarenessRangeSq));
                foreach (var creature in ownerLocal)
                {
                    if (GetCylinderDistance(creature) <= maxPetRange)
                        petReach.Add(creature);
                }

                if (petReach.Count > 0)
                    return petReach;
            }

            return ownerLocal;
        }

        private void BumpCombatPetIdleAcquireCooldown()
        {
            nextCombatPetIdleAcquireTargetTime = Timers.RunningTime + CombatPetIdleAcquireTargetCooldownSec;
        }

        public override void HandleFindTarget()
        {
            var creature = AttackTarget as Creature;

            if (creature != null && IsBeyondCombatHardLeashFromOwner())
            {
                if (IsAiDebugConsoleEnabled)
                    DebugAiConsole(this, "target", "drop target (pet beyond hard leash from owner)", force: true);

                AttackTarget = null;
                BumpCombatPetIdleAcquireCooldown();
                return;
            }

            // Re-validate current target immediately (leash / visibility); do not throttle this path.
            var nearbyForValidate = creature != null && !creature.IsDead && IsVisibleTarget(creature)
                ? GetNearbyMonsters()
                : null;
            if (nearbyForValidate != null && !nearbyForValidate.Contains(creature))
            {
                if (IsAiDebugConsoleEnabled)
                    DebugAiConsole(this, "target", $"current foe not in nearby/leash -> FindNextTarget (was={creature.Name})", force: true);

                FindNextTarget();
                return;
            }

            if (creature == null || creature.IsDead || !IsVisibleTarget(creature))
            {
                if (ShouldDeferCombatPetTargetAcquisition())
                {
                    if (IsAiDebugConsoleEnabled)
                    {
                        var reason = IsBeyondCombatHardLeashFromOwner()
                            ? $"defer_acquire (owner tether > {GetCombatPetOwnerTetherM():F0}m)"
                            : "defer_acquire (owner-recall catchup)";
                        DebugAiConsole(this, "target", reason, force: true);
                    }

                    AttackTarget = null;
                    BumpCombatPetIdleAcquireCooldown();
                    return;
                }

                if (AttackTarget == null && Timers.RunningTime < nextCombatPetIdleAcquireTargetTime)
                {
                    if (IsAiDebugConsoleEnabled)
                        DebugAiConsole(this, "target", $"throttle idle acquire until t>={nextCombatPetIdleAcquireTargetTime:F2} (now={Timers.RunningTime:F2})");
                    return;
                }

                FindNextTarget();
            }
        }

        public override bool FindNextTarget()
        {
            var wasIdleAcquisition = AttackTarget == null;

            if (ShouldDeferCombatPetTargetAcquisition())
            {
                if (IsAiDebugConsoleEnabled)
                {
                    var reason = IsBeyondCombatHardLeashFromOwner()
                        ? $"FindNextTarget blocked (owner tether > {GetCombatPetOwnerTetherM():F0}m)"
                        : "FindNextTarget blocked by owner-recall defer";
                    DebugAiConsole(this, "target", reason, force: true);
                }

                AttackTarget = null;
                BumpCombatPetIdleAcquireCooldown();
                return false;
            }

            if (wasIdleAcquisition && Timers.RunningTime < nextCombatPetIdleAcquireTargetTime)
            {
                if (IsAiDebugConsoleEnabled)
                    DebugAiConsole(this, "target", $"idle throttle skip (now={Timers.RunningTime:F2})");
                return false;
            }

            var leashRadius = (float)ServerConfig.pet_combat_leash_radius_m.Value;
            var nearbyMonsters = PreferOwnerLocalMonstersWhenOwnerNearby(GetNearbyMonsters(), leashRadius);
            if (nearbyMonsters.Count == 0)
            {
                AttackTarget = null;
                if (wasIdleAcquisition)
                    BumpCombatPetIdleAcquireCooldown();
                DebugLogNearbyMonsterScan(nearbyMonsters);
                if (IsAiDebugConsoleEnabled)
                    DebugAiConsole(this, "target", "no nearby monsters (after leash/faction filter)");
                return false;
            }

            // get nearest monster
            var nearest = BuildTargetDistance(nearbyMonsters, true);

            var leashRadiusForVisual = (float)ServerConfig.pet_combat_leash_radius_m.Value;
            if (nearest[0].Distance > VisualAwarenessRangeSq
                && !(nearest[0].Target is Creature nearCreature
                    && CanAcquireTargetBeyondPetVisualRange(nearCreature, leashRadiusForVisual)))
            {
                AttackTarget = null;
                if (wasIdleAcquisition)
                    BumpCombatPetIdleAcquireCooldown();
                if (IsAiDebugConsoleEnabled)
                {
                    var d = Math.Sqrt(nearest[0].Distance);
                    var lim = Math.Sqrt(VisualAwarenessRangeSq);
                    DebugAiConsole(this, "target", $"nearest {nearest[0].Target.Name} dist={d:F1}m > visualAware={lim:F1}m", force: true);
                }
                return false;
            }

            AttackTarget = nearest[0].Target;
            if (wasIdleAcquisition)
                BumpCombatPetIdleAcquireCooldown();

            if (IsAiDebugConsoleEnabled)
                DebugAiConsole(this, "target", $"ACQUIRED {AttackTarget.Name} distSq={nearest[0].Distance:F1} visualSq={VisualAwarenessRangeSq:F1}", force: true);

            return true;
        }

        /// <summary>
        /// Attackable monsters within leash of the pet or owner, from both visibility tables (owner runs ahead in dense spawns).
        /// </summary>
        public List<Creature> GetNearbyMonsters()
        {
            var monsters = new Dictionary<uint, Creature>();
            var leashRadius = (float)ServerConfig.pet_combat_leash_radius_m.Value;
            var leashEnabled = leashRadius > 0;

            ConsiderVisibleCreaturesForCombatPet(PhysicsObj?.ObjMaint?.GetVisibleTargetsValuesOfTypeCreature(), monsters, leashRadius, leashEnabled);

            if (P_PetOwner?.PhysicsObj != null)
                ConsiderVisibleCreaturesForCombatPet(P_PetOwner.PhysicsObj.ObjMaint.GetVisibleTargetsValuesOfTypeCreature(), monsters, leashRadius, leashEnabled);

            return new List<Creature>(monsters.Values);
        }

        private void ConsiderVisibleCreaturesForCombatPet(
            List<Creature> listOfCreatures,
            Dictionary<uint, Creature> monsters,
            float leashRadius,
            bool leashEnabled)
        {
            if (listOfCreatures == null)
                return;

            foreach (var creature in listOfCreatures)
            {
                if (creature == null || monsters.ContainsKey(creature.Guid.Full))
                    continue;

                if (creature.IsDead || !creature.Attackable || creature.Visibility)
                    continue;

                if (SameFaction(creature))
                {
                    if (!creature.HasRetaliateTarget(P_PetOwner) && !creature.HasRetaliateTarget(this))
                        continue;
                }

                if (leashEnabled && !IsCreatureWithinCombatTargetLeash(creature, leashRadius))
                    continue;

                monsters[creature.Guid.Full] = creature;
            }
        }

        public override void Sleep()
        {
            // pets dont really go to sleep, per say
            // they keep scanning for new targets,
            // which is the reverse of the current ACE jurassic park model

            return;  // empty by default
        }

        /// <summary>
        /// A capture-skin weapon is cosmetic, so it must not pick the attack skill. Most pet weenies only train
        /// Light Weapons; the base lookup would attack with the skin's own skill (Heavy, Finesse, Two Handed,
        /// Missile), which the summon-aug bonus creates as an untrained skill without the pet's weapon base.
        /// With a skin weapon, use the same skill the pet uses unarmed. This also drives crit and imbue scaling.
        /// </summary>
        public override Skill GetCurrentWeaponSkill()
        {
            var weapon = GetEquippedWeapon();
            if (weapon == null || !(weapon.GetProperty(PropertyBool.CombatPetCaptureSkinWeapon) ?? false))
                return base.GetCurrentWeaponSkill();

            // Same as the unarmed path in Creature.GetCurrentWeaponSkill
            var skill = Skill.UnarmedCombat;
            if (GetCreatureSkill(skill).InitLevel == 0)
                skill = Skill.LightWeapons;

            return skill;
        }

        /// <summary>
        /// Override GetEffectiveAttackSkill (no changes to attack modifier - item augs don't affect attack mod)
        /// </summary>
        public override uint GetEffectiveAttackSkill()
        {
            var creatureSkill = GetCreatureSkill(GetCurrentAttackSkill());
            if (creatureSkill == null)
                return 0;

            var attackSkill = creatureSkill.Current;

            // Get the base offense mod (may or may not include wielder enchantments depending on enchantability)
            // GetWeaponOffenseModifier is a static method in WorldObject_Weapon (partial class of WorldObject)
            var offenseMod = WorldObject.GetWeaponOffenseModifier(this);

            return (uint)Math.Round(attackSkill * offenseMod);
        }

        /// <summary>
        /// Override GetEffectiveDefenseSkill to ALWAYS apply item augmentation defense mod,
        /// regardless of whether the weapon is enchantable
        /// </summary>
        public override uint GetEffectiveDefenseSkill(CombatType combatType)
        {
            var defenseSkill = combatType == CombatType.Missile ? Skill.MissileDefense : Skill.MeleeDefense;
            var defenseMod = defenseSkill == Skill.MissileDefense ? GetWeaponMissileDefenseModifier(this) : GetWeaponMeleeDefenseModifier(this);
            var burdenMod = GetBurdenMod();

            var imbuedEffectType = defenseSkill == Skill.MissileDefense ? ImbuedEffectType.MissileDefense : ImbuedEffectType.MeleeDefense;
            var defenseImbues = GetDefenseImbues(imbuedEffectType);

            var stanceMod = 1.0f; // Combat pets don't have stance mods

            // ALWAYS apply item augmentation defense mod directly, regardless of weapon type or enchantability
            // Only apply for melee defense (missile defense uses GetWeaponMissileDefenseModifier which may have different logic)
            if (combatType == CombatType.Melee)
            {
                defenseMod += _itemAugDefenseMod;
            }

            var creatureSkill = GetCreatureSkill(defenseSkill);
            if (creatureSkill == null)
                return 0;

            long lumAugDefense = 0;
            if (combatType == CombatType.Melee)
                lumAugDefense = LuminanceAugmentMeleeDefenseCount ?? 0;
            else if (combatType == CombatType.Missile)
                lumAugDefense = LuminanceAugmentMissileDefenseCount ?? 0;

            // Same structure as Creature.GetEffectiveDefenseSkill: skill × mods + imbues + flat luminance defense aug.
            var effectiveDefense = (uint)Math.Round(creatureSkill.Current * defenseMod * burdenMod * stanceMod + defenseImbues + lumAugDefense);

            if (IsExhausted) effectiveDefense = 0;

            return effectiveDefense;
        }

        /// <summary>
        /// Marks capture-skin weapons and clears their item damage fields for appraisal; see <see cref="PropertyBool.CombatPetCaptureSkinWeapon"/>.
        /// </summary>
        public static void StripVisualWeaponDamageStats(WorldObject item)
        {
            if (item == null)
                return;

            var t = item.ItemType;
            if (t != ItemType.MeleeWeapon && t != ItemType.MissileWeapon)
                return;

            item.SetProperty(PropertyBool.CombatPetCaptureSkinWeapon, true);
            item.SetProperty(PropertyInt.Damage, 0);
            item.SetProperty(PropertyFloat.DamageVariance, 0.0);
            item.SetProperty(PropertyFloat.DamageMod, 1.0f);
        }

        private static BaseDamageMod BaseDamageModFromBodyPart(PropertiesBodyPart attackPart)
        {
            if (attackPart == null || attackPart.DVal <= 0)
                return new BaseDamageMod(new BaseDamage(0, 0.0f));

            return new BaseDamageMod(new BaseDamage(attackPart.DVal, attackPart.DVar));
        }

        /// <summary>
        /// Capture skins strip template weapons and may equip cosmetic 0-DMG items. Damage must come from the
        /// pet-class body-part table (same as unarmed), not from wielded item stats — otherwise only luminance melee
        /// flat bonus produces any damage.
        /// </summary>
        private static bool ShouldUseBodyPartForDamage(WorldObject weapon)
        {
            if (weapon == null)
                return true;

            if (weapon.GetProperty(PropertyBool.CombatPetCaptureSkinWeapon) ?? false)
                return true;

            return (weapon.GetProperty(PropertyInt.Damage) ?? 0) <= 0;
        }

        /// <summary>
        /// When motion/body-part keys disagree (capture skins), fall back to the highest-DVal attack part on the pet.
        /// </summary>
        private PropertiesBodyPart ResolveMeleeAttackBodyPart(PropertiesBodyPart attackPart)
        {
            if (attackPart != null && attackPart.DVal > 0)
                return attackPart;

            if (Biota.PropertiesBodyPart == null || Biota.PropertiesBodyPart.Count == 0)
                return attackPart;

            PropertiesBodyPart best = null;
            var bestDVal = 0;

            foreach (var kvp in Biota.PropertiesBodyPart)
            {
                if (kvp.Key == CombatBodyPart.Breath || kvp.Value.DVal <= 0)
                    continue;

                if (kvp.Value.DVal > bestDVal)
                {
                    bestDVal = kvp.Value.DVal;
                    best = kvp.Value;
                }
            }

            if (best == null && (attackPart == null || attackPart.DVal <= 0))
            {
                RecallBlockDbgLog.Warn(
                    $"{Name} ({Guid}) has no body part with DVal > 0 for melee damage (petWcid={WeenieClassId}); hits will deal no damage until template data is fixed.");
            }

            return best ?? attackPart;
        }

        /// <summary>
        /// Override GetBaseDamage to ALWAYS apply item augmentation bonuses,
        /// regardless of whether the summon has a weapon or if the weapon is enchantable
        /// </summary>
        public override BaseDamageMod GetBaseDamage(PropertiesBodyPart attackPart)
        {
            BaseDamageMod baseDamageMod;

            if (CurrentAttack == CombatType.Missile && GetMissileAmmo() != null)
            {
                var launcher = GetEquippedMissileWeapon();
                if (ShouldUseBodyPartForDamage(launcher))
                    baseDamageMod = BaseDamageModFromBodyPart(ResolveMeleeAttackBodyPart(attackPart));
                else
                    baseDamageMod = GetMissileDamage();
            }
            else
            {
                var weapon = GetEquippedMeleeWeapon();
                if (ShouldUseBodyPartForDamage(weapon))
                    baseDamageMod = BaseDamageModFromBodyPart(ResolveMeleeAttackBodyPart(attackPart));
                else
                    baseDamageMod = weapon.GetDamageMod(this);
            }

            // ALWAYS apply item augmentation damage bonus directly, regardless of weapon type or enchantability
            baseDamageMod.DamageBonus += _itemAugDamageBonus;

            // Melee/Missile/War/Void augs are stored on the pet at Init() and automatically applied:
            // - Melee/Missile augs: Applied by DamageEvent.DoCalculateDamage() which checks LuminanceAugmentMeleeCount/MissileCount
            // - War/Void augs: Applied by SpellProjectile.cs which checks LuminanceAugmentWarCount/VoidCount

            return baseDamageMod;
        }

        /// <summary>
        /// Override GetResistanceMod to apply life augmentation protection rating directly
        /// </summary>
        public override float GetResistanceMod(DamageType damageType, WorldObject attacker, WorldObject weapon, float weaponResistanceMod = 1.0f)
        {
            // If no life augmentation, just call base method
            if (_lifeAugProtectionRating <= 0f)
            {
                return base.GetResistanceMod(damageType, attacker, weapon, weaponResistanceMod);
            }
            
            // Get existing protection mod from enchantments
            var existingProtectionMod = EnchantmentManager.GetProtectionResistanceMod(damageType);
            
            // Calculate life augmentation protection modifier
            var lifeAugProtectionMod = 1.0f - _lifeAugProtectionRating;
            
            // Combine existing protection with life aug (multiplicative)
            // If no existing protection (>= 1.0), use life aug as the protection
            // Otherwise, combine existing protection with life aug
            var combinedProtectionMod = existingProtectionMod >= 1.0f 
                ? lifeAugProtectionMod 
                : existingProtectionMod * lifeAugProtectionMod;
            
            // Now we need to use the base class logic but with our combined protection mod
            // Since we can't easily inject it into the base method, we duplicate the minimal necessary logic
            var ignoreMagicResist = (weapon?.IgnoreMagicResist ?? false) || (attacker?.IgnoreMagicResist ?? false);
            
            if (ignoreMagicResist) return weaponResistanceMod;
            
            var vulnMod = EnchantmentManager.GetVulnerabilityResistanceMod(damageType);
            var naturalResistMod = GetNaturalResistance(damageType);
            
            // Use our combined protection mod (existing + life aug)
            var protMod = combinedProtectionMod;
            
            // protection mod becomes either life protection or natural resistance,
            // whichever is more powerful (more powerful = lower value here)
            if (protMod > naturalResistMod)
                protMod = naturalResistMod;
            
            // Note: Player augmentation resistance is handled in base class, but CombatPets aren't Players
            // so we skip that logic here
            
            // vulnerability mod becomes either life vuln or weapon resistance mod,
            // whichever is more powerful
            if (vulnMod < weaponResistanceMod)
                vulnMod = weaponResistanceMod;
            
            return protMod * vulnMod;
        }

        /// <summary>
        /// Applies imbued effects from the gem to a WorldObject (weapon or creature)
        /// </summary>
        private static void ApplyImbuedEffectsToWorldObject(WorldObject target, ImbuedEffectType imbuedEffects)
        {
            if (target == null || imbuedEffects == ImbuedEffectType.Undef)
                return;

            // Get existing imbued effects from all slots
            var existingEffects = (ImbuedEffectType)(
                (target.GetProperty(PropertyInt.ImbuedEffect) ?? 0) |
                (target.GetProperty(PropertyInt.ImbuedEffect2) ?? 0) |
                (target.GetProperty(PropertyInt.ImbuedEffect3) ?? 0) |
                (target.GetProperty(PropertyInt.ImbuedEffect4) ?? 0) |
                (target.GetProperty(PropertyInt.ImbuedEffect5) ?? 0));

            // Combine with gem's imbued effects
            var combinedEffects = existingEffects | imbuedEffects;

            // Always combine all existing slots with gem effects, regardless of which slots are populated
            // Apply to the first ImbuedEffect slot (combining all existing slots with gem effects)
            target.SetProperty(PropertyInt.ImbuedEffect, (int)combinedEffects);

            // Set icon underlay if there's a primary imbue effect
            if (RecipeManager.IconUnderlay.TryGetValue(imbuedEffects, out var iconUnderlay))
            {
                target.IconUnderlayId = iconUnderlay;
            }
        }

        /// <summary>
        /// Removes previously applied imbued effects from a WorldObject (weapon or creature)
        /// </summary>
        private static void RemoveImbuedEffectsFromWorldObject(WorldObject target, ImbuedEffectType effectsToRemove)
        {
            if (target == null || effectsToRemove == ImbuedEffectType.Undef)
                return;

            // Get existing imbued effects from all slots
            var existingEffects = (ImbuedEffectType)(
                (target.GetProperty(PropertyInt.ImbuedEffect) ?? 0) |
                (target.GetProperty(PropertyInt.ImbuedEffect2) ?? 0) |
                (target.GetProperty(PropertyInt.ImbuedEffect3) ?? 0) |
                (target.GetProperty(PropertyInt.ImbuedEffect4) ?? 0) |
                (target.GetProperty(PropertyInt.ImbuedEffect5) ?? 0));

            // Remove the effects we previously applied
            var remainingEffects = existingEffects & ~effectsToRemove;

            // Update the first ImbuedEffect slot with remaining effects
            target.SetProperty(PropertyInt.ImbuedEffect, (int)remainingEffects);
            
            // Clear icon underlay if we removed all effects
            if (remainingEffects == ImbuedEffectType.Undef)
            {
                target.IconUnderlayId = null;
            }
        }

        /// <summary>
        /// Gets the item augmentation percentage rating using the same scaling formula as players
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float GetItemAugPercentageRating(long itemAugAmt)
        {
            // Beyond the last band every point adds the same 0.00100f, so the tail is closed-form
            // and the loop cannot scale with uncapped charm-driven effective counts.
            float bonus = 0;
            if (itemAugAmt > 450)
            {
                bonus += (itemAugAmt - 450) * 0.00100f;
                itemAugAmt = 450;
            }
            for (int x = 0; x < itemAugAmt; x++)
            {
                if (x < 100)
                {
                    bonus += 0.01f;
                }
                else if (x < 150)
                {
                    bonus += 0.0075f;
                }
                else if (x < 200)
                {
                    bonus += 0.005625f;
                }
                else if (x < 250)
                {
                    bonus += 0.004218f;
                }
                else if (x < 300)
                {
                    bonus += 0.003164f;
                }
                else if (x < 350)
                {
                    bonus += 0.002373f;
                }
                else if (x < 400)
                {
                    bonus += 0.001779f;
                }
                else if (x < 450)
                {
                    bonus += 0.001334f;
                }
                else
                {
                    bonus += 0.00100f;
                }
            }
            return bonus;
        }

        /// <summary>
        /// Gets the life augmentation protection rating using the same diminishing returns formula as players
        /// </summary>
        public static float GetLifeAugProtectRating(long lifeAugAmt)
        {
            // Beyond the last band every point adds the same 0.00001f, so the tail is closed-form
            // and the loop cannot scale with uncapped charm-driven effective counts.
            float bonus = 0;
            if (lifeAugAmt > 225)
            {
                bonus += (lifeAugAmt - 225) * 0.0000100f;
                lifeAugAmt = 225;
            }
            for (int x = 0; x < lifeAugAmt; x++)
            {
                if (x < 10)
                {
                    bonus += 0.01f;
                }
                else if (x < 30)
                {
                    bonus += 0.005f;
                }
                else if (x < 50)
                {
                    bonus += 0.0025f;
                }
                else if (x < 70)
                {
                    bonus += 0.00125f;
                }
                else if (x < 100)
                {
                    bonus += 0.000625f;
                }
                else if (x < 120)
                {
                    bonus += 0.000312f;
                }
                else if (x < 150)
                {
                    bonus += 0.000156f;
                }
                else if (x < 175)
                {
                    bonus += 0.000078f;
                }
                else if (x < 200)
                {
                    bonus += 0.000039f;
                }
                else if (x < 225)
                {
                    bonus += 0.0000195f;
                }
                else
                {
                    bonus += 0.0000100f;
                }
            }
            return bonus;
        }

        /// <summary>
        /// True if this pet is inside the configured breeding area (pet_breeding_allowed_landblock /
        /// pet_breeding_allowed_variant, the same check breeding itself uses) or actively registered in a
        /// mating guardian encounter.
        /// </summary>
        public bool IsInMotelOrEncounter()
        {
            if (Location != null && PetDevice.IsInBreedingArea(Location, CurrentLandblock?.VariationId))
                return true;

            if (MatingGuardian.IsActiveParentPet(this))
                return true;

            return false;
        }

        protected override void Die(DamageHistoryInfo lastDamager, DamageHistoryInfo topDamager)
        {
            if (MatingGuardian.IsActiveParentPet(this))
            {
                MatingGuardian.NotifyParentPetDied(this);
            }

            if (P_PetOwner?.Session != null)
            {
                P_PetOwner.Session.Network.EnqueueSend(new GameMessageSystemChat(
                    $"[Pet] Your combat pet {Name} has died.",
                    ChatMessageType.System));
            }

            // Match combat ring path: refresh-in-place so combat pings and death do not stack duplicate enchantments.
            // Require Session: StartCooldown uses Session unconditionally; offline owner cannot receive cooldown packet anyway.
            var deathCooldownFromPet =
                ServerConfig.pet_summon_cooldown_on_pet_death_only.Value
                || ServerConfig.pet_combat_summon_skips_shared_cooldown.Value;

            if (deathCooldownFromPet && P_PetOwner != null && P_PetOwner.Session != null && SummoningDeviceGuid != ObjectGuid.Invalid)
            {
                var device = P_PetOwner.FindObject(SummoningDeviceGuid.Full, Player.SearchLocations.Everywhere) as PetDevice;
                device ??= TryGetSummoningDevice();
                if (device != null && device.CooldownId != null)
                {
                    var deathSeconds = (float)(device.CooldownDuration ?? 0);
                    var cap = PetDevice.GetEssenceSharedCooldownCapSeconds(device);
                    float duration;
                    if (deathSeconds > 0)
                        duration = Math.Min(deathSeconds, cap);
                    else
                    {
                        var ringSec = (float)ServerConfig.pet_combat_essence_damage_cooldown_ring_seconds.Value;
                        duration = ringSec > 0 ? Math.Min(ringSec, cap) : cap;
                    }
                    if (duration > 0)
                        P_PetOwner.EnchantmentManager.StartOrRefreshItemCooldown(device.Guid.Full, device.CooldownId.Value, duration);
                }
            }

            base.Die(lastDamager, topDamager);
        }
    }
}
