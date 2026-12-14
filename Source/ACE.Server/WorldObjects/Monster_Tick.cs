using System;
using System.Diagnostics;

using ACE.Entity.Enum;
using ACE.Server.Managers;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        protected const double monsterTickInterval = 0.3;

        public double NextMonsterTickTime;

        /// <summary>
        /// Fixed desync offset per creature to spread tick processing across time
        /// Set once at spawn, maintained forever to ensure consistent tick rate
        /// -1 indicates uninitialized, will be set to 0-0.6s on first tick
        /// </summary>
        private double monsterTickDesyncOffset = -1;

        private bool firstUpdate = true;

        /// <summary>
        /// Determines if an idle monster can skip full AI processing
        /// Returns true only if: no target, idle state, and hasn't been damaged
        /// Note: Only called after !IsAwake early return, so IsAwake is always true here
        /// Ensures monsters still respond to attacks and proximity aggro
        /// </summary>
        private bool ShouldSkipIdleMonsterTick()
        {
            return AttackTarget == null && 
                   MonsterState == State.Idle && 
                   DamageHistory.IsEmpty;
        }

        /// <summary>
        /// One-time attack stance on wake; combat pets clear <see cref="firstUpdate"/> even if stance polish keeps animating
        /// so idle-follow ticks do not stall forever with firstUpdate=true.
        /// </summary>
        private void AdvanceCombatPetFirstUpdateStance()
        {
            if (!firstUpdate)
                return;

            if (CurrentMotionState == null)
            {
                log.Warn($"[Monster_Tick] 0x{Guid} {Name} has a null CurrentMotionState setting to NonCombat");
                CurrentMotionState = new ACE.Server.Entity.Motion(MotionStance.NonCombat, MotionCommand.Ready);
            }

            if (CurrentMotionState.Stance == MotionStance.NonCombat)
                DoAttackStance();

            if (IsAnimating)
            {
                if (CombatPet.IsAiDebugConsoleEnabled && this is CombatPet animPet)
                    CombatPet.DebugAiConsole(animPet, "engaged", "firstUpdate IsAnimating after DoAttackStance (combat loop continues)", force: true);

                PhysicsObj.update_object();
                if (this is not CombatPet)
                    return;
            }

            firstUpdate = false;
        }

        /// <summary>
        /// Primary dispatch for monster think
        /// </summary>
        public void Monster_Tick(double currentUnixTime)
        {
            UpdateAuraBuffs(currentUnixTime);
            FlushNearbyHealth();

            if (IsChessPiece && this is GamePiece gamePiece)
            {
                // faster than vtable?
                gamePiece.Tick(currentUnixTime);
                return;
            }

            if (IsPassivePet && this is Pet pet)
            {
                pet.Tick(currentUnixTime);
                return;
            }

            // Initialize desync offset on first tick only to spread spawns across time
            // After first tick, use standard interval to maintain consistent tick rate
            if (monsterTickDesyncOffset < 0)
            {
                // First tick: Apply desync offset to stagger initial spawn timing
                monsterTickDesyncOffset = Common.ThreadSafeRandom.Next(0.0f, (float)(monsterTickInterval * 2));
                NextMonsterTickTime = currentUnixTime + monsterTickInterval + monsterTickDesyncOffset;
                monsterTickDesyncOffset = 0; // Mark as applied, use standard interval from now on
            }
            else
            {
                // Subsequent ticks: Use standard interval (offset is maintained via currentUnixTime)
                NextMonsterTickTime = currentUnixTime + monsterTickInterval;
            }

            if (!IsAwake)
            {
                if (this is CombatPet asleepPet && CombatPet.IsAiDebugConsoleEnabled)
                    CombatPet.DebugAiConsole(asleepPet, "tick", "return !IsAwake");

                if (IsFactionMob || HasFoeType)
                    FactionMob_CheckMonsters();

                // FactionMob_CheckMonsters ignores players; extended foe mobs still need idle proximity wake when the player is standing still
                if (HasFoeType && UsesExtendedFoeTargeting)
                    ExtendedFoeWakeFromProximity();

                return;
            }

            if (IsDead) return;

            // Engaged combat pets skip Pet.SlowTick; apply the same max owner distance despawn as idle pets (~1 Hz).
            // Include State.Return (pet walking home with no AttackTarget) so returning pets are not exempt from despawn.
            if (this is CombatPet engagedRangePet
                && (engagedRangePet.AttackTarget != null || engagedRangePet.MonsterState == State.Return)
                && engagedRangePet.TryDespawnIfOwnerBeyondMaxFollowThrottled(currentUnixTime))
            {
                if (CombatPet.IsAiDebugConsoleEnabled)
                    CombatPet.DebugAiConsole(engagedRangePet, "tick", "return owner beyond max follow (despawn)", force: true);
                return;
            }

            if (EmoteManager.IsBusy)
            {
                if (this is CombatPet busyPet && CombatPet.IsAiDebugConsoleEnabled)
                    CombatPet.DebugAiConsole(busyPet, "tick", "return EmoteManager.IsBusy");
                return;
            }

            // Owner leash while engaged: if the owner kites beyond recall distance, drop target so follow can run (even during recall-block window).
            if (this is CombatPet ownerLeashPet
                && ServerConfig.pet_combat_follow_owner_when_idle.Value
                && ServerConfig.pet_combat_owner_recall_distance_m.Value > 0
                && ownerLeashPet.AttackTarget != null
                && ownerLeashPet.P_PetOwner?.PhysicsObj != null
                && ownerLeashPet.GetCylinderDistance(ownerLeashPet.P_PetOwner) > (float)ServerConfig.pet_combat_owner_recall_distance_m.Value)
            {
                if (CombatPet.IsAiDebugConsoleEnabled)
                {
                    var recallNote = ownerLeashPet.IsOwnerFollowRecallBlocked() ? " (recall_block active, still dropping)" : "";
                    CombatPet.DebugAiConsole(ownerLeashPet, "tick",
                        $"owner_recall DROP atk={(ownerLeashPet.AttackTarget as Creature)?.Name} ownerDist={ownerLeashPet.GetCylinderDistance(ownerLeashPet.P_PetOwner):F1}m > {ServerConfig.pet_combat_owner_recall_distance_m.Value:F0}m{recallNote}", force: true);
                }

                if (ownerLeashPet.IsOwnerFollowRecallBlocked())
                    CombatPet.TraceRecallBlockStatic(ownerLeashPet, "Monster_Tick.owner_recall_drop",
                        $"ownerDist>{ServerConfig.pet_combat_owner_recall_distance_m.Value:F0}m recall_block_does_not_suppress_kite");

                ownerLeashPet.AttackTarget = null;
                ownerLeashPet.ResetAttack();
                ((Pet)ownerLeashPet).Tick(currentUnixTime);
                HandleFindTarget();
                return;
            }

            // Hard leash radius (independent of idle-follow toggle): if configured, drop target when pet strays too far from owner.
            if (this is CombatPet hardLeashPet
                && hardLeashPet.AttackTarget != null
                && hardLeashPet.IsBeyondCombatHardLeashFromOwner())
            {
                if (CombatPet.IsAiDebugConsoleEnabled)
                    CombatPet.DebugAiConsole(hardLeashPet, "tick",
                        $"owner_tether DROP atk={(hardLeashPet.AttackTarget as Creature)?.Name} ownerDist={hardLeashPet.GetCylinderDistance(hardLeashPet.P_PetOwner):F1}m > {CombatPet.GetCombatPetOwnerTetherM():F0}m", force: true);
                hardLeashPet.AttackTarget = null;
                hardLeashPet.ResetAttack();
                ((Pet)hardLeashPet).Tick(currentUnixTime);
                return;
            }

            // Idle combat pets: use the same Pet.Tick path as passive pets (physics cadence + SlowTick recall),
            // then only run target search. Without this, idle undamaged pets hit ShouldSkipIdleMonsterTick and
            // never reach follow logic; physics also diverged from passive Pet.Tick.
            if (this is CombatPet combatPetRecall
                && ServerConfig.pet_combat_follow_owner_when_idle.Value
                && AttackTarget == null
                && MonsterState != State.Return)
            {
                if (CombatPet.IsAiDebugConsoleEnabled)
                    CombatPet.DebugAiConsole(combatPetRecall, "idle_follow",
                        $"Pet.Tick+HandleFindTarget firstUpdate={firstUpdate}");
                ((Pet)combatPetRecall).Tick(currentUnixTime);

                // Catching up to owner: skip target scan so defer_acquire does not fight MoveToObject follow.
                if (!combatPetRecall.IsBeyondCombatHardLeashFromOwner())
                    HandleFindTarget();

                AdvanceCombatPetFirstUpdateStance();

                // Target acquired while still within hard leash — run combat this tick instead of idling until next tick.
                if (AttackTarget == null || combatPetRecall.IsBeyondCombatHardLeashFromOwner())
                    return;
            }

            // Optimization: Skip AI tick for idle monsters with no targets nearby
            // Reduces CPU load in high-density landblocks significantly
            // Impact: ~80% CPU reduction in landblocks with 400+ creatures (320 idle, 80 active)
            // Critical: Must check DamageHistory.IsEmpty to ensure damaged monsters respond to attacks
            // Player proximity aggro handled by Player.CheckMonsters() on movement (instant response)
            if (ShouldSkipIdleMonsterTick())
            {
                if (this is CombatPet skipIdlePet && CombatPet.IsAiDebugConsoleEnabled)
                    CombatPet.DebugAiConsole(skipIdlePet, "tick", "ShouldSkipIdleMonsterTick -> HandleFindTarget only");

                // Still check occasionally if we should wake up (proximity-based aggro)
                // HandleFindTarget() already checks NextFindTarget timer internally (every 5 seconds)
                HandleFindTarget();
                return;
            }

            // If the current attack target became a friendly-quest ally this tick (stamp was just gained),
            // drop combat before HandleFindTarget runs — otherwise it could immediately re-select the
            // same player as AttackTarget on this same tick.
            if (TryBreakOffAttackIfFriendlyQuestAlly())
                return;

            HandleFindTarget();

            CheckMissHome();

            if (AttackTarget == null && MonsterState != State.Return)
            {
                if (this is CombatPet homeCombatPet && ServerConfig.pet_combat_follow_owner_when_idle.Value)
                {
                    if (CombatPet.IsAiDebugConsoleEnabled)
                        CombatPet.DebugAiConsole(homeCombatPet, "idle_follow", "no target -> Pet.Tick+HandleFindTarget (homeCombatPet path)");
                    ((Pet)homeCombatPet).Tick(currentUnixTime);
                    HandleFindTarget();
                    if (AttackTarget == null || homeCombatPet.IsBeyondCombatHardLeashFromOwner())
                        return;
                }
            }

            if (AttackTarget == null && MonsterState != State.Return)
            {
                if (this is CombatPet noHomePet && CombatPet.IsAiDebugConsoleEnabled)
                    CombatPet.DebugAiConsole(noHomePet, "tick", "no target -> MoveToHome");
                MoveToHome();
                return;
            }

            var combatPet = this as CombatPet;

            if (MonsterState == State.Return)
            {
                if (combatPet != null && CombatPet.IsAiDebugConsoleEnabled)
                    CombatPet.DebugAiConsole(combatPet, "engaged", "State.Return -> Movement()");
                Movement();
                return;
            }

            var creatureTarget = AttackTarget as Creature;

            // Drop invalid target if it's a player with CloakStatus.Creature
            if (creatureTarget is Player playerTarget && playerTarget.CloakStatus == CloakStatus.Creature)
            {
                // Stop considering this player as a valid target
                AttackTarget = null;

                // Try to acquire a new target (or return home).
                FindNextTarget();

                return;
            }

            if (creatureTarget != null && creatureTarget.IsDead)
            {
                if (HasRetaliateTarget(creatureTarget))
                    RemoveRetaliateTarget(creatureTarget);
                AttackTarget = null;
                InvalidateTargetCaches();
                FindNextTarget();
                return;
            }

            // Custom mob-to-mob targeting can briefly lag visibility table updates after spawn/idle transitions.
            // If the current non-player foe is valid, pin it via retaliate so we don't bounce Awake<->Idle.
            if (creatureTarget != null && combatPet == null && !IsVisibleTarget(creatureTarget))
            {
                if (UsesExtendedFoeTargeting
                    && creatureTarget is not Player
                    && (PotentialFoe(creatureTarget) || AllowFactionCombat(creatureTarget)))
                    AddRetaliateTarget(creatureTarget);

                if (!IsVisibleTarget(creatureTarget))
                {
                    FindNextTarget();
                    return;
                }
            }

            AdvanceCombatPetFirstUpdateStance();

            // select a new weapon if missile launcher is out of ammo
            var weapon = GetEquippedWeapon();
            /*if (weapon != null && weapon.IsAmmoLauncher)
            {
                var ammo = GetEquippedAmmo();
                if (ammo == null)
                    SwitchToMeleeAttack();
            }*/

            if (weapon == null && CurrentAttack != null && CurrentAttack == CombatType.Missile)
            {
                EquipInventoryItems(true);
                DoAttackStance();
                CurrentAttack = null;
            }

            // decide current type of attack
            if (CurrentAttack == null)
            {
                CurrentAttack = GetNextAttackType();
                MaxRange = GetMaxRange();

                //if (CurrentAttack == AttackType.Magic)
                //MaxRange = MaxMeleeRange;   // FIXME: server position sync
            }

            if (PhysicsObj?.IsSticky == true)
                UpdatePosition(false);

            // get distance to target
            var targetDist = GetDistanceToTarget();
            //Console.WriteLine($"{Name} ({Guid}) - Dist: {targetDist}");

            // monster archetypes: a pending "can't see it" walk starts here, and a running walk ends here (Creature_Archetype)
            if (ZcArchetypeActive && ZcTickApproach(targetDist))
                return;

            string combatPetAction = null;

            if (CurrentAttack != CombatType.Missile)
            {
                // a melee monster that cannot come round to its target stops its run (monster_melee_turn_in_reach); the StartTurn
                // below then turns it in place before it runs again
                if (StopCirclingRun(targetDist))
                    circleHalts++;

                if (CurrentAttack == CombatType.Melee)
                    WatchForCircling(targetDist);

                if (targetDist > MaxRange || (!IsFacing(AttackTarget) && !IsSelfCast()))
                {
                    // turn / move towards
                    if (!IsTurning && !IsMoving)
                    {
                        combatPetAction = "StartTurn";
                        StartTurn();
                    }
                    else
                    {
                        combatPetAction = "Movement";
                        Movement();
                    }
                }
                else
                {
                    // a casting archetype stops its run-in where it stands: the sticky MoveTo survives ResetAttack, and
                    // that is how casters creep into melee range between casts (owner 2026-10-20)
                    if (ZcArchetypeActive && CurrentAttack == CombatType.Magic)
                        ZcStopForRangedAttack();

                    // perform attack
                    if (AttackReady())
                    {
                        combatPetAction = "Attack";
                        circleWatchStart = 0;
                        Attack();
                    }
                    else
                        combatPetAction = "AttackNotReady";
                }
            }
            else
            {
                if (IsTurning || IsMoving)
                {
                    combatPetAction = "MissileMovement";
                    Movement();
                    if (combatPet != null && CombatPet.IsAiDebugConsoleEnabled)
                        CombatPet.DebugAiConsole(combatPet, "engaged",
                            $"action={combatPetAction} targetDist={targetDist:F2} maxRng={MaxRange:F2} facing={IsFacing(AttackTarget)}");
                    return;
                }

                if (!IsFacing(AttackTarget))
                {
                    combatPetAction = "MissileStartTurn";
                    StartTurn();
                }
                else if (targetDist <= MaxRange && !ZcApproaching)
                {
                    // perform attack
                    if (AttackReady())
                    {
                        combatPetAction = "MissileAttack";
                        circleWatchStart = 0;   // a bow attack is not idle time: back to melee, the circling watch starts again
                        Attack();
                    }
                    else
                        combatPetAction = "MissileAttackNotReady";
                }
                else
                {
                    combatPetAction = "TrySwitchToMelee";
                    // monster switches to melee combat immediately,
                    // if target is beyond max range?

                    // should ranged mobs only get CurrentTargets within MaxRange?
                    //Console.WriteLine($"{Name}.MissileAttack({AttackTarget.Name}): targetDist={targetDist}, MaxRange={MaxRange}, switching to melee");
                    // a missile archetype walks into range instead of dropping its bow (Creature_Archetype)
                    // (also the walk of an approach already running: keep moving, do not shoot)
                    if (ZcHasMissile)
                    {
                        if (!ZcApproaching)
                            ZcStartApproach(sight: false);
                        StartTurn();
                    }
                    else
                        TrySwitchToMeleeAttack();
                }
            }

            if (combatPet != null && CombatPet.IsAiDebugConsoleEnabled && combatPetAction != null)
            {
                CombatPet.DebugAiConsole(combatPet, "engaged",
                    $"action={combatPetAction} targetDist={targetDist:F2} maxRng={MaxRange:F2} facing={IsFacing(AttackTarget)}");
            }

            // pets drawing aggro
            if (combatPet != null)
                combatPet.PetCheckMonsters();
        }
    }
}
