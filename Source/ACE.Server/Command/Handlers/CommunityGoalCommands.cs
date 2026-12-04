using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Managers;
using ACE.Server.Managers.CommunityGoals;
using ACE.Server.Network;

namespace ACE.Server.Command.Handlers
{
    /// <summary>
    /// Community goals (2026-11-29): /goals for players, @goal for admins. See CommunityGoalManager and docs/COMMUNITY_GOALS.md.
    /// </summary>
    public static class CommunityGoalCommands
    {
        private const string Usage =
            "@goal list | show <id> | create <id> item <wcid[,wcid...]> <target> | create <id> quest <questFlag> <target>\n" +
            "@goal name <id> <text> | target <id> <n> | peraccount <id> <n, 0 = no limit>\n" +
            "@goal timing <id> <bonusHours> <cooldownHours> [timeLimitHours, 0 = none]\n" +
            "@goal setting <id> <serverSetting> <value> | unset <id> <serverSetting>\n" +
            "@goal reward <id> <prestige-coins|enlightened-coins|weakly-enlightened-coins|luminance|enlightenment-tokens> <amount> | reward <id> none\n" +
            "@goal start <id> | stop <id> | end <id> | progress <id> <n> | delete <id> | reload";

        /// <summary>/goals: every running community goal and where it stands, with the player's own account's part.</summary>
        [CommandHandler("goals", AccessLevel.Player, CommandHandlerFlag.RequiresWorld,
            "Shows the community goals: what the server is working toward together, and the bonuses they unlock.", "/goals")]
        public static void HandleGoals(Session session, params string[] parameters)
        {
            var player = session?.Player;
            if (player == null)
                return;

            var lines = ServerConfig.community_goals_enabled.Value
                ? CommunityGoalManager.StatusLines(player.Character?.AccountId ?? 0)
                : new List<string>();
            if (lines.Count == 0)
            {
                CommandHandlerHelper.WriteOutputInfo(session, "There are no community goals running right now.");
                return;
            }

            foreach (var line in lines)
                CommandHandlerHelper.WriteOutputInfo(session, ACE.Server.Managers.Bonuses.BonusRules.Ascii(line, 1000));
        }

        [CommandHandler("goal", AccessLevel.Admin, CommandHandlerFlag.None, 1,
            "Community goals: create, configure, start and stop server-wide goals.", Usage)]
        public static void HandleGoal(Session session, params string[] parameters)
        {
            void Msg(string line) => CommandHandlerHelper.WriteOutputInfo(session, line);

            var sub = parameters[0].ToLowerInvariant();
            var id = parameters.Length > 1 ? parameters[1].ToLowerInvariant() : null;
            string Arg(int i) => parameters.Length > i ? parameters[i] : null;

            string error;
            switch (sub)
            {
                case "list":
                    List(Msg);
                    return;

                case "show":
                    if (id == null) { Msg(Usage); return; }
                    Show(id, Msg);
                    return;

                case "reload":
                    error = CommunityGoalManager.Reload();
                    Msg(error ?? "Community goals reloaded from the database.");
                    return;

                case "create":
                    error = Create(id, Arg(2), Arg(3), Arg(4));
                    break;

                case "name":
                    {
                        var name = parameters.Length > 2 ? string.Join(" ", parameters.Skip(2)).Trim() : null;
                        error = EditGoal(id, g =>
                        {
                            if (string.IsNullOrEmpty(name) || name.Length > 60) return "Give a name of 1-60 characters.";
                            if (name.Any(ch => ch < 32 || ch > 126)) return "Plain ASCII only: the game client cannot show other characters.";
                            g.Name = name;
                            return null;
                        }, allowWhileOn: true);
                    }
                    break;

                case "target":
                    error = EditGoal(id, g =>
                    {
                        if (!long.TryParse(Arg(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n <= 0) return "The target must be a whole number above 0.";
                        g.Target = n;
                        return null;
                    });
                    break;

                case "peraccount":
                    error = EditGoal(id, g =>
                    {
                        if (!long.TryParse(Arg(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n < 0) return "Give a whole number, 0 for no limit.";
                        g.MaxPerAccount = n;
                        return null;
                    });
                    break;

                case "timing":
                    error = EditGoal(id, g =>
                    {
                        if (!TryHours(Arg(2), out var bonus) || !TryHours(Arg(3), out var cooldown)) return "Give the bonus hours and the cooldown hours (0 or more).";
                        var window = 0.0;
                        if (Arg(4) != null && !TryHours(Arg(4), out window)) return "The time limit must be 0 or more hours.";
                        g.DurationHours = bonus;
                        g.CooldownHours = cooldown;
                        g.WindowHours = window;
                        return null;
                    });
                    break;

                case "setting":
                    error = EditGoal(id, g =>
                    {
                        var key = Arg(2);
                        var value = Arg(3);
                        var type = CommunityGoalManager.SettingType(key);
                        if (type == null) return $"{key} is not a number or true/false server setting (see @showprops).";
                        if (CommunityGoalManager.IsMultiplierSetting(key)) return $"{key} is a reward multiplier - use a goal bonus instead (it is capped with every other bonus).";
                        if (!CommunityGoalRules.TryParse(type, value, out var parsed)) return $"{value} is not a valid {type} for {key}.";
                        g.Settings.RemoveAll(s => CommunityGoalManager.SameSetting(s.Key, key));
                        g.Settings.Add(new GoalSetting { Key = key, Value = CommunityGoalRules.Format(parsed) });
                        return null;
                    });
                    break;

                case "unset":
                    error = EditGoal(id, g => g.Settings.RemoveAll(s => CommunityGoalManager.SameSetting(s.Key, Arg(2))) > 0 ? null : $"{id} does not change {Arg(2)}.");
                    break;

                case "reward":
                    error = EditGoal(id, g =>
                    {
                        var currency = Arg(2)?.ToLowerInvariant();
                        if (currency == "none")
                        {
                            g.RewardCurrency = null;
                            g.RewardAmount = 0;
                            return null;
                        }
                        if (!GoalCurrency.IsValid(currency)) return $"Currency must be one of: {string.Join(", ", GoalCurrency.All)}, or none.";
                        if (!long.TryParse(Arg(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out var amount) || amount <= 0) return "The amount must be a whole number above 0.";
                        g.RewardCurrency = currency;
                        g.RewardAmount = amount;
                        return null;
                    });
                    break;

                case "start":
                    error = CommunityGoalManager.Start(id);
                    break;

                case "stop":
                    error = CommunityGoalManager.Stop(id);
                    break;

                case "end":
                    error = CommunityGoalManager.EndNow(id);
                    break;

                case "progress":
                    error = long.TryParse(Arg(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var progress) && progress >= 0
                        ? CommunityGoalManager.SetProgress(id, progress)
                        : "Give the progress as a whole number, 0 or more.";
                    break;

                case "delete":
                    error = CommunityGoalManager.Edit(s =>
                    {
                        var g = s.Goals.FirstOrDefault(x => x.Id == id);
                        if (g == null) return $"No goal {id}.";
                        if (g.State == GoalState.Active || g.State == GoalState.Waiting) return $"{id} is {g.State}; @goal stop it first.";
                        s.Goals.Remove(g);
                        return null;
                    });
                    break;

                default:
                    Msg(Usage);
                    return;
            }

            if (error != null)
            {
                Msg(error);
                return;
            }

            Msg($"Done: {sub} {id}.");
            PlayerManager.BroadcastToAuditChannel(session?.Player, $"Community goal: {string.Join(" ", parameters)}");
            if (id != null && sub != "delete")
                Show(id, Msg);
        }

        private static string Create(string id, string kind, string what, string targetText)
        {
            kind = kind?.ToLowerInvariant();
            if (!CommunityGoalRules.IsValidId(id)) return "The id must be 1-32 characters of a-z, 0-9, - and _.";
            if (!GoalKind.IsValid(kind)) return "Kind must be item or quest.";
            if (!long.TryParse(targetText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var target) || target <= 0) return "The target must be a whole number above 0.";

            var goal = new CommunityGoal { Id = id, Name = id, Kind = kind, Target = target, State = GoalState.Off };
            if (kind == GoalKind.Item)
            {
                foreach (var part in (what ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!uint.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var wcid) || ACE.Database.DatabaseManager.World.GetCachedWeenie(wcid) == null)
                        return $"{part} is not a weenie in the world database.";
                    if (!goal.Wcids.Contains(wcid))
                        goal.Wcids.Add(wcid);
                }
                if (goal.Wcids.Count == 0) return "Give at least one wcid.";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(what)) return "Give the quest flag.";
                goal.Quest = QuestManager.GetQuestName(what.Trim());
                // owner 2026-11-29: a quest goal counts each account once per round unless told otherwise
                goal.MaxPerAccount = 1;
            }

            return CommunityGoalManager.Edit(s =>
            {
                if (s.Goals.Any(g => g.Id == id)) return $"There is already a goal {id}.";
                s.Goals.Add(goal);
                return null;
            });
        }

        /// <summary>A definition change. Refused while the bonus is on (or waiting to go on), except where allowed.</summary>
        private static string EditGoal(string id, Func<CommunityGoal, string> edit, bool allowWhileOn = false) => CommunityGoalManager.Edit(s =>
        {
            var g = s.Goals.FirstOrDefault(x => x.Id == id);
            if (g == null) return $"No goal {id}.";
            if (!allowWhileOn && (g.State == GoalState.Active || g.State == GoalState.Waiting)) return $"{id} is {g.State}; change it after the bonus ends (or @goal stop it).";
            return edit(g);
        });

        private static bool TryHours(string text, out double hours) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out hours) && double.IsFinite(hours) && hours >= 0 && hours <= 24 * 365;

        private static void List(Action<string> msg)
        {
            if (CommunityGoalManager.LoadFailed)
                msg("[WARNING] The stored goals could not be read: nothing counts until fixed (@goal reload).");
            var goals = CommunityGoalManager.Snapshot();
            if (goals.Count == 0)
            {
                msg("No community goals. Make one: @goal create <id> item <wcid> <target>");
                return;
            }
            foreach (var g in goals)
                msg($"{g.Id} [{g.State}] {g.Name}: {g.Progress:N0} / {g.Target:N0}, {g.Contributors.Count} accounts, reached {g.Completions} times");
            var pending = CommunityGoalManager.PendingCount();
            if (pending > 0)
                msg($"{pending} contributor rewards wait for their characters to log in.");
        }

        private static void Show(string id, Action<string> rawMsg)
        {
            // stored text (names, quest flags) can come from a hand-edited store: client output is ASCII only
            void msg(string line) => rawMsg(ACE.Server.Managers.Bonuses.BonusRules.Ascii(line, 1000));
            var g = CommunityGoalManager.Snapshot().FirstOrDefault(x => x.Id == id);
            if (g == null)
            {
                msg($"No goal {id}.");
                return;
            }

            var counts = g.Kind == GoalKind.Item ? $"items {string.Join(",", g.Wcids)}" : $"quest flag {g.Quest}";
            msg($"{g.Id} \"{g.Name}\" [{g.State}]: {counts}, {g.Progress:N0} / {g.Target:N0}, per account {(g.MaxPerAccount > 0 ? g.MaxPerAccount.ToString("N0", CultureInfo.InvariantCulture) : "no limit")}");
            msg($"  bonus {g.DurationHours}h, cooldown {g.CooldownHours}h, time limit {(g.WindowHours > 0 ? g.WindowHours + "h" : "none")}");
            msg(g.Settings.Count == 0 ? "  settings: none" : "  settings: " + string.Join(", ", g.Settings.Select(s => $"{s.Key}={s.Value}")));
            msg(g.HasReward ? $"  reward: {g.RewardAmount:N0} {g.RewardCurrency} per contributing account" : "  reward: none");
            if (g.Applied.Count > 0)
                msg("  on now: " + string.Join(", ", g.Applied.Select(a => $"{a.Key} {a.Original} -> {a.Applied}")) + $", until {g.ActiveUntilUtc:yyyy-MM-dd HH:mm} UTC");
            if (g.State == GoalState.Cooldown)
                msg($"  next round {g.CooldownUntilUtc:yyyy-MM-dd HH:mm} UTC");
            var top = g.Contributors.Values.OrderByDescending(c => c.Count).Take(5).ToList();
            if (top.Count > 0)
                msg("  top: " + string.Join(", ", top.Select(c => $"{c.CharacterName} {c.Count:N0}")) + $" ({g.Contributors.Count} accounts)");
            var problem = CommunityGoalManager.Validate(g);
            if (problem != null && g.State == GoalState.Off)
                msg($"  not ready to start: {problem}");
        }
    }
}
