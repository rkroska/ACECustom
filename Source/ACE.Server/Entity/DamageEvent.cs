using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using log4net;

using ACE.Common;
using ACE.DatLoader.Entity.AnimationHooks;
using ACE.Entity.Enum;
using ACE.Entity.Models;
using ACE.Server.Managers;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;
using ACE.DatLoader.Entity;
using ACE.Entity.Enum.Properties;

namespace ACE.Server.Entity
{
    public class DamageEvent
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private const float DefaultSplitArrowDamageMultiplier = 0.6f;

        // factors:
        // - lifestone protection
        // - evade
        //   - offense mod (heart seeker)
        //      - accuracy mod (missile)
        //   - defense mod (defender)
        //      - stamina mod
        // - base damage / mod
        // - damage rating / mod
        //   - recklessness
        //   - sneak attack
        //   - heritage bonus
        // - damage resistance rating /mod
        // - power meter mod
        // - critical (chance % mod / critical damage mod)
        // - attribute mod
        // - armor / mod (base al, impen / bane, life armor / imperil)
        // - elemental damage bonus
        // - slayer mod
        // - resistance mod (natural, prot, vuln)
        //   - resistance cleaving
        // - shield mod
        // - rending mod

        public Creature Attacker;
        public Creature Defender;

        public CombatType CombatType;   // melee / missile / magic

        public WorldObject DamageSource;
        public DamageType DamageType;

        public WorldObject Weapon;      // the attacker's weapon. this can be different from DamageSource,
                                        // ie. for a missile attack, the missile would the DamageSource,
                                        // and the buffs would come from the Weapon

        public AttackType AttackType;   // slash / thrust / punch / kick / offhand / multistrike
        public AttackHeight AttackHeight;

        public bool LifestoneProtection;

        public float EvasionChance;
        public uint EffectiveAttackSkill;
        public uint EffectiveDefenseSkill;
        public float AccuracyMod;

        public bool Evaded;

        public BaseDamageMod BaseDamageMod;
        public float BaseDamage { get; set; }

        public float AttributeMod;
        public float PowerMod;
        public float SlayerMod;

        public float DamageRatingBaseMod;
        public float RecklessnessMod;
        public float SneakAttackMod;
        public float HeritageMod;
        public float PkDamageMod;
        /// <summary>Salvage Bag weapon traits (2026-11-28): what the Feeble bane on the attacker's weapon did to this hit,
        /// and what the Vulnerable bane on a weapon the defender wields did. 1 = nothing. For /debugdamage.</summary>
        public float WeaponTraitDealtMod = 1.0f;
        public float WeaponTraitTakenMod = 1.0f;

        public float DamageRatingMod;

        public bool IsCritical;

        public float CriticalChance;
        public float CriticalDamageMod;

        public float CriticalDamageRatingMod;
        public float CriticalDamageResistanceRatingMod;
        /// <summary>Crushing Blow as a crit-damage bonus (CrushCritBonus, owner 2026-11-26): the multiplier on a crit's final damage,
        /// after crit compression. 1 = none (no card, not a crit, or off the endgame path).</summary>
        public float CrushCritBonusMod = 1.0f;
        public float SetCritDamageMod = 1.0f;   // Dexterous set: x on the final crit (Creature.GetSetCritDamageMult)
        /// <summary>Crit compression (Creature.ZcCritResistMod) fired: the crit's final multiple of a max normal hit, which
        /// replaced CriticalDamageResistanceRatingMod. 0 = not compressed.</summary>
        public float ZcCritRatio;

        public float DamageBeforeMitigation;

        public float ArmorMod;
        public float ResistanceMod;
        public float ShieldMod;
        public float WeaponResistanceMod;

        public float DamageResistanceRatingBaseMod;
        public float DamageResistanceRatingMod;
        public float PkDamageResistanceMod;

        public float DamageMitigated;
        // pct-of-max-HP floor readout (2026-09-02): the floor value computed for this hit, the damage before
        // the floor was applied, and whether the floor won. Player defenders only; 0 / false otherwise.
        public float DebugPctHpFloor;
        public float DebugPreFloorDamage;
        public bool DebugPctHpFloorWon;

        /// <summary>Amount of damage absorbed by Mana Barrier on the defending player this hit.</summary>
        public uint AmountAbsorbed;

        // creature attacker
        public MotionCommand? AttackMotion;
        public AttackHook AttackHook;
        public KeyValuePair<CombatBodyPart, PropertiesBodyPart> AttackPart;      // the body part this monster is attacking with

        // creature defender
        public Quadrant Quadrant;

        public bool IgnoreMagicArmor => (Weapon?.IgnoreMagicArmor ?? false) || (Attacker?.IgnoreMagicArmor ?? false);      // ignores impen / banes

        public bool IgnoreMagicResist => (Weapon?.IgnoreMagicResist ?? false) || (Attacker?.IgnoreMagicResist ?? false);    // ignores life armor / prots

        public bool Overpower;


        // player defender
        public BodyPart BodyPart;
        public List<WorldObject> Armor;

        // creature defender
        public KeyValuePair<CombatBodyPart, PropertiesBodyPart> PropertiesBodyPart;
        public Creature_BodyPart CreaturePart;

        public float Damage;

        /// <summary>The landed hit BEFORE the zone's damage-taken multiplier and the key-44 pct-HP add (2026-10-06): the base a
        /// splash of this hit (Explosive Arrow) starts from, so each creature it reaches takes ITS OWN multiplier and the pct-HP
        /// add (with its no-kill rule) stays on the creature it was rolled for.</summary>
        public float DamageBeforeZoneTaken;

        /// <summary>The True Damage part of <see cref="Damage"/> (owner 2026-10-01): added after every defense step, so
        /// the cloak proc and Mana Barrier leave it alone too (Player.TakeDamage).</summary>
        public float TrueDamage;

        public bool GeneralFailure;

        /// <summary>Flat luminance melee/missile damage bonus added to base damage (for diagnostics).</summary>
        public long DebugLuminanceFlatDamageBonus;
        public float WeaponScalingFlatBonus;

        /// <summary>Damage immediately before combat-pet-only physical mitigation multipliers (same as final for player defenders).</summary>
        public float DebugDamagePrePetPhysicalMitigation;

        /// <summary><see cref="CombatPet.GetPhysicalDamageTakenMultiplier"/> used on this hit (1 if not applicable).</summary>
        public float DebugCombatPetPhysicalMitigationMultiplier = 1.0f;

        /// <summary>Additional crit-only multiplier applied when defender is a CombatPet (1 if not applicable).</summary>
        public float DebugCombatPetCritDamageTakenMultiplier = 1.0f;

        /// <summary>pet_combat_endgame_damage_dealt_multiplier applied when a CombatPet hits a v11+ zone monster (1 if not applicable).</summary>
        public float DebugCombatPetEndgameDamageDealtMultiplier = 1.0f;

        /// <summary>Bond scaling by tier (pet_bond_tier_scaling_*) applied when a CombatPet hits a zone monster above tier 11 (1 if not applicable).</summary>
        public float DebugCombatPetBondTierMultiplier = 1.0f;

        /// <summary>Owner resistance mod computed via Player.GetResistanceMod when defender is a CombatPet (NaN if not computed).</summary>
        public float DebugCombatPetOwnerResistanceMod = float.NaN;

        /// <summary>Resistance mod actually applied after optional owner borrowing.</summary>
        public float DebugAppliedResistanceMod = float.NaN;

        public bool HasDamage => !Evaded && !LifestoneProtection;

        public bool CriticalDefended;

        // [PetTrace] roll captures. Each is the very draw the decision below it used, stored so the
        // trace can show "chance vs roll"; -1 means that draw never happened. BaseDamageRoll is the
        // raw base roll before maturity / guardian / enrage / flat terms rewrite BaseDamage.
        // Kept as double: ThreadSafeRandom.Next(float, float) returns a double and the original
        // comparisons were float-vs-double, so a float field would change a boundary case.
        public double EvadeRoll = -1.0;
        public double CritRoll = -1.0;
        public double CritDefenseRoll = -1.0;
        public float BaseDamageRoll;

    /// <summary>
    /// [PetTrace] the range BaseDamageRoll was actually drawn from. BaseDamageMod.MinDamage/MaxDamage
    /// are recomputed from DamageMod, which maturity scaling rewrites after the roll, so reading them
    /// back at trace time prints a range the roll sits outside of.
    /// </summary>
    public float BaseDamageRollMin = -1.0f;
    public float BaseDamageRollMax = -1.0f;
        public float SchemeCRoll = -1.0f;

        /// <summary>Multi-strike hit share on this hit (WeaponScalingCombat.MultiStrikeHitMod); 1 when it does not apply.</summary>
        public float MultiStrikeHitMod = 1.0f;

        /// <summary>[PetTrace] session id shared by the attack and damage records of this one swing.</summary>
        public string TraceSession;

        public static DamageEvent CalculateDamage(Creature attacker, Creature defender, WorldObject damageSource, MotionCommand? attackMotion = null, AttackHook attackHook = null)
        {
            var damageEvent = new DamageEvent();
            damageEvent.AttackMotion = attackMotion;
            damageEvent.AttackHook = attackHook;
            if (damageSource == null)
                damageSource = attacker;

            damageEvent.DoCalculateDamage(attacker, defender, damageSource);

            damageEvent.HandleExtensiveDebugLogging(attacker, defender);

            damageEvent.HandleLogging(attacker, defender);

            // [PetTrace] a swing that dealt nothing is recorded here, once, for every caller; a landed
            // hit is recorded by the caller after TakeDamage, when the applied amount is known.
            if (PetTrace.Enabled && !damageEvent.HasDamage)
                PetTrace.CombatAttack(damageEvent);

            return damageEvent;
        }

        private float DoCalculateDamage(Creature attacker, Creature defender, WorldObject damageSource)
        {
            var playerAttacker = attacker as Player;
            var playerDefender = defender as Player;

            var pkBattle = playerAttacker != null && playerDefender != null;

            Attacker = attacker;
            Defender = defender;

            CombatType = damageSource.ProjectileSource == null ? CombatType.Melee : CombatType.Missile;

            DamageSource = damageSource;

            Weapon = damageSource.ProjectileSource == null ? attacker.GetEquippedMeleeWeapon() : (damageSource.ProjectileLauncher ?? damageSource.ProjectileAmmo);

            AttackType = attacker.AttackType;
            AttackHeight = attacker.AttackHeight ?? AttackHeight.Medium;

            // check lifestone protection
            if (playerDefender != null && playerDefender.UnderLifestoneProtection)
            {
                LifestoneProtection = true;
                playerDefender.HandleLifestoneProtection();
                return 0.0f;
            }

            if (defender.Invincible)
                return 0.0f;

            // T11+ HIT GATE (owner 2026-08-31): an under-augmented player cannot land on a
            // tier-11+ monster at all. Checked BEFORE Overpower on purpose - Overpower bypasses
            // evade, so leaving it first would let it punch straight through the gate.
            if (!ACE.Server.Managers.ZoneControl.TierHitGate.CanHitOrTell(attacker, defender))
            {
                Evaded = true;
                return 0.0f;
            }

            // overpower
            if (attacker.Overpower != null)
                Overpower = Creature.GetOverpower(attacker, defender);

            // evasion chance
            if (!Overpower)
            {
                EvasionChance = GetEvadeChance(attacker, defender);
                EvadeRoll = ThreadSafeRandom.Next(0.0f, 1.0f);
                if (EvasionChance > EvadeRoll)
                {
                    Evaded = true;
                    return 0.0f;
                }
            }

            // DAMAGE CAP ROLL - Special handling for fixed damage melee weapons (property 9039)
            // Check early to avoid unnecessary GetBaseDamage() calculation when enabled
            // 
            // PURPOSE: This feature exists to make monster capture feasible and retail quests such as Gerraine easier. 
            // Effectively this helps strong players control damage for specialized scenarios
            //
            // WHAT HAPPENS: If UseDamageCap is enabled on a melee weapon, we completely bypass ALL damage
            // calculations (crits, modifiers, mitigation, buffs, etc.) and return a simple random roll 
            // between the weapon's base MinDamage and MaxDamage (without enchantments). This gives predictable, 
            // controlled damage that makes it possible to whittle a monster down to capture range.
            // EXAMPLE: A weapon with base damage 100-140 will always deal 100-140 damage, regardless of 
            // player damage rating, crits, enchantments, or target defenses.
            if (CombatType == CombatType.Melee && Weapon?.GetProperty(PropertyBool.UseDamageCap) == true)
            {
                // Use weapon's base damage (raw property, no enchantments) - roll between MinDamage and MaxDamage
                // Return immediately, bypassing all damage modifiers, mitigation, and buffs below
                var baseMaxDamage = Weapon.GetProperty(PropertyInt.Damage);
                var baseVariance = (float)(Weapon.GetProperty(PropertyFloat.DamageVariance) ?? 0.0);

                if (baseMaxDamage.HasValue && baseMaxDamage.Value > 0)
                {
                    // Initialize DamageType to match regular melee behavior
                    if (playerAttacker != null)
                        DamageType = attacker.GetDamageType(false, CombatType.Melee);
                    else
                    {
                        // Check Weapon first, then DamageSource, with explicit Undef guard
                        var weaponDamageType = Weapon?.W_DamageType ?? DamageType.Undef;
                        if (weaponDamageType != DamageType.Undef)
                            DamageType = weaponDamageType;
                        else
                        {
                            var sourceDamageType = DamageSource?.W_DamageType ?? DamageType.Undef;
                            DamageType = sourceDamageType != DamageType.Undef ? sourceDamageType : DamageType.Bludgeon;
                        }
                    }

                    // Calculate base minimum damage: MinDamage = MaxDamage * (1.0f - Variance)
                    // This matches how BaseDamage.MinDamage is calculated
                    float baseMaxDamageFloat = (float)baseMaxDamage.Value;
                    float baseMinDamage = baseMaxDamageFloat * (1.0f - baseVariance);
                    float baseMinDamageFloat = baseMinDamage < 1.0f ? 1.0f : baseMinDamage; // Ensure at least 1

                    // Use float overload to match standard non-crit damage roll behavior (exclusive upper bound)
                    Damage = (float)ThreadSafeRandom.Next(baseMinDamageFloat, baseMaxDamageFloat);
                    BaseDamageRoll = Damage;
                    BaseDamageRollMin = baseMinDamageFloat;
                    BaseDamageRollMax = baseMaxDamageFloat;

                    // Apply optional multiplier — read from weapon, default 1.0 if missing/invalid.
                    // Applied before BaseDamage is set so ShowInfo() reflects the true final value.
                    var rawCapMultiplier = Weapon.GetProperty(PropertyFloat.DamageCapMultiplier) ?? 1.0;
                    var damageCapMultiplier = (float)(rawCapMultiplier > 0 && !double.IsNaN(rawCapMultiplier) && !double.IsInfinity(rawCapMultiplier) ? rawCapMultiplier : 1.0);
                    Damage *= damageCapMultiplier;

                    BaseDamage = Damage; // Set after multiplier so ShowInfo() is consistent
                    DamageMitigated = 0.0f; // Intentional — nothing was mitigated in this path
                    DamageBeforeZoneTaken = Damage;   // the fixed capture damage: no zone multiplier on this path
                    return Damage;
                }
            }

            // get base damage (needed for normal damage calculation)
            if (playerAttacker != null)
                GetBaseDamage(playerAttacker);
            else
                GetBaseDamage(attacker, AttackMotion ?? MotionCommand.Invalid, AttackHook);

            // Juvenile combat pets hit for a percentage of their adult damage.
            if (attacker is CombatPet maturingPet && maturingPet.MaturityDamageMult < 0.999f)
            {
                BaseDamage *= maturingPet.MaturityDamageMult;
                if (BaseDamageMod != null)
                    BaseDamageMod.DamageMod *= maturingPet.MaturityDamageMult;
            }

            // Mating Guardian scales base damage proportional to the defending parent pet's max health (~8%, clamped [20, 500]),
            // then by pet_breeding_guardian_damage_mult (a true multiplier: 0.5 = half).
            if (attacker is MatingGuardian guardian && defender is CombatPet matingPet)
            {
                var petMaxHp = matingPet.Health?.MaxValue ?? 500;
                BaseDamage = Math.Clamp(petMaxHp * 0.08f, 20.0f, 500.0f);

                var guardianDamageMult = ServerConfig.pet_breeding_guardian_damage_mult.Value;
                if (double.IsNaN(guardianDamageMult) || double.IsInfinity(guardianDamageMult) || guardianDamageMult < 0.0)
                    guardianDamageMult = 1.0;
                BaseDamage *= (float)guardianDamageMult;

                // A weakened guardian (Offering of Subjugation consumed) hits its own parent pets for half.
                if (guardian.IsWeakened)
                    BaseDamage *= 0.5f;

                if (BaseDamageMod != null)
                {
                    BaseDamageMod.BaseDamage.MaxDamage = (int)Math.Round(BaseDamage);
                    BaseDamageMod.DamageBonus = 0;
                    BaseDamageMod.ElementalBonus = 0;
                    BaseDamageMod.DamageMod = 1.0f;
                }
            }

            // NEW: Apply enrage multiplier if the attacker is a mob and enraged
            if (attacker.IsEnraged && !(attacker is Player))
            {
                var enrageMultiplier = attacker.EnrageDamageMultiplier ?? 1.0f;
                BaseDamage *= enrageMultiplier;
                // Console.WriteLine($"[DEBUG] Mob Attacker Enrage Multiplier Applied: {enrageMultiplier}, Updated Base Damage: {BaseDamage}");
            }

            if (DamageType == DamageType.Undef)
            {
                if ((attacker?.Guid.IsPlayer() ?? false) || (damageSource?.Guid.IsPlayer() ?? false))
                {
                    log.Error($"DamageEvent.DoCalculateDamage({attacker?.Name} ({attacker?.Guid}), {defender?.Name} ({defender?.Guid}), {damageSource?.Name} ({damageSource?.Guid})) - DamageType == DamageType.Undef");
                    GeneralFailure = true;
                }
            }

            if (GeneralFailure) return 0.0f;

            // Cache luminance augment count once to avoid redundant property access
            var isMissile = Weapon != null && Weapon.IsMissileWeapon;
            long? cachedLuminanceAugmentCount = null;
            long damageBonus = 0;

            // Effective counts: purchased gems plus the Charm of the True Shot / Crashing Steel.
            if (isMissile)
            {
                if (attacker.EffectiveMissileAugCount > 0)
                {
                    cachedLuminanceAugmentCount = attacker.EffectiveMissileAugCount;
                    damageBonus = cachedLuminanceAugmentCount.Value;
                }
            }
            else if (attacker.EffectiveMeleeAugCount > 0)
            {
                cachedLuminanceAugmentCount = attacker.EffectiveMeleeAugCount;
                damageBonus = cachedLuminanceAugmentCount.Value;
            }

            BaseDamage += damageBonus;
            DebugLuminanceFlatDamageBonus = damageBonus;

            // Weapon aug-scaling (T11 weapon relevance): per-strike flat = k(quality) x
            // min(wielder's item augs, tier cap). LIVE read every event, never baked (plan §6.2).
            // Lands here post-roll beside the aug flat — NOT in BaseDamageMod.DamageBonus, which
            // launcher DamageMod would multiply ~3.6-3.9x on atlatls (§6.1). 0 when the master
            // switch is off / weapon unstamped / attacker not a player.
            if (playerAttacker != null)
            {
                // zone lock: outside authored areas the aug-scaling flat term is 0 (and Scheme C
                // variance below rides it, so both vanish together)
                WeaponScalingFlatBonus = Managers.ZoneControl.ZoneControlManager.WeaponPowerSuppressed(Weapon, playerAttacker)
                    ? 0f
                    : Managers.WeaponScaling.WeaponScalingCombat.GetFlatBonus(Weapon, playerAttacker);

                // Scheme C (2026-08-03): when the weapon has an authored family variance, the
                // WHOLE envelope (weenie base + aug term) rolls down from max by the quality-
                // tightened fraction — replacing the base-only roll + flat add, which made every
                // endgame hit land within the weenie's few-point spread. The luminance aug flat
                // (damageBonus, already in BaseDamage) stays flat and crit-blind as always.
                // Crits are untouched: max-forced at the full envelope (below).
                if (WeaponScalingFlatBonus > 0
                    && Managers.WeaponScaling.WeaponScalingCombat.TryGetEffectiveVariance(Weapon, out var schemeCVariance))
                {
                    var envelopeMax = BaseDamageMod.MaxDamage + WeaponScalingFlatBonus;
                    SchemeCRoll = (float)ThreadSafeRandom.Next(1.0f - (float)schemeCVariance, 1.0f);
                    BaseDamage = damageBonus
                        + envelopeMax * SchemeCRoll;
                }
                else
                    BaseDamage += WeaponScalingFlatBonus;
            }

            // get damage modifiers
            PowerMod = attacker.GetPowerMod(Weapon);
            AttributeMod = attacker.GetAttributeMod(Weapon);
            SlayerMod = WorldObject.GetWeaponCreatureSlayerModifier(Weapon, attacker, defender);

            // ratings
            DamageRatingBaseMod = Creature.GetPositiveRatingMod(attacker.GetDamageRating(CombatType));   // + T11+ style set for this attack type
            RecklessnessMod = Creature.GetRecklessnessMod(attacker, defender);
            SneakAttackMod = attacker.GetSneakAttackMod(defender);
            HeritageMod = attacker.GetHeritageBonus(Weapon) ? 1.05f : 1.0f;

            DamageRatingMod = Creature.AdditiveCombine(DamageRatingBaseMod, RecklessnessMod, SneakAttackMod, HeritageMod);

            if (pkBattle)
            {
                PkDamageMod = Creature.GetPositiveRatingMod(attacker.GetPKDamageRating());
                DamageRatingMod = Creature.AdditiveCombine(DamageRatingMod, PkDamageMod);
            }

            // damage before mitigation
            DamageBeforeMitigation = BaseDamage * AttributeMod * PowerMod * SlayerMod * DamageRatingMod;


            //Console.WriteLine($"[DEBUG] Damage Before Mitigation: {DamageBeforeMitigation}");

            // critical hit?
            var attackSkill = attacker.GetCreatureSkill(attacker.GetCurrentWeaponSkill());
            CriticalChance = WorldObject.GetWeaponCriticalChance(Weapon, attacker, attackSkill, defender);

            // https://asheron.fandom.com/wiki/Announcements_-_2002/08_-_Atonement
            // It should be noted that any time a character is logging off, PK or not, all physical attacks against them become automatically critical.
            // (Note that spells do not share this behavior.) We hope this will stress the need to log off in a safe place.

            if (playerDefender != null && (playerDefender.IsLoggingOut || playerDefender.PKLogout))
                CriticalChance = 1.0f;

            // Inside the critical hit check - only calculate crit bonus if we actually crit
            CritRoll = ThreadSafeRandom.Next(0.0f, 1.0f);
            if (CriticalChance > CritRoll)
            {
                if (playerDefender != null && playerDefender.AugmentationCriticalDefense > 0)
                {
                    var criticalDefenseMod = playerAttacker != null ? 0.05f : 0.25f;
                    var criticalDefenseChance = playerDefender.AugmentationCriticalDefense * criticalDefenseMod;

                    CritDefenseRoll = ThreadSafeRandom.Next(0.0f, 1.0f);
                    if (criticalDefenseChance > CritDefenseRoll)
                        CriticalDefended = true;
                }

                if (!CriticalDefended)
                {
                    IsCritical = true;

                    // Calculate luminance augment crit bonus using cached value (only if we have one)
                    float luminanceAugmentBonus = 0;
                    if (cachedLuminanceAugmentCount.HasValue && cachedLuminanceAugmentCount.Value > 0)
                    {
                        float luminanceAugmentCritDamageMultiplier = (float)ServerConfig.melee_missile_aug_crit_modifier.Value;
                        luminanceAugmentBonus = cachedLuminanceAugmentCount.Value * luminanceAugmentCritDamageMultiplier;
                    }

                    // ══ UNIFIED CRIT MODEL (owner 2026-08-29, "all 3 schools get the same crit
                    // treatment"): a critical hit deals exactly CritX x A MAX NORMAL HIT, where the
                    // max normal hit includes EVERY flat (weapon max, lum-aug flat, weapon-scaling
                    // term) under the normal rating chain, and CritX = the Crushing Blow multiplier
                    // (default 2.0 = the retail "twice the maximum damage" rule) plus the lum-aug
                    // crit term. Crit Damage RATING stacks ON TOP (owner ruling); the defender's
                    // Crit Damage Resist mitigates afterwards, unchanged.
                    //
                    // This REPLACES the 2026-08-01 composition where the lum-aug flat was crit-blind
                    // and a launcher's multiplied k-slice crit in full - the asymmetry that made bow
                    // crits land ~7x a normal hit and forced the player_crit_damage_cap clamp. The
                    // clamp is RETIRED with it: CritX IS the ratio, the Crushing Blow band is the cap.
                    CriticalDamageMod = 1.0f + WorldObject.GetWeaponCritDamageMod(Weapon, attacker, attackSkill, defender) + luminanceAugmentBonus;

                    // Apply enrage multiplier if attacker is a mob and enraged
                    if (attacker.IsEnraged && !(attacker is Player))
                        CriticalDamageMod *= attacker.EnrageDamageMultiplier ?? 1.0f;

                    // GATED 2026-09-10 (owner, "full restore to old"). Folding the lum-aug flat and the
                    // weapon-scaling flat into the crit base is a v11-25 rule, but it shipped
                    // unconditional. Both terms are player-only (assigned inside `if (playerAttacker
                    // != null)`), so monsters were unaffected - but every base-world PLAYER had their
                    // lum-aug flat multiplied through the whole crit chain instead of being ignored,
                    // which is what made bow crits read far higher than before the series.
                    // Pre-series baseline (9d128e912) was exactly the `else` branch below.
                    var endgameCrit = ACE.Server.Managers.ZoneControl.ZoneControlManager.EndgameRulesApply(attacker, Weapon);

                    // Crushing Blow as a crit-damage bonus (owner 2026-11-26): the same gate under which GetWeaponCritDamageMod
                    // took the card out of CritX (a player, ZC gear, not locked, not a caster); multiplies the FINAL crit damage
                    // below, after crit compression
                    CrushCritBonusMod = WorldObject.CrushCritFinalMult(Weapon, attacker, spellCrushAsBonus: null);   // null = a swing
                    SetCritDamageMod = attacker.GetSetCritDamageMult();   // Dexterous set, on the final crit like the card

                    // the full non-crit ceiling, ALL flats included, normal rating chain
                    var maxNormalHit = endgameCrit
                        ? (BaseDamageMod.MaxDamage + DebugLuminanceFlatDamageBonus + WeaponScalingFlatBonus)
                              * AttributeMod * PowerMod * SlayerMod * DamageRatingMod
                        : BaseDamageMod.MaxDamage * AttributeMod * PowerMod * SlayerMod * DamageRatingMod;

                    DamageBeforeMitigation = maxNormalHit * CriticalDamageMod;

                    CriticalDamageRatingMod = Creature.GetPositiveRatingMod(attacker.GetCritDamageRating());

                    // Recklessness excluded from crits
                    RecklessnessMod = 1.0f;
                    DamageRatingMod = Creature.AdditiveCombine(DamageRatingBaseMod, CriticalDamageRatingMod, SneakAttackMod, HeritageMod);

                    if (pkBattle)
                        DamageRatingMod = Creature.AdditiveCombine(DamageRatingMod, PkDamageMod);

                    DamageBeforeMitigation *= Creature.AdditiveCombine(CriticalDamageRatingMod, 1.0f); // Crit Damage Rating ON TOP

                    // player_crit_damage_cap RETIRED here 2026-08-29 (owner): under the unified
                    // model the Crushing Blow band bounds the ratio by construction, so the clamp
                    // that contained the old bow inflation has nothing left to contain.
                }
            }

            // QB Deeds (3k-15k QB): the separate damage step (x1.02-x1.10) on the player's melee / missile damage against monsters, normal hits and crits alike
            DamageBeforeMitigation *= Player.GetDeedsDamageMod(attacker, defender);

            // armor rending and cleaving
            // (zone lock: outside authored areas a ZC weapon's Armor Rend stamp reads as absent)
            var armorRendingMod = 1.0f;
            if (Weapon != null && Weapon.HasImbuedEffect(ImbuedEffectType.ArmorRending)
                && !Managers.ZoneControl.ZoneControlManager.WeaponPowerSuppressed(Weapon, attacker))
            {
                armorRendingMod = WorldObject.GetArmorRendingMod(attackSkill);

                // Zone Control loot: per-weapon armor-rend amount (fraction of armor ignored) replaces
                // the skill-scaled formula (cap 0.6) for weapons stamped by ZoneLootMutator
                var armorRendOverride = Weapon.GetProperty((PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.ArmorRendOverridePropId);
                if (armorRendOverride.HasValue)
                    armorRendingMod = 1.0f - (float)Math.Clamp(armorRendOverride.Value, 0.0, 1.0);
            }
            else if (attacker is CombatPet && attacker.HasImbuedEffect(ImbuedEffectType.ArmorRending))
            {
                // For CombatPets without weapons, check if armor rending was applied to the creature itself
                armorRendingMod = WorldObject.GetArmorRendingMod(attackSkill);
            }

            var armorCleavingMod = attacker.GetArmorCleavingMod(Weapon);

            var ignoreArmorMod = Math.Min(armorRendingMod, armorCleavingMod);

            // Armor Breaker charm (owner 2026-10-21): a dual wielder's hit also ignores a share of the armor that is LEFT
            // (1 when the charm does not apply - not dual wielding, a player defender, no charm)
            ignoreArmorMod *= attacker.ArmorBreakerArmorMod(Weapon, defender);

            // get body part / armor pieces / armor modifier
            if (playerDefender != null)
            {
                // select random body part @ current attack height
                GetBodyPart(AttackHeight);

                // get player armor pieces
                Armor = playerDefender.GetArmorLayers(BodyPart);

                // get armor modifiers
                ArmorMod = attacker.GetArmorMod(playerDefender, DamageType, Armor, Weapon, ignoreArmorMod);
            }
            else
            {
                // determine height quadrant
                Quadrant = GetQuadrant(Defender, Attacker, AttackHeight, DamageSource);

                // select random body part @ current attack height
                GetBodyPart(Defender, Quadrant);
                if (Evaded)
                    return 0.0f;

                Armor = CreaturePart.GetArmorLayers(PropertiesBodyPart.Key);

                // get target armor
                ArmorMod = CreaturePart.GetArmorMod(DamageType, Armor, Attacker, Weapon, ignoreArmorMod);
            }

            if (Weapon != null && Weapon.HasImbuedEffect(ImbuedEffectType.IgnoreAllArmor))
                ArmorMod = 1.0f;

            var isVitalDrainDamage = DamageType == DamageType.Stamina || DamageType == DamageType.Mana;
            if (isVitalDrainDamage)
                ArmorMod = 1.0f;

            // get resistance modifiers
            WeaponResistanceMod = WorldObject.GetWeaponResistanceModifier(Weapon, attacker, attackSkill, DamageType);

            if (playerDefender != null)
            {
                ResistanceMod = playerDefender.GetResistanceMod(DamageType, Attacker, Weapon, WeaponResistanceMod);
            }
            else
            {
                var resistanceType = Creature.GetResistanceType(DamageType);
                ResistanceMod = (float)Math.Max(0.0f, defender.GetResistanceMod(resistanceType, Attacker, Weapon, WeaponResistanceMod));

                // Debuff compression (owner 2026-10-04): Imperil's capped bonus for melee / missile, ADDED to the vuln's -
                // GetResistanceMod already applied x (1 + vuln), so this lifts it to x (1 + vuln + imperil): both maxed = +100 pct.
                // Hollow skips it (owner 10-04): hollow ignored Imperil before, and GetResistanceMod early-returns for it.
                if (defender.ZcDebuffCompressed && !IgnoreMagicResist)
                {
                    var (zcVuln, zcImperil, zcDot) = defender.GetZcDebuffBonus(DamageType, true);
                    if (zcImperil > 0f)
                        ResistanceMod *= (1f + zcVuln + zcDot + zcImperil) / (1f + zcVuln + zcDot);
                }

                // Combat pets can optionally borrow the owner's player resistance pipeline.
                // This helps align pet damage taken with the owner's buffs (prots/vulns/natural resist), avoiding brute-force global multipliers.
                if (defender is CombatPet pet
                    && ServerConfig.pet_combat_resistance_use_owner_pipeline.Value
                    && pet.P_PetOwner is Player owner
                    && (DamageType == DamageType.Slash || DamageType == DamageType.Pierce || DamageType == DamageType.Bludgeon
                        || DamageType == DamageType.Fire || DamageType == DamageType.Cold || DamageType == DamageType.Acid || DamageType == DamageType.Electric
                        || DamageType == DamageType.Nether))
                {
                    var ownerResist = owner.GetResistanceMod(DamageType, Attacker, Weapon, WeaponResistanceMod);
                    DebugCombatPetOwnerResistanceMod = ownerResist;

                    var blend = Math.Clamp(ServerConfig.pet_combat_resistance_owner_blend.Value, 0.0, 1.0);
                    if (blend > 0
                        && ServerConfig.pet_combat_resistance_owner_blend_scale_with_bond.Value
                        && ServerConfig.pet_bond_enabled.Value)
                    {
                        var device = pet.TryGetSummoningDevice();
                        var bond = device?.PetBondLevel ?? 0;
                        if (bond < 0) bond = 0;
                        var scale = ServerConfig.pet_combat_resistance_owner_blend_bond_scale.Value;
                        if (scale > 0)
                        {
                            var towardCap = 1.0 - Math.Exp(-bond / scale);
                            blend *= towardCap;
                        }
                    }
                    // Smooth scaling: blend=0 => 1.0; blend=1 => ownerResist; 0<blend<1 => partial strength.
                    var borrowed = (float)Math.Pow(Math.Max(ownerResist, 0.000001f), blend);

                    // Use the stronger (lower) resistance mod.
                    ResistanceMod = Math.Min(ResistanceMod, borrowed);
                }
            }

            DebugAppliedResistanceMod = ResistanceMod;

            // damage resistance rating
            DamageResistanceRatingMod = DamageResistanceRatingBaseMod = defender.GetDamageResistRatingMod(CombatType, true, DamageType);   // + T11+ proof set vs this element

            if (IsCritical)
            {
                CriticalDamageResistanceRatingMod = Creature.GetNegativeRatingMod(defender.GetCritDamageResistRating());

                DamageResistanceRatingMod = Creature.AdditiveCombine(DamageResistanceRatingBaseMod, CriticalDamageResistanceRatingMod);

                // Zone Control crit compression (owner 2026-10-21): the crit is CriticalDamageMod x Crit Damage Rating times a max
                // normal hit (the unified crit block above); on a Zone Control monster it lands at the compressed ratio instead
                var critResistMod = DamageResistanceRatingMod;
                DamageResistanceRatingMod = defender.ZcCritResistMod(attacker, CriticalDamageMod * CriticalDamageRatingMod,
                    DamageResistanceRatingBaseMod, critResistMod);
                // debug readouts: the crit's final multiple of a max normal hit, once compressed
                if (DamageResistanceRatingMod != critResistMod && DamageResistanceRatingBaseMod > 0)
                    ZcCritRatio = CriticalDamageMod * CriticalDamageRatingMod * DamageResistanceRatingMod / DamageResistanceRatingBaseMod;
            }

            if (pkBattle)
            {
                PkDamageResistanceMod = Creature.GetNegativeRatingMod(defender.GetPKDamageResistRating());

                DamageResistanceRatingMod = Creature.AdditiveCombine(DamageResistanceRatingMod, PkDamageResistanceMod);
            }

            // get shield modifier
            ShieldMod = defender.GetShieldMod(attacker, DamageType, Weapon);
            if (isVitalDrainDamage)
                ShieldMod = 1.0f;

            // calculate final output damage
            Damage = DamageBeforeMitigation * ArmorMod * ShieldMod * ResistanceMod * DamageResistanceRatingMod;

            // Crushing Blow as a crit-damage bonus (owner 2026-11-26): x (1 + bonus) on the crit's final damage, after the crit
            // compression folded into DamageResistanceRatingMod above (1 off the endgame path)
            if (IsCritical)
                Damage *= CrushCritBonusMod * SetCritDamageMod;

            // Shield Arc charm (owner 2026-10-22): sword and shield's own damage bonus on a monster (1 when it does not apply)
            if (playerAttacker != null && playerDefender == null)
            {
                Damage *= attacker.ShieldArcDamageMod(Weapon, defender);
                // Improved Cleave charm (owner 2026-10-25): the two-hander's own damage bonus, every hit (1 when it does not apply)
                Damage *= attacker.ImprovedCleaveDamageMod(Weapon, defender);
            }

            // Apply split arrow damage multiplier if this is a split arrow
            if (DamageSource.GetProperty(PropertyBool.IsSplitArrow) == true)
            {
                // the damage fixed at the SHOT (Creature_Missile stamps it on each split arrow - zone lock 2026-10-07: a locked ZC
                // launcher's bonus split hits at T10 damage even if the player steps into a zone mid-flight); an arrow without the
                // stamp reads the launcher as before
                var splitMultiplier = (float)(DamageSource.GetProperty(PropertyFloat.SplitArrowDamageMultiplier)
                    ?? DamageSource.ProjectileLauncher?.GetProperty(PropertyFloat.SplitArrowDamageMultiplier)
                    ?? DefaultSplitArrowDamageMultiplier);
                Damage *= splitMultiplier;
            }

            // Improved Cleave charm damage share (owner 2026-10-14): set by the melee path only around a cleaved hit
            if (attacker is Creature cleaver && cleaver.PendingCleaveDamageScale is float cleaveScale)
                Damage *= cleaveScale;

            // Multi-strike balance (owner 2027-01-01): each hit of a player's double / triple strike keeps its family's share of the
            // finished damage (zone lock: none, like the scaling flat above)
            if (playerAttacker != null && AttackType.IsMultiStrike()
                && !Managers.ZoneControl.ZoneControlManager.WeaponPowerSuppressed(Weapon, playerAttacker))
            {
                MultiStrikeHitMod = Managers.WeaponScaling.WeaponScalingCombat.MultiStrikeHitMod(Weapon, AttackType, playerAttacker.PowerLevel);
                Damage *= MultiStrikeHitMod;
            }

            // NEW: Apply enrage damage reduction to the final output damage if the defender is a mob and enraged
            if (defender.IsEnraged && !(defender is Player))
            {
                var damageReduction = defender.EnrageDamageReduction ?? 0.0f; // Default to no reduction
                Damage *= (1.0f - damageReduction); // Apply reduction (e.g., 0.5 = 50% reduction)
                //Console.WriteLine($"[DEBUG] Final Mob Defender Enrage Damage Reduction Applied: {damageReduction * 100}%, Final Damage: {Damage}");
            }

            // Zone Control percent-HP floor (an option since 2026-10-01 - True Damage below is the main mechanic): a
            // monster deals at least a %HP chunk to a player. Whichever is larger - normal mitigated damage or the floor - wins.
            // Stamina/Mana guard FIXED 2026-08-21 (owner ruling): the magic path already
            // excludes vital-drain damage types (SpellProjectile.cs) but this one did not, so
            // a mob whose melee attack is Stamina- or Mana-typed applied a HEALTH-percent
            // floor to the wrong vital.
            if (defender is Player pctHpPlayer && attacker != null
                && DamageType != DamageType.Stamina && DamageType != DamageType.Mana)
            {
                var pctHpFloor = Creature.GetPercentHpFloorDamage(attacker, pctHpPlayer, IsCritical);
                // Debug readout (2026-09-02, mob->player tuning): the floor used to win SILENTLY here - the
                // extensive block showed only the final Damage, so a floored hit and a normal hit were
                // indistinguishable in the log. Recorded for BuildExtensiveDebugLog's "pctHpFloor:" line.
                DebugPctHpFloor = pctHpFloor;
                DebugPreFloorDamage = Damage;
                if (pctHpFloor > Damage)
                {
                    Damage = pctHpFloor;
                    DebugPctHpFloorWon = true;
                }
            }

            DebugDamagePrePetPhysicalMitigation = Damage;
            DebugCombatPetPhysicalMitigationMultiplier = 1.0f;
            DebugCombatPetCritDamageTakenMultiplier = 1.0f;

            // Combat pets: optional melee/missile mitigation from summon augs (parallel to SpellProjectile spell mitigation).
            if (Damage > 0 && defender is CombatPet combatPetPhysical
                && (!ServerConfig.pet_combat_summon_aug_physical_mitigation_players_only.Value || playerAttacker != null))
            {
                if (IsCritical)
                {
                    var cm = (float)ServerConfig.pet_combat_crit_damage_taken_multiplier.Value;
                    if (cm > 0 && !float.IsNaN(cm) && !float.IsInfinity(cm) && cm != 1.0f)
                    {
                        DebugCombatPetCritDamageTakenMultiplier = cm;
                        Damage *= cm;
                    }
                }

                var m = combatPetPhysical.GetPhysicalDamageTakenMultiplier();
                DebugCombatPetPhysicalMitigationMultiplier = m;
                if (m > 0 && !float.IsNaN(m) && !float.IsInfinity(m) && m != 1.0f)
                    Damage *= m;
            }

            DamageMitigated = DamageBeforeMitigation - Damage;

            // Combat pets: endgame damage dealt multiplier. Pets are exempt from Zone Control, so their ratings never
            // rescale to a v11+ monster's defenses; this is the pet system's own knob for that gap. Applied to the
            // finished hit, after DamageMitigated is booked, and only against a zone-governed monster at v11+.
            DebugCombatPetEndgameDamageDealtMultiplier = 1.0f;
            DebugCombatPetBondTierMultiplier = 1.0f;
            if (Damage > 0 && attacker is CombatPet && !(defender is Pet))
            {
                var dealtMult = (float)ServerConfig.pet_combat_endgame_damage_dealt_multiplier.Value;
                if (dealtMult > 0 && !float.IsNaN(dealtMult) && !float.IsInfinity(dealtMult) && dealtMult != 1.0f
                    && ACE.Server.Managers.ZoneControl.ZoneControlManager.EndgameRulesApplyToMonster(defender))
                {
                    DebugCombatPetEndgameDamageDealtMultiplier = dealtMult;
                    Damage *= dealtMult;
                }

                // Bond scaling by tier (owner 2026-11-30): a monster's tier defenses cut pet damage more each tier above
                // 11; a pet closes that gap in step with its bond (PetBondTierScaling). Every number is a live property.
                if (ServerConfig.pet_bond_tier_scaling_enabled.Value && attacker is CombatPet bondPet)
                {
                    var gap = ACE.Server.Managers.ZoneControl.ZoneControlManager.PetTierGapFor(defender, out var monsterTier);
                    var firstTier = (int)Math.Max(12, ServerConfig.pet_bond_tier_scaling_first_tier.Value);
                    if (gap > 1.0 && monsterTier >= firstTier)
                    {
                        var needed = PetBondTierScaling.BondNeeded(monsterTier, ServerConfig.pet_bond_tier_scaling_bond_first_tier.Value,
                            ServerConfig.pet_bond_tier_scaling_bond_per_tier.Value, firstTier);
                        var bondMult = (float)PetBondTierScaling.Multiplier(gap, bondPet.GetBondLevelForTierScaling(), needed,
                            ServerConfig.pet_bond_tier_scaling_max_gap.Value);
                        if (bondMult > 1.0f && !float.IsNaN(bondMult) && !float.IsInfinity(bondMult))
                        {
                            DebugCombatPetBondTierMultiplier = bondMult;
                            Damage *= bondMult;
                        }
                    }
                }
            }

            // Salvage Bag weapon traits (owner 2026-11-28): the Feeble bane lowers a hit made with that weapon. Applied to the
            // finished hit like the pet multiplier above; the gauntlets' pct-HP amount below is never scaled by it. Health
            // hits only, like True Damage below.
            // Whether the hit landed is read BEFORE the trait: with bag_trait_feeble_damage at 1 the normal hit becomes 0,
            // and key 44, Life on Hit and the zone's damage-taken multiplier below must not be switched off by a bane.
            var landedBeforeTraits = Damage > 0;
            if (Damage > 0 && playerAttacker != null && DamageType != DamageType.Stamina && DamageType != DamageType.Mana)
            {
                WeaponTraitDealtMod = WeaponTraits.DamageDealtMod(Weapon, playerAttacker);
                if (WeaponTraitDealtMod != 1.0f)
                    Damage *= WeaponTraitDealtMod;
            }

            // TRUE DAMAGE (owner 2026-10-01, the main Zone Control monster damage): the zone's fixed amount on top of the
            // landed hit, after every defense step and after DamageMitigated is booked (same pattern as key 44 below).
            // Only life augs (incl. Triune) reduce it - inside GetTrueDamage. Health hits only, like the %HP floor.
            if (defender is Player truePlayer && attacker != null && !(attacker is Player)
                && DamageType != DamageType.Stamina && DamageType != DamageType.Mana)
            {
                TrueDamage = Creature.GetTrueDamage(attacker, truePlayer, IsCritical);
                Damage += TrueDamage;

                // per-monster DAMAGE MULTIPLIER (owner 2026-10-03, Bestiary): the whole landed hit, normal + True Damage
                // (a slow swinger like the Kraken hits harder per swing; < 1 softens a monster). 1.0 unless set.
                var damageMult = ACE.Server.Managers.ZoneControl.ZoneControlManager.MonsterDamageMultForKind(attacker, truePlayer, CombatType);
                if (damageMult != 1f)
                {
                    Damage *= damageMult;
                    TrueDamage *= damageMult;
                }
            }

            // Salvage Bag weapon traits (owner 2026-11-28): the Vulnerable bane on a weapon the defender wields raises the
            // whole landed hit, normal part and True Damage. Health hits only: a stamina or mana hit is not scaled.
            if (Damage > 0 && playerDefender != null && DamageType != DamageType.Stamina && DamageType != DamageType.Mana)
            {
                WeaponTraitTakenMod = WeaponTraits.DamageTakenMod(playerDefender);
                if (WeaponTraitTakenMod != 1.0f)
                {
                    Damage *= WeaponTraitTakenMod;
                    TrueDamage *= WeaponTraitTakenMod;
                }
            }

            // Zone Control pct-HP damage special (key 44, gauntlets): flat pct of the defender's max HP,
            // added AFTER DamageMitigated is booked so no crit/armor/DRR/pet mitigation touches it (and the
            // mitigation figure does not go negative). Player attacker vs a zone-profiled monster only;
            // the NO-KILL rule, immune bool and per-character cooldown live in Player.ZcTryPctHpDamage.
            var pctHpAdd = 0f;
            if (landedBeforeTraits && playerAttacker != null && playerDefender == null)
            {
                pctHpAdd = playerAttacker.ZcTryPctHpDamage(defender);
                playerAttacker.ZcTryLifeOnHit(defender);            // key 48 Life on Hit (heals the attacker; cooldown inside)
            }

            // zone / tier / rank DAMAGE TAKEN multiplier (owner 2026-10-05, stat monster_damage_taken_mult): the whole landed hit
            // on a Zone Control monster, key 44 included - the "more HP" knob. 1.0 unless set. Key 44 is only ever scaled DOWN
            // by it: above 1 its NO-KILL amount would become a killing blow.
            var takenMult = landedBeforeTraits && playerDefender == null
                ? ACE.Server.Managers.ZoneControl.ZoneControlManager.MonsterDamageTakenMultFor(defender,
                    // per attack type (owner 2026-10-12): a player's swing is melee, a shot is missile
                    playerAttacker == null ? ACE.Server.Managers.ZoneControl.ZoneControlManager.ZcAttackKind.None
                    : CombatType == CombatType.Missile ? ACE.Server.Managers.ZoneControl.ZoneControlManager.ZcAttackKind.Missile
                    : ACE.Server.Managers.ZoneControl.ZoneControlManager.ZcAttackKind.Melee) : 1f;
            // An Explosive Arrow's splash starts from this value. The defender's own Vulnerable factor is taken out of it:
            // it belongs to this target only, and each splash target takes its own (Player.ApplyRingSpellAreaDamage).
            DamageBeforeZoneTaken = WeaponTraitTakenMod > 0f && WeaponTraitTakenMod != 1.0f ? Damage / WeaponTraitTakenMod : Damage;
            Damage = Damage * takenMult + pctHpAdd * Math.Min(takenMult, 1f);

            //Console.WriteLine($"[DEBUG] Final Damage: {Damage}");
            return Damage;
        }

        private static Quadrant GetQuadrant(Creature defender, Creature attacker, AttackHeight attackHeight, WorldObject damageSource)
        {
            var quadrant = attackHeight.ToQuadrant();

            var wo = damageSource.CurrentLandblock != null ? damageSource : attacker;

            quadrant |= wo.GetRelativeDir(defender);

            return quadrant;
        }

        /// <summary>
        /// Scans the target creature's resistances across all damage types (Slash, Pierce, Bludgeon,
        /// Fire, Cold, Acid, Electric, Nether) and returns the type to which the target has the
        /// highest resistance modifier (i.e. the weakest resistance / easiest to exploit).
        /// </summary>
        public static DamageType GetWeakestElement(Creature defender, Creature attacker, WorldObject weapon)
        {
            if (defender == null) return DamageType.Fire;

            var elements = new[]
            {
                DamageType.Slash,
                DamageType.Pierce,
                DamageType.Bludgeon,
                DamageType.Fire,
                DamageType.Cold,
                DamageType.Acid,
                DamageType.Electric,
                DamageType.Nether
            };

            DamageType weakest = DamageType.Fire;
            double maxScore = -1.0;

            // Calculate target's average base armor level (default to 100 if none)
            double avgBaseArmor = 100.0;
            if (defender.Biota.PropertiesBodyPart != null && defender.Biota.PropertiesBodyPart.Count > 0)
            {
                avgBaseArmor = defender.Biota.PropertiesBodyPart.Values.Average(bp => bp.BaseArmor);
            }
            else if (defender.ArmorLevel.HasValue)
            {
                avgBaseArmor = defender.ArmorLevel.Value;
            }

            var attackSkill = attacker?.GetCreatureSkill(attacker.GetCurrentWeaponSkill());

            foreach (var dt in elements)
            {
                var resistType = Creature.GetResistanceType(dt);
                var weaponResistanceMod = WorldObject.GetWeaponResistanceModifier(weapon, attacker, attackSkill, dt);
                
                // Pass the real attacker + weapon so rending/cleaving/WeaponResistanceMod
                // are factored in — this mirrors what DoCalculateDamage uses and ensures
                // Prismatic Strike / Explosive Arrow pick the element that actually deals
                // the most damage with the current weapon equipped.
                var resistMod = defender.GetResistanceMod(resistType, attacker, weapon, weaponResistanceMod);
                
                // 2. Get target's armor multiplier against this element
                var armorVsType = defender.GetArmorVsType(dt);
                
                // 3. Compute effective armor and resulting damage multiplier (100 / (100 + AL))
                var effectiveArmor = avgBaseArmor * armorVsType;
                var armorMod = 100.0 / (100.0 + effectiveArmor);
                
                // 4. Combined score representing final damage ratio
                var score = resistMod * armorMod;

                if (score > maxScore)
                {
                    maxScore = score;
                    weakest = dt;
                }
            }

            return weakest;
        }

        /// <summary>
        /// Returns the chance for creature to avoid monster attack
        /// </summary>
        public float GetEvadeChance(Creature attacker, Creature defender)
        {
            AccuracyMod = attacker.GetAccuracyMod(Weapon);

            EffectiveAttackSkill = attacker.GetEffectiveAttackSkill();

            // v11+ attack-skill floor: ensure endgame monsters can land hits vs very high player defense.
            if (defender is Player zcPlayer)
            {
                var skillFloor = Creature.GetZoneAttackSkillFloor(attacker, zcPlayer);
                if (skillFloor > EffectiveAttackSkill)
                    EffectiveAttackSkill = skillFloor;
            }

            //var attackType = attacker.GetCombatType();

            EffectiveDefenseSkill = defender.GetEffectiveDefenseSkill(CombatType);

            var evadeChance = CombatType == CombatType.Missile
                ? 1.0f - SkillCheck.GetMissileCombatSkillChance(EffectiveAttackSkill, EffectiveDefenseSkill)
                : 1.0f - SkillCheck.GetMeleeCombatSkillChance(EffectiveAttackSkill, EffectiveDefenseSkill);
            return (float)evadeChance;
        }

        /// <summary>
        /// Returns the base damage for a player attacker
        /// </summary>
        public void GetBaseDamage(Player attacker)
        {
            if (DamageSource.ItemType == ItemType.MissileWeapon)
            {
                DamageType = DamageSource.W_DamageType;

                // handle prismatic arrows
                if (DamageType == DamageType.Base)
                {
                    if (Weapon != null && Weapon.W_DamageType != DamageType.Undef)
                        DamageType = Weapon.W_DamageType;
                    else
                        DamageType = DamageType.Pierce;
                }
            }
            else
                DamageType = attacker.GetDamageType(false, CombatType.Melee);

            if (attacker.HasOmnistrike && CharmSettingsManager.Omnistrike.Enabled && attacker.CombatMode == CombatMode.Melee)
            {
                var weakestElement = GetWeakestElement(Defender, attacker, Weapon);
                DamageType = weakestElement;
            }

            // TODO: combat maneuvers for player?
            BaseDamageMod = attacker.GetBaseDamageMod(DamageSource);

            // some quest bows can have built-in damage bonus
            if (Weapon?.WeenieType == WeenieType.MissileLauncher)
                BaseDamageMod.DamageBonus += Weapon.Damage ?? 0;

            if (DamageSource.ItemType == ItemType.MissileWeapon)
                BaseDamageMod.ElementalBonus = WorldObject.GetMissileElementalDamageBonus(Weapon, attacker, DamageType);

            BaseDamage = (float)ThreadSafeRandom.Next(BaseDamageMod.MinDamage, BaseDamageMod.MaxDamage);
            BaseDamageRoll = BaseDamage;
            BaseDamageRollMin = BaseDamageMod.MinDamage;
            BaseDamageRollMax = BaseDamageMod.MaxDamage;
        }

        /// <summary>
        /// Returns the base damage for a non-player attacker
        /// </summary>
        public void GetBaseDamage(Creature attacker, MotionCommand motionCommand, AttackHook attackHook)
        {
            AttackPart = attacker.GetAttackPart(motionCommand, attackHook);
            if (AttackPart.Value == null)
            {
                GeneralFailure = true;
                return;
            }

            BaseDamageMod = attacker.GetBaseDamage(AttackPart.Value);
            BaseDamage = (float)ThreadSafeRandom.Next(BaseDamageMod.MinDamage, BaseDamageMod.MaxDamage);
            BaseDamageRoll = BaseDamage;
            BaseDamageRollMin = BaseDamageMod.MinDamage;
            BaseDamageRollMax = BaseDamageMod.MaxDamage;

            DamageType = attacker.GetDamageType(AttackPart.Value, CombatType);
        }

        /// <summary>
        /// Returns a body part for a player defender
        /// </summary>
        public void GetBodyPart(AttackHeight attackHeight)
        {
            // select random body part @ current attack height
            BodyPart = BodyParts.GetBodyPart(attackHeight);
        }

        public static readonly Quadrant LeftRight = Quadrant.Left | Quadrant.Right;
        public static readonly Quadrant FrontBack = Quadrant.Front | Quadrant.Back;

        /// <summary>
        /// Returns a body part for a creature defender
        /// </summary>
        public void GetBodyPart(Creature defender, Quadrant quadrant)
        {
            // get cached body parts table
            var bodyParts = Creature.GetBodyParts(defender.WeenieClassId);

            // rng roll for body part
            var bodyPart = bodyParts.RollBodyPart(quadrant);

            if (bodyPart == CombatBodyPart.Undefined)
            {
                log.Debug($"DamageEvent.GetBodyPart({defender?.Name} ({defender?.Guid}) ) - couldn't find body part for wcid {defender.WeenieClassId}, Quadrant {quadrant}");
                Evaded = true;
                return;
            }

            //Console.WriteLine($"AttackHeight: {AttackHeight}, Quadrant: {quadrant & FrontBack}{quadrant & LeftRight}, AttackPart: {bodyPart}");

            defender.Biota.PropertiesBodyPart.TryGetValue(bodyPart, out var value);
            PropertiesBodyPart = new KeyValuePair<CombatBodyPart, PropertiesBodyPart>(bodyPart, value);

            // select random body part @ current attack height
            /*BiotaPropertiesBodyPart = BodyParts.GetBodyPart(defender, attackHeight);

            if (BiotaPropertiesBodyPart == null)
            {
                Evaded = true;
                return;
            }*/

            CreaturePart = new Creature_BodyPart(defender, PropertiesBodyPart);
        }

        public void ShowInfo(Creature creature)
        {
            var targetInfo = PlayerManager.GetOnlinePlayer(creature.DebugDamageTarget);
            if (targetInfo == null)
            {
                creature.DebugDamage = Creature.DebugDamageType.None;
                return;
            }

            // setup
            var info = $"Attacker: {Attacker.Name} ({Attacker.Guid})\n";
            info += $"Defender: {Defender.Name} ({Defender.Guid})\n";

            info += $"CombatType: {CombatType}\n";

            info += $"DamageSource: {DamageSource.Name} ({DamageSource.Guid})\n";
            info += $"DamageType: {DamageType}\n";

            var weaponName = Weapon != null ? $"{Weapon.Name} ({Weapon.Guid})" : "None\n";
            info += $"Weapon: {weaponName}\n";

            info += $"AttackType: {AttackType}\n";
            info += $"AttackHeight: {AttackHeight}\n";

            // lifestone protection
            if (LifestoneProtection)
                info += $"LifestoneProtection: {LifestoneProtection}\n";

            // evade
            if (AccuracyMod != 0.0f && AccuracyMod != 1.0f)
                info += $"AccuracyMod: {AccuracyMod}\n";

            info += $"EffectiveAttackSkill: {EffectiveAttackSkill}\n";
            info += $"EffectiveDefenseSkill: {EffectiveDefenseSkill}\n";

            if (Attacker.Overpower != null)
                info += $"Overpower: {Overpower} ({Creature.GetOverpowerChance(Attacker, Defender)})\n";

            info += $"EvasionChance: {EvasionChance}\n";
            info += $"Evaded: {Evaded}\n";

            if (!(Attacker is Player))
            {
                if (AttackMotion != null)
                    info += $"AttackMotion: {AttackMotion}\n";
                if (AttackPart.Value != null)
                    info += $"AttackPart: {AttackPart.Key}\n";
            }

            // base damage
            if (BaseDamageMod != null)
                info += $"BaseDamageRange: {BaseDamageMod.Range}\n";


            info += $"BaseDamage: {BaseDamage}\n";

            // damage modifiers
            info += $"AttributeMod: {AttributeMod}\n";

            if (PowerMod != 0.0f && PowerMod != 1.0f)
                info += $"PowerMod: {PowerMod}\n";

            if (SlayerMod != 0.0f && SlayerMod != 1.0f)
                info += $"SlayerMod: {SlayerMod}\n";

            if (BaseDamageMod != null)
            {
                if (BaseDamageMod.DamageBonus != 0)
                    info += $"DamageBonus: {BaseDamageMod.DamageBonus}\n";

                if (BaseDamageMod.DamageMod != 0.0f && BaseDamageMod.DamageMod != 1.0f)
                    info += $"DamageMod: {BaseDamageMod.DamageMod}\n";

                if (BaseDamageMod.ElementalBonus != 0)
                    info += $"ElementalDamageBonus: {BaseDamageMod.ElementalBonus}\n";
            }

            // critical hit
            info += $"CriticalChance: {CriticalChance}\n";
            info += $"CriticalHit: {IsCritical}\n";

            if (CriticalDefended)
                info += $"CriticalDefended: {CriticalDefended}\n";

            if (CriticalDamageMod != 0.0f && CriticalDamageMod != 1.0f)
                info += $"CriticalDamageMod: {CriticalDamageMod}\n";

            if (CriticalDamageRatingMod != 0.0f && CriticalDamageRatingMod != 1.0f)
                info += $"CriticalDamageRatingMod: {CriticalDamageRatingMod}\n";

            // damage ratings
            if (DamageRatingBaseMod != 0.0f && DamageRatingBaseMod != 1.0f)
                info += $"DamageRatingBaseMod: {DamageRatingBaseMod}\n";

            if (HeritageMod != 0.0f && HeritageMod != 1.0f)
                info += $"HeritageMod: {HeritageMod}\n";

            if (RecklessnessMod != 0.0f && RecklessnessMod != 1.0f)
                info += $"RecklessnessMod: {RecklessnessMod}\n";

            if (SneakAttackMod != 0.0f && SneakAttackMod != 1.0f)
                info += $"SneakAttackMod: {SneakAttackMod}\n";

            if (PkDamageMod != 0.0f && PkDamageMod != 1.0f)
                info += $"PkDamageMod: {PkDamageMod}\n";

            if (DamageRatingMod != 0.0f && DamageRatingMod != 1.0f)
                info += $"DamageRatingMod: {DamageRatingMod}\n";

            if (BodyPart != 0)
            {
                // player body part
                info += $"BodyPart: {BodyPart}\n";
            }
            if (Armor != null && Armor.Count > 0)
            {
                info += $"Armors: {string.Join(", ", Armor.Select(i => i.Name))}\n";
            }

            if (CreaturePart != null)
            {
                // creature body part
                info += $"BodyPart: {PropertiesBodyPart.Key}\n";
                info += $"BaseArmor: {CreaturePart.Biota.Value.BaseArmor}\n";
            }

            // damage mitigation
            if (ArmorMod != 0.0f && ArmorMod != 1.0f)
                info += $"ArmorMod: {ArmorMod}\n";

            if (ResistanceMod != 0.0f && ResistanceMod != 1.0f)
                info += $"ResistanceMod: {ResistanceMod}\n";

            if (ShieldMod != 0.0f && ShieldMod != 1.0f)
                info += $"ShieldMod: {ShieldMod}\n";

            if (WeaponResistanceMod != 0.0f && WeaponResistanceMod != 1.0f)
                info += $"WeaponResistanceMod: {WeaponResistanceMod}\n";

            if (DamageResistanceRatingBaseMod != 0.0f && DamageResistanceRatingBaseMod != 1.0f)
                info += $"DamageResistanceRatingBaseMod: {DamageResistanceRatingBaseMod}\n";

            if (ZcCritRatio > 0.0f)
                info += $"CritCompressed: {ZcCritRatio:F2}x a max normal hit (CriticalDamageResistanceRatingMod not used)\n";
            else if (CriticalDamageResistanceRatingMod != 0.0f && CriticalDamageResistanceRatingMod != 1.0f)
                info += $"CriticalDamageResistanceRatingMod: {CriticalDamageResistanceRatingMod}\n";

            if (IsCritical && SetCritDamageMod != 1.0f)
                info += $"SetCritDamageMod: {SetCritDamageMod:F4} (Dexterous set, on the final crit)\n";
            if (IsCritical && CrushCritBonusMod != 1.0f)
                info += $"CrushCritBonusMod: {CrushCritBonusMod:F4} (Crushing Blow, on the final crit)\n";

            if (MultiStrikeHitMod != 1.0f)
                info += $"MultiStrikeHitMod: {MultiStrikeHitMod:F4} (on the finished hit, in DamageMitigated too)\n";

            if (PkDamageResistanceMod != 0.0f && PkDamageResistanceMod != 1.0f)
                info += $"PkDamageResistanceMod: {PkDamageResistanceMod}\n";

            if (DamageResistanceRatingMod != 0.0f && DamageResistanceRatingMod != 1.0f)
                info += $"DamageResistanceRatingMod: {DamageResistanceRatingMod}\n";

            if (IgnoreMagicArmor)
                info += $"IgnoreMagicArmor: {IgnoreMagicArmor}\n";
            if (IgnoreMagicResist)
                info += $"IgnoreMagicResist: {IgnoreMagicResist}\n";

            // final damage
            info += $"DamageBeforeMitigation: {DamageBeforeMitigation}\n";
            info += $"DamageMitigated: {DamageMitigated}\n";
            if (WeaponTraitDealtMod != 1.0f)
                info += $"WeaponTraitDealtMod: {WeaponTraitDealtMod:F4} (Feeble, on the finished hit)\n";
            if (WeaponTraitTakenMod != 1.0f)
                info += $"WeaponTraitTakenMod: {WeaponTraitTakenMod:F4} (Vulnerable, on the whole landed hit)\n";
            info += $"Damage: {Damage}\n";

            info += "----";

            targetInfo.Session.Network.EnqueueSend(new GameMessageSystemChat(info, ChatMessageType.Broadcast));
        }

        public void HandleLogging(Creature attacker, Creature defender)
        {
            if (attacker != null && (attacker.DebugDamage & Creature.DebugDamageType.Attacker) != 0)
            {
                ShowInfo(attacker);
            }
            if (defender != null && (defender.DebugDamage & Creature.DebugDamageType.Defender) != 0)
            {
                ShowInfo(defender);
            }
        }

        private void HandleExtensiveDebugLogging(Creature attacker, Creature defender)
        {
            if (ServerConfig.damage_event_debug_server_log.Value && attacker != null && defender != null)
            {
                if (!ServerConfig.damage_event_debug_only_nonplayer_attackers.Value || attacker is not Player)
                {
                    if (defender is Player || defender is CombatPet)
                        log.Info(BuildExtensiveDebugLog(attacker, defender));
                }
            }

            if (ServerConfig.pet_combat_outgoing_damage_event_debug_log.Value
                && attacker is CombatPet petAttacker
                && defender != null)
            {
                log.Info(BuildCombatPetOutgoingDebugLine(petAttacker, defender));
            }

            // Weapon-scaling tuning aid: player -> mob OUTGOING hits — the case the defender-side
            // logger above deliberately excludes (defender must be Player/CombatPet there).
            if (ServerConfig.damage_event_debug_player_vs_mob.Value
                && attacker is Player && defender != null && !(defender is Player))
            {
                log.Info(BuildExtensiveDebugLog(attacker, defender));
            }
        }

        private string BuildCombatPetOutgoingDebugLine(CombatPet pet, Creature defender)
        {
            var baseLine = BaseDamageMod != null
                ? $"baseRolled={BaseDamage:F2} range={BaseDamageMod.Range} bonus={BaseDamageMod.DamageBonus} lumFlat={DebugLuminanceFlatDamageBonus}"
                : $"baseRolled={BaseDamage:F2} lumFlat={DebugLuminanceFlatDamageBonus}";
            return
                $"[CombatPetOutgoing] pet={pet.Name} petWcid={pet.WeenieClassId} tgt={defender.Name} tgtWcid={defender.WeenieClassId} {CombatType} {DamageType} evade={Evaded} crit={IsCritical} {baseLine} preMit={DamageBeforeMitigation:F2} endgameDealtMult={DebugCombatPetEndgameDamageDealtMultiplier:F2} final={Damage:F2} bondTierMult={DebugCombatPetBondTierMultiplier:F2}";
        }

        private string BuildExtensiveDebugLog(Creature attacker, Creature defender)
        {
            var sb = new StringBuilder(3072);
            sb.AppendLine("=== DamageEvent.Debug melee/missile ===");
            AppendCreatureLine(sb, "Attacker", attacker);
            AppendCreatureLine(sb, "Defender", defender);
            if (defender is CombatPet cpOwner)
            {
                var o = cpOwner.P_PetOwner;
                sb.AppendLine($"PetOwner: {(o == null ? "<null>" : $"{o.Name} ({o.Guid})")}");
            }

            sb.AppendLine(
                $"combatType={CombatType} damageType={DamageType} attackType={AttackType} attackHeight={AttackHeight} generalFailure={GeneralFailure}");
            sb.AppendLine(
                $"defender.invincible={defender.Invincible} lifestone={LifestoneProtection} overpower={Overpower} evaded={Evaded} crit={IsCritical} critDefended={CriticalDefended}");

            sb.AppendLine(
                $"evasion: chance={EvasionChance:F4} effAtk={EffectiveAttackSkill} effDef={EffectiveDefenseSkill} accuracyMod={AccuracyMod:F4}");
            if (Weapon != null)
                sb.AppendLine($"weapon: {Weapon.Name} ({Weapon.Guid}) wcid={Weapon.WeenieClassId} missile={Weapon.IsMissileWeapon}");
            else
                sb.AppendLine("weapon: <none>");

            if (BaseDamageMod != null)
                sb.AppendLine($"baseDamage: rolled={BaseDamage} range={BaseDamageMod.Range} lumFlatBonus={DebugLuminanceFlatDamageBonus} wsFlatBonus={WeaponScalingFlatBonus:F1} bonus={BaseDamageMod.DamageBonus} mod={BaseDamageMod.DamageMod:F4} elemental={BaseDamageMod.ElementalBonus}");
            else
                sb.AppendLine($"baseDamage: rolled={BaseDamage} (no BaseDamageMod) lumFlatBonus={DebugLuminanceFlatDamageBonus}");

            sb.AppendLine(
                $"preArmor: attrMod={AttributeMod:F4} powerMod={PowerMod:F4} slayerMod={SlayerMod:F4} dmgRatingMod={DamageRatingMod:F4} (baseDR={DamageRatingBaseMod:F4} reck={RecklessnessMod:F4} sneak={SneakAttackMod:F4} heritage={HeritageMod:F4} pkDR={PkDamageMod:F4})");
            if (IsCritical)
                sb.AppendLine(
                    $"crit: chance={CriticalChance:F4} critDmgMod={CriticalDamageMod:F4} critDRatingMod={CriticalDamageRatingMod:F4}");
            sb.AppendLine($"DamageBeforeMitigation={DamageBeforeMitigation:F4}");

            if (BodyPart != 0)
                sb.AppendLine($"bodyPart(player)={BodyPart}");
            if (CreaturePart != null)
                sb.AppendLine($"bodyPart(creature)={PropertiesBodyPart.Key} baseArmor={CreaturePart.Biota.Value.BaseArmor}");
            if (Armor != null && Armor.Count > 0)
                sb.AppendLine($"armorLayers: count={Armor.Count} names={string.Join(", ", Armor.Take(8).Select(a => a.Name))}");

            var ownerResistNote = float.IsNaN(DebugCombatPetOwnerResistanceMod) ? "" : $" ownerResistMod={DebugCombatPetOwnerResistanceMod:F4}";
            sb.AppendLine(
                $"mitigation: armorMod={ArmorMod:F4} resistMod={ResistanceMod:F4}{ownerResistNote} shieldMod={ShieldMod:F4} weapResistMod={WeaponResistanceMod:F4} drrMod={DamageResistanceRatingMod:F4} (drrBase={DamageResistanceRatingBaseMod:F4} critDRR={CriticalDamageResistanceRatingMod:F4} pkDRR={PkDamageResistanceMod:F4})");

            if (defender.IsEnraged && defender is not Player)
                sb.AppendLine($"defender enrage damageReduction={defender.EnrageDamageReduction:F4} (applied to final Damage before pet mit)");

            if (DamageSource?.GetProperty(PropertyBool.IsSplitArrow) == true)
                sb.AppendLine("splitArrow: multiplier applied to final Damage");

            if (MultiStrikeHitMod != 1.0f)
                sb.AppendLine($"multiStrike: hitMod={MultiStrikeHitMod:F4} (applied to final Damage)");

            sb.AppendLine(
                $"final: prePetPhysicalMit={DebugDamagePrePetPhysicalMitigation:F4} petCritMult={DebugCombatPetCritDamageTakenMultiplier:F4} petPhysicalMult={DebugCombatPetPhysicalMitigationMultiplier:F4} Damage={Damage:F4} mitigated(from preArmor pipeline)={DamageMitigated:F4}");
            if (WeaponTraitDealtMod != 1.0f || WeaponTraitTakenMod != 1.0f)   // Salvage Bag banes: Feeble (attacker's weapon), Vulnerable (defender's)
                sb.AppendLine($"weaponTraits: dealtMod={WeaponTraitDealtMod:F4} takenMod={WeaponTraitTakenMod:F4} (in final Damage and trueDamage)");
            sb.AppendLine($"defenderHealth: current={defender.Health.Current} max={defender.Health.MaxValue}");
            // mob->player only (2026-09-02): the pct-of-max-HP floor, the pre-floor damage, and whether the floor won
            if (defender is Player)
                sb.AppendLine($"pctHpFloor: value={DebugPctHpFloor:F2} preFloor={DebugPreFloorDamage:F2} won={DebugPctHpFloorWon} trueDamage={TrueDamage:F2}");
            // aug curves (owner 2026-10-02): whether this tier replaced the aug parts, and the cut each curve gave
            if (defender is Player curveP && Creature.ZoneAugCurveProfile(attacker) is ACE.Server.Managers.ZoneScaling.EvaluatedProfile curveZp)
                sb.AppendLine($"augCurves: on lifeCut={Creature.ZoneLifeAugCut(curveZp, curveP):F4} itemCut={Creature.ZoneItemAugCut(curveZp, curveP):F4} (life {curveP.EffectiveLifeAugCount}, item {curveP.EffectiveItemAugCount})");

            AppendLuminanceCombatSnapshot(sb, "Attacker luminance", attacker);
            AppendLuminanceCombatSnapshot(sb, "Defender luminance", defender);
            if (defender is CombatPet pet)
            {
                sb.AppendLine(
                    $"CombatPet itemAug: attackMod={pet.ItemAugAttackMod:F4} defenseMod={pet.ItemAugDefenseMod:F4} dmgBonus={pet.ItemAugDamageBonus} armorBonus={pet.ItemAugArmorBonus} lifeAugPR={pet.LifeAugProtectionRating:F4}");
                sb.AppendLine(
                    $"CombatPet mit config: augPhys enabled={ServerConfig.pet_combat_summon_aug_physical_mitigation_enabled.Value} playersOnly={ServerConfig.pet_combat_summon_aug_physical_mitigation_players_only.Value} bondPhys enabled={ServerConfig.pet_bond_physical_mitigation_enabled.Value} physMult={ServerConfig.pet_combat_physical_damage_taken_multiplier.Value:F4} critMult={ServerConfig.pet_combat_crit_damage_taken_multiplier.Value:F4}");
                sb.AppendLine(
                    $"CombatPet resist config: useOwnerPipeline={ServerConfig.pet_combat_resistance_use_owner_pipeline.Value} ownerBlend={ServerConfig.pet_combat_resistance_owner_blend.Value:F4} appliedResistMod={DebugAppliedResistanceMod:F4}");
                sb.AppendLine(
                    $"CombatPet resist bond scaling: enabled={ServerConfig.pet_combat_resistance_owner_blend_scale_with_bond.Value} scale={ServerConfig.pet_combat_resistance_owner_blend_bond_scale.Value:F4}");
            }

            if (attacker is not Player && AttackPart.Value != null)
                sb.AppendLine($"creature attackPart={AttackPart.Key}");

            sb.AppendLine("=== end DamageEvent.Debug ===");
            return sb.ToString();
        }

        private static void AppendCreatureLine(StringBuilder sb, string label, Creature c)
        {
            if (c == null)
            {
                sb.AppendLine($"{label}: <null>");
                return;
            }
            string kind;
            if (c is Player)
                kind = "Player";
            else if (c is CombatPet)
                kind = "CombatPet";
            else
                kind = "Creature";
            sb.AppendLine($"{label}: {c.Name} ({c.Guid}) kind={kind} wcid={c.WeenieClassId} level={c.Level}");
        }

        private static void AppendLuminanceCombatSnapshot(StringBuilder sb, string label, Creature c)
        {
            if (c == null)
                return;
            sb.AppendLine(
                $"{label}: summon={(c.LuminanceAugmentSummonCount ?? 0)} melee={(c.LuminanceAugmentMeleeCount ?? 0)} missile={(c.LuminanceAugmentMissileCount ?? 0)} meleeD={(c.LuminanceAugmentMeleeDefenseCount ?? 0)} missileD={(c.LuminanceAugmentMissileDefenseCount ?? 0)} war={(c.LuminanceAugmentWarCount ?? 0)} void={(c.LuminanceAugmentVoidCount ?? 0)}");
            var md = c.GetCreatureSkill(Skill.MeleeDefense);
            var mid = c.GetCreatureSkill(Skill.MissileDefense);
            sb.AppendLine(
                $"{label} skills: MeleeDefense.current={(md?.Current ?? 0)} MissileDefense.current={(mid?.Current ?? 0)}");
        }

        public AttackConditions AttackConditions
        {
            get
            {
                var attackConditions = new AttackConditions();

                if (CriticalDefended)
                    attackConditions |= AttackConditions.CriticalProtectionAugmentation;
                if (RecklessnessMod > 1.0f)
                    attackConditions |= AttackConditions.Recklessness;
                if (SneakAttackMod > 1.0f)
                    attackConditions |= AttackConditions.SneakAttack;
                if (Overpower)
                    attackConditions |= AttackConditions.Overpower;

                return attackConditions;
            }
        }
    }
}
