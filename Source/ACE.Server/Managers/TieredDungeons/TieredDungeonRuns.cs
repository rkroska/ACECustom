using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Common;
using ACE.Common.Extensions;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.TieredDungeons
{
    /// <summary>
    /// Room credit and pay for a tiered dungeon run (owner 2026-10-09).
    ///
    /// Credit works as in retail (owner 2026-12-12): a room is credited to the player who walks through its exit portal.
    /// The earlier rule (credit the players standing in the room when its last wave passed, and only those who had damaged
    /// a quarter of its monsters) lost rooms for players who had fought through them but died or were walking back at the
    /// moment it cleared. Room clears are still tallied, for the carry rule's top tier and the balance log.
    ///
    /// Everything here runs inside the tier scope of the acting object (a room coordinator, the tier Arbitrator), so the
    /// credit flags are tier-tagged like every other flag. Only the account's reward charges are shared across tiers.
    /// </summary>
    public static class TieredDungeonRuns
    {
        private static readonly log4net.ILog log =
            log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>Marks the start of a player's current run: stamped when the first room is credited.</summary>
        public const string RunQuest = "TieredColoRun";

        /// <summary>A credit belongs to the current run only this long after the run's first room (the arena lock is one hour).</summary>
        public const int RunWindowSeconds = 3900;

        private static bool contentChecked, contentOk;

        /// <summary>
        /// The credit flags need their world quest rows (Database/Updates/World/2026-10-09-00-Tiered-Colosseum.sql).
        /// Without them SetQuestCompletions silently stores every credit as 0. A missing row is logged as an error and nothing is credited or paid.
        /// </summary>
        private static bool ContentReady()
        {
            if (contentChecked)
                return contentOk;

            var missing = new[] { TieredDungeonRegistry.RoomCreditQuest, TieredDungeonRegistry.TopTierQuest, RunQuest,
                TieredDungeonRegistry.ClaimQuest, TieredDungeonRegistry.ClaimTierQuest }
                .Where(q => Database.DatabaseManager.World.GetCachedQuest(q) == null).ToList();
            if (WeaponScaling.WeaponScalingManager.GetTier(TieredDungeonRegistry.MinTier) == null)
                missing.Add("weapon scaling tier rows");

            contentOk = missing.Count == 0;
            contentChecked = contentOk;   // keep checking until the content is there
            if (!contentOk)
                log.Error($"[TIERED] tiered dungeon content is missing ({string.Join(", ", missing)}) - no room is credited and nothing is paid. Apply 2026-10-09-00-Tiered-Colosseum.sql.");
            return contentOk;
        }

        /// <summary>Players this far from the coordinator along the arena's long axis are in its room (rooms are 90 apart).</summary>
        private const float RoomHalfDepth = 45f;

        // ------------------------------------------------------------------ who fought in a room (owner 2026-11-11)
        //
        // Every kill in a tier copy room records which players (or their pets) damaged it, and each heal that restores
        // health to ANOTHER player standing in the room counts for the healer. Since 2026-12-12 this no longer decides
        // credit (the exit portal does); it keeps the highest tier among everyone who contributed, so the carry rule sees
        // a higher-tier helper even when that helper never walks through the room's exit, and it feeds the balance log.

        private sealed class RoomTally
        {
            public double Started;
            public double LastActivity;
            public int Kills;
            public int TopTier;
            public readonly Dictionary<uint, int> Tags = new();
        }

        /// <summary>A room with no kill or heal for this long belongs to a finished or abandoned run: the next activity
        /// starts a fresh tally. Inside a run the gap between kills in one room is seconds to a couple of minutes.</summary>
        public const int RoomIdleResetSeconds = 600;

        private static readonly object tallyLock = new();
        private static readonly Dictionary<(ushort Landblock, int Variation, int Room), RoomTally> tallies = new();

        /// <summary>True when an existing tally is stale and the next activity must start a new one.</summary>
        public static bool IsStaleTally(double started, double lastActivity, double now)
            => now - lastActivity > RoomIdleResetSeconds || now - started > RunWindowSeconds;

        /// <summary>The live tally for a room, a fresh one when there is none or it is stale. Call under tallyLock.</summary>
        private static RoomTally TallyFor((ushort, int, int) key, double now)
        {
            if (!tallies.TryGetValue(key, out var tally) || IsStaleTally(tally.Started, tally.LastActivity, now))
                tallies[key] = tally = new RoomTally { Started = now };
            tally.LastActivity = now;
            return tally;
        }

        /// <summary>Called for every creature death. Does nothing unless the creature belongs to a tier copy room.</summary>
        public static void OnMonsterDied(Creature victim)
        {
            try
            {
                if (victim == null || victim is Player || victim is Pet)
                    return;
                var room = TieredDungeonRegistry.RoomOf(victim);
                var pos = victim.Location;
                if (room <= 0 || pos?.Variation == null)
                    return;

                var fought = new Dictionary<uint, int>();   // player guid -> player tier
                foreach (var d in victim.DamageHistory.Damagers)
                {
                    if (d == null || d.TotalDamage <= 0)
                        continue;
                    if (d.TryGetPetOwnerOrAttacker() is Player player && !fought.ContainsKey(player.Guid.Full))
                        fought[player.Guid.Full] = TieredDungeonRegistry.PlayerTier(player);
                }

                var key = (pos.LandblockId.Landblock, pos.Variation.Value, room);
                lock (tallyLock)
                {
                    var tally = TallyFor(key, Time.GetUnixTime());
                    tally.Kills++;
                    foreach (var kv in fought)
                    {
                        tally.Tags[kv.Key] = tally.Tags.GetValueOrDefault(kv.Key) + 1;
                        tally.TopTier = Math.Max(tally.TopTier, kv.Value);
                    }
                }
            }
            catch (Exception ex)
            {
                log.Error($"[TIERED] OnMonsterDied: {ex}");
            }
        }

        /// <summary>
        /// Called when a player's heal spell or healing kit restores health to a creature. Counts as one tag for the healer
        /// when the target is ANOTHER player and the healer stands in a tier copy room; nothing anywhere else.
        /// </summary>
        public static void OnPlayerHealed(Player healer, Creature target, long amount)
        {
            try
            {
                if (healer == null || amount <= 0 || target is not Player || ReferenceEquals(healer, target))
                    return;
                var pos = healer.Location;
                var dungeon = pos == null ? null : TieredDungeonRegistry.FindCopyAt(pos.LandblockId.Landblock, pos.Variation);
                if (dungeon == null || !dungeon.Arenas.Contains(pos.LandblockId.Landblock))
                    return;
                var room = TieredDungeonRegistry.RoomAt(dungeon, pos.PositionY);
                if (room <= 0)
                    return;

                // the healed player must be in the same copy (landblock + tier) and the same room: healing someone in the
                // next room, or a friend parked elsewhere, is not taking part in this room
                var tpos = target.Location;
                if (tpos == null || tpos.LandblockId.Landblock != pos.LandblockId.Landblock || tpos.Variation != pos.Variation
                    || TieredDungeonRegistry.RoomAt(dungeon, tpos.PositionY) != room)
                    return;

                var tier = TieredDungeonRegistry.PlayerTier(healer);
                lock (tallyLock)
                {
                    var tally = TallyFor((pos.LandblockId.Landblock, pos.Variation.Value, room), Time.GetUnixTime());
                    tally.Tags[healer.Guid.Full] = tally.Tags.GetValueOrDefault(healer.Guid.Full) + 1;
                    tally.TopTier = Math.Max(tally.TopTier, tier);
                }
            }
            catch (Exception ex)
            {
                log.Error($"[TIERED] OnPlayerHealed: {ex}");
            }
        }

        /// <summary>Takes the tally of a room that just cleared. Clearing the first room starts a run, so stale tallies left in
        /// that arena by an earlier, abandoned run are dropped too (only stale ones: anything still active is kept).</summary>
        private static RoomTally TakeTally(ushort landblock, int variation, int room, int firstRoom)
        {
            lock (tallyLock)
            {
                tallies.Remove((landblock, variation, room), out var tally);
                if (room == firstRoom)
                {
                    var now = Time.GetUnixTime();
                    foreach (var k in tallies.Where(kv => kv.Key.Landblock == landblock && kv.Key.Variation == variation
                                                          && IsStaleTally(kv.Value.Started, kv.Value.LastActivity, now))
                                             .Select(kv => kv.Key).ToList())
                        tallies.Remove(k);
                }
                return tally;
            }
        }

        // Rooms cleared in the last run window, with the highest tier among everyone who fought in them and who was there.
        // Read when a player takes the room's exit portal, so the carry rule sees a higher-tier helper who never walked
        // through it. An arena landblock holds one group's run at a time, and every run starts by clearing the first room,
        // so the latest first-room clear of an arena marks where its current run began: clears from before it belong to an
        // earlier party and are ignored. A clear's top tier counts for a player who took part in any clear of this arena
        // run (fought, healed or stood in the room), so a member who died and missed one fight still counts, while a player
        // who only walks through another party's open exits keeps their own tier.
        private sealed record ClearedRoom(double Time, int TopTier, HashSet<uint> Party);
        private static readonly Dictionary<(ushort Landblock, int Variation, int Room), ClearedRoom> cleared = new();

        // The arena run each player's run belongs to: the arena and the time of the first-room clear they went through.
        // Taking a first-room exit of a different arena run starts the player over. Held in memory only: after a restart
        // a first-room clear newer than the player's run start still starts them over.
        private sealed record RunArena(ushort Landblock, int Variation, double Start, double Seen);
        private static readonly Dictionary<(uint Player, int Variation), RunArena> runArenas = new();

        /// <summary>
        /// Called for every LocalSignal an object sends. Does nothing unless the sender is inside a tier copy and the
        /// signal is that dungeon's room-cleared signal. Credits nobody (the exit portal does, see OnExitPortal): it closes
        /// the room's tally, keeps its top tier for the players who take the exit, and writes the balance line.
        /// </summary>
        public static void OnLocalSignal(WorldObject source, string signal)
        {
            if (TieredDungeonRegistry.ScopeTier < TieredDungeonRegistry.MinTier || source?.Location?.Variation == null || string.IsNullOrEmpty(signal))
                return;

            var dungeon = TieredDungeonRegistry.FindCopyAt(source.Location.LandblockId.Landblock, source.Location.Variation);
            if (dungeon == null || !signal.Equals(dungeon.RoomClearedSignal, StringComparison.OrdinalIgnoreCase))
                return;

            var room = TieredDungeonRegistry.RoomAt(dungeon, source.Location.PositionY);
            var landblock = source.CurrentLandblock;
            if (room == 0 || landblock == null)
                return;

            var lb = source.Location.LandblockId.Landblock;
            var variation = source.Location.Variation.Value;
            var tally = TakeTally(lb, variation, room, dungeon.FirstRoom);
            var now = Time.GetUnixTime();
            var inRoom = landblock.players
                .Where(p => p?.Location != null && Math.Abs(p.Location.PositionY - source.Location.PositionY) <= RoomHalfDepth)
                .ToList();

            // the party of this clear: everyone who fought or healed here, and everyone standing in the room when it cleared
            var party = new HashSet<uint>(inRoom.Select(p => p.Guid.Full));
            if (tally != null)
                party.UnionWith(tally.Tags.Keys);
            // a higher-tier player who stood in the room counts for the carry rule even with no damage or heals
            var top = Math.Max(tally?.TopTier ?? 0, inRoom.Select(TieredDungeonRegistry.PlayerTier).DefaultIfEmpty(0).Max());
            lock (tallyLock)
            {
                foreach (var k in cleared.Where(kv => now - kv.Value.Time > RunWindowSeconds).Select(kv => kv.Key).ToList())
                    cleared.Remove(k);
                cleared[(lb, variation, room)] = new ClearedRoom(now, top, party);
            }

            // balance data: one line per cleared room, with what each player in the room did there
            var present = inRoom
                .Select(p => $"{p.Name} (T{TieredDungeonRegistry.PlayerTier(p)}, {tally?.Tags.GetValueOrDefault(p.Guid.Full) ?? 0} tags)")
                .ToList();
            log.Info($"[TIERED] {dungeon.Name} T{TieredDungeonRegistry.ScopeTier} room {room} cleared in 0x{lb:X4}: {tally?.Kills ?? 0} monsters, in the room: {(present.Count == 0 ? "nobody" : string.Join(", ", present))}, top tier {top}");
        }

        /// <summary>
        /// Called when a player takes a portal (Portal.ActOnUse, before the teleport). Credits the room when the portal is
        /// one of a tier copy's exit portals, as in retail (owner 2026-12-12). Does nothing anywhere else.
        /// </summary>
        public static void OnExitPortal(WorldObject portal, Player player)
        {
            try
            {
                var pos = portal?.Location;
                if (player == null || pos?.Variation == null)
                    return;
                var dungeon = TieredDungeonRegistry.FindCopyAt(pos.LandblockId.Landblock, pos.Variation);
                if (dungeon == null || !dungeon.Arenas.Contains(pos.LandblockId.Landblock))
                    return;
                var room = dungeon.ExitPortalRoom(portal.WeenieClassId);
                if (room < dungeon.FirstRoom || room > dungeon.RoomCount)
                    return;

                // the credit flags are tier-tagged like every other flag: run inside the portal's tier scope
                using var tierScope = TieredDungeonRegistry.EnterScope(portal);
                if (!ContentReady())
                    return;

                var quests = player.QuestManager;
                var now = (uint)Time.GetUnixTime();
                var lb = pos.LandblockId.Landblock;
                var variation = pos.Variation.Value;
                ClearedRoom arenaStart;
                var tookPart = false;
                var runTop = 0;
                lock (tallyLock)
                {
                    cleared.TryGetValue((lb, variation, dungeon.FirstRoom), out arenaStart);
                    if (arenaStart != null && now - arenaStart.Time > RunWindowSeconds)
                        arenaStart = null;
                    // took part in a clear of this arena's current run; if so, every clear of that run counts for the carry
                    // rule (also one the player missed before rejoining the fight)
                    if (arenaStart != null)
                    {
                        var runClears = cleared.Where(kv => kv.Key.Landblock == lb && kv.Key.Variation == variation && kv.Value.Time >= arenaStart.Time)
                            .Select(kv => kv.Value).ToList();
                        tookPart = runClears.Any(c => c.Party.Contains(player.Guid.Full));
                        if (tookPart)
                            runTop = runClears.Max(c => c.TopTier);
                    }
                }

                var run = quests.GetQuest(QuestManager.GetQuestName(RunQuest));
                var inRun = run != null && now - run.LastTimeCompleted <= RunWindowSeconds;

                // A run starts at the first room's exit and lasts the run window. Taking the first exit again inside the
                // window (back in after a death) keeps the run, so walking back through the open portals loses nothing.
                // But when this first-room exit belongs to a different arena run than the player's (a new group cleared the
                // first room again, or another arena), start over, so an old run's credits and helper tier stay out.
                if (room == dungeon.FirstRoom)
                {
                    var here = new RunArena(lb, variation, arenaStart?.Time ?? 0, now);
                    lock (tallyLock)
                    {
                        foreach (var k in runArenas.Where(kv => now - kv.Value.Seen > RunWindowSeconds).Select(kv => kv.Key).ToList())
                            runArenas.Remove(k);
                        if (inRun && runArenas.TryGetValue((player.Guid.Full, variation), out var mine)
                            ? mine.Landblock != here.Landblock || mine.Variation != here.Variation || mine.Start != here.Start
                            // nothing remembered (a restart): a first-room clear after the run began is a new arena run
                            : inRun && arenaStart != null && (uint)arenaStart.Time > run.LastTimeCompleted)
                            inRun = false;
                        runArenas[(player.Guid.Full, variation)] = here;
                    }
                }

                var bits = 0;
                if (inRun)
                    bits = quests.GetCurrentSolves(TieredDungeonRegistry.RoomCreditQuest);
                else if (room == dungeon.FirstRoom)
                {
                    quests.Erase(RunQuest);
                    quests.Stamp(RunQuest);
                }
                else
                    return;   // no run (an old run ran out): the first room's exit starts one

                // the highest tier of this player, of the run so far, and of everyone in any clear of this arena's current
                // run, when this player took part in that run (a clear from before the latest first-room clear was another
                // party's)
                var playerTier = TieredDungeonRegistry.PlayerTier(player);
                var top = playerTier;
                if (inRun)
                    top = Math.Max(top, quests.GetCurrentSolves(TieredDungeonRegistry.TopTierQuest));
                if (tookPart)
                    top = Math.Max(top, runTop);

                bits |= 1 << (room - 1);
                quests.SetQuestCompletions(TieredDungeonRegistry.RoomCreditQuest, bits);
                quests.SetQuestCompletions(TieredDungeonRegistry.TopTierQuest, top);
                var furthest = TieredDungeonRegistry.FurthestRoom(bits, dungeon.FirstRoom, dungeon.RoomCount);
                KeepBestClaim(player, dungeon, furthest, top);

                log.Info($"[TIERED] {dungeon.Name} T{TieredDungeonRegistry.ScopeTier} room {room} exit: {player.Name} (T{playerTier}) credited, furthest room {furthest}, top tier {top}");
            }
            catch (Exception ex)
            {
                log.Error($"[TIERED] OnExitPortal: {ex}");
            }
        }

        /// <summary>
        /// Copies the current run into the player's unclaimed reward when it is worth more than what waits there. The
        /// run's own flags are reset by the next run; the claim is only cleared when the Arbitrator settles it.
        /// </summary>
        private static void KeepBestClaim(Player player, TieredDungeon dungeon, int room, int topTier)
        {
            var quests = player.QuestManager;
            var tier = TieredDungeonRegistry.ScopeTier;
            var playerTier = TieredDungeonRegistry.PlayerTier(player);
            int Worth(int r, int top) => TieredDungeonRegistry.ScaleCoins(
                TieredDungeonRegistry.CoinsForRoom(ServerConfig.tiered_dungeon_pay_table.Value, r),
                TieredDungeonRegistry.PayPercent(ServerConfig.tiered_dungeon_pay_percents.Value, tier, playerTier, Math.Max(playerTier, top)));

            var claimedRoom = quests.GetCurrentSolves(TieredDungeonRegistry.ClaimQuest);
            var claimedTier = quests.GetCurrentSolves(TieredDungeonRegistry.ClaimTierQuest);
            if (!TieredDungeonRegistry.ReplacesClaim(Worth(room, topTier), room, Worth(claimedRoom, claimedTier), claimedRoom))
                return;

            quests.SetQuestCompletions(TieredDungeonRegistry.ClaimQuest, room);
            quests.SetQuestCompletions(TieredDungeonRegistry.ClaimTierQuest, topTier);
        }

        /// <summary>
        /// The tier Arbitrator's pay action (EmoteType.AwardTieredDungeonPay). For the furthest room the player was
        /// credited with, gives the reward item (or, with tiered_dungeon_reward_wcid 0, banks Prestige Coins) for one of
        /// the account's reward charges. Credits and charge are kept whenever the reward cannot be delivered.
        /// </summary>
        public static void Pay(WorldObject npc, Player player)
        {
            if (player?.Account == null || npc?.Location == null)
                return;

            var tier = TieredDungeonRegistry.ScopeTier;
            var dungeon = TieredDungeonRegistry.FindCopyAt(npc.Location.LandblockId.Landblock, npc.Location.Variation);
            if (tier < TieredDungeonRegistry.MinTier || dungeon == null)
                return;

            if (!ContentReady())
            {
                TellUnavailable(npc, player);
                return;
            }

            var quests = player.QuestManager;

            // The best unclaimed run (OnLocalSignal) waits here until claimed - an account may be out of charges for
            // hours, so it must not expire at the Arbitrator or be wiped by another run.
            var furthest = quests.GetCurrentSolves(TieredDungeonRegistry.ClaimQuest);
            if (furthest == 0)
            {
                Tell(npc, player, "You have no arena rooms to your name. Clear the rooms with your fellowship and return to me.");
                return;
            }

            var table = ServerConfig.tiered_dungeon_pay_table.Value;
            var lowest = TieredDungeonRegistry.LowestPayRoom(table, dungeon.FirstRoom, dungeon.RoomCount);
            if (lowest == 0)
            {
                log.Error($"[TIERED] tiered_dungeon_pay_table \"{table}\" lists no room with a reward - nothing paid, credits kept.");
                TellUnavailable(npc, player);
                return;
            }

            var rewardWcid = ServerConfig.tiered_dungeon_reward_wcid.Value;
            var fullAmount = TieredDungeonRegistry.CoinsForRoom(table, furthest);
            if (rewardWcid == 0)
                // coin mode: the table is in T11 coins; each tier above pays the per-kill tier step more (owner 2026-11-11)
                fullAmount = TieredDungeonRegistry.ScaleForTier(fullAmount, tier, ServerConfig.zc_pcoin_kill_tier_step.Value);

            if (fullAmount <= 0)
            {
                Tell(npc, player, $"You reached room {furthest}, and there is no reward for that room. The first reward is for room {lowest}.");
                return;
            }

            var playerTier = TieredDungeonRegistry.PlayerTier(player);
            var topTier = Math.Max(playerTier, quests.GetCurrentSolves(TieredDungeonRegistry.ClaimTierQuest));
            var percents = ServerConfig.tiered_dungeon_pay_percents.Value;
            if (TieredDungeonRegistry.PayPercent(percents, tier, tier, tier) <= 0)
            {
                // the setting cannot be read (an on-tier player would get nothing): keep the credits, pay no one
                log.Error($"[TIERED] tiered_dungeon_pay_percents \"{percents}\" gives an on-tier player 0 percent - nothing paid, credits kept.");
                TellUnavailable(npc, player);
                return;
            }
            var percent = TieredDungeonRegistry.PayPercent(percents, tier, playerTier, topTier);
            var amount = TieredDungeonRegistry.ScaleCoins(fullAmount, percent);

            if (amount <= 0)
            {
                // nothing to give, so no charge is spent; the run is settled
                SettleRun(quests);
                Tell(npc, player, topTier > playerTier
                    ? "Your fellowship was carried by one far beyond this arena. There is no reward in that."
                    : "This arena is far beneath you. There is no reward for it.");
                return;
            }

            // everything that can refuse the reward is checked before a charge is spent
            string rewardName = null;
            if (rewardWcid == 0)
            {
                // a locked bank refuses the write (/banklock)
                if (player.IsBankLocked)
                {
                    Tell(npc, player, "Your bank is locked, so I cannot pay you. Unlock it and ask me again; your rooms are kept.");
                    return;
                }
            }
            else
            {
                var weenie = rewardWcid > 0 && rewardWcid <= uint.MaxValue ? Database.DatabaseManager.World.GetCachedWeenie((uint)rewardWcid) : null;
                if (weenie == null)
                {
                    log.Error($"[TIERED] tiered_dungeon_reward_wcid {rewardWcid} is not a weenie - nothing paid, credits kept.");
                    TellUnavailable(npc, player);
                    return;
                }
                rewardName = amount > 1 ? weenie.GetPluralName() : weenie.GetName();

                // a carry limit would stop the hand-over part way through and the rest would be lost
                var carryLimit = weenie.GetProperty(PropertyInt.Unique);
                if (carryLimit != null && player.GetNumInventoryItemsOfWCID((uint)rewardWcid) + amount > carryLimit)
                {
                    Tell(npc, player, $"You cannot carry {amount} more {rewardName}. Use or store what you have and ask me again; your rooms are kept.");
                    return;
                }

                var toReceive = new ItemsToReceive(player);
                toReceive.Add((uint)rewardWcid, amount, true);
                if (toReceive.PlayerExceedsLimits)
                {
                    Tell(npc, player, toReceive.PlayerExceedsAvailableBurden
                        ? "You are too encumbered to carry your reward. Lighten your load and ask me again; your rooms are kept."
                        : "Your packs are full. Make some room and ask me again; your rooms are kept.");
                    return;
                }
            }

            var maxCharges = TieredDungeonRegistry.ClampCharges(ServerConfig.tiered_dungeon_reward_charges.Value);
            var refill = TieredDungeonRegistry.RefillPeriod(ServerConfig.tiered_dungeon_reward_refill_hours.Value);
            var accountId = player.Account.AccountId;

            if (!TieredDungeonCharges.TrySpend(accountId, maxCharges, refill, out var charge))
            {
                Tell(npc, player, "I cannot reward you at the moment. Your rooms are kept; ask me again later.");
                return;
            }
            if (!charge.Spent)
            {
                Tell(npc, player, $"You have no reward charges left. The next one returns in {Wait(charge.NextIn)}; come back then and I will honor room {furthest}.");
                return;
            }

            if (rewardWcid == 0)
                player.BankedPrestigeCoins = (player.BankedPrestigeCoins ?? 0) + amount;
            else
            {
                var given = 0;
                try
                {
                    given = player.GiveCountedReward(npc, (uint)rewardWcid, amount);
                }
                catch (Exception ex)
                {
                    log.Error($"[TIERED] giving {amount} of {rewardWcid} to {player.Name} failed: {ex}");
                }
                if (given <= 0)
                {
                    TieredDungeonCharges.Refund(accountId, charge);
                    Tell(npc, player, "I could not hand you your reward. Your rooms are kept; make some room and ask me again.");
                    return;
                }
                if (given < amount)
                {
                    log.Error($"[TIERED] {player.Name} received only {given} of {amount} of {rewardWcid}");
                    player.SendMessage($"Only {given} of your {amount} {rewardName} could be handed over. Tell a staff member.", ChatMessageType.Broadcast);
                }
                amount = given;
            }

            SettleRun(quests);

            // the reward is really given and the run is settled (its credits are gone, so it cannot pay twice): count one clear
            // a counter problem (for example the quest table cannot be read) must never skip the payout messages below
            try
            {
                ACE.Server.Managers.ActivityCounters.Increment(player, ClearsCounterKey);
            }
            catch (Exception ex)
            {
                log.Error($"[TIERED] could not count the clear ({ClearsCounterKey}) for {player.Name}: {ex}");
            }

            var reduced = percent < 100 ? $" ({percent} percent of the full reward)" : "";
            Tell(npc, player, $"Well fought. You cleared room {furthest}.");
            player.SendMessage(rewardWcid == 0
                ? $"You have won {amount} Prestige Coin{(amount == 1 ? "" : "s")}{reduced}. They are in your bank."
                : $"{npc.Name} gives you {amount} {rewardName}{reduced}.", ChatMessageType.Broadcast);
            player.SendMessage(charge.Left > 0
                ? $"Reward charges left on your account: {charge.Left} of {maxCharges}."
                : $"You have no reward charges left. The next one returns in {Wait(charge.NextIn)}.", ChatMessageType.Broadcast);

            log.Info($"[TIERED] {player.Name} (account {accountId}) paid {amount} of {(rewardWcid == 0 ? "Prestige Coins" : $"wcid {rewardWcid}")}: {dungeon.Name} T{tier}, room {furthest}, player tier {playerTier}, top tier {topTier}, {percent} pct, {charge.Left} charge(s) left");
        }

        /// <summary>Activity counter (ActivityCounters) of paid Tiered Colosseum clears.</summary>
        internal const string ClearsCounterKey = "tiered_colo_clears";

        /// <summary>The quest flags a settled run erases. The activity counter is deliberately not one of them.</summary>
        internal static IEnumerable<string> SettledQuests => new[]
        {
            TieredDungeonRegistry.RoomCreditQuest,
            TieredDungeonRegistry.TopTierQuest,
            RunQuest,
            TieredDungeonRegistry.ClaimQuest,
            TieredDungeonRegistry.ClaimTierQuest,
        };

        private static void SettleRun(QuestManager quests)
        {
            foreach (var name in SettledQuests)
                quests.Erase(name);
        }

        /// <summary>A wait in words, in whole minutes, rounded up.</summary>
        private static string Wait(TimeSpan time)
            => TimeSpan.FromMinutes(Math.Max(1, Math.Ceiling(time.TotalMinutes))).GetFriendlyString().Trim();

        private static void TellUnavailable(WorldObject npc, Player player)
            => Tell(npc, player, "I cannot reward anyone at the moment. Please tell an admin.");

        private static void Tell(WorldObject npc, Player player, string message)
            => player.SendMessage($"{npc.Name} tells you, \"{message}\"", ChatMessageType.Tell);
    }
}
