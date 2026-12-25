using System;
using System.Collections.Generic;
using System.Numerics;
using System.Linq;

using log4net;

using ACE.Common;
using ACE.Database;
using ACE.Database.Models.Auth;
using ACE.DatLoader;
using ACE.DatLoader.FileTypes;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Managers;
using ACE.Server.Network;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Network.Sequence;
using ACE.Server.Network.Structure;
using ACE.Server.Physics;
using ACE.Server.Physics.Animation;
using ACE.Server.Physics.Common;
using ACE.Server.WorldObjects.Managers;

using Character = ACE.Database.Models.Shard.Character;
using MotionTable = ACE.DatLoader.FileTypes.MotionTable;

namespace ACE.Server.WorldObjects
{
    public partial class Player : Creature, IPlayer
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public Account Account { get; }

        public Character Character { get; }

        public Session Session { get; }

        public ContractManager ContractManager;

        public bool LastContact = true;

        /// <summary>UTC when the player entered portal space (initial login SendSelf or any Teleport). Cleared in OnTeleportComplete.</summary>
        public DateTime? PortalSpaceEnteredUtc { get; private set; }

        private bool portalStuckRecoveryAttempted;

        public void MarkPortalSpaceEntered()
        {
            PortalSpaceEnteredUtc = DateTime.UtcNow;
            portalStuckRecoveryAttempted = false;
        }

        public void ClearPortalSpaceEntered()
        {
            PortalSpaceEnteredUtc = null;
            portalStuckRecoveryAttempted = false;
        }

        /// <summary>One [PORTAL STUCK DIAG] line: acknowledgements, backlog, and the objects sent during this load.</summary>
        private void LogPortalStuckDiagnostics()
        {
            try
            {
                var network = Session?.Network;
                if (network == null)
                    return;

                log.Warn(ACE.Server.Network.SentObjectLog.BuildStuckReport(Name, DateTime.UtcNow, PortalSpaceEnteredUtc, network.LastAckUtc,
                    network.LastAckSequence, network.UnacknowledgedPacketCount, network.SentObjects.Snapshot()));
            }
            catch (Exception ex)
            {
                log.Error($"[PORTAL STUCK DIAG] {Name}: report failed: {ex.Message}");
            }
        }

        /// <summary>Forces server-side end of teleport/portal physics state when LoginComplete never arrives. Client UI may still show portal until recall/relog.</summary>
        public void ForceEndPortalSpaceStuck(string reason)
        {
            if (!Teleporting)
                return;

            var secs = PortalSpaceEnteredUtc.HasValue ? (DateTime.UtcNow - PortalSpaceEnteredUtc.Value).TotalSeconds : -1;
            log.Warn($"[PORTAL STUCK] {Name} (0x{Guid}) forcing server materialize after {secs:F0}s ({reason}). Landblock={CurrentLandblock?.Id.Raw:X8}");
            ConnectionHistory.RecordStuckLoading(Session?.AccountId ?? 0, Account?.AccountName, Name, Session?.EndPoint?.Address?.ToString(),
                CurrentLandblock != null ? $"{CurrentLandblock.Id.Landblock:X4}" : null, Session?.EndPoint?.Port);

            // what this client was sent before it went quiet, and whether many players are stuck in this area
            LogPortalStuckDiagnostics();
            StuckAreaMonitor.Record(this);

            ClearPortalSpaceEntered();

            if (CloakStatus != CloakStatus.On && CloakStatus != CloakStatus.Ghost)
                ReportCollisions = true;   // Ghost passes through doors too (owner 2026-09-22)
            IgnoreCollisions = false;
            Hidden = false;
            Teleporting = false;
            HasTeleportDestination = false;   // review 2026-09-13: the in-flight destination lives and dies with Teleporting

            EnqueueBroadcastPhysicsState();

            Session?.Network.EnqueueSend(new GameMessageSystemChat(
                "The server cleared a stuck portal or loading state on your character. If you still see portal graphics, use recall/lifestone or relog.",
                ChatMessageType.System));
        }

        public ObjectGuid LastGivenItemGuid { get; set; }
        
        /// <summary>
        /// Temporary storage for the actual item given to NPC (used by emote handlers)
        /// This is needed because Give emotes remove the item from inventory before the emote runs
        /// </summary>
        public WorldObject LastGivenItem { get; set; }

        public bool IsJumping
        {
            get
            {
                if (PhysicsObj == null)
                {
                    return false;
                }
                // Do not treat "not OnWalkable" alone as mid-air: it can stick false indoors (EnvCell / ramps / contact quirks)
                // while the client is clearly grounded and stationary. Require motion so PK (FastTick) matches the non-PK guard.
                // Retail string "in the air" maps to this property, not literal height.
                return !PhysicsObj.TransientState.HasFlag(TransientStateFlags.OnWalkable) && Velocity != Vector3.Zero;
            }
        }

        public DateTime LastJumpTime;

        /// <summary>
        /// When true, portal/jump suppression emits <c>[PortalJumpSuppress]</c> at log4net <b>Debug</b> (see <see cref="ApplyTeleportJumpGate"/> and related paths).
        /// </summary>
        public static bool LogPortalJumpSuppressToConsole = false;

        private long _portalJumpSuppressMotionLastLogTicks;

        /// <summary>
        /// While <see cref="WorldObject.Teleporting"/>, server-side jump from motion (<c>apply_raw_movement(..., allowJump)</c>) is disabled.
        /// </summary>
        public void ApplyTeleportJumpGate(ref bool allowJump, string channel, string detail, bool throttleMotionLog = true)
        {
            if (!Teleporting)
                return;

            if (!allowJump)
                return;

            allowJump = false;

            if (!LogPortalJumpSuppressToConsole || !log.IsDebugEnabled)
                return;

            var now = DateTime.UtcNow.Ticks;
            if (throttleMotionLog && (now - _portalJumpSuppressMotionLastLogTicks) < TimeSpan.FromMilliseconds(150).Ticks)
                return;
            _portalJumpSuppressMotionLastLogTicks = now;

            var po = PhysicsObj;
            var ts = po?.TransientState;
            log.Debug(
                $"[PortalJumpSuppress][{channel}] player={Name} guid=0x{Guid.Full:X8} Teleporting=true -> allowJump forced false. {detail} " +
                $"LocCell=0x{Location?.Cell ?? 0:X8} var={Location?.Variation?.ToString() ?? "null"} FastTick={FastTick} " +
                $"Hidden={Hidden} IgnoreCollisions={IgnoreCollisions} ReportCollisions={ReportCollisions} " +
                $"PortalSpaceEnteredUtc={PortalSpaceEnteredUtc?.ToString("O") ?? "null"} " +
                $"PhysVel=({po?.Velocity.X:F3},{po?.Velocity.Y:F3},{po?.Velocity.Z:F3}) " +
                $"OnWalkable={ts?.HasFlag(TransientStateFlags.OnWalkable)} Contact={ts?.HasFlag(TransientStateFlags.Contact)}");
        }

        public ACE.Entity.Position LastGroundPos;
        public ACE.Entity.Position SnapPos;

        public ConfirmationManager ConfirmationManager;

        public SquelchManager SquelchManager;

        public static readonly float MaxRadarRange_Indoors = 25.0f;
        public static readonly float MaxRadarRange_Outdoors = 75.0f;

        public DateTime PrevObjSend;

        public float CurrentRadarRange => Location.Indoors ? MaxRadarRange_Indoors : MaxRadarRange_Outdoors;

        /// <summary>
        /// A new biota be created taking all of its values from weenie.
        /// </summary>
        public Player(Weenie weenie, ObjectGuid guid, uint accountId) : base(weenie, guid)
        {
            Character = new Character
            {
                Id = guid.Full,
                AccountId = accountId,
                Name = GetProperty(PropertyString.Name)
            };
            CharacterChangesDetected = true;

            Account = DatabaseManager.Authentication.GetAccountById(Character.AccountId);

            SetEphemeralValues();
            UCMChecker = new UCMChecker(this);

            // Make sure properties this WorldObject requires are not null.
            AvailableExperience = AvailableExperience ?? 0;
            TotalExperience = TotalExperience ?? 0;
            TotalExperienceDouble = TotalExperienceDouble ?? 0;

            Attackable = true;

            SetProperty(PropertyString.DateOfBirth, $"{DateTime.UtcNow:dd MMMM yyyy}");

            if (IsOlthoiPlayer)
            {
                GenerateContainList();
            }
            else
                Biota.PropertiesCreateList?.Clear();
        }

        /// <summary>
        /// Restore a WorldObject from the database.
        /// </summary>
        public Player(Biota biota, IEnumerable<ACE.Database.Models.Shard.Biota> inventory, IEnumerable<ACE.Database.Models.Shard.Biota> wieldedItems, Character character, Session session) : base(biota)
        {
            Character = character;
            Session = session;

            Account = DatabaseManager.Authentication.GetAccountById(Character.AccountId);

            SetEphemeralValues();
            UCMChecker = new UCMChecker(this);

            SortBiotasIntoInventory(inventory);
            AddBiotasToEquippedObjects(wieldedItems);

            UpdateCoinValue(false);
        }

        public override void InitPhysicsObj(int? VariationId)
        {
            base.InitPhysicsObj(VariationId);

            // set pink bubble state
            IgnoreCollisions = true; ReportCollisions = false; Hidden = true;
        }

        private void SetEphemeralValues()
        {
            ObjectDescriptionFlags |= ObjectDescriptionFlag.Player;

            // This is the default send upon log in and the most common. Anything with a velocity will need to add that flag.
            // This should be handled automatically...
            //PositionFlags |= PositionFlags.OrientationHasNoX | PositionFlags.OrientationHasNoY | PositionFlags.IsGrounded | PositionFlags.HasPlacementID;

            FirstEnterWorldDone = false;

            // Treat login/relog the same as a teleport so dungeon NPC CreateObject messages
            // are held for 1 second, giving the client time to load geometry before NPCs drop in.
            LastTeleportTime = DateTime.UtcNow;

            SetStance(MotionStance.NonCombat, false);

            // radius for object updates
            ListeningRadius = 5f;

            if (Session != null && ConfigManager.Config.Server.Accounts.OverrideCharacterPermissions)
            {
                if (Session.AccessLevel == AccessLevel.Admin)
                    IsAdmin = true;
                if (Session.AccessLevel == AccessLevel.Developer)
                    IsArch = true;
                if (Session.AccessLevel == AccessLevel.Sentinel)
                    IsSentinel = true;
                if (Session.AccessLevel == AccessLevel.Envoy)
                {
                    IsEnvoy = true;
                    IsSentinel = true; //IsEnvoy is not recognized by the client and therefore the client should treat the user as a Sentinel.
                }
                if (Session.AccessLevel == AccessLevel.Advocate)
                    IsAdvocate = true;
            }

            IsOlthoiPlayer = HeritageGroup == HeritageGroup.Olthoi || HeritageGroup == HeritageGroup.OlthoiAcid;

            ContainerCapacity = (byte)(7 + AugmentationExtraPackSlot);

            // How many pack slots the CLIENT is actually showing. The client renders the slot count
            // it read at login, so a PackSlot aug granted mid-session raises ContainerCapacity
            // server-side while the extra slot stays invisible until relog - a pack placed there
            // looks lost/buggy. Tooling that mints packs fills to THIS, never to live capacity
            // (owner 2026-08-11: "dont want to get a buggy item").
            ClientPackSlots = ContainerCapacity ?? 7;

            if (Session != null && AdvocateQuest && IsAdvocate) // Advocate permissions are per character regardless of override
            {
                if (Session.AccessLevel == AccessLevel.Player)
                    Session.SetAccessLevel(AccessLevel.Advocate); // Elevate to Advocate permissions
                if (AdvocateLevel > 4)
                    IsPsr = true; // Enable AdvocateTeleport via MapClick
            }

            CombatTable = DatManager.PortalDat.ReadFromDat<CombatManeuverTable>(CombatTableDID.Value);

            _questManager = new QuestManager(this);

            ContractManager = new ContractManager(this);

            ConfirmationManager = new ConfirmationManager(this);

            LootPermission = new Dictionary<ObjectGuid, DateTime>();

            SquelchManager = new SquelchManager(this);

            MagicState = new MagicState(this);

            FoodState = new FoodState(this);

            RecordCast = new RecordCast(this);

            AttackQueue = new AttackQueue();

            if (!PlayerKillsPk.HasValue)
                PlayerKillsPk = 0;
            if (!PlayerKillsPkl.HasValue)
                PlayerKillsPkl = 0;

            return; // todo

            // =======================================
            // This code was taken from the old Load()
            // =======================================
            /*AceCharacter character;

            if (Common.ConfigManager.Config.Server.Accounts.OverrideCharacterPermissions)
            {
                if (Session.AccessLevel == AccessLevel.Admin)
                    character.IsAdmin = true;
                if (Session.AccessLevel == AccessLevel.Developer)
                    character.IsArch = true;
                if (Session.AccessLevel == AccessLevel.Envoy)
                    character.IsEnvoy = true;
                // TODO: Need to setup and account properly for IsSentinel and IsAdvocate.
                // if (Session.AccessLevel == AccessLevel.Sentinel)
                //    character.IsSentinel = true;
                // if (Session.AccessLevel == AccessLevel.Advocate)
                //    character.IsAdvocate= true;
            }*/

            // FirstEnterWorldDone = false;

            // IsAlive = true;
        }

        public bool IsDeleted => Character.IsDeleted;
        public bool IsPendingDeletion => Character.DeleteTime > 0 && !IsDeleted;



        // ******************************************************************* OLD CODE BELOW ********************************
        // ******************************************************************* OLD CODE BELOW ********************************
        // ******************************************************************* OLD CODE BELOW ********************************
        // ******************************************************************* OLD CODE BELOW ********************************
        // ******************************************************************* OLD CODE BELOW ********************************
        // ******************************************************************* OLD CODE BELOW ********************************
        // ******************************************************************* OLD CODE BELOW ********************************

        public MotionStance stance = MotionStance.NonCombat;

        /// <summary>The item examined last (/iteminfo, /storage copy look). Never a creature or a fixed thing: client plugins examine whoever
        /// is near by themselves, which would replace the item the player meant (12-12). A strongbox in the storage slot counts.</summary>
        public uint? LastExaminedItem { get; private set; }

        /// <summary>
        /// Called when player presses the 'e' key to appraise an object
        /// </summary>
        public void HandleActionIdentifyObject(uint objectGuid)
        {
            //Console.WriteLine($"{Name}.HandleActionIdentifyObject({objectGuid:X8})");

            if (objectGuid == 0)
            {
                // Deselect the formerly selected Target
                //selectedTarget = ObjectGuid.Invalid;
                RequestedAppraisalTarget = null;
                CurrentAppraisalTarget = null;
                return;
            }

            var strongbox = VaultManager.SlotObject(this, objectGuid);
            var wo = strongbox ?? FindObject(objectGuid, SearchLocations.Everywhere, out _, out _, out _);

            // Player market: an item shown in the broker's window is a display copy that only appraisal may see (no other
            // lookup finds it, so it can never be moved, wielded or split). Full detail, no appraisal side effects.
            if (wo == null && CurrentLandblock?.GetObject(LastOpenedContainerId) is Vendor shopBroker
                && ACE.Server.Market.MarketService.TryGetShopItem(this, shopBroker, objectGuid, out var shopItem))
            {
                Session.Network.EnqueueSend(new GameEventIdentifyObjectResponse(Session, shopItem, true));
                return;
            }

            if (wo == null)
            {
                //log.Debug($"{Name}.HandleActionIdentifyObject({objectGuid:X8}): couldn't find object");
                Session.Network.EnqueueSend(new GameEventIdentifyObjectResponse(Session, objectGuid));
                return;
            }
            if (strongbox != null || wo is not Creature && !wo.Stuck)
                LastExaminedItem = objectGuid;
            if (strongbox != null)
                VaultManager.OnExamine(this, strongbox);

            // Tier 11+ gear in MY pack / worn (owner 2026-10-05): bring its wield gates up to the current tier row before it is
            // shown, so the appraisal never lists an old requirement. Own items only - this player's thread owns them.
            if (ACE.Server.Managers.ZoneControl.ZoneCraftGate.TierOf(wo) >= ACE.Server.Factories.LootGenerationFactory.ZoneLootSetMinTier   // incl. legacy WeaponAugScaleTier
                && FindObject(objectGuid, SearchLocations.MyInventory | SearchLocations.MyEquippedItems) != null)
                ACE.Server.Factories.LootGenerationFactory.RefreshWieldGate(wo, ACE.Server.Managers.ZoneControl.ZoneStatResolver.TierOf(wo));

            var currentTime = Time.GetUnixTime();

            // compare with previously requested appraisal target
            if (objectGuid == RequestedAppraisalTarget)
            {
                if (objectGuid == CurrentAppraisalTarget)
                {
                    // continued success, rng roll no longer needed
                    Session.Network.EnqueueSend(new GameEventIdentifyObjectResponse(Session, wo, true));
                    OnAppraisal(wo, true);
                    return;
                }

                if (currentTime < AppraisalRequestedTimestamp + 5.0f)
                {
                    // rate limit for unsuccessful appraisal spam
                    Session.Network.EnqueueSend(new GameEventIdentifyObjectResponse(Session, wo, false));
                    OnAppraisal(wo, false);
                    return;
                }
            }

            RequestedAppraisalTarget = objectGuid;
            AppraisalRequestedTimestamp = currentTime;

            Examine(wo);
        }

        public void Examine(WorldObject obj)
        {
            //Console.WriteLine($"{Name}.Examine({obj.Name})");

            var success = true;
            var creature = obj as Creature;
            Player player = null;

            if (creature != null)
            {
                player = obj as Player;
                var skill = player != null ? Skill.AssessPerson : Skill.AssessCreature;

                var currentSkill = (int)GetCreatureSkill(skill).Current;
                int difficulty = (int)creature.GetCreatureSkill(Skill.Deception).Current;

                if (ServerConfig.assess_creature_mod.Value && skill == Skill.AssessCreature
                        && Skills[Skill.AssessCreature].AdvancementClass < SkillAdvancementClass.Trained)
                    currentSkill = (int)((Focus.Current + Self.Current) / 2);

                var chance = SkillCheck.GetSkillChance(currentSkill, difficulty);

                if (difficulty == 0 || player == this || player != null && !player.GetCharacterOption(CharacterOption.AttemptToDeceiveOtherPlayers))
                    chance = 1.0f;

                if ((this is Admin || this is Sentinel) && (CloakStatus == CloakStatus.On || CloakStatus == CloakStatus.Ghost))
                    chance = 1.0f;

                success = chance > ThreadSafeRandom.Next(0.0f, 1.0f);
            }

            if (obj.ResistItemAppraisal >= 999)
                success = false;

            if (creature is Pet || creature is CombatPet)
                success = true;

            if (success)
                CurrentAppraisalTarget = obj.Guid.Full;

            Session.Network.EnqueueSend(new GameEventIdentifyObjectResponse(Session, obj, success));

            OnAppraisal(obj, success);
        }

        public void OnAppraisal(WorldObject obj, bool success)
        {
            if (!success && obj is Player player && !player.SquelchManager.Squelches.Contains(this, ChatMessageType.Appraisal))
                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"{Name} tried and failed to assess you!", ChatMessageType.Appraisal));

            // pooky logic - handle monsters attacking on appraisal
            if (obj is Creature creature && creature.MonsterState == State.Idle)
            {
                if (creature.Tolerance.HasFlag(Tolerance.Appraise))
                {
                    creature.AttackTarget = this;
                    creature.WakeUp();
                }
            }
        }

        public override void OnCollideEnvironment()
        {
            //HandleFallingDamage();
        }

        public override void OnCollideObject(WorldObject target)
        {
            //Console.WriteLine($"{Name}.OnCollideObject({target.Name})");

            if (target.ReportCollisions == false)
                return;

            if (target is Portal portal)
                portal.OnCollideObject(this);
            else if (target is PressurePlate pressurePlate)
                pressurePlate.OnCollideObject(this);
            else if (target is Hotspot hotspot)
                hotspot.OnCollideObject(this);
            else if (target is SpellProjectile spellProjectile)
                spellProjectile.OnCollideObject(this);
            else if (target.ProjectileTarget != null)
                ProjectileCollisionHelper.OnCollideObject(target, this);
        }

        public override void OnCollideObjectEnd(WorldObject target)
        {
            if (target is Hotspot hotspot)
                hotspot.OnCollideObjectEnd(this);
        }

        public void HandleActionQueryHealth(uint objectGuid)
        {
            if (objectGuid == 0)
            {
                // Deselect the formerly selected Target
                UpdateSelectedTarget(null);
                return;
            }

            if (CurrentLandblock?.GetObject(objectGuid) is not Creature obj)
            {
                // Deselect the formerly selected Target
                UpdateSelectedTarget(null);
                return;
            }

            UpdateSelectedTarget(obj);

            obj.QueryHealth(Session);
        }

        private void UpdateSelectedTarget(Creature target)
        {
            if (selectedTarget != null)
            {
                if (selectedTarget.TryGetWorldObject() is Creature prevSelected)
                    prevSelected.OnTargetDeselected(this);
            }

            if (target != null)
            {
                selectedTarget = new WorldObjectInfo(target);
                HealthQueryTarget = target.Guid.Full;

                target.OnTargetSelected(this);
            }
            else
            {
                selectedTarget = null;
                HealthQueryTarget = null;
            }
        }

        public void HandleActionQueryItemMana(uint itemGuid)
        {
            if (itemGuid == 0)
            {
                ManaQueryTarget = null;
                return;
            }

            // Account Vault: the client asks this about whatever the player clicks, the storage slot too
            if (VaultManager.OnSelect(this, itemGuid))
                return;

            // the object could be in the world or on the player, first check player
            var item = GetInventoryItem(itemGuid) ?? GetEquippedItem(itemGuid);

            if (item != null)
                item.QueryItemMana(Session);

            ManaQueryTarget = itemGuid;
        }


        /// <summary>
        /// Sends a death message broadcast all players on the landblock? that a killer has a victim
        /// </summary>
        /// <remarks>
        /// TODO:
        ///     1. Figure out who all receieves death messages, on what landblock and at what order -
        ///         Example: Does the players around the vicitm receive the message or do the players at the lifestone receieve the message, or both?
        /// </remarks>
        /// <param name="deathMessage"></param>
        /// <param name="victimId"></param>
        public void ActionBroadcastKill(string deathMessage, ObjectGuid victimId, ObjectGuid killerId)
        {
            var deathBroadcast = new GameMessagePlayerKilled(deathMessage, victimId, killerId);

            // OutdoorChatRange?
            EnqueueBroadcast(deathBroadcast);
        }

        /// <summary>
        /// Emits a sound at location sourceId and volume
        /// The client will perform sound attenuation / volume adjustment
        /// based on the listener distance from the origin of sourceId
        /// </summary>
        public void PlaySound(Sound sound, ObjectGuid sourceId, float volume = 1.0f)
        {
            Session.Network.EnqueueSend(new GameMessageSound(sourceId, sound, volume));
        }

        /// <summary>
        /// Returns TRUE if a Player Killer has clicked logout after being involved in a PK battle
        /// within the past 2 mins.
        /// The server delays the logout for 20s, and the client remains in frozen state during this delay
        /// </summary>
        public bool PKLogout;

        public bool IsLoggingOut;

        /// <summary>
        /// ILT: set when the character leaves the world for good to log out (FinalizeLogout, also reached by ForceLogoff),
        /// just before its logout save is taken: anything that changes it from then on is not saved. An InqAccountQuest
        /// chain aimed at it stops (EmoteManager.TryActOnChainClaims).
        /// </summary>
        public bool HasLeftWorldToLogOut { get; private set; }

        /// <summary>
        /// Do the player log out work.<para />
        /// If you want to force a player to logout, use Session.LogOffPlayer().
        /// </summary>
        public bool LogOut(bool clientSessionTerminatedAbruptly = false, bool forceImmediate = false)
        {
            // The moment the logout is asked for, while the character still stands where it is: the Vaulted Dungeon switch
            // lockout starts here, not after the logout animation (an alt could log in during it).
            RoomAssignManager.OnLogoutStart(this);

            if (PKLogoutActive && !forceImmediate)
            {
                //Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.YouHaveBeenInPKBattleTooRecently));
                Session.Network.EnqueueSend(new GameMessageSystemChat("Beginning delayed player killer logoff...", ChatMessageType.Broadcast));

                if (!PKLogout)
                {
                    PKLogout = true;

                    IsFrozen = true;
                    EnqueueBroadcastPhysicsState();

                    LogoffTimestamp = Time.GetFutureUnixTime(ServerConfig.pk_timer.Value);
                    PlayerManager.AddPlayerToLogoffQueue(this);
                }
                return false;
            }

            LogOut_Inner(clientSessionTerminatedAbruptly);

            return true;
        }

        public void LogOut_Inner(bool clientSessionTerminatedAbruptly = false)
        {
            IsBusy = true;
            IsLoggingOut = true;
            UCMChecker.FailActiveCheck(UCMCheckFailReason.LoggedOut);
            NearbyHealth.Remove(this);

            if (JailEscapeActive)
            {
                FailJailEscapeNoTeleport("Logout detected.");
                Location = IsInJail() ? GetJailTeleportLocationSafe() : GetJailReleaseLocation();
            }

            if (Fellowship != null)
                FellowshipQuit(false);

            if (IsTrading && TradePartner != ObjectGuid.Invalid)
            {
                var tradePartner = PlayerManager.GetOnlinePlayer(TradePartner);

                if (tradePartner != null)
                    tradePartner.HandleActionCloseTradeNegotiations();
            }

            if (!clientSessionTerminatedAbruptly)
            {
                if (ServerConfig.use_turbine_chat.Value)
                {
                    if (IsOlthoiPlayer)
                    {
                        LeaveTurbineChatChannel("Olthoi");
                    }
                    else
                    {
                        if (GetCharacterOption(CharacterOption.ListenToGeneralChat))
                            LeaveTurbineChatChannel("General");
                        if (GetCharacterOption(CharacterOption.ListenToTradeChat))
                            LeaveTurbineChatChannel("Trade");
                        if (GetCharacterOption(CharacterOption.ListenToLFGChat))
                            LeaveTurbineChatChannel("LFG");
                        if (GetCharacterOption(CharacterOption.ListenToRoleplayChat))
                            LeaveTurbineChatChannel("Roleplay");
                        if (GetCharacterOption(CharacterOption.ListenToAllegianceChat) && Allegiance != null)
                            LeaveTurbineChatChannel("Allegiance");
                        if (GetCharacterOption(CharacterOption.ListenToSocietyChat) && Society != FactionBits.None)
                            LeaveTurbineChatChannel("Society");
                    }
                }
            }

            if (CurrentActivePet != null)
                CurrentActivePet.Destroy();

            // If we're in the dying animation process, we cannot logout until that animation completes..
            if (IsInDeathProcess)
                return;

            LogOut_Final();
        }

        private void LogOut_Final(bool skipAnimations = false)
        {
            if (CurrentLandblock != null)
            {
                if (skipAnimations)
                {
                    FinalizeLogout();
                }
                else
                {
                    if (IsFrozen ?? false)
                        IsFrozen = false;

                    EnqueueBroadcastPhysicsState();

                    var motionCommand = MotionCommand.LogOut;
                    var motion = new Motion(this, motionCommand);
                    var stanceNonCombat = MotionStance.NonCombat;
                    var animLength = Physics.Animation.MotionTable.GetAnimationLength(MotionTableId, stanceNonCombat, motionCommand);

                    var logoutChain = new ActionChain();

                    logoutChain.AddAction(this, ActionType.Player_SendNonCombatStance, () => SendMotionAsCommands(motionCommand, stanceNonCombat));
                    logoutChain.AddDelaySeconds(animLength);

                    // remove the player from landblock management -- after the animation has run
                    logoutChain.AddAction(WorldManager.ActionQueue, ActionType.Player_FinalizeLogout, () =>
                    {
                        // If we're in the dying animation process, we cannot RemoveWorldObject and logout until that animation completes..
                        if (IsInDeathProcess)
                            return;

                        FinalizeLogout();
                    });

                    // close any open landblock containers (chests / corpses)
                    if (LastOpenedContainerId != ObjectGuid.Invalid)
                    {
                        if (CurrentLandblock.GetObject(LastOpenedContainerId) is Container container)
                            container.Close(this);
                    }

                    logoutChain.EnqueueChain();
                }
            }
            else
            {
                FinalizeLogout();
            }
        }

        public bool ForcedLogOffRequested;

        /// <summary>
        /// Force Log off a player requested to log out by an admin command forcelogoff/forcelogout or the ServerManager.<para />
        /// THIS FUNCTION FOR SYSTEM USE ONLY; If you want to force a player to logout, use Session.LogOffPlayer().
        /// </summary>
        public void ForceLogoff()
        {
            if (!ForcedLogOffRequested) return;

            FinalizeLogout();

            ForcedLogOffRequested = false;
        }

        /// <summary>
        /// The last step of a logout: per-system logout hooks (Room Assign hold, nearby health, item bounties, Universal
        /// Quiver virtual ammo), then the character leaves the landblock and is saved.
        /// </summary>
        private void FinalizeLogout()
        {
            HasLeftWorldToLogOut = true;

            // Before leaving the landblock, while Location is still where the character is saved: a player logging out
            // inside a Room Assign room keeps it for the logout hold (server setting room_assign_logout_hold_minutes).
            RoomAssignManager.OnLogout(this);

            // nearby health: off for good once the character has left (it is refused during logout too; this also clears
            // anything that slipped in before IsLoggingOut was set) - review 2026-10-20
            NearbyHealth.Remove(this);

            // item bounties: an abandon waiting to be typed again (theirs, or an admin's aimed at them) and a bounty armed for
            // its second use go with the session
            ItemBounties.OnLogout(this);

            // Universal Quiver: the virtual ammo objects never entered the world; free their GUIDs
            ReleaseQuiverVirtualAmmo();

            CurrentLandblock?.RemoveWorldObject(Guid, false);
            SetPropertiesAtLogOut();
            SavePlayerToDatabase(true);
            // Don't set the player offline until they have successfully saved
            //PlayerManager.SwitchPlayerFromOnlineToOffline(this);

            log.Debug($"[LOGOUT] Account {Account.AccountName} exited the world with character {Name} (0x{Guid}) at {DateTime.Now}.");
        }

        public void HandleMRT()
        {
            // This requires the Admin flag set on ObjectDescriptionFlags
            // I would expect this flag to be set in Admin.cs which would be a subclass of Player
            // FIXME: maybe move to Admin class?
            // TODO: reevaluate class location

            // The EnqueueBroadcastUpdateObject below sends the player back into teleport. I assume at this point, this was never done to players
            // EnqueueBroadcastUpdateObject();

            // The private message below worked as expected, but it only broadcast to the player. This would be a problem with for others in range seeing something try to
            // pass through a barrier but not being allowed.
            // var updateBool = new GameMessagePrivateUpdatePropertyBool(Session, PropertyBool.IgnoreHouseBarriers, ImmuneCellRestrictions);
            // Session.Network.EnqueueSend(updateBool);

            UpdateProperty(this, PropertyBool.IgnoreHouseBarriers, !IgnoreHouseBarriers, true);

            Session.Network.EnqueueSend(new GameMessageSystemChat($"Bypass Housing Barriers now set to: {IgnoreHouseBarriers}", ChatMessageType.Broadcast));
        }

        public void HandleActionFinishBarber(ClientMessage message)
        {
            // Read the payload sent from the client...
            PaletteBaseId = message.Payload.ReadUInt32();
            HeadObjectDID = message.Payload.ReadUInt32();
            Character.HairTexture = message.Payload.ReadUInt32();
            Character.DefaultHairTexture = message.Payload.ReadUInt32();
            CharacterChangesDetected = true;
            EyesTextureDID = message.Payload.ReadUInt32();
            DefaultEyesTextureDID = message.Payload.ReadUInt32();
            NoseTextureDID = message.Payload.ReadUInt32();
            DefaultNoseTextureDID = message.Payload.ReadUInt32();
            MouthTextureDID = message.Payload.ReadUInt32();
            DefaultMouthTextureDID = message.Payload.ReadUInt32();
            SkinPaletteDID = message.Payload.ReadUInt32();
            HairPaletteDID = message.Payload.ReadUInt32();
            EyesPaletteDID = message.Payload.ReadUInt32();
            SetupTableId = message.Payload.ReadUInt32();

            uint option_bound = message.Payload.ReadUInt32(); // Supress Levitation - Empyrean Only
            uint option_unk = message.Payload.ReadUInt32(); // Unknown - Possibly set aside for future use?

            // Check if Character is Empyrean, and if we need to set/change/send new motion table
            if (Heritage == 9)
            {
                // These are the motion tables for Empyrean float and not-float (one for each gender). They are hard-coded into the client.
                const uint EmpyreanMaleFloatMotionDID = 0x0900020Bu;
                const uint EmpyreanFemaleFloatMotionDID = 0x0900020Au;
                const uint EmpyreanMaleMotionDID = 0x0900020Eu;
                const uint EmpyreanFemaleMotionDID = 0x0900020Du;

                // Check for the Levitation option for Empyrean. Shadow crown and Undead flames are handled by client.
                if (Gender == 1) // Male
                {
                    if (option_bound == 1 && MotionTableId != EmpyreanMaleMotionDID)
                    {
                        MotionTableId = EmpyreanMaleMotionDID;
                        Session.Network.EnqueueSend(new GameMessagePrivateUpdateDataID(this, PropertyDataId.MotionTable, (uint)MotionTableId));
                    }
                    else if (option_bound == 0 && MotionTableId != EmpyreanMaleFloatMotionDID)
                    {
                        MotionTableId = EmpyreanMaleFloatMotionDID;
                        Session.Network.EnqueueSend(new GameMessagePrivateUpdateDataID(this, PropertyDataId.MotionTable, (uint)MotionTableId));
                    }
                }
                else // Female
                {
                    if (option_bound == 1 && MotionTableId != EmpyreanFemaleMotionDID)
                    {
                        MotionTableId = EmpyreanFemaleMotionDID;
                        Session.Network.EnqueueSend(new GameMessagePrivateUpdateDataID(this, PropertyDataId.MotionTable, (uint)MotionTableId));
                    }
                    else if (option_bound == 0 && MotionTableId != EmpyreanFemaleFloatMotionDID)
                    {
                        MotionTableId = EmpyreanFemaleFloatMotionDID;
                        Session.Network.EnqueueSend(new GameMessagePrivateUpdateDataID(this, PropertyDataId.MotionTable, (uint)MotionTableId));
                    }
                }
            }


            // Broadcast updated character appearance
            EnqueueBroadcast(new GameMessageObjDescEvent(this));
            BarberActive = false;
        }

        /// <summary>
        ///  Sends object description if the client requests it
        /// </summary>
        public void HandleActionForceObjDescSend(uint itemGuid)
        {
            var wo = FindObject(itemGuid, SearchLocations.Everywhere);
            if (wo == null)
            {
                //log.Debug($"HandleActionForceObjDescSend() - couldn't find object {itemGuid:X8}");
                return;
            }
            Session.Network.EnqueueSend(new GameMessageObjDescEvent(wo));
        }

        public void HandleActionApplySoundEffect(Sound sound)
        {
            PlaySound(sound, Guid);
        }

        //public void TestWieldItem(Session session, uint modelId, int palOption, float shade = 0)
        //{
        //    // ClothingTable item = ClothingTable.ReadFromDat(0x1000002C); // Olthoi Helm
        //    // ClothingTable item = ClothingTable.ReadFromDat(0x10000867); // Cloak
        //    // ClothingTable item = ClothingTable.ReadFromDat(0x10000008); // Gloves
        //    // ClothingTable item = ClothingTable.ReadFromDat(0x100000AD); // Heaume
        //    var item = DatManager.PortalDat.ReadFromDat<ClothingTable>(modelId);

        //    int palCount = 0;

        //    List<uint> coverage = new List<uint>(); // we'll store our fake coverage items here
        //    ClearObjDesc();
        //    AddCharacterBaseModelData(); // Add back in the facial features, hair and skin palette

        //    if (item.ClothingBaseEffects.ContainsKey((uint)SetupTableId))
        //    {
        //        // Add the model and texture(s)
        //        ClothingBaseEffect clothingBaseEffec = item.ClothingBaseEffects[(uint)SetupTableId];
        //        for (int i = 0; i < clothingBaseEffec.CloObjectEffects.Count; i++)
        //        {
        //            byte partNum = (byte)clothingBaseEffec.CloObjectEffects[i].Index;
        //            AddModel((byte)clothingBaseEffec.CloObjectEffects[i].Index, (ushort)clothingBaseEffec.CloObjectEffects[i].ModelId);
        //            coverage.Add(partNum);
        //            for (int j = 0; j < clothingBaseEffec.CloObjectEffects[i].CloTextureEffects.Count; j++)
        //                AddTexture((byte)clothingBaseEffec.CloObjectEffects[i].Index, (ushort)clothingBaseEffec.CloObjectEffects[i].CloTextureEffects[j].OldTexture, (ushort)clothingBaseEffec.CloObjectEffects[i].CloTextureEffects[j].NewTexture);
        //        }

        //        // Apply an appropriate palette. We'll just pick a random one if not specificed--it's a surprise every time!
        //        // For actual equipment, these should just be stored in the ace_object palette_change table and loaded from there
        //        if (item.ClothingSubPalEffects.Count > 0)
        //        {
        //            int size = item.ClothingSubPalEffects.Count;
        //            palCount = size;

        //            CloSubPalEffect itemSubPal;
        //            // Generate a random index if one isn't provided
        //            if (item.ClothingSubPalEffects.ContainsKey((uint)palOption))
        //            {
        //                itemSubPal = item.ClothingSubPalEffects[(uint)palOption];
        //            }
        //            else
        //            {
        //                List<CloSubPalEffect> values = item.ClothingSubPalEffects.Values.ToList();
        //                Random rand = new Random();
        //                palOption = rand.Next(size);
        //                itemSubPal = values[palOption];
        //            }

        //            for (int i = 0; i < itemSubPal.CloSubPalettes.Count; i++)
        //            {
        //                var itemPalSet = DatManager.PortalDat.ReadFromDat<PaletteSet>(itemSubPal.CloSubPalettes[i].PaletteSet);
        //                ushort itemPal = (ushort)itemPalSet.GetPaletteID(shade);

        //                for (int j = 0; j < itemSubPal.CloSubPalettes[i].Ranges.Count; j++)
        //                {
        //                    uint palOffset = itemSubPal.CloSubPalettes[i].Ranges[j].Offset / 8;
        //                    uint numColors = itemSubPal.CloSubPalettes[i].Ranges[j].NumColors / 8;
        //                    AddPalette(itemPal, (ushort)palOffset, (ushort)numColors);
        //                }
        //            }
        //        }

        //        // Add the "naked" body parts. These are the ones not already covered.
        //        var baseSetup = DatManager.PortalDat.ReadFromDat<SetupModel>((uint)SetupTableId);
        //        for (byte i = 0; i < baseSetup.Parts.Count; i++)
        //        {
        //            if (!coverage.Contains(i) && i != 0x10) // Don't add body parts for those that are already covered. Also don't add the head.
        //                AddModel(i, baseSetup.Parts[i]);
        //        }

        //        var objDescEvent = new GameMessageObjDescEvent(this);
        //        session.Network.EnqueueSend(objDescEvent);
        //        ChatPacket.SendServerMessage(session, "Equipping model " + modelId.ToString("X") +
        //                                              ", Applying palette index " + palOption + " of " + palCount +
        //                                              " with a shade value of " + shade + ".", ChatMessageType.Broadcast);
        //    }
        //    else
        //    {
        //        // Alert about the failure
        //        ChatPacket.SendServerMessage(session, "Could not match that item to your character model.", ChatMessageType.Broadcast);
        //    }
        //}

        public void HandleActionTalk(string message)
        {
            if (!IsGaggedNow())
            {
                EnqueueBroadcast(new GameMessageHearSpeech(message, GetNameWithSuffix(), Guid.Full, ChatMessageType.Speech), LocalBroadcastRange, ChatMessageType.Speech);

                OnTalk(message);
            }
            else
                SendGagError();
        }

        /// <summary>Seconds left on the gag by wall clock; 0 when not gagged or already expired.</summary>
        public double GagSecondsRemaining
        {
            get
            {
                if (!IsGagged) return 0;
                var remaining = GagTimestamp + GagDuration - Time.GetUnixTime();
                return remaining > 0 ? remaining : 0;
            }
        }

        private string GagRemainingText => GagSecondsRemaining > 0 ? $" {PlayerManager.FormatDuration(GagSecondsRemaining)} remaining." : "";

        /// <summary>
        /// The chat gates ask THIS, not the flag: a gag that ran out by wall clock is cleared on the spot instead of
        /// refusing chat until the next heartbeat (up to 5 s).
        /// </summary>
        public bool IsGaggedNow()
        {
            if (!IsGagged)
                return false;

            if (GagSecondsRemaining > 0)
                return true;

            ClearExpiredGag();
            return false;
        }

        public void SendGagError()
        {
            var msg = $"You are unable to talk, emote, send tells or use any chat channel because you have been gagged.{GagRemainingText}";
            Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, msg), new GameMessageSystemChat(msg,ChatMessageType.WorldBroadcast));
        }

        public void SendGagNotice()
        {
            var msg = $"Your chat privileges have been suspended.{GagRemainingText}";
            Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, msg), new GameMessageSystemChat(msg, ChatMessageType.WorldBroadcast));
        }

        public void SendUngagNotice()
        {
            var msg = "Your chat privileges have been restored.";
            Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, msg), new GameMessageSystemChat(msg, ChatMessageType.WorldBroadcast));
        }

        public void HandleActionEmote(string message)
        {
            if (!IsGaggedNow())
            {
                EnqueueBroadcast(new GameMessageEmoteText(Guid.Full, GetNameWithSuffix(), message), LocalBroadcastRange);

                OnTalk(message);
            }
            else
                SendGagError();
        }

        public void HandleActionSoulEmote(string message)
        {
            if (!IsGaggedNow())
            {
                if (!IsOlthoiPlayer || (IsOlthoiPlayer && NoOlthoiTalk))
                    EnqueueBroadcast(new GameMessageSoulEmote(Guid.Full, Name, message), LocalBroadcastRange);

                OnTalk(message);

                var trimmed = message?.Trim().Trim('*').Trim();
                if (!string.IsNullOrEmpty(trimmed) && trimmed.Equals("dance", StringComparison.OrdinalIgnoreCase))
                {
                    // BroadcastMovement() already triggers breeding off the DrudgeDance motion. Only fall
                    // back to the chat-emote text when that path did not just fire for this same emote,
                    // otherwise a single *dance* runs the ritual twice.
                    var motionAlreadyFired = (LastSoulEmote == MotionCommand.DrudgeDance || LastSoulEmote == MotionCommand.DrudgeDanceState)
                        && DateTime.UtcNow < LastSoulEmoteEndTime;

                    // Rate limit the partner scan: it walks online players in the dungeon.
                    var scanReady = DateTime.UtcNow - LastDanceTime >= TimeSpan.FromSeconds(2);

                    if (!motionAlreadyFired && scanReady)
                    {
                        LastDanceTime = DateTime.UtcNow;
                        PetDevice.CheckMultiplayerBreeding(this, $"ChatEmote: {message}");
                    }
                }
            }
            else
                SendGagError();
        }

        public void OnTalk(string message)
        {
            if (PhysicsObj == null || CurrentLandblock == null) return;

            var isDungeon = CurrentLandblock.PhysicsLandblock != null && CurrentLandblock.PhysicsLandblock.IsDungeon;

            var rangeSquared = LocalBroadcastRangeSq;
            var creatures = PhysicsObj.ObjMaint.GetKnownObjectsValuesAsCreature();
            foreach (var creature in creatures)
            {
                if (isDungeon && Location.Landblock != creature.Location.Landblock)
                    continue;

                var distSquared = Location.SquaredDistanceTo(creature.Location);
                if (distSquared <= rangeSquared)
                    creature.EmoteManager.OnHearChat(this, message);
            }
        }

        public void HandleActionJump(JumpPack jump)
        {
            if (Teleporting)
            {
                if (LogPortalJumpSuppressToConsole && log.IsDebugEnabled)
                {
                    var po = PhysicsObj;
                    var ts = po?.TransientState;
                    log.Debug(
                        $"[PortalJumpSuppress][GameActionJump] REJECT player={Name} guid=0x{Guid.Full:X8} Teleporting=true (jump ignored; no stamina spent). " +
                        $"jumpExtent={jump.Extent:F4} jumpVel=({jump.Velocity.X:F4},{jump.Velocity.Y:F4},{jump.Velocity.Z:F4}) " +
                        $"LocCell=0x{Location?.Cell ?? 0:X8} var={Location?.Variation?.ToString() ?? "null"} FastTick={FastTick} " +
                        $"Hidden={Hidden} IgnoreCollisions={IgnoreCollisions} ReportCollisions={ReportCollisions} " +
                        $"PortalSpaceEnteredUtc={PortalSpaceEnteredUtc?.ToString("O") ?? "null"} LastTeleportTime={LastTeleportTime.ToUniversalTime():O} " +
                        $"PhysVel=({po?.Velocity.X:F4},{po?.Velocity.Y:F4},{po?.Velocity.Z:F4}) VelLenSq={Velocity.LengthSquared():F6} " +
                        $"OnWalkable={ts?.HasFlag(TransientStateFlags.OnWalkable)} Contact={ts?.HasFlag(TransientStateFlags.Contact)} " +
                        $"IsJumping={IsJumping}");
                }
                return;
            }

            StartJump = new ACE.Entity.Position(Location);
            //Console.WriteLine($"JumpPack: Velocity: {jump.Velocity}, Extent: {jump.Extent}");

            var strength = Strength.Current;
            var capacity = EncumbranceSystem.EncumbranceCapacity((int)strength, AugmentationIncreasedCarryingCapacity);
            var burden = EncumbranceSystem.GetBurden(capacity, EncumbranceVal ?? 0);

            // calculate stamina cost for this jump
            var extent = Math.Clamp(jump.Extent, 0.0f, 1.0f);
            var staminaCost = MovementSystem.JumpStaminaCost(extent, burden, PKTimerActive);

            //Console.WriteLine($"Strength: {strength}, Capacity: {capacity}, Encumbrance: {EncumbranceVal ?? 0}, Burden: {burden}, StaminaCost: {staminaCost}");

            // ensure player has enough stamina to jump

            /*if (staminaCost > Stamina.Current)
            {
                // get adjusted power
                extent = MovementSystem.GetJumpPower(Stamina.Current, burden, false);

                staminaCost = (int)Stamina.Current;

                // adjust jump velocity
                var velocityZ = MovementSystem.GetJumpHeight(burden, GetCreatureSkill(Skill.Jump).Current, extent, 1.0f);

                jump.Velocity.Z = velocityZ;
            }*/

            LastJumpTime = DateTime.UtcNow;

            UpdateVitalDelta(Stamina, -staminaCost);

            //Console.WriteLine($"Jump velocity: {jump.Velocity}");

            // TODO: have server verify / scale magnitude
            if (FastTick)
            {
                if (!PhysicsObj.IsMovingOrAnimating)
                    //PhysicsObj.UpdateTime = PhysicsTimer.CurrentTime - Physics.PhysicsGlobals.MinQuantum;
                    PhysicsObj.UpdateTime = PhysicsTimer.CurrentTime;

                // perform jump in physics engine
                PhysicsObj.TransientState &= ~(TransientStateFlags.Contact | TransientStateFlags.WaterContact);
                PhysicsObj.calc_acceleration();
                PhysicsObj.set_on_walkable(false);
                PhysicsObj.set_local_velocity(jump.Velocity, false);
                PhysicsObj.RemoveLinkAnimations();      // matches MotionInterp.LeaveGround more closely
                PhysicsObj.MovementManager.MotionInterpreter.PendingMotions.Clear();        //hack
                PhysicsObj.IsAnimating = false;

                if (CombatMode == CombatMode.Magic && MagicState.IsCasting)
                {
                    // clear possible CastMotion out of InterpretedMotionState.ForwardCommand
                    PhysicsObj.MovementManager.MotionInterpreter.StopCompletely();

                    FailCast();
                }
            }
            else
            {
                PhysicsObj.UpdateTime = PhysicsTimer.CurrentTime;

                // set jump velocity
                //var glob_velocity = Vector3.Transform(jump.Velocity, Location.Rotation);
                //PhysicsObj.set_velocity(glob_velocity, true);

                // perform jump in physics engine
                PhysicsObj.TransientState &= ~(TransientStateFlags.Contact | TransientStateFlags.WaterContact);
                PhysicsObj.calc_acceleration();
                PhysicsObj.set_on_walkable(false);
                PhysicsObj.set_local_velocity(jump.Velocity, false);
                PhysicsObj.RemoveLinkAnimations();      // matches MotionInterp.LeaveGround more closely
                PhysicsObj.MovementManager.MotionInterpreter.PendingMotions.Clear();        //hack
                PhysicsObj.IsAnimating = false;
            }

            // this shouldn't be needed, but without sending this update motion / simulated movement event beforehand,
            // running forward and then performing a charged jump does an uncharged shallow arc jump instead
            // this hack fixes that...
            var movementData = new MovementData(this);
            movementData.IsAutonomous = true;
            movementData.MovementType = MovementType.Invalid;
            movementData.Invalid = new MovementInvalid(movementData);
            EnqueueBroadcast(new GameMessageUpdateMotion(this, movementData));

            // broadcast jump
            EnqueueBroadcast(new GameMessageVectorUpdate(this));

            if (MagicState.IsCasting && RecordCast.Enabled)
                RecordCast.OnJump(jump);
        }

        /// <summary>
        /// Called when the Player's stamina has recently changed to 0
        /// </summary>
        public void OnExhausted()
        {
            // adjust player speed if they are currently pressing movement keys
            HandleRunRateUpdate();

            Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, "You're Exhausted!"));
        }

        /// <summary>
        /// Detects changes in the player's RunRate --
        /// If there are changes, re-broadcasts player movement packet
        /// </summary>
        public bool HandleRunRateUpdate()
        {
            //Console.WriteLine($"{Name}.HandleRunRateUpdates()");

            if (CurrentMovementData.MovementType != MovementType.Invalid || CurrentMovementData.Invalid == null)
                return false;

            var prevState = CurrentMovementData.Invalid.State;

            var movementData = new MovementData(this, CurrentMoveToState);
            var currentState = movementData.Invalid.State;

            var changed = currentState.ForwardSpeed  != prevState.ForwardSpeed ||
                          currentState.TurnSpeed     != prevState.TurnSpeed ||
                          currentState.SidestepSpeed != prevState.SidestepSpeed;

            if (!changed)
                return false;

            //Console.WriteLine($"Old: {prevState.ForwardSpeed}, New: {currentState.ForwardSpeed}");

            if (!CurrentMovementData.Invalid.State.HasMovement() || IsJumping)
                return false;

            //Console.WriteLine($"{Name}.OnRunRateChanged()");

            CurrentMovementData = new MovementData(this, CurrentMoveToState);

            // verify - forced commands from server should be non-autonomous, but could have been sent as autonomous in retail?
            // if set to autonomous here, the desired effect doesn't happen
            CurrentMovementData.IsAutonomous = false;

            var movementEvent = new GameMessageUpdateMotion(this, CurrentMovementData);
            EnqueueBroadcast(movementEvent);    // broadcast to all players, including self

            return true;
        }

        /// <summary>
        /// Returns a modifier for a player's Run, Jump, Melee Defense, and Missile Defense skills if they are overburdened
        /// </summary>
        public override float GetBurdenMod()
        {
            var strength = Strength.Current;

            var capacity = EncumbranceSystem.EncumbranceCapacity((int)strength, AugmentationIncreasedCarryingCapacity);

            var burden = EncumbranceSystem.GetBurden(capacity, EncumbranceVal ?? 0);

            var burdenMod = EncumbranceSystem.GetBurdenMod(burden);

            //Console.WriteLine($"Burden mod: {burdenMod}");

            return burdenMod;
        }

        public bool Adminvision
        {
            get => GetProperty(PropertyBool.PersistentAdminvision) ?? false;
            set { if (!value) RemoveProperty(PropertyBool.PersistentAdminvision); else SetProperty(PropertyBool.PersistentAdminvision, value); }
        }

        public void HandleAdminvisionToggle(int choice)
        {
            bool oldState = Adminvision;

            switch (choice)
            {
                case -1:
                    // Do nothing
                    break;
                case 0:
                    Adminvision = false;
                    break;
                case 1:
                    Adminvision = true;
                    break;
                case 2:
                    if (Adminvision)
                        Adminvision = false;
                    else
                        Adminvision = true;
                    break;
            }

            // send CO network messages for admin objects
            if (Adminvision && oldState != Adminvision)
            {
                var adminObjs = PhysicsObj.ObjMaint.GetKnownObjectsValuesWhere(o => o.WeenieObj.WorldObject != null && o.WeenieObj.WorldObject.Visibility);
                PhysicsObj.enqueue_objs(adminObjs);

                var nodrawObjs = PhysicsObj.ObjMaint.GetKnownObjectsValuesWhere(o => o.WeenieObj.WorldObject != null && ((o.WeenieObj.WorldObject.NoDraw ?? false) || o.WeenieObj.WorldObject.UiHidden));

                foreach (var wo in nodrawObjs)
                    Session.Network.EnqueueSend(new GameMessageUpdateObject(wo.WeenieObj.WorldObject, Adminvision, Adminvision ? true : false));

                // sending DO network messages for /adminvision off here doesn't work in client unfortunately?
            }

            // quest-gated objects (Player_QuestVisibility.cs): admin vision shows them all; off, back to the quest rule
            if (oldState != Adminvision)
                RefreshQuestGatedObjects();

            string state = Adminvision ? "enabled" : "disabled";
            Session.Network.EnqueueSend(new GameMessageSystemChat($"Admin Vision is {state}.", ChatMessageType.Broadcast));

            if (oldState != Adminvision && !Adminvision)
            {
                Session.Network.EnqueueSend(new GameMessageSystemChat("Note that you will need to log out and back in before the visible items become invisible again.", ChatMessageType.Broadcast));
            }
        }

        public void SendMessage(string msg, ChatMessageType type = ChatMessageType.Broadcast, WorldObject source = null)
        {
            if (SquelchManager.IsLegalChannel(type) && SquelchManager.Squelches.Contains(source, type))
                return;

            Session.Network.EnqueueSend(new GameMessageSystemChat(msg, type));
        }

        public void HandleActionEnterPkLite()
        {
            // ensure permanent npk
            if (PlayerKillerStatus != PlayerKillerStatus.NPK || MinimumTimeSincePk != null)
            {
                Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.OnlyNonPKsMayEnterPKLite));
                return;
            }

            if (IsBusy || Teleporting || suicideInProgress)
            {
                Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.YoureTooBusy));
                return;
            }

            var animTime = 0.0f;

            if (CombatMode != CombatMode.NonCombat)
            {
                Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.CombatMode, (int)CombatMode.NonCombat));
                animTime += SetCombatMode(CombatMode.NonCombat);
            }

            var actionChain = new ActionChain();
            actionChain.AddDelaySeconds(animTime);
            actionChain.AddAction(this, ActionType.Player_PKLiteStartTransition, () =>
            {
                IsBusy = true;

                EnqueueBroadcast(new GameMessageSystemChat($"{Name} is looking for a fight!", ChatMessageType.Broadcast), LocalBroadcastRange);

                // perform pk lite entry motion / effect
                SendMotionAsCommands(MotionCommand.EnterPKLite, MotionStance.NonCombat);

                var innerChain = new ActionChain();

                // wait for animation to complete
                animTime = DatManager.PortalDat.ReadFromDat<MotionTable>(MotionTableId).GetAnimationLength(MotionCommand.EnterPKLite);
                innerChain.AddDelaySeconds(animTime);
                innerChain.AddAction(this, ActionType.Player_PKLiteSetState, () =>
                {
                    IsBusy = false;

                    if (ServerConfig.allow_pkl_bump.Value)
                    {
                        // check for collisions
                        PlayerKillerStatus = PlayerKillerStatus.PKLite;

                        var colliding = PhysicsObj.ethereal_check_for_collisions();

                        if (colliding)
                        {
                            // try initial placement
                            var result = PhysicsObj.SetPositionSimple(PhysicsObj.Position, true);

                            if (result == SetPositionError.OK)
                            {
                                // handle landblock update?
                                SyncLocation(Location.Variation);

                                // force broadcast
                                Sequences.GetNextSequence(SequenceType.ObjectForcePosition);
                                SendUpdatePosition();
                            }
                        }
                    }
                    UpdateProperty(this, PropertyInt.PlayerKillerStatus, (int)PlayerKillerStatus.PKLite, true);

                    Session.Network.EnqueueSend(new GameEventWeenieError(Session, WeenieError.YouAreNowPKLite));
                });

                innerChain.EnqueueChain();
            });
            actionChain.EnqueueChain();
        }
    }
}
