using System;
using System.Collections.Generic;
using System.Numerics;

using ACE.Common;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Managers;
using ACE.Server.Network.Enum;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Network.Sequence;
using ACE.Server.Network.Structure;
using ACE.Server.Physics;
using ACE.Server.Physics.Animation;
using ACE.Server.Physics.Common;
using ACE.Database;

namespace ACE.Server.WorldObjects
{
    partial class Player
    {
        private readonly ActionQueue actionQueue = new ActionQueue();

        private int initialAge;
        private DateTime initialAgeTime;

        private const double ageUpdateInterval = 7;
        private double nextAgeUpdateTime;

        private double houseRentWarnTimestamp;
        private const double houseRentWarnInterval = 3600;

        /// <summary>Zone Control: unix time this player is next due for a zone-effect tick (see ZoneEffectManager).</summary>
        public double ZoneEffectNextTick;

        /// <summary>Kill luminance warning (LumBankRule.Tick): when to look next, when this player last stood in a zone that pays
        /// them none (0 = not since login), and the tier that zone starts at (LumBankRule.BlockTier).</summary>
        public double LumWarnNextTick, LumWarnLastSeen;
        public int LumWarnTier;

        public void Player_Tick(double currentUnixTime)
        {
            if (CharacterSaveFailed)
            {
                // Boot the player as their Character object is not saving properly
                if (!IsLoggingOut)
                {
                    log.Error($"{Session.Player.Name} | 0x{Guid} | Account: {Account.AccountName} - disconnected for CharacterSaveFailed");
                    //Session.SendCharacterError(CharacterError.AccountLogin); // forces client to error screen
                    Session.Terminate(SessionTerminationReason.CharacterSaveFailed, new GameMessageCharacterError(CharacterError.AccountLogin));
                    //Session.LogOffPlayer(true);
                    CharacterSaveFailed = false;
                }
                return;
            }

            if (BiotaSaveFailed)
            {
                // Boot the player as their Biota object is not saving properly
                if (!IsLoggingOut)
                {
                    log.Error($"{Session.Player.Name} | 0x{Guid} | Account: {Account.AccountName} - disconnected for BiotaSaveFailed");
                    //Session.SendCharacterError(CharacterError.AccountLogin); // forces client to error screen
                    Session.Terminate(SessionTerminationReason.BiotaSaveFailed, new GameMessageCharacterError(CharacterError.AccountLogin));
                    //Session.LogOffPlayer(true);
                    BiotaSaveFailed = false;
                }
                return;
            }

            UCMChecker.Tick();
            TickJail();
            NearbyHealthTick();

            // Zone Control: per-zone player effects (DoT, etc.), self-timed so ticks can be as fast as 1s
            // regardless of the 5s heartbeat.
            ACE.Server.Managers.ZoneControl.ZoneEffectManager.Tick(this, currentUnixTime);

            // Kill luminance off in this zone: tell a player it stops once, when they enter (self-timed, 2 s)
            ACE.Server.Managers.ZoneControl.LumBankRule.Tick(this, currentUnixTime);

            // Auto fellowship (2026-11-05): join / leave the zone fellowship of the Zone Share area we stand in (self-timed, 2 s)
            ZoneFellowshipManager.Tick(this, currentUnixTime);

            var recoverySecs = ServerConfig.PortalStuckRecoverySecondsEffective;
            if (Teleporting && PortalSpaceEnteredUtc.HasValue && recoverySecs > 0)
            {
                var elapsed = (DateTime.UtcNow - PortalSpaceEnteredUtc.Value).TotalSeconds;
                if (elapsed >= recoverySecs && !portalStuckRecoveryAttempted)
                {
                    portalStuckRecoveryAttempted = true;
                    ForceEndPortalSpaceStuck($"no LoginComplete within {recoverySecs}s (portal_stuck_recovery_seconds, effective)");
                }
            }

            actionQueue.RunActions();

            if (nextAgeUpdateTime <= currentUnixTime)
            {
                nextAgeUpdateTime = currentUnixTime + ageUpdateInterval;

                if (initialAgeTime == DateTime.MinValue)
                {
                    initialAge = Age ?? 1;
                    initialAgeTime = DateTime.UtcNow;
                }

                Age = initialAge + (int)(DateTime.UtcNow - initialAgeTime).TotalSeconds;

                // In retail, this is sent every 7 seconds. If you adjust ageUpdateInterval from 7, you'll need to re-add logic to send this every 7s (if you want to match retail)
                Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.Age, Age ?? 1));
            }

            if (FellowVitalUpdate && Fellowship != null)
            {
                if (Fellowship.OnVitalUpdate(this))   // held back by an area fellowship's once-a-second limit: stays pending
                    FellowVitalUpdate = false;
            }

            if (House != null && ServerConfig.house_rent_enabled.Value)
            {
                if (houseRentWarnTimestamp > 0 && currentUnixTime > houseRentWarnTimestamp)
                {
                    HouseManager.GetHouse(House.Guid.Full, (house) =>
                    {
                        if (house != null && house.HouseStatus == HouseStatus.Active && !house.SlumLord.IsRentPaid())
                            Session.Network.EnqueueSend(new GameMessageSystemChat($"Warning!  You have not paid your maintenance costs for the last {(house.IsApartment ? "90" : "30")} day maintenance period.  Please pay these costs by this deadline or you will lose your house, and all your items within it.", ChatMessageType.Broadcast));
                    });

                    houseRentWarnTimestamp = Time.GetFutureUnixTime(houseRentWarnInterval);
                }
                else if (houseRentWarnTimestamp == 0)
                    houseRentWarnTimestamp = Time.GetFutureUnixTime(houseRentWarnInterval);
            }
            
            
            // Sync Location with Physics before boundary checks; skip boundary logic when physics has no cell (stale Location).
            // The two boundary systems are independent: prestige enforces its tier table, Zone Control enforces
            // its bounded-zone unions (Player_ZoneBoundary.cs). Each gates itself and no-ops when not applicable.
            if (PhysicsObj?.CurCell != null)
            {
                // SyncLocationWithPhysics advances Location to the physics position AND reports whether
                // that crossed into a different landblock. Discarding that flag (as this call used to)
                // left Location in the NEW block while CurrentLandblock still pointed at the OLD one
                // until the movedObjects queue relocated the player after the tick. During that window
                // Landblock.GetObject resolves through the stale CurrentLandblock, so nearby creatures
                // are untargetable and objects can be missed - and the [VoidHeal] guard below fires a
                // WARN every time, which reads like a broken landblock but is only this ordering gap
                // (chased for an evening on 2026-07-26 before the cause was found here).
                // Relocating from heartbeat context is the same call ValidateCurrentLandblockTick makes.
                if (SyncLocationWithPhysics())
                    LandblockManager.RelocateObjectForPhysics(this, true);

                CheckPrestigeBoundary();
                CheckZoneBoundary();
            }

            // Staggered choreographed visual animation playout for Auto-Rebuff Charm
            if (PendingStaggeredEvents.Count > 0)
            {
                var nextEvent = PendingStaggeredEvents.Peek();
                if (currentUnixTime - StaggeredCascadeStartTime >= nextEvent.BroadcastTimeOffset)
                {
                    PendingStaggeredEvents.Dequeue();

                    if (nextEvent.Visuals.Count > 0)
                    {
                        // Broadcast the bundled visuals together to the landblock
                        EnqueueBroadcast(nextEvent.Visuals.ToArray());

                        // Play a soft magic sound with each staggered step
                        Session?.Network?.EnqueueSend(new GameMessageSound(Guid, Sound.EnchantUp));
                    }
                }
            }
        }

        /// <summary>
        /// Called every ~5 seconds for Players
        /// </summary>
        // zone lock (PR #544 review): the armor lock's state for this wearer at the last heartbeat
        private bool zoneLockWornSuppressed;

        /// <summary>Walking across a zone border flips the armor zone lock - and with it the worn ZC gear's Max Health (the T10
        /// fallback share outside, the real lines inside) - but no equip / dequip happens, so nothing refreshed the client or
        /// clamped Current. Re-send max health whenever the state flips. Cheap: config + snapshot reads, and only while a ZC
        /// kit piece is worn.</summary>
        private void ZoneLockMaxHealthTick()
        {
            var suppressed = EquippedZcWornCount > 0 && ACE.Server.Managers.ZoneControl.ZoneControlManager.WornPowerSuppressed(this);
            if (suppressed == zoneLockWornSuppressed)
                return;
            zoneLockWornSuppressed = suppressed;
            if (Session != null)
                HandleMaxHealthUpdate();
        }

        public override void Heartbeat(double currentUnixTime)
        {
            NotifyLandblocks();

            // Bounty (owner 2026-09-23): anything held while the pack was full is handed over once there is room.
            BountyManager.TryDeliverOwed(this);

            ValidateCurrentLandblockTick();

            // a mule walked off where mules may be (its house's outdoor landblock): to the Marketplace
            try
            {
                MuleWhereaboutsTick();
            }
            catch (Exception ex)
            {
                log.Error($"[MULE] {Name} (0x{Guid}): heartbeat whereabouts check failed", ex);
            }

            ZoneLockMaxHealthTick();

            // T11+ gear lines on the character panel: catches what no equip event marks - the zone lock flipping at a
            // border, a gear-lock spot, a zone with another line cap, a ladder re-resolve. Sends nothing when nothing changed.
            SyncZcGearDisplay();

            ManaConsumersTick();

            // QB Deeds: a live server cap change (deeds_max_tier) or a QB move moves the player's tier + buffs (every 5 s)
            try
            {
                DeedsHeartbeatTick(currentUnixTime);
            }
            catch (Exception ex)
            {
                log.Error($"[Deeds] {Name} (0x{Guid}): heartbeat tier check failed", ex);
            }

            HandleTargetVitals();

            LifestoneProtectionTick();

            PK_DeathTick();

            GagsTick();

            // quest-gated objects (Player_QuestVisibility.cs): hide the ones whose quest timer ran out
            QuestGatedObjectsTick();

            // item bounties: the Projection of Silas comes back to a player he still has a ledger quest or a slot for
            // (ItemBounties.Silas.cs) - after a login, a portal or a death. One property read for everyone else.
            ItemBounties.SilasHeartbeat(this);

            PhysicsObj.ObjMaint.DestroyObjects();

            // Check if we're due for our periodic SavePlayer
            if (LastRequestedDatabaseSave == DateTime.MinValue)
                LastRequestedDatabaseSave = DateTime.UtcNow;

            if (LastRequestedDatabaseSave.AddSeconds(PlayerSaveIntervalSecs + ThreadSafeRandom.Next(15, 120)) <= DateTime.UtcNow) //vary the save duration to prevent DB slamming
                SavePlayerToDatabase();

            var kickSecs = ServerConfig.PortalStuckKickSecondsEffective;
            if (Teleporting && PortalSpaceEnteredUtc.HasValue && kickSecs > 0)
            {
                var kickAfter = TimeSpan.FromSeconds(kickSecs);
                if (DateTime.UtcNow - PortalSpaceEnteredUtc.Value > kickAfter)
                {
                    log.Warn($"[PORTAL STUCK] {Name} (0x{Guid}) kicking session after {kickSecs}s Teleporting (portal_stuck_kick_seconds, effective).");
                    if (Session != null)
                        Session.LogOffPlayer(true);
                    else
                        LogOut();
                }
            }

            // Auto-Rebuff Charm Tick Check
            // Note: ApplyUltimateBlessings() populates PendingStaggeredEvents which is drained in
            // Player_Tick() (per-frame) for smooth 1s visual stagger — intentional cross-context flow.
            if (HasAutoRebuffCharm && CharmSettingsManager.AutoRebuff.Enabled && !IsDead)
            {
                if (currentUnixTime - LastAutoRebuffCheckTime >= 5.0)
                {
                    LastAutoRebuffCheckTime = currentUnixTime;

                    // NeedsRebuff() scans all qualifying buffs: fires if any are missing or
                    // have less than 60 minutes remaining. Returns false if the player has no
                    // qualifying buffs at all (fully gated by Option B) — prevents infinite loop.
                    if (NeedsRebuff())
                    {
                        // Enforce 3-minute Dispel Lockout
                        bool dispelLockoutActive = currentUnixTime - LastDispelTimestamp < 180.0;

                        if (!dispelLockoutActive)
                        {
                            ApplyUltimateBlessings();
                        }
                    }
                }
            }

            base.Heartbeat(currentUnixTime);
        }

        public static float MaxSpeed = 50;
        public static float MaxSpeedSq = MaxSpeed * MaxSpeed;

        public static bool DebugPlayerMoveToStatePhysics { get; set; } = false;

        /// <summary>
        /// Flag indicates if player is doing full physics simulation
        /// </summary>
        public bool FastTick => IsPKType;

        /// <summary>
        /// For advanced spellcasting / players glitching around during powersliding,
        /// the reason for this retail bug is from 2 different functions for player movement
        /// 
        /// The client's self-player uses DoMotion/StopMotion
        /// The server and other players on the client use apply_raw_movement
        ///
        /// When a 3+ button powerslide is performed, this bugs out apply_raw_movement,
        /// and causes the player to spin in place. With DoMotion/StopMotion, it performs a powerslide.
        ///
        /// With this option enabled (retail defaults to false), the player's position on the server
        /// will match up closely with the player's client during powerslides.
        ///
        /// Since the client uses apply_raw_movement to simulate the movement of nearby players,
        /// the other players will still glitch around on screen, even with this option enabled.
        ///
        /// If you wish for the positions of other players to be less glitchy, the 'MoveToState_UpdatePosition_Threshold'
        /// can be lowered to achieve that
        /// </summary>

        public void OnMoveToState(MoveToState moveToState)
        {
            if (!FastTick)
                return;

            if (DebugPlayerMoveToStatePhysics)
                Console.WriteLine(moveToState.RawMotionState);

            if (RecordCast.Enabled)
                RecordCast.OnMoveToState(moveToState);

            if (!PhysicsObj.IsMovingOrAnimating)
                PhysicsObj.UpdateTime = PhysicsTimer.CurrentTime;

            if (!ServerConfig.client_movement_formula.Value || moveToState.StandingLongJump)
                OnMoveToState_ServerMethod(moveToState);
            else
                OnMoveToState_ClientMethod(moveToState);

            if (MagicState.IsCasting && MagicState.PendingTurnRelease && moveToState.RawMotionState.TurnCommand == 0)
                OnTurnRelease();
        }

        public void OnMoveToState_ClientMethod(MoveToState moveToState)
        {
            var rawState = moveToState.RawMotionState;
            var prevState = LastMoveToState?.RawMotionState ?? Network.Structure.RawMotionState.None;

            var mvp = new Physics.Animation.MovementParameters();
            mvp.HoldKeyToApply = rawState.CurrentHoldKey;

            if (!PhysicsObj.IsMovingOrAnimating)
                PhysicsObj.UpdateTime = PhysicsTimer.CurrentTime;

            // ForwardCommand
            if (rawState.ForwardCommand != MotionCommand.Invalid)
            {
                // press new key
                if (prevState.ForwardCommand == MotionCommand.Invalid)
                {
                    PhysicsObj.DoMotion((uint)MotionCommand.Ready, mvp);
                    PhysicsObj.DoMotion((uint)rawState.ForwardCommand, mvp);
                }
                // press alternate key
                else if (prevState.ForwardCommand != rawState.ForwardCommand)
                {
                    PhysicsObj.DoMotion((uint)rawState.ForwardCommand, mvp);
                }
            }
            else if (prevState.ForwardCommand != MotionCommand.Invalid)
            {
                // release key
                PhysicsObj.StopMotion((uint)prevState.ForwardCommand, mvp, true);
            }

            // StrafeCommand
            if (rawState.SidestepCommand != MotionCommand.Invalid)
            {
                // press new key
                if (prevState.SidestepCommand == MotionCommand.Invalid)
                {
                    PhysicsObj.DoMotion((uint)rawState.SidestepCommand, mvp);
                }
                // press alternate key
                else if (prevState.SidestepCommand != rawState.SidestepCommand)
                {
                    PhysicsObj.DoMotion((uint)rawState.SidestepCommand, mvp);
                }
            }
            else if (prevState.SidestepCommand != MotionCommand.Invalid)
            {
                // release key
                PhysicsObj.StopMotion((uint)prevState.SidestepCommand, mvp, true);
            }

            // TurnCommand
            if (rawState.TurnCommand != MotionCommand.Invalid)
            {
                // press new key
                if (prevState.TurnCommand == MotionCommand.Invalid)
                {
                    PhysicsObj.DoMotion((uint)rawState.TurnCommand, mvp);
                }
                // press alternate key
                else if (prevState.TurnCommand != rawState.TurnCommand)
                {
                    PhysicsObj.DoMotion((uint)rawState.TurnCommand, mvp);
                }
            }
            else if (prevState.TurnCommand != MotionCommand.Invalid)
            {
                // release key
                PhysicsObj.StopMotion((uint)prevState.TurnCommand, mvp, true);
            }
        }

        public void OnMoveToState_ServerMethod(MoveToState moveToState)
        {
            var minterp = PhysicsObj.get_minterp();
            minterp.RawState.SetState(moveToState.RawMotionState);

            if (moveToState.StandingLongJump)
            {
                minterp.RawState.ForwardCommand = (uint)MotionCommand.Ready;
                minterp.RawState.SideStepCommand = 0;
            }

            var allowJump = MotionInterp.motion_allows_jump(minterp.InterpretedState.ForwardCommand) == WeenieError.None;

            // The CAST matters: the network RawMotionState.ForwardCommand is a MotionCommand ENUM (the physics
            // one beside it is a uint), and "X8" is a valid numeric format but NOT a valid enum format - enums
            // take only G/g/X/x/F/f/D/d. Without it this line threw FormatException on EVERY standing long jump,
            // the exception escaped through GameActionMoveToState.Handle, and apply_raw_movement below never ran -
            // so the jump was silently dropped server-side. Seen on LIVE 2026-09-22.
            ApplyTeleportJumpGate(ref allowJump, "MoveToState",
                $"StandingLongJump={moveToState.StandingLongJump} rawFwd=0x{(uint)moveToState.RawMotionState.ForwardCommand:X8} rawFlags={moveToState.RawMotionState.Flags} interpFwd=0x{minterp.InterpretedState.ForwardCommand:X8}",
                throttleMotionLog: true);

            //PhysicsObj.cancel_moveto();

            minterp.apply_raw_movement(true, allowJump);
        }

        public bool InUpdate;

        public override bool UpdateObjectPhysics()
        {
            try
            {
                stopwatch.Restart();

                bool landblockUpdate = false;

                InUpdate = true;

                // update position through physics engine
                if (RequestedLocation != null)
                {
                    landblockUpdate = UpdatePosition(RequestedLocation);
                    RequestedLocation = null;

                    // NPK windup move cap, checked at every accepted position (see WindupMoveCap)
                    CheckWindupMoveDuringCast();
                }

                if (FastTick && PhysicsObj.IsMovingOrAnimating || PhysicsObj.Velocity != Vector3.Zero)
                {
                    UpdatePlayerPhysics();

                    if (MoveToParams?.Callback != null && !PhysicsObj.IsMovingOrAnimating)
                        HandleMoveToCallback();
                }

                InUpdate = false;

                return landblockUpdate;
            }
            finally
            {
                var elapsedSeconds = stopwatch.Elapsed.TotalSeconds;
                ServerPerformanceMonitor.AddToCumulativeEvent(ServerPerformanceMonitor.CumulativeEventHistoryType.Player_Tick_UpdateObjectPhysics, elapsedSeconds);
                if (elapsedSeconds >= 1) // Yea, that ain't good....
                    log.Warn($"[PERFORMANCE][PHYSICS] {Guid}:{Name} took {(elapsedSeconds * 1000):N1} ms to process Player.UpdateObjectPhysics() at loc: {Location}");
                else if (elapsedSeconds >= 0.010)
                    log.Debug($"[PERFORMANCE][PHYSICS] {Guid}:{Name} took {(elapsedSeconds * 1000):N1} ms to process Player.UpdateObjectPhysics() at loc: {Location}");
            }
        }

        public void UpdatePlayerPhysics()
        {
            if (DebugPlayerMoveToStatePhysics)
                Console.WriteLine($"{Name}.UpdatePlayerPhysics({PhysicsObj.PartArray.Sequence.CurrAnim.Value.Anim.ID:X8})");

            //Console.WriteLine($"{PhysicsObj.Position.Frame.Origin}");
            //Console.WriteLine($"{PhysicsObj.Position.Frame.get_heading()}");

            PhysicsObj.update_object();

            // sync ace position?
            Location.Rotation = PhysicsObj.Position.Frame.Orientation;

            if (!FastTick) return;

            // ensure PKLogout position is synced up for other players
            if (PKLogout)
            {
                EnqueueBroadcast(new GameMessageUpdateMotion(this, new Motion(MotionStance.NonCombat, MotionCommand.Ready)));
                PhysicsObj.StopCompletely(true);

                if (!PhysicsObj.IsMovingOrAnimating)
                {
                    SyncLocation(Location.Variation);
                    EnqueueBroadcast(new GameMessageUpdatePosition(this));
                }
            }

            // this fixes some differences between client movement (DoMotion/StopMotion) and server movement (apply_raw_movement)
            //
            // scenario: start casting a self-spell, and then immediately start holding the run forward key during the windup
            // on client: player will start running forward after the cast has completed
            // on server: player will stand still

            // this block of code can improve the sync between these 2 methods,
            // however there are some bugs that originate in acclient that cannot be resolved on the server
            // for example, equip a wand, and then start running forward in non-combat mode. switch to magic combat mode, and then release forward during the stance swap
            // the client will never send a 'client released forward' MoveToState in this scenario unfortunately.
            // because of this, it's better to have the 'client blip forward' bug without it, than to have the client invisibly running forward on the server.
            // commenting out this block because of this...

            /*if (!PhysicsObj.IsMovingOrAnimating && LastMoveToState != null)
            {
                // apply latest MoveToState, if applicable
                //if ((LastMoveToState.RawMotionState.Flags & (RawMotionFlags.ForwardCommand | RawMotionFlags.SideStepCommand | RawMotionFlags.TurnCommand)) != 0)
                if ((LastMoveToState.RawMotionState.Flags & RawMotionFlags.ForwardCommand) != 0 && LastMoveToState.RawMotionState.ForwardHoldKey == HoldKey.Invalid)
                {
                    if (DebugPlayerMoveToStatePhysics)
                        Console.WriteLine("Re-applying movement: " + LastMoveToState.RawMotionState.Flags);

                    OnMoveToState(LastMoveToState);

                    // re-broadcast MoveToState to other clients only
                    EnqueueBroadcast(false, new GameMessageUpdateMotion(this, CurrentMovementData));
                }
                LastMoveToState = null;
            }*/

            if (MagicState.IsCasting && MagicState.PendingTurnRelease)
                CheckTurn();
        }

        /// <summary>
        /// The maximum rate UpdatePosition packets from MoveToState will be broadcast for each player
        /// AutonomousPosition still always broadcasts UpdatePosition
        ///  
        /// The default value (1 second) was estimated from this retail video:
        /// https://youtu.be/o5lp7hWhtWQ?t=112
        /// 
        /// If you wish for players to glitch around less during powerslides, lower this value
        /// </summary>
        public static TimeSpan MoveToState_UpdatePosition_Threshold = TimeSpan.FromSeconds(1);



        private static HashSet<uint> buggedCells = new HashSet<uint>()
        {
            0xD6990112,
            0xD599012C
        };

        public bool ValidateMovement(ACE.Entity.Position newPosition)
        {
            if (CurrentLandblock == null)
                return false;

            if (!Teleporting && Location.Landblock != newPosition.Cell >> 16)
            {
                // The position comes from the client unchecked. A landblock that isn't in the cell dat can't be
                // loaded (building it throws on the world thread), and both the dungeon check below and
                // UpdatePosition's get_landcell would load it. Refuse the move before anything does.
                if (IsMoveIntoMissingLandblock(newPosition))
                {
                    RefuseMoveIntoMissingLandblock(newPosition.Cell);
                    return false;
                }

                // ObjCellID >> 16 is not a reliable "same chunk" test for dungeons: adjacent rooms often
                // differ there while PhysicsObj.GetBlockDist (landblock X/Y from the cell id) is still 1.
                var blockDist = PhysicsObj != null
                    ? global::ACE.Server.Physics.PhysicsObj.GetBlockDist(Location.Cell, newPosition.Cell)
                    : int.MaxValue;

                if ((Location.Cell & 0xFFFF) >= 0x100 && (newPosition.Cell & 0xFFFF) >= 0x100)
                {
                    if (blockDist > 1 && (!buggedCells.Contains(Location.Cell) || !buggedCells.Contains(newPosition.Cell)))
                        return false;
                }

                if (CurrentLandblock.IsDungeon)
                {
                    var destBlock = LScape.get_landblock(newPosition.Cell, newPosition.Variation);
                    if (destBlock != null && destBlock.IsDungeon && blockDist > 1)
                        return false;
                }
            }
            return true;
        }

        /// <summary>
        /// True when a move leaves the current landblock for one that isn't in the cell dat.
        /// UpdatePosition uses the same test to leave the logging of these refusals to RefuseMoveIntoMissingLandblock.
        /// </summary>
        public bool IsMoveIntoMissingLandblock(ACE.Entity.Position newPosition)
        {
            return !Teleporting && Location.Landblock != newPosition.Cell >> 16 && !CellDatIndex.LandblockExists(newPosition.Cell);
        }

        private const double BadPositionSnapBackInterval = 1.0;
        private const double BadPositionLogInterval = 10.0;

        private double _lastBadPositionSnapBack;
        private double _lastBadPositionLog;
        private int _badPositionsSinceLog;

        /// <summary>
        /// Puts the client back where the server has the player, and names who sent the position.
        /// Runs on the player's physics tick only, so these fields are never touched from two threads.
        /// </summary>
        private void RefuseMoveIntoMissingLandblock(uint cellId)
        {
            var now = Time.GetUnixTime();

            // Force the server position on the player's own client, as the trespass wall does: it ignores an update for
            // itself unless this sequence moves on. A glitched client is corrected at once; once a second is enough for a
            // client that keeps sending, and stops a flood of packets turning into a flood of broadcasts.
            if (now - _lastBadPositionSnapBack >= BadPositionSnapBackInterval)
            {
                _lastBadPositionSnapBack = now;
                Sequences.GetNextSequence(SequenceType.ObjectForcePosition);
                SendUpdatePosition();
            }

            // one line per player every 10 seconds, counting the refusals in between, so a repeating client can't
            // flood the log (or roll the line naming it out of the rolling log files)
            _badPositionsSinceLog++;
            if (now - _lastBadPositionLog < BadPositionLogInterval)
                return;
            _lastBadPositionLog = now;

            var refused = _badPositionsSinceLog;
            _badPositionsSinceLog = 0;

            log.Warn($"[BAD POSITION] {Name} (account {Account?.AccountName ?? "?"}) claimed a position in landblock {cellId >> 16:X4} (cell 0x{cellId:X8}), which is not in the cell dat. Move refused and the client sent back to {Location}. Refusals since this player's last such line: {refused}.");
        }

        private double _lastPrestigeBoundaryCheck;
        private double _lastForbiddenLandblockLog;
        private double _lastForbiddenZonePunishmentTime;

        private void CheckPrestigeBoundary()
        {
            // Throttle to every 2 seconds
            if (Time.GetUnixTime() - _lastPrestigeBoundaryCheck < 2.0)
                return;

            _lastPrestigeBoundaryCheck = Time.GetUnixTime();

            // Master kill-switch: with prestige systems off, the whole boundary loop is inert
            // (GetTier=0 would make every landblock allowed anyway — this just skips the work).
            if (!PrestigeManager.SystemsEnabled)
                return;

            var variation = Location.Variation;
            var currentLBVal = (ushort)(Location.Cell >> 16);

            if (!PrestigeManager.IsPrestigeVariation(variation))
                return;

            if (currentLBVal == 0)
                return;

            if (!PrestigeManager.IsLandblockAllowed(variation, currentLBVal))
            {
                // PUNISHMENT ZONE
                var nowOob = Time.GetUnixTime();
                if (_outOfBoundsEntryTime == 0) _outOfBoundsEntryTime = nowOob;
                _lastDangerTime = nowOob;

                // Enqueue everything to ensure thread safety (AddWorldObjectInternal must be main thread)
                WorldManager.ActionQueue.EnqueueAction(new ActionEventDelegate(ActionType.Landblock_CreateWorldObjects, () =>
                {
                    if (Session == null || Session.State != SessionState.WorldConnected || Health == null)
                        return;
                    var cell = Location?.Cell ?? 0;
                    var lbVal = (ushort)(cell >> 16);
                    if (lbVal != currentLBVal || Location?.Variation != variation)
                        return;
                    if (PrestigeManager.IsLandblockAllowed(variation, lbVal))
                        return;

                    var nowExec = Time.GetUnixTime();
                    const double forbiddenPunishCooldown = 2.0;
                    if (nowExec - _outOfBoundsEntryTime <= forbiddenPunishCooldown)
                        return;
                    if (_lastForbiddenZonePunishmentTime > 0 && nowExec - _lastForbiddenZonePunishmentTime < forbiddenPunishCooldown)
                        return;

                    _lastForbiddenZonePunishmentTime = nowExec;

                    if (nowExec - _lastForbiddenLandblockLog >= 10.0)
                    {
                       log.Info($"Player {Name} ({Guid}) is in FORBIDDEN landblock {currentLBVal:X4} (Var: {variation})");
                       _lastForbiddenLandblockLog = nowExec;
                    }

                    // 1. Visuals: Void Particles (no fog — avoids fog/teleport interaction with prestige boundary)
                    Session.Network.EnqueueSend(new GameMessageScript(Guid, ACE.Entity.Enum.PlayScript.HealthDownVoid));

                    // 2. Text: Center Screen (Yellow) ONLY
                    Session.Network.EnqueueSend(new ACE.Server.Network.GameEvent.Events.GameEventCommunicationTransientString(
                        Session, 
                        "!!! YOU ARE LEAVING THE ZONE! RETURN IMMEDIATELY! !!!"));

                    // 3. Damage: Force update vital (Direct HP reduction)
                    // Zone Control Cheat Death window (ZcDamageImmune): warning + wisp still fire, no HP loss.
                    var dmg = (int)(Health.MaxValue * 0.05f);
                    if (dmg < 10) dmg = 10;
                    if (ZcDamageImmune) dmg = 0;
                    
                    UpdateVitalDelta(Health, -dmg);
                    Session.Network.EnqueueSend(new ACE.Server.Network.GameMessages.Messages.GameMessagePrivateUpdateVital(this, Health));

                    UpdateGuideWisp(true, variation);
                    
                    if (Health.Current <= 0 && !IsInDeathProcess)
                    {
                        OnDeath(new DamageHistoryInfo(this), DamageType.Nether, false);
                        Die();
                        CleanupPrestigeEffects();
                    }
                }));
            }
            else
            {
                _outOfBoundsEntryTime = 0;
                _lastForbiddenZonePunishmentTime = 0;

                // Edge proximity and/or forbidden current landblock (re-checked live in wisp spawn lambda)
                var danger = IsPrestigeGuideDangerState(variation);

                if (danger)
                {
                    Session.Network.EnqueueSend(new ACE.Server.Network.GameEvent.Events.GameEventCommunicationTransientString(
                        Session, "!!! ZONE BOUNDARY NEARBY !!!"));
                }
                else
                {
                    SetFogColor(CurrentLandblock?.FogColor ?? EnvironChangeType.Clear);
                }

                // Track when we last had danger (for wisp persistence)
                if (danger)
                    _lastDangerTime = Time.GetUnixTime();

                // Wisp with 10s persistence after reaching safety — use full danger (edge + forbidden when re-checked in spawn lambda)
                UpdateGuideWisp(danger, variation);

                // Note: Boundary markers are now spawned by the Landblock at load time,
                // so no per-player marker logic is needed here.
            }
        }
        
        private Creature _guideWisp;
        private double _outOfBoundsEntryTime;
        private double _lastDangerTime;

        /// <summary>
        /// True when in a forbidden prestige landblock or within 20m of a map edge that borders a forbidden neighbor.
        /// Used for guide wisp spawn checks so proximity danger still spawns when the current landblock is allowed.
        /// </summary>
        private bool IsPrestigeGuideDangerState(int? variation)
        {
            var lbId = new ACE.Entity.LandblockId(Location.Cell);
            var pos = Location.Pos;

            if (pos.X > 182.0f && lbId.LandblockX < 255 && !PrestigeManager.IsLandblockAllowed(variation, lbId.East.Landblock))
                return true;
            if (pos.X < 10.0f && lbId.LandblockX > 0 && !PrestigeManager.IsLandblockAllowed(variation, lbId.West.Landblock))
                return true;
            if (pos.Y > 182.0f && lbId.LandblockY < 255 && !PrestigeManager.IsLandblockAllowed(variation, lbId.North.Landblock))
                return true;
            if (pos.Y < 10.0f && lbId.LandblockY > 0 && !PrestigeManager.IsLandblockAllowed(variation, lbId.South.Landblock))
                return true;

            return !PrestigeManager.IsLandblockAllowed(variation, lbId.Landblock);
        }

        /// <summary>
        /// Cleans up player-specific prestige effects (guide wisp).
        /// Boundary markers are now landblock-owned and don't need per-player cleanup.
        /// </summary>
        public void CleanupPrestigeEffects()
        {
            var capturedWisp = _guideWisp;
            if (capturedWisp == null)
                return;

            WorldManager.ActionQueue.EnqueueAction(new ActionEventDelegate(ActionType.Landblock_CreateWorldObjects, () =>
            {
                capturedWisp.Destroy();
                if (_guideWisp == capturedWisp)
                    _guideWisp = null;
            }));
        }

        private void UpdateGuideWisp(bool danger, int? variation)
        {
            if (danger)
            {
                if (_guideWisp == null)
                {
                    // Spawn Wisp
                    var weenie = DatabaseManager.World.GetCachedWeenie((uint)ACE.Entity.Enum.WeenieClassName.W_WISPETHEREAL_CLASS);
                    if (weenie != null)
                    {
                        // Capture state for thread safety
                        var playerPos = Location.Pos; // Exact player position
                        var cell = Location.Cell;
                        var lbId = new ACE.Entity.LandblockId(cell);

                        WorldManager.ActionQueue.EnqueueAction(new ActionEventDelegate(ActionType.Landblock_CreateWorldObjects, () =>
                        {
                            if (Session == null || Session.State != SessionState.WorldConnected)
                                return;

                            // Double check inside queue
                            if (_guideWisp != null)
                                return;

                            var liveCell = Location?.Cell ?? 0;
                            if (liveCell != cell || Location?.Variation != variation)
                                return;

                            if (!IsPrestigeGuideDangerState(variation))
                                return;

                            var wisp = Factories.WorldObjectFactory.CreateNewWorldObject(weenie) as Creature;
                            if (wisp != null)
                            {
                                wisp.Name = "Guide";
                                wisp.SuppressShardPersistence = true; // ephemeral escort — never save to shard
                                wisp.SetProperty(PropertyBool.Invincible, true);
                                wisp.SetProperty(PropertyBool.IgnoreCollisions, true);
                                wisp.SetProperty(PropertyBool.Attackable, false);
                                wisp.SetProperty(PropertyBool.NeverAttack, true);
                                
                                var spawnPos = playerPos + (Vector3.UnitZ * 0.2f);
                                wisp.Location = new ACE.Entity.Position(cell, spawnPos.X, spawnPos.Y, spawnPos.Z, 0, 0, 0, 0, false, variation);

                                if (!wisp.EnterWorld() || wisp.CurrentLandblock == null)
                                {
                                    log.Warn($"[Prestige] Failed to enter world for prestige guide wisp (player {Name} 0x{Guid.Full:X8}).");
                                    wisp.Destroy();
                                    return;
                                }

                                _guideWisp = wisp;

                                // Calculate "Smart" Safe Spot
                                uint targetCell = cell;
                                float targetX = 96.0f;
                                float targetY = 96.0f;
                                string safeDir = "None";

                                // Check cardinal neighbors for safety
                                bool eAllowed = lbId.LandblockX < 255 && PrestigeManager.IsLandblockAllowed(variation, lbId.East.Landblock);
                                bool wAllowed = lbId.LandblockX > 0 && PrestigeManager.IsLandblockAllowed(variation, lbId.West.Landblock);
                                bool nAllowed = lbId.LandblockY < 255 && PrestigeManager.IsLandblockAllowed(variation, lbId.North.Landblock);
                                bool sAllowed = lbId.LandblockY > 0 && PrestigeManager.IsLandblockAllowed(variation, lbId.South.Landblock);

                                if (eAllowed)
                                {
                                    targetCell = lbId.East.Raw;
                                    targetX = 5.0f; 
                                    targetY = playerPos.Y;
                                    safeDir = "East";
                                }
                                else if (wAllowed)
                                {
                                    targetCell = lbId.West.Raw;
                                    targetX = 187.0f;
                                    targetY = playerPos.Y;
                                    safeDir = "West";
                                }
                                else if (nAllowed)
                                {
                                    targetCell = lbId.North.Raw;
                                    targetX = playerPos.X;
                                    targetY = 5.0f;
                                    safeDir = "North";
                                }
                                else if (sAllowed)
                                {
                                    targetCell = lbId.South.Raw;
                                    targetX = playerPos.X;
                                    targetY = 187.0f;
                                    safeDir = "South";
                                }
                                else
                                {
                                    safeDir = "Fallback(Center)";
                                }

                                var safePos = new ACE.Entity.Position(targetCell, targetX, targetY, spawnPos.Z, 0, 0, 0, 0, false, variation);

                                log.Debug($"[Prestige] Wisp: Spawned at {lbId}. Safe direction: {safeDir}. Move to {safePos} (cell {targetCell:X8}).");

                                wisp.MoveToPosition(safePos);
                                
                                Session.Network.EnqueueSend(new GameMessageSystemChat(
                                    "Follow the Wisp to safety!", ChatMessageType.Broadcast));
                            }
                        }));
                    }
                }
            }
            else
            {
                // Only destroy wisp if we've been safe for 10+ seconds
                if (_guideWisp != null)
                {
                    var timeSinceDanger = Time.GetUnixTime() - _lastDangerTime;

                    if (timeSinceDanger >= 10.0)
                    {
                        var wispAtEnqueue = _guideWisp;
                        WorldManager.ActionQueue.EnqueueAction(new ActionEventDelegate(ActionType.Landblock_CreateWorldObjects, () =>
                        {
                            if (Session == null || Session.State != SessionState.WorldConnected)
                                return;

                            if (Time.GetUnixTime() - _lastDangerTime < 10.0)
                                return;

                            if (wispAtEnqueue == null || _guideWisp != wispAtEnqueue)
                                return;

                            var msg = new GameMessageHearSpeech("Do try to stay on the path next time...", wispAtEnqueue.Name, wispAtEnqueue.Guid.Full, ChatMessageType.Speech);
                            Session.Network.EnqueueSend(msg);

                            wispAtEnqueue.Destroy();
                            _guideWisp = null;
                        }));
                    }
                }
                else
                {
                    // No wisp, no danger - nothing to do (don't log this, too spammy)
                }
            }
        }

        public bool SyncLocationWithPhysics()
        {
            if (PhysicsObj?.CurCell == null)
            {
                if (PhysicsObj != null)
                    Console.WriteLine($"{Name}.SyncLocationWithPhysics(): CurCell is null!");
                return false;
            }

            var blockcell = PhysicsObj.Position.ObjCellID;
            var pos = PhysicsObj.Position.Frame.Origin;
            var rotate = PhysicsObj.Position.Frame.Orientation;
            var variation = PhysicsObj.Position.Variation;

            var target = new ACE.Entity.Position(blockcell, pos, rotate, variation);

            // Vaulted Dungeons (review 2026-09-24, CodeRabbit #533): server-side physics movement reaches Location here, not
            // through UpdatePosition, so the same chamber check guards it. A move into a chamber that is not theirs puts the
            // physics body back where Location already is, forces that position on the player's own client, and commits
            // nothing - the same wall the client-driven path meets.
            if (!Teleporting && Location != null && blockcell != Location.Cell && RoomAssignManager.IsTrespass(this, target))
            {
                PhysicsObj.SetPositionSimple(new ACE.Server.Physics.Common.Position(Location), true);
                Sequences.GetNextSequence(ACE.Server.Network.Sequence.SequenceType.ObjectForcePosition);
                SendUpdatePosition();
                return false;
            }

            // CurrentLandblock can be null briefly during teleport/recall while physics has already updated
            var landblockUpdate = CurrentLandblock != null && (ushort)(blockcell >> 16) != CurrentLandblock.Id.Landblock;

            Location = target;

            return landblockUpdate;
        }

        /// <summary>
        /// Void-landblock self-heal (2026-07-18): a player's Location can cross into a landblock whose
        /// (landblock, variation) instance never got created — observed walking into F658 v11 ~2 min
        /// after its unload: server Location updated, no create fired, and the block stayed a void
        /// (no statics/gens). With players present a void block never unloads, so on live it could
        /// stay broken until restart. Whatever the upstream leak, the invariant is enforceable here:
        /// CurrentLandblock must match Location's (landblock, variation). On mismatch, run the normal
        /// relocation path — it creates and initializes the landblock if missing (same call
        /// Monster_Navigation makes from tick context, so thread-deferral is already handled).
        /// </summary>
        private void ValidateCurrentLandblockTick()
        {
            if (Teleporting || Session == null || PhysicsObj == null || Location == null || IsInDeathProcess)
                return;

            var locLb = (ushort)(Location.Cell >> 16);
            var curLb = CurrentLandblock;

            if (curLb != null && curLb.Id.Landblock == locLb &&
                VariationManager.SameVariationForVisibility(curLb.VariationId, Location.Variation))
            {
                // Liveness check (2026-08-10, F35A v11 void with THIS guard silent): the id+variation
                // match above trusts CurrentLandblock, but says nothing about the MANAGER still
                // holding that instance. A block unloaded (or replaced) out from under the player
                // passes it while the world it represents is gone - an unhealable void until a manual
                // /reload-landblock. Verify by reference against the manager's loaded instance; on
                // mismatch, relocate (which creates/reattaches to the live instance).
                var live = LandblockManager.GetLoadedLandblock(curLb.Id, curLb.VariationId);
                if (ReferenceEquals(live, curLb))
                    return;

                log.Warn($"[VoidHeal] {Name} (0x{Guid}) CurrentLandblock {curLb.Id.Landblock:X4} v={curLb.VariationId?.ToString() ?? "null"} " +
                         $"matches Location lb={locLb:X4} v={Location.Variation?.ToString() ?? "null"} but is " +
                         $"{(live == null ? "NOT LOADED in the manager (unloaded out from under the player?)" : "a STALE instance (the manager holds a different one)")} - " +
                         "forcing relocation (creates/reattaches the landblock).");

                LandblockManager.RelocateObjectForPhysics(this, true);
                return;
            }

            log.Warn($"[VoidHeal] {Name} (0x{Guid}) Location lb={locLb:X4} v={Location.Variation?.ToString() ?? "null"} " +
                     $"but CurrentLandblock={(curLb == null ? "null" : $"{curLb.Id.Landblock:X4} v={curLb.VariationId?.ToString() ?? "null"}")} - " +
                     $"forcing relocation (creates the landblock if missing).");

            LandblockManager.RelocateObjectForPhysics(this, true);
        }

        private bool gagNoticeSent = false;

        /// <summary>Called by the gag command for an online target: the notice goes out now and the tick does not repeat it.</summary>
        public void NotifyGagged()
        {
            SendGagNotice();
            gagNoticeSent = true;
        }

        /// <summary>The gag ran out by wall clock: clear it, persist, tell the player. Shared by the heartbeat and the chat gates.</summary>
        public void ClearExpiredGag()
        {
            IsGagged = false;
            GagTimestamp = 0;
            GagDuration = 0;
            SaveBiotaToDatabase();
            // Only a player who was told they were gagged is told it ended.
            if (gagNoticeSent)
                SendUngagNotice();
            gagNoticeSent = false;
        }

        /// <summary>Called by the ungag command for an online character: the restore notice goes out now and the next gag re-announces.</summary>
        public void NotifyUngagged()
        {
            SendUngagNotice();
            gagNoticeSent = false;
        }

        public void GagsTick()
        {
            if (IsGagged)
            {
                // check for gag expiration, if expired, remove gag. 2026-09-13: wall clock (GagTimestamp + GagDuration),
                // not a per-heartbeat countdown that only ran while online - a gag now ends when a ban would.
                // Checked BEFORE the notice, so a gag that ran out before its first tick (an inherited one near its
                // end, or the player's own) is not announced and lifted back to back (CodeRabbit #520).
                if (GagTimestamp + GagDuration <= Time.GetUnixTime())
                {
                    ClearExpiredGag();
                    return;
                }

                if (!gagNoticeSent)
                {
                    SendGagNotice();
                    gagNoticeSent = true;
                }
            }
        }

        /// <summary>
        /// Prepare new action to run on this player
        /// </summary>
        public override void EnqueueAction(IAction action)
        {
            actionQueue.EnqueueAction(action);
        }

        /// <summary>
        /// Called every ~5 secs for equipped mana consuming items
        /// </summary>
        public void ManaConsumersTick()
        {
            if (!EquippedObjectsLoaded) return;

            foreach (var item in EquippedObjects.Values)
            {
                if (!item.IsAffecting)
                    continue;

                if (item.ItemCurMana == null || item.ItemMaxMana == null || item.ManaRate == null)
                    continue;

                var burnRate = -item.ManaRate.Value;

                if (LumAugItemManaUsage != 0)
                    burnRate *= GetNegativeRatingMod(LumAugItemManaUsage * 5);

                item.ItemManaRateAccumulator += (float)(burnRate * CachedHeartbeatInterval);

                if (item.ItemManaRateAccumulator < 1)
                    continue;

                var manaToBurn = (int)Math.Floor(item.ItemManaRateAccumulator);

                if (manaToBurn > item.ItemCurMana)
                    manaToBurn = item.ItemCurMana.Value;

                item.ItemCurMana -= manaToBurn;

                item.ItemManaRateAccumulator -= manaToBurn;

                if (item.ItemCurMana > 0)
                    CheckLowMana(item, burnRate);
                else
                    HandleManaDepleted(item);
            }
        }

        private bool CheckLowMana(WorldObject item, double burnRate)
        {
            const int lowManaWarningSeconds = 120;

            var secondsUntilEmpty = item.ItemCurMana / burnRate;

            if (secondsUntilEmpty > lowManaWarningSeconds)
            {
                item.ItemManaDepletionMessage = false;
                return false;
            }
            if (!item.ItemManaDepletionMessage)
            {
                Session.Network.EnqueueSend(new GameMessageSystemChat($"Your {item.Name} is low on Mana.", ChatMessageType.Magic));
                item.ItemManaDepletionMessage = true;
            }
            return true;
        }

        private void HandleManaDepleted(WorldObject item)
        {
            var msg = new GameMessageSystemChat($"Your {item.Name} is out of Mana.", ChatMessageType.Magic);
            var sound = new GameMessageSound(Guid, Sound.ItemManaDepleted);
            Session.Network.EnqueueSend(msg, sound);

            // unsure if these messages / sounds were ever sent in retail,
            // or if it just purged the enchantments invisibly
            // doing a delay here to prevent 'SpellExpired' sounds from overlapping with 'ItemManaDepleted'
            var actionChain = new ActionChain();
            actionChain.AddDelaySeconds(2.0f);
            actionChain.AddAction(this, ActionType.PlayerTick_RemoveSpellsOnItemManaDepleted, () =>
            {
                foreach (var spellId in item.Biota.GetKnownSpellsIds(item.BiotaDatabaseLock))
                    RemoveItemSpell(item, (uint)spellId);
            });
            actionChain.EnqueueChain();

            item.OnSpellsDeactivated();
        }

        public override void HandleMotionDone(uint motionID, bool success)
        {
            //Console.WriteLine($"{Name}.HandleMotionDone({(MotionCommand)motionID}, {success})");

            if (!FastTick) return;

            if (FoodState.IsChugging)
                HandleMotionDone_UseConsumable(motionID, success);

            if (MagicState.IsCasting)
                HandleMotionDone_Magic(motionID, success);
        }
    }
}
