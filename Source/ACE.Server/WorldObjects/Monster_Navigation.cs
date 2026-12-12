using ACE.Common;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Managers;
using ACE.Server.Physics.Animation;
using ACE.Server.Physics.Common;
using System;
using System.Diagnostics;
using System.Numerics;

namespace ACE.Server.WorldObjects
{
    partial class Creature
    {
        /// <summary>
        /// Return to home if target distance exceeds this range
        /// </summary>
        public static readonly float MaxChaseRange = 96.0f;
        public static readonly float MaxChaseRangeSq = MaxChaseRange * MaxChaseRange;

        /// <summary>
        /// Cache for physics calculations to reduce expensive operations
        /// </summary>
        private float _cachedDistanceToTarget = -1.0f;
        private double _lastDistanceCacheTime = 0.0;
        private const double DISTANCE_CACHE_DURATION = 0.25; // Cache for 0.25 seconds

        // Network Throttling
        private Vector3 _lastNetworkUpdatePos;
        private double _lastNetworkUpdateTime;
        private const double NetworkUpdateInterval = 0.1; // 10Hz limit
        private const float NetworkUpdateMinDistanceSq = 0.05f * 0.05f; // Threshold squared
        private const double NetworkUpdateForceInterval = 0.5; // Heartbeat

        /// <summary>
        /// Invalidate distance cache when target changes
        /// </summary>
        public void InvalidateDistanceCache()
        {
            _cachedDistanceToTarget = -1.0f;
            _lastDistanceCacheTime = 0.0;
        }

        /// <summary>
        /// Cached distance calculation to reduce expensive physics operations
        /// </summary>
        public float GetCachedDistanceToTarget()
        {
            var currentTime = Timers.RunningTime;
            
            // Check if cache is still valid
            if (currentTime - _lastDistanceCacheTime < DISTANCE_CACHE_DURATION && _cachedDistanceToTarget >= 0)
            {
                return _cachedDistanceToTarget;
            }
            
            // Cache expired or invalid, calculate new distance
            var myPhysics = PhysicsObj;
            var target = AttackTarget;
            if (target == null)
            {
                _cachedDistanceToTarget = float.MaxValue;
            }
            else
            {
                var targetPhysics = target.PhysicsObj;
                if (myPhysics == null || targetPhysics == null)
                {
                    _cachedDistanceToTarget = float.MaxValue;
                }
                else
                {
                    _cachedDistanceToTarget = (float)myPhysics.get_distance_to_object(targetPhysics, true);
                }
            }
            
            _lastDistanceCacheTime = currentTime;
            return _cachedDistanceToTarget;
        }

        /// <summary>
        /// Determines if a monster is within melee range of target
        /// </summary>
        //public static readonly float MaxMeleeRange = 1.5f;
        public static readonly float MaxMeleeRange = 0.75f;
        //public static readonly float MaxMeleeRange = 1.5f + 0.6f + 0.1f;    // max melee range + distance from + buffer

        /// <summary>
        /// The maximum range for a monster missile attack
        /// </summary>
        //public static readonly float MaxMissileRange = 80.0f;
        //public static readonly float MaxMissileRange = 40.0f;   // for testing

        /// <summary>
        /// The distance per second from running animation
        /// </summary>
        public float MoveSpeed;

        /// <summary>
        /// The run skill via MovementSystem GetRunRate()
        /// </summary>
        public float RunRate;

        /// <summary>
        /// Flag indicates monster is turning towards target
        /// </summary>
        public bool IsTurning = false;

        /// <summary>
        /// Flag indicates monster is moving towards target
        /// </summary>
        public bool IsMoving = false;

        /// <summary>
        /// The last time a movement tick was processed
        /// </summary>
        public double LastMoveTime;

        public bool DebugMove;

        public double NextMoveTime;
        public double NextCancelTime;

        /// <summary>
        /// Starts the process of monster turning towards target
        /// </summary>
        public void StartTurn()
        {
            //if (Timers.RunningTime < NextMoveTime)
            //return;
            if (!MoveReady())
                return;

            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}) - StartTurn, ranged={IsRanged}");

            if (MoveSpeed == 0.0f)
                GetMovementSpeed();

            //Console.WriteLine($"[{Timers.RunningTime}] - {Name} ({Guid}) - starting turn");

            IsTurning = true;

            // send network actions
            var targetDist = GetCachedDistanceToTarget();
            // an approaching archetype (Creature_Archetype) runs in like a melee monster instead of only turning
            var turnTo = TurnsInPlace(targetDist);
            if (turnTo)
                TurnTo(AttackTarget);
            else
                MoveTo(AttackTarget, RunRate);
            if (!turnTo)
                runClosest = float.MaxValue;    // a new run: StopCirclingRun measures its closest approach afresh
            if (!turnTo && circleWatchStart > 0)
                circleRunOrders++;      // circling watch: run orders given while close to the target

            // need turning listener?
            IsTurning = false;
            IsMoving = true;
            LastMoveTime = Timers.RunningTime;
            NextCancelTime = LastMoveTime + ThreadSafeRandom.Next(2, 4);
            moveBit = false;

            var mvp = GetMovementParameters(targetDist);
            if (turnTo)
                PhysicsObj.TurnToObject(AttackTarget.PhysicsObj, mvp);
            else
                PhysicsObj.MoveToObject(AttackTarget.PhysicsObj, mvp);
            // monster archetypes: a ranged attack stops this run-in where it stands. Set AFTER the physics call: a move or
            // turn still running is cancelled inside it, and that OnMoveComplete clears the flag
            ZcRunIn = !turnTo;

            // prevent initial snap
            PhysicsObj.UpdateTime = PhysicsTimer.CurrentTime;
        }


        /// <summary>
        /// Called when the MoveTo process has completed
        /// </summary>
        public override void OnMoveComplete(WeenieError status)
        {
            if (DebugMove)
                Console.WriteLine($"{Name} ({Guid}) - OnMoveComplete({status})");

            ZcRunIn = false;        // whatever ended, it is no longer running in
            if (status != WeenieError.None) {
                IsMoving = false;
                return;
            }

            if (AiImmobile && CurrentAttack == CombatType.Melee)
            {
                var targetDist = GetCachedDistanceToTarget();
                if (targetDist > MaxRange)
                    ResetAttack();
            }

            if (MonsterState == State.Return) Sleep();
            PhysicsObj.CachedVelocity = Vector3.Zero;
            IsMoving = false;
        }


        /// <summary>
        /// Estimates the time it will take the monster to turn towards target
        /// </summary>
        public float EstimateTurnTo()
        {
            return GetRotateDelay(AttackTarget);
        }

        /// <summary>
        /// Returns TRUE if monster is within target melee range
        /// </summary>
        public bool IsMeleeRange()
        {
            return GetCachedDistanceToTarget() <= MaxMeleeRange;
        }

        /// <summary>
        /// Returns TRUE if monster in range for current attack type
        /// </summary>
        public bool IsAttackRange()
        {
            return GetCachedDistanceToTarget() <= MaxRange;
        }

        /// <summary>
        /// Gets the distance to target, with radius excluded
        /// </summary>
        public float GetDistanceToTarget()
        {
            if (AttackTarget == null)
                return float.MaxValue;

            var myPhysics = PhysicsObj;
            var targetPhysics = AttackTarget.PhysicsObj;
            if (myPhysics == null || targetPhysics == null)
                return float.MaxValue;

            //var matchIndoors = Location.Indoors == AttackTarget.Location.Indoors;
            //var targetPos = matchIndoors ? AttackTarget.Location.ToGlobal() : AttackTarget.Location.Pos;
            //var sourcePos = matchIndoors ? Location.ToGlobal() : Location.Pos;

            //var dist = (targetPos - sourcePos).Length();
            //var radialDist = dist - (AttackTarget.PhysicsObj.GetRadius() + PhysicsObj.GetRadius());

            // always use spheres?
            var cylDist = (float)Physics.Common.Position.CylinderDistance(myPhysics.GetRadius(), myPhysics.GetHeight(), myPhysics.Position,
                targetPhysics.GetRadius(), targetPhysics.GetHeight(), targetPhysics.Position);

            if (DebugMove)
                Console.WriteLine($"{Name}.DistanceToTarget: {cylDist}");

            //return radialDist;
            return cylDist;
        }


        /// <summary>
        /// Primary movement handler, determines if target in range
        /// </summary>
        public void Movement()
        {
            if (IsDead || PhysicsObj == null || Teleporting)
                return;

            //if (!IsRanged)
                UpdatePosition();

            if (MonsterState == State.Awake && GetDistanceToTarget() >= MaxChaseRange)
            {
                CancelMoveTo();
                FindNextTarget();
                return;
            }

            CheckForStuck();
            CheckDistressCalls();
        }

        /// <summary>
        /// Basic stuck detection system
        /// </summary>
        public void CheckForStuck()
        {
            if (!IsMoving || AiImmobile) return;

            MoveToManager manager = PhysicsObj?.MovementManager?.MoveToManager;
            if (manager == null) return;

            // If the manager is active and we haven't had motion in long enough, we are stuck.
            if (!manager.IsStuck(/*stuckThresholdSeconds=*/ 5.0f)) return;

            CancelMoveTo();
            switch (MonsterState)
            {
                // Stuck active monsters try to find a new target
                // This can trigger in cases like where a monster can't reach its target.
                case State.Awake:
                    FindNextTarget();
                    break;

                // Stuck monsters trying to return home teleport there.
                // This can trigger in cases like where a monster is stuck on a wall running home.
                case State.Return:
                    if (Home != null) DoTeleport(Home);
                    break;

                // Stuck Idle monsters should just stop moving. Likely a race condition.
                case State.Idle:
                    break;

                // Unexpected case, log error.
                default:
                    log.Error($"Monster stuck - unhandled state {Enum.GetName(MonsterState)}");
                    break;
            }

            manager.ResetStuck();
        }

        /// <summary>
        /// Make returning monsters respond to distress calls
        /// </summary>
        public void CheckDistressCalls()
        {
            if (MonsterState == State.Return)
            {
                var objMaint = PhysicsObj?.ObjMaint;
                if (objMaint == null)
                    return;

                // Check for nearby monsters in distress
                var nearbyCreatures = objMaint.GetVisibleTargetsValuesOfTypeCreature();
                
                foreach (var creature in nearbyCreatures)
                {
                    if (creature == null || creature.IsDead || creature == this)
                        continue;

                    // If a nearby monster is in combat, consider responding to distress
                    if (creature.MonsterState == State.Awake && creature.AttackTarget != null)
                    {
                        // Check if the distressed monster is of the same type or faction
                        if (CreatureType != null && CreatureType == creature.CreatureType ||
                            FriendType != null && FriendType == creature.CreatureType ||
                            SameFaction(creature))
                        {
                            var creaturePhysics = creature.PhysicsObj;
                            if (PhysicsObj == null || creaturePhysics == null)
                                continue;

                            var distSq = PhysicsObj.get_distance_sq_to_object(creaturePhysics, true);
                            if (distSq <= AuralAwarenessRangeSq)
                            {
                                // Respond to distress call
                                AttackTarget = creature.AttackTarget;
                                MonsterState = State.Awake;
                                WakeUp(false); // Don't alert others to avoid chain reaction
                                return;
                            }
                        }
                    }
                }
            }
        }

        public void UpdatePosition(bool netsend = true)
        {
            if (IsDead || PhysicsObj == null)
                return;

            stopwatch.Restart();
            PhysicsObj.update_object();
            ServerPerformanceMonitor.AddToCumulativeEvent(ServerPerformanceMonitor.CumulativeEventHistoryType.Monster_Navigation_UpdatePosition_PUO, stopwatch.Elapsed.TotalSeconds);
            UpdatePosition_SyncLocation();

            if (netsend)
            {
                var currentTime = Timers.RunningTime;
                var timeDelta = currentTime - _lastNetworkUpdateTime;

                // Throttling Logic
                if (timeDelta >= NetworkUpdateInterval)
                {
                    bool shouldSend = false;

                    // Force update if it's been a while (keepalive/sync)
                    if (timeDelta >= NetworkUpdateForceInterval)
                    {
                        shouldSend = true;
                    }
                    else
                    {
                        // Check distance moved since last send
                        if (PhysicsObj != null)
                        {
                            var currentPos = PhysicsObj.Position.Frame.Origin;
                            if (Vector3.DistanceSquared(currentPos, _lastNetworkUpdatePos) > NetworkUpdateMinDistanceSq)
                            {
                                shouldSend = true;
                            }
                        }
                    }

                    if (shouldSend)
                    {
                        SendUpdatePosition();
                        _lastNetworkUpdateTime = currentTime;
                        if (PhysicsObj != null)
                            _lastNetworkUpdatePos = PhysicsObj.Position.Frame.Origin;
                    }
                }
            }

            if (DebugMove)
                //Console.WriteLine($"{Name} ({Guid}) - UpdatePosition (velocity: {PhysicsObj.CachedVelocity.Length()})");
                Console.WriteLine($"{Name} ({Guid}) - UpdatePosition: {Location}");

            if (PhysicsObj?.MovementManager?.MoveToManager != null)
            {
                if (MonsterState == State.Awake && IsMoving && PhysicsObj.MovementManager.MoveToManager.PendingActions.Count == 0)
                    IsMoving = false;
            }

            if (stopwatch.Elapsed.TotalSeconds > 1)
            {
                log.Error($"Timing: UpdatePosition longer than 1 second {Name}, {Guid}, {this.CurrentLandblock?.Id}, {this.CurrentLandblock.VariationId}");
                log.Error(new StackTrace());
            }
        }

        /// <summary>
        /// Synchronizes the WorldObject Location with the Physics Location
        /// </summary>
        public void UpdatePosition_SyncLocation()
        {
            if (PhysicsObj == null)
                return;

            // was the position successfully moved to?
            // use the physics position as the source-of-truth?
            var newPos = PhysicsObj.Position;

            if (Location.LandblockId.Raw != newPos.ObjCellID)
            {
                var prevBlock = Location.LandblockId.Raw >> 16;
                var newBlock = newPos.ObjCellID >> 16;

                Location.LandblockId = new LandblockId(newPos.ObjCellID);

                if (prevBlock != newBlock)
                {
                    LandblockManager.RelocateObjectForPhysics(this, true);
                }
            }

            // skip ObjCellID check when updating from physics
            // TODO: update to newer version of ACE.Entity.Position
            Location.PositionX = newPos.Frame.Origin.X;
            Location.PositionY = newPos.Frame.Origin.Y;
            Location.PositionZ = newPos.Frame.Origin.Z;

            Location.Rotation = newPos.Frame.Orientation;
        }

        public void GetMovementSpeed()
        {
            var moveSpeed = MotionTable.GetRunSpeed(MotionTableId);
            if (moveSpeed == 0) moveSpeed = 2.5f;
            var scale = ObjScale ?? 1.0f;

            RunRate = GetRunRate();

            // Calculate raw speed (with scale logic)
            MoveSpeed = moveSpeed * RunRate;

            // Cap: never faster than 800 run at 1.0 scale
            var maxMoveSpeed = moveSpeed * (18.0f / 4.0f); // 4.5 is the capped RunRate
            if (MoveSpeed > maxMoveSpeed)
                MoveSpeed = maxMoveSpeed;
        }

        /// <summary>
        /// Returns the RunRate that is sent to the client as myRunRate
        /// </summary>
        public float GetRunRate()
        {
            var burden = 0.0f;

            // assuming burden only applies to players...
            if (this is Player player)
            {
                var strength = Strength.Current;

                var capacity = EncumbranceSystem.EncumbranceCapacity((int)strength, player.AugmentationIncreasedCarryingCapacity);
                burden = EncumbranceSystem.GetBurden(capacity, EncumbranceVal ?? 0);

                // TODO: find this exact formula in client
                // technically this would be based on when the player releases / presses the movement key after stamina > 0
                if (player.IsExhausted)
                    burden = 3.0f;
            }

            var runSkill = GetCreatureSkill(Skill.Run).Current;
            var runRate = MovementSystem.GetRunRate(burden, (int)runSkill, 1.0f);

            return (float)runRate;
        }



        /// <summary>
        /// Returns TRUE if monster is facing towards the target
        /// </summary>
        public bool IsFacing(WorldObject target)
        {
            if (target?.Location == null) return false;

            var angle = GetAngle(target);
            var dist = target == AttackTarget
                ? Math.Max(0, GetCachedDistanceToTarget())
                : (PhysicsObj != null && target?.PhysicsObj != null
                    ? (float)PhysicsObj.get_distance_to_object(target.PhysicsObj, true)
                    : float.MaxValue);

            // rotation accuracy?
            var threshold = 5.0f;

            var minDist = 10.0f;

            if (dist < minDist)
                threshold += (minDist - dist) * 1.5f;

            if (DebugMove)
                Console.WriteLine($"{Name}.IsFacing({target.Name}): Angle={angle}, Dist={dist}, Threshold={threshold}, {angle < threshold}");

            return angle < threshold;
        }

        // -- melee run-in that cannot come round (monster_melee_turn_in_reach, 2026-12-09) ------------------------------
        //
        // While a monster runs at its target, MoveToManager steers with TurnLeft / TurnRight on top of the run, so it moves in
        // an arc whose size grows with its run speed. A fast monster that overshoots a nearby target can circle it: the arc is
        // too wide to come back round, the run only ends on arrival, and the stuck check counts progress from where the run
        // started, so a monster that ran in from far away does not count as stuck for a long time. A run started from a
        // standstill turns in place first and then runs straight (MoveToManager.MoveToObject_Internal), so stopping the run
        // is enough: the next StartTurn turns the monster in place (TurnsInPlace when in reach) or starts a fresh run.

        /// <summary>Within this distance of its target a running melee monster is watched for circling. Circles seen in
        /// testing were 25 m across (12.5 m radius) and touched the target once a lap, so this covers the far side too.</summary>
        private const float CirclingRange = 30.0f;

        /// <summary>Degrees off its target a running monster may point before it counts as coming round.</summary>
        private const float CirclingAngle = 45.0f;

        /// <summary>Seconds a running monster may point more than CirclingAngle off its target while close before its run is
        /// stopped. A monster chasing a fleeing target keeps pointing at it, so a normal chase never reaches this.</summary>
        private const double CirclingSeconds = 2.0;

        /// <summary>When the running monster first pointed more than CirclingAngle off its close target (0 = it is not).</summary>
        private double circlingSince;

        /// <summary>A run that has brought the monster within this distance of its target has reached it ...</summary>
        private const float OvershootNear = 4.0f;

        /// <summary>... so if the same run then takes it this much further away again, it overshot and is going round.</summary>
        private const float OvershootGap = 5.0f;

        /// <summary>Closest the monster has been to its target during the current run (MaxValue = no run, or not yet measured).</summary>
        private float runClosest = float.MaxValue;

        /// <summary>
        /// Stops a melee run-in that cannot come round to its target. True when it stopped one this tick:
        ///   - within weapon reach but not facing the target: at once (it only needs to turn to swing);
        ///   - overshot: the run brought it within OvershootNear of the target and has since taken it OvershootGap further
        ///     away (a run toward a target only moves away from it when it has gone past and is coming round);
        ///   - within CirclingRange and pointing more than CirclingAngle off the target for CirclingSeconds: a fresh run
        ///     from a standstill turns to face the target first, then runs straight at it.
        /// Off with monster_melee_turn_in_reach FALSE. Called from Monster_Tick before the move / attack decision.
        /// </summary>
        private bool StopCirclingRun(float targetDist)
        {
            if (!ZcRunIn || !IsMoving || CurrentAttack != CombatType.Melee || AttackTarget == null
                || !ServerConfig.monster_melee_turn_in_reach.Value)
            {
                circlingSince = 0;
                runClosest = float.MaxValue;
                return false;
            }

            if (MeleeInReach(targetDist) && !IsFacing(AttackTarget))
            {
                HaltCirclingRun();
                return true;
            }

            if (targetDist < runClosest)
                runClosest = targetDist;
            if (runClosest <= OvershootNear && targetDist >= runClosest + OvershootGap)
            {
                HaltCirclingRun();
                return true;
            }

            if (targetDist > CirclingRange || GetAngle(AttackTarget) <= CirclingAngle)
            {
                circlingSince = 0;
                return false;
            }

            var now = Timers.RunningTime;
            if (circlingSince == 0)
            {
                circlingSince = now;
                return false;
            }
            if (now - circlingSince < CirclingSeconds)
                return false;

            HaltCirclingRun();
            return true;
        }

        /// <summary>Stops the run where the monster stands (clients are told) and drops the cached distance, so the StartTurn
        /// that follows decides between turning in place and a fresh run on the current distance.</summary>
        private void HaltCirclingRun()
        {
            circlingSince = 0;
            runClosest = float.MaxValue;
            ZcHaltMove(broadcast: true);
            InvalidateDistanceCache();
        }

        // -- circling watch (monster_circling_log, 2026-12-09) ---------------------------------------------------------

        /// <summary>Within this distance of its target a melee monster is expected to be attacking (wide enough for a
        /// 25 m circle that touches the target once a lap).</summary>
        private const float CircleWatchRange = 25.0f;

        /// <summary>Seconds within CircleWatchRange without an attack before the monster is logged.</summary>
        private const double CircleWatchSeconds = 10.0;

        /// <summary>When the monster came within CircleWatchRange without attacking since (0 = not watching).</summary>
        private double circleWatchStart;
        private double circleNextLog;

        /// <summary>The target the watch is timing, and when the watch last ran: a new target, or a gap (the fight ended, or
        /// the monster spent the time on missile or magic attacks), starts the watch again. circleNextLog is kept.</summary>
        private uint circleWatchTarget;
        private double circleWatchSeen;

        /// <summary>A gap between two watch calls longer than this starts the watch again (monster ticks are 0.3 s apart).</summary>
        private const double CircleWatchGapSeconds = 3.0;
        private int circleRunOrders, circleHalts;

        /// <summary>
        /// Logs a melee monster that stays within CircleWatchRange of its target for CircleWatchSeconds without attacking
        /// (monster_circling_log): one line, at most once a minute per monster, with the movement state needed to tell
        /// circling, a stuck decision and a client / server position mismatch apart. An attack (melee or missile), the
        /// target moving off, a new target or a gap in the watch (the fight ended) starts the watch again. Logging only: it
        /// changes nothing about the monster. Called from Monster_Tick.
        /// </summary>
        private void WatchForCircling(float targetDist)
        {
            if (!ServerConfig.monster_circling_log.Value || targetDist > CircleWatchRange)
            {
                circleWatchStart = 0;
                return;
            }

            var now = Timers.RunningTime;
            var target = AttackTarget?.Guid.Full ?? 0;
            if (target != circleWatchTarget || now - circleWatchSeen > CircleWatchGapSeconds)
                circleWatchStart = 0;
            circleWatchTarget = target;
            circleWatchSeen = now;

            if (circleWatchStart == 0)
            {
                circleWatchStart = now;
                circleRunOrders = 0;
                circleHalts = 0;
                return;
            }

            if (now - circleWatchStart < CircleWatchSeconds || now < circleNextLog)
                return;

            circleNextLog = now + 60.0;
            log.Warn($"[MonsterCircling] {Name} (wcid {WeenieClassId}, 0x{Guid.Full:X8}) within {CircleWatchRange:F0}m of {AttackTarget?.Name} for {now - circleWatchStart:F0}s without attacking:"
                + $" dist {targetDist:F1}m, reach {MaxRange:F1}m, facing {IsFacing(AttackTarget)}, moving {IsMoving}, turning {IsTurning}, runIn {ZcRunIn},"
                + $" run orders {circleRunOrders}, halts {circleHalts}, next attack in {Math.Max(0, NextAttackTime - now):F1}s,"
                + $" runRate {RunRate:F2}, moveSpeed {MoveSpeed:F1}, archetype {ZcArchetype}, approach {ZcApproaching},"
                + $" turnInReach {ServerConfig.monster_melee_turn_in_reach.Value}, at {Location}");
        }

        /// <summary>
        /// True when the monster should turn in place toward its target rather than run at it: immobile monsters, ranged and
        /// in-range casters (unless an archetype approach is walking them in), and a melee monster already within weapon
        /// reach (<see cref="MeleeInReach"/>). StartTurn and GetMovementParameters both use this, so the order sent and its
        /// movement parameters always agree.
        /// </summary>
        private bool TurnsInPlace(float targetDist)
            => AiImmobile
                || (!ZcApproaching && (IsRanged || (CurrentAttack == CombatType.Magic && targetDist <= GetSpellMaxRange())))
                || MeleeInReach(targetDist);

        /// <summary>
        /// A melee monster within weapon reach of its target (monster_melee_turn_in_reach). It only needs to face the target
        /// to swing, so it turns in place: a run toward a target it is already next to overshoots at a high run speed, and a
        /// run only ends on arrival, so it can circle the target without ever swinging.
        /// </summary>
        public bool MeleeInReach(float targetDist)
            => CurrentAttack == CombatType.Melee && targetDist <= MaxRange && ServerConfig.monster_melee_turn_in_reach.Value;

        public MovementParameters GetMovementParameters(float? targetDistance = null)
        {
            var mvp = new MovementParameters();

            // set non-default params for monster movement
            mvp.Flags &= ~MovementParamFlags.CanWalk;

            var distance = targetDistance ?? GetCachedDistanceToTarget();
            var turnTo = TurnsInPlace(distance);

            if (!turnTo)
                mvp.Flags |= MovementParamFlags.FailWalk | MovementParamFlags.UseFinalHeading | MovementParamFlags.Sticky | MovementParamFlags.MoveAway;

            return mvp;
        }

        /// <summary>
        /// The maximum distance a monster can travel outside of its home position
        /// </summary>
        public double? HomeRadius
        {
            get => GetProperty(PropertyFloat.HomeRadius);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.HomeRadius); else SetProperty(PropertyFloat.HomeRadius, value.Value); }
        }

        private static readonly float DefaultHomeRadius = 192.0f;
        //public static float DefaultHomeRadiusSq = DefaultHomeRadius * DefaultHomeRadius;

        private float? homeRadiusSq;

        public float HomeRadiusSq
        {
            get
            {
                if (homeRadiusSq == null)
                {
                    var homeRadius = HomeRadius ?? DefaultHomeRadius;
                    homeRadiusSq = (float)(homeRadius * homeRadius);
                }
                return homeRadiusSq.Value;
            }
        }

        public void CheckMissHome()
        {
            // Idle combat pets use Pet.Tick / alternate follow; skip "miss home" only when not engaged (matches Monster_Tick idle-follow gate).
            if (this is CombatPet && ServerConfig.pet_combat_follow_owner_when_idle.Value
                && AttackTarget == null && MonsterState != State.Return)
                return;
            if (Home == null) return;
            if (MonsterState == State.Return) return;
            var homeDistSq = Vector3.DistanceSquared(Home.ToGlobal(), Location.ToGlobal());
            if (homeDistSq > HomeRadiusSq) MoveToHome();
        }

        /// <summary>
        /// Initiates the Return Home behavior for a monster.
        /// Turns on State.Return, clears target, and moves towards Home position.
        /// </summary>
        public void MoveToHome()
        {
            if (DebugMove) Console.WriteLine($"{Name}.MoveToHome()");

            if (Home == null) return;

            ZcResetMovement();      // monster archetypes: the walk home is a plain move, never an approach

            // owner 2026-10-17: "the second the mob turns back to go home, the dot is removed" (Creature_Pandemic.cs)
            ZcClearVoidDotsGoingHome();

            if (Location.Equals(Home))
            {
                Sleep();
                return;
            }

            var prevAttackTarget = AttackTarget;
            MonsterState = State.Return;
            AttackTarget = null;
            NextCancelTime = Timers.RunningTime + 5.0f;
            MoveTo(Home, RunRate, false, 1.0f);
            var homePos = new Physics.Common.Position(Home);
            var mvp = GetMovementParameters();
            mvp.DistanceToObject = 0.6f;
            mvp.DesiredHeading = homePos.Frame.get_heading();
            PhysicsObj.MoveToPosition(homePos, mvp);
            IsMoving = true;

            EmoteManager.OnHomeSick(prevAttackTarget);
        }

        /// <summary>
        /// Cancels current movement.
        /// If returning home, forces a teleport to home.
        /// Otherwise slows/stops the creature and resets attack/target state.
        /// </summary>
        public void CancelMoveTo()
        {
            if (IsDead || PhysicsObj == null)
            {
                IsMoving = false;
                NextMoveTime = Timers.RunningTime + 1.0f;
                return;
            }
            
            PhysicsObj?.MovementManager?.MoveToManager?.CancelMoveTo(WeenieError.ActionCancelled);

            if (MonsterState == State.Return)
            {
                if (Home != null) DoTeleport(Home);
                return;
            }

            EnqueueBroadcastMotion(new Motion(CurrentMotionState.Stance, MotionCommand.Ready));

            IsMoving = false;
            NextMoveTime = Timers.RunningTime + 1.0f;

            ResetAttack();
        }

        /// <summary>
        /// Executes the full Monster teleport sequence (Leash/Recall).
        /// Plays fade-out effects, waits, teleports, then plays fade-in effects and sleeps.
        /// </summary>
        public void DoTeleport(ACE.Entity.Position destination)
        {
            if (IsDead || PhysicsObj == null || Teleporting) return;

            // Even though Teleport() also sets this to true, we set
            // it early to block effects during our animation.
            Teleporting = true;

            // Fade out, then enqueue the other things.
            PlayParticleEffect(PlayScript.Destroy, Guid);
            PlayParticleEffect(PlayScript.DispelLife, Guid);

            // Create an ActionChain to enqueue the rest of the steps.
            // 1. Wait for creature to become invisible from PlayScript.Destroy.
            // 2. Teleport the creature to its destination.
            // 3. Wait for the creature and its physics object to move.
            // 4. Spawn (PlayScript.Create) and reset. 
            new ActionChain()
                .AddDelaySeconds(3.0f)
                .AddAction(this, ActionType.CreatureLocation_TeleportToPosition, () => 
                {
                    if (IsDead || PhysicsObj == null) return;
                    Teleport(destination); 
                })
                .AddDelaySeconds(1.5f)
                .AddAction(this, ActionType.CreatureLocation_TeleportDone, () =>
                {
                    OnTeleportComplete();
                    if (!IsDead && PhysicsObj != null)
                    {
                        PlayParticleEffect(PlayScript.Create, Guid);
                        EnqueueBroadcastMotion(new Motion(MotionStance.NonCombat, MotionCommand.Ready));
                        ResetAttack();
                        Sleep();
                    }
                })
                .EnqueueChain();
        }
    }
}
