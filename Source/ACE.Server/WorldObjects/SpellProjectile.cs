using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using ACE.Common;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Managers;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects.Entity;

namespace ACE.Server.WorldObjects
{
    public partial class SpellProjectile : WorldObject
    {
        private static readonly log4net.ILog log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const float DefaultSpellAttributeMult = 0.25f;
        public Spell Spell;
        public ProjectileSpellType SpellType { get; set; }

        public Position SpawnPos { get; set; }
        public float DistanceToTarget { get; set; }
        public uint LifeProjectileDamage { get; set; }

        public SpellProjectileInfo Info { get; set; }

        /// <summary>
        /// Only set to true when this spell was launched by using the built-in spell on a caster
        /// </summary>
        public bool IsWeaponSpell { get; set; }

        /// <summary>
        /// If a spell projectile is from a proc source,
        /// make sure there is no attempt to re-proc again when the spell projectile hits
        /// </summary>
        public bool FromProc { get; set; }

        /// <summary>The hit-gate school worked out at LAUNCH (CreateSpellProjectiles): a proc streak asks the school of the attack
        /// that fired it, even when its caster changed combat mode or took the jewel off before it landed.</summary>
        public ACE.Server.Managers.ZoneControl.TierHitGate.AttackSchool? GateSchool { get; set; }

        public int DebugVelocity;

        /// <summary>True for Fork-spawned secondary projectiles — prevents recursive forking.</summary>
        public bool IsForkProjectile { get; set; }

        /// <summary>A Fork projectile whose primary bolt was HAND-CAST. Forks always launch with FromProc (their proc-style damage
        /// path), so the low-tier PROC resist reads this to leave a hand-cast's forks alone (a proc bolt's forks stay gated).</summary>
        public bool HandCastFork { get; set; }

        /// <summary>[PetTrace] per-collision capture of CalculateDamage's terms; null when the trace is off.</summary>
        public PetTrace.SpellTrace Trace;

        /// <summary>Damage multiplier applied at the end of CalculateDamage. Used by Fork charm tiers (0.50 / 0.75 / 1.00).</summary>
        public float ForkDamageMult { get; set; } = 1.0f;

        /// <summary>
        /// Captured at spawn when <see cref="ProjectileSource"/> is set; do not re-read ClassicRingAoe at impact.
        /// </summary>
        private bool _isPlayerRingVisualOnly;

        /// <summary>
        /// A new biota be created taking all of its values from weenie.
        /// </summary>
        public SpellProjectile(Weenie weenie, ObjectGuid guid) : base(weenie, guid)
        {
            SetEphemeralValues();
        }

        /// <summary>
        /// Restore a WorldObject from the database.
        /// </summary>
        public SpellProjectile(Biota biota) : base(biota)
        {
            SetEphemeralValues();
        }

        private void SetEphemeralValues()
        {
            // Override weenie description defaults
            ValidLocations = null;
            DefaultScriptId = null;
        }

        /// <summary>
        /// Perfroms additional set up of the spell projectile based on the spell id or its derived type.
        /// </summary>
        public void Setup(Spell spell, ProjectileSpellType spellType, int? VariationId)
        {
            Spell = spell;
            SpellType = spellType;

            InitPhysicsObj(VariationId);

            // Runtime changes to default state
            ReportCollisions = true;
            Missile = true;
            AlignPath = true;
            PathClipped = true;
            IgnoreCollisions = false;

            // FIXME: use data here
            if (!Spell.Name.Equals("Rolling Death"))
                Ethereal = false;

            if (SpellType == ProjectileSpellType.Bolt || SpellType == ProjectileSpellType.Streak
                || SpellType == ProjectileSpellType.Arc || SpellType == ProjectileSpellType.Volley || SpellType == ProjectileSpellType.Blast
                || WeenieClassId == 7276 || WeenieClassId == 7277 || WeenieClassId == 7279 || WeenieClassId == 7280)
            {
                DefaultScriptId = (uint)PlayScript.ProjectileCollision;
                DefaultScriptIntensity = 1.0f;
            }

            // Some wall spells don't have scripted collisions
            if (WeenieClassId == 7278 || WeenieClassId == 7281 || WeenieClassId == 7282 || WeenieClassId == 23144)
            {
                ScriptedCollision = false;
            }

            AllowEdgeSlide = false;

            // No need to send an ObjScale of 1.0f over the wire since that is the default value
            if (ObjScale == 1.0f)
                ObjScale = null;

            if (SpellType == ProjectileSpellType.Ring)
            {
                if (spell.Id == 3818)
                {
                    DefaultScriptId = (uint)PlayScript.Explode;
                    DefaultScriptIntensity = 1.0f;
                    ScriptedCollision = true;
                }
                else
                {
                    ScriptedCollision = false;
                }
            }

            // Projectiles with RotationSpeed get omega values and "align path" turned off which
            // creates the nice swirling animation
            if ((RotationSpeed ?? 0) != 0)
            {
                AlignPath = false;
                PhysicsObj.Omega = new Vector3((float)(Math.PI * 2 * RotationSpeed), 0, 0);
            }
        }

        public static ProjectileSpellType GetProjectileSpellType(uint spellID)
        {
            var spell = new Spell(spellID);

            if (spell.Wcid == 0)
                return ProjectileSpellType.Undef;

            if (spell.NumProjectiles == 1)
            {
                if (spell.Category >= SpellCategory.AcidStreak && spell.Category <= SpellCategory.SlashingStreak ||
                         spell.Category == SpellCategory.NetherStreak || spell.Category == SpellCategory.Fireworks)
                    return ProjectileSpellType.Streak;

                else if (spell.NonTracking)
                    return ProjectileSpellType.Arc;

                else
                    return ProjectileSpellType.Bolt;
            }

            if (spell.Category >= SpellCategory.AcidRing && spell.Category <= SpellCategory.SlashingRing || spell.SpreadAngle == 360)
                return ProjectileSpellType.Ring;

            if (spell.Category >= SpellCategory.AcidBurst && spell.Category <= SpellCategory.SlashingBurst ||
                spell.Category == SpellCategory.NetherDamageOverTimeRaising3)
                return ProjectileSpellType.Blast;

            // 1481 - Flaming Missile Volley
            if (spell.Category >= SpellCategory.AcidVolley && spell.Category <= SpellCategory.BladeVolley || spell.Name.Contains("Volley"))
                return ProjectileSpellType.Volley;

            if (spell.Category >= SpellCategory.AcidWall && spell.Category <= SpellCategory.SlashingWall)
                return ProjectileSpellType.Wall;

            if (spell.Category >= SpellCategory.AcidStrike && spell.Category <= SpellCategory.SlashingStrike)
                return ProjectileSpellType.Strike;

            return ProjectileSpellType.Undef;
        }

        public float GetProjectileScriptIntensity(ProjectileSpellType spellType)
        {
            if (spellType == ProjectileSpellType.Wall)
            {
                return 0.4f;
            }
            if (spellType == ProjectileSpellType.Ring)
            {
                if (Spell.Level == 6 || Spell.Id == 3818)
                    return 0.4f;
                if (Spell.Level == 7)
                    return 1.0f;
            }

            // Bolt, Blast, Volley, Streak and Arc all seem to use this scale
            // TODO: should this be based on spell level, or power of first scarab?
            // ie. can this use Spell.Formula.ScarabScale?
            switch (Spell.Level)
            {
                case 1:
                    return 0f;
                case 2:
                    return 0.2f;
                case 3:
                    return 0.4f;
                case 4:
                    return 0.6f;
                case 5:
                    return 0.8f;
                case 6:
                case 7:
                case 8:
                    return 1.0f;
                default:
                    return 0f;
            }
        }

        public bool WorldEntryCollision { get; set; }

        private bool _projectileImpactComplete;

        /// <summary>
        /// Call once after <see cref="ProjectileSource"/> is assigned (LaunchSpellProjectiles).
        /// </summary>
        public void CapturePlayerRingVisualOnlyMode()
        {
            _isPlayerRingVisualOnly = SpellType == ProjectileSpellType.Ring
                && ProjectileSource is Player ringCaster
                && !(ringCaster.GetProperty(PropertyBool.ClassicRingAoe) ?? false);
        }

        /// <summary>
        /// Player ring spells in New AOE mode: ethereal visuals only; damage is server-side.
        /// </summary>
        public bool IsPlayerRingVisualOnly => _isPlayerRingVisualOnly;

        /// <summary>
        /// Schedules a forced impact for New-mode player ring visuals so they cannot linger if
        /// physics range checks or network state updates are missed.
        /// </summary>
        public void SchedulePlayerRingVisualLifetimeCap()
        {
            if (!IsPlayerRingVisualOnly)
                return;

            var actionChain = new ActionChain();
            actionChain.AddDelaySeconds(2.5);
            actionChain.AddAction(this, ActionType.SpellProjectile_RingVisualLifetimeCap, () =>
            {
                if (IsDestroyed || _projectileImpactComplete)
                    return;

                ProjectileImpact();
            });
            actionChain.EnqueueChain();
        }

        private void BroadcastRemoveFromKnownPlayers()
        {
            if (PhysicsObj == null)
                return;

            foreach (var player in PhysicsObj.ObjMaint.GetKnownPlayersValuesAsPlayer())
                player.RemoveTrackedObject(this, false);

            if (ProjectileSource is Player caster)
                caster.RemoveTrackedObject(this, false);
        }

        public void ProjectileImpact()
        {
            //Console.WriteLine($"{Name}.ProjectileImpact()");

            if (_projectileImpactComplete)
                return;

            _projectileImpactComplete = true;

            ReportCollisions = false;
            Ethereal = true;
            IgnoreCollisions = true;
            NoDraw = true;
            Cloaked = true;
            LightsStatus = false;

            PhysicsObj.set_active(false);

            if (PhysicsObj.entering_world)
            {
                // this path should only happen if spell_projectile_ethereal = false
                EnqueueBroadcast(new GameMessageScript(Guid, PlayScript.Launch, GetProjectileScriptIntensity(SpellType)));
                WorldEntryCollision = true;
            }

            EnqueueBroadcast(new GameMessageSetState(this, PhysicsObj.State));
            EnqueueBroadcast(new GameMessageScript(Guid, PlayScript.Explode, GetProjectileScriptIntensity(SpellType)));

            // this should only be needed for spell_projectile_ethereal = true,
            // however it can also fix a display issue on client in default mode,
            // where GameMessageSetState updates projectile to ethereal before it has actually collided on client,
            // causing a 'ghost' projectile to continue to sail through the target

            PhysicsObj.Velocity = Vector3.Zero;
            EnqueueBroadcast(new GameMessageVectorUpdate(this));

            var destroyDelay = 5.0;
            if (IsPlayerRingVisualOnly)
            {
                // New-mode ring visuals are non-colliding; clients often keep drawing them after explode.
                BroadcastRemoveFromKnownPlayers();
                destroyDelay = 0.5;
            }

            ActionChain selfDestructChain = new ActionChain();
            selfDestructChain.AddDelaySeconds(destroyDelay);
            selfDestructChain.AddAction(this, ActionType.SpellProjectile_Destroy, () => Destroy());
            selfDestructChain.EnqueueChain();
        }

        /// <summary>
        /// Handles collision with scenery or other static objects that would block a projectile from reaching its target,
        /// in which case the projectile should be removed with no further processing.
        /// </summary>
        public override void OnCollideEnvironment()
        {
            //Console.WriteLine($"{Name}.OnCollideEnvironment()");

            if (Info != null && ProjectileSource is Player player && player.DebugSpell)
            {
                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"{Name}.OnCollideEnvironment()", ChatMessageType.Broadcast));
                player.Session.Network.EnqueueSend(new GameMessageSystemChat(Info.ToString(), ChatMessageType.Broadcast));
            }

            ProjectileImpact();
        }

        public override void OnCollideObject(WorldObject target)
        {
            //Console.WriteLine($"{Name}.OnCollideObject({target.Name})");
            if (ProjectileSource == null)
            {
                return;
            }
            var player = ProjectileSource as Player;

            if (Info != null && player != null && player.DebugSpell)
            {
                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"{Name}.OnCollideObject({target?.Name} ({target?.Guid}))", ChatMessageType.Broadcast));
                player.Session.Network.EnqueueSend(new GameMessageSystemChat(Info.ToString(), ChatMessageType.Broadcast));
            }

            // ProjectileImpact() is intentionally called first so the projectile sets NoDraw,
            // deactivates physics, and cleans itself up — even though no damage will be dealt.
            ProjectileImpact();

            // Ring spells cast by a player use server-side radius-based area damage
            // (Player.ApplyRingSpellAreaDamage).  The projectiles are visual-only so that
            // every enemy within range is guaranteed one hit regardless of angular gaps.
            // Exception: if the player has opted into Classic mode, allow physics damage through.
            if (IsPlayerRingVisualOnly)
                return;

            // ensure valid creature target
            var creatureTarget = target as Creature;
            if (creatureTarget == null || target == ProjectileSource)
                return;

            if (player != null)
                player.LastHitSpellProjectile = Spell;
            
            // ensure caster can damage target
            var sourceCreature = ProjectileSource as Creature;
            if (sourceCreature != null && !sourceCreature.CanDamage(creatureTarget))
                return;

            // if player target, ensure matching PK status
            var targetPlayer = creatureTarget as Player;

            var forkEligibleOnImpact = creatureTarget.IsAlive
                && !(targetPlayer?.Invincible ?? false)
                && !(targetPlayer?.ZcDamageImmune ?? false)
                && !(targetPlayer?.UnderLifestoneProtection ?? false);

            var pkError = ProjectileSource?.CheckPKStatusVsTarget(creatureTarget, Spell);
            if (pkError != null)
            {
                if (player != null)
                    player.Session.Network.EnqueueSend(new GameEventWeenieErrorWithString(player.Session, pkError[0], creatureTarget.Name));

                if (targetPlayer != null)
                    targetPlayer.Session.Network.EnqueueSend(new GameEventWeenieErrorWithString(targetPlayer.Session, pkError[1], ProjectileSource.Name));

                return;
            }

            if (!creatureTarget.CanBeDamagedBy(ProjectileSource))
            {
                (ProjectileSource as Player)?.NotifyPetsOnlyTarget(creatureTarget);
                return;
            }

            // Shrapnel / Agony immunity (owner 2026-10-03, Creature_ShrapnelAgonyImmunity.cs) - the projectile path
            // (Classic-mode rings); a player's normal rings are stopped in Player.ApplyRingSpellAreaDamage.
            if (creatureTarget.IsImmuneToShrapnelAgony(Spell.Id))
            {
                player?.NotifyShrapnelAgonyImmune(creatureTarget, Spell.Name);
                return;
            }

            // Chain immunity at impact (review 2026-10-24): a jump flies as a real projectile and can strike a monster
            // standing between targets. One immune to Chain takes nothing from it - no damage, procs or further jumps.
            // A hand cast (Chain == null) at that monster is unaffected.
            if (Chain != null && creatureTarget.IsImmuneToChain())
                return;

            var critical = false;
            var critDefended = false;
            var overpower = false;

            Trace = PetTrace.Enabled ? new PetTrace.SpellTrace() : null;

            float? damage = null;
            try
            {
                damage = CalculateDamage(ProjectileSource, creatureTarget, ref critical, ref critDefended, ref overpower);
            }
            catch (NullReferenceException ex)
            {
                Console.WriteLine(ex.Message);                
            }
             

            if (damage != null)
            {
                if (Spell.MetaSpellType == ACE.Entity.Enum.SpellType.EnchantmentProjectile)
                {
                    // handle EnchantmentProjectile successfully landing on target
                    ProjectileSource.CreateEnchantment(creatureTarget, ProjectileSource, ProjectileLauncher, Spell, false, FromProc,
                        zcHandCast: !FromProc && !IsWeaponSpell);
                }
                else
                {
                    DamageTarget(creatureTarget, damage.Value, critical, critDefended, overpower);
                }

                // if this SpellProjectile has a TargetEffect, play it on successful hit
                DoSpellEffects(Spell, ProjectileSource, creatureTarget, true);

                if (player != null)
                    Proficiency.OnSuccessUse(player, player.GetCreatureSkill(Spell.School), Spell.PowerMod);

                // handle target procs
                // note that for untargeted multi-projectile spells,
                // ProjectileTarget will be null here, so procs will not apply

                // TODO: instead of ProjectileLauncher is Caster, perhaps a SpellProjectile.CanProc bool that defaults to true,
                // but is set to false if the source of a spell is from a proc, to prevent multi procs?

                if (sourceCreature != null && ProjectileTarget != null && !FromProc && (Chain == null || Chain.Procs))
                {
                    // TODO figure out why cross-landblock group operations are happening here. We shouldn't need this code Mag-nus 2021-02-09
                    bool threadSafe = true;

                    if (LandblockManager.CurrentlyTickingLandblockGroupsMultiThreaded)
                    {
                        // Ok... if we got here, we're likely in the parallel landblock physics processing.
                        if (sourceCreature.CurrentLandblock == null || creatureTarget.CurrentLandblock == null || sourceCreature.CurrentLandblock.CurrentLandblockGroup != creatureTarget.CurrentLandblock.CurrentLandblockGroup)
                            threadSafe = false;
                    }

                    if (threadSafe)
                    {
                        // This can result in spell projectiles being added to either sourceCreature or creatureTargets landblock.
                        // a jewel that procs off this bolt asks the bolt's school (Player.ProcTriggerSchool)
                        var triggerPlayer = sourceCreature as Player;
                        var prevTriggerSchool = triggerPlayer?.ProcTriggerSchool;
                        if (triggerPlayer != null)
                            triggerPlayer.ProcTriggerSchool = ACE.Server.Managers.ZoneControl.TierHitGate.SchoolOf(Spell, null);
                        try
                        {
                            sourceCreature.TryProcEquippedItems(sourceCreature, creatureTarget, false, ProjectileLauncher);
                        }
                        finally
                        {
                            if (triggerPlayer != null)
                                triggerPlayer.ProcTriggerSchool = prevTriggerSchool;
                        }
                    }
                    else
                    {
                        // sourceCreature and creatureTarget are now in different landblock groups.
                        // What has likely happened is that sourceCreature sent a projectile toward creatureTarget. Before impact, sourceCreature was teleported away.
                        // To perform this fully thread safe, we would enqueue the work onto worldManager.
                        // WorldManager.EnqueueAction(new ActionEventDelegate(() => sourceCreature.TryProcEquippedItems(creatureTarget, false)));
                        // But, to keep it simple, we will just ignore it and not bother with TryProcEquippedItems for this particular impact.
                    }
                }
            }

            // Fork Charm — spawn secondary projectiles from the hit point.
            // Intentionally fires outside the `if (damage != null)` block so that fork
            // triggers on physical contact regardless of:
            //   • The primary target being killed by this very hit (dead-on-kill).
            //   • The spell being resisted (CalculateDamage returns null) — the bolt
            //     still struck the creature and the fork projectiles roll their own resist.
            // Does NOT fire if CanDamage or PK checks failed (those return early above).
            if (forkEligibleOnImpact
                && !IsForkProjectile && Chain == null && player != null && player.HasForkCharm
                && CharmSettingsManager.Fork.Enabled
                // Chain / Pandemic replace Fork for their spells, never stack on it (owner 2026-10-21) - but only where the
                // charm could act: a proc, a wand's built-in spell or a Split Cast extra never starts a chain, so it keeps Fork
                && (FromProc || IsWeaponSpell || IsSplitCastExtra || !player.LeveledCharmReplacesForkAndSplit(Spell, ProjectileLauncher))
                && (SpellType == ProjectileSpellType.Streak
                    || SpellType == ProjectileSpellType.Arc
                    || SpellType == ProjectileSpellType.Bolt))
            {
                TryApplyForkProc(player, creatureTarget);
            }

            // Chain charm (owner 2026-10-13): a hand-cast war arc / bolt / streak jumps on from the monster it struck; a
            // jump carries its chain one step further. Same place as Fork: after the hit, also on a kill.
            if (forkEligibleOnImpact && player != null && targetPlayer == null && (Chain != null || player.HasChainCharm))
                TryChain(player, creatureTarget, damage != null);

            // also called on resist
            if (player != null && targetPlayer == null)
                player.OnAttackMonster(creatureTarget, Spell.IsHarmful);

            if (player == null && targetPlayer == null)
            {
                // check for faction combat
                if (sourceCreature != null && creatureTarget != null && (sourceCreature.AllowFactionCombat(creatureTarget) || sourceCreature.PotentialFoe(creatureTarget)))
                    sourceCreature.MonsterOnAttackMonster(creatureTarget);
            }
        }

        /// <summary>
        /// Calculates the damage for a spell projectile
        /// Used by war magic, void magic, and life magic projectiles
        /// </summary>
        /// <summary>Lower-case element word for the Cast on Strike combat line ("... for 1,408 pierce
        /// damage"). Deliberately the SPELL's damage type, which for this card is always the weapon's
        /// own element.</summary>
        private static string ZcElementWord(DamageType dt)
        {
            if (dt.HasFlag(DamageType.Slash)) return "slash";
            if (dt.HasFlag(DamageType.Pierce)) return "pierce";
            if (dt.HasFlag(DamageType.Bludgeon)) return "bludgeon";
            if (dt.HasFlag(DamageType.Acid)) return "acid";
            if (dt.HasFlag(DamageType.Cold)) return "cold";
            if (dt.HasFlag(DamageType.Electric)) return "electric";
            if (dt.HasFlag(DamageType.Fire)) return "fire";
            if (dt.HasFlag(DamageType.Nether)) return "nether";
            return "magic";
        }

        /// <summary>The last crit's multiple of the same hit without its crit bonus (CalculateDamage), for crit compression in
        /// DamageTarget (Creature.ZcCritResistMod). 0 = not a crit / unknown.</summary>
        private float zcCritBaseMult;

        /// <summary>Crushing Blow as a crit-damage bonus (owner 2026-11-26, CrushCritBonus): the last crit's multiplier on its FINAL
        /// damage, applied in DamageTarget after crit compression. 1 = none (not a crit, no card, or off the mirror path).</summary>
        private float zcCrushCritMult = 1f;

        public float? CalculateDamage(WorldObject source, Creature target, ref bool criticalHit, ref bool critDefended, ref bool overpower)
        {
            zcCritBaseMult = 0f;
            zcCrushCritMult = 1f;
            if (source == null || target == null)
                return null;
            var sourcePlayer = source as Player;
            var targetPlayer = target as Player;

            // [PetTrace] the per-collision capture (null when off). Filled as the terms are decided;
            // a bail-out below writes a combat.attack miss, DamageTarget writes the hit.
            var tr = Trace;

            if (!target.IsAlive || targetPlayer != null && targetPlayer.Invincible)
            {
                if (tr != null) { tr.Reason = !target.IsAlive ? "targetDead" : "invincible"; PetTrace.CombatSpellMiss(this, target, tr); }
                return null;
            }
            if (targetPlayer != null && targetPlayer.ZcDamageImmune)
            {
                // Cheat Death window: the hit is absorbed here and never reaches DamageTarget, so the feedback the
                // melee paths give from TakeDamage has to come from this bail-out
                targetPlayer.ZcAnnounceAbsorb(ProjectileSource, $"{Spell.Name} ({Spell.DamageType.ToString().ToLowerInvariant()})");
                if (tr != null) { tr.Reason = "zcImmune"; PetTrace.CombatSpellMiss(this, target, tr); }
                return null;
            }

            // check lifestone protection
            if (targetPlayer != null && targetPlayer.UnderLifestoneProtection)
            {
                if (sourcePlayer != null)
                    sourcePlayer.Session.Network.EnqueueSend(new GameMessageSystemChat($"The Lifestone's magic protects {targetPlayer.Name} from the attack!", ChatMessageType.Magic));

                targetPlayer.HandleLifestoneProtection();
                if (tr != null) { tr.Reason = "lifestone"; PetTrace.CombatSpellMiss(this, target, tr); }
                return null;
            }

            var critDamageBonus = 0.0f;
            var weaponCritDamageMod = 1.0f;
            var weaponResistanceMod = 1.0f;
            var resistanceMod = 1.0f;

            // life magic
            var lifeMagicDamage = 0.0f;

            // war/void magic
            long baseDamage = 0;
            var skillBonus = 0.0f;
            var finalDamage = 0.0f;

            var resistanceType = Creature.GetResistanceType(Spell.DamageType);

            var sourceCreature = source as Creature;
            if (sourceCreature?.Overpower != null)
                overpower = Creature.GetOverpower(sourceCreature, target);

            var weapon = ProjectileLauncher;

            var resistSource = IsWeaponSpell ? weapon : source;

            // T11+ LOW-TIER PROC RESIST (owner 2026-10-06): a PROC from gear below T11 (ProjectileLauncher = the proccing item),
            // before the roll and Overpower, which must not land it. Hand-cast projectiles are never gated.
            if (FromProc && !HandCastFork && ACE.Server.Managers.ZoneControl.TierHitGate.BlockLowTierCast(source, target, Spell, weapon))
            {
                if (tr != null) { tr.Resisted = true; tr.Reason = "resisted (item below T11)"; PetTrace.CombatSpellMiss(this, target, tr); }
                return null;
            }

            var resisted = source.TryResistSpell(target, Spell, resistSource, true, GateSchool);
            if (tr != null)
            {
                tr.Resisted = resisted;
                tr.Overpower = overpower;
                tr.MagicSkill = sourceCreature?.GetCreatureSkill(Spell.School)?.Current ?? 0;
                tr.MagicDefense = target.GetEffectiveMagicDefense();
            }
            // Overpower lands an ordinary resist, never a hit-gate block (the gate already told the player in TryResistSpell)
            if (resisted && (!overpower || !ACE.Server.Managers.ZoneControl.TierHitGate.CanHit(sourceCreature, target, out _,
                    GateSchool ?? ACE.Server.Managers.ZoneControl.TierHitGate.SchoolOf(Spell, resistSource))))
            {
                if (tr != null) { tr.Reason = "resisted"; PetTrace.CombatSpellMiss(this, target, tr); }
                return null;
            }

            // THE canonical endgame gate for this cast (owner 2026-09-10): a governed monster at
            // variation 11+, or a player casting with ZC-stamped gear. Everything else - the whole
            // base world, v1-v5, and any player on retail gear - takes the PRE-SERIES crit math
            // below. The 08-29 unified crit was never meant to leave v11-25, but it shipped
            // unconditional and gave 35,834 base-world caster placements a 1.60x crit.
            // Deliberately placed AFTER the resist bail (third review) - a resisted spell returns
            // above, so computing the gate first was wasted work on every resist.
            var endgameCrit = ACE.Server.Managers.ZoneControl.ZoneControlManager.EndgameRulesApply(sourceCreature, weapon);

            // Zone Control spell crits mirror melee (owner 2026-10-04): the melee aug crit term below, the separate Crit
            // Damage multiply in DamageTarget. See Creature.ZcSpellCritMirrorsMelee.
            var zcCritMirror = Creature.ZcSpellCritMirrorsMelee(sourceCreature, weapon, target, FromProc);
            long critSchoolAugs = 0;

            CreatureSkill attackSkill = null;
            if (sourceCreature != null)
                attackSkill = sourceCreature.GetCreatureSkill(Spell.School);

            // critical hit
            var criticalChance = GetWeaponMagicCritFrequency(HandCastParityWeapon(weapon, sourceCreature), sourceCreature, attackSkill, target);

            var critRoll = ThreadSafeRandom.Next(0.0f, 1.0f);
            if (tr != null) { tr.CritChance = criticalChance; tr.CritRoll = critRoll; }
            if (critRoll < criticalChance)
            {
                if (targetPlayer != null && targetPlayer.AugmentationCriticalDefense > 0)
                {
                    var criticalDefenseMod = sourcePlayer != null ? 0.05f : 0.25f;
                    var criticalDefenseChance = targetPlayer.AugmentationCriticalDefense * criticalDefenseMod;

                    var critDefenseRoll = ThreadSafeRandom.Next(0.0f, 1.0f);
                    if (tr != null) tr.CritDefenseRoll = critDefenseRoll;
                    if (criticalDefenseChance > critDefenseRoll)
                        critDefended = true;
                }

                if (!critDefended)
                    criticalHit = true;
            }

            var absorbMod = GetAbsorbMod(target);

            bool isPVP = sourcePlayer != null && targetPlayer != null;

            //http://acpedia.org/wiki/Announcements_-_2014/01_-_Forces_of_Nature - Aegis is 72% effective in PvP
            if (isPVP && (target.CombatMode == CombatMode.Melee || target.CombatMode == CombatMode.Missile))
            {
                absorbMod = 1 - absorbMod;
                absorbMod *= 0.72f;
                absorbMod = 1 - absorbMod;
            }

            if (isPVP && Spell.IsHarmful)
                Player.UpdatePKTimers(sourcePlayer, targetPlayer);

            var elementalDamageMod = GetCasterElementalDamageModifier(HandCastParityWeapon(weapon, sourceCreature), sourceCreature, target, Spell.DamageType);

            // Possible 2x + damage bonus for the slayer property
            var slayerMod = GetWeaponCreatureSlayerModifier(HandCastParityWeapon(weapon, sourceCreature), sourceCreature, target);

            var attribBonus = 1.0f;
            if (sourcePlayer != null)
            {
                attribBonus += SkillFormula.GetAttributeMod((int)sourcePlayer.Focus.Current) * DefaultSpellAttributeMult;
                attribBonus += SkillFormula.GetAttributeMod((int)sourcePlayer.Self.Current) * DefaultSpellAttributeMult;
            }


            // life magic projectiles: ie., martyr's hecatomb
            if (Spell.MetaSpellType == ACE.Entity.Enum.SpellType.LifeProjectile)
            {
                lifeMagicDamage = LifeProjectileDamage * Spell.DamageRatio;

                // UNIFIED CRIT MODEL (owner 2026-08-29, "all 3 schools get the same treatment"):
                // a crit deals CritX x the base - the old 0.5 coefficient that quietly halved
                // Crushing Blow on every magic path is gone. mod is (CritX - 1), default 1.0,
                // so a cardless crit = 2x, the same retail rule the melee path now follows. The bonus itself is
                // derived below, once the base is final (life aug term, zone replacement, variance).
                if (criticalHit)
                {
                    // Crushing Blow as a crit-damage bonus (owner 2026-11-26): on the mirror path the wand's card leaves the race
                    // against the floor and multiplies the final crit in DamageTarget instead
                    weaponCritDamageMod = GetWeaponCritDamageMod(HandCastParityWeapon(weapon, sourceCreature), sourceCreature, attackSkill, target, zcCritMirror);
                    zcCrushCritMult = CrushCritFinalMult(HandCastParityWeapon(weapon, sourceCreature), sourceCreature, zcCritMirror);
                    // Zone Control spell crits mirror melee for LIFE projectiles too (owner 2026-10-04): the crit floor and the
                    // aug crit term with the caster's LIFE augs, as war / void take theirs below
                    if (zcCritMirror)
                    {
                        var lifeAugs = sourceCreature?.EffectiveLifeAugCount ?? 0;
                        weaponCritDamageMod = Math.Max(weaponCritDamageMod,
                            ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.GetSpellCritDamageBonus(weapon, sourceCreature, lifeAugs));
                        weaponCritDamageMod += Creature.ZcSpellAugCritBonus(lifeAugs);
                    }
                }

                // ORDERING MATTERS FOR THE RETAIL BRANCH (found by review 2026-09-10). Baseline
                // (9d128e912:606) computed the crit bonus from the PRE-AUG base, then added the aug
                // afterwards. The series moved the crit derivation below the aug term, so simply
                // restoring the 0.5f coefficient still left retail life crits larger than baseline by
                // exactly 0.5 x EffectiveLifeAugCount x weaponCritDamageMod. Capture the pre-aug value
                // so the retail branch can reproduce baseline exactly; the governed branch deliberately
                // keeps the new "crit off the fully composed base" model.
                var lifeMagicDamagePreAug = lifeMagicDamage;

                if (sourceCreature != null && sourceCreature.EffectiveLifeAugCount >= 1)
                {
                    lifeMagicDamage += sourceCreature.EffectiveLifeAugCount;
                }

                // Zone Control (retail-semantics since 2026-08-02, owner ruling — the old WYSIWYG felt-damage
                // bypass is GONE): authored spell_damage REPLACES the life-projectile base + augs PRE-mitigation,
                // exactly like attack_damage replaces weapon/part damage. Every downstream mod still applies:
                // elemental/slayer, the defender's resists + absorb, and the rating chain in DamageTarget.
                // spell_variance spreads each cast down from the base (unset = stock behavior above).
                if (sourceCreature != null && !(sourceCreature is Player))
                {
                    var zpFlat = ACE.Server.Managers.ZoneControl.ZoneControlManager.ResolveForCreature(sourceCreature);
                    if (zpFlat != null)
                    {
                        if (zpFlat.Has(ACE.Server.Managers.ZoneScaling.ZoneStat.SpellDamage))
                        {
                            // negative authored spell_damage would heal - floor at 0
                            lifeMagicDamage = (float)Math.Max(zpFlat.Get(ACE.Server.Managers.ZoneScaling.ZoneStat.SpellDamage), 0.0);
                        }
                        if (zpFlat.Has(ACE.Server.Managers.ZoneScaling.ZoneStat.SpellVariance))
                        {
                            var sv = Math.Clamp(zpFlat.Get(ACE.Server.Managers.ZoneScaling.ZoneStat.SpellVariance), 0.0, 1.0);
                            lifeMagicDamage *= (float)(1.0 - sv * ThreadSafeRandom.Next(0.0f, 1.0f));
                        }

                        // RE-SYNC (second review). An authored spell_damage REPLACES the whole composed
                        // value - base AND the life aug term - and spell_variance then spreads it, so the
                        // pre-aug capture taken further up is meaningless once either fires. Without this
                        // the ungoverned crit branch would derive from a stale number unrelated to the
                        // damage actually dealt. Unreachable while nothing is authored below v11, but the
                        // capture must not silently rot if a zone ever is.
                        lifeMagicDamagePreAug = lifeMagicDamage;
                    }
                }

                weaponResistanceMod = GetWeaponResistanceModifier(HandCastParityWeapon(weapon, sourceCreature), sourceCreature, attackSkill, Spell.DamageType);

                // if attacker/weapon has IgnoreMagicResist directly, do not transfer to spell projectile
                // only pass if SpellProjectile has it directly, such as 2637 - Invoking Aun Tanua

                resistanceMod = (float)Math.Max(0.0f, target.GetResistanceMod(resistanceType, this, null, weaponResistanceMod));

                // Spell Armor (owner 2026-10-04): a T11+ monster's armor against player spells, hand-cast and proc'd (Creature_SpellArmor.cs)
                // - less the wand's Spell Armor Rend card (2026-10-12), read off the same weapon as the rend above
                resistanceMod *= target.GetZcSpellArmorMod(sourcePlayer, HandCastParityWeapon(weapon, sourceCreature));

                // UNIFIED CRIT: CritX x the base the hit ACTUALLY uses - player and governed casters alike
                if (criticalHit)
                    critDamageBonus = endgameCrit
                        ? lifeMagicDamage * weaponCritDamageMod
                        // retail: HALF, and off the PRE-AUG base - baseline derived this before the
                        // life aug term was added (see lifeMagicDamagePreAug above)
                        : lifeMagicDamagePreAug * 0.5f * weaponCritDamageMod;

                if (criticalHit && lifeMagicDamage > 0)
                    zcCritBaseMult = (lifeMagicDamage + critDamageBonus) / lifeMagicDamage;

                finalDamage = (lifeMagicDamage + critDamageBonus) * elementalDamageMod * slayerMod * resistanceMod * absorbMod * attribBonus;
            }
            // war/void magic projectiles
            else
            {
                if (criticalHit)
                {
                    // Original:
                    // http://acpedia.org/wiki/Announcements_-_2002/08_-_Atonement#Letter_to_the_Players

                    // Critical Strikes: In addition to the skill-based damage bonus, each projectile spell has a 2% chance of causing a critical hit on the target and doing increased damage.
                    // A magical critical hit is similar in some respects to melee critical hits (although the damage calculation is handled differently).
                    // While a melee critical hit automatically does twice the maximum damage of the weapon, a magical critical hit will do an additional half the minimum damage of the spell.
                    // For instance, a magical critical hit from a level 7 spell, which does 110-180 points of damage, would add an additional 55 points of damage to the spell.

                    // Later updated for PvE only:

                    // http://acpedia.org/wiki/Announcements_-_2004/07_-_Treaties_in_Stone#Letter_to_the_Players

                    // Currently when a War Magic spell scores a critical hit, it adds a multiple of the base damage of the spell to a normal damage roll.
                    // Starting in July, War Magic critical hits will instead add a multiple of the maximum damage of the spell.
                    // No more crits that do less damage than non-crits!

                    // UNIFIED CRIT MODEL (owner 2026-08-29): PvE crit = CritX x the FULL composed
                    // base (max roll + aug term + skill bonus) - computed AFTER the base is built,
                    // in the unified block below, so procs / zone bases / augs all crit in full.
                    // PvP keeps the retail halved-min rule, deliberately out of scope.
                    // Crushing Blow as a crit-damage bonus (owner 2026-11-26): on the mirror path (never PvP) the wand's card leaves the
                    // race against the floor (the unified block below) and multiplies the final crit in DamageTarget instead
                    weaponCritDamageMod = GetWeaponCritDamageMod(HandCastParityWeapon(weapon, sourceCreature), sourceCreature, attackSkill, target, zcCritMirror);
                    zcCrushCritMult = CrushCritFinalMult(HandCastParityWeapon(weapon, sourceCreature), sourceCreature, zcCritMirror);

                    if (isPVP) // PvP: 50% of the MIN damage added to normal damage roll
                        critDamageBonus = Spell.MinDamage * 0.5f * weaponCritDamageMod;
                }

                /* War Magic skill-based damage bonus
                 * http://acpedia.org/wiki/Announcements_-_2002/08_-_Atonement#Letter_to_the_Players
                 */
                if (sourcePlayer != null)
                {
                    var magicSkill = sourcePlayer.GetCreatureSkill(Spell.School).Current;

                    if (magicSkill > Spell.Power)
                    {
                        var percentageBonus = (magicSkill - Spell.Power) / 1000.0f;

                        skillBonus = Spell.MinDamage * percentageBonus;
                    }
                }
                // unified crit: a PvE crit uses the MAX roll (retail melee's own rule), so the
                // CritX multiple below lands on the spell's ceiling, not a random roll
                baseDamage = endgameCrit && criticalHit && !isPVP
                    ? Spell.MaxDamage
                    : ThreadSafeRandom.Next(Spell.MinDamage, Spell.MaxDamage);

                // Zone Control "Cast on Strike": an authored B REPLACES THE ROLLED SPELL BASE, and
                // nothing else. The War/Void aug term below still applies on top of it - owner
                // 2026-08-27: "The procs will be based simply off war or void just like originally
                // coded. The procs are spells." So the BASE is the weapon's (banded, tunable, 440 = one
                // melee hit at T11) and the SCALING is the caster's, exactly as for a hand-cast spell.
                //
                // Consequence, chosen deliberately: a melee character with no War or Void augs gets B
                // and nothing more. Melee and Missile aug counts are NOT read here - an earlier build
                // did that and it was wrong; a proc is a spell and scales with spell investment.
                //
                // WHICH slot fired decides which band applies - the arc and the ring carry separate
                // damage now. Matched on the spell id rather than on a flag, because the projectile is
                // all we have here and the two slots can never hold the same spell.
                // GATED 2026-09-10 (second review). The RING band in WorldObject_Magic was given a
                // ZcPowerSuppressed check and this ARC band was not, so the same stranded-band bug
                // survived here: with zonecontrol_enabled OFF (or the weapon zone lock on and the
                // wielder outside a zone), the arc still REPLACED baseDamage with its authored band
                // (~9,440) while endgameCrit was false, leaving the crit term on the spell's own retail
                // derivation (Spell.MaxDamage * 0.5f, ~42) - a hit that cannot meaningfully crit.
                // Ruling 1: the toggle makes ZC weapon power inert, bands included.
                //
                // GATED ON endgameCrit ITSELF (fourth review). Two earlier attempts got this wrong in
                // the same way, so the guard now keys off the crit model rather than trying to restate
                // its conditions:
                //   - ZcPowerSuppressed alone failed because WeaponPowerSuppressed returns false
                //     immediately for a non-Player wielder, BEFORE it reads zonecontrol_enabled.
                //   - Adding an explicit zonecontrol_enabled test fixed only the toggle-OFF case; with
                //     the toggle ON a BASE-WORLD monster still passed every condition while
                //     endgameCrit was false, leaving the band (~9,440) paired with a retail crit term
                //     (Spell.MaxDamage * 0.5f, ~42) - a hit that cannot meaningfully crit.
                // The invariant that kept breaking is "band applies IFF the unified crit applies", so
                // it is now expressed directly and cannot drift again. endgameCrit already folds in the
                // master toggle, the v11 floor and the gear stamp. ZcPowerSuppressed still adds the
                // player weapon zone lock on top.
                double? procDmgOverride = null;
                if (FromProc && weapon != null
                    && endgameCrit
                    && !ZcPowerSuppressed(weapon, sourceCreature))
                {
                    if (weapon.ProcSpell.HasValue && weapon.ProcSpell.Value == Spell.Id)
                        procDmgOverride = weapon.GetProperty((PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.ProcArcDamagePropId);
                    else if (weapon.ProcSpell2.HasValue && weapon.ProcSpell2.Value == Spell.Id)
                        procDmgOverride = weapon.GetProperty((PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.ProcRingDamagePropId);
                }

                var isZcProc = procDmgOverride.HasValue && procDmgOverride.Value > 0;
                if (tr != null) tr.ZcProc = isZcProc;

                if (isZcProc)
                    baseDamage = (long)Math.Round(procDmgOverride.Value);

                if (sourceCreature != null)
                {
                    // Effective counts: purchased gems plus the school's growth charm. Player_Magic's
                    // smart-ring path mirrors this method and must use the same counts.
                    long augs = 0;
                    if (Spell.School == MagicSchool.WarMagic)
                        augs = sourceCreature.EffectiveWarAugCount;
                    else if (Spell.School == MagicSchool.VoidMagic)
                        augs = sourceCreature.EffectiveVoidAugCount;

                    // The card's own ceiling on that term, stamped on the weapon at drop. Applies ONLY
                    // to a Cast on Strike proc - a hand-cast spell is deliberately untouched, so this
                    // cannot change what any existing spell does. Uncapped, the aug term is 0..10,000
                    // flat on a 440 base, which is the wielder-driven spread the banded base exists to
                    // contain re-entering through the aug door. Unset = uncapped.
                    if (augs > 0 && isZcProc)
                    {
                        var augCap = weapon?.GetProperty((PropertyFloat)ACE.Server.Managers.ZoneControl.ZoneLootMutator.ProcAugCapPropId);
                        if (augCap.HasValue && augCap.Value > 0)
                            augs = Math.Min(augs, (long)Math.Round(augCap.Value));
                    }

                    if (augs > 0)
                        baseDamage += augs;
                    critSchoolAugs = augs;
                    if (tr != null) tr.Augs = augs;
                }

                // Zone Control (retail-semantics since 2026-08-02, owner ruling — the old WYSIWYG felt-damage
                // bypass is GONE): authored spell_damage REPLACES the rolled spell base + augs PRE-mitigation,
                // the exact analogue of attack_damage. All downstream mods still apply (elemental/slayer,
                // defender resists + absorb, rating chain in DamageTarget). spell_variance spreads each cast
                // down from the base (0 = flat, 0.5 = casts land 50-100% of base). Unset = stock behavior above.
                if (sourceCreature != null && !(sourceCreature is Player))
                {
                    var zpFlat = ACE.Server.Managers.ZoneControl.ZoneControlManager.ResolveForCreature(sourceCreature);
                    if (zpFlat != null)
                    {
                        var zoneReplaced = false;
                        if (zpFlat.Has(ACE.Server.Managers.ZoneScaling.ZoneStat.SpellDamage))
                        {
                            // negative authored spell_damage would heal - floor at 0
                            baseDamage = (long)Math.Round(Math.Max(zpFlat.Get(ACE.Server.Managers.ZoneScaling.ZoneStat.SpellDamage), 0.0));
                            zoneReplaced = true;
                        }
                        if (zpFlat.Has(ACE.Server.Managers.ZoneScaling.ZoneStat.SpellVariance))
                        {
                            var sv = Math.Clamp(zpFlat.Get(ACE.Server.Managers.ZoneScaling.ZoneStat.SpellVariance), 0.0, 1.0);
                            baseDamage = (long)Math.Round(baseDamage * (1.0 - sv * ThreadSafeRandom.Next(0.0f, 1.0f)));
                        }
                        // (crit handled by the unified block below, which reads the replaced base)
                    }
                }

                weaponResistanceMod = GetWeaponResistanceModifier(HandCastParityWeapon(weapon, sourceCreature), sourceCreature, attackSkill, Spell.DamageType);

                // if attacker/weapon has IgnoreMagicResist directly, do not transfer to spell projectile
                // only pass if SpellProjectile has it directly, such as 2637 - Invoking Aun Tanua

                resistanceMod = (float)Math.Max(0.0f, target.GetResistanceMod(resistanceType, this, null, weaponResistanceMod));

                // Spell Armor (owner 2026-10-04): a T11+ monster's armor against player spells, hand-cast and proc'd (Creature_SpellArmor.cs)
                // - less the wand's Spell Armor Rend card (2026-10-12), read off the same weapon as the rend above
                resistanceMod *= target.GetZcSpellArmorMod(sourcePlayer, HandCastParityWeapon(weapon, sourceCreature));

                if (sourcePlayer != null && targetPlayer != null && Spell.DamageType == DamageType.Nether)
                {
                    // for direct damage from void spells in pvp,
                    // apply void_pvp_modifier *on top of* the player's natural resistance to nether

                    // this supposedly brings the direct damage from void spells in pvp closer to retail
                    resistanceMod *= (float)ServerConfig.void_pvp_modifier.Value;
                }

                // Per-hit variance, applied to the WHOLE base - B AND the aug term (owner 2026-08-27:
                // "whole base"). Varying B alone would be invisible: at 9,000 War augs B is 4.7 pct of
                // the base. Spreads DOWN from the rolled value, same shape as zone spell_variance, so
                // the band stays the ceiling. Before the crit re-derivation, so a crit scales off the
                // number the hit actually uses.
                if (isZcProc && weapon != null)
                {
                    var vProp = weapon.ProcSpell.HasValue && weapon.ProcSpell.Value == Spell.Id
                        ? ACE.Server.Managers.ZoneControl.ZoneLootMutator.ProcArcVariancePropId
                        : ACE.Server.Managers.ZoneControl.ZoneLootMutator.ProcRingVariancePropId;
                    var variance = weapon.GetProperty((PropertyFloat)vProp) ?? 0.0;
                    if (variance > 0)
                    {
                        variance = Math.Clamp(variance, 0.0, 1.0);
                        baseDamage = (long)Math.Round(baseDamage * (1.0 - variance * ThreadSafeRandom.Next(0.0f, 1.0f)));
                    }
                }

                // ══ UNIFIED CRIT (owner 2026-08-29, "all 3 schools get the same treatment"): the
                // PvE crit bonus is computed HERE, after the base is fully composed (max roll or
                // proc B or zone base, plus the aug term, post-variance), so the crit total is
                // exactly CritX x the base the hit actually uses - on hand-casts, procs and mob
                // casts alike. mod = CritX - 1 (default 1.0 = the retail 2x rule); the Crushing
                // Blow band bounds it. This replaces the per-site 0.5f re-derives that quietly
                // halved crush on every magic path. PvP keeps its retail bonus from above.
                if (criticalHit && !isPVP)
                {
                    // melee's crit multiplier (owner 2026-10-04): melee CritX = 1 + max(Crushing, the aug-pegged crit floor) +
                    // melee augs x 0.002; a Zone Control hand-cast crit now takes the floor and the aug term with its school's augs
                    if (zcCritMirror)
                    {
                        weaponCritDamageMod = Math.Max(weaponCritDamageMod,
                            ACE.Server.Managers.WeaponScaling.WeaponScalingCombat.GetSpellCritDamageBonus(weapon, sourceCreature, critSchoolAugs));
                        weaponCritDamageMod += Creature.ZcSpellAugCritBonus(critSchoolAugs);
                    }

                    critDamageBonus = endgameCrit
                        ? (float)((baseDamage + skillBonus) * weaponCritDamageMod)
                        : Spell.MaxDamage * 0.5f * weaponCritDamageMod;   // retail: half of MAX, skillBonus NOT doubled
                }

                if (criticalHit && baseDamage + skillBonus > 0)
                    zcCritBaseMult = (float)((baseDamage + skillBonus + critDamageBonus) / (baseDamage + skillBonus));

                finalDamage = baseDamage + critDamageBonus + skillBonus;

                finalDamage *= elementalDamageMod * slayerMod * resistanceMod * absorbMod * attribBonus;

                // [ZCPROC] diagnostic, added 2026-08-27 for the Cast on Strike bring-up. Combat chat
                // never reaches ACE_Log.txt, so without this the only way to read a proc's terms is the
                // owner pasting client text. Fires ONLY for our procs, so it cannot spam a live shard.
                // REMOVE once the card is tuned.
                if (isZcProc && ServerConfig.zc_proc_diag.Value)
                    log.Info($"[ZCPROC] arc spell={Spell.Name} ({Spell.Id}) B={baseDamage} " +
                             $"rendMod={weaponResistanceMod:F3} resistMod={resistanceMod:F4} " +
                             $"attrib={attribBonus:F2} crit={criticalHit} preRating={finalDamage:F0} target={target.Name}");
            }
            // jewelry Cast on Strike (key 54, owner 2026-10-05): a hand-cast of the spell x the piece's rolled power pct - life AND
            // war / void projectiles, as the ring path does
            if (FromProc && weapon != null)
            {
                var jewelPct = weapon.GetProperty((PropertyInt)ACE.Server.Managers.ZoneControl.ZoneModifiers.JewelProcPowerPct) ?? 0;
                if (jewelPct > 0)
                    finalDamage *= Math.Min(jewelPct, 100) / 100.0f;   // a power pct, never above 100
            }

            // Fork Charm: reduce damage for fork projectiles based on tier multiplier.
            if (IsForkProjectile)
            {
                finalDamage *= ForkDamageMult;
                if (tr != null) tr.Fork = ForkDamageMult;
            }

            // Chain charm: a jump deals its share of a normal hit (the first jump's share, then the falloff per jump).
            if (Chain != null)
                finalDamage *= Chain.Mult;
            // QB Deeds (3k-15k QB): the separate damage step (x1.02-x1.10) on the player's war / void spell damage against monsters
            if (Spell.School == MagicSchool.WarMagic || Spell.School == MagicSchool.VoidMagic)
                finalDamage *= Player.GetDeedsDamageMod(sourcePlayer, target);

            // (The 2026-07-27 WYSIWYG felt-damage override that used to live here was REMOVED 2026-08-02:
            // spell_damage is now a plain PRE-mitigation base replacement and rides the retail pipeline.)

            // Zone Control: a governed monster's zone profile can scale its spell damage (players resolve null).
            if (sourceCreature != null && !(sourceCreature is Player))
            {
                var zoneProfile = ACE.Server.Managers.ZoneControl.ZoneControlManager.ResolveForCreature(sourceCreature);
                if (zoneProfile != null && zoneProfile.Has(ACE.Server.Managers.ZoneScaling.ZoneStat.SpellDamageMult))
                {
                    var zoneMult = (float)zoneProfile.Get(ACE.Server.Managers.ZoneScaling.ZoneStat.SpellDamageMult);
                    finalDamage *= zoneMult;
                    if (tr != null) tr.ZoneMult = zoneMult;
                }
            }

            // show debug info (after fork mult so displayed damage matches actual dealt damage)
            if (sourceCreature != null && sourceCreature.DebugDamage.HasFlag(Creature.DebugDamageType.Attacker))
            {
                ShowInfo(sourceCreature, Spell, attackSkill, criticalChance, criticalHit, critDefended, overpower, weaponCritDamageMod, skillBonus, baseDamage, critDamageBonus, elementalDamageMod, slayerMod, weaponResistanceMod, resistanceMod, absorbMod, LifeProjectileDamage, lifeMagicDamage, finalDamage);
            }
            if (target.DebugDamage.HasFlag(Creature.DebugDamageType.Defender))
            {
                ShowInfo(target, Spell, attackSkill, criticalChance, criticalHit, critDefended, overpower, weaponCritDamageMod, skillBonus, baseDamage, critDamageBonus, elementalDamageMod, slayerMod, weaponResistanceMod, resistanceMod, absorbMod, LifeProjectileDamage, lifeMagicDamage, finalDamage);
            }

            // Combat pets: extra spell-only mitigation from owner's summon aug investment (does not affect melee/missile).
            if (finalDamage > 0 && Spell.IsHarmful && target is CombatPet combatPet
                && (!ServerConfig.pet_combat_summon_aug_spell_mitigation_players_only.Value || sourcePlayer != null))
            {
                var m = combatPet.GetSpellProjectileDamageTakenMultiplier();
                if (m < 1.0f)
                {
                    finalDamage *= m;
                    if (tr != null) tr.PetSpellMult = m;
                }
            }

            if (tr != null)
            {
                tr.Crit = criticalHit; tr.CritDefended = critDefended; tr.IsPvp = isPVP; tr.EndgameCrit = endgameCrit;
                tr.IsLife = Spell.MetaSpellType == ACE.Entity.Enum.SpellType.LifeProjectile;
                tr.LifeBase = LifeProjectileDamage * Spell.DamageRatio;
                tr.BaseMin = Spell.MinDamage; tr.BaseMax = Spell.MaxDamage;
                tr.BaseRoll = tr.IsLife ? lifeMagicDamage : baseDamage;
                tr.SkillBonus = skillBonus; tr.CritBonus = critDamageBonus; tr.WeaponCritDmgMod = weaponCritDamageMod;
                tr.Elemental = elementalDamageMod; tr.Slayer = slayerMod; tr.WeaponResist = weaponResistanceMod; tr.Resist = resistanceMod;
                tr.Absorb = absorbMod; tr.Attrib = attribBonus; tr.PreRating = finalDamage;
            }

            // v11+ percent-HP floor: applied in DamageTarget, AFTER the attacker/defender rating mods,
            // so the floor lands at the felt scale (mirrors the melee DamageEvent ordering — taking it
            // here let a governed mob's damage_rating inflate the floor value itself).

            // Extensive spell-damage server log - same flags and defender gate as the melee/missile
            // DamageEvent block (damage_event_debug_server_log; incoming damage on Players/CombatPets only).
            if (ServerConfig.damage_event_debug_server_log.Value
                && (targetPlayer != null || target is CombatPet)
                && (!ServerConfig.damage_event_debug_only_nonplayer_attackers.Value || sourceCreature is not Player))
            {
                var sb = new System.Text.StringBuilder(1024);
                sb.AppendLine("=== SpellDamage.Debug ===");
                sb.AppendLine($"Attacker: {sourceCreature?.Name ?? "<null>"} ({sourceCreature?.Guid.ToString() ?? "?"}) wcid={sourceCreature?.WeenieClassId ?? 0} level={sourceCreature?.Level ?? 0}");
                sb.AppendLine($"Defender: {target.Name} ({target.Guid}) wcid={target.WeenieClassId} level={target.Level ?? 0}");
                sb.AppendLine($"spell: {Spell.Name} ({Spell.Id}) school={Spell.School} damageType={Spell.DamageType} power={Spell.Power} weapon={weapon?.Name ?? "<none>"}");
                sb.AppendLine($"crit={criticalHit} critDefended={critDefended} overpower={overpower} critChance={criticalChance:F4}");
                sb.AppendLine($"components: base={baseDamage:F2} critBonus={critDamageBonus:F2} skillBonus={skillBonus:F2} lifeMagic={lifeMagicDamage:F2} critDmgMod={weaponCritDamageMod:F4}");
                sb.AppendLine($"mods: elemental={elementalDamageMod:F4} slayer={slayerMod:F4} resist={resistanceMod:F4} weapResist={weaponResistanceMod:F4} absorb={absorbMod:F4} attrib={attribBonus:F4}");
                sb.AppendLine("(rating mods + pcthp floor apply post-CalculateDamage in DamageTarget; floor win logs as [SpellFloor])");
                sb.AppendLine($"final: Damage={finalDamage:F4} defenderHealth: current={target.Health.Current} max={target.Health.MaxValue}");
                sb.Append("=== end SpellDamage.Debug ===");
                log.Info(sb.ToString());
            }

            return finalDamage;
        }

        /// <summary>
        /// Fires after a successful spell projectile hit when the caster has the Fork Charm active.
        /// Fires synchronously (no delay) — mirrors the chain lightning pattern.
        /// Launches secondary projectiles from the hit target's position toward nearby enemies.
        /// Fork projectiles are tagged IsForkProjectile = true to prevent recursive chaining.
        /// </summary>
        private void TryApplyForkProc(Player player, Creature hitTarget)
        {
            var fork = CharmSettingsManager.Fork;

            // Guard against the narrow window where the landblock begins removing the
            // creature (nulling PhysicsObj) between the collision callback and this call.
            if (hitTarget.Location == null || hitTarget.CurrentLandblock == null || hitTarget.PhysicsObj == null)
                return;

            player.ActiveCharmLevels.TryGetValue(CharmAbilityRegistry.ForkAbilityId, out var tier);
            if (tier < 1) tier = 1;
            float damageMult = tier switch { 2 => fork.T2Mult, 3 => fork.T3Mult, _ => fork.T1Mult };

            var hitGlobal = hitTarget.Location.ToGlobal(false);

            // Gather candidates — same landblock + adjacents, exactly like chain lightning
            var allObjects = new List<WorldObject>();
            var lb = hitTarget.CurrentLandblock;
            allObjects.AddRange(lb.GetWorldObjectsForPhysicsHandling());
            if (lb.Adjacents != null)
            {
                foreach (var adj in lb.Adjacents)
                    if (adj != null) allObjects.AddRange(adj.GetWorldObjectsForPhysicsHandling());
            }

            var candidates = new List<(Creature c, float dist)>();
            var seen = new HashSet<ObjectGuid>();
            foreach (var obj in allObjects)
            {
                if (!seen.Add(obj.Guid)) continue;   // deduplicate across landblock + adjacents
                if (obj is not Creature c || c == player || c == hitTarget) continue;
                if (!c.IsAlive || c.Location == null || c.PhysicsObj == null) continue;
                var dist = Vector3.Distance(hitGlobal, c.Location.ToGlobal(false));
                if (dist > fork.Range) continue;
                if (!player.CanDamage(c)) continue;
                var pkErr = player.CheckPKStatusVsTarget(c, Spell);
                if (pkErr != null) continue;
                candidates.Add((c, dist));
            }

            candidates.Sort((a, b) => a.dist.CompareTo(b.dist));

            // Fire — same call as chain lightning: caster.CreateSpellProjectiles(..., originOverride: justHit)
            // No SyncPhysicsPosition needed — hitTarget.PhysicsObj is fresh at hit time (no drift yet).
            foreach ((Creature forkTarget, float _) in candidates.Take(fork.Targets))
            {
                // Call LaunchSpellProjectiles directly so isForkProjectile/forkDamageMult are set
                // before LandblockManager.AddObject — IsProjectileVisible runs inside that call.
                var forkOrigins  = player.CalculateProjectileOrigins(Spell, SpellType, forkTarget, hitTarget);
                if (forkOrigins == null || forkOrigins.Count == 0)
                    continue;

                var forkVelocity = player.CalculateProjectileVelocity(Spell, forkTarget, SpellType, forkOrigins[0], hitTarget);
                // the low-tier proc resist judges a fork by its PRIMARY bolt: a hand-cast's forks are hand-cast (set inside the
                // launch, before AddObject - a fork can collide on entry)
                player.LaunchSpellProjectiles(
                    Spell, forkTarget, SpellType,
                    ProjectileLauncher, IsWeaponSpell, fromProc: true,
                    forkOrigins, forkVelocity, LifeProjectileDamage,
                    originOverride: hitTarget, directionOverride: hitTarget,
                    isForkProjectile: true, forkDamageMult: damageMult, handCastFork: !FromProc, gateSchool: GateSchool);
            }
        }



        public float GetAbsorbMod(Creature target)
        {
            switch (target.CombatMode)
            {
                case CombatMode.Melee:

                    // does target have shield equipped?
                    var shield = target.GetEquippedShield();
                    if (shield != null && shield.GetAbsorbMagicDamage() != null)
                        return GetShieldMod(target, shield);

                    break;

                case CombatMode.Missile:

                    var missileLauncherOrShield = target.GetEquippedMissileLauncher() ?? target.GetEquippedShield();
                    if (missileLauncherOrShield != null && missileLauncherOrShield.GetAbsorbMagicDamage() != null)
                        return AbsorbMagic(target, missileLauncherOrShield);

                    break;

                case CombatMode.Magic:

                    var caster = target.GetEquippedWand();
                    if (caster != null && caster.GetAbsorbMagicDamage() != null)
                        return AbsorbMagic(target, caster);

                    break;
            }
            return 1.0f;
        }

        /// <summary>
        /// Static overload for use in server-side AOE paths (e.g. ring spells) where there is no
        /// physical projectile. Uses the attacker WorldObject as the directional source instead of
        /// the projectile position — ring spells radiate from the caster, so this is the correct substitute.
        /// </summary>
        internal static float GetAbsorbMod(WorldObject attacker, Creature target)
        {
            switch (target.CombatMode)
            {
                case CombatMode.Melee:
                    var shield = target.GetEquippedShield();
                    if (shield != null && shield.GetAbsorbMagicDamage() != null)
                        return GetShieldAbsorbMod(attacker, target, shield);
                    break;

                case CombatMode.Missile:
                    var missileLauncherOrShield = target.GetEquippedMissileLauncher() ?? target.GetEquippedShield();
                    if (missileLauncherOrShield != null && missileLauncherOrShield.GetAbsorbMagicDamage() != null)
                        return AbsorbMagic(target, missileLauncherOrShield);
                    break;

                case CombatMode.Magic:
                    var caster = target.GetEquippedWand();
                    if (caster != null && caster.GetAbsorbMagicDamage() != null)
                        return AbsorbMagic(target, caster);
                    break;
            }
            return 1.0f;
        }

        /// <summary>
        /// Core shield magic absorb calculation given a pre-computed angle.
        /// Single source of truth for both projectile and AOE code paths.
        /// </summary>
        /// <param name="angle">Angle in degrees from the incoming source to the target's facing.</param>
        private static float CalculateShieldAbsorb(Creature target, WorldObject shield, float angle)
        {
            // https://asheron.fandom.com/wiki/Shield
            // The formula to determine magic absorption for shields is:
            // Reduction Percent = (cap * specMod * baseSkill * 0.003f) - (cap * specMod * 0.3f)
            // Cap = Maximum reduction
            // SpecMod = 1.0 for spec, 0.8 for trained
            // BaseSkill = 100 to 433 (above 433 base shield you always achieve the maximum %)

            var effectiveAngle = 180.0f;
            if (Math.Abs(angle) > effectiveAngle / 2.0f)
                return 1.0f;

            var shieldSkill = target.GetCreatureSkill(Skill.Shield);
            // ensure trained?
            if (shieldSkill.AdvancementClass < SkillAdvancementClass.Trained || shieldSkill.Base < 100)
                return 1.0f;

            var baseSkill = Math.Min(shieldSkill.Base, 433);
            var specMod = shieldSkill.AdvancementClass == SkillAdvancementClass.Specialized ? 1.0f : 0.8f;
            var cap = (float)(shield.GetAbsorbMagicDamage() ?? 0.0f);

            // speced, 100 skill = 0%
            // trained, 100 skill = 0%
            // speced, 200 skill = 30%
            // trained, 200 skill = 24%
            // speced, 300 skill = 60%
            // trained, 300 skill = 48%
            // speced, 433 skill = 100%
            // trained, 433 skill = 80%

            var reduction = (cap * specMod * baseSkill * 0.003f) - (cap * specMod * 0.3f);
            return Math.Min(1.0f, 1.0f - reduction);
        }

        /// <summary>
        /// Shield absorb calculation using a WorldObject as the directional source (for AOE paths).
        /// Ring spells radiate from the caster, so the caster's position substitutes for projectile position.
        /// </summary>
        private static float GetShieldAbsorbMod(WorldObject attacker, Creature target, WorldObject shield)
        {
            return CalculateShieldAbsorb(target, shield, target.GetAngle(attacker));
        }

        /// <summary>
        /// Calculates the amount of damage a shield absorbs from magic projectile
        /// </summary>
        public float GetShieldMod(Creature target, WorldObject shield)
        {
            // is spell projectile in front of creature target,
            // within shield effectiveness area?
            return CalculateShieldAbsorb(target, shield, target.GetAngle(this));
        }

        /// <summary>
        /// Calculates the damage reduction modifier for bows and casters
        /// with 'Magic Absorbing' property
        /// </summary>
        private static float AbsorbMagic(Creature target, WorldObject item)
        {
            // https://asheron.fandom.com/wiki/Category:Magic_Absorbing

            // Tomes and Bows
            // The formula to determine magic absorption for Tomes and the Fetish of the Dark Idols:
            // - For a 25% maximum item: (magic absorbing %) = 25 - (0.1 * (319 - base magic defense))
            // - For a 10% maximum item: (magic absorbing %) = 10 - (0.04 * (319 - base magic defense))

            // wiki currently has what is likely a typo for the 10% formula,
            // where it has a factor of 0.4 instead of 0.04
            // with 0.4, the 10% items would not start to become effective until base magic defense 294
            // with 0.04, both formulas start to become effective at base magic defense 69

            // using an equivalent formula that produces the correct results for 10% and 25%,
            // and also produces the correct results for any %

            var absorbMagicDamage = item.GetAbsorbMagicDamage();

            if (absorbMagicDamage == null)
                return 1.0f;

            var maxPercent = absorbMagicDamage.Value;

            var baseCap = 319;
            var magicDefBase = target.GetCreatureSkill(Skill.MagicDefense).Base;
            var diff = Math.Max(0, baseCap - magicDefBase);

            var percent = maxPercent - maxPercent * diff * 0.004f;

            return Math.Min(1.0f, 1.0f - (float)percent);
        }

        /// <summary>
        /// Called for a spell projectile to damage its target
        /// </summary>
        public void DamageTarget(Creature target, float damage, bool critical, bool critDefended, bool overpower)
        {
            var targetPlayer = target as Player;

            var tr = Trace;

            if (targetPlayer != null && targetPlayer.ZcDamageImmune && !targetPlayer.Invincible && !target.IsDead)
                targetPlayer.ZcAnnounceAbsorb(ProjectileSource, $"{Math.Round(damage):N0} {Spell.DamageType.ToString().ToLowerInvariant()} damage ({Spell.Name})");
            if (targetPlayer != null && (targetPlayer.Invincible || targetPlayer.ZcDamageImmune) || target.IsDead)
            {
                if (tr != null) { tr.Reason = target.IsDead ? "targetDead" : "invincibleOrImmune"; PetTrace.CombatSpellMiss(this, target, tr); }
                return;
            }

            if (!target.CanBeDamagedBy(ProjectileSource))
            {
                if (tr != null) { tr.Reason = "cannotBeDamagedBy"; PetTrace.CombatSpellMiss(this, target, tr); }
                (ProjectileSource as Player)?.NotifyPetsOnlyTarget(target);
                return;
            }

            if (ProjectileSource is Player fractureCaster && NetherFractureManager.IsHandCastVoidStreak(Spell.Category, FromProc, IsWeaponSpell, HandCastFork))
                NetherFractureManager.BeforeStreak(fractureCaster, target, ref damage);

            var traceVital = Spell.Category == SpellCategory.StaminaLowering ? DamageType.Stamina
                           : Spell.Category == SpellCategory.ManaLowering ? DamageType.Mana : DamageType.Health;
            var traceBefore = tr != null ? PetTrace.VitalCurrent(target, traceVital) : 0u;

            var sourceCreature = ProjectileSource as Creature;
            var sourcePlayer = ProjectileSource as Player;

            var pkBattle = sourcePlayer != null && targetPlayer != null;

            var amount = 0u;
            var percent = 0.0f;
            var mbResult = new ManaBarrierResult();

            var damageRatingMod = 1.0f;
            var heritageMod = 1.0f;
            var sneakAttackMod = 1.0f;
            var critDamageRatingMod = 1.0f;
            var pkDamageRatingMod = 1.0f;

            var damageResistRatingMod = 1.0f;
            var critDamageResistRatingMod = 1.0f;
            var pkDamageResistRatingMod = 1.0f;

            WorldObject equippedCloak = null;
            var zcCloakProc = ZcCloakProc.None;   // T11+ cloak proc fired by this hit (ZcCloakProcs)

            if (target.CanEnrage && !target.IsEnraged && target.Health.Current > 0)
            {
                var healthPercentage = (float)target.Health.Current / target.Health.MaxValue;
                var enrageThreshold = (float)(target.GetProperty(PropertyFloat.EnrageThreshold) ?? 0.2f); // Default to 20%

                if (healthPercentage <= enrageThreshold)
                {
                    target.Enrage(); // Trigger enrage
                    //Console.WriteLine($"[DEBUG] {target.Name} has enraged due to magic damage!");
                }
            }

            // handle life projectiles for stamina / mana
            float preAbsorbDamage = 0f; // set inside health block for MB messaging
            // ILT: method-scoped locals for overkill tracking (avoids instance field thread-safety concern)
            uint spellPreHitHealth = 0, spellRoundedDamage = 0;
            // Crushing Blow as a crit-damage bonus: what this hit applied, for /debugdamage (1 = none)
            var crushCritApplied = 1f;
            if (Spell.Category == SpellCategory.StaminaLowering)
            {
                // (CodeRabbit #632) a drain crit takes the bonus too: on the mirror path the wand's card left the crit race in
                // CalculateDamage, so without this a stamina or mana drain crit lost the card altogether. Before the vital moves.
                if (critical && zcCrushCritMult != 1f)
                {
                    damage *= zcCrushCritMult;
                    crushCritApplied = zcCrushCritMult;
                }
                percent = damage / target.Stamina.MaxValue;
                amount = (uint)-target.UpdateVitalDelta(target.Stamina, (int)-Math.Round(damage));
            }
            else if (Spell.Category == SpellCategory.ManaLowering)
            {
                if (critical && zcCrushCritMult != 1f)   // as the stamina drain above
                {
                    damage *= zcCrushCritMult;
                    crushCritApplied = zcCrushCritMult;
                }
                percent = damage / target.Mana.MaxValue;
                amount = (uint)-target.UpdateVitalDelta(target.Mana, (int)-Math.Round(damage));
            }
            else
            {
                // for possibly applying sneak attack to magic projectiles,
                // only do this for health-damaging projectiles?
                if (sourcePlayer != null)
                {
                    // TODO: use target direction vs. projectile position, instead of player position
                    // could sneak attack be applied to void DoTs?
                    sneakAttackMod = sourcePlayer.GetSneakAttackMod(target);
                    //Console.WriteLine("Magic sneak attack:  + sneakAttackMod);
                    heritageMod = sourcePlayer.GetHeritageBonus(sourcePlayer.GetEquippedWand()) ? 1.05f : 1.0f;
                }

                var damageRating = sourceCreature?.GetDamageRating() ?? 0;
                damageRatingMod = Creature.AdditiveCombine(Creature.GetPositiveRatingMod(damageRating), heritageMod, sneakAttackMod);

                damageResistRatingMod = target.GetDamageResistRatingMod(CombatType.Magic);

                // Zone Control spell crits mirror melee (owner 2026-10-04): Crit Damage Rating multiplies the crit on its
                // own, exactly as DamageEvent does (DamageBeforeMitigation *= crit DR mod), instead of folding into
                // Damage Rating. Stock (retail, PvP, monster casts) keeps the additive combine.
                var critDamageOnTop = 1.0f;
                if (critical)
                {
                    critDamageRatingMod = Creature.GetPositiveRatingMod(sourceCreature?.GetCritDamageRating() ?? 0);
                    critDamageResistRatingMod = Creature.GetNegativeRatingMod(target.GetCritDamageResistRating());

                    var normalDamageRatingMod = damageRatingMod;
                    var normalDamageResistRatingMod = damageResistRatingMod;

                    if (Creature.ZcSpellCritMirrorsMelee(sourceCreature, ProjectileLauncher, target, FromProc))
                        critDamageOnTop = critDamageRatingMod;
                    else
                        damageRatingMod = Creature.AdditiveCombine(damageRatingMod, critDamageRatingMod);
                    damageResistRatingMod = Creature.AdditiveCombine(damageResistRatingMod, critDamageResistRatingMod);

                    // Zone Control crit compression (owner 2026-10-21, as DamageEvent): the crit's multiple of the same hit
                    // without it = its crit bonus (CalculateDamage) x what Crit Damage Rating added here
                    var rawCrit = zcCritBaseMult * damageRatingMod * critDamageOnTop / normalDamageRatingMod;
                    damageResistRatingMod = target.ZcCritResistMod(sourceCreature, rawCrit, normalDamageResistRatingMod, damageResistRatingMod);
                }

                if (pkBattle)
                {
                    pkDamageRatingMod = Creature.GetPositiveRatingMod(sourceCreature?.GetPKDamageRating() ?? 0);
                    pkDamageResistRatingMod = Creature.GetNegativeRatingMod(target.GetPKDamageResistRating());

                    damageRatingMod = Creature.AdditiveCombine(damageRatingMod, pkDamageRatingMod);
                    damageResistRatingMod = Creature.AdditiveCombine(damageResistRatingMod, pkDamageResistRatingMod);
                }

                // Rating chain applies unconditionally (2026-08-02, owner ruling): authored spell_damage
                // is a PRE-mitigation base replacement, so Damage Rating and the defender's Damage Resist
                // Rating hit spells exactly like they hit melee. (Old WYSIWYG skip removed.)
                damage *= damageRatingMod * damageResistRatingMod * critDamageOnTop;

                // Crushing Blow as a crit-damage bonus (owner 2026-11-26): x (1 + bonus) on the final crit, after the compression
                // folded into damageResistRatingMod above (1 unless CalculateDamage found a card on the mirror path)
                if (critical)
                {
                    damage *= zcCrushCritMult;
                    crushCritApplied = zcCrushCritMult;
                }

                // Apply enrage damage reduction for the defender
                if (target.IsEnraged)
                {
                    var enrageReduction = target.EnrageDamageReduction ?? 0.0f; // Default to 0% reduction
                    damage *= (1.0f - enrageReduction);
                    //Console.WriteLine($"[DEBUG] Enrage Damage Reduction Applied by Defender: {enrageReduction * 100}%, Final Damage: {damage}");
                }

                // Zone Control percent-HP floor (an option since 2026-10-01): a monster's harmful health-damage spell
                // deals at least a %HP chunk to a player. Taken here, after the rating mods, so the floor lands at the
                // felt scale (mirrors the melee ordering).
                if (damage > 0 && Spell.IsHarmful && targetPlayer != null && sourceCreature != null
                    && Spell.DamageType != DamageType.Stamina && Spell.DamageType != DamageType.Mana)
                {
                    var pctHpFloor = Creature.GetPercentHpFloorDamage(sourceCreature, targetPlayer, critical);
                    if (pctHpFloor > damage)
                    {
                        if (ServerConfig.damage_event_debug_server_log.Value)
                            log.Info($"[SpellFloor] floor won: preFloor={damage:F2} floor={pctHpFloor:F2} attacker={sourceCreature.Name} ({sourceCreature.Guid}) defender={targetPlayer.Name} spell={Spell.Name} ({Spell.Id})");
                        damage = pctHpFloor;
                    }
                }

                // Salvage Bag weapon traits (owner 2026-11-28, mirrors DamageEvent): the Feeble bane lowers a harmful spell
                // PROJECTILE from that weapon - a bolt, streak or arc cast through the wand, or a weapon's own Cast on Strike
                // arc (ProjectileLauncher is the weapon either way). In the default ring mode a player's RING never comes
                // here: its damage is made in Player.ApplyRingSpellAreaDamage, which has the same two hooks (a Classic-mode
                // ring's projectiles do come here, and take these). Before the pct-HP amount below, which it never scales.
                // Health damage only, like the hooks around it.
                // Whether the spell landed is read BEFORE the trait (mirrors DamageEvent): Feeble at 100% takes the damage
                // to 0, and key 44, Life on Hit and the damage-taken multiplier below must not be switched off by a bane.
                var landedBeforeFeeble = damage > 0;
                if (damage > 0 && Spell.IsHarmful && sourcePlayer != null)
                {
                    var feebleMod = ACE.Server.Entity.WeaponTraits.DamageDealtMod(ProjectileLauncher, sourcePlayer);
                    if (feebleMod != 1.0f)
                        damage *= feebleMod;
                }

                // Zone Control pct-HP damage special (key 44): flat pct of the mob's max HP, added AFTER
                // every rating/mitigation step so nothing scales it (mirrors DamageEvent.cs). Player
                // caster vs a zone-profiled monster only; NO-KILL + cooldown inside.
                var pctHpAdd = 0f;
                if (landedBeforeFeeble && sourcePlayer != null && targetPlayer == null)
                {
                    pctHpAdd = sourcePlayer.ZcTryPctHpDamage(target);
                    sourcePlayer.ZcTryLifeOnHit(target);             // key 48 Life on Hit (heals the caster; cooldown inside)
                }

                // DAMAGE TAKEN multiplier (owner 2026-10-05, mirrors DamageEvent): a harmful spell on a Zone Control monster. Key 44
                // only ever scaled DOWN by it (its NO-KILL amount must never become a killing blow).
                var spellTakenMult = landedBeforeFeeble && Spell.IsHarmful && targetPlayer == null
                    ? ACE.Server.Managers.ZoneControl.ZoneControlManager.MonsterDamageTakenMultFor(target,
                        // per attack type (owner 2026-10-12): the spell's school, a proc as the weapon that fired it
                        ACE.Server.Managers.ZoneControl.ZoneControlManager.AttackKindOfSpell(sourceCreature, ProjectileLauncher, Spell, FromProc)) : 1f;
                damage = damage * spellTakenMult + pctHpAdd * Math.Min(spellTakenMult, 1f);

                // TRUE DAMAGE (owner 2026-10-01, mirrors DamageEvent): the zone's fixed amount, after every rating and
                // mitigation step. Kept apart until after the cloak and Mana Barrier, which never act on it.
                var spellTrueDamage = 0f;
                if (Spell.IsHarmful && targetPlayer != null && sourceCreature != null && !(sourceCreature is Player)
                    && Spell.DamageType != DamageType.Stamina && Spell.DamageType != DamageType.Mana)
                    spellTrueDamage = Creature.GetTrueDamage(sourceCreature, targetPlayer, critical, isSpell: true);

                // per-monster DAMAGE MULTIPLIER (owner 2026-10-03, mirrors DamageEvent): the spell's normal part and its
                // True Damage, before the cloak / Mana Barrier.
                if (Spell.IsHarmful && targetPlayer != null)
                {
                    // a weapon's Cast on Strike is no spell CAST: it never takes the magic archetype dial
                    var spellDamageMult = ACE.Server.Managers.ZoneControl.ZoneControlManager.MonsterDamageMultForKind(sourceCreature, targetPlayer, FromProc ? (CombatType?)null : CombatType.Magic);
                    if (spellDamageMult != 1f)
                    {
                        damage *= spellDamageMult;
                        spellTrueDamage *= spellDamageMult;
                    }
                }

                // Salvage Bag weapon traits (owner 2026-11-28, mirrors DamageEvent): the Vulnerable bane on a weapon the
                // target wields raises the whole harmful hit, normal part and True Damage.
                if (Spell.IsHarmful && targetPlayer != null && damage + spellTrueDamage > 0)
                {
                    var vulnerableMod = ACE.Server.Entity.WeaponTraits.DamageTakenMod(targetPlayer);
                    if (vulnerableMod != 1.0f)
                    {
                        damage *= vulnerableMod;
                        spellTrueDamage *= vulnerableMod;
                    }
                }

                percent = damage / target.Health.MaxValue;

                //Console.WriteLine($"Damage rating: " + Creature.ModToRating(damageRatingMod));

                equippedCloak = target.EquippedCloak;

                // T11+ cloak procs (owner 2026-10-28): both parts of the hit, before the barrier. Smoke Screen / Artful Dodger
                // act here; Calming Breeze / Asheron's Grace after the hit (PostHit, in the alive block below).
                if (targetPlayer != null && Spell.IsHarmful)
                {
                    var zcHitBefore = damage + spellTrueDamage;
                    zcCloakProc = ZcCloakProcs.PreHit(targetPlayer, ProjectileSource, ref damage, ref spellTrueDamage);
                    percent = damage / target.Health.MaxValue;

                    // negated (Smoke Screen) or wholly taken on stamina (Artful Dodger): nothing reaches health, so stop here as
                    // the melee path does - no Battle Mending off a hit that did no damage, no "hits you for 0 points" lines
                    // (review 2026-10-29). The proc printed its own message; keep the attacker as the player's current target.
                    var zcHitAfter = damage + spellTrueDamage;
                    if (zcHitAfter != zcHitBefore && zcHitAfter < 0.5f)
                    {
                        if (sourceCreature != null)
                            targetPlayer.SetCurrentAttacker(sourceCreature);
                        return;
                    }
                }

                if (equippedCloak != null && Cloak.HasDamageProc(equippedCloak) && Cloak.RollProc(equippedCloak, percent))
                {
                    var reducedDamage = Cloak.GetReducedAmount(ProjectileSource, damage);

                    Cloak.ShowMessage(target, ProjectileSource, damage, reducedDamage);

                    damage = reducedDamage;
                    percent = damage / target.Health.MaxValue;
                }

                // ILT: clear stale split arrow kill tracking before UpdateVitalDelta
                // so the death message path sees the correct weapon type.
                target.RemoveProperty(PropertyBool.LastHitWasSplitArrow);
                target.RemoveProperty(PropertyInstanceId.LastSplitArrowProjectile);
                target.RemoveProperty(PropertyInstanceId.LastSplitArrowShooter);

                // ── Mana Barrier ───────────────────────────────────────────────────────
                preAbsorbDamage = damage + spellTrueDamage; // preserve for messaging
                if (targetPlayer != null)
                {
                    if (damage > 0)
                        mbResult = targetPlayer.TryAbsorbWithManaBarrier(ref damage, Spell.DamageType);
                }
                else if (target.HasManaBarrier)
                    mbResult = target.TryAbsorbWithManaBarrier(ref damage, Spell.DamageType);
                damage += spellTrueDamage;   // True Damage goes back on after the barrier

                if (mbResult.FullyAbsorbed && spellTrueDamage <= 0)
                    amount = 0;
                else
                {
                    spellPreHitHealth = (uint)Math.Max(0, target.Health.Current);
                    // the same cap as Player.TakeDamage (2026-10-02): past uint range the cast wraps - no damage instead of death
                    if (float.IsNaN(damage)) damage = 0;
                    var roundedDamage = (uint)Math.Round(Math.Min(damage, Player.MaxSingleHit));

                    // Zone Control Cheat Death (key 45): lethal hit -> land on 1 HP + immunity window
                    if (targetPlayer != null)
                        roundedDamage = targetPlayer.ZcTryCheatDeath(ProjectileSource, roundedDamage);

                    amount = (uint)-target.UpdateVitalDelta(target.Health, (int)-roundedDamage);
                    spellRoundedDamage = roundedDamage;
                }

                target.DamageHistory.Add(ProjectileSource, Spell.DamageType, amount);

                // Zone Control Battle Mending (key 42): survived, but under the threshold -> heal to full
                if (targetPlayer != null && (!mbResult.FullyAbsorbed || spellTrueDamage > 0))
                    targetPlayer.ZcTryBattleMend(ProjectileSource);
                // ───────────────────────────────────────────────────────────────────

                if (target is CombatPet spellPet)
                {
                    CombatPet.TryNotifyOwnerIncomingSpell(spellPet, ProjectileSource, Spell.DamageType, amount, Spell.Name);
                    // Spell health damage bypasses Creature.TakeDamage — arm owner-follow recall cooldown here too.
                    if (amount > 0)
                        spellPet.ApplyOwnerFollowRecallBlockFromDamage(amount, "SpellProjectile.health");
                }

                //if (targetPlayer != null && targetPlayer.Fellowship != null)
                    //targetPlayer.Fellowship.OnVitalUpdate(targetPlayer);
            }

            var traceDealt = amount;              // the vital change actually applied (0 when fully absorbed)
            amount = (uint)Math.Round(damage);    // full amount for debugging

            if (tr != null)
                PetTrace.CombatSpellDamage(this, target, tr, heritageMod, sneakAttackMod, critDamageRatingMod, critDamageResistRatingMod,
                    pkDamageRatingMod, pkDamageResistRatingMod, damageRatingMod, damageResistRatingMod, damage, traceVital, traceBefore, traceDealt, mbResult.AmountAbsorbed);

            // show debug info
            if (sourceCreature != null && sourceCreature.DebugDamage.HasFlag(Creature.DebugDamageType.Attacker))
            {
                ShowInfo(sourceCreature, heritageMod, sneakAttackMod, damageRatingMod, damageResistRatingMod, critDamageRatingMod, critDamageResistRatingMod, pkDamageRatingMod, pkDamageResistRatingMod, damage, crushCritApplied);
            }
            if (target.DebugDamage.HasFlag(Creature.DebugDamageType.Defender))
            {
                ShowInfo(target, heritageMod, sneakAttackMod, damageRatingMod, damageResistRatingMod, critDamageRatingMod, critDamageResistRatingMod, pkDamageRatingMod, pkDamageResistRatingMod, damage, crushCritApplied);
            }

            var nonHealth = Spell.Category == SpellCategory.StaminaLowering || Spell.Category == SpellCategory.ManaLowering;

            if (target.IsAlive)
            {
                string verb = null, plural = null;
                Strings.GetAttackVerb(Spell.DamageType, percent, ref verb, ref plural);

                var critMsg = critical ? "Critical hit! " : "";
                var sneakMsg = sneakAttackMod > 1.0f ? "Sneak Attack! " : "";
                var overpowerMsg = overpower ? "Overpower! " : "";
                var mbSuffix = targetPlayer != null ? targetPlayer.GetManaBarrierSuffix(mbResult)
                    : (mbResult.AmountAbsorbed > 0 ? $" [Barrier Remaining: {target.Mana.Current:N0}/{target.Mana.MaxValue:N0}]" : "");

                // Show actual damage landed (0 when fully absorbed); mbSuffix describes what the barrier blocked.
                var displayAmount = amount;

                // Zone Control "Cast on Strike" reads with its OWN name and its own sentence (owner
                // 2026-08-27). The rename exists because the client would otherwise print the DAT
                // name, and "Nether Arc I" reads as a weak spell when the card is anything but.
                //
                // 🔴 FIXED 2026-09-10 (fourth review): the old comment here claimed "every retail proc
                // - cloaks, aetheria, the player Ring Glyph crafts - keeps the stock message", and the
                // code did the OPPOSITE. TryGetProcDisplayName is keyed on SPELL ID ALONE, and its
                // table is full of RETAIL ids - 2753 Blade Arc, 2718 Force Arc, the 1783-1789 ring set.
                // Those are exactly the spells the ~11,700 player Ring Glyph crafts use, so a
                // base-world player proccing a retail weapon got renamed attacker- AND defender-side
                // combat lines. Damage was never affected; this is message text only. Now gated on the
                // same endgameCrit that governs the rest of this cast, so the name follows the model.
                // (endgameCrit is a local in CalculateDamage and not in scope here, so the same gate is
                // recomputed from the instance members it was built from: the casting creature and
                // ProjectileLauncher.)
                var zcProcName = (string)null;
                if (FromProc
                    && ACE.Server.Managers.ZoneControl.ZoneControlManager.EndgameRulesApply(
                        ProjectileSource as Creature, ProjectileLauncher))
                {
                    ACE.Server.Managers.ZoneControl.ZoneLootMutator.TryGetProcDisplayName(Spell.Id, out zcProcName);
                }

                if (sourcePlayer != null)
                {
                    var critProt = critDefended ? " Your critical hit was avoided with their augmentation!" : "";
                    var amtStr = Creature.FormatDamage(displayAmount, sourcePlayer.DamageNumberFormat);

                    var attackerMsg = zcProcName != null
                        ? $"{critMsg}{overpowerMsg}{sneakMsg}{zcProcName} hits {target.Name} for {amtStr} {ZcElementWord(Spell.DamageType)} damage.{critProt}{mbSuffix}"
                        : $"{critMsg}{overpowerMsg}{sneakMsg}You {verb} {target.Name} for {amtStr} points with {Spell.Name}.{critProt}{mbSuffix}";

                    // could these crit / sneak attack?
                    if (nonHealth)
                    {
                        var vital = Spell.Category == SpellCategory.StaminaLowering ? "stamina" : "mana";
                        attackerMsg = $"With {Spell.Name} you drain {amtStr} points of {vital} from {target.Name}.";
                    }

                    if (!sourcePlayer.SquelchManager.Squelches.Contains(target, ChatMessageType.Magic))
                        sourcePlayer.Session.Network.EnqueueSend(new GameMessageSystemChat(attackerMsg, ChatMessageType.Magic));
                }

                if (targetPlayer != null && ProjectileSource != null)
                {
                    var critProt = critDefended ? " Your augmentation allows you to avoid a critical hit!" : "";
                    var amtStr = Creature.FormatDamage(displayAmount, targetPlayer.DamageNumberFormat);

                    var defenderMsg = zcProcName != null
                        ? $"{critMsg}{overpowerMsg}{sneakMsg}{ProjectileSource.Name}'s {zcProcName} hits you for {amtStr} {ZcElementWord(Spell.DamageType)} damage.{critProt}{mbSuffix}"
                        : $"{critMsg}{overpowerMsg}{sneakMsg}{ProjectileSource.Name} {plural} you for {amtStr} points with {Spell.Name}.{critProt}{mbSuffix}";

                    if (nonHealth)
                    {
                        var vital = Spell.Category == SpellCategory.StaminaLowering ? "stamina" : "mana";
                        defenderMsg = $"{ProjectileSource.Name} casts {Spell.Name} and drains {amtStr} points of your {vital}.";
                    }

                    if (!targetPlayer.SquelchManager.Squelches.Contains(ProjectileSource, ChatMessageType.Magic))
                        targetPlayer.Session.Network.EnqueueSend(new GameMessageSystemChat(defenderMsg, ChatMessageType.Magic));

                    if (sourceCreature != null)
                        targetPlayer.SetCurrentAttacker(sourceCreature);
                }

                if (!nonHealth)
                {
                    // T11+ cloak procs: Calming Breeze / Asheron's Grace, now that the hit has landed
                    if (targetPlayer != null)
                        ZcCloakProcs.PostHit(targetPlayer, zcCloakProc);

                    if (equippedCloak != null && Cloak.HasProcSpell(equippedCloak))
                        Cloak.TryProcSpell(target, ProjectileSource, equippedCloak, percent);
                }
            }
            else
            {
                var lastDamager = ProjectileSource != null ? new DamageHistoryInfo(ProjectileSource) : null;

                // ILT: overkill for spell kills — spell path bypasses Monster_Combat.TakeDamage.
                // Pre-hit health and rounded damage captured as locals above before UpdateVitalDelta.
                if (lastDamager != null && spellRoundedDamage > spellPreHitHealth)
                    lastDamager.OverkillAmount = spellRoundedDamage - spellPreHitHealth;

                // ILT: victim-side killing blow message (mirrors Player_Combat.TakeDamageInternal).
                // The alive-path message block is skipped when the target dies, so send it here.
                if (targetPlayer != null && spellRoundedDamage > 0)
                {
                    string killVerb = null, killPlural = null;
                    Strings.GetAttackVerb(Spell.DamageType, percent, ref killVerb, ref killPlural);
                    var killCritMsg      = critical ? "Critical hit! " : "";
                    var killOverpowerMsg = overpower ? "Overpower! " : "";
                    var killSneakMsg     = sneakAttackMod > 1.0f ? "Sneak Attack! " : "";
                    var overkill         = spellRoundedDamage > spellPreHitHealth ? spellRoundedDamage - spellPreHitHealth : 0u;
                    var killAmtStr       = Creature.FormatDamage(spellRoundedDamage, targetPlayer.DamageNumberFormat);
                    var killMbSuffix     = targetPlayer.GetManaBarrierSuffix(mbResult);
                    var overkillSuffix   = (overkill > 0 && targetPlayer.ShowOverkill)
                        ? $" [Overkill: {Creature.FormatDamage(overkill, targetPlayer.DamageNumberFormat)}]"
                        : "";
                    // Death notifications intentionally bypass squelch — player should always see what killed them.
                    targetPlayer.SendMessage(
                        $"{killCritMsg}{killOverpowerMsg}{killSneakMsg}{ProjectileSource.Name} {killPlural} you for {killAmtStr} points with {Spell.Name}!{killMbSuffix}{overkillSuffix}",
                        ChatMessageType.CombatEnemy);
                }

                target.OnDeath(lastDamager, Spell.DamageType, critical);
                target.Die();
            }

            if (sourceCreature != null)
            {
                var emoteDamageType = nonHealth
                    ? (Spell.Category == SpellCategory.StaminaLowering ? DamageType.Stamina : DamageType.Mana)
                    : Spell.DamageType;

                target.EmoteManager.OnDamage(sourceCreature, emoteDamageType);

                if (critical && target.IsAlive)
                    target.EmoteManager.OnReceiveCritical(sourceCreature);
            }
        }

        /// <summary>
        /// Sets the physics state for a launched projectile
        /// </summary>
        public void SetProjectilePhysicsState(WorldObject target, bool useGravity)
        {
            if (useGravity)
                GravityStatus = true;

            CurrentMotionState = null;
            Placement = null;

            // TODO: Physics description timestamps (sequence numbers) don't seem to be getting updated

            //Console.WriteLine("SpellProjectile PhysicsState: " + PhysicsObj.State);

            var pos = Location.Pos;
            var rotation = Location.Rotation;
            PhysicsObj.Position.Frame.Origin = pos;
            PhysicsObj.Position.Frame.Orientation = rotation;

            var velocity = Velocity;
            //velocity = Vector3.Transform(velocity, Matrix4x4.Transpose(Matrix4x4.CreateFromQuaternion(rotation)));
            PhysicsObj.Velocity = velocity;

            if (target != null)
                PhysicsObj.ProjectileTarget = target.PhysicsObj;

            PhysicsObj.set_active(true);
        }

        public static void ShowInfo(Creature observed, Spell spell, CreatureSkill skill, float criticalChance, bool criticalHit, bool critDefended, bool overpower, float weaponCritDamageMod,
            float magicSkillBonus, long baseDamage, float critDamageBonus, float elementalDamageMod, float slayerMod,
            float weaponResistanceMod, float resistanceMod, float absorbMod,
            float lifeProjectileDamage, float lifeMagicDamage, float finalDamage)
        {
            var observer = PlayerManager.GetOnlinePlayer(observed.DebugDamageTarget);
            if (observer == null)
            {
                observed.DebugDamage = Creature.DebugDamageType.None;
                return;
            }

            var info = $"Skill: {skill.Skill.ToSentence()}\n";
            info += $"CriticalChance: {criticalChance}\n";
            info += $"CriticalHit: {criticalHit}\n";

            if (critDefended)
                info += $"CriticalDefended: {critDefended}\n";

            info += $"Overpower: {overpower}\n";
        
            if (spell.MetaSpellType == ACE.Entity.Enum.SpellType.LifeProjectile)
            {
                // life magic projectile
                info += $"LifeProjectileDamage: {lifeProjectileDamage}\n";
                info += $"DamageRatio: {spell.DamageRatio}\n";
                info += $"LifeMagicDamage: {lifeMagicDamage}\n";
            }
            else
            {
                // war/void projectile
                var difficulty = Math.Min(spell.Power, 350);
                info += $"Difficulty: {difficulty}\n";

                if (magicSkillBonus != 0.0f)
                    info += $"SkillBonus: {magicSkillBonus}\n";

                info += $"BaseDamageRange: {spell.MinDamage} - {spell.MaxDamage}\n";
                info += $"BaseDamage: {baseDamage}\n";
                info += $"DamageType: {spell.DamageType}\n";
            }

            if (weaponCritDamageMod != 1.0f)
                info += $"WeaponCritDamageMod: {weaponCritDamageMod}\n";

            if (critDamageBonus != 0)
                info += $"CritDamageBonus: {critDamageBonus}\n";

            if (elementalDamageMod != 1.0f)
                info += $"ElementalDamageMod: {elementalDamageMod}\n";

            if (slayerMod != 1.0f)
                info += $"SlayerMod: {slayerMod}\n";

            if (weaponResistanceMod != 1.0f)
                info += $"WeaponResistanceMod: {weaponResistanceMod}\n";

            if (resistanceMod != 1.0f)
                info += $"ResistanceMod: {resistanceMod}\n";

            if (absorbMod != 1.0f)
                info += $"AbsorbMod: {absorbMod}\n";

            //observer.Session.Network.EnqueueSend(new GameMessageSystemChat(info, ChatMessageType.Broadcast));
            observer.DebugDamageBuffer += info;
        }

        public static void ShowInfo(Creature observed, float heritageMod, float sneakAttackMod, float damageRatingMod, float damageResistRatingMod,
            float critDamageRatingMod, float critDamageResistRatingMod, float pkDamageRatingMod, float pkDamageResistRatingMod, float damage,
            float crushCritBonusMod = 1.0f)
        {
            var observer = PlayerManager.GetOnlinePlayer(observed.DebugDamageTarget);
            if (observer == null)
            {
                observed.DebugDamage = Creature.DebugDamageType.None;
                return;
            }
            var info = "";

            if (heritageMod != 1.0f)
                info += $"HeritageMod: {heritageMod}\n";

            if (sneakAttackMod != 1.0f)
                info += $"SneakAttackMod: {sneakAttackMod}\n";

            if (critDamageRatingMod != 1.0f)
                info += $"CritDamageRatingMod: {critDamageRatingMod}\n";

            if (pkDamageRatingMod != 1.0f)
                info += $"PkDamageRatingMod: {pkDamageRatingMod}\n";

            if (damageRatingMod != 1.0f)
                info += $"DamageRatingMod: {damageRatingMod}\n";

            if (critDamageResistRatingMod != 1.0f)
                 info += $"CritDamageResistRatingMod: {critDamageResistRatingMod}\n";

            if (pkDamageResistRatingMod != 1.0f)
                info += $"PkDamageResistRatingMod: {pkDamageResistRatingMod}\n";

            if (damageResistRatingMod != 1.0f)
                info += $"DamageResistRatingMod: {damageResistRatingMod}\n";

            // (CodeRabbit #632) the same line DamageEvent.ShowInfo prints for a melee or missile crit
            if (crushCritBonusMod != 1.0f)
                info += $"CrushCritBonusMod: {crushCritBonusMod:F4} (Crushing Blow, on the final crit)\n";

            info += $"Final damage: {damage}";

            observer.Session.Network.EnqueueSend(new GameMessageSystemChat(observer.DebugDamageBuffer + info, ChatMessageType.Broadcast));

            observer.DebugDamageBuffer = null;
        }
    }
}
