using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;

using log4net;

using ACE.Common;
using ACE.Common.Performance;
using ACE.Database;
using ACE.Database.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.WorldObjects;
using ACE.Server.Network;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Network.Managers;
using ACE.Server.Physics;
using ACE.Server.Physics.Common;

using Character = ACE.Database.Models.Shard.Character;
using Position = ACE.Entity.Position;
using System.Linq;
using ACE.Database.Models.Shard;
using Biota = ACE.Entity.Models.Biota;

namespace ACE.Server.Managers
{
    public static class WorldManager
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);
        
        // Discord throttling for login block alerts
        private static DateTime lastLoginBlockAlert = DateTime.MinValue;
        private static int loginBlockAlertsThisMinute = 0;

        private static readonly PhysicsEngine Physics;

        public static bool WorldActive { get; private set; }
        private static volatile bool pendingWorldStop;

        public enum WorldStatusState
        {
            Closed,
            Open
        }

        public static WorldStatusState WorldStatus { get; private set; } = WorldStatusState.Closed;

        public static readonly ActionQueue ActionQueue = new ActionQueue();
        public static readonly DelayManager DelayManager = new DelayManager();

        static WorldManager()
        {
            Physics = new PhysicsEngine(new SmartBox());
            Physics.Server = true;
        }

        public static void Initialize()
        {
            // 16 MB stack (2026-11-17): the default 1 MB overflowed when a login into the unloaded 00E5 v3 dungeon loaded its
            // ~1000 cells recursively on this thread (0xc00000fd). LScape now loads those cells iteratively; the larger
            // stack is headroom for any other deep work that lands on the world thread.
            var thread = new Thread(() =>
            {
                LandblockManager.PreloadConfigLandblocks();
                UpdateWorld();
            }, 16 * 1024 * 1024);
            thread.Name = "World Manager";
            thread.Priority = ThreadPriority.AboveNormal;
            thread.Start();
            log.DebugFormat("ServerTime initialized to {0}", Timers.WorldStartLoreTime);
            log.DebugFormat($"Current maximum allowed sessions: {ConfigManager.Config.Server.Network.MaximumAllowedSessions}");

            log.Info($"World started and is currently {WorldStatus.ToString()}{(ServerConfig.world_closed.Value ? "" : " and will open automatically when server startup is complete.")}");
            if (WorldStatus == WorldStatusState.Closed)
                log.Info($"To open world to players, use command: world open");
        }

        internal static void Open(Player player)
        {
            WorldStatus = WorldStatusState.Open;
            RoomAssignManager.OnWorldOpened();
            PlayerManager.BroadcastToAuditChannel(player, "World is now open");
        }

        internal static void Close(Player player, bool bootPlayers = false)
        {
            WorldStatus = WorldStatusState.Closed;
            var msg = "World is now closed";
            if (bootPlayers)
                msg += ", and booting all online players.";

            PlayerManager.BroadcastToAuditChannel(player, msg);

            if (bootPlayers)
                PlayerManager.BootAllPlayers();
        }

        public static void PlayerEnterWorld(Session session, LoginCharacter character, int loginRetryCount = 0, int marketRetryCount = 0)
        {
            var offlinePlayer = PlayerManager.GetOfflinePlayer(character.Id);

            if (offlinePlayer == null)
            {
                log.Error($"PlayerEnterWorld requested for character.Id 0x{character.Id:X8} not found in PlayerManager OfflinePlayers.");
                return;
            }

            if (offlinePlayer.SaveInProgress)
            {
                const int MAX_LOGIN_RETRIES = 10;
                if (loginRetryCount >= MAX_LOGIN_RETRIES)
                {
                    var stuckTime = (DateTime.UtcNow - offlinePlayer.LastRequestedDatabaseSave).TotalSeconds;
                    log.Error($"[LOGIN BLOCK] {character.Name} REJECTED after {MAX_LOGIN_RETRIES} retries. Save stuck {stuckTime:N1}s. DB queue: {DatabaseManager.Shard.QueueCount}");
                    
                    if (ACE.Server.Managers.ServerConfig.discord_performance_level.Value >= (long)ACE.Common.DiscordLogLevel.Info && 
                        ConfigManager.Config.Chat.PerformanceAlertsChannelId > 0)
                    {
                        try
                        {
                            var msg = $"[Login Block] {character.Name} rejected. Save stuck {stuckTime:N1}s. Queue: {DatabaseManager.Shard.QueueCount}";
                            _ = DiscordChatManager.SendDiscordMessage("LoginMonitor", msg, ConfigManager.Config.Chat.PerformanceAlertsChannelId);
                        }
                        catch { }
                    }
                    
                    return;
                }
                else
                {
                    var timeWaiting = (DateTime.UtcNow - offlinePlayer.LastRequestedDatabaseSave).TotalMilliseconds;
                    log.Warn($"[LOGIN BLOCK] {character.Name} login delayed (retry {loginRetryCount + 1}/{MAX_LOGIN_RETRIES}), save in-progress {timeWaiting:N0}ms.");
                    
                    SendLoginBlockDiscordAlert(character.Name, timeWaiting);
                    
                    var retryChain = new ACE.Server.Entity.Actions.ActionChain();
                    retryChain.AddDelaySeconds(2.0);
                    retryChain.AddAction(WorldManager.ActionQueue, ActionType.WorldManager_PlayerEnterWorld, () =>
                    {
                        if (session != null && session.Player == null && session.State != Network.Enum.SessionState.TerminationStarted)
                            PlayerEnterWorld(session, character, loginRetryCount + 1);
                    });
                    retryChain.EnqueueChain();
                    return;
                }
            }

            // player market (2026-12-08): the market may be moving one of this character's items into escrow from the web while
            // it is offline. Wait for that to finish, and hold off any new move until this login has put the player online.
            if (!ACE.Server.Market.MarketService.TryBeginLogin(character.Id))
            {
                if (marketRetryCount >= 10)
                {
                    log.Warn($"[LOGIN BLOCK] {character.Name} rejected: a market move is still running");
                    session.SendCharacterError(Network.Enum.CharacterError.EnterGameGeneric);
                    return;
                }
                var marketRetry = new ACE.Server.Entity.Actions.ActionChain();
                marketRetry.AddDelaySeconds(1.0);
                marketRetry.AddAction(WorldManager.ActionQueue, ActionType.WorldManager_PlayerEnterWorld, () =>
                {
                    if (session != null && session.Player == null && session.State != Network.Enum.SessionState.TerminationStarted)
                        PlayerEnterWorld(session, character, loginRetryCount, marketRetryCount + 1);
                });
                marketRetry.EnqueueChain();
                return;
            }

            DatabaseManager.Shard.GetCharacter(character.Id, fullCharacter =>
            {
                var start = DateTime.UtcNow;
                DatabaseManager.Shard.GetPossessedBiotasInParallel(character.Id, biotas =>
                {
                    log.Debug($"GetPossessedBiotasInParallel for {character.Name} took {(DateTime.UtcNow - start).TotalMilliseconds:N0} ms, Queue Size: {DatabaseManager.Shard.QueueCount}");

                    // item bounties (2026-12-05): the bounties the character carries with the same terms are folded into stacks
                    // in the database, once per character, before it is made from its possessions (ItemBounties.FoldAtLoad,
                    // which hands back what to make it from - read again after a fold). The login fails, back to character
                    // select, only if the possessions can't be read again after a fold that committed.
                    ItemBounties.FoldAtLoad(character.Id, character.Name, session, offlinePlayer, biotas,
                        possessed => ActionQueue.EnqueueAction(new ActionEventDelegate(ActionType.WorldManager_DoPlayerEnterWorld, () =>
                        {
                            try { DoPlayerEnterWorld(session, fullCharacter, offlinePlayer.Biota, possessed); }
                            finally { ACE.Server.Market.MarketService.EndLogin(character.Id); }
                        }, ActionPriority.High)),
                        () => ActionQueue.EnqueueAction(new ActionEventDelegate(ActionType.WorldManager_PlayerEnterWorld, () =>
                        {
                            ACE.Server.Market.MarketService.EndLogin(character.Id);
                            session.SendCharacterError(Network.Enum.CharacterError.EnterGameGeneric);
                        })));
                });
            });            
        }

        private static void DoPlayerEnterWorld(Session session, Character character, Biota playerBiota, PossessedBiotas possessedBiotas)
        {
            // a session that ended while the login waited (for its possessions, or a bounty fold) gets no player: it was dropped
            // with none, so nothing would ever log one out (CodeRabbit on PR #668)
            if (session.PendingTermination != null)
            {
                log.Info($"DoPlayerEnterWorld: the session for {character.Name} ended while the login waited; not entering");
                return;
            }

            Player player;

            Player.HandleNoLogLandblock(playerBiota, out var playerLoggedInOnNoLogLandblock);

            Rifts.RiftManager.HandleLoginInRiftInstance(playerBiota);

            // Room Assign (2026-09-16): logging in inside a one-player room keeps it only with a claim on it; otherwise the
            // character goes to a free room or its lifestone - before the client ever loads the room.
            var roomAssignLoginMessage = RoomAssignManager.HandleLogin(playerBiota, session.AccessLevel, session.AccountId);

            var stripAdminProperties = false;
            var addAdminProperties = false;
            var addSentinelProperties = false;
            if (ConfigManager.Config.Server.Accounts.OverrideCharacterPermissions)
            {
                if (session.AccessLevel <= AccessLevel.Advocate) // check for elevated characters
                {
                    if (playerBiota.WeenieType == WeenieType.Admin || playerBiota.WeenieType == WeenieType.Sentinel) // Downgrade weenie
                    {
                        character.IsPlussed = false;
                        playerBiota.WeenieType = WeenieType.Creature;
                        stripAdminProperties = true;
                    }
                }
                else if (session.AccessLevel >= AccessLevel.Sentinel && session.AccessLevel <= AccessLevel.Envoy)
                {
                    if (playerBiota.WeenieType == WeenieType.Creature || playerBiota.WeenieType == WeenieType.Admin) // Up/downgrade weenie
                    {
                        character.IsPlussed = true;
                        playerBiota.WeenieType = WeenieType.Sentinel;
                        addSentinelProperties = true;
                    }
                }
                else // Developers and Admins
                {
                    if (playerBiota.WeenieType == WeenieType.Creature || playerBiota.WeenieType == WeenieType.Sentinel) // Up/downgrade weenie
                    {
                        character.IsPlussed = true;
                        playerBiota.WeenieType = WeenieType.Admin;
                        addAdminProperties = true;
                    }
                }
            }

            if (playerBiota.WeenieType == WeenieType.Admin)
                player = new Admin(playerBiota, possessedBiotas.Inventory, possessedBiotas.WieldedItems, character, session);
            else if (playerBiota.WeenieType == WeenieType.Sentinel)
                player = new Sentinel(playerBiota, possessedBiotas.Inventory, possessedBiotas.WieldedItems, character, session);
            else
                player = new Player(playerBiota, possessedBiotas.Inventory, possessedBiotas.WieldedItems, character, session);

            session.SetPlayer(player);

            if (stripAdminProperties) // continue stripping properties
            {
                player.CloakStatus = CloakStatus.Undef;
                player.Attackable = true;
                player.SetProperty(PropertyBool.DamagedByCollisions, true);
                player.AdvocateLevel = null;
                player.ChannelsActive = null;
                player.ChannelsAllowed = null;
                player.Invincible = false;
                player.Cloaked = null;
                player.IgnoreHouseBarriers = false;
                player.IgnorePortalRestrictions = false;
                player.SafeSpellComponents = false;
                player.ReportCollisions = true;

                // A cloak (On or Ghost) saved on the character: walk-through, hidden and half-see-through go with it.
                player.Ethereal = false;
                player.NoDraw = false;
                player.Visibility = false;
                player.Translucency = null;

                player.ChangesDetected = true;
                player.CharacterChangesDetected = true;
            }

            if (addSentinelProperties || addAdminProperties) // continue restoring properties to default
            {
                WorldObject weenie;

                if (addAdminProperties)
                    weenie = Factories.WorldObjectFactory.CreateWorldObject(DatabaseManager.World.GetCachedWeenie("admin"), new ACE.Entity.ObjectGuid(ACE.Entity.ObjectGuid.Invalid.Full));
                else
                    weenie = Factories.WorldObjectFactory.CreateWorldObject(DatabaseManager.World.GetCachedWeenie("sentinel"), new ACE.Entity.ObjectGuid(ACE.Entity.ObjectGuid.Invalid.Full));

                if (weenie != null)
                {
                    player.CloakStatus = CloakStatus.Off;
                    player.Attackable = weenie.Attackable;
                    player.SetProperty(PropertyBool.DamagedByCollisions, false);
                    player.AdvocateLevel = weenie.GetProperty(PropertyInt.AdvocateLevel);
                    player.ChannelsActive = (Channel?)weenie.GetProperty(PropertyInt.ChannelsActive);
                    player.ChannelsAllowed = (Channel?)weenie.GetProperty(PropertyInt.ChannelsAllowed);
                    player.Invincible = false;
                    player.Cloaked = false;


                    player.ChangesDetected = true;
                    player.CharacterChangesDetected = true;
                }
            }

            // If the client is missing a location, we start them off in the starter town they chose
            if (session.Player.Location == null)
            {
                if (session.Player.Instantiation != null)
                    session.Player.Location = new Position(session.Player.Instantiation);
                else
                    session.Player.Location = new Position(0xA9B40019, 84, 7.1f, 94, 0, 0, -0.0784591f, 0.996917f);  // ultimate fallback
            }

            var olthoiPlayerReturnedToLifestone = session.Player.IsOlthoiPlayer && character.TotalLogins >= 1 && session.Player.LoginAtLifestone;
            if (olthoiPlayerReturnedToLifestone)
                session.Player.Location = new Position(session.Player.Sanctuary);

            //explicitly set the varation if the player has one saved in their playerBiota
            var savedLoc = playerBiota.GetPosition(PositionType.Location, new ReaderWriterLockSlim());
            if (savedLoc != null)
            {
                // Variation 0 means the retail base world (ZoneControl + visibility convention), but the
                // landblock/physics caches key 0 and null as SEPARATE instances. Restoring an explicit 0
                // strands the player in an empty parallel copy of the landblock where the base mobs don't
                // exist (presents as invisible/unattackable mobs every login until the save is healed).
                if (savedLoc.Variation == 0)
                {
                    log.Warn($"{session.Player.Name}: saved Location had explicit variation 0 at 0x{savedLoc.Cell:X8}; normalizing to base (null)");
                    session.Player.Location.Variation = null;
                }
                else
                    session.Player.Location.Variation = savedLoc.Variation;
            }
            else
            {
                log.Error($"Saved Player Biota location position does not exist for {session.Player.Name}, variation could not be found and set");
            }

            session.Player.PlayerEnterWorld();

            var success = LandblockManager.AddObject(session.Player, true);
            if (!success)
            {
                // send to lifestone, then the starter town, then the fallback location - the FIRST one the world takes
                // (2026-11-28: a death point at a spot a player cannot be placed at, the same spot the login just failed
                // at, left the player in no landblock at all - every login, for hours). Each try is checked.
                var failedSpots = new List<Position> { new Position(session.Player.Location) };
                var ultimateFallback = new Position(0xA9B40019, 84, 7.1f, 94, 0, 0, -0.0784591f, 0.996917f);
                Position fixLoc = null;

                foreach (var candidate in new[] { session.Player.Sanctuary, session.Player.Instantiation, ultimateFallback })
                {
                    if (candidate == null || failedSpots.Any(f => SameSpot(f, candidate)))
                        continue;

                    log.Error($"WorldManager.DoPlayerEnterWorld: failed to spawn {session.Player.Name} at {failedSpots[^1]}, relocating to {candidate}");

                    session.Player.Location = new Position(candidate);
                    if (LandblockManager.AddObject(session.Player, true))
                    {
                        fixLoc = candidate;
                        break;
                    }
                    failedSpots.Add(new Position(candidate));
                }

                if (fixLoc == null)
                {
                    log.Error($"WorldManager.DoPlayerEnterWorld: {session.Player.Name} could not be placed at the lifestone, the starter town or the fallback location");
                    fixLoc = ultimateFallback;
                }

                var actionChain = new ActionChain();
                actionChain.AddDelaySeconds(5.0f);
                actionChain.AddAction(session.Player, ActionType.Landblock_TeleportPlayerAfterFailureToAdd, () =>
                {
                    if (session != null && session.Player != null)
                        session.Player.Teleport(fixLoc);
                });
                actionChain.EnqueueChain();
            }

            // These warnings are set by DDD_InterrogationResponse
            if ((session.DatWarnCell || session.DatWarnLanguage || session.DatWarnPortal) && ServerConfig.show_dat_warning.Value)
            {
                var msg = ServerConfig.dat_older_warning_msg.Value;
                var chatMsg = new GameMessageSystemChat(msg, ChatMessageType.System);
                session.Network.EnqueueSend(chatMsg);
            }

            var popup_header = ServerConfig.popup_header.Value;
            var popup_motd = ServerConfig.popup_motd.Value;
            var popup_welcome = player.IsOlthoiPlayer ? ServerConfig.popup_welcome_olthoi.Value : ServerConfig.popup_welcome.Value;

            if (character.TotalLogins <= 1)
            {
                if (player.IsOlthoiPlayer)
                    session.Network.EnqueueSend(new GameEventPopupString(session, AppendLines(popup_welcome, popup_motd)));
                else
                    session.Network.EnqueueSend(new GameEventPopupString(session, AppendLines(popup_header, popup_motd, popup_welcome)));
            }
            else if (!string.IsNullOrEmpty(popup_motd))
            {
                session.Network.EnqueueSend(new GameEventPopupString(session, AppendLines(popup_header, popup_motd)));
            }

            var info = "Welcome to Asheron's Call\n  powered by ACEmulator\n\nFor more information on commands supported by this server, type @acehelp\n";
            session.Network.EnqueueSend(new GameMessageSystemChat(info, ChatMessageType.Broadcast));

            var server_motd = ServerConfig.server_motd.Value;
            if (!string.IsNullOrEmpty(server_motd))
                session.Network.EnqueueSend(new GameMessageSystemChat($"{server_motd}\n", ChatMessageType.Broadcast));

            if (olthoiPlayerReturnedToLifestone)
                session.Network.EnqueueSend(new GameMessageSystemChat("You have returned to the Olthoi Queen to serve the hive.", ChatMessageType.Broadcast));
            else if (roomAssignLoginMessage != null)
                session.Network.EnqueueSend(new GameMessageSystemChat(roomAssignLoginMessage, ChatMessageType.Broadcast));
            else if (playerLoggedInOnNoLogLandblock) // see http://acpedia.org/wiki/Mount_Elyrii_Hive
                session.Network.EnqueueSend(new GameMessageSystemChat("The currents of portal space cannot return you from whence you came. Your previous location forbids login.", ChatMessageType.Broadcast));            
        }

        /// <summary>Same cell, layer and point (to a centimetre): trying that spot again would fail the same way.</summary>
        private static bool SameSpot(Position a, Position b)
            => a.Cell == b.Cell
               && VariationManager.NormalizeBase(a.Variation) == VariationManager.NormalizeBase(b.Variation)
               && System.Numerics.Vector3.DistanceSquared(a.Pos, b.Pos) < 0.0001f;

        private static string AppendLines(params string[] lines)
        {
            var result = "";
            foreach (var line in lines)
                if (!string.IsNullOrEmpty(line))
                    result += $"{line}\n";

            return Regex.Replace(result, "\n$", "");
        }

        /// <summary>
        /// ACE allows for multi-threading with thread boundaries based on the "LandblockGroup" concept
        /// The risk of moving the player immediately is that the player may move onto another LandblockGroup, and thus, cross thread boundaries
        /// This will enqueue the work onto WorldManager making the teleport thread safe.
        /// Note that this work will be done on the next tick, not immediately, so be careful about your order of operations.
        /// If you must ensure order, pass your follow up work in with the argument actionToFollowUpWith. That work will be enqueued onto the Player.
        /// </summary>
        public static void ThreadSafeTeleport(Creature creature, Position newPosition, IAction actionToFollowUpWith = null, bool fromPortal = false)
        {
            EnqueueAction(new ActionEventDelegate(ActionType.WorldManager_ThreadSafeTeleport, () =>
            {
                creature.Teleport(newPosition, fromPortal);

                    if (actionToFollowUpWith != null)
                        EnqueueAction(actionToFollowUpWith);
                }));
        }

        public static void EnqueueAction(IAction action)
        {
            ActionQueue.EnqueueAction(action);
        }

        private static readonly RateLimiter updateGameWorldRateLimiter = new RateLimiter(60, TimeSpan.FromSeconds(1));

        /// <summary>
        /// Manages updating all entities on the world.
        ///  - Server-side command-line commands are handled in their own thread.
        ///  - Database I/O is handled in its own thread.
        ///  - Network commands come from their own listener threads, and are queued for each sessions which are then processed here.
        ///  - This thread does the rest of the work!
        /// </summary>
        private static void UpdateWorld()
        {
            log.DebugFormat("Starting UpdateWorld thread");

            WorldActive = true;
            var worldTickTimer = new Stopwatch();
            // Normal ticks should complete in under 100ms. Log warning if tick exceeds 10s as it indicates
            // potential performance issues (high load, slow database, or blocking operations).
            var slowTickThreshold = TimeSpan.FromSeconds(10);
            // If a tick takes 30+ seconds, it's likely a hang scenario (deadlock, infinite loop, or thread exhaustion).
            // This helps identify the root cause of server freezes by logging before complete hang occurs.
            var hangDetectionThreshold = TimeSpan.FromSeconds(30);

            while (!pendingWorldStop)
            {
                /*
                When it comes to thread safety for Landblocks and WorldObjects, ACE makes the following assumptions:

                 * Inbound ClientMessages and GameActions are handled on the main UpdateWorld thread.
                   - These actions may load Landblocks and modify other WorldObjects safely.

                 * PlayerEnterWorld queue is run on the main UpdateWorld thread.
                   - These actions may load Landblocks and modify other WorldObjects safely.

                 * Landblock Groups (calculated by LandblockManager) can be processed in parallel.

                 * Adjacent Landblocks will always be run on the same thread.

                 * Non-adjacent landblocks might be run on different threads.
                   - If two non-adjacent landblocks both touch the same landblock, and that landblock is active, they will be run on the same thread.

                 * Database results are returned from a task spawned in SerializedShardDatabase (via callback).
                   - Minimal processing should be done from the callback. Return as quickly as possible to let the database thread do database work.
                   - The processing of these results should be queued to an ActionQueue

                 * The only cases where it's acceptable for to create a new Task, Thread or Parallel loop are the following:
                   - Every scenario must be one where you don't care about breaking ACE
                   - DeveloperCommand Handlers
                */

                worldTickTimer.Restart();

                ServerPerformanceMonitor.RestartEvent(ServerPerformanceMonitor.MonitorType.PlayerManager_Tick);
                PlayerManager.Tick();
                ServerPerformanceMonitor.RegisterEventEnd(ServerPerformanceMonitor.MonitorType.PlayerManager_Tick);

                ServerPerformanceMonitor.RestartEvent(ServerPerformanceMonitor.MonitorType.NetworkManager_InboundClientMessageQueueRun);
                NetworkManager.InboundMessageQueue.RunActions();
                ServerPerformanceMonitor.RegisterEventEnd(ServerPerformanceMonitor.MonitorType.NetworkManager_InboundClientMessageQueueRun);

                // This will consist of PlayerEnterWorld actions, as well as other game world actions that require thread safety
                ServerPerformanceMonitor.RestartEvent(ServerPerformanceMonitor.MonitorType.actionQueue_RunActions);
                ActionQueue.RunActions();
                ServerPerformanceMonitor.RegisterEventEnd(ServerPerformanceMonitor.MonitorType.actionQueue_RunActions);

                ServerPerformanceMonitor.RestartEvent(ServerPerformanceMonitor.MonitorType.DelayManager_RunActions);
                DelayManager.RunActions();
                ServerPerformanceMonitor.RegisterEventEnd(ServerPerformanceMonitor.MonitorType.DelayManager_RunActions);

                ServerPerformanceMonitor.RestartEvent(ServerPerformanceMonitor.MonitorType.UpdateGameWorld);
                var gameWorldUpdated = UpdateGameWorld();
                ServerPerformanceMonitor.RegisterEventEnd(ServerPerformanceMonitor.MonitorType.UpdateGameWorld);

                int sessionCount = 0;
                try
                {
                    ServerPerformanceMonitor.RestartEvent(ServerPerformanceMonitor.MonitorType.NetworkManager_DoSessionWork);
                    sessionCount = NetworkManager.DoSessionWork();
                }
                catch (Exception ex)
                {
                    log.Error("Exception in NetworkManager.DoSessionWork", ex);
                }
                finally
                {
                    ServerPerformanceMonitor.RegisterEventEnd(ServerPerformanceMonitor.MonitorType.NetworkManager_DoSessionWork);
                }
                
                

                ServerPerformanceMonitor.Tick();

                // We only relax the CPU if our game world is able to update at the target rate.
                // We do not sleep if our game world just updated. This is to prevent the scenario where our game world can't keep up. We don't want to add further delays.
                // If our game world is able to keep up, it will not be updated on most ticks. It's on those ticks (between updates) that we will relax the CPU.
                if (!gameWorldUpdated)
                {
                    var maxSessions = ConfigManager.Config.Server.Network.MaximumAllowedSessions;
                    if (sessionCount > maxSessions * 80 / 100)
                        Thread.Sleep(5);
                    else
                        Thread.Sleep(sessionCount == 0 ? 10 : 1);
                }

                // Capture tick duration before updating PortalYearTicks for accurate measurement
                var tickDuration = worldTickTimer.Elapsed;
                Timers.PortalYearTicks += tickDuration.TotalSeconds;

                // Log slow ticks to help diagnose hangs
                if (tickDuration > hangDetectionThreshold)
                {
                    log.Error($"UpdateWorld tick took {tickDuration.TotalSeconds:F2}s - possible hang detected!");
                }
                else if (tickDuration > slowTickThreshold)
                {
                    log.Warn($"UpdateWorld tick took {tickDuration.TotalSeconds:F2}s - slower than expected");
                }
            }

            // World has finished operations and concedes the thread to garbage collection
            WorldActive = false;
        }

        /// <summary>
        /// Projected to run at a reasonable rate for gameplay (30-60fps)
        /// </summary>
        /// <summary>Runs one subsystem tick; an exception is logged and swallowed so it can never take the world thread down.</summary>
        private static void SafeTick(string name, Action tick)
        {
            try { tick(); }
            catch (Exception ex) { log.Error($"[WorldManager] {name} threw: {ex}"); }
        }

        public static bool UpdateGameWorld()
        {
            if (updateGameWorldRateLimiter.GetSecondsToWaitBeforeNextEvent() > 0)
                return false;

            updateGameWorldRateLimiter.RegisterEvent();

            ServerPerformanceMonitor.RestartCumulativeEvents();
            ServerPerformanceMonitor.RestartEvent(ServerPerformanceMonitor.MonitorType.UpdateGameWorld_Entire);

            LandblockManager.Tick(Timers.PortalYearTicks);

            HouseManager.Tick();

            PowerballManager.Tick();

            SafeTick("ZoneControlCommands.PushTick", ACE.Server.Command.Handlers.ZoneControlCommands.PushTick);
            SafeTick("WeaponScalingCommands.PushTick", ACE.Server.Command.Handlers.WeaponScalingCommands.PushTick);
            SafeTick("RiftManager.Tick", Rifts.RiftManager.Tick);
            SafeTick("CommunityGoalManager.Tick", CommunityGoals.CommunityGoalManager.Tick);
            SafeTick("BonusManager.Tick", Bonuses.BonusManager.Tick);

            ServerPerformanceMonitor.RegisterEventEnd(ServerPerformanceMonitor.MonitorType.UpdateGameWorld_Entire);
            ServerPerformanceMonitor.RegisterCumulativeEvents();

            return true;
        }

        /// <summary>
        /// Function to begin ending the operations inside of an active world.
        /// </summary>
        public static void StopWorld() { pendingWorldStop = true; }
        
        private static void SendLoginBlockDiscordAlert(string characterName, double timeWaiting)
        {
            var now = DateTime.UtcNow;
            
            if ((now - lastLoginBlockAlert).TotalMinutes >= 1)
                loginBlockAlertsThisMinute = 0;
            
            var maxAlerts = ServerConfig.login_block_discord_max_alerts_per_minute.Value;
            if (maxAlerts <= 0 || loginBlockAlertsThisMinute >= maxAlerts)
                return;
            
            if (ACE.Server.Managers.ServerConfig.discord_performance_level.Value < (long)ACE.Common.DiscordLogLevel.Info || 
                ConfigManager.Config.Chat.PerformanceAlertsChannelId <= 0)
                return;
            
            try
            {
                var msg = $"⚠️ **LOGIN DELAYED**: `{characterName}` tried to login during save (pending {timeWaiting:N0}ms). Delayed 2s to prevent item loss.";
                
                DiscordChatManager.SendDiscordMessage("ITEM LOSS PREVENTION", msg, 
                    ConfigManager.Config.Chat.PerformanceAlertsChannelId);
                
                loginBlockAlertsThisMinute++;
                lastLoginBlockAlert = now;
            }
            catch (Exception ex)
            {
                log.Error($"Failed to send login block alert to Discord: {ex.Message}");
            }
        }
    }
}
