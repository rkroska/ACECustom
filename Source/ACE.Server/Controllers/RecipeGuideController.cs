using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Database.Models.World;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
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
    /// names are never sent; a recipe that depends on quest state is only marked as conditional.
    /// </summary>
    [ApiController]
    [Route("api/recipe-guide")]
    public class RecipeGuideController : BaseController
    {
        // Content changes only with a content push; building the index reads a few hundred thousand rows, so it is cached.
        private static readonly TimeSpan IndexLifetime = TimeSpan.FromMinutes(30);
        private static readonly object indexLock = new();
        private static RecipeIndex index;
        private static DateTime indexBuiltUtc;

        private const int DefaultLimit = 40;
        private const int MaxLimit = 500;
        private const int MaxItemsPerSide = 24;
        private const int MaxSpotsPerNpc = 3;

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
        public IActionResult Goals()
        {
            var idx = GetIndex();
            if (idx == null)
                return StatusCode(503, new { error = "Recipe data is not available right now." });

            var enlightenment = new List<object>();
            var enlPicks = new List<object>();
            var enlSeen = new HashSet<uint>();
            foreach (var tier in EnlightenmentTierManager.GetTiers())
            {
                if (!tier.ItemWcid.HasValue)
                    continue;
                var wcid = (uint)tier.ItemWcid.Value;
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
                    var wcids = idx.WcidsByName(name).Where(idx.InAnyRecipe).ToArray();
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
        public IActionResult Search([FromQuery] string q)
        {
            var idx = GetIndex();
            if (idx == null)
                return StatusCode(503, new { error = "Recipe data is not available right now." });

            q = (q ?? "").Trim();
            if (q.Length < 2)
                return Ok(new { results = Array.Empty<object>() });

            var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var results = idx.RecipeItems
                .Select(w => (w, name: idx.Name(w)))
                .Where(x => x.name != null && words.All(word => x.name.Contains(word, StringComparison.OrdinalIgnoreCase)))
                .Select(x => (x.w, x.name, made: idx.MadeCount(x.w), used: idx.UsedCount(x.w)))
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
        public IActionResult Item(uint wcid, [FromQuery] int? limit = null)
        {
            var idx = GetIndex();
            if (idx == null)
                return StatusCode(503, new { error = "Recipe data is not available right now." });
            if (idx.Name(wcid) == null)
                return NotFound(new { error = "No such item." });

            var take = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);

            var madeCraft = idx.CraftByResult.GetValueOrDefault(wcid) ?? new List<CraftRecipe>();
            var usedCraft = idx.CraftByIngredient.GetValueOrDefault(wcid) ?? new List<CraftRecipe>();
            var madeTurn = idx.TurnInByResult.GetValueOrDefault(wcid) ?? new List<TurnIn>();
            var usedTurn = idx.TurnInByIngredient.GetValueOrDefault(wcid) ?? new List<TurnIn>();

            return Ok(new
            {
                item = idx.Item(wcid),
                made = new
                {
                    craft = madeCraft.OrderBy(r => r.Sources.Count * Math.Max(1, r.Targets.Count)).Take(take).Select(r => CraftDto(idx, r)).ToList(),
                    craftTotal = madeCraft.Count,
                    turnIns = OrderTurnIns(madeTurn).Take(take).Select(t => TurnInDto(idx, t)).ToList(),
                    turnInTotal = madeTurn.Count,
                },
                used = new
                {
                    craft = usedCraft.OrderBy(r => r.SuccessWcid == 0 ? 1 : 0).ThenBy(r => r.Sources.Count * Math.Max(1, r.Targets.Count)).Take(take).Select(r => CraftDto(idx, r)).ToList(),
                    craftTotal = usedCraft.Count,
                    turnIns = OrderTurnIns(usedTurn).Take(take).Select(t => TurnInDto(idx, t)).ToList(),
                    turnInTotal = usedTurn.Count,
                },
            });
        }

        private static IEnumerable<TurnIn> OrderTurnIns(IEnumerable<TurnIn> list) =>
            list.OrderBy(t => t.Kind == "talk" ? 1 : 0).ThenBy(t => t.Conditional ? 1 : 0).ThenBy(t => t.NpcName);

        // ---------------------------------------------------------------- DTOs

        private static object CraftDto(RecipeIndex idx, CraftRecipe r)
        {
            var skill = r.Skill != 0 && Enum.IsDefined(typeof(Skill), (int)r.Skill) ? ((Skill)r.Skill).ToSentence() : null;
            return new
            {
                id = r.Id,
                skill,
                difficulty = skill != null ? r.Difficulty : (uint?)null,
                tool = new
                {
                    items = r.Sources.Take(MaxItemsPerSide).Select(idx.Item).ToList(),
                    total = r.Sources.Count,
                    // The tool stays in the pack when the recipe does not destroy it.
                    kept = r.DestroySourceChance <= 0,
                    amount = r.DestroySourceAmount > 1 ? r.DestroySourceAmount : 1,
                },
                target = new
                {
                    items = r.Targets.Take(MaxItemsPerSide).Select(idx.Item).ToList(),
                    total = r.Targets.Count,
                    kept = r.DestroyTargetChance <= 0,
                    amount = r.DestroyTargetAmount > 1 ? r.DestroyTargetAmount : 1,
                },
                // No result item: the recipe changes the target itself (tinkering, dyes, ...).
                result = r.SuccessWcid != 0 ? idx.Item(r.SuccessWcid) : null,
                resultAmount = Math.Max(1u, r.SuccessAmount),
                fail = r.FailWcid != 0 ? idx.Item(r.FailWcid) : null,
                failAmount = Math.Max(1u, r.FailAmount),
                // Below 100% only when the recipe has a skill check.
                canFail = skill != null,
            };
        }

        private static object TurnInDto(RecipeIndex idx, TurnIn t) => new
        {
            kind = t.Kind,
            npc = new
            {
                name = t.NpcName,
                wcid = t.NpcWcids[0],
                icon = idx.Icon(t.NpcWcids[0]),
                spots = t.NpcWcids.SelectMany(w => idx.Spots.GetValueOrDefault(w) ?? new List<Spot>())
                    .GroupBy(s => (s.Coords, s.Place)).Select(g => g.First()).Take(MaxSpotsPerNpc)
                    .Select(s => new { coords = s.Coords, indoors = s.Indoors, place = s.Place }).ToList(),
            },
            inputs = t.Inputs.Select(i => new { item = idx.Item(i.Wcid), amount = i.Amount, kept = i.Kept }).ToList(),
            outputs = t.Outputs.Select(o => new { item = idx.Item(o.Wcid), amount = o.Amount, chance = o.Chance }).ToList(),
            conditional = t.Conditional,
        };

        // ---------------------------------------------------------------- index

        private static RecipeIndex GetIndex()
        {
            lock (indexLock)
            {
                if (index != null && DateTime.UtcNow - indexBuiltUtc < IndexLifetime)
                    return index;
                try
                {
                    index = RecipeIndex.Build();
                    indexBuiltUtc = DateTime.UtcNow;
                }
                catch (Exception ex)
                {
                    log4net.LogManager.GetLogger(typeof(RecipeGuideController)).Error("[RecipeGuide] building the recipe index failed", ex);
                    // Keep serving the previous index if there is one; try again in a minute.
                    indexBuiltUtc = DateTime.UtcNow - IndexLifetime + TimeSpan.FromMinutes(1);
                }
                return index;
            }
        }

        internal sealed class CraftRecipe
        {
            public uint Id, Skill, Difficulty, SuccessWcid, SuccessAmount, FailWcid, FailAmount, DestroySourceAmount, DestroyTargetAmount;
            public double DestroySourceChance, DestroyTargetChance;
            public List<uint> Sources = new(), Targets = new();
        }

        internal sealed class TurnInInput { public uint Wcid; public int Amount; public bool Kept; }
        internal sealed class TurnInOutput { public uint Wcid; public int Amount; public bool Chance; }

        internal sealed class TurnIn
        {
            /// <summary>give (hand it to the NPC), show (NPC looks, takes what it needs), use (use the NPC/object with items in your pack), open (use the item), talk (quest reward).</summary>
            public string Kind;
            public string NpcName;
            public List<uint> NpcWcids = new();
            public List<TurnInInput> Inputs = new();
            public List<TurnInOutput> Outputs = new();
            public bool Conditional;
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
            public int MadeCount(uint w) => (CraftByResult.GetValueOrDefault(w)?.Count ?? 0) + (TurnInByResult.GetValueOrDefault(w)?.Count ?? 0);
            public int UsedCount(uint w) => (CraftByIngredient.GetValueOrDefault(w)?.Count ?? 0) + (TurnInByIngredient.GetValueOrDefault(w)?.Count ?? 0);
            public object Item(uint wcid) => new { wcid, name = Name(wcid) ?? $"Item {wcid}", icon = Icon(wcid) };

            public static RecipeIndex Build()
            {
                var idx = new RecipeIndex();
                using var context = new WorldDbContext();
                context.Database.SetCommandTimeout(120);

                idx.LoadNamesAndIcons(context);
                var weenieTypes = context.Weenie.AsNoTracking().Select(w => new { w.ClassId, w.Type }).ToDictionary(w => w.ClassId, w => w.Type);
                var placed = idx.LoadPlacements(context, weenieTypes);
                idx.LoadCrafting(context);
                idx.LoadTurnIns(context, weenieTypes, placed);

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
            private HashSet<uint> LoadPlacements(WorldDbContext context, Dictionary<uint, int> weenieTypes)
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

                SpotsFor = wcid =>
                {
                    var list = byWcid.GetValueOrDefault(wcid);
                    if (list == null && parentsOf.TryGetValue(wcid, out var parents))
                        list = parents.SelectMany(p => byWcid.GetValueOrDefault(p) ?? new List<LandblockInstance>()).ToList();
                    return (list ?? new List<LandblockInstance>()).Take(MaxSpotsPerNpc * 4).Select(i => ToSpot(i, placeNames)).ToList();
                };
                return placed;
            }

            private Func<uint, List<Spot>> SpotsFor;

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
                var built = new Dictionary<uint, CraftRecipe>();
                foreach (var cb in context.CookBook.AsNoTracking().Select(c => new { c.RecipeId, c.SourceWCID, c.TargetWCID }))
                {
                    if (!recipes.TryGetValue(cb.RecipeId, out var r))
                        continue;
                    if (!built.TryGetValue(r.Id, out var cr))
                    {
                        built[r.Id] = cr = new CraftRecipe
                        {
                            Id = r.Id, Skill = r.Skill, Difficulty = r.Difficulty,
                            SuccessWcid = r.SuccessWCID, SuccessAmount = r.SuccessAmount, FailWcid = r.FailWCID, FailAmount = r.FailAmount,
                            DestroySourceChance = r.SuccessDestroySourceChance, DestroySourceAmount = r.SuccessDestroySourceAmount,
                            DestroyTargetChance = r.SuccessDestroyTargetChance, DestroyTargetAmount = r.SuccessDestroyTargetAmount,
                        };
                    }
                    if (cb.SourceWCID != 0 && !cr.Sources.Contains(cb.SourceWCID)) cr.Sources.Add(cb.SourceWCID);
                    if (cb.TargetWCID != 0 && !cr.Targets.Contains(cb.TargetWCID)) cr.Targets.Add(cb.TargetWCID);
                }

                foreach (var cr in built.Values)
                {
                    // Drop pairs whose items no longer exist, and recipes left with nothing to show.
                    cr.Sources.RemoveAll(w => !names.ContainsKey(w));
                    cr.Targets.RemoveAll(w => !names.ContainsKey(w));
                    if (cr.Sources.Count == 0 && cr.Targets.Count == 0)
                        continue;
                    if (cr.SuccessWcid != 0 && names.ContainsKey(cr.SuccessWcid))
                        Add(CraftByResult, cr.SuccessWcid, cr);
                    foreach (var w in cr.Sources.Concat(cr.Targets).Distinct())
                        Add(CraftByIngredient, w, cr);
                }
            }

            private void LoadTurnIns(WorldDbContext context, Dictionary<uint, int> weenieTypes, HashSet<uint> placed)
            {
                var emotes = context.WeeniePropertiesEmote.AsNoTracking()
                    .Select(e => new EmoteRow { Id = e.Id, ObjectId = e.ObjectId, Category = e.Category, Probability = e.Probability, WeenieClassId = e.WeenieClassId, Quest = e.Quest })
                    .ToList();
                var actions = context.WeeniePropertiesEmoteAction.AsNoTracking()
                    .Select(a => new ActionRow { EmoteId = a.EmoteId, Order = a.Order, Type = a.Type, Message = a.Message, WeenieClassId = a.WeenieClassId, StackSize = a.StackSize })
                    .ToList()
                    .GroupBy(a => a.EmoteId).ToDictionary(g => g.Key, g => g.OrderBy(a => a.Order).ToList());
                // Branch emotes of each object by name, and how many emotes answer each branch (more than one = random pick).
                var branches = emotes.Where(e => BranchCategories.Contains(e.Category) && e.Quest != null)
                    .GroupBy(e => e.ObjectId).ToDictionary(g => g.Key, g => g.ToLookup(e => e.Quest));
                var siblings = emotes.GroupBy(e => (e.ObjectId, e.Category, e.Quest, e.WeenieClassId)).ToDictionary(g => g.Key, g => g.Count());

                var creatureType = (int)WeenieType.Creature;
                var notOpenable = new HashSet<int> { creatureType, (int)WeenieType.Chest, (int)WeenieType.Portal, (int)WeenieType.Door, (int)WeenieType.Vendor };

                var turnIns = new Dictionary<string, TurnIn>();
                foreach (var start in emotes)
                {
                    var cat = (EmoteCategory)start.Category;
                    if (cat != EmoteCategory.Give && cat != EmoteCategory.Refuse && cat != EmoteCategory.Use)
                        continue;
                    if (!names.TryGetValue(start.ObjectId, out var npcName))
                        continue;
                    var objType = weenieTypes.GetValueOrDefault(start.ObjectId);
                    var inWorld = placed.Contains(start.ObjectId);

                    var walk = Walk(start, branches.GetValueOrDefault(start.ObjectId), siblings, actions);
                    if (walk.Gives.Count == 0)
                        continue;

                    var t = new TurnIn { NpcName = npcName, Conditional = walk.Conditional };
                    t.NpcWcids.Add(start.ObjectId);

                    if (cat == EmoteCategory.Give || cat == EmoteCategory.Refuse)
                    {
                        if (!inWorld || start.WeenieClassId is not uint given || given == 0 || !names.ContainsKey(given))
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
                            AddInput(t, take);
                    }
                    else if (walk.Takes.Count > 0 && inWorld)
                    {
                        t.Kind = "use";
                        foreach (var take in walk.Takes)
                            AddInput(t, take);
                    }
                    else if (!inWorld && !notOpenable.Contains(objType))
                    {
                        // An item in the pack that gives things when used (boxes, packs, presents).
                        t.Kind = "open";
                        t.Inputs.Add(new TurnInInput { Wcid = start.ObjectId, Amount = 1 });
                        foreach (var take in walk.Takes)
                            AddInput(t, take);
                    }
                    else if (inWorld && walk.Gives.Select(g => g.Wcid).Distinct().Count() <= MaxTalkOutputs)
                    {
                        t.Kind = "talk";
                        t.Conditional = true;
                    }
                    else
                        continue;

                    var inputIds = t.Inputs.Select(i => i.Wcid).ToHashSet();
                    foreach (var g in walk.Gives)
                    {
                        // Handing back what was given (a "not now" branch) is not a result.
                        if (inputIds.Contains(g.Wcid) || !names.ContainsKey(g.Wcid))
                            continue;
                        var existing = t.Outputs.FirstOrDefault(o => o.Wcid == g.Wcid);
                        if (existing == null)
                            t.Outputs.Add(new TurnInOutput { Wcid = g.Wcid, Amount = g.Amount, Chance = g.Chance });
                        else
                        {
                            existing.Amount = Math.Max(existing.Amount, g.Amount);
                            existing.Chance &= g.Chance;
                        }
                    }
                    if (t.Outputs.Count == 0)
                        continue;

                    // The same NPC placed under several ids (or several identical scripts) is one recipe.
                    var key = t.Kind + "|" + t.NpcName + "|" + string.Join(",", t.Inputs.Select(i => $"{i.Wcid}x{i.Amount}{(i.Kept ? "k" : "")}"))
                        + "|" + string.Join(",", t.Outputs.Select(o => $"{o.Wcid}x{o.Amount}{(o.Chance ? "c" : "")}"));
                    if (turnIns.TryGetValue(key, out var same))
                    {
                        if (!same.NpcWcids.Contains(start.ObjectId))
                            same.NpcWcids.Add(start.ObjectId);
                        continue;
                    }
                    turnIns[key] = t;
                }

                foreach (var t in turnIns.Values)
                {
                    foreach (var w in t.NpcWcids)
                        if (!Spots.ContainsKey(w))
                            Spots[w] = SpotsFor(w);
                    foreach (var o in t.Outputs.Select(o => o.Wcid).Distinct())
                        Add(TurnInByResult, o, t);
                    foreach (var i in t.Inputs.Select(i => i.Wcid).Distinct())
                        Add(TurnInByIngredient, i, t);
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

            private sealed class EmoteRow
            {
                public uint Id, ObjectId, Category;
                public float Probability;
                public uint? WeenieClassId;
                public string Quest;
            }

            private sealed class ActionRow
            {
                public uint EmoteId, Order, Type;
                public string Message;
                public uint? WeenieClassId;
                public int? StackSize;
            }

            private sealed class WalkResult
            {
                public List<(uint Wcid, int Amount, bool Chance)> Gives = new();
                public List<(uint Wcid, int Amount)> Takes = new();
                public bool Conditional;
            }

            /// <summary>Branch categories an action can jump to by name (quest/test results and goto sets).</summary>
            private static readonly HashSet<uint> BranchCategories = new()
            {
                (uint)EmoteCategory.QuestSuccess, (uint)EmoteCategory.QuestFailure,
                (uint)EmoteCategory.TestSuccess, (uint)EmoteCategory.TestFailure,
                (uint)EmoteCategory.GotoSet, (uint)EmoteCategory.TestNoQuality,
                (uint)EmoteCategory.QuestNoFellow, (uint)EmoteCategory.TestNoFellow,
                (uint)EmoteCategory.EventSuccess, (uint)EmoteCategory.EventFailure,
            };

            /// <summary>Actions that check quest or player state before branching.</summary>
            private static readonly HashSet<uint> ConditionActions = new()
            {
                (uint)EmoteType.InqQuest, (uint)EmoteType.InqQuestSolves, (uint)EmoteType.InqMyQuest, (uint)EmoteType.InqMyQuestSolves,
                (uint)EmoteType.InqFellowQuest, (uint)EmoteType.InqQuestBitsOn, (uint)EmoteType.InqQuestBitsOff,
                (uint)EmoteType.InqAccountQuest, (uint)EmoteType.InqIPQuest,
                (uint)EmoteType.InqIntStat, (uint)EmoteType.InqInt64Stat, (uint)EmoteType.InqBoolStat, (uint)EmoteType.InqFloatStat,
                (uint)EmoteType.InqStringStat, (uint)EmoteType.InqSkillStat, (uint)EmoteType.InqAttributeStat,
                (uint)EmoteType.InqSkillTrained, (uint)EmoteType.InqSkillSpecialized, (uint)EmoteType.InqEvent,
            };

            /// <summary>Follow one emote through every branch it can reach on the same object; collect what is handed out and taken.</summary>
            private static WalkResult Walk(EmoteRow start, ILookup<string, EmoteRow> objectBranches,
                Dictionary<(uint, uint, string, uint?), int> siblings, Dictionary<uint, List<ActionRow>> actions)
            {
                var result = new WalkResult();
                var seen = new HashSet<uint> { start.Id };
                var queue = new Queue<EmoteRow>();
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    var e = queue.Dequeue();
                    // Several emotes answering the same branch: the game picks one of them at random.
                    var chance = e != start && siblings.GetValueOrDefault((e.ObjectId, e.Category, e.Quest, e.WeenieClassId)) > 1;
                    foreach (var a in actions.GetValueOrDefault(e.Id) ?? new List<ActionRow>())
                    {
                        if (a.Type == (uint)EmoteType.Give && a.WeenieClassId is uint gw && gw != 0)
                            result.Gives.Add((gw, Math.Max(1, a.StackSize ?? 1), chance));
                        else if (a.Type == (uint)EmoteType.TakeItems && a.WeenieClassId is uint tw && tw != 0)
                            result.Takes.Add((tw, a.StackSize is int s && s < 0 ? -1 : Math.Max(1, a.StackSize ?? 1)));
                        if (ConditionActions.Contains(a.Type) || a.Type == (uint)EmoteType.InqOwnsItems || a.Type == (uint)EmoteType.InqYesNo)
                            result.Conditional |= a.Type != (uint)EmoteType.InqOwnsItems;
                        if (string.IsNullOrEmpty(a.Message) || objectBranches == null)
                            continue;
                        foreach (var next in objectBranches[a.Message])
                        {
                            if (seen.Add(next.Id))
                                queue.Enqueue(next);
                        }
                    }
                }
                return result;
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
