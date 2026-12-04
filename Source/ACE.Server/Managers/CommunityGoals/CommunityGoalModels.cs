using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ACE.Server.Managers.CommunityGoals
{
    /// <summary>What a goal counts.</summary>
    public static class GoalKind
    {
        /// <summary>Items handed to the goal's NPC (any of <see cref="CommunityGoal.Wcids"/>), every item of a stack counted.</summary>
        public const string Item = "item";

        /// <summary>Completions of one quest flag (<see cref="CommunityGoal.Quest"/>), stamped by an NPC emote.</summary>
        public const string Quest = "quest";

        public static bool IsValid(string kind) => kind == Item || kind == Quest;
    }

    /// <summary>Where a goal is in its round.</summary>
    public static class GoalState
    {
        /// <summary>Not running: counts nothing, the NPC takes nothing.</summary>
        public const string Off = "off";

        /// <summary>Counting toward the target.</summary>
        public const string Collecting = "collecting";

        /// <summary>Target reached, but another active goal holds one of its settings; it switches on when that one ends.</summary>
        public const string Waiting = "waiting";

        /// <summary>The bonus is on until <see cref="CommunityGoal.ActiveUntilUtc"/>.</summary>
        public const string Active = "active";

        /// <summary>The bonus has ended; a new round starts at <see cref="CommunityGoal.CooldownUntilUtc"/>.</summary>
        public const string Cooldown = "cooldown";
    }

    /// <summary>The bank currencies a contributor reward can be paid in.</summary>
    public static class GoalCurrency
    {
        public const string PrestigeCoins = "prestige-coins";
        public const string EnlightenedCoins = "enlightened-coins";
        public const string WeaklyEnlightenedCoins = "weakly-enlightened-coins";
        public const string Luminance = "luminance";
        public const string EnlightenmentTokens = "enlightenment-tokens";

        public static readonly string[] All = { PrestigeCoins, EnlightenedCoins, WeaklyEnlightenedCoins, Luminance, EnlightenmentTokens };

        public static bool IsValid(string currency) => Array.IndexOf(All, currency) >= 0;

        /// <summary>How a currency is named to players: "Prestige Coins".</summary>
        public static string Display(string currency) => currency switch
        {
            PrestigeCoins => "Prestige Coins",
            EnlightenedCoins => "Enlightened Coins",
            WeaklyEnlightenedCoins => "Weakly Enlightened Coins",
            Luminance => "Luminance",
            EnlightenmentTokens => "Enlightenment Tokens",
            _ => currency ?? "",
        };
    }

    /// <summary>One server setting a goal changes while its bonus is on, as an admin typed it.</summary>
    public sealed class GoalSetting
    {
        public string Key { get; set; }

        /// <summary>The bonus value, invariant culture ("2", "0.1", "true").</summary>
        public string Value { get; set; }
    }

    /// <summary>A setting the active bonus changed: what it was, and what the goal set it to.</summary>
    /// <summary>A bonus engine multiplier a goal switches on while its bonus runs (BonusReward name, multiplier).</summary>
    public sealed class GoalBonus
    {
        public string Reward { get; set; }
        public double Mult { get; set; } = 2;
    }

    public sealed class AppliedSetting
    {
        public string Key { get; set; }

        /// <summary>"double", "long" or "bool".</summary>
        public string Type { get; set; }

        /// <summary>The value before the bonus, invariant culture.</summary>
        public string Original { get; set; }

        /// <summary>The value the goal set, invariant culture. At the end the original comes back only if the setting still holds this.</summary>
        public string Applied { get; set; }

        /// <summary>
        /// True once the database is confirmed to hold <see cref="Applied"/> (the activation write landed). After a restart, a
        /// setting holding <see cref="Original"/> again was then put back by hand and is left alone; while false it is a lost
        /// write and the bonus value is put back. Null on records stored before this field existed.
        /// </summary>
        public bool? Written { get; set; }

        /// <summary>The goal this record belongs to (set on records in <see cref="CommunityGoalStore.Restoring"/>).</summary>
        public string GoalId { get; set; }
    }

    /// <summary>One account's part in the current round.</summary>
    public sealed class GoalContributor
    {
        public uint AccountId { get; set; }

        /// <summary>The character that contributed last: the one the reward goes to.</summary>
        public uint CharacterGuid { get; set; }

        public string CharacterName { get; set; }

        /// <summary>Items or completions counted for this account this round.</summary>
        public long Count { get; set; }

        public DateTime LastUtc { get; set; }
    }

    /// <summary>A contributor reward not yet paid (the character was offline, or its bank was locked).</summary>
    public sealed class PendingReward
    {
        public uint CharacterGuid { get; set; }
        public string CharacterName { get; set; }
        public string GoalId { get; set; }
        public string GoalName { get; set; }
        public string Currency { get; set; }
        public long Amount { get; set; }
        public DateTime CreatedUtc { get; set; }
    }

    /// <summary>One community goal: its definition and its current round.</summary>
    public sealed class CommunityGoal
    {
        // ---- definition (set by @goal) ----

        /// <summary>Short id, lower case: what @goal commands and the NPC's CommunityGoalId use.</summary>
        public string Id { get; set; }

        /// <summary>Shown to players.</summary>
        public string Name { get; set; }

        /// <summary><see cref="GoalKind"/>.</summary>
        public string Kind { get; set; } = GoalKind.Item;

        /// <summary>Item goals: the WCIDs the NPC takes.</summary>
        public List<uint> Wcids { get; set; } = new();

        /// <summary>Quest goals: the quest flag counted (no @comment).</summary>
        public string Quest { get; set; }

        /// <summary>Items or completions needed.</summary>
        public long Target { get; set; }

        /// <summary>Most one account can add in a round; 0 = no limit. Quest goals default to 1 (each account counts once).</summary>
        public long MaxPerAccount { get; set; }

        /// <summary>How long the bonus stays on. 0 = no bonus time (a reward-only goal goes straight to its cooldown).</summary>
        public double DurationHours { get; set; } = 24;

        /// <summary>After the bonus ends, the wait before a new round starts. 0 = at once.</summary>
        public double CooldownHours { get; set; }

        /// <summary>A round that has not reached its target this long after it started fails and starts again from 0. 0 = no limit.</summary>
        public double WindowHours { get; set; }

        public List<GoalSetting> Settings { get; set; } = new();

        /// <summary>Bonus engine multipliers while the bonus runs (stack with other bonuses, capped). The way to give a goal a
        /// bonus since 2026-12-02; Settings stays for anything else and refuses the multiplier settings.</summary>
        public List<GoalBonus> Bonuses { get; set; } = new();

        /// <summary>NPCs that take hand-ins / show progress for this goal, set from the portal (no world DB edit). An NPC with
        /// the CommunityGoalId property still works too.</summary>
        public List<uint> NpcWcids { get; set; } = new();

        /// <summary>Optional text for players (public Events page, /goals).</summary>
        public string Description { get; set; }

        /// <summary><see cref="GoalCurrency"/>, or null for no contributor reward.</summary>
        public string RewardCurrency { get; set; }

        /// <summary>Paid once per contributing account when the target is reached.</summary>
        public long RewardAmount { get; set; }

        // ---- the current round ----

        /// <summary><see cref="GoalState"/>.</summary>
        public string State { get; set; } = GoalState.Off;

        public long Progress { get; set; }

        /// <summary>Contributing accounts this round, by account id.</summary>
        public Dictionary<uint, GoalContributor> Contributors { get; set; } = new();

        public DateTime? RoundStartedUtc { get; set; }
        public DateTime? ActiveUntilUtc { get; set; }
        public DateTime? ActiveSinceUtc { get; set; }
        public DateTime? CooldownUntilUtc { get; set; }

        /// <summary>The settings the active bonus changed (empty unless Active).</summary>
        public List<AppliedSetting> Applied { get; set; } = new();

        /// <summary>Rounds that reached their target.</summary>
        public int Completions { get; set; }

        public bool HasReward => RewardCurrency != null && RewardAmount > 0;
    }

    /// <summary>Everything the manager stores, as one JSON string in the shard config.</summary>
    public sealed class CommunityGoalStore
    {
        public int Version { get; set; } = 1;
        public List<CommunityGoal> Goals { get; set; } = new();
        public List<PendingReward> Pending { get; set; } = new();

        /// <summary>
        /// Settings put back at a bonus end whose database write is not confirmed yet. Kept (and retried) until it is, so a crash
        /// in between can never leave the bonus value stored with no record of what to put back.
        /// </summary>
        public List<AppliedSetting> Restoring { get; set; } = new();
    }

    /// <summary>What startup recovery does with one setting of a bonus that was on when the server stopped.</summary>
    public enum ActiveRecovery { Nothing, PutBonusBack, LeftReverted }

    /// <summary>What startup recovery does with a setting whose put-back at a bonus end was not confirmed written.</summary>
    public enum RestoreRecovery { Drop, PutOriginalBack, Confirm }

    /// <summary>
    /// The pure rules: how much of a hand-in or a completion counts, and when a round's timers have run out. No database,
    /// no world - unit tested (CommunityGoalTests).
    /// </summary>
    public static class CommunityGoalRules
    {
        /// <summary>
        /// A bonus on at the restart: the setting reads <paramref name="current"/>. Holding the old value again means either
        /// the activation write was lost (put the bonus back) or, once the write was confirmed, an admin put it back by hand
        /// (leave it).
        /// </summary>
        public static ActiveRecovery RecoverActive(string current, AppliedSetting a)
        {
            if (a == null || current == null || current != a.Original || current == a.Applied)
                return ActiveRecovery.Nothing;
            return a.Written == true ? ActiveRecovery.LeftReverted : ActiveRecovery.PutBonusBack;
        }

        /// <summary>
        /// A bonus end whose put-back was not confirmed written. Still the bonus value: put the old value back (also when
        /// another active goal took the setting over - its own write was lost as well, and its record starts from the old
        /// value); the old value: confirm it is written, unless another active goal owns it now; anything else was set by
        /// hand (drop).
        /// </summary>
        public static RestoreRecovery RecoverRestoring(string current, AppliedSetting r, bool heldByActiveGoal)
        {
            if (r == null || current == null)
                return RestoreRecovery.Drop;
            if (current == r.Applied)
                return RestoreRecovery.PutOriginalBack;   // even when another goal holds it now: that goal's write was lost too
            if (current == r.Original && !heldByActiveGoal)
                return RestoreRecovery.Confirm;
            return RestoreRecovery.Drop;
        }

        /// <summary>
        /// All or nothing: the settings a goal switches on, each with its current value as the one to put back. Null (and the
        /// first bad "key=value" in <paramref name="bad"/>) when any of them is not a valid server setting any more, so a bonus
        /// never starts with only some of its settings. <paramref name="typeOf"/> gives a setting's type (null = no such
        /// setting), <paramref name="currentOf"/> its value now.
        /// </summary>
        public static List<AppliedSetting> PlanSettings(IEnumerable<GoalSetting> settings, Func<string, string> typeOf, Func<string, string, string> currentOf, out string bad)
        {
            bad = null;
            var plan = new List<AppliedSetting>();
            foreach (var s in settings ?? Array.Empty<GoalSetting>())
            {
                var type = s == null ? null : typeOf(s.Key);
                if (type == null || !TryParse(type, s.Value, out var value))
                {
                    bad = s == null ? "(empty)" : $"{s.Key}={s.Value}";
                    return null;
                }
                plan.Add(new AppliedSetting { Key = s.Key, Type = type, Original = currentOf(s.Key, type), Applied = Format(value) });
            }
            return plan;
        }

        /// <summary>
        /// How many of <paramref name="offered"/> items or completions count: never past the target, and never past the
        /// account's limit for the round (<paramref name="maxPerAccount"/> 0 = no limit). 0 when nothing more counts.
        /// </summary>
        public static long AcceptCount(long progress, long target, long accountCount, long maxPerAccount, long offered)
        {
            if (offered <= 0 || target <= 0)
                return 0;

            var room = target - Math.Max(0, progress);
            if (maxPerAccount > 0)
                room = Math.Min(room, maxPerAccount - Math.Max(0, accountCount));

            return Math.Max(0, Math.Min(offered, room));
        }

        /// <summary>True when progress went from below <paramref name="pct"/> percent of the target to at or above it.</summary>
        public static bool CrossedPercent(long before, long after, long target, int pct)
            => target > 0 && before * 100 < target * pct && after * 100 >= target * pct;

        /// <summary>True once a round has reached its target.</summary>
        public static bool IsReached(long progress, long target) => target > 0 && progress >= target;

        /// <summary>True when a collecting round with a time limit has run past it without reaching the target.</summary>
        public static bool WindowExpired(DateTime? roundStartedUtc, double windowHours, DateTime nowUtc)
            => windowHours > 0 && roundStartedUtc.HasValue && nowUtc >= roundStartedUtc.Value.AddHours(windowHours);

        /// <summary>True when a time (bonus end, cooldown end) has come.</summary>
        public static bool IsDue(DateTime? atUtc, DateTime nowUtc) => atUtc.HasValue && nowUtc >= atUtc.Value;

        /// <summary>A goal id: 1-32 characters of a-z, 0-9, '-' and '_'.</summary>
        /// <summary>True when an edited goal still counts everything the old one did: same kind, same quest flag, and every old
        /// item wcid still listed (new ones may be added).</summary>
        public static bool CountsStillCover(CommunityGoal old, CommunityGoal edited)
        {
            if (old.Kind != edited.Kind)
                return false;
            if (old.Kind == GoalKind.Quest)
                return string.Equals(old.Quest ?? "", edited.Quest ?? "", StringComparison.OrdinalIgnoreCase);
            var now = new HashSet<uint>(edited.Wcids ?? new List<uint>());
            return (old.Wcids ?? new List<uint>()).All(now.Contains);
        }

        /// <summary>Whether <paramref name="add"/> can go onto <paramref name="balance"/> without passing long.MaxValue.</summary>
        public static bool Fits(long balance, long add) => add <= 0 || balance <= long.MaxValue - add;

        /// <summary>
        /// Whether a portal save may go ahead: <paramref name="create"/> true = the New goal form (refused when the id is
        /// already taken, so it never overwrites someone else's goal), false = an edit (refused when the goal is gone),
        /// null = no intent sent (old callers: create or update). Null when allowed, else the message (ASCII).
        /// </summary>
        public static string SaveIntentProblem(bool? create, bool exists, string id)
        {
            if (create == true && exists)
                return $"A goal with id {id} already exists. Pick another id, or edit that goal.";
            if (create == false && !exists)
                return $"Goal {id} no longer exists (deleted?). Refresh the page.";
            return null;
        }

        public static bool IsValidId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 32)
                return false;
            foreach (var c in id)
                if (!(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && c != '-' && c != '_')
                    return false;
            return true;
        }

        /// <summary>A setting value written the one way the store keeps it (invariant culture, round-trip for doubles).</summary>
        public static string Format(object value) => value switch
        {
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            long l => l.ToString(CultureInfo.InvariantCulture),
            bool b => b ? "true" : "false",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };

        /// <summary>Reads a setting value of the given type ("double", "long", "bool"); false for anything that does not parse
        /// or a double that is not finite.</summary>
        public static bool TryParse(string type, string text, out object value)
        {
            value = null;
            if (text == null)
                return false;
            text = text.Trim();

            switch (type)
            {
                case "double":
                    if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
                    {
                        value = d;
                        return true;
                    }
                    return false;
                case "long":
                    if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
                    {
                        value = l;
                        return true;
                    }
                    return false;
                case "bool":
                    if (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1") { value = true; return true; }
                    if (text.Equals("false", StringComparison.OrdinalIgnoreCase) || text == "0") { value = false; return true; }
                    return false;
                default:
                    return false;
            }
        }

        /// <summary>"1d 4h", "3h 12m", "45m" - plain ASCII for the client.</summary>
        public static string Span(TimeSpan t)
        {
            if (t < TimeSpan.Zero)
                t = TimeSpan.Zero;
            if (t.TotalDays >= 1)
                return $"{(int)t.TotalDays}d {t.Hours}h";
            if (t.TotalHours >= 1)
                return $"{(int)t.TotalHours}h {t.Minutes}m";
            return $"{Math.Max(1, (int)Math.Ceiling(t.TotalMinutes))}m";
        }
    }
}
