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
    /// Retail credits a room when a player walks through its exit portal, and those portals stay open - a late joiner
    /// could walk the whole arena in minutes and claim full pay. A tier copy credits the players STANDING IN the room
    /// when its last wave passes, and pays from those credits.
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
        // Standing in a room when it clears is not enough: an idle character in the corner would be paid in full. Every
        // kill in a tier copy room records which players (or their pets) damaged it; when the room clears, only players who
        // damaged at least tiered_dungeon_min_room_tag_share of its monsters are credited. Counting monsters rather than
        // damage keeps a weak player who fights in a strong group eligible (same-tier damage spreads about 37:1).
        // Healing counts the same way (review 2026-11-11): each heal that restores health to ANOTHER player standing in
        // the room is one tag, so a pure healer can qualify while an idle character still cannot.
        //
        // The tally also keeps the highest tier among everyone who contributed - damaged a monster or healed - so the
        // carry rule sees a higher-tier helper even when that helper is not credited (stays under the share, or leaves
        // before the room clears).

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

        /// <summary>
        /// Called for every LocalSignal an object sends. Does nothing unless the sender is inside a tier copy and the
        /// signal is that dungeon's room-cleared signal.
        /// </summary>
        public static void OnLocalSignal(WorldObject source, string signal)
        {
            if (TieredDungeonRegistry.ScopeTier < TieredDungeonRegistry.MinTier || source?.Location == null || string.IsNullOrEmpty(signal))
                return;

            var dungeon = TieredDungeonRegistry.FindCopyAt(source.Location.LandblockId.Landblock, source.Location.Variation);
            if (dungeon == null || !signal.Equals(dungeon.RoomClearedSignal, StringComparison.OrdinalIgnoreCase))
                return;

            var room = TieredDungeonRegistry.RoomAt(dungeon, source.Location.PositionY);
            var landblock = source.CurrentLandblock;
            if (room == 0 || landblock == null || !ContentReady())
                return;

            var present = landblock.players
                .Where(p => p?.Location != null && Math.Abs(p.Location.PositionY - source.Location.PositionY) <= RoomHalfDepth)
                .ToList();

            // only players who fought in the room (see RoomTally)
            var tally = TakeTally(source.Location.LandblockId.Landblock, source.Location.Variation.Value, room, dungeon.FirstRoom);
            var share = ServerConfig.tiered_dungeon_min_room_tag_share.Value;
            if (share > 0 && (tally == null || tally.Kills == 0))
            {
                // Fail CLOSED: with no record of who fought, nobody is credited. Crediting by presence here would hand an
                // idle character full pay whenever the tally goes missing, and the guard would switch itself off quietly.
                if (present.Count > 0)
                    log.Error($"[TIERED] {dungeon.Name} T{TieredDungeonRegistry.ScopeTier} room {room} in 0x{source.Location.LandblockId.Landblock:X4} cleared with no kills recorded - nobody credited: {string.Join(", ", present.Select(p => p.Name))}");
                return;
            }
            if (share > 0)
            {
                var need = TieredDungeonRegistry.RequiredTags(tally.Kills, share);
                var idle = present.Where(p => tally.Tags.GetValueOrDefault(p.Guid.Full) < need).ToList();
                if (idle.Count > 0)
                {
                    log.Info($"[TIERED] {dungeon.Name} T{TieredDungeonRegistry.ScopeTier} room {room}: not credited (damaged under {need} of {tally.Kills}): {string.Join(", ", idle.Select(p => $"{p.Name} {tally.Tags.GetValueOrDefault(p.Guid.Full)}"))}");
                    present = present.Except(idle).ToList();
                }
            }
            var now = (uint)Time.GetUnixTime();
            var runName = QuestManager.GetQuestName(RunQuest);   // tier-tagged by the scope

            // the highest tier among everyone who CONTRIBUTED to this room (credited or not - a carry who stays under the
            // share or leaves before the clear still counts), the players credited now, and whatever each already carries
            var top = tally?.TopTier ?? 0;
            foreach (var p in present)
            {
                var run = p.QuestManager.GetQuest(runName);
                var inRun = room != dungeon.FirstRoom && run != null && now - run.LastTimeCompleted <= RunWindowSeconds;
                top = Math.Max(top, TieredDungeonRegistry.PlayerTier(p));
                if (inRun)
                    top = Math.Max(top, p.QuestManager.GetCurrentSolves(TieredDungeonRegistry.TopTierQuest));
            }

            foreach (var p in present)
            {
                var run = p.QuestManager.GetQuest(runName);
                var bits = 0;

                // The first room starts a new run. A credit for a later room joins the run only while that run is still
                // inside its window, so credits left over from an older run never combine with this one.
                if (room == dungeon.FirstRoom)
                {
                    p.QuestManager.Erase(RunQuest);
                    p.QuestManager.Stamp(RunQuest);
                }
                else if (run != null && now - run.LastTimeCompleted <= RunWindowSeconds)
                    bits = p.QuestManager.GetCurrentSolves(TieredDungeonRegistry.RoomCreditQuest);

                bits |= 1 << (room - 1);
                p.QuestManager.SetQuestCompletions(TieredDungeonRegistry.RoomCreditQuest, bits);
                p.QuestManager.SetQuestCompletions(TieredDungeonRegistry.TopTierQuest, top);
                KeepBestClaim(p, dungeon, TieredDungeonRegistry.FurthestRoom(bits, dungeon.FirstRoom, dungeon.RoomCount), top);
            }

            // balance data: one line per cleared room
            var credited = present.Count == 0 ? "nobody" : string.Join(", ", present.Select(p => $"{p.Name} (T{TieredDungeonRegistry.PlayerTier(p)})"));
            log.Info($"[TIERED] {dungeon.Name} T{TieredDungeonRegistry.ScopeTier} room {room} cleared in 0x{source.Location.LandblockId.Landblock:X4}: {tally?.Kills ?? 0} monsters, credited {credited}, top tier {top}");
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

        private static void SettleRun(QuestManager quests)
        {
            quests.Erase(TieredDungeonRegistry.RoomCreditQuest);
            quests.Erase(TieredDungeonRegistry.TopTierQuest);
            quests.Erase(RunQuest);
            quests.Erase(TieredDungeonRegistry.ClaimQuest);
            quests.Erase(TieredDungeonRegistry.ClaimTierQuest);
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
