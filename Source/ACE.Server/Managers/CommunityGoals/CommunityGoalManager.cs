using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

using log4net;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

using ACE.Database;
using ACE.Database.Models.Shard;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity.Actions;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers.CommunityGoals
{
    /// <summary>
    /// Community goals (owner 2026-11-29): the whole server works toward one total - items handed to a goal NPC, or
    /// completions of one quest flag - and reaching it switches server settings to bonus values for a while (double coins
    /// for a day) and pays every contributing account a reward once.
    ///
    /// Rulings (owner, 2026-11-29): quest goals count each account once per round by default (MaxPerAccount 1); the bonus is
    /// all-or-nothing; the reward is paid once per account, to the account's last contributing character, banked even if it
    /// is offline (paid when it is next online); after the bonus a cooldown, then a new round. A dungeon-only coin setting
    /// is NOT part of this: goals drive existing settings.
    ///
    /// Settings are changed through ServerConfig.SetValue (as /modifydouble does) and the value before is kept. At the end
    /// the old value comes back only if the setting still holds the goal's value - a setting an admin changed by hand during
    /// the bonus is left as the admin set it. Two goals never hold the same setting: the second waits.
    ///
    /// Everything is one JSON string in the shard config (StoreKey), saved on every state change and every 30 s while
    /// counts change. Only the stamps an NPC emote gives (StampQuest / IncrementQuest) count for quest goals: admin
    /// commands, random stamps, jail and other system stamps never do.
    /// </summary>
    public static class CommunityGoalManager
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const string StoreKey = "community_goals";

        /// <summary>The economy ledger's label for a contributor reward and for items handed in.</summary>
        public const string LedgerSource = "CommunityGoal";

        private const double TickSeconds = 30;

        private static readonly object _lock = new();
        private static CommunityGoalStore _store = new();
        private static bool _loaded;
        private static bool _loadFailed;
        private static bool _dirty;
        private static DateTime _lastTick = DateTime.MinValue;

        /// <summary>Quest flag (case-insensitive) -> the ids of the goals that count it; rebuilt on every definition change.</summary>
        private static Dictionary<string, List<string>> _questIndex = new(StringComparer.OrdinalIgnoreCase);

        // Explicit settings: a mod (CustomClothingBase) changes Newtonsoft's GLOBAL defaults to camelCase, so the store
        // never relies on them.
        private static readonly JsonSerializerSettings JsonSettings = new()
        {
            ContractResolver = new DefaultContractResolver(),
            Formatting = Formatting.None,
            DateTimeZoneHandling = DateTimeZoneHandling.Utc,
            NullValueHandling = NullValueHandling.Include,
            ObjectCreationHandling = ObjectCreationHandling.Replace,   // never append stored list items to model defaults
        };

        /// <summary>The public goal copy: the same JSON, minus the contributor rosters (the public view never shows them).</summary>
        private static readonly JsonSerializerSettings PublicJsonSettings = new()
        {
            ContractResolver = new NoContributorsResolver(),
            Formatting = Formatting.None,
            DateTimeZoneHandling = DateTimeZoneHandling.Utc,
            NullValueHandling = NullValueHandling.Include,
            ObjectCreationHandling = ObjectCreationHandling.Replace,
        };

        private sealed class NoContributorsResolver : DefaultContractResolver
        {
            protected override JsonProperty CreateProperty(System.Reflection.MemberInfo member, MemberSerialization memberSerialization)
            {
                var prop = base.CreateProperty(member, memberSerialization);
                if (prop.DeclaringType == typeof(CommunityGoal) && prop.PropertyName == nameof(CommunityGoal.Contributors))
                    prop.ShouldSerialize = _ => false;
                return prop;
            }
        }

        // ================================================================== load / save

        /// <summary>Loads the store and puts back any bonus a crash left in the wrong state. Called once at startup.</summary>
        public static void Initialize()
        {
            lock (_lock)
            {
                Load();
                if (_loadFailed)
                    return;

                // Bonus ends whose put-back was not confirmed written before the stop: finish them first. A goal that took the
                // same setting over right after recorded the old value as its own, so putting the old value back here lets the
                // active pass below see that goal's lost write too.
                foreach (var r in _store.Restoring.ToList())
                {
                    var now = CurrentValue(r.Key, r.Type);
                    var held = _store.Goals.Any(g => g.State == GoalState.Active && g.Applied.Any(a => SameSetting(a.Key, r.Key)));
                    switch (CommunityGoalRules.RecoverRestoring(now, r, held))
                    {
                        case RestoreRecovery.PutOriginalBack:
                            if (CommunityGoalRules.TryParse(r.Type, r.Original, out var o) && Set(r.Key, r.Type, o))
                            {
                                // kept even when an active goal took the setting over, until that goal's write is confirmed:
                                // another stop before then finds the same old bonus value and repeats this hand-over
                                log.Info($"[CommunityGoal] {r.GoalId}: put {r.Key} back to {r.Original} after the restart (the bonus had ended)");
                            }
                            else
                                log.Error($"[CommunityGoal] {r.GoalId}: could not put {r.Key} back to {r.Original} after the restart; kept to retry");
                            break;
                        case RestoreRecovery.Confirm:
                            break;
                        default:
                            log.Info($"[CommunityGoal] {r.GoalId}: {r.Key} is {now}; nothing to put back");
                            _store.Restoring.Remove(r);
                            _dirty = true;
                            break;
                    }
                }

                // A bonus that was on when the server stopped: the database may hold the old value (the setting write runs
                // after the store save, a crash can lose it). Put the bonus value back where that write was never confirmed;
                // once it was, the old value means an admin put it back by hand, and it stays. An expired bonus is ended by
                // the first tick. The tick confirms the writes (ConfirmPending).
                foreach (var goal in _store.Goals.Where(g => g.State == GoalState.Active))
                {
                    foreach (var a in goal.Applied)
                    {
                        var now = CurrentValue(a.Key, a.Type);
                        // stored before Written existed: the old code wrote at once, so the bonus value now means it landed
                        if (a.Written == null && now == a.Applied)
                        {
                            a.Written = true;
                            _dirty = true;
                        }
                        switch (CommunityGoalRules.RecoverActive(now, a))
                        {
                            case ActiveRecovery.PutBonusBack when CommunityGoalRules.TryParse(a.Type, a.Applied, out var v) && Set(a.Key, a.Type, v):
                                log.Info($"[CommunityGoal] {goal.Id}: put the bonus value of {a.Key} back ({a.Applied}) after the restart");
                                break;
                            case ActiveRecovery.LeftReverted:
                                log.Warn($"[CommunityGoal] {goal.Id}: {a.Key} is {now}, its old value - put back by hand during the bonus, so it is left as it is");
                                break;
                        }
                    }
                }

                if (_dirty)
                    Save();
            }
        }

        private static void Load()
        {
            _loaded = true;
            _loadFailed = false;
            try
            {
                string json = null;
                if (DatabaseManager.ShardConfig.StringExists(StoreKey))
                    json = DatabaseManager.ShardConfig.GetString(StoreKey)?.Value;
                _store = string.IsNullOrWhiteSpace(json) ? new CommunityGoalStore() : Normalize(JsonConvert.DeserializeObject<CommunityGoalStore>(json, JsonSettings));
            }
            catch (Exception ex)
            {
                // never overwrite a store that could not be read: nothing counts until it is fixed and reloaded
                _loadFailed = true;
                _store = new CommunityGoalStore();
                log.Error($"[CommunityGoal] the stored goals ({StoreKey}) could not be read; community goals are off until fixed and @goal reload: {ex.Message}");
            }
            RebuildIndex();
            Publish();
        }

        private static CommunityGoalStore Normalize(CommunityGoalStore s)
        {
            s ??= new CommunityGoalStore();
            s.Goals ??= new();
            s.Pending ??= new();
            s.Restoring ??= new();
            foreach (var g in s.Goals)
            {
                g.Wcids ??= new();
                g.Settings ??= new();
                g.Contributors ??= new();
                g.Applied ??= new();
                g.Bonuses ??= new();
                g.NpcWcids ??= new();
                g.State ??= GoalState.Off;
            }
            return s;
        }

        private static void Save()
        {
            if (_loadFailed)
                return;
            var json = JsonConvert.SerializeObject(_store, JsonSettings);
            if (DatabaseManager.ShardConfig.StringExists(StoreKey))
                DatabaseManager.ShardConfig.SaveString(new ConfigPropertiesString { Key = StoreKey, Value = json, Description = "Community goals (JSON, CommunityGoalManager)" });
            else
                DatabaseManager.ShardConfig.AddString(StoreKey, json, "Community goals (JSON, CommunityGoalManager)");
            _dirty = false;
            Publish();
        }

        /// <summary>NPC wcid -> goal id, for goals that are running (not off); rebuilt on every save / load.</summary>
        private static volatile Dictionary<uint, string> _npcIndex = new();

        /// <summary>NPC wcid -> the item wcids its goal collects (same goals as _npcIndex).</summary>
        private static volatile Dictionary<uint, HashSet<uint>> _npcItems = new();

        /// <summary>Public view of the running goals (no lock needed to read; the Events page and /bonus use it).</summary>
        private static volatile List<CommunityGoal> _publicGoals = new();

        public static IReadOnlyList<CommunityGoal> PublicGoals => _publicGoals;

        /// <summary>Under _lock: the NPC index, the public goal list, and the live goal bonuses for the bonus engine.</summary>
        private static void Publish()
        {
            var npcs = new Dictionary<uint, string>();
            var items = new Dictionary<uint, HashSet<uint>>();
            foreach (var g in _store.Goals.Where(g => g.State != GoalState.Off))
                foreach (var w in g.NpcWcids)
                    if (npcs.TryAdd(w, g.Id))
                        items[w] = new HashSet<uint>(g.Wcids ?? new List<uint>());
            _npcItems = items;
            _npcIndex = npcs;

            _publicGoals = _store.Goals.Where(g => g.State != GoalState.Off)
                .Select(g => JsonConvert.DeserializeObject<CommunityGoal>(JsonConvert.SerializeObject(g, PublicJsonSettings), PublicJsonSettings))
                .ToList();

            var sources = new List<ACE.Server.Managers.Bonuses.BonusSourceEntry>();
            foreach (var g in _store.Goals.Where(g => g.State == GoalState.Active && g.ActiveUntilUtc.HasValue && g.Bonuses.Count > 0))
            {
                var rules = new List<ACE.Server.Managers.Bonuses.BonusRule>();
                foreach (var b in g.Bonuses)
                    if (ACE.Server.Managers.Bonuses.BonusRewards.TryParse(b.Reward, out var r))
                        rules.Add(new ACE.Server.Managers.Bonuses.BonusRule { Reward = r, Mult = b.Mult });
                sources.Add(new ACE.Server.Managers.Bonuses.BonusSourceEntry
                {
                    // the activation time makes a re-created goal with the same id and round count a new key (its old paid rows never apply)
                    Key = $"goal-{g.Id}-{g.Completions}-{g.ActiveSinceUtc ?? DateTime.UnixEpoch:yyMMddHHmmss}",
                    Name = g.Name,
                    Kind = ACE.Server.Managers.Bonuses.BonusSource.Goal,
                    StartUtc = g.ActiveSinceUtc ?? DateTime.UtcNow.AddMinutes(-1),
                    EndUtc = g.ActiveUntilUtc.Value,
                    Mults = ACE.Server.Managers.Bonuses.BonusSourceEntry.MultsFrom(rules),
                });
            }
            ACE.Server.Managers.Bonuses.BonusManager.SetGoalSources(sources);
        }

        /// <summary>The goal an NPC belongs to: its CommunityGoalId property, else a running goal that lists its wcid. Null = none.</summary>
        public static string GoalIdFor(WorldObject npc)
        {
            if (npc == null)
                return null;
            var id = npc.GetProperty(PropertyString.CommunityGoalId);
            if (!string.IsNullOrEmpty(id))
                return id;
            return _npcIndex.TryGetValue(npc.WeenieClassId, out var g) ? g : null;
        }

        /// <summary>
        /// Whether a give to this NPC goes to its community goal. A goal NPC (CommunityGoalId set) takes every give. An existing
        /// NPC attached by wcid on the Bonuses page only takes the goal's own items; everything else falls through to its normal
        /// Give / Refuse emotes, so its quests keep working while the goal runs.
        /// </summary>
        public static bool TakesGive(WorldObject npc, WorldObject item)
        {
            if (npc == null || item == null)
                return false;
            if (!string.IsNullOrEmpty(npc.GetProperty(PropertyString.CommunityGoalId)))
                return true;
            return _npcItems.TryGetValue(npc.WeenieClassId, out var wcids) && wcids.Contains(item.WeenieClassId);
        }

        private static void RebuildIndex()
        {
            var index = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in _store.Goals.Where(g => g.Kind == GoalKind.Quest && !string.IsNullOrEmpty(g.Quest)))
            {
                if (!index.TryGetValue(g.Quest, out var ids))
                    index[g.Quest] = ids = new List<string>();
                ids.Add(g.Id);
            }
            _questIndex = index;
        }

        private static void EnsureLoaded()
        {
            if (!_loaded)
                Load();
        }

        // ================================================================== tick

        /// <summary>World thread, every world update; does its work every 30 s: bonus ends, cooldowns, time limits, waiting
        /// goals, rewards for contributors who are now online, and the batched save.</summary>
        public static void Tick()
        {
            var now = DateTime.UtcNow;
            if ((now - _lastTick).TotalSeconds < TickSeconds)
                return;
            _lastTick = now;

            var messages = new List<string>();
            List<PendingReward> toPay = null;

            lock (_lock)
            {
                EnsureLoaded();
                if (_loadFailed)
                    return;

                foreach (var goal in _store.Goals)
                {
                    switch (goal.State)
                    {
                        case GoalState.Active:
                            if (CommunityGoalRules.IsDue(goal.ActiveUntilUtc, now))
                                EndBonus(goal, now, messages, "has ended");
                            break;

                        case GoalState.Cooldown:
                            if (CommunityGoalRules.IsDue(goal.CooldownUntilUtc, now))
                            {
                                StartRound(goal, now);
                                messages.Add($"[Community Goal] {goal.Name} is open again: {Describe(goal)}.");
                            }
                            break;

                        case GoalState.Waiting:
                            TryActivate(goal, now, messages);
                            break;

                        case GoalState.Collecting:
                            // the target may have been lowered to (or below) the progress by an edit: that round is reached
                            if (CommunityGoalRules.IsReached(goal.Progress, goal.Target))
                                TryActivate(goal, now, messages);
                            else
                                ExpireIfDue(goal, now, messages);
                            break;
                    }
                }

                // rewards waiting for a character that is online now
                if (_store.Pending.Count > 0)
                {
                    foreach (var p in _store.Pending.ToList())
                    {
                        if (PlayerManager.GetOnlinePlayer(p.CharacterGuid) == null)
                            continue;
                        (toPay ??= new()).Add(p);
                        _store.Pending.Remove(p);
                        _dirty = true;
                    }
                }

                if (_dirty)
                    Save();

                ConfirmPending();
            }

            foreach (var m in messages)
                Broadcast(m);

            if (toPay != null)
                foreach (var p in toPay)
                    PayOnline(p);
        }

        // ================================================================== counting

        /// <summary>
        /// Under _lock: a collecting round whose time limit has passed restarts from 0 (the tick does this too; the counting
        /// paths call it first so a contribution can never complete an expired round). True when it restarted.
        /// </summary>
        private static bool ExpireIfDue(CommunityGoal goal, DateTime now, List<string> messages)
        {
            if (goal == null || goal.State != GoalState.Collecting || !CommunityGoalRules.WindowExpired(goal.RoundStartedUtc, goal.WindowHours, now))
                return false;
            messages.Add($"[Community Goal] Time ran out for {goal.Name} at {goal.Progress:N0} / {goal.Target:N0}. It starts again from 0.");
            log.Info($"[CommunityGoal] {goal.Id}: round failed at {goal.Progress}/{goal.Target}, restarted");
            StartRound(goal, now);
            return true;
        }

        /// <summary>
        /// An NPC emote stamped a quest on a player (StampQuest / IncrementQuest) and the count went up by
        /// <paramref name="added"/>. Counts toward every collecting goal on that flag, within the account's limit.
        /// </summary>
        public static void OnQuestStamped(Player player, string questName, int added)
        {
            if (player == null || added <= 0 || string.IsNullOrEmpty(questName) || _questIndex.Count == 0)
                return;
            if (!ServerConfig.community_goals_enabled.Value || player.IsMule || player.IsOlthoiPlayer)
                return;

            var name = ACE.Server.Managers.QuestManager.GetQuestName(questName);
            if (!_questIndex.TryGetValue(name, out var ids))
                return;

            var messages = new List<string>();
            var counted = new List<(CommunityGoal Goal, long Progress, long Target)>();

            lock (_lock)
            {
                if (_loadFailed)
                    return;
                var now = DateTime.UtcNow;
                foreach (var id in ids)
                {
                    var goal = Find(id);
                    if (goal == null || goal.State != GoalState.Collecting)
                        continue;
                    // the index was read outside the lock: an edit in between may have moved this goal to another flag or kind
                    if (goal.Kind != GoalKind.Quest || string.IsNullOrEmpty(goal.Quest)
                        || !string.Equals(ACE.Server.Managers.QuestManager.GetQuestName(goal.Quest), name, StringComparison.OrdinalIgnoreCase))
                        continue;
                    ExpireIfDue(goal, now, messages);
                    var took = Record(goal, player, added, now, messages, out var progress, out var target);
                    if (took > 0)
                        counted.Add((goal, progress, target));
                }
            }

            foreach (var (goal, progress, target) in counted)
                player.SendMessage(Ascii($"[Community Goal] Your completion counts toward {goal.Name}: {progress:N0} / {target:N0}."), ChatMessageType.Broadcast);
            foreach (var m in messages)
                Broadcast(m);
        }

        /// <summary>
        /// An item was handed to an NPC with a CommunityGoalId (the client was already told the give failed, so the item
        /// stays put unless it is taken here). Takes as much of the stack as still counts and records it.
        /// </summary>
        public static void HandleGive(Player player, WorldObject npc, WorldObject item, bool itemWasEquipped, int amount)
        {
            var goalId = GoalIdFor(npc);
            var messages = new List<string>();
            string reply;
            long took = 0;
            CommunityGoal goal;

            lock (_lock)
            {
                EnsureLoaded();
                goal = Find(goalId);
                ExpireIfDue(goal, DateTime.UtcNow, messages);
                reply = CheckGive(player, goal, item, itemWasEquipped);
                if (reply == null)
                {
                    var stack = Math.Max(1, item.StackSize ?? 1);
                    var offered = Math.Clamp(amount, 1, stack);
                    var accountCount = AccountCount(goal, player);
                    var accept = CommunityGoalRules.AcceptCount(goal.Progress, goal.Target, accountCount, goal.MaxPerAccount, offered);

                    if (accept <= 0)
                        reply = goal.MaxPerAccount > 0 && accountCount >= goal.MaxPerAccount
                            ? $"Your account has already given its share to {goal.Name} this round ({goal.MaxPerAccount:N0})."
                            : $"{goal.Name} needs no more right now.";
                    else
                    {
                        var itemName = item.GetNameWithMaterial((int)accept);
                        bool consumed;
                        using (PyrealLedger.Begin(PyrealLedger.SrcGiveNpc, npc.WeenieClassId.ToString(CultureInfo.InvariantCulture), npc.Name, player))
                            consumed = player.TryConsumeFromInventoryWithNetworking(item, (int)accept);

                        if (!consumed)
                        {
                            log.Error($"[CommunityGoal] {goal.Id}: could not take {accept} of {item.Name} (0x{item.Guid.Full:X8}) from {player.Name}; nothing counted");
                            reply = "Something went wrong. Nothing was taken.";
                        }
                        else
                        {
                            took = Record(goal, player, accept, DateTime.UtcNow, messages, out var progress, out var target);
                            reply = $"Thank you for the {accept:N0} {itemName}. {goal.Name}: {progress:N0} / {target:N0}.";
                            if (accept < offered)
                                reply += $" I could only take {accept:N0}; the rest is still yours.";
                        }
                    }
                }
            }

            Tell(player, npc, reply);
            foreach (var m in messages)
                Broadcast(m);
        }

        /// <summary>Null when the goal would take this item from this player now, else the reason (ASCII).</summary>
        private static string CheckGive(Player player, CommunityGoal goal, WorldObject item, bool itemWasEquipped)
        {
            if (_loadFailed || goal == null || goal.Kind != GoalKind.Item)
                return "I am not collecting anything right now.";
            if (!ServerConfig.community_goals_enabled.Value || goal.State == GoalState.Off)
                return $"I am not collecting for {goal.Name} right now.";
            if (goal.State == GoalState.Active)
                return $"{goal.Name} is already reached and its bonus is on for {Left(goal.ActiveUntilUtc)}. Come back after it ends.";
            if (goal.State == GoalState.Waiting)
                return $"{goal.Name} is already reached. Its bonus starts as soon as it can.";
            if (goal.State == GoalState.Cooldown)
                return $"{goal.Name} opens again in {Left(goal.CooldownUntilUtc)}.";
            if (player.IsMule || player.IsOlthoiPlayer)
                return "I cannot take that from you.";
            if (!goal.Wcids.Contains(item.WeenieClassId))
                return $"I only collect {ItemList(goal)} for {goal.Name}.";
            if (itemWasEquipped)
                return $"Take off your {item.Name} and hand it to me from your pack.";
            if (item.UnlimitedUse)
                return $"I cannot take your {item.Name} for {goal.Name}.";   // never used up, so it could be handed in again and again
            return null;
        }

        /// <summary>Counts what fits for this player's account; activates the goal when its target is reached. Under _lock.</summary>
        /// <remarks><paramref name="progressAfter"/> / <paramref name="target"/>: the credited round's count, read before a reached
        /// target can start the next round (the receipt shows 10 / 10, not the new round's 0 / 10).</remarks>
        private static long Record(CommunityGoal goal, Player player, long offered, DateTime now, List<string> messages, out long progressAfter, out long target)
        {
            var accountId = player.Character?.AccountId ?? 0;
            var accountCount = AccountCount(goal, player);
            progressAfter = goal.Progress;
            target = goal.Target;
            var took = CommunityGoalRules.AcceptCount(goal.Progress, goal.Target, accountCount, goal.MaxPerAccount, offered);
            if (took <= 0)
                return 0;

            goal.Progress += took;
            progressAfter = goal.Progress;
            if (!goal.Contributors.TryGetValue(accountId, out var c))
                goal.Contributors[accountId] = c = new GoalContributor { AccountId = accountId };
            c.Count += took;
            c.CharacterGuid = player.Guid.Full;
            c.CharacterName = player.Name;
            c.LastUtc = now;
            _dirty = true;

            log.Debug($"[CommunityGoal] {goal.Id}: +{took} from {player.Name} (account {accountId}) -> {goal.Progress}/{goal.Target}");

            if (CommunityGoalRules.IsReached(goal.Progress, goal.Target))
                TryActivate(goal, now, messages);
            else
                Milestones(goal, goal.Progress - took, messages);

            return took;
        }

        private static long AccountCount(CommunityGoal goal, Player player)
        {
            var accountId = player.Character?.AccountId ?? 0;
            return goal.Contributors.TryGetValue(accountId, out var c) ? c.Count : 0;
        }

        /// <summary>A server message (and Discord post) when the round passes a percent of the Bonuses page list (default 10 / 50 /
        /// 90). One message per hand-in, for the highest mark crossed; the target itself has its own message.</summary>
        private static void Milestones(CommunityGoal goal, long before, List<string> messages)
        {
            if (goal.Target <= 0)
                return;
            // compared as percentages, not a rounded-down mark: with a target of 2, the 75 percent mark is NOT 1
            var pct = ACE.Server.Managers.Bonuses.BonusRules.CrossedMilestone(before, goal.Progress, goal.Target, ACE.Server.Managers.Bonuses.BonusManager.GoalPercents());
            if (pct <= 0 || CommunityGoalRules.IsReached(goal.Progress, goal.Target))
                return;
            var text = pct switch
            {
                <= 15 => $"{pct} percent of the way there!",
                >= 45 and <= 55 => "halfway there!",
                >= 85 => $"almost there - {pct} percent!",
                _ => $"{pct} percent done!",
            };
            messages.Add($"[Community Goal] {goal.Name} is {text} {goal.Progress:N0} / {goal.Target:N0}.");
        }

        // ================================================================== activation and end

        /// <summary>Target reached: switch the settings on, pay the contributors, start the bonus. Waits while another active
        /// goal holds one of its settings. Under _lock.</summary>
        private static void TryActivate(CommunityGoal goal, DateTime now, List<string> messages)
        {
            var holder = _store.Goals.FirstOrDefault(o => o != goal && o.State == GoalState.Active
                && o.Applied.Any(a => goal.Settings.Any(s => SameSetting(s.Key, a.Key))));
            if (holder != null)
            {
                if (goal.State != GoalState.Waiting)
                {
                    goal.State = GoalState.Waiting;
                    _dirty = true;
                    messages.Add($"[Community Goal] {goal.Name} is reached! Its bonus starts when {holder.Name} ends ({Left(holder.ActiveUntilUtc)}).");
                    log.Info($"[CommunityGoal] {goal.Id}: reached, waiting for {holder.Id}");
                    PayContributors(goal, now);
                }
                return;
            }

            var wasWaiting = goal.State == GoalState.Waiting;
            var hasBonusTime = goal.DurationHours > 0;

            // all or nothing: a setting that no longer exists (a deploy removed or renamed it) holds the whole bonus back
            string bad = null;
            var plan = hasBonusTime
                ? CommunityGoalRules.PlanSettings(goal.Settings, SettingType, CurrentValue, out bad)
                : new List<AppliedSetting>();
            if (plan == null)
            {
                if (_warnedInvalid.Add(goal.Id))
                    log.Error($"[CommunityGoal] {goal.Id}: setting {bad} is not a valid server setting any more; the bonus waits (no setting changed) until the goal is fixed");
                if (goal.State != GoalState.Waiting)
                {
                    goal.State = GoalState.Waiting;
                    _dirty = true;
                    messages.Add($"[Community Goal] {goal.Name} is reached! Its bonus is on hold for now.");
                    PayContributors(goal, now);
                }
                return;
            }
            _warnedInvalid.Remove(goal.Id);

            goal.Completions++;
            _dirty = true;
            // logged before a reward-only goal's new round resets the count
            log.Info($"[CommunityGoal] {goal.Id}: reached ({goal.Progress}/{goal.Target}, {goal.Contributors.Count} accounts), round {goal.Completions}");

            if (!wasWaiting)
                PayContributors(goal, now);

            if (hasBonusTime && (plan.Count > 0 || goal.Bonuses.Count > 0))
            {
                goal.Applied = plan;
                goal.State = GoalState.Active;
                goal.ActiveSinceUtc = now;
                goal.ActiveUntilUtc = now.AddHours(goal.DurationHours);
                var what = BonusText(goal);
                messages.Add(wasWaiting
                    ? $"[Community Goal] The {goal.Name} bonus is now on for {CommunityGoalRules.Span(TimeSpan.FromHours(goal.DurationHours))}!{what}"
                    : $"[Community Goal] {goal.Name} is reached! {goal.Progress:N0} / {goal.Target:N0}. The bonus is on for {CommunityGoalRules.Span(TimeSpan.FromHours(goal.DurationHours))}!{what}");

                // the record of what to put back is stored BEFORE any setting changes: a crash after this finds the goal
                // active and puts the bonus on (startup recovery), never a boosted setting with no record
                Save();

                foreach (var a in goal.Applied.ToList())
                {
                    if (CommunityGoalRules.TryParse(a.Type, a.Applied, out var value) && Set(a.Key, a.Type, value))
                    {
                        log.Info($"[CommunityGoal] {goal.Id}: {a.Key} {a.Original} -> {a.Applied}");
                        Confirm(a.Key);
                    }
                    else
                    {
                        // validated above, so this means the setting vanished in between; nothing of it was changed
                        log.Error($"[CommunityGoal] {goal.Id}: could not set {a.Key}={a.Applied}; skipped");
                        goal.Applied.Remove(a);
                        _dirty = true;
                    }
                }
                if (goal.Applied.Count == 0 && goal.Bonuses.Count == 0)
                {
                    // nothing could be switched on: no bonus after all (the "bonus is on" line is not sent)
                    messages.RemoveAt(messages.Count - 1);
                    messages.Add($"[Community Goal] {goal.Name} is reached! {goal.Progress:N0} / {goal.Target:N0}.");
                    EndBonus(goal, now, messages, null);
                }
            }
            else
            {
                // no bonus time (a reward-only goal): straight to the cooldown
                goal.Applied = new List<AppliedSetting>();
                messages.Add($"[Community Goal] {goal.Name} is reached! {goal.Progress:N0} / {goal.Target:N0}.");
                EndBonus(goal, now, messages, null);
            }

            if (_dirty)
                Save();
        }

        /// <summary>Puts the settings back, then the cooldown (or a new round at once). Under _lock.</summary>
        /// <param name="reopen">False when staff stop the goal: settings go back, but no next round or cooldown starts.</param>
        private static void EndBonus(CommunityGoal goal, DateTime now, List<string> messages, string endedText, bool reopen = true)
        {
            var restored = new List<string>();
            foreach (var a in goal.Applied)
            {
                var current = CurrentValue(a.Key, a.Type);
                if (current != a.Applied)
                {
                    log.Warn($"[CommunityGoal] {goal.Id}: {a.Key} is {current}, not the bonus value {a.Applied} - changed by hand during the bonus, so it is left as it is (it was {a.Original} before)");
                    continue;
                }
                if (CommunityGoalRules.TryParse(a.Type, a.Original, out var original) && Set(a.Key, a.Type, original))
                {
                    // kept in Restoring until the database is confirmed to hold the old value, so a crash before the write
                    // still knows to put it back
                    // added, never replacing an older entry for the same setting: that older bonus value may still be the one
                    // in the database (two bonuses ended before any write landed); all go once a write is confirmed
                    _store.Restoring.Add(new AppliedSetting { Key = a.Key, Type = a.Type, Original = a.Original, Applied = a.Applied, GoalId = goal.Id });
                    restored.Add(a.Key);
                    log.Info($"[CommunityGoal] {goal.Id}: {a.Key} back to {a.Original}");
                }
                else
                    log.Error($"[CommunityGoal] {goal.Id}: could not put {a.Key} back to {a.Original}");
            }
            goal.Applied = new List<AppliedSetting>();
            goal.ActiveUntilUtc = null;
            goal.ActiveSinceUtc = null;
            _dirty = true;

            if (endedText != null)
                messages.Add($"[Community Goal] The {goal.Name} bonus {endedText}.");

            if (!reopen)
            {
                goal.State = GoalState.Off;
                goal.CooldownUntilUtc = null;
            }
            else if (goal.CooldownHours > 0)
            {
                goal.State = GoalState.Cooldown;
                goal.CooldownUntilUtc = now.AddHours(goal.CooldownHours);
            }
            else
            {
                StartRound(goal, now);
                messages.Add($"[Community Goal] {goal.Name} is open again: {Describe(goal)}.");
            }

            Save();
            foreach (var key in restored)
                Confirm(key);
        }

        /// <summary>A fresh round: progress 0, no contributors. Under _lock.</summary>
        private static void StartRound(CommunityGoal goal, DateTime now)
        {
            goal.State = GoalState.Collecting;
            goal.Progress = 0;
            goal.Contributors = new Dictionary<uint, GoalContributor>();
            goal.RoundStartedUtc = now;
            goal.CooldownUntilUtc = null;
            goal.ActiveUntilUtc = null;
            goal.ActiveSinceUtc = null;
            _dirty = true;
        }

        // ================================================================== rewards

        /// <summary>One reward per contributing account, to its last contributing character: online now, or when it is
        /// next online (the tick). Under _lock.</summary>
        private static void PayContributors(CommunityGoal goal, DateTime now)
        {
            if (!goal.HasReward || !GoalCurrency.IsValid(goal.RewardCurrency))
                return;

            foreach (var c in goal.Contributors.Values)
            {
                if (c.Count <= 0 || c.CharacterGuid == 0)
                    continue;
                _store.Pending.Add(new PendingReward
                {
                    CharacterGuid = c.CharacterGuid,
                    CharacterName = c.CharacterName,
                    GoalId = goal.Id,
                    GoalName = goal.Name,
                    Currency = goal.RewardCurrency,
                    Amount = goal.RewardAmount,
                    CreatedUtc = now,
                });
            }
            _dirty = true;
            // paid by the next tick for everyone online (at most 30 s), the rest as they log in
            _lastTick = DateTime.MinValue;
        }

        /// <summary>The bank balance a reward currency goes into (0 for an unknown one).</summary>
        private static long BankBalance(Player player, string currency) => currency switch
        {
            GoalCurrency.PrestigeCoins => player.BankedPrestigeCoins ?? 0,
            GoalCurrency.EnlightenedCoins => player.BankedEnlightenedCoins ?? 0,
            GoalCurrency.WeaklyEnlightenedCoins => player.BankedWeaklyEnlightenedCoins ?? 0,
            GoalCurrency.Luminance => player.BankedLuminance ?? 0,
            GoalCurrency.EnlightenmentTokens => player.BankedEnlightenmentTokens ?? 0,
            _ => 0,
        };

        /// <summary>Banks one reward on the character's own thread; a locked bank puts it back in the queue.</summary>
        private static void PayOnline(PendingReward p)
        {
            var player = PlayerManager.GetOnlinePlayer(p.CharacterGuid);
            if (player == null)
            {
                Requeue(p);
                return;
            }

            LandblockManager.RunOnThreadFor(player, ActionType.CommunityGoal_Reward, () =>
            {
                try
                {
                    if (player.IsLoggingOut || !ReferenceEquals(PlayerManager.GetOnlinePlayer(player.Guid), player))
                    {
                        Requeue(p);
                        return;
                    }
                    if (player.IsBankLocked)
                    {
                        // waits until the bank is unlocked; told once per login at most is enough, the tick retries
                        Requeue(p);
                        return;
                    }

                    // a bank balance that the reward would push past long.MaxValue: kept in the queue (never wrapped or lost)
                    if (!CommunityGoalRules.Fits(BankBalance(player, p.Currency), p.Amount))
                    {
                        log.Error($"[CommunityGoal] {p.GoalId}: {p.Amount} {p.Currency} does not fit in {player.Name}'s bank; kept for later");
                        Requeue(p);
                        return;
                    }

                    using (PyrealLedger.Begin(LedgerSource, p.GoalId, p.GoalName, player))
                    {
                        switch (p.Currency)
                        {
                            case GoalCurrency.PrestigeCoins: player.BankedPrestigeCoins = (player.BankedPrestigeCoins ?? 0) + p.Amount; break;
                            case GoalCurrency.EnlightenedCoins: player.BankedEnlightenedCoins = (player.BankedEnlightenedCoins ?? 0) + p.Amount; break;
                            case GoalCurrency.WeaklyEnlightenedCoins: player.BankedWeaklyEnlightenedCoins = (player.BankedWeaklyEnlightenedCoins ?? 0) + p.Amount; break;
                            case GoalCurrency.Luminance: player.BankedLuminance = (player.BankedLuminance ?? 0) + p.Amount; break;
                            case GoalCurrency.EnlightenmentTokens: player.BankedEnlightenmentTokens = (player.BankedEnlightenmentTokens ?? 0) + p.Amount; break;
                            default:
                                log.Error($"[CommunityGoal] unknown reward currency {p.Currency} for {player.Name}; dropped");
                                return;
                        }
                    }
                    player.SaveBiotaToDatabase();
                    player.SendMessage(Ascii($"[Community Goal] You helped reach {p.GoalName}: {p.Amount:N0} {GoalCurrency.Display(p.Currency)} {(p.Amount == 1 ? "has" : "have")} been added to your bank."), ChatMessageType.Broadcast);
                    log.Info($"[CommunityGoal] {p.GoalId}: paid {p.Amount} {p.Currency} to {player.Name}");
                }
                catch (Exception ex)
                {
                    log.Error($"[CommunityGoal] paying {p.CharacterName} for {p.GoalId}: {ex}");
                }
            });
        }

        private static void Requeue(PendingReward p)
        {
            lock (_lock)
            {
                _store.Pending.Add(p);
                _dirty = true;
            }
        }

        // ================================================================== settings

        /// <summary>"double", "long" or "bool" for a server setting key, null when there is no such setting (strings are not
        /// supported: a goal only switches numbers and switches).</summary>
        /// <summary>Two setting names for the same server setting (an old renamed name and its new one count as one).</summary>
        public static bool SameSetting(string a, string b) =>
            string.Equals(ServerConfig.CanonicalKey(a?.Trim()), ServerConfig.CanonicalKey(b?.Trim()), StringComparison.OrdinalIgnoreCase);

        public static string SettingType(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return null;
            if (ServerConfig.GetConfigProperty<double>(key) != null) return "double";
            if (ServerConfig.GetConfigProperty<long>(key) != null) return "long";
            if (ServerConfig.GetConfigProperty<bool>(key) != null) return "bool";
            return null;
        }

        private static string CurrentValue(string key, string type) => type switch
        {
            "double" => ServerConfig.GetConfigProperty<double>(key) is { } d ? CommunityGoalRules.Format(d.Value) : null,
            "long" => ServerConfig.GetConfigProperty<long>(key) is { } l ? CommunityGoalRules.Format(l.Value) : null,
            "bool" => ServerConfig.GetConfigProperty<bool>(key) is { } b ? CommunityGoalRules.Format(b.Value) : null,
            _ => null,
        };

        /// <summary>
        /// Sets a server setting in memory only. The database write runs off the world thread (<see cref="Confirm"/>): a
        /// config save can wait up to 2 s for the settings lock, too long for a tick or a hand-in.
        /// </summary>
        private static bool Set(string key, string type, object value) => type switch
        {
            "double" => ServerConfig.SetValue(key, (double)value),
            "long" => ServerConfig.SetValue(key, (long)value),
            "bool" => ServerConfig.SetValue(key, (bool)value),
            _ => false,
        };

        /// <summary>Settings whose database write is running now (canonical keys). Under _lock.</summary>
        private static readonly HashSet<string> _confirming = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Goals whose invalid setting was logged already (so a waiting goal does not log every tick). Under _lock.</summary>
        private static readonly HashSet<string> _warnedInvalid = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Under _lock: writes a setting to the database on a worker thread (ServerConfig.SaveNow), not at the 5-minute drain:
        /// in game 2026-11-29 a bonus that had ended still read 2.0 in the database for minutes. When the write lands, the
        /// goal's record says so (<see cref="AppliedSetting.Written"/>, or the Restoring entry goes); a busy settings lock is
        /// retried by the next tick.
        /// </summary>
        private static void Confirm(string key)
        {
            var canonical = ServerConfig.CanonicalKey(key);
            if (!_confirming.Add(canonical))
                return;
            Task.Run(() =>
            {
                var ok = false;
                try
                {
                    ok = ServerConfig.SaveNow(key);
                }
                catch (Exception ex)
                {
                    log.Error($"[CommunityGoal] writing {key} to the database failed: {ex.Message}");
                }
                lock (_lock)
                {
                    _confirming.Remove(canonical);
                    if (ok)
                        Confirmed(key);
                }
            });
        }

        /// <summary>Under _lock: the database now holds the setting's current value.</summary>
        private static void Confirmed(string key)
        {
            // set again while the write ran (a bonus ended or started on the same setting), or another save pass is writing it
            // right now (its row is off the queue but not in the database yet): not confirmed, so try again
            if (!ServerConfig.IsSavedNow(key))
            {
                Confirm(key);
                return;
            }
            var changed = false;
            foreach (var goal in _store.Goals.Where(g => g.State == GoalState.Active))
                foreach (var a in goal.Applied.Where(a => a.Written != true && SameSetting(a.Key, key)))
                {
                    // the write landed (a value changed by hand since then is the admin's, and is not retried)
                    a.Written = true;
                    changed = true;
                }
            if (_store.Restoring.RemoveAll(r => SameSetting(r.Key, key)) > 0)
                changed = true;
            if (changed)
            {
                _dirty = true;
                Save();
            }
        }

        /// <summary>Under _lock: retries the writes not confirmed yet (from the tick).</summary>
        private static void ConfirmPending()
        {
            foreach (var goal in _store.Goals.Where(g => g.State == GoalState.Active))
                foreach (var a in goal.Applied.Where(a => a.Written != true))
                    Confirm(a.Key);
            foreach (var r in _store.Restoring)
                Confirm(r.Key);
        }

        // ================================================================== admin edits (CommunityGoalCommands)

        /// <summary>Runs an edit under the lock and saves. Returns null, or the edit's error (ASCII).</summary>
        public static string Edit(Func<CommunityGoalStore, string> edit)
        {
            string error;
            lock (_lock)
            {
                EnsureLoaded();
                if (_loadFailed)
                    return "The stored goals could not be read; fix the community_goals string and use @goal reload. Nothing was changed.";
                error = edit(_store);
                if (error == null)
                {
                    RebuildIndex();
                    Save();
                }
            }
            return error;
        }

        /// <summary>Starts a goal (a fresh round). Under no lock; takes it.</summary>
        public static string Start(string id)
        {
            string message = null;
            var error = Edit(s =>
            {
                var g = s.Goals.FirstOrDefault(x => x.Id == id);
                if (g == null) return $"No goal {id}.";
                if (g.State == GoalState.Active || g.State == GoalState.Waiting) return $"{id} is {g.State}; end it first.";
                var problem = Validate(g);
                if (problem != null) return problem;
                StartRound(g, DateTime.UtcNow);
                message = $"[Community Goal] A new community goal has started: {g.Name}! {Describe(g)} - {g.Target:N0} needed.{BonusText(g)}";
                return null;
            });
            if (error == null && message != null)
                Broadcast(message);
            return error;
        }

        /// <summary>" Reward: Kill luminance (T11+) x2 for 1d 0h." or "" (ASCII).</summary>
        public static string BonusText(CommunityGoal g)
        {
            if (g.Bonuses == null || g.Bonuses.Count == 0)
                return "";
            var rules = g.Bonuses.Where(b => ACE.Server.Managers.Bonuses.BonusRewards.TryParse(b.Reward, out _))
                .Select(b => { ACE.Server.Managers.Bonuses.BonusRewards.TryParse(b.Reward, out var r); return new ACE.Server.Managers.Bonuses.BonusRule { Reward = r, Mult = b.Mult }; });
            return $" Bonus: {ACE.Server.Managers.Bonuses.BonusRules.Describe(rules)} for {CommunityGoalRules.Span(TimeSpan.FromHours(g.DurationHours))}.";
        }

        /// <summary>Stops a goal: ends its bonus now if it is on (settings back), and stops counting.</summary>
        public static string Stop(string id)
        {
            var messages = new List<string>();
            var error = Edit(s =>
            {
                var g = s.Goals.FirstOrDefault(x => x.Id == id);
                if (g == null) return $"No goal {id}.";
                if (g.State == GoalState.Active)
                    EndBonus(g, DateTime.UtcNow, messages, "was ended by an admin", reopen: false);
                g.State = GoalState.Off;
                g.CooldownUntilUtc = null;
                return null;
            });
            foreach (var m in messages)
                Broadcast(m);
            return error;
        }

        /// <summary>Ends an active bonus now (settings back) and moves on to the cooldown / next round, as the timer would.</summary>
        public static string EndNow(string id)
        {
            var messages = new List<string>();
            var error = Edit(s =>
            {
                var g = s.Goals.FirstOrDefault(x => x.Id == id);
                if (g == null) return $"No goal {id}.";
                if (g.State != GoalState.Active) return $"{id} has no bonus on (it is {g.State}).";
                EndBonus(g, DateTime.UtcNow, messages, "was ended early by an admin");
                return null;
            });
            foreach (var m in messages)
                Broadcast(m);
            return error;
        }

        /// <summary>Sets the progress (admin correction or test). Reaching the target activates as usual.</summary>
        public static string SetProgress(string id, long progress)
        {
            var messages = new List<string>();
            var error = Edit(s =>
            {
                var g = s.Goals.FirstOrDefault(x => x.Id == id);
                if (g == null) return $"No goal {id}.";
                if (g.State != GoalState.Collecting) return $"{id} is {g.State}; progress can only be set while it is collecting.";
                g.Progress = Math.Clamp(progress, 0, g.Target);
                if (CommunityGoalRules.IsReached(g.Progress, g.Target))
                    TryActivate(g, DateTime.UtcNow, messages);
                return null;
            });
            foreach (var m in messages)
                Broadcast(m);
            return error;
        }

        /// <summary>Re-reads the store from the database (after a hand fix). Refused while a bonus is on, so no setting is
        /// left switched without a record.</summary>
        public static string Reload()
        {
            lock (_lock)
            {
                if (_store.Goals.Any(g => g.State == GoalState.Active))
                    return "A bonus is on; end it (@goal end) before reloading.";
                Load();
                return _loadFailed ? "Still unreadable - see the server log." : null;
            }
        }

        /// <summary>Settings a goal may not switch through the old Settings path (Fable review 8.8): they are reward multipliers,
        /// and only goal Bonuses are capped with the rest of the bonus engine.</summary>
        public static bool IsMultiplierSetting(string key)
        {
            if (string.IsNullOrEmpty(key))
                return false;
            var k = key.ToLowerInvariant();
            return k == "luminance_modifier" || k == "quest_lum_modifier" || k == "coin_reward_mult" || k == "coin_clap_mult"
                || k == "creature_variant_chance" || k == "deeds_loot_luck_chance" || k == "xp_modifier" || k == "quest_xp_modifier"
                || (k.StartsWith("pet_breeding_") && k.Contains("mutation")) || k.StartsWith("zc_pcoin_");
        }

        /// <summary>Null when a goal can start, else what is missing (ASCII).</summary>
        public static string Validate(CommunityGoal g)
        {
            if (!GoalKind.IsValid(g.Kind)) return $"{g.Id}: kind must be item or quest.";
            if (g.Target <= 0) return $"{g.Id}: set a target above 0.";
            if (g.Kind == GoalKind.Item && g.Wcids.Count == 0) return $"{g.Id}: an item goal needs at least one wcid.";
            if (g.Kind == GoalKind.Quest && string.IsNullOrWhiteSpace(g.Quest)) return $"{g.Id}: a quest goal needs a quest flag.";
            if (g.Kind == GoalKind.Quest && g.Quest.Any(c => c < 32 || c > 126)) return $"{g.Id}: the quest flag must be plain ASCII.";
            for (var i = 0; i < g.Settings.Count; i++)
            {
                var s = g.Settings[i];
                var type = SettingType(s.Key);
                if (type == null) return $"{g.Id}: {s.Key} is not a number or true/false server setting.";
                if (g.Settings.Take(i).Any(o => SameSetting(o.Key, s.Key))) return $"{g.Id}: {s.Key} is listed twice (or under its old name).";
                if (!CommunityGoalRules.TryParse(type, s.Value, out _)) return $"{g.Id}: {s.Value} is not a valid {type} for {s.Key}.";
                if (IsMultiplierSetting(s.Key)) return $"{g.Id}: {s.Key} is a reward multiplier - use a goal bonus instead (it is capped with every other bonus).";
            }
            var cap = ACE.Server.Managers.Bonuses.BonusManager.Snapshot().Cap;
            foreach (var b in g.Bonuses)
            {
                if (!ACE.Server.Managers.Bonuses.BonusRewards.TryParse(b.Reward, out _)) return $"{g.Id}: unknown bonus reward {b.Reward}.";
                if (!double.IsFinite(b.Mult) || b.Mult < 1 || b.Mult > cap) return $"{g.Id}: the {b.Reward} multiplier must be between 1 and {cap:0.##}.";
            }
            if (g.Bonuses.GroupBy(b => b.Reward, StringComparer.OrdinalIgnoreCase).Any(x => x.Count() > 1)) return $"{g.Id}: each bonus reward can appear once.";
            if ((g.Bonuses.Count > 0 || g.Settings.Count > 0) && g.DurationHours <= 0) return $"{g.Id}: a goal with a bonus or a server setting needs a bonus length above 0 hours.";
            if (g.Settings.Count == 0 && g.Bonuses.Count == 0 && !g.HasReward) return $"{g.Id}: give it a bonus, a setting or a reward, or reaching it does nothing.";
            if (g.HasReward && !GoalCurrency.IsValid(g.RewardCurrency)) return $"{g.Id}: unknown reward currency {g.RewardCurrency}.";
            return null;
        }

        // ================================================================== reading

        /// <summary>A copy of every goal, for display (no lock held by the caller afterwards).</summary>
        /// <summary>/goals: each running goal's status line with this account's part, read under the lock without copying any
        /// contributor roster. Empty when the store could not be read.</summary>
        public static List<string> StatusLines(uint accountId)
        {
            lock (_lock)
            {
                EnsureLoaded();
                if (_loadFailed)
                    return new List<string>();
                return _store.Goals.Where(g => g.State != GoalState.Off)
                    .Select(g => StatusLine(g, g.Contributors.TryGetValue(accountId, out var c) ? c.Count : 0))
                    .ToList();
            }
        }

        public static List<CommunityGoal> Snapshot()
        {
            lock (_lock)
            {
                EnsureLoaded();
                return _store.Goals.Select(g => JsonConvert.DeserializeObject<CommunityGoal>(JsonConvert.SerializeObject(g, JsonSettings), JsonSettings)).ToList();
            }
        }

        public static int PendingCount()
        {
            lock (_lock)
                return _store.Pending.Count;
        }

        public static bool LoadFailed => _loadFailed;

        /// <summary>A player used a goal NPC: its goal's progress and this account's part, as a tell (ASCII).</summary>
        public static void ShowProgress(Player player, WorldObject npc)
        {
            var goalId = GoalIdFor(npc);
            CommunityGoal goal;
            long mine;
            lock (_lock)
            {
                EnsureLoaded();
                goal = Find(goalId);
                if (goal == null)
                    return;
                mine = AccountCount(goal, player);
            }
            Tell(player, npc, StatusLine(goal, mine));
        }

        /// <summary>One line on where a goal stands, with this account's part (ASCII).</summary>
        public static string StatusLine(CommunityGoal goal, long mine)
        {
            switch (goal.State)
            {
                case GoalState.Active: return $"{goal.Name} was reached! Its bonus is on for {Left(goal.ActiveUntilUtc)}.";
                case GoalState.Waiting: return $"{goal.Name} was reached. Its bonus starts as soon as it can.";
                case GoalState.Cooldown: return $"{goal.Name} opens again in {Left(goal.CooldownUntilUtc)}.";
                case GoalState.Off: return $"{goal.Name} is not running right now.";
            }

            var line = $"{goal.Name}: {goal.Progress:N0} / {goal.Target:N0} - {Describe(goal)}.";
            if (goal.WindowHours > 0 && goal.RoundStartedUtc.HasValue)
                line += $" {Left(goal.RoundStartedUtc.Value.AddHours(goal.WindowHours))} left.";
            if (mine > 0)
                line += goal.MaxPerAccount > 0 ? $" Your account: {mine:N0} of {goal.MaxPerAccount:N0}." : $" Your account: {mine:N0}.";
            if (goal.HasReward)
                line += $" Everyone who helps gets {goal.RewardAmount:N0} {GoalCurrency.Display(goal.RewardCurrency)}.";
            return line;
        }

        /// <summary>What to do for a goal: "hand in Gauntlet Coins" / "complete GauntletWinsCounter, once per account" (ASCII).</summary>
        public static string Describe(CommunityGoal goal)
        {
            var what = goal.Kind == GoalKind.Item ? $"hand in {ItemList(goal)}" : "complete the quest";
            if (goal.MaxPerAccount == 1)
                what += ", once per account";
            else if (goal.MaxPerAccount > 1)
                what += $", up to {goal.MaxPerAccount:N0} per account";
            return what;
        }

        private static string ItemList(CommunityGoal goal)
        {
            var names = goal.Wcids.Select(w => DatabaseManager.World.GetCachedWeenie(w)?.GetPluralName() ?? $"#{w}").ToList();
            return names.Count switch
            {
                0 => "nothing",
                1 => names[0],
                _ => string.Join(", ", names.Take(names.Count - 1)) + " or " + names[^1],
            };
        }

        private static string Left(DateTime? until) => until.HasValue ? CommunityGoalRules.Span(until.Value - DateTime.UtcNow) : "a while";

        private static CommunityGoal Find(string id) => string.IsNullOrEmpty(id) ? null : _store.Goals.FirstOrDefault(g => g.Id == id);

        private static void Tell(Player player, WorldObject npc, string text)
        {
            if (!string.IsNullOrEmpty(text))
                player.Session?.Network.EnqueueSend(new GameEventTell(npc, Ascii(text), player, ChatMessageType.Tell));
        }

        /// <summary>Client text is 7-bit ASCII only (CLAUDE.md): a hand-edited goal name loaded by @goal reload is never checked.</summary>
        private static string Ascii(string text) => ACE.Server.Managers.Bonuses.BonusRules.Ascii(text, 1000);

        private static void Broadcast(string message)
        {
            log.Info(message);
            var text = Ascii(message);
            foreach (var p in PlayerManager.GetAllOnline())
                p.Session?.Network.EnqueueSend(new GameMessageSystemChat(text, ChatMessageType.Broadcast));
            // the same text on Discord, when the Bonuses page has a channel set (0 = none)
            ACE.Server.Managers.Bonuses.BonusManager.AnnounceDiscordOnly(message);
        }
    }
}
