using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;

using ACE.Database;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Factories;
using ACE.Server.Managers;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.Managers.ZoneScaling;
using ACE.Server.WorldObjects;

using log4net;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// The Salvage Bag sandbox on the T11+ guide (#/t11, Salvage bags tab): roll a real T11+ item, use bags on it one at a
    /// time, and read what each did. Every check, roll and change is the game's own code (GearEssences.Sandbox.cs) run on an
    /// item that exists only in memory here, so nothing a player does on the page reaches the game.
    ///
    /// Each state of an item is kept as a cloned Biota under a random token; a use returns a NEW token and leaves the old
    /// state as it was, so the page's undo is just going back to an earlier token. States expire after an idle hour and the
    /// store is capped. Anonymous like the rest of the guide, so each address gets a small budget of uses per minute.
    /// </summary>
    public partial class TierGuideController
    {
        private static readonly ILog sandboxLog = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly object sandboxStateLock = new();

        private sealed class SandboxState
        {
            public ACE.Entity.Models.Biota Biota;
            public DateTime UsedAt;
        }

        private static readonly ConcurrentDictionary<string, SandboxState> sandboxStates = new();
        private static readonly TimeSpan SandboxStateIdle = TimeSpan.FromHours(1);
        // each state is a whole cloned Biota (tens of KB): the cap bounds what anonymous callers can make the server hold
        private const int SandboxMaxStates = 5000;

        /// <summary>Per address: new items and bag uses allowed in one minute. Making an item runs the whole loot sweep.</summary>
        private const int SandboxItemsPerMinute = 20;
        private const int SandboxUsesPerMinute = 120;
        private static readonly ConcurrentDictionary<string, (DateTime Start, int Items, int Uses, bool Denied)> sandboxBudget = new();

        public sealed class SandboxItemRequest
        {
            public int Tier { get; set; }
            public string Kind { get; set; }
        }

        public sealed class SandboxUseRequest
        {
            public string Token { get; set; }
            public uint Bag { get; set; }
            /// <summary>Bag of Vengeance: the monster type it remembers (a CreatureType number).</summary>
            public int? Species { get; set; }
        }

        /// <summary>What the sandbox can make: the tiers (with the bags that drop there), the item kinds, and the monster
        /// types a Bag of Vengeance can remember.</summary>
        [HttpGet("bags")]
        [AllowAnonymous]
        public IActionResult SandboxOptions()
        {
            ZoneControlManager.EnsureLoaded();
            var tiers = new List<object>();
            for (var t = TierHitGate.MinGatedVariation; t <= ZoneRare.MaxTier; t++)
            {
                var bags = SandboxBagsAt(t);
                if (bags.Count == 0 || ZoneControlManager.EvaluateTierDefault(t) == null)
                    continue;
                tiers.Add(new { tier = t, bags = bags.Select(w => new { wcid = w, name = RoomAssignManager.ItemName(w), what = SandboxBagText(w, t), icon = SandboxBagIcon(w), species = GearEssences.KindOf(w) == GearEssences.EssenceKind.Hunt }).ToList() });
            }
            var species = Enum.GetValues<CreatureType>()
                .Where(IsSandboxSpecies)
                .Select(c => new { id = (int)c, name = GearEssences.SpeciesName(c) })
                .OrderBy(c => c.name, StringComparer.OrdinalIgnoreCase);
            return Ok(new
            {
                tiers,
                kinds = GearEssences.SandboxKinds.Select(k => new { kind = k.Kind, label = k.Label }),
                species,
            });
        }

        /// <summary>A new item to try bags on: a fresh T11+ drop of the kind, at the tier.</summary>
        [HttpPost("bags/item")]
        [AllowAnonymous]
        public IActionResult SandboxNewItem([FromBody] SandboxItemRequest req)
        {
            if (req == null || req.Tier < TierHitGate.MinGatedVariation || req.Tier > ZoneRare.MaxTier || string.IsNullOrEmpty(req.Kind))
                return BadRequest(new { error = "Pick a tier and a kind of item." });
            if (!SandboxSpend(items: 1, uses: 0))
                return StatusCode(429, new { error = "That's a lot of items in a minute. Wait a moment and try again." });
            ZoneControlManager.EnsureLoaded();

            WorldObject wo = null;
            try
            {
                wo = GearEssences.SandboxDrop(req.Kind, req.Tier);
                if (wo == null)
                    return NotFound(new { error = $"No T{req.Tier} item of that kind could be made right now." });
                var token = SandboxStore(wo.Biota.Clone(wo.BiotaDatabaseLock));
                var item = SandboxLoad(token);
                var tier = ZoneStatResolver.TierOf(item);   // the tier the sweep stamped, as a use reads it
                return Ok(SandboxView(token, item, tier, SandboxBagsAt(tier)));
            }
            catch (Exception ex)
            {
                sandboxLog.Error($"[BAG SANDBOX] making a T{req.Tier} {req.Kind} failed: {ex}");
                return StatusCode(500, new { error = "The item couldn't be made." });
            }
            finally
            {
                // the drop itself is never kept: its clone is. Destroy recycles its guid, as a kill's unused extra does.
                wo?.Destroy();
            }
        }

        /// <summary>Use one bag on the item in state <c>Token</c>. A use that works returns the new state's token; a refusal
        /// returns the item as it was (the game uses up nothing on a refusal either).</summary>
        [HttpPost("bags/use")]
        [AllowAnonymous]
        public IActionResult SandboxUseBag([FromBody] SandboxUseRequest req)
        {
            if (req == null || string.IsNullOrEmpty(req.Token) || !GearEssences.IsGearEssence(req.Bag))
                return BadRequest(new { error = "Pick a bag." });
            if (!SandboxSpend(items: 0, uses: 1))
                return StatusCode(429, new { error = "That's a lot of bags in a minute. Wait a moment and try again." });
            var target = SandboxLoad(req.Token);
            if (target == null)
                return NotFound(new { error = "This item has expired. Make a new one." });

            try
            {
                var tier = ZoneStatResolver.TierOf(target);
                var tierBags = SandboxBagsAt(tier);
                if (!tierBags.Contains(req.Bag))
                    return BadRequest(new { error = "That bag doesn't drop at this tier." });
                // CreatureType is a uint enum: check the cast value (IsDefined throws on an int)
                var species = req.Species is > 0 && Enum.IsDefined((CreatureType)req.Species.Value) && IsSandboxSpecies((CreatureType)req.Species.Value) ? (CreatureType?)req.Species.Value : null;
                var bag = GearEssences.SandboxBag(req.Bag, species);
                if (bag == null)
                    return NotFound(new { error = "That bag isn't in the game right now." });

                var (_, prompt) = GearEssences.SandboxCheck(bag, target);
                var (refusal, result) = GearEssences.SandboxUse(bag, target);
                if (refusal != null)
                    return Ok(new { used = false, bag = bag.Name, refusal, item = SandboxView(req.Token, target, tier, tierBags) });

                var token = SandboxStore(target.Biota.Clone(target.BiotaDatabaseLock));
                return Ok(new { used = true, bag = bag.Name, prompt, result, item = SandboxView(token, target, tier, tierBags) });
            }
            catch (Exception ex)
            {
                sandboxLog.Error($"[BAG SANDBOX] bag {req.Bag} on {target.Name} failed: {ex}");
                return StatusCode(500, new { error = "Something went wrong with that bag." });
            }
        }

        /// <summary>A state the page holds (after an undo, or a reload): the item again, with the bag checks.</summary>
        [HttpGet("bags/item/{token}")]
        [AllowAnonymous]
        public IActionResult SandboxGetItem(string token)
        {
            // a read clones the item and re-plans every bag, so it spends from the same per-minute use budget
            if (!SandboxSpend(items: 0, uses: 1))
                return StatusCode(429, new { error = "That's a lot of requests in a minute. Wait a moment and try again." });
            var wo = SandboxLoad(token);
            if (wo == null)
                return NotFound(new { error = "This item has expired. Make a new one." });
            var tier = ZoneStatResolver.TierOf(wo);
            return Ok(SandboxView(token, wo, tier, SandboxBagsAt(tier)));
        }

        /// <summary>A real monster type for a Bag of Vengeance (the picker and the use endpoint share it): not a targeting
        /// directive like AttackNonSelf, and one the game has a plain name for.</summary>
        private static bool IsSandboxSpecies(CreatureType c)
        {
            if (c == CreatureType.Invalid || (int)c <= 0 || (int)c >= 990 || c.ToString().StartsWith("Attack", StringComparison.Ordinal))
                return false;   // 998/999 are the AttackAll / AttackNonSelf targeting directives
            var name = GearEssences.SpeciesName(c);
            return name.Length > 0 && !name.Any(char.IsDigit);
        }

        // ---- helpers ----------------------------------------------------------------------------------------------------

        /// <summary>The bags that drop at the tier for any monster rank, in their wcid order: the same weights
        /// GearEssences.TryRollDrop rolls from, and only bags whose item exists in the world database.</summary>
        /// <summary>The bags the page lists at a tier, for the admin parity check (@bagparity).</summary>
        internal static List<uint> SandboxBagsAtForParity(int tier) => SandboxBagsAt(tier);

        private static List<uint> SandboxBagsAt(int tier)
        {
            // every view and use reads it: keep each tier's list for a minute (live setting changes show within a minute)
            var now = DateTime.UtcNow;
            if (sandboxBagsCache.TryGetValue(tier, out var cached) && now - cached.At < TimeSpan.FromMinutes(1))
                return cached.Bags;
            var bags = SandboxBagsAtUncached(tier);
            sandboxBagsCache[tier] = (now, bags);
            return bags;
        }

        private static readonly ConcurrentDictionary<int, (DateTime At, List<uint> Bags)> sandboxBagsCache = new();

        private static List<uint> SandboxBagsAtUncached(int tier)
        {
            var set = new SortedSet<uint>();
            foreach (var rank in RankOrder)
            {
                var rp = ZoneControlManager.EvaluateDefaultForDisplay(tier, rank);
                if (rp == null || ZoneStatResolver.OddsToInt(rp.Get(ZoneStat.BagOdds, 0.0)) <= 0)
                    continue;
                foreach (var (wcid, weight) in GearEssences.BagWeights(rp, true))
                    if (double.IsFinite(weight) && weight > 0 && DatabaseManager.World.GetCachedWeenie(wcid) != null)
                        set.Add(wcid);
            }
            return set.ToList();
        }

        /// <summary>The portal's icon endpoint composes underlay, overlay and effects the way the client does.</summary>
        private static string SandboxIconUrl(uint? icon, uint? underlay, uint? overlay, int uiEffects)
        {
            if (!icon.HasValue || icon.Value == 0)
                return null;
            var query = new List<string>();
            if (underlay.HasValue && underlay.Value != 0) query.Add($"underlay={underlay.Value}");
            if (overlay.HasValue && overlay.Value != 0) query.Add($"overlay={overlay.Value}");
            if (uiEffects != 0) query.Add($"uiEffects={uiEffects}");
            return $"/api/icon/{icon.Value}" + (query.Count > 0 ? "?" + string.Join("&", query) : "");
        }

        private static string SandboxBagIcon(uint wcid)
        {
            var w = DatabaseManager.World.GetCachedWeenie(wcid);
            return w == null ? null : SandboxIconUrl(w.GetProperty(PropertyDataId.Icon), w.GetProperty(PropertyDataId.IconUnderlay),
                w.GetProperty(PropertyDataId.IconOverlay), w.GetProperty(PropertyInt.UiEffects) ?? 0);
        }

        /// <summary>The guide's own one-line description of the bag, with its live numbers (the same text as the bag table).</summary>
        private static string SandboxBagText(uint wcid, int tier)
        {
            var p = ZoneControlManager.EvaluateDefaultForDisplay(tier, ZcRank.None);
            return p == null || !BagText.TryGetValue(wcid, out var text) ? "" : FillBagText(text, p, tier);
        }

        private static object SandboxView(string token, WorldObject wo, int tier, List<uint> tierBags)
        {
            var facts = GearEssences.SandboxFacts(wo);
            var checks = new List<object>();
            foreach (var wcid in tierBags)
            {
                // a Bag of Vengeance is checked as one remembering a monster type the weapon is not already a Slayer of
                var species = wo.SlayerCreatureType == CreatureType.Drudge ? CreatureType.Olthoi : CreatureType.Drudge;
                var bag = GearEssences.SandboxBag(wcid, species);
                if (bag == null)
                    continue;
                var (refusal, prompt) = GearEssences.SandboxCheck(bag, wo);
                checks.Add(new { wcid, refusal, prompt });
            }
            return new
            {
                token,
                name = wo.Name,
                icon = SandboxIconUrl(wo.IconId, wo.IconUnderlayId, wo.IconOverlayId, wo.UiEffects.HasValue ? (int)wo.UiEffects.Value : 0),
                tier = facts.Tier,
                weapon = facts.Weapon,
                count = facts.Count,
                cap = facts.Cap,
                stepCount = facts.StepCount,
                tainted = facts.Tainted,
                damageType = facts.DamageType,
                weaponGrade = facts.WeaponGrade,
                slayer = facts.Slayer,
                properties = GearEssences.SandboxProperties(wo).Select(p => new
                {
                    key = p.Key,
                    text = p.Text,
                    role = p.Role,
                    grade = p.Grade,
                    locked = p.Locked,
                    removable = p.Removable,
                    rerollable = p.Rerollable,
                    // the value itself is past its normal maximum (a Madness grade on a card at its hard clamp keeps its value)
                    overMax = p.Text.Contains(ZoneStatResolver.OverMaxMarker),
                    counts = p.CountsToLimit,
                }),
                bags = checks,
            };
        }

        private static string SandboxStore(ACE.Entity.Models.Biota biota)
        {
            var now = DateTime.UtcNow;
            string token;
            // the capacity check, any eviction and the insertion are one critical section, so the cap holds between stores too
            lock (sandboxStateLock)
            {
            if (sandboxStates.Count >= SandboxMaxStates)
            {
                foreach (var kv in sandboxStates)
                    if (now - kv.Value.UsedAt > SandboxStateIdle)
                        sandboxStates.TryRemove(kv.Key, out _);
                // still full: drop the oldest tenth
                if (sandboxStates.Count >= SandboxMaxStates)
                    foreach (var (key, stamp) in sandboxStates.OrderBy(x => x.Value.UsedAt).Take(SandboxMaxStates / 10).Select(x => (x.Key, x.Value.UsedAt)).ToList())
                        // an undo or read that touched the token after it was picked keeps it
                        if (sandboxStates.TryGetValue(key, out var st) && st.UsedAt == stamp)
                            sandboxStates.TryRemove(key, out _);
            }
            token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            sandboxStates[token] = new SandboxState { Biota = biota, UsedAt = now };
            }
            return token;
        }

        /// <summary>A fresh in-memory item built from a clone of the stored state, or null when the token is unknown or expired.
        /// It is never added to the world or saved, and never destroyed (its guid belongs to nobody).</summary>
        private static WorldObject SandboxLoad(string token)
        {
            if (string.IsNullOrEmpty(token) || !sandboxStates.TryGetValue(token, out var state))
                return null;
            var now = DateTime.UtcNow;
            // the refresh and the expiry/eviction removals take the same lock, so a token read here is never removed in the same breath
            lock (sandboxStateLock)
            {
                if (!sandboxStates.TryGetValue(token, out state))
                    return null;
                if (now - state.UsedAt > SandboxStateIdle)
                {
                    sandboxStates.TryRemove(token, out _);
                    return null;
                }
                state.UsedAt = now;
            }
            return WorldObjectFactory.CreateWorldObject(state.Biota.Clone());
        }

        private bool SandboxSpend(int items, int uses)
        {
            var ip = HttpContext?.Connection?.RemoteIpAddress ?? IPAddress.Loopback;
            var key = (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
            var now = DateTime.UtcNow;
            // the update delegate may run more than once under contention, so the verdict is read from the stored value:
            // Denied marks a request that did not fit (and spent nothing)
            var after = sandboxBudget.AddOrUpdate(key,
                _ => (now, items, uses, false),
                (_, b) =>
                {
                    if (now - b.Start > TimeSpan.FromMinutes(1))
                        b = (now, 0, 0, false);
                    if (b.Items + items > SandboxItemsPerMinute || b.Uses + uses > SandboxUsesPerMinute)
                        return (b.Start, b.Items, b.Uses, true);
                    return (b.Start, b.Items + items, b.Uses + uses, false);
                });
            var ok = !after.Denied;
            if (sandboxBudget.Count > 5000)
                foreach (var kv in sandboxBudget)
                    if (now - kv.Value.Start > TimeSpan.FromMinutes(2))
                        sandboxBudget.TryRemove(kv.Key, out _);
            return ok;
        }
    }
}
