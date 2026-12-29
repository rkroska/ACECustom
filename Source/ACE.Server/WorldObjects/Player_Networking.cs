using System;
using System.Linq;

using ACE.Common;
using ACE.Database.Models.Shard;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Managers;
using ACE.Server.Network.Enum;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Network.Sequence;
using ACE.Server.Network.Structure;

namespace ACE.Server.WorldObjects
{
    partial class Player
    {
        public void PlayerEnterWorld()
        {
            PlayerManager.SwitchPlayerFromOfflineToOnline(this);
            Teleporting = true;

            // Never log in inside a Jail Escape trial copy (0x00C0 variations 2-10): trials live in memory only, so
            // after a restart the copy is empty and its exit portal does nothing. Still jailed goes to the jail
            // spawn; otherwise to the release spot in the jail, free to walk out.
            if (IsJailEscapeChamber(Location) && !JailEscapeActive)
            {
                Location = IsInJail() ? GetJailTeleportLocationSafe() : GetJailReleaseLocation();
            }

            // A mule runs at top speed (Player.EnsureMuleRun; the player description below carries the skill)
            EnsureMuleRun(send: false);

            // A new character's recalls are locked until it walks out of the Training Academy. A mule made by the academy
            // crystal never does (it logs out in there), so its lock ends here: a mule may recall to its house. Where any other
            // recall may take a mule is up to MuleMayBeAt. Also frees the mules made before this.
            if (IsTravelLockedMule && RecallsDisabled)
                RecallsDisabled = false;

            // A mule logs in where mules may be (Player.MuleMayBeAt): one left just outside the Linvak Extas camp starts at
            // its drop spot, one left anywhere else in the Marketplace (Player.MuleFallbackFor, as the travel check)
            if (IsTravelLockedMule && !MuleMayBeAt(Location, atLogin: true))
            {
                var muleStart = MuleFallbackFor(Location, out var fallbackLine);
                var muleLine = fallbackLine == MuleCampLine ? MuleCampLine : MuleTravelLine + " You start in the Marketplace.";
                Location = new Position(muleStart);

                var muleMoveChain = new ActionChain();
                muleMoveChain.AddDelaySeconds(5.0f);
                muleMoveChain.AddAction(this, ActionType.PlayerNetworking_EnqueueSend, () =>
                    Session?.Network.EnqueueSend(new GameMessageSystemChat(muleLine, ChatMessageType.Broadcast)));
                muleMoveChain.EnqueueChain();
            }

            // Log character login to char_tracker table
            CharacterTracker.LogCharacterLogin(this);

            // Save the the LoginTimestamp
            var lastLoginTimestamp = Time.GetUnixTime();

            LoginTimestamp = lastLoginTimestamp;
            LastTeleportStartTimestamp = lastLoginTimestamp;

            Character.LastLoginTimestamp = lastLoginTimestamp;
            Character.TotalLogins++;
            CharacterChangesDetected = true;

            Sequences.SetSequence(SequenceType.ObjectInstance, new UShortSequence((ushort)Character.TotalLogins));

            if (BarberActive)
                BarberActive = false;

            if (AllegianceNode != null)
                AllegianceRank = (int)AllegianceNode.Rank;
            else
                AllegianceRank = null;

            if (!Account15Days)
            {
                var accountAge = DateTime.UtcNow - Account.CreateTime;

                if (accountAge.TotalDays >= 15)
                    Account15Days = true;

                ManageAccount15Days_HousePurchaseTimestamp();

                if (!Account15Days && IsOlthoiPlayer)
                    Session.Network.EnqueueSend(new GameMessageSystemChat("You may not leave Olthoi Island until your account and this character have been active on this game world for 15 days.", ChatMessageType.Broadcast));
            }

            if (PlayerKillerStatus == PlayerKillerStatus.PKLite && !ServerConfig.pkl_server.Value)
            {
                PlayerKillerStatus = PlayerKillerStatus.NPK;

                var actionChain = new ActionChain();
                actionChain.AddDelaySeconds(3.0f);
                actionChain.AddAction(this, ActionType.PlayerNetworking_EnqueueSend, () =>
                {
                    Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.YouAreNonPKAgain));
                });
                actionChain.EnqueueChain();
            }

            HandlePreOrderItems();

            // unassigned XP saved past the cap (Player_Xp): fill the balance before the description goes out, so the client
            // never starts on a low balance with XP saved behind it (after an admin repair, or a /ungod that restored one)
            RefillAvailableXpFromOverflow(false);

            // item bounties (Bounty Ledger rework 2026-11-12): the bounties a player carries get the current use (on the Bounty
            // Ledger), the Bounty Tracker's stored display is brought to the current format, and a player with bounties but no
            // ledger is given one - here, before SendSelf tells the client about the character and its pack (it keeps an
            // item's ItemUseable from that first look)
            ItemBounties.OnLogin(this);

            // the Triune retire (2026-11-22): the one-time move of the retired counters onto the augmentations, the gem renames
            // and the hunting numbers - before the description goes out, so the hunting numbers it carries match the moved counts
            ACE.Server.Managers.ZoneControl.AugMove.OnLogin(this);

            // Account Vault: one more pack slot in what the client is told (VaultManager.Slot)
            HasStorageSlot = VaultManager.SlotAvailable(this);

            // SendSelf will trigger the entrance into portal space
            SendSelf();
            MarkPortalSpaceEntered();

            // A cloak survives a relog and a server boot: Sentinel.InitPhysicsObj rebuilds the hiding from other people
            // from CloakStatus (On and Ghost alike) when the character enters the world. What does NOT come back is what
            // YOUR client was told to draw - so Ghost returned fully invisible to itself (owner 2026-09-22). Re-send that,
            // once the client has settled.
            if (CloakStatus == CloakStatus.On || CloakStatus == CloakStatus.Ghost)
            {
                var cloakChain = new ActionChain();
                cloakChain.AddDelaySeconds(1.0);
                cloakChain.AddAction(this, ActionType.Player_CloakSelfViewAtLogin, ApplyCloakSelfView);
                cloakChain.EnqueueChain();
            }

            // Update or override certain properties sent to client.

            // bugged: do not send this here, or else a freshly loaded acclient will overrwrite the values
            // wait until first enter world is completed

            //SendPropertyUpdatesAndOverrides();

            if (ServerConfig.use_turbine_chat.Value)
            {
                // Init the client with the chat channel ID's, and then notify the player that they've joined the associated channels.
                Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.TurbineChatIsEnabled));

                if (IsOlthoiPlayer)
                {
                    JoinTurbineChatChannel("Olthoi");
                }
                else
                {
                    if (GetCharacterOption(CharacterOption.ListenToAllegianceChat) && Allegiance != null)
                        JoinTurbineChatChannel("Allegiance");
                    if (GetCharacterOption(CharacterOption.ListenToGeneralChat))
                        JoinTurbineChatChannel("General");
                    if (GetCharacterOption(CharacterOption.ListenToTradeChat))
                        JoinTurbineChatChannel("Trade");
                    if (GetCharacterOption(CharacterOption.ListenToLFGChat))
                        JoinTurbineChatChannel("LFG");
                    if (GetCharacterOption(CharacterOption.ListenToRoleplayChat))
                        JoinTurbineChatChannel("Roleplay");
                    if (GetCharacterOption(CharacterOption.ListenToSocietyChat) && Society != FactionBits.None)
                        JoinTurbineChatChannel("Society");
                }
            }

            // check if vassals earned XP while offline
            HandleAllegianceOnLogin();
            HandleHouseOnLogin();

            // staff replies to this account's portal bug reports that nobody has opened yet
            ACE.Server.Web.PortalFeedbackNotices.OnLogin(this);

            if (ConfigManager.Config.PatchNotes?.MotdEnabled == true)
            {
                var patchNotesMotdChain = new ActionChain();
                patchNotesMotdChain.AddDelaySeconds(5.0f);
                patchNotesMotdChain.AddAction(this, ActionType.PlayerNetworking_EnqueueSend, () =>
                {
                    PatchNotesManager.SendMotdToPlayer(this);
                });
                patchNotesMotdChain.EnqueueChain();
            }

            // retail appeared to send the squelch list very early,
            // even before the CreatePlayer, but doing it here
            if (SquelchManager.HasSquelches)
                SquelchManager.SendSquelchDB();
            try
            {
                AuditItemSpells();
                AuditEquippedItems();
            }
            catch (Exception x)
            {
                log.Error($"Error occurred during audit: {x}");
            }

            //HandleMissingXp();
            //HandleSkillCreditRefund();
            //HandleSkillTemplesReset();
            //HandleSkillSpecCreditRefund();
            //HandleFreeSkillResetRenewal();
            HandleFreeAttributeResetRenewal();
            //HandleFreeMasteryResetRenewal();

            //HandleDBUpdates();

            if (ServerManager.ShutdownInitiated)
            {
                var actionChain = new ActionChain();
                actionChain.AddDelaySeconds(10.0f);
                actionChain.AddAction(this, ActionType.PlayerNetworking_SendShutdownMessage, () =>
                {
                    SendMessage(ServerManager.ShutdownNoticeText(), ChatMessageType.WorldBroadcast);
                });
                actionChain.EnqueueChain();
            }

            ValidateAbilityCharms();

            // QB Deeds: save the QB, then put the Deeds buffs back to exactly the reached tiers (after AuditItemSpells above)
            RefreshDeeds(login: true);

            log.Debug($"[LOGIN] Account {Account.AccountName} entered the world with character {Name} (0x{Guid}) at {DateTime.Now}.");
        }

        public void SendTurbineChatChannels(bool breakAllegiance = false)
        {
            var allegianceChannel = Allegiance != null && !breakAllegiance ? Allegiance.Biota.Id : 0u;

            var societyChannel = Society switch
            {
                FactionBits.CelestialHand => TurbineChatChannel.SocietyCelestialHand,
                FactionBits.EldrytchWeb => TurbineChatChannel.SocietyEldrytchWeb,
                FactionBits.RadiantBlood => TurbineChatChannel.SocietyRadiantBlood,
                _ => 0u
            };

            Session.Network.EnqueueSend(new GameEventSetTurbineChatChannels(Session, allegianceChannel, societyChannel));
        }

        public void JoinTurbineChatChannel(string channelName)
        {
            if (channelName == "Allegiance" && Allegiance == null)
                return;
            else if (channelName == "Society")
            {
                if (Society == FactionBits.None)
                    return;

                channelName = Society switch
                {
                    FactionBits.CelestialHand => "Celestial Hand",
                    FactionBits.EldrytchWeb => "Eldrytch Web",
                    FactionBits.RadiantBlood => "Radiant Blood",
                    _ => channelName
                };
            }
            else if (channelName == "Olthoi" && (!IsOlthoiPlayer || !IsAdmin))
                return;
            else if (IsOlthoiPlayer && !IsAdmin && channelName != "Olthoi")
                return;

            Session.Network.EnqueueSend(new GameEventWeenieErrorWithString(Session, WeenieErrorWithString.YouHaveEnteredThe_Channel, channelName));

            SendTurbineChatChannels();
        }

        public void LeaveTurbineChatChannel(string channelName, bool breakAllegiance = false)
        {
            if (channelName == "Allegiance" && !breakAllegiance && Allegiance == null)
                return;
            else if (channelName == "Society")
            {
                if (Society == FactionBits.None)
                    return;

                channelName = Society switch
                {
                    FactionBits.CelestialHand => "Celestial Hand",
                    FactionBits.EldrytchWeb => "Eldrytch Web",
                    FactionBits.RadiantBlood => "Radiant Blood",
                    _ => channelName
                };
            }
            else if (channelName == "Olthoi" && (!IsOlthoiPlayer || !IsAdmin))
                return;
            else if (IsOlthoiPlayer && !IsAdmin && channelName != "Olthoi")
                return;

            Session.Network.EnqueueSend(new GameEventWeenieErrorWithString(Session, WeenieErrorWithString.YouHaveLeftThe_Channel, channelName));

            SendTurbineChatChannels(breakAllegiance);
        }

        private void SendSelf()
        {
            var player = new GameEventPlayerDescription(Session);
            var title = new GameEventCharacterTitle(Session);
            var friends = new GameEventFriendsListUpdate(Session);

            Session.Network.EnqueueSend(player, title, friends);

            // the description rebuilt the client's enchantment list without the T11+ gear-line display entries: send them again
            SyncZcGearDisplay(clientListReset: true);

            // Player objects don't get a placement
            Placement = null;
            // A Ghost draws itself: changenodraw strips NoDraw and Cloaked from the serialized state so you DRAW.
            // At FULL opacity, on purpose (review 2026-09-24, CodeRabbit #533): opacity is baked into the physics
            // description here and nothing can change it on an already-drawn self without carrying the public game data
            // that breaks the client's own player state (tried 2026-09-22). Half opacity at login therefore could not be
            // matched when Ghost is turned on mid-session - and outlived a decloak until the next relog. Full opacity is
            // the one state every path can keep. Nothing here changes what anyone ELSE receives: while cloaked, nobody
            // else holds this object at all.
            var ghost = CloakStatus == CloakStatus.Ghost;
            Session.Network.EnqueueSend(new GameMessagePlayerCreate(Guid),
                                        new GameMessageCreateObject(this, adminvision: false, adminnodraw: ghost));
            try
            {
                SendInventoryAndWieldedItems();

                SendContractTrackerTable();
            }
            catch (Exception x)
            {
                log.Error($"Error occurred during SendSelf: {x}, player: {this.Name}");
            }

        }

        public void SendPropertyUpdatesAndOverrides()
        {
            if (!ServerConfig.require_spell_comps.Value)
                Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyBool(this, PropertyBool.SpellComponentsRequired, false));
        }

        /// <summary>
        /// This method iterates through your main pack, any packs and finds all the items contained
        /// It also iterates over your wielded items - it sends create object messages needed by the login process
        /// it is called from SendSelf as part of the login message traffic.   Og II
        /// Refactored to use ActionChain for pagination to prevent packet floods.
        /// </summary>
        public void SendInventoryAndWieldedItems()
        {
            var actionChain = new ActionChain();
            int itemCount = 0;
            int batchSize = 25;
            float batchDelay = 0.1f;
            int equippedCount = EquippedObjects.Values.Count;
            int topLevelInvCount = Inventory.Values.Count;
            int containerCount = Inventory.Values.Count(i => i is Container);

            log.Debug($"[INVENTORY] {Name} (0x{Guid}) SendInventoryAndWieldedItems starting: " +
                $"{equippedCount} equipped, {topLevelInvCount} top-level inventory ({containerCount} containers), " +
                $"batchSize={batchSize}, batchDelay={batchDelay}s");

            // 1. Equipped Items (Priority: Immediate, send first)
            foreach (var item in EquippedObjects.Values)
            {
                actionChain.AddAction(this, ActionType.PlayerNetworking_EnqueueSend, () =>
                {
                    if (Session?.Network == null) return;
                    item.Wielder = this;
                    Session.Network.EnqueueSend(new GameMessageCreateObject(item));
                });
                itemCount++;
            }

            // 2. Inventory Items
            foreach (var item in Inventory.Values)
            {
                // Batching check
                if (itemCount > 0 && itemCount % batchSize == 0)
                    actionChain.AddDelaySeconds(batchDelay);

                actionChain.AddAction(this, ActionType.PlayerNetworking_EnqueueSend, () =>
                {
                    if (Session?.Network == null) return;
                    Session.Network.EnqueueSend(new GameMessageCreateObject(item));
                });
                itemCount++;

                // Container contents
                if (item is Container container)
                {
                    actionChain.AddAction(this, ActionType.PlayerNetworking_EnqueueSend, () =>
                    {
                        if (Session?.Network == null) return;
                        Session.Network.EnqueueSend(new GameEventViewContents(Session, container));
                    });

                    foreach (var itemsInContainer in container.Inventory.Values)
                    {
                        // Batching check
                        if (itemCount > 0 && itemCount % batchSize == 0)
                            actionChain.AddDelaySeconds(batchDelay);

                        actionChain.AddAction(this, ActionType.PlayerNetworking_EnqueueSend, () =>
                        {
                            if (Session?.Network == null) return;
                            Session.Network.EnqueueSend(new GameMessageCreateObject(itemsInContainer));
                        });
                        itemCount++;
                    }
                }
            }

            // Account Vault: the storage slot, after the player's own packs
            actionChain.AddAction(this, ActionType.Vault_Page, () =>
            {
                if (Session?.Network == null) return;
                VaultManager.SendSlot(this);
            });

            int totalBatches = (itemCount + batchSize - 1) / batchSize;
            log.Debug($"[INVENTORY] {Name} (0x{Guid}) SendInventoryAndWieldedItems queued: " +
                $"{itemCount} total items across ~{totalBatches} batches (~{totalBatches * batchDelay:F1}s total delay)");

            actionChain.EnqueueChain();
        }

        public void SendContractTrackerTable()
        {
            if (Character.GetContractsCount(CharacterDatabaseLock) > 0)
                Session.Network.EnqueueSend(new GameEventSendClientContractTrackerTable(Session));
        }

        /// <summary>
        /// Will send out GameEventFriendsListUpdate packets to everyone online that has this player as a friend.
        /// </summary>
        public void SendFriendStatusUpdates()
        {
            var inverseFriends = PlayerManager.GetOnlineInverseFriends(Guid);

            foreach (var friend in inverseFriends)
            {
                var playerFriend = new CharacterPropertiesFriendList { CharacterId = friend.Guid.Full, FriendId = Guid.Full };
                friend.Session.Network.EnqueueSend(new GameEventFriendsListUpdate(friend.Session, GameEventFriendsListUpdate.FriendsUpdateTypeFlag.FriendStatusChanged, playerFriend, true, !GetAppearOffline()));
            }
        }

        /// <summary>
        /// Will send out GameEventFriendsListUpdate packets to everyone online that has this player as a friend.
        /// </summary>
        public void SendFriendStatusUpdates(bool onlineStatus)
        {
            var inverseFriends = PlayerManager.GetOnlineInverseFriends(Guid);

            foreach (var friend in inverseFriends)
            {
                var playerFriend = new CharacterPropertiesFriendList { CharacterId = friend.Guid.Full, FriendId = Guid.Full };
                friend.Session.Network.EnqueueSend(new GameEventFriendsListUpdate(friend.Session, GameEventFriendsListUpdate.FriendsUpdateTypeFlag.FriendStatusChanged, playerFriend, true, onlineStatus));
            }
        }


        /// <summary>
        /// Records where the client thinks we are, for use by physics engine later
        /// </summary>
        public void SetRequestedLocation(Position pos, bool broadcast = true)
        {
            RequestedLocation = pos;
            RequestedLocationBroadcast = broadcast;
        }

        public MotionCommand LastSoulEmote;
        public DateTime LastSoulEmoteEndTime;

        /// <summary>
        /// UTC time of this player's most recent dance emote. Breeding requires both partners to have
        /// danced within pet_breeding_dance_sync_seconds of each other.
        /// </summary>
        public DateTime LastDanceTime;

        public void BroadcastMovement(MoveToState moveToState)
        {
            var state = moveToState.RawMotionState;

            // update current style
            if ((state.Flags & RawMotionFlags.CurrentStyle) != 0)
            {
                // this lowercase stance field in Player doesn't really seem to be used anywhere
                stance = state.CurrentStyle;
            }

            // update CurrentMotionState here for substates?
            if ((state.Flags & RawMotionFlags.ForwardCommand) != 0)
            {
                if (((uint)state.ForwardCommand & (uint)CommandMask.SubState) != 0)
                    CurrentMotionState.SetForwardCommand(state.ForwardCommand);
            }
            else
                CurrentMotionState.SetForwardCommand(MotionCommand.Ready);

            if (state.Commands?.Count > 0)
            {
                if (((uint)state.Commands[0].MotionCommand & (uint)CommandMask.SubState) != 0)
                    CurrentMotionState.SetForwardCommand(state.Commands[0].MotionCommand);
            }

            if (state.HasSoulEmote(true))
            {
                // prevent soul emote spam / bug where client sends multiples
                var soulEmote = state.Commands?.Count > 0 ? state.Commands[0].MotionCommand : state.ForwardCommand;
                if (soulEmote == LastSoulEmote && DateTime.UtcNow < LastSoulEmoteEndTime)
                {
                    // DrudgeDanceState can arrive as the ForwardCommand with no Commands list at all;
                    // this used to throw a NullReferenceException on every repeated dance.
                    state.Commands?.Clear();
                    state.CommandListLength = 0;
                }
                else
                {
                    var animLength = Physics.Animation.MotionTable.GetAnimationLength(MotionTableId, CurrentMotionState.Stance, soulEmote, state.Commands?.Count > 0 ? state.Commands[0].Speed : 1.0f);

                    LastSoulEmote = soulEmote;
                    LastSoulEmoteEndTime = DateTime.UtcNow + TimeSpan.FromSeconds(animLength);

                    if (soulEmote == MotionCommand.DrudgeDance || soulEmote == MotionCommand.DrudgeDanceState)
                    {
                        if (DateTime.UtcNow - LastDanceTime >= TimeSpan.FromSeconds(2))
                        {
                            LastDanceTime = DateTime.UtcNow;
                            PetDevice.CheckMultiplayerBreeding(this, $"MotionCommand: {soulEmote}");
                        }
                    }
                }
            }

            var movementData = new MovementData(this, moveToState);

            // copy some fields to CurrentMotionState?
            // this is a mess, fix this whole architecture.
            CurrentMotionState.MotionState.ForwardCommand = movementData.Invalid.State.ForwardCommand;
            CurrentMotionState.MotionState.ForwardSpeed = movementData.Invalid.State.ForwardSpeed;
            CurrentMotionState.MotionState.TurnCommand = movementData.Invalid.State.TurnCommand;
            CurrentMotionState.MotionState.TurnSpeed = movementData.Invalid.State.TurnSpeed;
            CurrentMotionState.MotionState.SidestepCommand = movementData.Invalid.State.SidestepCommand;
            CurrentMotionState.MotionState.SidestepSpeed = movementData.Invalid.State.SidestepSpeed;

            var movementEvent = new GameMessageUpdateMotion(this, movementData);
            EnqueueBroadcast(true, movementEvent);    // shouldn't need to go to originating player?

            // TODO: use real motion / animation system from physics
            //CurrentMotionCommand = movementData.Invalid.State.ForwardCommand;
            CurrentMovementData = movementData;
        }

        private EnvironChangeType? currentFogColor;

        /// <summary>
        /// Updates the player's current fog color and sends an environment change update to the client.
        /// Respects global fog override if active.
        /// </summary>
        public void SetFogColor(EnvironChangeType fogColor)
        {
            if (fogColor == EnvironChangeType.Clear && !currentFogColor.HasValue)
                return;                

            if (LandblockManager.GlobalFogColor.HasValue && currentFogColor != fogColor)
            {
                currentFogColor = LandblockManager.GlobalFogColor;
                SendEnvironChange(currentFogColor.Value);
            }
            else if (currentFogColor != fogColor)
            {
                currentFogColor = fogColor;
                SendEnvironChange(currentFogColor.Value);
            }

            if (currentFogColor == EnvironChangeType.Clear)
                currentFogColor = null;
        }

        /// <summary>
        /// Handles fog logic before teleporting. 
        /// Returns true if the teleport was intercepted and delayed to clear fog.
        /// Returns false if teleport should proceed immediately.
        /// </summary>
        public bool HandleFogBeforeTeleport(Position dest)
        {
            // Check currentFogColor set for player. If LandblockManager.GlobalFogColor is set, don't bother checking, dungeons didn't clear like this on retail worlds.
            // if not clear, reset to clear before portaling in case portaling to dungeon (no current way to fast check unloaded landblock for IsDungeon or current FogColor)
            // client doesn't respond to any change inside dungeons, and only queues for change if in dungeon, executing change upon next teleport
            // so if we delay teleport long enough to ensure clear arrives before teleport, we don't get fog carrying over into dungeon.

            if (currentFogColor.HasValue && currentFogColor != EnvironChangeType.Clear && !LandblockManager.GlobalFogColor.HasValue)
            {
                var delayTeleport = new ActionChain();
                delayTeleport.AddAction(this, ActionType.PlayerLocation_ClearFogColor, () => SetFogColor(EnvironChangeType.Clear));
                delayTeleport.AddDelaySeconds(1);
                delayTeleport.AddAction(this, ActionType.WorldManager_ThreadSafeTeleport, () => WorldManager.ThreadSafeTeleport(this, dest));
                delayTeleport.EnqueueChain();
                return true;
            }
            return false;
        }

        public void SendEnvironChange(EnvironChangeType environChangeType)
        {
            Session.Network.EnqueueSend(new GameMessageAdminEnvirons(Session, environChangeType));
        }

        public void SetPlayerKillerStatus(PlayerKillerStatus playerKillerStatus, bool broadcast = false)
        {
            switch (playerKillerStatus)
            {
                case PlayerKillerStatus.NPK:
                case PlayerKillerStatus.PK:
                case PlayerKillerStatus.PKLite:
                    PlayerKillerStatus = PlayerKillerStatus.NPK;
                    MinimumTimeSincePk = 0;
                    break;
                case PlayerKillerStatus.Free:
                    PlayerKillerStatus = PlayerKillerStatus.Free;
                    break;
            }

            if (broadcast)
                EnqueueBroadcast(new GameMessagePublicUpdatePropertyInt(this, PropertyInt.PlayerKillerStatus, (int)PlayerKillerStatus));
        }

        public void SendWeenieError(WeenieError error)
        {
            Session.Network.EnqueueSend(new GameEventWeenieError(Session, error));
        }

        public void SendWeenieErrorWithString(WeenieErrorWithString error, string str)
        {
            Session.Network.EnqueueSend(new GameEventWeenieErrorWithString(Session, error, str));
        }

        public void SendTransientError(string msg)
        {
            Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, msg));
        }

        public void HandleActionSetAFKMode(bool afkStatus)
        {
            IsAfk = afkStatus;

            Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyBool(this, PropertyBool.Afk, IsAfk));
        }

        public static string DefaultAFKMessage => "I am currently away from the keyboard."; // client default (/afk msg)

        public void HandleActionSetAFKMessage(string afkMessage)
        {
            if (string.IsNullOrWhiteSpace(afkMessage))
                afkMessage = DefaultAFKMessage; // client default

            AfkMessage = afkMessage;
        }

        public void HandlePreOrderItems()
        {
            var subscriptionStatus = (SubscriptionStatus)ServerConfig.default_subscription_level.Value;

            string status;
            bool success;
            switch (subscriptionStatus)
            {
                default:
                    status = "purchasing";
                    success = TryCreatePreOrderItem(PropertyBool.ActdReceivedItems, ACE.Entity.Enum.WeenieClassName.W_GEMACTDPURCHASEREWARDARMOR_CLASS);
                    break;
                case SubscriptionStatus.ThroneOfDestiny_Preordered:
                    status = "pre-ordering";
                    TryCreatePreOrderItem(PropertyBool.ActdReceivedItems, ACE.Entity.Enum.WeenieClassName.W_GEMACTDPURCHASEREWARDARMOR_CLASS); // pcaps show this actually didn't occur on retail. odd
                    success = TryCreatePreOrderItem(PropertyBool.ActdPreorderReceivedItems, ACE.Entity.Enum.WeenieClassName.W_GEMACTDPURCHASEREWARDHEALTH_CLASS);
                    break;
            }

            var msg = $"Thank you for {status} the Throne of Destiny expansion! A special gift has been placed in your backpack.";

            if (ServerConfig.show_first_login_gift.Value && success)
                Session.Network.EnqueueSend(new GameMessageSystemChat(msg, ChatMessageType.Magic));

            AccountRequirements = subscriptionStatus;
        }

        private bool TryCreatePreOrderItem(PropertyBool propertyBool, WeenieClassName weenieClassName)
        {
            var rcvdBlackmoorsFavor = GetProperty(propertyBool) ?? false;
            if (!rcvdBlackmoorsFavor)
            {
                if (GetInventoryItemsOfWCID((uint)weenieClassName).Count == 0)
                {
                    var cachedWeenie = Database.DatabaseManager.World.GetCachedWeenie((uint)weenieClassName);
                    if (cachedWeenie == null)
                        return false;

                    var wo = Factories.WorldObjectFactory.CreateNewWorldObject(cachedWeenie);
                    if (wo == null)
                        return false;

                    if (TryAddToInventory(wo))
                    {
                        SetProperty(propertyBool, true);
                        return true;
                    }
                }
                else
                    SetProperty(propertyBool, true); // already had the item, set the property to reflect item was received
            }

            return false;
        }
    }
}
