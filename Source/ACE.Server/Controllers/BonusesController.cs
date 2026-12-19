using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Database;
using ACE.Entity.Enum;
using ACE.Server.Managers;
using ACE.Server.Managers.Bonuses;
using ACE.Server.Managers.CommunityGoals;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

namespace ACE.Server.Web.Controllers
{
    /// <summary>
    /// Bonuses admin page (2026-12-02): master switch and cap, rotation weeks and their multipliers, timed events, community goals
    /// and their bonuses, announcements, quest-NPC exclusions, change history and extra-paid stats. Gated by the "bonuses" portal
    /// page; every write also needs Developer+ (as Zone Control). GET public is anonymous: only what is live right now.
    /// </summary>
    [Route("api/bonuses")]
    public class BonusesController : BaseController
    {
        public const AccessLevel MinEditLevel = AccessLevel.Developer;

        // the camelCase / enum-name shape the page reads, independent of the MVC serializer and of mods changing Newtonsoft defaults
        private static readonly JsonSerializerSettings Out = new()
        {
            ContractResolver = new DefaultContractResolver { NamingStrategy = new CamelCaseNamingStrategy() },
            Converters = { new StringEnumConverter() },
            DateTimeZoneHandling = DateTimeZoneHandling.Utc,
            Formatting = Formatting.None,
        };

        private IActionResult Json(object o) => Content(JsonConvert.SerializeObject(o, Out), "application/json");

        private string Actor => User?.Identity?.Name ?? $"account {CurrentAccountId}";

        private bool CanEditNow()
        {
            var id = CurrentAccountId;
            if (id == null)
                return false;
            var account = DatabaseManager.Authentication.GetAccountById(id.Value);
            return account != null && (AccessLevel)account.AccessLevel >= MinEditLevel && PortalAccessManager.CanAccess((AccessLevel)account.AccessLevel, PortalPages.Bonuses);
        }

        private IActionResult Read(Func<IActionResult> f) => Guard(false, f);

        private IActionResult Write(Func<string> f) => Guard(true, () =>
        {
            var error = f();
            return error == null ? Json(new { ok = true }) : BadRequest(new { message = error });
        });

        private IActionResult Guard(bool write, Func<IActionResult> f)
        {
            if (!HasPortalAccess(PortalPages.Bonuses))
                return Forbid();
            try
            {
                if (write && !CanEditNow())
                    return StatusCode(403, new { message = "Changing bonuses needs Developer access or higher." });
                return f();
            }
            catch (Exception ex)
            {
                var id = Guid.NewGuid().ToString();
                Log.Error($"[Correlation ID: {id}] Bonuses request failed", ex);
                return StatusCode(500, new { message = "The bonuses request failed.", correlationId = id });
            }
        }

        // ================================================================== DTOs

        public class RuleDto
        {
            public string Reward { get; set; }
            public double Mult { get; set; }
        }

        private static List<BonusRule> Rules(IEnumerable<RuleDto> rules, out string error)
        {
            error = null;
            var list = new List<BonusRule>();
            foreach (var r in rules ?? Enumerable.Empty<RuleDto>())
            {
                if (!BonusRewards.TryParse(r?.Reward, out var reward))
                {
                    error = $"Unknown reward {r?.Reward}.";
                    return null;
                }
                list.Add(new BonusRule { Reward = reward, Mult = r.Mult });
            }
            return list;
        }

        // ================================================================== read

        [HttpGet("overview")]
        public IActionResult Overview() => Read(() =>
        {
            var store = BonusManager.Snapshot();
            return Json(new
            {
                canEdit = CanEditNow(),
                loadFailed = BonusManager.LoadFailed,
                nowUtc = DateTime.UtcNow,
                store,
                discordChannelText = store.Announce.DiscordChannelId.ToString(System.Globalization.CultureInfo.InvariantCulture),   // 18-digit ids lose precision as a JS number
                rewards = BonusRewards.All.Select(r => new { key = r.ToString(), label = BonusRewards.Label(r), minTier = BonusRewards.MinTier(r), isFlag = BonusRewards.IsFlag(r), isAmount = BonusRewards.IsAmount(r) }),
                effective = BonusManager.Effective(),
                nextBoundaryUtc = BonusRules.LastBoundary(store.Rotation, DateTime.UtcNow).AddDays(7),
                paid = BonusEngine.PaidSummaries(),
                converter = new { computedUtc = BonusQuestRules.ComputedUtc, lastError = BonusQuestRules.LastError, count = BonusQuestRules.Converters().Count },
                goals = CommunityGoalManager.Snapshot().Select(GoalOut),
                goalsLoadFailed = CommunityGoalManager.LoadFailed,
                goalCurrencies = GoalCurrency.All.Select(c => new { key = c, label = GoalCurrency.Display(c) }),
                maxCap = BonusRules.MaxCap,
            });
        });

        private static object GoalOut(CommunityGoal g) => new
        {
            g.Id, g.Name, g.Kind, g.Wcids, g.Quest, g.Target, g.MaxPerAccount, g.DurationHours, g.CooldownHours, g.WindowHours,
            g.Settings, g.Bonuses, g.NpcWcids, g.Description, g.RewardCurrency, g.RewardAmount,
            g.State, g.Progress, contributors = g.Contributors?.Count ?? 0, g.RoundStartedUtc, g.ActiveUntilUtc, g.ActiveSinceUtc, g.CooldownUntilUtc, g.Completions,
        };

        [HttpGet("changes")]
        public IActionResult Changes([FromQuery] int limit = 100) => Read(() => Json(BonusDb.ListChanges(Math.Clamp(limit, 1, 500))));

        [HttpGet("converters")]
        public IActionResult Converters() => Read(() => Json(BonusQuestRules.Converters()));

        [HttpGet("why/{wcid}")]
        public IActionResult Why(uint wcid) => Read(() => Json(new { wcid, reason = BonusQuestRules.WhyNot(wcid), verdict = BonusQuestRules.Lookup(wcid) }));

        // ================================================================== public (no login)

        private static object _publicCache;
        private static DateTime _publicCachedUtc;
        private static readonly object _publicLock = new();

        /// <summary>
        /// What is live right now (never next week's pick): this week's Town Network quest and Yaraq invasion, bonuses, and
        /// collecting / active community goals. Cached 15 s.
        /// </summary>
        [AllowAnonymous]
        [HttpGet("public")]
        public IActionResult Public()
        {
            if (!ServerConfig.enable_web_portal.Value)
                return StatusCode(503);
            lock (_publicLock)
            {
                var now = DateTime.UtcNow;
                if (_publicCache == null || (now - _publicCachedUtc).TotalSeconds >= 15)
                {
                    var snap = BonusEngine.Current;
                    _publicCache = new
                    {
                        nowUtc = now,
                        cap = snap.Cap,
                        weekly = WeeklyRotations.Live(now),
                        bonuses = BonusManager.LiveSources().Select(s => new
                        {
                            name = s.Name,
                            kind = s.Kind,
                            endUtc = s.EndUtc,
                            rewards = BonusRewards.All.Where(r => s.Mults[(int)r] > 1.0)
                                .Select(r => new { label = BonusRewards.Label(r), mult = s.Mults[(int)r], isFlag = BonusRewards.IsFlag(r) }),
                        }),
                        goals = CommunityGoalManager.PublicGoals
                            .Where(g => g.State == GoalState.Collecting || g.State == GoalState.Active || g.State == GoalState.Waiting)
                            .Select(g => new
                            {
                                name = g.Name,
                                description = g.Description,
                                howTo = CommunityGoalManager.Describe(g),
                                state = g.State,
                                progress = g.Progress,
                                target = g.Target,
                                activeUntilUtc = g.ActiveUntilUtc,
                                reward = CommunityGoalManager.BonusText(g).Trim(),
                            }),
                    };
                    _publicCachedUtc = now;
                }
                return Json(_publicCache);
            }
        }

        // ================================================================== settings

        public class SettingsDto
        {
            public bool Enabled { get; set; }
            public double Cap { get; set; }
            public Dictionary<string, long> AccountCaps { get; set; }
        }

        [HttpPost("settings")]
        public IActionResult Settings([FromBody] SettingsDto d) => Write(() =>
        {
            if (d == null) return "Nothing sent.";
            if (!double.IsFinite(d.Cap) || d.Cap < 1 || d.Cap > BonusRules.MaxCap) return $"The cap must be between 1 and {BonusRules.MaxCap}.";
            var caps = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in d.AccountCaps ?? new())
            {
                if (!BonusRewards.TryParse(kv.Key, out var r)) return $"Unknown reward {kv.Key}.";
                if (kv.Value < 0) return $"{kv.Key}: a cap can't be negative (0 = no cap).";
                if (kv.Value > 0) caps[r.ToString()] = kv.Value;
            }
            return BonusManager.Edit(Actor, "settings", $"engine {(d.Enabled ? "on" : "off")}, cap x{d.Cap:0.##}", s =>
            {
                s.Enabled = d.Enabled;
                s.Cap = d.Cap;
                s.AccountCaps = caps;
                return null;
            });
        });

        [HttpPost("endall")]
        public IActionResult EndAll() => Write(() => BonusManager.EndAll(Actor));

        [HttpPost("reload")]
        public IActionResult Reload() => Write(() => BonusManager.Reload(Actor));

        // ================================================================== rotation

        public class WeekDto
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public string Description { get; set; }
            public List<RuleDto> Rules { get; set; }
            public bool Enabled { get; set; }
            public double Weight { get; set; }
            public bool Rare { get; set; }
        }

        public class RotationDto
        {
            public bool Enabled { get; set; }
            public int StartDow { get; set; }
            public int StartHourUtc { get; set; }
            public double DurationHours { get; set; }
            public bool NoRepeat { get; set; }
            public string NextPickId { get; set; }
            public List<WeekDto> Weeks { get; set; }
        }

        [HttpPost("rotation")]
        public IActionResult Rotation([FromBody] RotationDto d) => Write(() =>
        {
            if (d?.Weeks == null) return "Nothing sent.";
            if (d.StartDow < 0 || d.StartDow > 6 || d.StartHourUtc < 0 || d.StartHourUtc > 23) return "Pick a start day and an hour (UTC).";
            if (!double.IsFinite(d.DurationHours) || d.DurationHours < 1 || d.DurationHours > 168) return "A week lasts 1 to 168 hours.";
            var weeks = new List<RotationWeek>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var w in d.Weeks)
            {
                var id = (w.Id ?? "").Trim().ToLowerInvariant();
                if (id.Length == 0 || id.Length > 40 || !id.All(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-')) return $"Week id '{BonusRules.Ascii(w.Id, 40)}': a-z, 0-9 and '-' only.";
                if (!ids.Add(id)) return $"Two weeks have the id {id}.";
                if (string.IsNullOrWhiteSpace(w.Name)) return $"{id}: give it a name.";
                if (!double.IsFinite(w.Weight) || w.Weight < 0 || w.Weight > 100) return $"{id}: the weight must be 0 to 100.";
                var rules = Rules(w.Rules, out var err);
                if (err != null) return $"{id}: {err}";
                weeks.Add(new RotationWeek
                {
                    Id = id,
                    Name = BonusRules.Ascii(w.Name, 60),
                    Description = BonusRules.Ascii(w.Description, 200),
                    Rules = rules,
                    Enabled = w.Enabled,
                    Weight = w.Weight,
                    Rare = w.Rare,
                });
            }
            var next = string.IsNullOrWhiteSpace(d.NextPickId) ? null : d.NextPickId.Trim().ToLowerInvariant();
            if (next != null && !ids.Contains(next)) return $"The forced next week {next} is not in the list.";
            return BonusManager.Edit(Actor, "rotation", $"rotation {(d.Enabled ? "on" : "off")}, {weeks.Count} weeks, next {next ?? "random"}", s =>
            {
                foreach (var w in weeks)
                {
                    var problem = BonusRules.ValidateRules(w.Rules, s.Cap);
                    if (problem != null && w.Enabled) return $"{w.Id}: {problem}";
                }
                s.Rotation.Enabled = d.Enabled;
                s.Rotation.StartDow = d.StartDow;
                s.Rotation.StartHourUtc = d.StartHourUtc;
                s.Rotation.DurationHours = d.DurationHours;
                s.Rotation.NoRepeat = d.NoRepeat;
                s.Rotation.NextPickId = next;
                s.Weeks = weeks;
                return null;
            });
        });

        // ================================================================== events

        public class EventStartDto
        {
            public string Name { get; set; }
            public double Hours { get; set; }
            public List<RuleDto> Rules { get; set; }
        }

        [HttpPost("events")]
        public IActionResult StartEvent([FromBody] EventStartDto d) => Write(() =>
        {
            if (d == null) return "Nothing sent.";
            var rules = Rules(d.Rules, out var err);
            return err ?? BonusManager.StartManual(Actor, d.Name, rules, d.Hours, out _);
        });

        [HttpPost("events/{id}/end")]
        public IActionResult EndEvent(string id) => Write(() => BonusManager.EndEvent(Actor, id));

        public class HoursDto
        {
            public double Hours { get; set; }
        }

        [HttpPost("events/{id}/extend")]
        public IActionResult ExtendEvent(string id, [FromBody] HoursDto d) => Write(() => BonusManager.ExtendEvent(Actor, id, d?.Hours ?? 0));

        /// <summary>Changes the multipliers of a running or upcoming event (a live rotation week copies its week's rules when it starts).</summary>
        [HttpPost("events/{id}/rules")]
        public IActionResult EventRules(string id, [FromBody] List<RuleDto> d) => Write(() =>
        {
            var rules = Rules(d, out var err);
            if (err != null) return err;
            return BonusManager.Edit(Actor, "event-rules", $"{id}: {BonusRules.Describe(rules)}", s =>
            {
                var e = s.Events.FirstOrDefault(x => x.Id == id);
                if (e == null) return $"No event {id}.";
                if (e.EndUtc <= DateTime.UtcNow) return $"{id} is over.";
                var problem = BonusRules.ValidateRules(rules, s.Cap);
                if (problem != null) return problem;
                e.Rules = rules;
                return null;
            });
        });

        // ================================================================== announcements / exclusions

        public class AnnounceDto
        {
            public bool InGame { get; set; }
            public string DiscordChannelId { get; set; }
            public List<int> GoalPercents { get; set; }
        }

        [HttpPost("announce")]
        public IActionResult Announce([FromBody] AnnounceDto d) => Write(() =>
        {
            if (d == null) return "Nothing sent.";
            long channel = 0;
            if (!string.IsNullOrWhiteSpace(d.DiscordChannelId) && (!long.TryParse(d.DiscordChannelId.Trim(), out channel) || channel < 0))
                return "The Discord channel id is a number (0 or empty = no Discord posts).";
            var pct = (d.GoalPercents ?? new()).Distinct().OrderBy(x => x).ToList();
            if (pct.Any(x => x < 1 || x > 99)) return "Milestone percents are 1 to 99.";
            return BonusManager.Edit(Actor, "announce", $"in game {d.InGame}, discord {channel}, percents {string.Join(",", pct)}", s =>
            {
                s.Announce.InGame = d.InGame;
                s.Announce.DiscordChannelId = channel;
                s.Announce.GoalPercents = pct;
                return null;
            });
        });

        public class TestPostDto
        {
            public string Message { get; set; }
        }

        [HttpPost("announce/test")]
        public IActionResult TestPost([FromBody] TestPostDto d) => Write(() =>
        {
            var text = BonusRules.Ascii(d?.Message, 300);
            if (string.IsNullOrWhiteSpace(text)) return "Write a message.";
            if (BonusManager.Snapshot().Announce.DiscordChannelId <= 0) return "Set a Discord channel first.";
            BonusManager.AnnounceDiscordOnly("[Test] " + text);
            BonusDb.LogChange(Actor, "announce-test", text, null, null);
            return null;
        });

        public class ExclusionsDto
        {
            public List<uint> AddNpcs { get; set; }
            public List<uint> AllowNpcs { get; set; }
            public List<uint> BountyTokenWcids { get; set; }
            /// <summary>Null = leave as it is.</summary>
            public bool? ItemBountyTokens { get; set; }
        }

        [HttpPost("exclusions")]
        public IActionResult Exclusions([FromBody] ExclusionsDto d) => Write(() =>
        {
            if (d == null) return "Nothing sent.";
            var add = (d.AddNpcs ?? new()).Distinct().ToList();
            var allow = (d.AllowNpcs ?? new()).Distinct().ToList();
            if (add.Intersect(allow).Any()) return "An NPC can't be both excluded and allowed.";
            return BonusManager.Edit(Actor, "exclusions", $"{add.Count} excluded, {allow.Count} allowed", s =>
            {
                s.Exclusions.AddNpcs = add;
                s.Exclusions.AllowNpcs = allow;
                s.Exclusions.BountyTokenWcids = (d.BountyTokenWcids ?? new()).Distinct().ToList();
                if (d.ItemBountyTokens.HasValue)
                    s.Exclusions.ItemBountyTokens = d.ItemBountyTokens.Value;
                return null;
            });
        });

        [HttpPost("recompute")]
        public IActionResult Recompute() => Write(() => BonusQuestRules.Recompute());

        // ================================================================== community goals

        public class GoalDto
        {
            public string Name { get; set; }
            public string Kind { get; set; }
            public List<uint> Wcids { get; set; }
            public string Quest { get; set; }
            public long Target { get; set; }
            public long MaxPerAccount { get; set; }
            public double DurationHours { get; set; }
            public double CooldownHours { get; set; }
            public double WindowHours { get; set; }
            public List<GoalSetting> Settings { get; set; }
            public List<GoalBonus> Bonuses { get; set; }
            public List<uint> NpcWcids { get; set; }
            public string Description { get; set; }
            public string RewardCurrency { get; set; }
            public long RewardAmount { get; set; }
            /// <summary>true from the New goal form, false from Edit; null = create or update (older clients).</summary>
            public bool? Create { get; set; }
        }

        private string GoalWrite(string action, string id, Func<CommunityGoalStore, string> edit)
        {
            var error = CommunityGoalManager.Edit(edit);
            if (error == null)
                BonusDb.LogChange(Actor, action, id, null, null);
            return error;
        }

        [HttpPost("goals/{id}")]
        public IActionResult SaveGoal(string id, [FromBody] GoalDto d) => Write(() =>
        {
            id = (id ?? "").Trim().ToLowerInvariant();
            if (!CommunityGoalRules.IsValidId(id)) return "Goal id: up to 32 of a-z, 0-9, '-' and '_'.";
            if (d == null) return "Nothing sent.";
            if (string.IsNullOrWhiteSpace(d.Name)) return "Give the goal a name.";
            foreach (var b in d.Bonuses ?? new())
                if (BonusRewards.TryParse(b.Reward, out var r)) b.Reward = r.ToString();
            return GoalWrite("goal-save", id, s =>
            {
                var g = s.Goals.FirstOrDefault(x => x.Id == id);
                var isNew = g == null;
                // checked under the same lock as the write, so two staff creating one id cannot overwrite each other
                var intent = CommunityGoalRules.SaveIntentProblem(d.Create, !isNew, id);
                if (intent != null) return intent;
                var candidate = new CommunityGoal
                {
                    Id = id,
                    Name = BonusRules.Ascii(d.Name, 60),
                    Kind = d.Kind,
                    Wcids = d.Wcids ?? new(),
                    Quest = string.IsNullOrWhiteSpace(d.Quest) ? null : ACE.Server.Managers.QuestManager.GetQuestName(d.Quest.Trim()),   // as @goal create: no '@' suffix
                    Target = d.Target,
                    MaxPerAccount = Math.Max(0, d.MaxPerAccount),
                    DurationHours = d.DurationHours,
                    CooldownHours = Math.Max(0, d.CooldownHours),
                    WindowHours = Math.Max(0, d.WindowHours),
                    Settings = d.Settings ?? new(),
                    Bonuses = d.Bonuses ?? new(),
                    NpcWcids = d.NpcWcids ?? new(),
                    Description = BonusRules.Ascii(d.Description, 300),
                    RewardCurrency = string.IsNullOrWhiteSpace(d.RewardCurrency) ? null : d.RewardCurrency,
                    RewardAmount = Math.Max(0, d.RewardAmount),
                };
                var problem = CommunityGoalManager.Validate(candidate);
                if (problem != null) return problem;
                if (isNew)
                {
                    s.Goals.Add(candidate);
                    return null;
                }
                if (g.State == GoalState.Active && JsonConvert.SerializeObject(g.Settings) != JsonConvert.SerializeObject(candidate.Settings))
                    return "End the goal's active bonus before changing its settings.";
                // what a round counts can only grow mid-round: dropping an item or switching the kind / quest flag would let the
                // new thing finish progress (and pay contributors) earned with the old one
                if (g.State == GoalState.Collecting && g.Progress > 0 && !CommunityGoalRules.CountsStillCover(g, candidate))
                    return "This round already has progress: stop the goal (or let the round end) before removing items or changing the kind or quest flag. Adding items is fine.";
                // definition only; the round (state, progress, contributors, timers) is kept
                g.Name = candidate.Name; g.Kind = candidate.Kind; g.Wcids = candidate.Wcids; g.Quest = candidate.Quest;
                g.Target = candidate.Target; g.MaxPerAccount = candidate.MaxPerAccount; g.DurationHours = candidate.DurationHours;
                g.CooldownHours = candidate.CooldownHours; g.WindowHours = candidate.WindowHours; g.Settings = candidate.Settings;
                g.Bonuses = candidate.Bonuses; g.NpcWcids = candidate.NpcWcids; g.Description = candidate.Description;
                g.RewardCurrency = candidate.RewardCurrency; g.RewardAmount = candidate.RewardAmount;
                return null;
            });
        });

        [HttpDelete("goals/{id}")]
        public IActionResult DeleteGoal(string id) => Write(() => GoalWrite("goal-delete", id, s =>
        {
            var g = s.Goals.FirstOrDefault(x => x.Id == id);
            if (g == null) return $"No goal {id}.";
            if (g.State != GoalState.Off) return $"{id} is {g.State}; stop it first.";
            s.Goals.Remove(g);
            return null;
        }));

        [HttpPost("goals/{id}/start")]
        public IActionResult StartGoal(string id) => Write(() => Logged("goal-start", id, CommunityGoalManager.Start(id)));

        [HttpPost("goals/{id}/stop")]
        public IActionResult StopGoal(string id) => Write(() => Logged("goal-stop", id, CommunityGoalManager.Stop(id)));

        [HttpPost("goals/{id}/endnow")]
        public IActionResult EndGoalNow(string id) => Write(() => Logged("goal-end", id, CommunityGoalManager.EndNow(id)));

        public class ProgressDto
        {
            public long Progress { get; set; }
        }

        [HttpPost("goals/{id}/progress")]
        public IActionResult SetGoalProgress(string id, [FromBody] ProgressDto d) => Write(() => Logged("goal-progress", $"{id} = {d?.Progress}", CommunityGoalManager.SetProgress(id, d?.Progress ?? 0)));

        private string Logged(string action, string detail, string error)
        {
            if (error == null)
                BonusDb.LogChange(Actor, action, detail, null, null);
            return error;
        }
    }
}
