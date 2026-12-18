using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using ACE.Database;
using ACE.Database.Models.World;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Managers;
using ACE.Server.Web.Controllers;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// Public data for the Recipes page (#/recipes): how to make an item, and what an item is used for.
    ///
    /// Everything is read live from the world database, nothing is typed into the page:
    ///   * crafting: the recipe and cook_book tables (tool + target -> result, with skill and difficulty);
    ///   * turn-ins: NPC and item emotes. A Give or Refuse emote (hand an item to an NPC), or a Use emote that takes
    ///     items, is followed through its quest/test/goto branches and every item it hands out is a result.
    ///   * enlightenment: the item each band of config_enlightenment_tier asks for (EnlightenmentTierManager).
    ///
    /// Turn-ins are listed only for NPCs and objects that are actually placed in the world (directly or by a placed
    /// generator), so unreleased or test content that exists only as a weenie stays off the page. Internal quest flag
    /// names are never sent; a recipe that depends on quest state is only marked as conditional, and a reward whose
    /// script stamps a quest with a timer or a solve limit carries it (quest table min_delta / max_solves).
    ///
    /// Admins (Developer+) can hide items players can't get yet (ServerConfig recipe_guide_hidden_wcids, ticked on the
    /// page). For everyone else a hidden item is never shown: recipes that need it, or make only it, are left out, and a
    /// turn-in that also hands out other things is listed without it.
    /// </summary>
    [ApiController]
    [Route("api/recipe-guide")]
    public class RecipeGuideController : BaseController
    {
        // Content changes only with a content push; building the index reads a few hundred thousand rows, so it is cached.
        private static readonly TimeSpan IndexLifetime = TimeSpan.FromMinutes(30);
        private static readonly object indexLock = new();
        private static RecipeIndex index;
        private static DateTime indexBuiltUtc, retryAfterUtc;
        private static Task<RecipeIndex> building;

        /// <summary>Past this age (a failed rebuild keeps the old index) the page gets a 503 rather than old recipes.</summary>
        private static readonly TimeSpan IndexMaxAge = TimeSpan.FromHours(2);
        private const int MaxQueryLength = 60;
        private const int MaxQueryWords = 6;
        private const int MaxHiddenItems = 500;

        private const int DefaultLimit = 40;
        private const int MaxLimit = 500;
        private const int MaxItemsPerSide = 24;
        private const int MaxSpotsPerNpc = 3;

        /// <summary>Changing the hide list needs this access level (as Zone Control and Bonuses).</summary>
        public const AccessLevel MinEditLevel = AccessLevel.Developer;

        /// <summary>A "talk to" reward that hands out more than this many different items is a loot table, not a recipe.</summary>
        private const int MaxTalkOutputs = 3;

        /// <summary>
        /// Quick picks on the page, by item name. Names, not ids: each resolves live to the items of that name that
        /// appear in at least one recipe, and a name with no recipe simply drops out. Enlightenment picks come from the
        /// enlightenment tier table instead.
        /// </summary>
        private static readonly (string Group, string[] Names)[] QuickPicks =
        {
            ("Coins & currency", new[]
            {
                "Enlightened Coin", "Weakly Enlightened Coin", "Ascension Coin", "Ancient Yalaini Trinket", "Prestige Coin",
                "Ancient Empyrean Trinket", "Ancient Falatacot Trinket", "Pouch of Enlightened Coins",
                "Trade Note (250,000)", "Trade Note Bundle", "Trade Note Crate",
            }),
            ("Aetheria", new[]
            {
                "Coalesced Aetheria", "Aetheria Desiccant", "Lugian Aetheria Hammer",
                "Blue Aetheria Powder", "Yellow Aetheria Powder", "Red Aetheria Powder",
                "Blue Aetheria Chunk", "Yellow Aetheria Chunk", "Red Aetheria Chunk",
            }),
        };

        // ---------------------------------------------------------------- endpoints

        /// <summary>Quick picks and the enlightenment item ladder.</summary>
        [HttpGet("goals")]
        [AllowAnonymous]
        public async Task<IActionResult> Goals()
        {
            var idx = await GetIndex();
            if (idx == null)
                return StatusCode(503, new { error = "Recipe data is not available right now." });
            var hidden = HiddenForCaller();

            var enlightenment = new List<object>();
            var enlPicks = new List<object>();
            var enlSeen = new HashSet<uint>();
            foreach (var tier in EnlightenmentTierManager.GetTiers())
            {
                if (!tier.ItemWcid.HasValue)
                    continue;
                var wcid = (uint)tier.ItemWcid.Value;
                if (hidden.Contains(wcid))
                    continue;
                enlightenment.Add(new
                {
                    minLevel = tier.MinTargetEnl,
                    maxLevel = tier.MaxTargetEnl,
                    // Items needed to reach level T = max(0, T - countMinus).
                    countMinus = tier.ItemCountTargetMinus ?? 0,
                    label = tier.ItemLabel,
                    needsFlag = tier.QuestStamps.Count > 0,
                    item = idx.Item(wcid),
                });
                if (enlSeen.Add(wcid))
                    enlPicks.Add(new { name = idx.Name(wcid) ?? tier.ItemLabel, wcids = new[] { wcid }, icon = idx.Icon(wcid) });
            }

            var groups = new List<object> { new { name = "Enlightenment", picks = enlPicks } };
            foreach (var (group, names) in QuickPicks)
            {
                var picks = new List<object>();
                foreach (var name in names)
                {
                    var wcids = idx.WcidsByName(name).Where(w => !hidden.Contains(w) && idx.InAnyRecipe(w) && MadeCount(idx, w, hidden) + UsedCount(idx, w, hidden) > 0).ToArray();
                    if (wcids.Length > 0)
                        picks.Add(new { name, wcids, icon = idx.Icon(wcids[0]) });
                }
                if (picks.Count > 0)
                    groups.Add(new { name = group, picks });
            }

            return Ok(new { groups, enlightenment });
        }

        /// <summary>Items whose name matches, among items that are made by or used in any recipe.</summary>
        [HttpGet("search")]
        [AllowAnonymous]
        public async Task<IActionResult> Search([FromQuery] string q)
        {
            var idx = await GetIndex();
            if (idx == null)
                return StatusCode(503, new { error = "Recipe data is not available right now." });

            q = (q ?? "").Trim();
            if (q.Length < 2)
                return Ok(new { results = Array.Empty<object>() });
            if (q.Length > MaxQueryLength)
                q = q.Substring(0, MaxQueryLength);

            var hidden = HiddenForCaller();
            var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(MaxQueryWords).ToArray();
            var results = idx.RecipeItems
                .Where(w => !hidden.Contains(w))
                .Select(w => (w, name: idx.Name(w)))
                .Where(x => x.name != null && words.All(word => x.name.Contains(word, StringComparison.OrdinalIgnoreCase)))
                .Select(x => (x.w, x.name, made: MadeCount(idx, x.w, hidden), used: UsedCount(idx, x.w, hidden)))
                // An item only hidden recipes mention is not in any recipe for this caller.
                .Where(x => x.made + x.used > 0)
                .OrderBy(x => x.name.Equals(q, StringComparison.OrdinalIgnoreCase) ? 0 : x.name.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
                .ThenByDescending(x => x.made + x.used)
                .ThenBy(x => x.name)
                .Take(60)
                .Select(x => new { wcid = x.w, name = x.name, icon = idx.Icon(x.w), made = x.made, used = x.used })
                .ToList();

            return Ok(new { results });
        }

        /// <summary>How to make one item, and what it is used for.</summary>
        [HttpGet("item/{wcid}")]
        [AllowAnonymous]
        public async Task<IActionResult> Item(uint wcid, [FromQuery] int? limit = null)
        {
            var idx = await GetIndex();
            if (idx == null)
                return StatusCode(503, new { error = "Recipe data is not available right now." });
            var hidden = HiddenForCaller();
            if (idx.Name(wcid) == null || hidden.Contains(wcid))
                return NotFound(new { error = "No such item." });

            var take = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);

            var madeCraft = (idx.CraftByResult.GetValueOrDefault(wcid) ?? new List<CraftRecipe>()).Where(r => Visible(r, hidden)).ToList();
            var usedCraft = (idx.CraftByIngredient.GetValueOrDefault(wcid) ?? new List<CraftRecipe>()).Where(r => Visible(r, hidden)).ToList();
            var madeTurn = (idx.TurnInByResult.GetValueOrDefault(wcid) ?? new List<TurnIn>()).Where(t => Visible(t, hidden)).ToList();
            var usedTurn = (idx.TurnInByIngredient.GetValueOrDefault(wcid) ?? new List<TurnIn>()).Where(t => Visible(t, hidden)).ToList();

            return Ok(new
            {
                item = idx.Item(wcid),
                made = new
                {
                    craft = madeCraft.OrderBy(r => r.Sources.Count * Math.Max(1, r.Targets.Count)).Take(take).Select(r => CraftDto(idx, r, hidden, wcid)).ToList(),
                    craftTotal = madeCraft.Count,
                    turnIns = OrderTurnIns(madeTurn).Take(take).Select(t => TurnInDto(idx, t, hidden)).ToList(),
                    turnInTotal = madeTurn.Count,
                },
                used = new
                {
                    craft = usedCraft.OrderBy(r => r.SuccessWcid == 0 ? 1 : 0).ThenBy(r => r.Sources.Count * Math.Max(1, r.Targets.Count)).Take(take).Select(r => CraftDto(idx, r, hidden, wcid)).ToList(),
                    craftTotal = usedCraft.Count,
                    turnIns = OrderTurnIns(usedTurn).Take(take).Select(t => TurnInDto(idx, t, hidden)).ToList(),
                    turnInTotal = usedTurn.Count,
                },
            });
        }

        private static IEnumerable<TurnIn> OrderTurnIns(IEnumerable<TurnIn> list) =>
            list.OrderBy(t => t.Kind == "talk" ? 1 : 0).ThenBy(t => t.Conditional ? 1 : 0).ThenBy(t => t.NpcName);

        /// <summary>The hide editor: whether the caller may use it, and what is hidden now.</summary>
        [HttpGet("admin")]
        [AllowAnonymous]
        public async Task<IActionResult> Admin()
        {
            if (!CanEditNow())
                return Ok(new { canEdit = false, hidden = Array.Empty<object>() });
            return Ok(new { canEdit = true, hidden = HiddenList(await GetIndex()) });
        }

        public sealed class HideRequest
        {
            public uint Wcid { get; set; }
            public bool Hidden { get; set; }
        }

        /// <summary>Hide one item from players, or show it again. Developer+ only.</summary>
        [HttpPost("hidden")]
        public async Task<IActionResult> SetHidden([FromBody] HideRequest req)
        {
            if (!CanEditNow())
                return StatusCode(403, new { message = "Hiding recipe items needs Developer access or higher." });
            if (req == null || req.Wcid == 0)
                return BadRequest(new { message = "No item given." });

            // Only a named item can be hidden (unhiding any id is always allowed, so a stray entry can be removed).
            if (req.Hidden)
            {
                var known = await GetIndex();
                if (known == null)
                    return StatusCode(503, new { message = "Recipe data is not available right now." });
                if (known.Name(req.Wcid) == null)
                    return BadRequest(new { message = "No such item." });
            }

            const string key = nameof(ServerConfig.recipe_guide_hidden_wcids);
            var changed = false;
            var full = false;
            // Not while a settings reload runs: it could put the old list back over this change.
            var free = ServerConfig.TryChange(() =>
            {
                lock (hiddenLock)
                {
                    var set = ParseHidden(ServerConfig.recipe_guide_hidden_wcids.Value);
                    full = req.Hidden && set.Count >= MaxHiddenItems && !set.Contains(req.Wcid);
                    changed = !full && (req.Hidden ? set.Add(req.Wcid) : set.Remove(req.Wcid));
                    if (changed)
                        ServerConfig.SetValue(key, string.Join(",", set.OrderBy(w => w)));
                }
            });
            if (!free)
                return StatusCode(503, new { message = "The server is saving its settings. Try again in a moment." });
            if (full)
                return BadRequest(new { message = $"At most {MaxHiddenItems} items can be hidden." });
            // Outside the lock: a slow database must not hold up players reading the page.
            var saved = ServerConfig.SaveNow(key);
            var index = await GetIndex();
            if (changed)
            {
                var who = User?.Identity?.Name ?? $"account {CurrentAccountId}";
                log4net.LogManager.GetLogger(typeof(RecipeGuideController)).Info($"[RecipeGuide] {who} {(req.Hidden ? "hid" : "unhid")} {req.Wcid} ({index?.Name(req.Wcid) ?? "?"}) on the Recipes page{(saved ? "" : " (not saved to the database yet)")}");
            }
            return Ok(new { canEdit = true, hidden = HiddenList(index), saved });
        }

        // ---------------------------------------------------------------- hide list

        private static readonly object hiddenLock = new();
        private static string hiddenRaw;
        private static HashSet<uint> hiddenParsed = new();
        private static readonly HashSet<uint> NothingHidden = new();

        internal static HashSet<uint> ParseHidden(string raw) =>
            (raw ?? "").Split(new[] { ',', ' ', ';', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => uint.TryParse(s, out var w) ? w : 0).Where(w => w != 0).ToHashSet();

        /// <summary>The live hide list (re-read whenever the setting changes, @modifystring included).</summary>
        private static HashSet<uint> CurrentHidden()
        {
            var raw = ServerConfig.recipe_guide_hidden_wcids.Value;
            lock (hiddenLock)
            {
                if (raw != hiddenRaw)
                {
                    hiddenParsed = ParseHidden(raw);
                    hiddenRaw = raw;
                }
                return hiddenParsed;
            }
        }

        /// <summary>Editors see everything (hidden items are marked on the page); everyone else gets the list applied.</summary>
        private HashSet<uint> HiddenForCaller() => CanEditNow() ? NothingHidden : CurrentHidden();

        private bool CanEditNow()
        {
            var id = CurrentAccountId;
            if (id == null || CurrentAccessLevel < MinEditLevel)
                return false;
            var account = DatabaseManager.Authentication.GetAccountById(id.Value);
            return account != null && (AccessLevel)account.AccessLevel >= MinEditLevel;
        }

        private static List<object> HiddenList(RecipeIndex idx)
        {
            return CurrentHidden().OrderBy(w => w)
                .Select(w => idx?.Item(w) ?? new { wcid = w, name = $"Item {w}", icon = (string)null }).ToList();
        }

        /// <summary>A recipe stays when its result is visible and every slot still has a visible item.</summary>
        private static bool Visible(CraftRecipe r, HashSet<uint> hidden) =>
            hidden.Count == 0 || (!hidden.Contains(r.SuccessWcid) && Fillable(r.Sources, hidden) && Fillable(r.Targets, hidden));

        private static bool Fillable(List<uint> slot, HashSet<uint> hidden) => slot.Count == 0 || slot.Any(w => !hidden.Contains(w));

        /// <summary>
        /// A turn-in stays when nothing it asks for is hidden, it still hands out a visible item and someone visible
        /// runs it.
        /// </summary>
        private static bool Visible(TurnIn t, HashSet<uint> hidden) =>
            t.NpcWcids.Count > 0 && (hidden.Count == 0 || (t.Inputs.All(i => !hidden.Contains(i.Wcid)) && t.Outputs.Any(o => !hidden.Contains(o.Wcid))
                && t.NpcWcids.Any(w => !hidden.Contains(w))));

        /// <summary>A wait scaled by the live rate; a NaN rate leaves it as is, a huge one stops at the largest wait.</summary>
        private static uint Scaled(uint seconds, double rate)
        {
            var scaled = seconds * rate;
            return double.IsNaN(scaled) ? seconds : (uint)Math.Clamp(scaled, 0, uint.MaxValue);
        }

        private static int MadeCount(RecipeIndex idx, uint wcid, HashSet<uint> hidden) =>
            CountVisible(idx.CraftByResult, wcid, r => Visible(r, hidden)) + CountVisible(idx.TurnInByResult, wcid, t => Visible(t, hidden));

        private static int UsedCount(RecipeIndex idx, uint wcid, HashSet<uint> hidden) =>
            CountVisible(idx.CraftByIngredient, wcid, r => Visible(r, hidden)) + CountVisible(idx.TurnInByIngredient, wcid, t => Visible(t, hidden));

        private static int CountVisible<T>(Dictionary<uint, List<T>> map, uint wcid, Func<T, bool> visible) =>
            map.TryGetValue(wcid, out var list) ? list.Count(visible) : 0;

        // ---------------------------------------------------------------- DTOs

        private static object CraftDto(RecipeIndex idx, CraftRecipe r, HashSet<uint> hidden, uint viewed)
        {
            // The item being viewed goes first, so a capped list never leaves it out.
            var sources = r.Sources.Where(w => !hidden.Contains(w)).OrderBy(w => w == viewed ? 0 : 1).ToList();
            var targets = r.Targets.Where(w => !hidden.Contains(w)).OrderBy(w => w == viewed ? 0 : 1).ToList();
            var skill = r.Skill != 0 && Enum.IsDefined(typeof(Skill), (int)r.Skill) ? ((Skill)r.Skill).ToSentence() : null;
            return new
            {
                id = r.Key,
                skill,
                difficulty = skill != null ? r.Difficulty : (uint?)null,
                tool = new
                {
                    items = sources.Take(MaxItemsPerSide).Select(idx.Item).ToList(),
                    total = sources.Count,
                    // The tool stays in the pack when the recipe does not destroy it.
                    kept = r.DestroySourceChance <= 0,
                    amount = r.DestroySourceAmount > 1 ? r.DestroySourceAmount : 1,
                },
                target = new
                {
                    items = targets.Take(MaxItemsPerSide).Select(idx.Item).ToList(),
                    total = targets.Count,
                    kept = r.DestroyTargetChance <= 0,
                    amount = r.DestroyTargetAmount > 1 ? r.DestroyTargetAmount : 1,
                },
                // No result item: the recipe changes the target itself (tinkering, dyes, ...).
                result = r.SuccessWcid != 0 ? idx.Item(r.SuccessWcid) : null,
                resultAmount = Math.Max(1u, r.SuccessAmount),
                fail = r.FailWcid != 0 && !hidden.Contains(r.FailWcid) ? idx.Item(r.FailWcid) : null,
                failAmount = Math.Max(1u, r.FailAmount),
                // Below 100% only when the recipe has a skill check.
                canFail = skill != null,
            };
        }

        private static object TurnInDto(RecipeIndex idx, TurnIn t, HashSet<uint> hidden)
        {
            var npcs = t.NpcWcids.Where(w => !hidden.Contains(w)).ToList();
            return new
            {
                kind = t.Kind,
                npc = new
                {
                    name = t.NpcName,
                    wcid = npcs[0],
                    icon = idx.Icon(npcs[0]),
                    spots = npcs.SelectMany(w => idx.Spots.GetValueOrDefault(w) ?? new List<Spot>())
                        .GroupBy(s => (s.Coords, s.Place)).Select(g => g.First()).Take(MaxSpotsPerNpc)
                        .Select(s => new { coords = s.Coords, indoors = s.Indoors, place = s.Place }).ToList(),
                },
                inputs = t.Inputs.Select(i => new { item = idx.Item(i.Wcid), amount = i.Amount, kept = i.Kept }).ToList(),
                outputs = t.Outputs.Where(o => !hidden.Contains(o.Wcid)).Select(o => new { item = idx.Item(o.Wcid), amount = PaidNow(o), chance = o.Chance }).ToList(),
                conditional = t.Conditional,
                timer = TimerDto(t.Timers),
            };
        }

        /// <summary>
        /// The amount as the Give emotes pay it now: each is scaled on its own (coin_reward_mult), and a Give that
        /// scales to nothing still hands out one.
        /// </summary>
        private static int PaidNow(TurnInOutput o) =>
            o.Parts.Sum(part => Math.Max(1, ACE.Server.WorldObjects.Managers.EmoteManager.RewardGiveAmount(o.Wcid, part, null, null, false)));

        /// <summary>
        /// How often the reward can be had: seconds between solves (0 = no wait), solves allowed (null = no limit), who
        /// shares the timer (character, account, ip, everyone, fellowship) and, for ip, how many per address. Of the
        /// stamped quests the one with the longest wait now is shown; waits are scaled by the live quest_mindelta_rate,
        /// as QuestManager does.
        /// </summary>
        private static object TimerDto(List<RewardTimer> timers)
        {
            var rate = ServerConfig.quest_mindelta_rate.Value;
            // A once-only (solve) limit holds whichever quest has the longest wait.
            var tightest = timers.Where(t => t.MaxSolves != null).Select(t => t.MaxSolves).Min();
            return timers
                .Select(t => (timer: t, seconds: t.Scalable ? Scaled(t.Seconds, rate) : t.Seconds))
                .Where(x => x.seconds > 0 || x.timer.MaxSolves != null)
                .OrderByDescending(x => x.seconds).ThenBy(x => x.timer.MaxSolves ?? int.MaxValue)
                .Select(x =>
                {
                    // An address limit only counts stamps inside the wait, so without a wait it never applies.
                    var byIp = x.timer.PerIp != null && x.seconds > 0;
                    var scope = x.timer.Scope == "ip" && !byIp ? "character" : x.timer.Scope;
                    return new { x.seconds, maxSolves = x.timer.MaxSolves ?? tightest, scope, perIp = byIp ? x.timer.PerIp : null };
                })
                .FirstOrDefault();
        }

        // ---------------------------------------------------------------- index

        /// <summary>
        /// The cached index. Requests made before the first one exists wait for the same build, without holding the
        /// lock or a thread; an old index keeps being served while its replacement is built, and after a failed build
        /// nothing tries again for a minute. Null until a build works.
        /// </summary>
        private static Task<RecipeIndex> GetIndex()
        {
            lock (indexLock)
            {
                var now = DateTime.UtcNow;
                if (building == null && now >= retryAfterUtc && (index == null || now - indexBuiltUtc >= IndexLifetime))
                {
                    building = Task.Run(() =>
                    {
                        var built = TryBuild();
                        lock (indexLock)
                        {
                            Store(built);
                            building = null;
                            return index != null && DateTime.UtcNow - indexBuiltUtc > IndexMaxAge ? null : index;
                        }
                    });
                }
                // A failed rebuild keeps the old index only so long; past IndexMaxAge nothing is served.
                if (index != null && now - indexBuiltUtc > IndexMaxAge)
                    return building ?? Task.FromResult<RecipeIndex>(null);
                return index != null || building == null ? Task.FromResult(index) : building;
            }
        }

        private static RecipeIndex TryBuild()
        {
            try
            {
                return RecipeIndex.Build();
            }
            catch (Exception ex)
            {
                log4net.LogManager.GetLogger(typeof(RecipeGuideController)).Error("[RecipeGuide] building the recipe index failed", ex);
                return null;
            }
        }

        private static void Store(RecipeIndex built)
        {
            if (built == null)
            {
                retryAfterUtc = DateTime.UtcNow.AddMinutes(1);
                return;
            }
            index = built;
            indexBuiltUtc = DateTime.UtcNow;
        }

        internal sealed class CraftRecipe
        {
            /// <summary>Unique per entry; one database recipe can make several (see LoadCrafting).</summary>
            public int Key;
            public uint Skill, Difficulty, SuccessWcid, SuccessAmount, FailWcid, FailAmount, DestroySourceAmount, DestroyTargetAmount;
            public double DestroySourceChance, DestroyTargetChance;
            public List<uint> Sources = new(), Targets = new();
        }

        internal sealed class TurnInInput { public uint Wcid; public int Amount; public bool Kept; }
        internal sealed class TurnInOutput { public uint Wcid; public int[] Parts; public bool Chance; public int Amount => Parts.Sum(); }

        internal sealed class TurnIn
        {
            /// <summary>give (hand it to the NPC), show (NPC looks, takes what it needs), use (use the NPC/object with items in your pack), open (use the item), talk (quest reward).</summary>
            public string Kind;
            public string NpcName;
            public List<uint> NpcWcids = new();
            public List<TurnInInput> Inputs = new();
            public List<TurnInOutput> Outputs = new();
            public bool Conditional;
            /// <summary>Every limit the stamped quests put on the reward; TimerDto picks the one to show.</summary>
            public List<RewardTimer> Timers = new();
        }

        internal sealed class RewardTimer
        {
            /// <summary>The quest's own wait; TimerDto applies quest_mindelta_rate when Scalable.</summary>
            public uint Seconds;
            public bool Scalable;
            public int? MaxSolves;
            public string Scope;
            /// <summary>For the ip scope: how many per address in the wait.</summary>
            public int? PerIp;
        }

        internal sealed class Spot { public string Coords; public bool Indoors; public string Place; }

        internal sealed class RecipeIndex
        {
            private Dictionary<uint, string> names = new();
            private Dictionary<string, List<uint>> byName = new(StringComparer.OrdinalIgnoreCase);
            private Dictionary<uint, string> icons = new();

            public Dictionary<uint, List<CraftRecipe>> CraftByResult = new(), CraftByIngredient = new();
            public Dictionary<uint, List<TurnIn>> TurnInByResult = new(), TurnInByIngredient = new();
            public Dictionary<uint, List<Spot>> Spots = new();
            public HashSet<uint> RecipeItems = new();

            public string Name(uint wcid) => names.GetValueOrDefault(wcid);
            public string Icon(uint wcid) => icons.GetValueOrDefault(wcid);
            public IEnumerable<uint> WcidsByName(string name) => byName.GetValueOrDefault(name) ?? new List<uint>();
            public bool InAnyRecipe(uint wcid) => RecipeItems.Contains(wcid);
            public object Item(uint wcid) => new { wcid, name = Name(wcid) ?? $"Item {wcid}", icon = Icon(wcid) };

            public static RecipeIndex Build()
            {
                var idx = new RecipeIndex();
                using var context = new WorldDbContext();
                context.Database.SetCommandTimeout(120);

                idx.LoadNamesAndIcons(context);
                var weenieTypes = context.Weenie.AsNoTracking().Select(w => new { w.ClassId, w.Type }).ToDictionary(w => w.ClassId, w => w.Type);
                var (placed, spotsFor) = idx.LoadPlacements(context, weenieTypes);
                idx.LoadCrafting(context);
                // Quest timers by name: what a turn-in stamps decides how often it pays out.
                var quests = context.Quest.AsNoTracking().Select(q => new { q.Name, q.MinDelta, q.MaxSolves }).ToList()
                    .Where(q => q.Name != null).GroupBy(q => q.Name, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => (g.First().Name, g.First().MinDelta, g.First().MaxSolves), StringComparer.OrdinalIgnoreCase);
                idx.LoadTurnIns(context, weenieTypes, placed, spotsFor, quests);

                // Only items with a name can be shown or searched.
                idx.RecipeItems.RemoveWhere(w => idx.Name(w) == null);
                return idx;
            }

            private void LoadNamesAndIcons(WorldDbContext context)
            {
                var nameType = (ushort)PropertyString.Name;
                foreach (var row in context.WeeniePropertiesString.AsNoTracking().Where(p => p.Type == nameType).Select(p => new { p.ObjectId, p.Value }))
                {
                    if (string.IsNullOrWhiteSpace(row.Value))
                        continue;
                    names[row.ObjectId] = row.Value;
                    if (!byName.TryGetValue(row.Value, out var list))
                        byName[row.Value] = list = new List<uint>();
                    list.Add(row.ObjectId);
                }

                var iconTypes = new[] { (ushort)PropertyDataId.Icon, (ushort)PropertyDataId.IconUnderlay, (ushort)PropertyDataId.IconOverlay, (ushort)PropertyDataId.IconOverlaySecondary };
                var dids = context.WeeniePropertiesDID.AsNoTracking().Where(p => iconTypes.Contains(p.Type)).Select(p => new { p.ObjectId, p.Type, p.Value }).ToList()
                    .GroupBy(p => p.ObjectId).ToDictionary(g => g.Key, g => g.ToDictionary(p => p.Type, p => p.Value));
                var uiType = (ushort)PropertyInt.UiEffects;
                var uiEffects = context.WeeniePropertiesInt.AsNoTracking().Where(p => p.Type == uiType && p.Value != 0).Select(p => new { p.ObjectId, p.Value })
                    .ToList().GroupBy(p => p.ObjectId).ToDictionary(g => g.Key, g => g.First().Value);

                // Same composition as the pet guide: the portal's icon endpoint layers underlay, overlay and effects like the client.
                foreach (var (wcid, props) in dids)
                {
                    if (!props.TryGetValue((ushort)PropertyDataId.Icon, out var icon) || icon == 0)
                        continue;
                    var query = new List<string>();
                    if (props.TryGetValue((ushort)PropertyDataId.IconUnderlay, out var under) && under != 0) query.Add($"underlay={under}");
                    if (props.TryGetValue((ushort)PropertyDataId.IconOverlay, out var over) && over != 0) query.Add($"overlay={over}");
                    if (props.TryGetValue((ushort)PropertyDataId.IconOverlaySecondary, out var over2) && over2 != 0) query.Add($"overlaySecondary={over2}");
                    if (uiEffects.TryGetValue(wcid, out var ui)) query.Add($"uiEffects={ui}");
                    icons[wcid] = $"/api/icon/{icon}" + (query.Count > 0 ? "?" + string.Join("&", query) : "");
                }
            }

            /// <summary>
            /// Where each world object stands: placed directly in a landblock, or made by a generator that is placed.
            /// Returns every wcid that exists in the world.
            /// </summary>
            private (HashSet<uint> Placed, Func<uint, List<Spot>> SpotsFor) LoadPlacements(WorldDbContext context, Dictionary<uint, int> weenieTypes)
            {
                var instances = context.LandblockInstance.AsNoTracking().ToList();
                var byWcid = instances.GroupBy(i => i.WeenieClassId).ToDictionary(g => g.Key, g => g.ToList());

                // Generator children inherit their generator's spots (one level, which covers NPC spawners).
                var generators = context.WeeniePropertiesGenerator.AsNoTracking().Select(g => new { g.ObjectId, g.WeenieClassId }).ToList();
                var parentsOf = generators.GroupBy(g => g.WeenieClassId).ToDictionary(g => g.Key, g => g.Select(x => x.ObjectId).Distinct().ToList());

                // A dungeon has no map coordinates: name it after the portals that lead into it.
                var portalType = (int)WeenieType.Portal;
                var destType = (ushort)PositionType.Destination;
                var portalWcids = weenieTypes.Where(w => w.Value == portalType).Select(w => w.Key).ToHashSet();
                var placeNames = context.WeeniePropertiesPosition.AsNoTracking().Where(p => p.PositionType == destType).Select(p => new { p.ObjectId, p.ObjCellId }).ToList()
                    .Where(p => portalWcids.Contains(p.ObjectId) && names.ContainsKey(p.ObjectId))
                    .GroupBy(p => p.ObjCellId >> 16)
                    .ToDictionary(g => g.Key, g => g.Select(p => names[p.ObjectId]).GroupBy(n => n).OrderByDescending(n => n.Count()).ThenBy(n => n.Key.Length).First().Key);

                var placed = new HashSet<uint>(byWcid.Keys);
                foreach (var (child, parents) in parentsOf)
                    if (parents.Any(byWcid.ContainsKey))
                        placed.Add(child);

                Func<uint, List<Spot>> spotsFor = wcid =>
                {
                    var list = byWcid.GetValueOrDefault(wcid);
                    if (list == null && parentsOf.TryGetValue(wcid, out var parents))
                        list = parents.SelectMany(p => byWcid.GetValueOrDefault(p) ?? new List<LandblockInstance>()).ToList();
                    return (list ?? new List<LandblockInstance>()).Take(MaxSpotsPerNpc * 4).Select(i => ToSpot(i, placeNames)).ToList();
                };
                return (placed, spotsFor);
            }

            private static Spot ToSpot(LandblockInstance spawn, Dictionary<uint, string> placeNames)
            {
                var indoors = (spawn.ObjCellId & 0xFFFF) >= 0x100;
                var cell = spawn.ObjCellId;
                if (indoors)
                {
                    // A town building's rooms share the landblock's map position; a dungeon has none.
                    if (!PetGuideController.IsBuildingLandblock(cell >> 16))
                        return new Spot { Coords = null, Indoors = true, Place = placeNames.GetValueOrDefault(cell >> 16) };
                    cell = (cell & 0xFFFF0000) | 0x0001;
                }
                var position = new Position(cell, spawn.OriginX, spawn.OriginY, spawn.OriginZ,
                    spawn.AnglesX, spawn.AnglesY, spawn.AnglesZ, spawn.AnglesW, false, spawn.VariationId);
                return new Spot { Coords = position.GetMapCoordStr(), Indoors = indoors };
            }

            private void LoadCrafting(WorldDbContext context)
            {
                var recipes = context.Recipe.AsNoTracking().ToDictionary(r => r.Id);
                var pairs = new Dictionary<uint, List<(uint Source, uint Target)>>();
                foreach (var cb in context.CookBook.AsNoTracking().Select(c => new { c.RecipeId, c.SourceWCID, c.TargetWCID }))
                {
                    // Drop pairs naming an item that no longer exists.
                    if (!recipes.ContainsKey(cb.RecipeId) || (cb.SourceWCID == 0 && cb.TargetWCID == 0)
                        || (cb.SourceWCID != 0 && !names.ContainsKey(cb.SourceWCID)) || (cb.TargetWCID != 0 && !names.ContainsKey(cb.TargetWCID)))
                        continue;
                    if (!pairs.TryGetValue(cb.RecipeId, out var list))
                        pairs[cb.RecipeId] = list = new List<(uint, uint)>();
                    list.Add((cb.SourceWCID, cb.TargetWCID));
                }

                var key = 0;
                foreach (var (recipeId, list) in pairs)
                {
                    var r = recipes[recipeId];
                    // A recipe's cook book need not pair every tool with every target: one entry per set of tools
                    // that work on exactly the same targets, so the page never offers a pair the game refuses.
                    var groups = list.GroupBy(p => p.Source)
                        .Select(g => (Source: g.Key, Targets: g.Select(p => p.Target).Where(t => t != 0).Distinct().OrderBy(t => t).ToList()))
                        .GroupBy(x => string.Join(",", x.Targets));
                    foreach (var group in groups)
                    {
                        var cr = new CraftRecipe
                        {
                            Key = ++key, Skill = r.Skill, Difficulty = r.Difficulty,
                            SuccessWcid = r.SuccessWCID, SuccessAmount = r.SuccessAmount, FailWcid = r.FailWCID, FailAmount = r.FailAmount,
                            DestroySourceChance = r.SuccessDestroySourceChance, DestroySourceAmount = r.SuccessDestroySourceAmount,
                            DestroyTargetChance = r.SuccessDestroyTargetChance, DestroyTargetAmount = r.SuccessDestroyTargetAmount,
                            Sources = group.Select(x => x.Source).Where(s => s != 0).ToList(),
                            Targets = group.First().Targets,
                        };
                        if (cr.SuccessWcid != 0 && names.ContainsKey(cr.SuccessWcid))
                            Add(CraftByResult, cr.SuccessWcid, cr);
                        foreach (var w in cr.Sources.Concat(cr.Targets).Distinct())
                            Add(CraftByIngredient, w, cr);
                    }
                }
            }

            private void LoadTurnIns(WorldDbContext context, Dictionary<uint, int> weenieTypes, HashSet<uint> placed,
                Func<uint, List<Spot>> spotsFor,
                Dictionary<string, (string Name, uint MinDelta, int MaxSolves)> quests)
            {
                var emotes = context.WeeniePropertiesEmote.AsNoTracking()
                    .Select(e => new EmoteRow { Id = e.Id, ObjectId = e.ObjectId, Category = e.Category, Probability = e.Probability, WeenieClassId = e.WeenieClassId, Quest = e.Quest })
                    .ToList().OrderBy(e => e.Id).ToList();
                var actions = context.WeeniePropertiesEmoteAction.AsNoTracking()
                    .Select(a => new ActionRow { EmoteId = a.EmoteId, Order = a.Order, Type = a.Type, Message = a.Message, WeenieClassId = a.WeenieClassId, StackSize = a.StackSize, Amount = a.Amount })
                    .ToList()
                    .GroupBy(a => a.EmoteId).ToDictionary(g => g.Key, g => g.OrderBy(a => a.Order).ToList());
                // Branch emote sets of each object, by category and name.
                var branches = emotes.Where(e => e.Quest != null).GroupBy(e => e.ObjectId)
                    .ToDictionary(g => g.Key, g => g.ToLookup(e => (e.Category, e.Quest.ToUpperInvariant())));

                var creatureType = (int)WeenieType.Creature;
                var notOpenable = new HashSet<int> { creatureType, (int)WeenieType.Chest, (int)WeenieType.Portal, (int)WeenieType.Door, (int)WeenieType.Vendor };

                // Quests some script takes back. A solve limit on one of these is a step flag that gets reset, not a
                // limit on the reward, so it is not shown unless the quest also has a wait. Only scripts a player can
                // reach count: objects in the world, and items some script, recipe or create list can hand out. A
                // script takes back either the player's stamp or, for the object running it, that object's own.
                // What a player can come across: everything placed, in an encounter or wielded as loot, then whatever
                // those hand out, drop, sell or spawn, and what can be made from them.
                // Sets that never run (no probability) hand nothing out.
                var leadsTo = emotes
                    .Where(e => e.Category != (uint)EmoteCategory.Use || e.Probability > 0)
                    .SelectMany(e => (actions.GetValueOrDefault(e.Id) ?? new List<ActionRow>())
                        .Where(a => a.Type == (uint)EmoteType.Give && a.WeenieClassId != null)
                        .Select(a => (From: e.ObjectId, To: a.WeenieClassId.Value)))
                    .Concat(context.WeeniePropertiesCreateList.AsNoTracking().Select(c => new { c.ObjectId, c.WeenieClassId }).ToList()
                        .Select(c => (From: c.ObjectId, To: c.WeenieClassId)))
                    .Concat(context.WeeniePropertiesGenerator.AsNoTracking().Select(g => new { g.ObjectId, g.WeenieClassId }).ToList()
                        .Select(g => (From: g.ObjectId, To: g.WeenieClassId)))
                    .ToLookup(x => x.From, x => x.To);
                var obtainable = new HashSet<uint>(placed);
                obtainable.UnionWith(context.Encounter.AsNoTracking().Select(e => e.WeenieClassId).Distinct().ToList());
                obtainable.UnionWith(context.TreasureWielded.AsNoTracking().Select(t => t.WeenieClassId).Distinct().ToList());
                var crafts = context.CookBook.AsNoTracking()
                    .Join(context.Recipe.AsNoTracking(), c => c.RecipeId, r => r.Id, (c, r) => new { c.SourceWCID, c.TargetWCID, r.SuccessWCID, r.FailWCID })
                    .ToList()
                    .Select(c => (Source: c.SourceWCID, Target: c.TargetWCID, Success: c.SuccessWCID, Fail: c.FailWCID))
                    .ToList();
                obtainable = Reachable(obtainable, leadsTo, crafts);
                // A set with no probability never runs.
                var resets = emotes.Where(e => (e.Category != (uint)EmoteCategory.Use || e.Probability > 0)
                        && (placed.Contains(e.ObjectId)
                            || (obtainable.Contains(e.ObjectId) && !notOpenable.Contains(weenieTypes.GetValueOrDefault(e.ObjectId)))))
                    .SelectMany(e => (actions.GetValueOrDefault(e.Id) ?? new List<ActionRow>()).Select(a => (e.ObjectId, Type: (EmoteType)a.Type, a.Message)))
                    .Where(a => !string.IsNullOrEmpty(a.Message))
                    .ToList();
                var erased = resets.Where(a => a.Type == EmoteType.EraseQuest || a.Type == EmoteType.DecrementQuest)
                    .Select(a => QuestManager.GetQuestName(a.Message)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var erasedSelf = resets.Where(a => a.Type == EmoteType.EraseMyQuest || a.Type == EmoteType.DecrementMyQuest)
                    .Select(a => (a.ObjectId, QuestManager.GetQuestName(a.Message).ToUpperInvariant())).ToHashSet();

                // How far Refuse sets reach for an object and item: GivenItem tries them before the Give sets.
                var refused = emotes.Where(e => e.Category == (uint)EmoteCategory.Refuse && e.WeenieClassId != null)
                    .GroupBy(e => (e.ObjectId, Wcid: e.WeenieClassId.Value))
                    .ToDictionary(g => g.Key, g => g.Max(e => e.Probability));

                // The sets the game starts from. Several answering the same action (using the object, or handing it one
                // particular item) are picked between at random.
                var starts = emotes
                    .Where(e => e.Category == (uint)EmoteCategory.Give || e.Category == (uint)EmoteCategory.Refuse || e.Category == (uint)EmoteCategory.Use)
                    .GroupBy(e => (e.ObjectId, e.Category, Given: e.Category == (uint)EmoteCategory.Use ? null : e.WeenieClassId));

                var turnIns = new Dictionary<string, TurnIn>();
                foreach (var startGroup in starts)
                {
                    var (objectId, category, givenWcid) = startGroup.Key;
                    var cat = (EmoteCategory)category;
                    if (!names.TryGetValue(objectId, out var npcName))
                        continue;
                    var objType = weenieTypes.GetValueOrDefault(objectId);
                    var inWorld = placed.Contains(objectId);

                    var refuseReach = cat == EmoteCategory.Give && givenWcid is uint item ? refused.GetValueOrDefault((objectId, item)) : 0f;
                    if (refuseReach >= 1f)
                        continue;

                    var outcomes = new ScriptWalker(branches.GetValueOrDefault(objectId), actions).Pick(startGroup.ToList());
                    var everyGift = outcomes.SelectMany(o => o.Gives).Select(g => g.Wcid).Distinct().Count();
                    if (everyGift == 0)
                        continue;

                    // One entry for each way through the script that hands something out, with only what that way takes
                    // and stamps.
                    foreach (var walk in outcomes.Where(o => o.Gives.Count > 0))
                    {
                        var t = new TurnIn { NpcName = npcName, Conditional = walk.Conditional };
                        t.NpcWcids.Add(objectId);

                        if (cat == EmoteCategory.Give || cat == EmoteCategory.Refuse)
                        {
                            if (!inWorld || givenWcid is not uint given || given == 0 || !names.ContainsKey(given))
                                continue;
                            if (cat == EmoteCategory.Give)
                            {
                                t.Kind = "give";
                                t.Inputs.Add(new TurnInInput { Wcid = given, Amount = 1 });
                            }
                            else
                            {
                                // Refuse: the NPC hands the item back unless it takes it.
                                t.Kind = "show";
                                if (!walk.Takes.Any(x => x.Wcid == given))
                                    t.Inputs.Add(new TurnInInput { Wcid = given, Amount = 1, Kept = true });
                            }
                            foreach (var take in walk.Takes)
                            {
                                var handed = cat == EmoteCategory.Give && take.Wcid == given;
                                if (handed)
                                    // The one handed over is gone already; the script takes these on top of it.
                                    t.Inputs[0].Amount = take.Amount < 0 ? -1 : take.Amount + 1;
                                else
                                    AddInput(t, take);
                            }
                        }
                        else if ((walk.Takes.Count > 0 || walk.Owns.Count > 0) && inWorld)
                        {
                            t.Kind = "use";
                            foreach (var take in walk.Takes)
                                AddInput(t, take);
                        }
                        else if (!inWorld && !notOpenable.Contains(objType) && obtainable.Contains(objectId))
                        {
                            // An item in the pack that gives things when used (boxes, packs, presents).
                            t.Kind = "open";
                            t.Inputs.Add(new TurnInInput { Wcid = objectId, Amount = 1 });
                            foreach (var take in walk.Takes)
                                AddInput(t, take);
                        }
                        else if (inWorld && everyGift <= MaxTalkOutputs)
                        {
                            t.Kind = "talk";
                            t.Conditional = true;
                        }
                        else
                            continue;

                        AddOwned(t, walk, givenWcid);
                        t.Timers = TimersFor(walk, t.Kind, objectId, quests, erased, erasedSelf);

                        foreach (var g in walk.Gives)
                        {
                            // Handing back what was given (a "not now" branch) is not a result; getting more back than
                            // the script used up is.
                            var inputs = t.Inputs.Where(i => i.Wcid == g.Wcid).ToList();
                            var returned = inputs.Count > 0 && (inputs.Any(i => !i.Kept && i.Amount < 0) || g.Amount <= inputs.Where(i => !i.Kept).Sum(i => i.Amount));
                            if (!returned && names.ContainsKey(g.Wcid))
                                // A Give set behind a Refuse set that can miss only runs some of the time.
                                t.Outputs.Add(new TurnInOutput { Wcid = g.Wcid, Parts = g.Parts, Chance = g.Chance || refuseReach > 0 });
                        }
                        if (t.Outputs.Count == 0)
                            continue;

                        // The same NPC placed under several ids (or several identical scripts) is one recipe.
                        var key = t.Kind + "|" + t.NpcName + "|" + string.Join(",", t.Inputs.Select(i => $"{i.Wcid}x{i.Amount}{(i.Kept ? "k" : "")}"))
                            + "|" + string.Join(",", t.Outputs.Select(o => $"{o.Wcid}x{string.Join("+", o.Parts)}{(o.Chance ? "c" : "")}"))
                            + "|" + t.Conditional
                            + "|" + string.Join(",", t.Timers.Select(x => $"{x.Seconds}/{x.Scalable}/{x.MaxSolves}/{x.Scope}/{x.PerIp}"));
                        if (turnIns.TryGetValue(key, out var same))
                        {
                            if (!same.NpcWcids.Contains(objectId))
                                same.NpcWcids.Add(objectId);
                            continue;
                        }
                        turnIns[key] = t;
                    }
                }

                foreach (var t in turnIns.Values)
                {
                    foreach (var w in t.NpcWcids)
                        if (!Spots.ContainsKey(w))
                            Spots[w] = spotsFor(w);
                    foreach (var o in t.Outputs.Select(o => o.Wcid).Distinct())
                        Add(TurnInByResult, o, t);
                    foreach (var i in t.Inputs.Select(i => i.Wcid).Distinct())
                        Add(TurnInByIngredient, i, t);
                }
            }

            /// <summary>
            /// The limits of the quests this way through the script stamps: a wait, or without one a solve limit. A
            /// stamp on the NPC itself (StampMyQuest and the like) is one timer for everyone; on an item in the pack it
            /// limits only that one item, so it is not a limit on the reward. A quest the script also checks across the
            /// account or IP address is shared by those characters.
            /// </summary>
            private static List<RewardTimer> TimersFor(Outcome walk, string kind, uint objectId, Dictionary<string, (string Name, uint MinDelta, int MaxSolves)> quests,
                HashSet<string> erased, HashSet<(uint ObjectId, string Quest)> erasedSelf)
            {
                var timers = new List<RewardTimer>();
                foreach (var (name, owner) in walk.Stamped.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Owner))
                {
                    if ((owner == StampOwner.Self && kind == "open") || !quests.TryGetValue(name, out var q))
                        continue;
                    // A solve limit that a script can reset is not a limit on the reward; only the wait is left.
                    var reset = owner == StampOwner.Self ? erasedSelf.Contains((objectId, name.ToUpperInvariant())) : erased.Contains(name);
                    int? maxSolves = q.MaxSolves > 0 && !reset ? q.MaxSolves : null;
                    if (q.MinDelta == 0 && maxSolves == null)
                        continue;
                    int? perIp = null;
                    var scope = owner == StampOwner.Self ? "everyone" : owner == StampOwner.Fellowship ? "fellowship" : "character";
                    if (owner == StampOwner.Player)
                    {
                        if (walk.IpChecked.TryGetValue(name, out var limit))
                        {
                            scope = "ip";
                            perIp = limit;
                        }
                        // A script can gate on both; the address limit is then shown beside the account one.
                        if (walk.AccountChecked.Contains(name))
                            scope = "account";
                    }
                    var scalable = QuestManager.CanScaleQuestMinDelta(new Quest { Name = q.Name });
                    timers.Add(new RewardTimer { Seconds = q.MinDelta, Scalable = scalable, MaxSolves = maxSolves, Scope = scope, PerIp = perIp });
                }
                return timers;
            }

            /// <summary>
            /// Everything that follows from the seeds: what an obtainable object leads to, and what a recipe makes
            /// once both of its ingredients are obtainable.
            /// </summary>
            internal static HashSet<uint> Reachable(IEnumerable<uint> seeds, ILookup<uint, uint> leadsTo,
                IReadOnlyCollection<(uint Source, uint Target, uint Success, uint Fail)> crafts)
            {
                var uses = crafts.SelectMany(c => new[] { (Item: c.Source, Craft: c), (Item: c.Target, Craft: c) })
                    .ToLookup(x => x.Item, x => x.Craft);
                var reached = new HashSet<uint>(seeds);
                var found = new Queue<uint>(reached);
                void Add(uint wcid)
                {
                    if (wcid != 0 && reached.Add(wcid))
                        found.Enqueue(wcid);
                }
                while (found.Count > 0)
                {
                    var next = found.Dequeue();
                    foreach (var to in leadsTo[next])
                        Add(to);
                    foreach (var craft in uses[next])
                        if ((craft.Source == 0 || reached.Contains(craft.Source)) && (craft.Target == 0 || reached.Contains(craft.Target)))
                        {
                            Add(craft.Success);
                            Add(craft.Fail);
                        }
                }
                return reached;
            }

            /// <summary>
            /// Items the script checks for beyond the ones it uses up: the player has to have them but keeps them.
            /// </summary>
            private static void AddOwned(TurnIn t, Outcome walk, uint? given)
            {
                foreach (var (wcid, amount) in walk.Owns)
                {
                    int used;
                    if (t.Kind == "give" && wcid == given)
                    {
                        // The one handed over has left the pack before the check.
                        var take = walk.Takes.FirstOrDefault(x => x.Wcid == wcid);
                        used = take.Amount;
                    }
                    else
                        used = t.Inputs.FirstOrDefault(i => i.Wcid == wcid && !i.Kept)?.Amount ?? 0;
                    var left = used < 0 ? 0 : amount - used;
                    if (left <= 0)
                        continue;
                    var kept = t.Inputs.FirstOrDefault(i => i.Wcid == wcid && i.Kept);
                    if (kept == null)
                        t.Inputs.Add(new TurnInInput { Wcid = wcid, Amount = left, Kept = true });
                    else
                        kept.Amount = Math.Max(kept.Amount, left);
                }
            }

            private static void AddInput(TurnIn t, (uint Wcid, int Amount) take)
            {
                var existing = t.Inputs.FirstOrDefault(i => i.Wcid == take.Wcid);
                if (existing == null)
                    t.Inputs.Add(new TurnInInput { Wcid = take.Wcid, Amount = take.Amount });
                else if (take.Amount < 0 || (existing.Amount >= 0 && take.Amount > existing.Amount))
                    existing.Amount = take.Amount;
            }

            private void Add<T>(Dictionary<uint, List<T>> map, uint key, T value)
            {
                if (!map.TryGetValue(key, out var list))
                    map[key] = list = new List<T>();
                list.Add(value);
                RecipeItems.Add(key);
            }
        }
    }
}
