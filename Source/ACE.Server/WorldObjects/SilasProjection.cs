using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

using ACE.Common;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Managers;
using ACE.Server.Network.GameEvent.Events;

namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// The Projection of Silas (owner 2026-12-04): a dark, stealthy bounty hunter's projection who brings one player the
    /// Bounty Ledger's growth quests (ItemBounties.Silas.cs; weenie item_bounty_silas_wcid). Private to that player
    /// (WorldObject_Private.cs): no one else can see him, hear him or use him. He follows his player like a passive pet until
    /// they double-click him; then he turns to them, says his piece, bows and leaves. Never saved, never attackable, and he
    /// blocks no one. ItemBounties decides when he comes; he only knows when to go: once used, when his player is gone (logged
    /// out, or out of reach - a portal, a recall, a death), when he is no longer needed, or when another projection has
    /// replaced him. Whatever he left undone, ItemBounties brings him back for (SilasHeartbeat).
    /// </summary>
    public class SilasProjection : Pet
    {
        /// <summary>The projection that is with each player now, by player guid: at most one each.</summary>
        private static readonly ConcurrentDictionary<uint, SilasProjection> byPlayer = new();

        /// <summary>How transparent he is at the least (the owner, 2026-12-04: "at least 50%"); the weenie may make him more.</summary>
        public const float MinTranslucency = 0.5f;

        /// <summary>How close his player must be to use him without walking up to him: he follows at about 2 m.</summary>
        private const float MinUseRadius = 4.0f;

        /// <summary>Seconds between his lines: time to read one before the next.</summary>
        private const double LineSeconds = 3.0;

        /// <summary>How often he checks on his player (whether to stay, whether to catch up).</summary>
        private const double CheckSeconds = 1.0;

        /// <summary>The guid of the player he came for: the only one who can see him or use him.</summary>
        public readonly uint PlayerGuid;

        /// <summary>Private to his player: nothing about him reaches anyone else.</summary>
        public override uint PrivateToPlayer => PlayerGuid;

        /// <summary>Set once he has been used or sent away: he finishes what he is saying and goes, and does nothing else.</summary>
        public bool Leaving { get; private set; }

        private double nextCheckTime;

        public SilasProjection(Weenie weenie, ObjectGuid guid, Player player) : base(weenie, guid)
        {
            PlayerGuid = player.Guid.Full;
            P_PetOwner = player;

            // a passive pet as far as the monster tick goes (Tick below), but never the player's pet (CurrentActivePet)
            IsPassivePet = true;

            // Pet made him unusable and off the radar; he is there to be used, and only his player has him on their radar
            ItemUseable = Usable.Remote;
            UseRadius = Math.Max(UseRadius ?? 0f, MinUseRadius);
            RadarBehavior = ACE.Entity.Enum.RadarBehavior.ShowAlways;
            RadarColor = ACE.Entity.Enum.RadarColor.NPC;

            Translucency = Math.Max(Translucency ?? 0f, MinTranslucency);

            Attackable = false;
            Invincible = true;
            NoCorpse = true;
            TimeToRot = -1;
            SuppressShardPersistence = true;   // a projection: gone at an unload or a restart, brought back by ItemBounties
        }

        /// <summary>The projection with this player now, or null.</summary>
        public static SilasProjection For(uint playerGuid)
            => byPlayer.TryGetValue(playerGuid, out var silas) && !silas.IsDestroyed ? silas : null;

        /// <summary>
        /// Whether a projection may come to <paramref name="player"/> now: in the world, not logging out, not in portal space
        /// (a login too) or just out of it, and alive.
        /// </summary>
        public static bool CanCome(Player player)
            => player != null && player.Session != null && !player.IsLoggingOut && !player.Teleporting && !player.IsDead
                && player.Location != null && player.CurrentLandblock != null && player.PhysicsObj != null
                && (DateTime.UtcNow - player.LastTeleportTime).TotalSeconds >= 3
                && ReferenceEquals(PlayerManager.GetOnlinePlayer(player.Guid.Full), player);

        /// <summary>
        /// Brings a projection to <paramref name="player"/> from <paramref name="weenie"/>: in front of them and facing them,
        /// or where they stand if that spot won't take him, and makes it the one that is with them. Null if he couldn't enter
        /// the world. On the world thread (ItemBounties queues it there, like the prestige guide wisp).
        /// </summary>
        public static SilasProjection Summon(Player player, Weenie weenie)
        {
            var spawnDist = player.PhysicsObj.GetPhysicsRadius() + 0.5f + PetFollowMinDistance;
            var spots = new[] { player.Location.InFrontOf(spawnDist, true), new Position(player.Location) };

            foreach (var spot in spots)
            {
                var silas = new SilasProjection(weenie, GuidManager.NewDynamicGuid(), player);
                silas.Location = spot;
                silas.Location.LandblockId = new LandblockId(silas.Location.GetCell(), silas.Location.Variation);

                if (!silas.EnterWorld() || silas.CurrentLandblock == null)
                {
                    silas.Destroy();   // that spot didn't take him (as the prestige guide wisp): try the next
                    continue;
                }

                silas.Ethereal = true;   // as Pet.Init: InitPhysicsObj reads the state, so set it again for the wire
                silas.nextCheckTime = Time.GetUnixTime() + CheckSeconds;

                // the one with his player from now on; one still registered elsewhere sees it at its next check and goes
                byPlayer[silas.PlayerGuid] = silas;

                silas.Arrive();
                return silas;
            }
            return null;
        }

        /// <summary>The arrival: a swirl a moment after his player's client has him.</summary>
        private void Arrive()
        {
            var chain = new ActionChain();
            chain.AddDelaySeconds(0.75);
            chain.AddAction(this, ActionType.ItemBounty_Silas, () =>
            {
                if (!IsDestroyed)
                    PlayParticleEffect(PlayScript.PortalExit, Guid);
            });
            chain.EnqueueChain();
        }

        /// <summary>
        /// Whether his player is still here for him: online and in the world, not in portal space, in his variation, and within
        /// the pet leash (pet_owner_max_follow_distance_m). A portal, a recall, a death or a variation change takes them out of it.
        /// </summary>
        public bool IsWithPlayer()
        {
            var player = P_PetOwner;
            if (player == null || player.IsLoggingOut || player.Teleporting || player.PhysicsObj == null || PhysicsObj == null
                || player.CurrentLandblock == null || CurrentLandblock == null
                || !ReferenceEquals(PlayerManager.GetOnlinePlayer(PlayerGuid), player))
                return false;

            // the physics distance ignores the variation: a sibling layer at the same coordinates is not with his player
            if (!VariationManager.SameVariationForVisibility(VariationManager.GetEffectiveVariationForVisibility(this),
                    VariationManager.GetEffectiveVariationForVisibility(player)))
                return false;

            return GetCylinderDistance(player) <= PetFollowMaxDistanceMeters;
        }

        /// <summary>
        /// Every monster tick (Monster_Tick sends passive pets here): his movement as a passive pet's, and once a second the
        /// check whether to stay and whether to catch up with his player. Never Pet's own SlowTick: its leash only destroys,
        /// and logs an error for an owner who logged out.
        /// </summary>
        public override void Tick(double currentUnixTime)
        {
            NextMonsterTickTime = currentUnixTime + monsterTickInterval;

            if (IsMoving)
            {
                PhysicsObj.update_object();

                UpdatePosition_SyncLocation();

                SendUpdatePosition();
            }

            if (currentUnixTime < nextCheckTime)
                return;
            nextCheckTime = currentUnixTime + CheckSeconds;

            if (IsDestroyed || Leaving)
                return;

            // replaced by another projection, his player gone, or no longer needed: he goes. ItemBounties brings one back
            // wherever he is needed next (SilasHeartbeat).
            if (!ReferenceEquals(For(PlayerGuid), this) || !IsWithPlayer() || !ItemBounties.SilasWanted(P_PetOwner))
            {
                Vanish(IsWithPlayer());
                return;
            }

            if (!IsMoving && GetCylinderDistance(P_PetOwner) > PetFollowMinDistance)
                StartFollowPetOwner();
        }

        /// <summary>
        /// Used: only his own player gets anything (no one else can see him; this keeps it so for a client that learned his
        /// guid). ItemBounties settles the quest and has him speak and go (SpeakAndLeave).
        /// </summary>
        public override void OnActivate(WorldObject activator)
        {
            if (activator is not Player player || player.Guid.Full != PlayerGuid || Leaving || IsDestroyed)
                return;

            ItemBounties.SilasUsed(player, this);
        }

        /// <summary>
        /// Turns to <paramref name="player"/>, says <paramref name="lines"/> one after another (a tell each, to that player
        /// alone), bows and leaves. Nothing else he does from here on.
        /// </summary>
        public void SpeakAndLeave(Player player, IReadOnlyList<string> lines)
        {
            Leaving = true;

            var chain = new ActionChain();
            chain.AddDelaySeconds(Math.Min(Rotate(player), 1.0f));
            for (var i = 0; i < lines.Count; i++)
            {
                if (i > 0)
                    chain.AddDelaySeconds(LineSeconds);
                var line = lines[i];
                chain.AddAction(this, ActionType.ItemBounty_Silas, () => TellPlayer(player, line));
            }
            chain.AddDelaySeconds(1.5);
            EnqueueMotion(chain, MotionCommand.BowDeep);
            chain.AddAction(this, ActionType.ItemBounty_Silas, () => Vanish(true));
            chain.EnqueueChain();
        }

        /// <summary>One line to his player, as a tell ("Projection of Silas tells you, ..."), if they are still connected.</summary>
        private void TellPlayer(Player player, string line)
        {
            var session = player?.Session;
            if (session == null || IsDestroyed)
                return;
            session.Network.EnqueueSend(new GameEventTell(this, line, player, ChatMessageType.Tell));
        }

        /// <summary>
        /// Leaves: with <paramref name="seen"/> (his player is there to see it) a swirl and gone a moment later, else gone at
        /// once. Forgotten as the one with his player either way (Destroy).
        /// </summary>
        public void Vanish(bool seen)
        {
            if (IsDestroyed)
                return;
            Leaving = true;

            if (!seen)
            {
                Destroy();
                return;
            }

            PlayParticleEffect(PlayScript.PortalEntry, Guid);
            var chain = new ActionChain();
            chain.AddDelaySeconds(1.0);
            chain.AddAction(this, ActionType.ItemBounty_Silas, () => Destroy());
            chain.EnqueueChain();
        }

        /// <summary>
        /// Sends away a projection that is no longer with his player and can't tell on his own - one left behind on a landblock
        /// that stopped ticking. On his own landblock's thread, or the world thread between ticks.
        /// </summary>
        public void SendAway()
        {
            Leaving = true;
            LandblockManager.RunOnThreadFor(this, ActionType.ItemBounty_Silas, () => Vanish(false));
        }

        public override void Destroy(bool raiseNotifyOfDestructionEvent = true, bool fromLandblockUnload = false, bool enqueueDatabaseRemove = true)
        {
            // no longer the one with his player (a newer one stays registered)
            byPlayer.TryRemove(new KeyValuePair<uint, SilasProjection>(PlayerGuid, this));

            base.Destroy(raiseNotifyOfDestructionEvent, fromLandblockUnload, enqueueDatabaseRemove);
        }
    }
}
