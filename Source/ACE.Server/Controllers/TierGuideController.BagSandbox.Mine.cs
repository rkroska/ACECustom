using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

using ACE.Database;
using ACE.Database.Adapter;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Managers;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.WorldObjects;

using log4net;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// The Salvage Bag tester's "my items" path (portal Player Tools, signed in): lists the T11+ items on the signed-in
    /// account's characters (packs and equipped) and copies one into the same in-memory sandbox the rolled items use.
    /// Read-only: the copy is a clone of the item's data under a new token, never added to the world and never saved, so the
    /// real item is untouched however many bags are tried on it.
    /// </summary>
    public partial class TierGuideController
    {
        private const int SandboxMineMaxItems = 300;
        private static readonly TimeSpan SandboxMineCooldown = TimeSpan.FromSeconds(2);
        // the list and the copy have their own cooldowns: a copy right after the list loads must not be refused
        private static readonly ConcurrentDictionary<uint, DateTime> sandboxMineListRun = new();
        private static readonly ConcurrentDictionary<uint, DateTime> sandboxMineCopyRun = new();

        private sealed record MineItem(uint CharacterGuid, string CharacterName, uint Guid, string Name, string Icon, int Tier, string Where);

        /// <summary>One list or copy per account per cooldown window: each offline character is a database load.</summary>
        private static bool SandboxMineAdmit(uint accountId, ConcurrentDictionary<uint, DateTime> lastRun)
        {
            while (true)
            {
                var now = DateTime.UtcNow;
                if (lastRun.TryAdd(accountId, now))
                    return true;
                if (!lastRun.TryGetValue(accountId, out var last))
                    continue;
                if (now - last < SandboxMineCooldown)
                    return false;
                if (lastRun.TryUpdate(accountId, now, last))
                    return true;
            }
        }

        private static bool SandboxMineEligibleTier(int tier) => tier >= TierHitGate.MinGatedVariation && tier <= ZoneRare.MaxTier;

        /// <summary>The signed-in account's items a bag can be tried on: a T11+ stamp, not a container.</summary>
        [HttpGet("bags/mine")]
        [Authorize]
        public IActionResult SandboxMine()
        {
            var accountId = CurrentAccountId;
            if (accountId == null) return Unauthorized();
            if (!SandboxMineAdmit(accountId.Value, sandboxMineListRun))
                return StatusCode(429, new { error = "Wait a moment before reloading your items." });

            try
            {
                var items = new List<MineItem>();
                foreach (var c in DatabaseManager.Shard.BaseDatabase.GetCharacters(accountId.Value, false).OrderBy(c => c.Name))
                {
                    var name = c.IsPlussed && !c.Name.StartsWith("+") ? $"+{c.Name}" : c.Name;
                    var online = PlayerManager.GetOnlinePlayer(c.Id);
                    if (online != null) MineFromOnline(online, c.Id, name, items);
                    else MineFromDatabase(c.Id, name, items);
                }
                var total = items.Count;
                return Ok(new
                {
                    items = items.OrderByDescending(i => i.Tier).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Take(SandboxMineMaxItems),
                    total,
                    truncated = total > SandboxMineMaxItems,
                });
            }
            catch (Exception ex)
            {
                sandboxLog.Error($"[BAG SANDBOX] listing items for account {accountId} failed: {ex}");
                return StatusCode(500, new { error = "Your items couldn't be loaded." });
            }
        }

        private static void MineFromOnline(Player player, uint charGuid, string charName, List<MineItem> into)
        {
            void Walk(Container container, string where)
            {
                foreach (var wo in container.Inventory.Values.ToList())
                {
                    if (wo is Container sub)
                        Walk(sub, wo.Name ?? "Pack");
                    else
                        Add(wo, where);
                }
            }
            void Add(WorldObject wo, string where)
            {
                var tier = ZoneStatResolver.TierOf(wo);
                if (!SandboxMineEligibleTier(tier)) return;
                into.Add(new MineItem(charGuid, charName, wo.Guid.Full, wo.Name,
                    SandboxIconUrl(wo.IconId, wo.IconUnderlayId, wo.IconOverlayId, wo.UiEffects.HasValue ? (int)wo.UiEffects.Value : 0), tier, where));
            }
            Walk(player, "Main pack");
            foreach (var wo in player.EquippedObjects.Values.ToList())
                Add(wo, "Equipped");
        }

        private static void MineFromDatabase(uint charGuid, string charName, List<MineItem> into)
        {
            var possessed = DatabaseManager.Shard.BaseDatabase.GetPossessedBiotasInParallel(charGuid);
            var equipped = new HashSet<uint>(possessed.WieldedItems.Select(w => w.Id));
            var all = possessed.Inventory.Concat(possessed.WieldedItems).Select(b => BiotaConverter.ConvertToEntityBiota(b)).ToList();
            var names = all.ToDictionary(b => b.Id, b => b.GetProperty(PropertyString.Name) ?? "Pack");
            foreach (var b in all)
            {
                if (b.WeenieType == WeenieType.Container) continue;
                var tier = Math.Max(b.GetProperty(PropertyInt.ZcTier) ?? 0, b.GetProperty(PropertyInt.WeaponAugScaleTier) ?? 0);
                if (!SandboxMineEligibleTier(tier)) continue;
                var container = b.GetProperty(PropertyInstanceId.Container) ?? 0;
                var where = equipped.Contains(b.Id) ? "Equipped" : container == charGuid || container == 0 ? "Main pack" : names.GetValueOrDefault(container, "Pack");
                into.Add(new MineItem(charGuid, charName, b.Id, b.GetProperty(PropertyString.Name) ?? "Item",
                    SandboxIconUrl(b.GetProperty(PropertyDataId.Icon), b.GetProperty(PropertyDataId.IconUnderlay), b.GetProperty(PropertyDataId.IconOverlay),
                        b.GetProperty(PropertyInt.UiEffects) ?? 0), tier, where));
            }
        }

        public sealed class SandboxMineRequest
        {
            public uint Character { get; set; }
            public uint Item { get; set; }
        }

        /// <summary>Copy one of the signed-in account's items into the sandbox and return it like a rolled one.</summary>
        [HttpPost("bags/mine")]
        [Authorize]
        public IActionResult SandboxUseMine([FromBody] SandboxMineRequest req)
        {
            var accountId = CurrentAccountId;
            if (accountId == null) return Unauthorized();
            if (req == null || req.Character == 0 || req.Item == 0)
                return BadRequest(new { error = "Pick one of your items." });
            if (!SandboxMineAdmit(accountId.Value, sandboxMineCopyRun))
                return StatusCode(429, new { error = "Wait a moment before copying another item." });
            if (!SandboxSpend(items: 1, uses: 0))
                return StatusCode(429, new { error = "That's a lot of items in a minute. Wait a moment and try again." });

            // the character must be on this account: never take the guid from the request on trust
            var owns = DatabaseManager.Shard.BaseDatabase.GetCharacters(accountId.Value, false).Any(c => c.Id == req.Character);
            if (!owns) return NotFound(new { error = "That item isn't on your account." });

            try
            {
                Biota copy = null;
                var online = PlayerManager.GetOnlinePlayer(req.Character);
                if (online != null)
                {
                    var wo = online.FindObject(new ACE.Entity.ObjectGuid(req.Item), Player.SearchLocations.MyInventory | Player.SearchLocations.MyEquippedItems, out _, out _, out _) as WorldObject;
                    if (wo != null)
                        copy = wo.Biota.Clone(wo.BiotaDatabaseLock);
                }
                else
                {
                    var possessed = DatabaseManager.Shard.BaseDatabase.GetPossessedBiotasInParallel(req.Character);
                    var found = possessed.Inventory.Concat(possessed.WieldedItems).FirstOrDefault(b => b.Id == req.Item);
                    if (found != null)
                        copy = BiotaConverter.ConvertToEntityBiota(found);
                }
                if (copy == null || copy.WeenieType == WeenieType.Container)
                    return NotFound(new { error = "That item wasn't found. It may have moved; reload your items." });

                var tier = Math.Max(copy.GetProperty(PropertyInt.ZcTier) ?? 0, copy.GetProperty(PropertyInt.WeaponAugScaleTier) ?? 0);
                if (!SandboxMineEligibleTier(tier))
                    return BadRequest(new { error = "Only T11+ items work with salvage bags." });

                // the copy belongs to nobody: not the character's guid, no container, no wielder
                var copyLock = new System.Threading.ReaderWriterLockSlim();
                copy.Id = 0;
                copy.TryRemoveProperty(PropertyInstanceId.Container, copyLock);
                copy.TryRemoveProperty(PropertyInstanceId.Wielder, copyLock);
                copy.TryRemoveProperty(PropertyInstanceId.Owner, copyLock);
                ZoneControlManager.EnsureLoaded();

                var token = SandboxStore(copy);
                var item = SandboxLoad(token);
                if (item == null)
                    return StatusCode(500, new { error = "The item couldn't be copied." });
                return Ok(SandboxView(token, item, ZoneStatResolver.TierOf(item), SandboxBagsAt(ZoneStatResolver.TierOf(item))));
            }
            catch (Exception ex)
            {
                sandboxLog.Error($"[BAG SANDBOX] copying item {req.Item} for account {accountId} failed: {ex}");
                return StatusCode(500, new { error = "The item couldn't be copied." });
            }
        }
    }
}
