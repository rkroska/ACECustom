using System;
using System.Threading;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Physics.Animation;
using ACE.Server.Physics.Collision;

namespace ACE.Server.WorldObjects
{
    partial class Player
    {
        private TimeSpan defaultMoveToTimeout = TimeSpan.FromSeconds(15); // This is just a starting point number. It may be far off from retail.

        private int moveToChainCounter;
        private DateTime moveToChainStartTime;

        private int lastCompletedMove;

        public bool IsPlayerMovingTo => moveToChainCounter > lastCompletedMove;

        /// <summary>
        /// How many actions of this character are waiting out a short delay with their items already looked up, and are
        /// not shown by IsPlayerMovingTo, IsPlayerMovingTo2 or IsBusy: the turn in place before a use, and the motion
        /// before a drop to the ground. Raised when the delay is queued and lowered by the delayed action itself, which
        /// always runs while the character is in the world (a cancelled move does not skip it).
        /// </summary>
        private int delayedActionsPending;

        /// <summary>True while such a delayed action has not run yet.</summary>
        public bool HasDelayedActionPending => Volatile.Read(ref delayedActionsPending) > 0;

        private void DelayedActionQueued() => Interlocked.Increment(ref delayedActionsPending);

        private void DelayedActionRuns()
        {
            if (Interlocked.Decrement(ref delayedActionsPending) < 0)
                Interlocked.Exchange(ref delayedActionsPending, 0);
        }

        private int GetNextMoveToChainNumber()
        {
            return Interlocked.Increment(ref moveToChainCounter);
        }

        public void StopExistingMoveToChains()
        {
            Interlocked.Increment(ref moveToChainCounter);

            lastCompletedMove = moveToChainCounter;
        }

        public void CreateMoveToChain(WorldObject target, Action<bool> callback, float? useRadius = null, bool rotate = true)
        {
            // Account Vault: the open strongbox is with the player - nothing to walk to
            if (target is VaultPage strongbox && strongbox == OpenStrongbox)
            {
                // a walk to something else under way ends here, as any new move-to ends it
                if (FastTick)
                {
                    if (IsPlayerMovingTo2)
                        StopExistingMoveToChains2();
                    if (MoveToParams != null)
                        CheckMoveToParams();   // as CreateMoveToChain2: the old walk's own action is ended too
                }
                else
                    StopExistingMoveToChains();
                callback(true);
                return;
            }

            if (FastTick)
            {
                CreateMoveToChain2(target, callback, useRadius, rotate);
                return;
            }

            var thisMoveToChainNumber = GetNextMoveToChainNumber();

            if (target.Location == null)
            {
                StopExistingMoveToChains();
                log.Error($"{Name}.CreateMoveToChain({target.Name}): target.Location is null");

                callback(false);
                return;
            }

            // fix bug in magic combat mode after walking to target,
            // crouch animation steps out of range
            if (useRadius == null)
                useRadius = target.UseRadius ?? 0.6f;

            if (CombatMode == CombatMode.Magic)
                useRadius = Math.Max(0.0f, useRadius.Value - 0.2f);

            // already within use distance?
            var withinUseRadius = CurrentLandblock.WithinUseRadius(this, target.Guid, out var targetValid, useRadius);
            if (withinUseRadius)
            {
                if (rotate)
                {
                    // send TurnTo motion
                    var rotateTime = Rotate(target);
                    var actionChain = new ActionChain();
                    actionChain.AddDelaySeconds(rotateTime);
                    // the callback below runs even if the move is stopped during the turn (IsPlayerMovingTo is false
                    // from then on), so the turn is counted on its own until it has run
                    DelayedActionQueued();
                    actionChain.AddAction(this, ActionType.PlayerMove_SetLastMoveAndCallCallback, () =>
                    {
                        DelayedActionRuns();
                        // never back below a later move that finished during the turn (as MoveToChain)
                        if (thisMoveToChainNumber > lastCompletedMove)
                            lastCompletedMove = thisMoveToChainNumber;
                        callback(true);
                    });
                    actionChain.EnqueueChain();
                }
                else
                {
                    lastCompletedMove = thisMoveToChainNumber;
                    callback(true);
                }
                return;
            }

            if (target.WeenieType == WeenieType.Portal)
                MoveToPosition(target.Location);
            else
                MoveToObject(target, useRadius);

            moveToChainStartTime = DateTime.UtcNow;

            MoveToChain(target, thisMoveToChainNumber, callback, useRadius);
        }

        public void MoveToChain(WorldObject target, int thisMoveToChainNumber, Action<bool> callback, float? useRadius = null)
        {
            if (thisMoveToChainNumber != moveToChainCounter)
            {
                if (thisMoveToChainNumber > lastCompletedMove)
                    lastCompletedMove = thisMoveToChainNumber;

                callback(false);
                return;
            }

            // Break loop if CurrentLandblock == null (we portaled or logged out)
            if (CurrentLandblock == null)
            {
                StopExistingMoveToChains(); // This increments our moveToChainCounter and thus, should stop any additional actions in this chain
                callback(false);
                return;
            }

            // Have we timed out?
            if (moveToChainStartTime + defaultMoveToTimeout <= DateTime.UtcNow)
            {
                StopExistingMoveToChains(); // This increments our moveToChainCounter and thus, should stop any additional actions in this chain
                callback(false);
                return;
            }

            // Are we within use radius?
            var success = CurrentLandblock.WithinUseRadius(this, target.Guid, out var targetValid, useRadius);

            // If one of the items isn't on a landblock
            if (!targetValid)
            {
                StopExistingMoveToChains(); // This increments our moveToChainCounter and thus, should stop any additional actions in this chain
                callback(false);
                return;
            }

            if (!success)
            {
                // target not reached yet
                var actionChain = new ActionChain();
                actionChain.AddDelaySeconds(0.1f);
                actionChain.AddAction(this, ActionType.PlayerMove_MoveToChain, () => MoveToChain(target, thisMoveToChainNumber, callback, useRadius));
                actionChain.EnqueueChain();
            }
            else
            {
                if (thisMoveToChainNumber > lastCompletedMove)
                    lastCompletedMove = thisMoveToChainNumber;

                callback(true);
            }
        }

        public Position StartJump;

        public override void MoveTo(WorldObject target, float runRate = 0.0f)
        {
            if (runRate == 0.0f)
                runRate = GetRunRate();

            //Console.WriteLine($"{Name}.MoveTo({target.Name})");

            var motion = new Motion(this, target, MovementType.MoveToObject);
            motion.MoveToParameters.MovementParameters |= MovementParams.CanCharge | MovementParams.FailWalk | MovementParams.UseFinalHeading | MovementParams.Sticky | MovementParams.MoveAway;
            motion.MoveToParameters.WalkRunThreshold = 1.0f;
            motion.MoveToParameters.Speed = 1.5f;   // charge modifier
            motion.MoveToParameters.FailDistance = 15.0f;
            motion.RunRate = runRate;

            CurrentMotionState = motion;

            EnqueueBroadcastMotion(motion);

            var mvp = GetChargeParameters();
            PhysicsObj.MoveToObject(target.PhysicsObj, mvp);

            IsMoving = true;

            MoveTo_Tick();
        }

        private static readonly float MoveToRate = 0.1f;

        public void MoveTo_Tick()
        {
            //Console.WriteLine($"{Name}.MoveTo_Tick()");

            PhysicsObj.update_object();

            if (IsMoving)
                Enqueue_NextMoveTick();
        }

        public void Enqueue_NextMoveTick()
        {
            var actionChain = new ActionChain();
            actionChain.AddDelaySeconds(MoveToRate);
            actionChain.AddAction(this, ActionType.PlayerMove_MoveToTick, MoveTo_Tick);
            actionChain.EnqueueChain();
        }

        public override void OnMoveComplete(WeenieError status)
        {
            //Console.WriteLine($"{Name}.OnMoveComplete({status})");

            IsMoving = false;

            if (IsPlayerMovingTo2)
            {
                OnMoveComplete_MoveTo2(status);

                if (MagicState.IsCasting)
                    OnMoveComplete_Magic(status);

                return;
            }

            switch (status)
            {
                case WeenieError.None:

                    Attack(MeleeTarget, AttackSequence);
                    break;

                default:

                    SendWeenieError(status);
                    HandleActionCancelAttack();
                    break;
            }
        }

        private static MovementParameters GetChargeParameters()
        {
            var mvp = new MovementParameters();

            // set non-default params for player melee charge
            mvp.Flags &= ~MovementParamFlags.CanWalk;
            mvp.Flags |= MovementParamFlags.CanCharge | MovementParamFlags.FailWalk | MovementParamFlags.UseFinalHeading | MovementParamFlags.Sticky | MovementParamFlags.MoveAway;
            mvp.HoldKeyToApply = HoldKey.Run;
            mvp.FailDistance = 15.0f;
            mvp.Speed = 1.5f;

            return mvp;
        }

        public void HandleFallingDamage(EnvCollisionProfile collision)
        {
            // starting with phat logic

            // jumping skill sort of used as a damping factor here
            //var jumpVelocity = 0.0f;
            //PhysicsObj.WeenieObj.InqJumpVelocity(1.0f, out jumpVelocity);
            var jumpVelocity = 11.25434f;   // TODO: figure out how to scale this better

            //var currVelocity = FastTick ? PhysicsObj.Velocity : PhysicsObj.CachedVelocity;
            var currVelocity = PhysicsObj.Velocity;

            var overspeed = jumpVelocity + currVelocity.Z + 4.5f;     // a little leeway

            var ratio = -overspeed / jumpVelocity;

            /*Console.WriteLine($"Jump velocity: {jumpVelocity}");
            Console.WriteLine($"Velocity: {currVelocity}");
            Console.WriteLine($"Overspeed: {overspeed}");
            Console.WriteLine($"Ratio: {ratio}");*/

            if (ratio > 0.0f)
            {
                //var damage = ratio * 40.0f;
                var damage = ratio * 87.293810f;
                //Console.WriteLine($"Damage: {damage}");

                // bludgeon damage
                // impact damage
                //if (damage > 0.0f && (FastTick || StartJump == null || StartJump.PositionZ - PhysicsObj.Position.Frame.Origin.Z > 10.0f))
                if (damage > 0.0f)
                    TakeDamage_Falling(damage);
            }
        }

        public void TakeDamage_Falling(float amount)
        {
            if (IsDead || Invincible || ZcDamageImmune) return;   // ZcDamageImmune = Zone Control Cheat Death window

            // handle lifestone protection?
            if (UnderLifestoneProtection)
            {
                HandleLifestoneProtection();
                return;
            }

            // scale by bludgeon protection
            var resistance = GetResistanceMod(DamageType.Bludgeon, null, null);
            var damage = (uint)Math.Round(amount * resistance);

            // update health
            var damageTaken = (uint)-UpdateVitalDelta(Health, (int)-damage);
            DamageHistory.Add(this, DamageType.Bludgeon, damageTaken);

            var msg = Strings.GetFallMessage(damageTaken, Health.MaxValue);

            SendMessage(msg, ChatMessageType.Combat);

            if (Health.Current <= 0)
            {
                OnDeath(new DamageHistoryInfo(this), DamageType.Bludgeon, false);
                Die();
            }
            else
                EnqueueBroadcast(new GameMessageSound(Guid, Sound.Wound3, 1.0f));
        }
    }
}
