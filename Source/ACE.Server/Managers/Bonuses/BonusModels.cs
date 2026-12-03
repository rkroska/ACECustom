using System;
using System.Collections.Generic;
using System.Linq;

namespace ACE.Server.Managers.Bonuses
{
    /// <summary>The rewards the bonus engine can multiply (docs/BONUS_ENGINE_PLAN.md section 1). Stored by name.</summary>
    public enum BonusReward
    {
        KillLum,
        PCoins,
        Bounty,
        QuestLum,
        QuestCoins,
        QuestEnl,
        Clap,
        Luck,
        Shiny,
        Mutation,
        /// <summary>Bounty kill credit (zone bounties and Bounty Ledger item bounties); rewards unchanged (Discord 2026-12-02).</summary>
        BountyKills,
        /// <summary>Item bounty drop chance (Flawless 2026-12-02).</summary>
        BountyDrops,
    }

    public static class BonusRewards
    {
        public static readonly BonusReward[] All = (BonusReward[])Enum.GetValues(typeof(BonusReward));
        public static readonly int Count = All.Length;

        /// <summary>Kill rewards are T11+ only (owner 2026-12-02); everything else has no tier gate.</summary>
        public static int MinTier(BonusReward r) => r switch
        {
            BonusReward.KillLum => 11,
            BonusReward.PCoins => 11,
            BonusReward.Luck => 11,
            BonusReward.BountyKills => 11,
            BonusReward.BountyDrops => 11,
            _ => 0,
        };

        /// <summary>Short ASCII label for the client and the portal.</summary>
        public static string Label(BonusReward r) => r switch
        {
            BonusReward.KillLum => "Kill luminance (T11+)",
            BonusReward.PCoins => "Prestige Coins per kill (T11+)",
            BonusReward.Bounty => "Luminance bounty rewards",
            BonusReward.QuestLum => "Quest luminance",
            BonusReward.QuestCoins => "Quest Enlightened Coins",
            BonusReward.QuestEnl => "Quest Enlightenment Tokens",
            BonusReward.Clap => "/clap coins",
            BonusReward.Luck => "Loot luck (T11+, one extra roll)",
            BonusReward.Shiny => "Shiny spawn chance",
            BonusReward.Mutation => "Pet stat mutation chance",
            BonusReward.BountyKills => "Bounty kill credit (T11+)",
            BonusReward.BountyDrops => "Bounty drop chance (T11+)",
            _ => r.ToString(),
        };

        /// <summary>Luck is a roll count, not a multiplier: any rule above 1 means "one extra roll".</summary>
        public static bool IsFlag(BonusReward r) => r == BonusReward.Luck;

        /// <summary>Rewards paid as an amount to an account (the extra is tracked and can be capped per account).</summary>
        public static bool IsAmount(BonusReward r) => r != BonusReward.Luck && r != BonusReward.Shiny && r != BonusReward.Mutation
            && r != BonusReward.BountyKills && r != BonusReward.BountyDrops;

        public static bool TryParse(string s, out BonusReward r) => Enum.TryParse(s, true, out r) && Enum.IsDefined(typeof(BonusReward), r);
    }

    public sealed class BonusRule
    {
        public BonusReward Reward { get; set; }
        public double Mult { get; set; } = 2;
    }

    public static class BonusSource
    {
        public const string Rotation = "rotation";
        public const string Manual = "manual";
        public const string Goal = "goal";
    }

    /// <summary>A timed bonus: a rotation week or a manual event (goal bonuses live on the goal itself).</summary>
    public sealed class BonusEvent
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Source { get; set; } = BonusSource.Manual;
        /// <summary>Rotation week id for a rotation event.</summary>
        public string SourceId { get; set; }
        public List<BonusRule> Rules { get; set; } = new();
        public DateTime StartUtc { get; set; }
        public DateTime EndUtc { get; set; }
        public bool EndedEarly { get; set; }
        public string StartedBy { get; set; }
        /// <summary>Set once the start / end were announced (so a restart never announces twice).</summary>
        public bool StartAnnounced { get; set; }
        public bool EndAnnounced { get; set; }
    }

    public sealed class RotationWeek
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public List<BonusRule> Rules { get; set; } = new();
        public bool Enabled { get; set; } = true;
        /// <summary>Relative pick weight among enabled weeks.</summary>
        public double Weight { get; set; } = 1;
        /// <summary>Rare weeks are kept out of the normal rotation unless their (small) weight is set.</summary>
        public bool Rare { get; set; }
    }

    public sealed class RotationSchedule
    {
        /// <summary>Off by default: nothing starts on its own until an admin turns the rotation on.</summary>
        public bool Enabled { get; set; }
        /// <summary>Day the week starts (0 = Sunday .. 6 = Saturday), UTC.</summary>
        public int StartDow { get; set; } = 1;
        public int StartHourUtc { get; set; } = 0;
        public double DurationHours { get; set; } = 168;
        public bool NoRepeat { get; set; } = true;
        /// <summary>Admin only: the week the next pick uses (cleared once used). Never shown publicly.</summary>
        public string NextPickId { get; set; }
        /// <summary>The boundary (UTC) of the last week that was picked; one pick per boundary, persisted before announcing.</summary>
        public DateTime? LastBoundaryUtc { get; set; }
        public string LastWeekId { get; set; }
    }

    public sealed class AnnounceSettings
    {
        public bool InGame { get; set; } = true;
        /// <summary>Discord channel for event and goal posts (0 = no Discord posts).</summary>
        public long DiscordChannelId { get; set; }
        public List<int> GoalPercents { get; set; } = new() { 10, 50, 90 };
    }

    public sealed class ExclusionSettings
    {
        /// <summary>Extra NPC wcids whose quest rewards are never multiplied.</summary>
        public List<uint> AddNpcs { get; set; } = new();
        /// <summary>NPC wcids the automatic converter check flagged, but an admin cleared.</summary>
        public List<uint> AllowNpcs { get; set; } = new();
        /// <summary>Bounty reward wcids the bounty bonus multiplies (item bounty rows like Hyssop stay x1).</summary>
        public List<uint> BountyTokenWcids { get; set; } = new() { 300101211, 227190187 };
        /// <summary>Whether the Bounty reward bonus also multiplies bounty tokens paid by completed ITEM bounties (Bounty Ledger,
        /// region item bounties). True = the original behaviour; false = item bounties always pay x1 (Caleb 2026-12-03: live setting).</summary>
        public bool ItemBountyTokens { get; set; } = true;
    }

    public sealed class BonusStore
    {
        public int Version { get; set; } = 1;
        /// <summary>Master switch: off = every multiplier is exactly 1.</summary>
        public bool Enabled { get; set; } = true;
        /// <summary>Stacking cap for all sources together (owner: x3).</summary>
        public double Cap { get; set; } = 3;
        /// <summary>Per-account cap on the bonus EXTRA per reward per event (reward name -> amount, 0 / missing = no cap).</summary>
        public Dictionary<string, long> AccountCaps { get; set; } = new(StringComparer.OrdinalIgnoreCase) { ["Clap"] = 2000 };
        public RotationSchedule Rotation { get; set; } = new();
        public List<RotationWeek> Weeks { get; set; } = new();
        public List<BonusEvent> Events { get; set; } = new();
        public AnnounceSettings Announce { get; set; } = new();
        public ExclusionSettings Exclusions { get; set; } = new();
    }

    /// <summary>One live-or-scheduled multiplier source in the engine snapshot (event or goal bonus).</summary>
    public sealed class BonusSourceEntry
    {
        public string Key { get; init; }
        public string Name { get; init; }
        public string Kind { get; init; }
        public DateTime StartUtc { get; init; }
        public DateTime EndUtc { get; init; }
        /// <summary>Indexed by (int)BonusReward; 1 = no change.</summary>
        public double[] Mults { get; init; }

        public bool IsLive(DateTime now) => StartUtc <= now && now < EndUtc;

        public static double[] MultsFrom(IEnumerable<BonusRule> rules)
        {
            var m = new double[BonusRewards.Count];
            for (var i = 0; i < m.Length; i++)
                m[i] = 1;
            if (rules != null)
                foreach (var r in rules)
                    if ((int)r.Reward >= 0 && (int)r.Reward < m.Length && double.IsFinite(r.Mult) && r.Mult > 0)
                        m[(int)r.Reward] *= r.Mult;
            return m;
        }
    }

    /// <summary>The pure rules of the engine: no database, no world - unit tested (BonusEngineTests).</summary>
    public static class BonusRules
    {
        public const double MaxCap = 10;
        public const double MaxHours = 720;

        /// <summary>
        /// The preset weeks (owner rulings 2026-12-01, Discord review with Flawless 2026-12-02: kill lum and pcoins x1.5, bounty
        /// week counts kills faster instead of paying more, clap and bounty-reward weeks kept but off - abused by AFK players /
        /// saved-up turn-ins). Seeded once when the store has no weeks; all editable on the Bonuses page.
        /// </summary>
        public static List<RotationWeek> DefaultWeeks() => new()
        {
            Week("kill-lum", "Luminance Week", "1.5x luminance from T11+ kills.", BonusReward.KillLum, 1.5),
            Week("bounty-kills", "Bounty Week", "T11+ kills count 1.5x toward bounties and Bounty Ledger bounties.", BonusReward.BountyKills, 1.5),
            Week("bounty-drops", "Bounty Hunt Week", "Double bounty drop chance on T11+ kills.", BonusReward.BountyDrops, 2),
            Week("pcoins", "Prestige Week", "1.5x Prestige Coins from T11+ kills.", BonusReward.PCoins, 1.5),
            Week("quest-lum", "Questing Week", "Double luminance from quests.", BonusReward.QuestLum, 2),
            Week("quest-coins", "Enlightened Week", "Double Enlightened Coins from quests.", BonusReward.QuestCoins, 2),
            Week("quest-enl", "Enlightenment Week", "Double Enlightenment Tokens from quests.", BonusReward.QuestEnl, 2),
            Week("clap", "Clap Week", "Double coins from /clap.", BonusReward.Clap, 2, enabled: false),
            Week("bounty", "Bounty Reward Week", "Double luminance bounty rewards.", BonusReward.Bounty, 2, enabled: false),
            Week("luck", "Luck Week", "One extra loot roll on T11+ kills (best roll wins).", BonusReward.Luck, 2),
            Week("shiny", "Shiny Week", "Triple shiny spawn chance.", BonusReward.Shiny, 3),
            Week("mutation", "Mutation Week", "1.5x pet stat mutation chance.", BonusReward.Mutation, 1.5, rare: true, weight: 0.25),
        };

        private static RotationWeek Week(string id, string name, string desc, BonusReward r, double mult, bool rare = false, double weight = 1, bool enabled = true) => new()
        {
            Id = id,
            Name = name,
            Description = desc,
            Rules = new List<BonusRule> { new() { Reward = r, Mult = mult } },
            Rare = rare,
            Weight = weight,
            Enabled = enabled,
        };

        /// <summary>The product of every live source's multiplier for a reward at a tier, clamped to [1, cap]. Engine off = 1.</summary>
        public static double Mult(IReadOnlyList<BonusSourceEntry> sources, bool enabled, double cap, BonusReward reward, int tier, DateTime now)
        {
            if (!enabled || sources == null || sources.Count == 0)
                return 1.0;
            if (tier < BonusRewards.MinTier(reward))
                return 1.0;
            var i = (int)reward;
            var m = 1.0;
            for (var s = 0; s < sources.Count; s++)
            {
                var src = sources[s];
                if (src.IsLive(now))
                    m *= src.Mults[i];
            }
            if (!(m > 1.0))
                return 1.0;
            return Math.Min(m, Math.Max(1.0, cap));
        }

        /// <summary>Random rounding: 2.5 -> 2 or 3 (50/50), so small multipliers still average right. <paramref name="roll"/> in [0,1).</summary>
        public static long RandomRound(double value, double roll)
        {
            if (!double.IsFinite(value) || value <= 0)
                return 0;
            if (value >= long.MaxValue)
                return long.MaxValue;
            var floor = Math.Floor(value);
            var frac = value - floor;
            return (long)floor + (roll < frac ? 1 : 0);
        }

        /// <summary>The amount after a multiplier, with the account cap on the EXTRA applied. alreadyExtra = extra paid this event.</summary>
        public static long Apply(long amount, double mult, long cap, long alreadyExtra, double roll, out long extra)
        {
            extra = 0;
            if (amount <= 0 || !(mult > 1.0))
                return amount;
            var total = RandomRound(amount * mult, roll);
            extra = Math.Max(0, total - amount);
            if (cap > 0)
                extra = Math.Max(0, Math.Min(extra, cap - Math.Max(0, alreadyExtra)));
            return amount + extra;
        }

        /// <summary>The most recent rotation boundary at or before <paramref name="now"/>.</summary>
        public static DateTime LastBoundary(RotationSchedule s, DateTime now)
        {
            var hour = Math.Clamp(s.StartHourUtc, 0, 23);
            var dow = Math.Clamp(s.StartDow, 0, 6);
            var candidate = new DateTime(now.Year, now.Month, now.Day, hour, 0, 0, DateTimeKind.Utc);
            var back = ((int)candidate.DayOfWeek - dow + 7) % 7;
            candidate = candidate.AddDays(-back);
            if (candidate > now)
                candidate = candidate.AddDays(-7);
            return candidate;
        }

        /// <summary>Weighted random pick over enabled weeks with a weight above 0, skipping last week when NoRepeat. Null = none.</summary>
        public static RotationWeek PickWeek(IReadOnlyList<RotationWeek> weeks, string lastId, bool noRepeat, string forcedId, double roll)
        {
            if (weeks == null || weeks.Count == 0)
                return null;
            if (!string.IsNullOrEmpty(forcedId))
            {
                // a forced pick still has to be a week staff left on (a disabled week, like Clap, never runs)
                var forced = weeks.FirstOrDefault(w => w.Id == forcedId);
                if (forced != null && forced.Enabled && forced.Rules.Count > 0)
                    return forced;
            }
            var pool = weeks.Where(w => w.Enabled && w.Weight > 0 && w.Rules.Count > 0).ToList();
            if (noRepeat && pool.Count > 1)
                pool = pool.Where(w => w.Id != lastId).ToList();
            if (pool.Count == 0)
                return null;
            var total = pool.Sum(w => w.Weight);
            var x = Math.Clamp(roll, 0, 0.999999999) * total;
            foreach (var w in pool)
            {
                if (x < w.Weight)
                    return w;
                x -= w.Weight;
            }
            return pool[^1];
        }

        /// <summary>The highest percent of the list that progress crossed going from before to after (0 = none).</summary>
        public static int CrossedMilestone(long before, long after, long target, IEnumerable<int> percents)
        {
            if (target <= 0 || percents == null)
                return 0;
            var best = 0;
            foreach (var pct in percents)
                if (pct > 0 && pct < 100 && before * 100 < target * pct && after * 100 >= target * pct && pct > best)
                    best = pct;
            return best;
        }

        /// <summary>Null when a rule list is valid, else the reason (ASCII).</summary>
        public static string ValidateRules(IReadOnlyList<BonusRule> rules, double cap)
        {
            if (rules == null || rules.Count == 0)
                return "Add at least one reward.";
            foreach (var r in rules)
            {
                if (!Enum.IsDefined(typeof(BonusReward), r.Reward))
                    return "Unknown reward.";
                if (!double.IsFinite(r.Mult) || r.Mult < 1 || r.Mult > Math.Max(1, cap))
                    return $"{r.Reward}: the multiplier must be between 1 and {cap:0.##}.";
            }
            if (rules.GroupBy(r => r.Reward).Any(g => g.Count() > 1))
                return "Each reward can appear once.";
            return null;
        }

        /// <summary>Plain ASCII "Kill luminance (T11+) x2, Shiny spawn chance x3". A flag at x1 does nothing and reads "(off)".</summary>
        public static string Describe(IEnumerable<BonusRule> rules) =>
            string.Join(", ", (rules ?? Enumerable.Empty<BonusRule>()).Select(r => BonusRewards.IsFlag(r.Reward)
                ? (r.Mult > 1.0 ? BonusRewards.Label(r.Reward) : $"{BonusRewards.Label(r.Reward)} (off)")
                : $"{BonusRewards.Label(r.Reward)} x{r.Mult:0.##}"));

        /// <summary>Only the 7-bit printable ASCII the client can draw (CLAUDE.md hard rule).</summary>
        public static string Ascii(string s, int max = 200)
        {
            if (string.IsNullOrEmpty(s))
                return s;
            var chars = s.Where(c => c >= 32 && c < 127).ToArray();
            var t = new string(chars).Trim();
            return t.Length > max ? t.Substring(0, max) : t;
        }

        /// <summary>Client-safe multi-line text: keeps "\n" and printable 7-bit ASCII (indentation too), drops everything else (carriage returns included).</summary>
        public static string AsciiLines(string s, int max = 4000)
        {
            if (string.IsNullOrEmpty(s))
                return s;
            var t = new string(s.Where(c => c == '\n' || (c >= 32 && c < 127)).ToArray()).TrimEnd();
            return t.Length > max ? t.Substring(0, max) : t;
        }
    }
}
