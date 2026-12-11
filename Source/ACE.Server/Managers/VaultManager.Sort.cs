using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using ACE.Common;
using ACE.Database;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// /storage sort (owner 10-28: "Full sort command", retail first): every item in the account's strongboxes is re-filed by
    /// category. Since 11-14 BY LOOK: a strongbox's look (its Storage Pack) is its category; items go to boxes of their kind, the rest
    /// to General (plain) boxes; the sort never makes or names a strongbox. A strongbox the player named themselves is left out (its
    /// items stay); Bound Strongboxes are not touched. Items move container to container on the server: each item is one row whose container changes, so a crash
    /// mid-sort leaves every item in exactly one strongbox.
    /// </summary>
    public static partial class VaultManager
    {
        private static readonly HashSet<uint> SortingAccounts = new();
        private static readonly Dictionary<uint, double> LastSortByAccount = new();

        public static bool IsSorting(uint accountId)
        {
            lock (Sync)
                return SortingAccounts.Contains(accountId);
        }

        /// <summary>/storage sort, the Ledger's "Sort my strongboxes".</summary>
        public static void Sort(Player player)
        {
            if (!CanUseVault(player, out var why))
            {
                Say(player, why);
                return;
            }
            var accountId = player.Account.AccountId;
            if (CabinetHoldsBoxes(accountId, out var holder))
            {
                Say(player, $"Your strongboxes are in {holder}. Close it first, then sort.");
                return;
            }
            var now = Time.GetUnixTime();
            lock (Sync)
            {
                if (OpenByAccount.TryGetValue(accountId, out var open) && open.Viewer != 0 && open.Viewer != player.Guid.Full)
                {
                    Say(player, $"Your storage is open on {PlayerManager.GetOnlinePlayer(open.Viewer)?.Name ?? "another character"}. Close it there first.");
                    return;
                }
                var wait = LastSortByAccount.TryGetValue(accountId, out var last) ? last + ServerConfig.vault_sort_cooldown_minutes.Value * 60 - now : 0;
                if (wait > 0)
                {
                    var minutes = (int)Math.Ceiling(wait / 60);
                    Say(player, $"The Quartermaster sorted your strongboxes a moment ago. You can sort again in {minutes} minute{(minutes == 1 ? "" : "s")}.");
                    return;
                }
                SortingAccounts.Add(accountId);
                LastSortByAccount[accountId] = now;
            }

            // the strongbox (and Ledger) this player has open close first - nothing is open while the sort runs
            CloseIndex(player);
            VaultPage mineOpen;
            lock (Sync)
                OpenByAccount.TryGetValue(accountId, out mineOpen);
            if (mineOpen != null)
                ClosePage(mineOpen, player);

            Say(player, "The Quartermaster is sorting your strongboxes...");
            var characterId = player.Guid.Full;

            Task.Run(() =>
            {
                List<PageRow> rows;
                var biotas = new Dictionary<uint, ACE.Database.Models.Shard.Biota>();
                try
                {
                    rows = Pages(accountId, characterId).Where(r => !r.Attuned).ToList();
                    foreach (var r in rows)
                    {
                        bool inMemory;
                        lock (Sync)
                            inMemory = Instances.ContainsKey(r.Id);
                        if (!inMemory)
                            biotas[r.Id] = DatabaseManager.Shard.BaseDatabase.GetBiota(r.Id);
                    }
                }
                catch (Exception e)
                {
                    log.Error($"[VAULT] sort lookup for {player.Name} failed: {e}");
                    EndSort(player, accountId, "The sort could not start. Nothing was moved.");
                    return;
                }
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () => LoadForSort(player, accountId, rows, biotas)));
            });
        }

        private static void EndSort(Player player, uint accountId, string message)
        {
            lock (Sync)
                SortingAccounts.Remove(accountId);
            if (message != null && player.Session != null)
                Say(player, message);
            WireChangedAll(player);   // the storage plugin reads everything again
        }

        private static void LoadForSort(Player player, uint accountId, List<PageRow> rows, Dictionary<uint, ACE.Database.Models.Shard.Biota> biotas)
        {
            var pages = new List<VaultPage>();
            foreach (var r in rows)
            {
                var page = ResolvePage(player, PageKind.Account, accountId, r.Number, r.Id, biotas.GetValueOrDefault(r.Id));
                if (page == null)
                {
                    EndSort(player, accountId, "A strongbox could not be opened, so nothing was moved. Please tell a GM.");
                    return;
                }
                lock (Sync)
                    KeepLoadedLocked(page);   // loaded for the sort: leaves memory like a closed strongbox
                pages.Add(page);
            }
            WaitForItems(player, accountId, pages, Time.GetUnixTime() + 60);
        }

        /// <summary>A strongbox made from its row loads its items in the background: the sort starts when every one is in.</summary>
        private static void WaitForItems(Player player, uint accountId, List<VaultPage> pages, double deadline)
        {
            if (pages.All(p => p.InventoryLoaded))
            {
                try
                {
                    SortNow(player, accountId, pages);
                }
                catch (Exception e)
                {
                    log.Error($"[VAULT] sort for {player.Name} failed: {e}");
                    EndSort(player, accountId, "The sort stopped part way. Every item is still in one of your strongboxes - please tell a GM.");
                }
                return;
            }
            if (Time.GetUnixTime() > deadline)
            {
                EndSort(player, accountId, "Your strongboxes took too long to load, so nothing was moved. Try again in a moment.");
                return;
            }
            var chain = new ActionChain();
            chain.AddDelaySeconds(0.5);
            chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () => WaitForItems(player, accountId, pages, deadline));
            chain.EnqueueChain();
        }

        private static void SortNow(Player player, uint accountId, List<VaultPage> pages)
        {
            // a strongbox the player named stays as it is; the rest (unnamed, or named by an earlier sort) are re-filed
            bool PlayerNamed(VaultPage p) => !string.IsNullOrEmpty(p.GetProperty(PropertyString.VaultPageLabel)) && p.GetProperty(PropertyBool.VaultPageAutoLabel) != true;
            var kept = pages.Where(PlayerNamed).ToList();
            var sortable = pages.Where(p => !PlayerNamed(p)).OrderBy(p => p.VaultPageNumber).ToList();

            // 1. everything out (in memory only: until an item is saved, its row still names its old strongbox)
            var from = new Dictionary<WorldObject, VaultPage>();
            foreach (var p in sortable)
            {
                p.BulkMove = true;
                foreach (var guid in p.Inventory.Keys.ToList())
                    if (p.TryRemoveFromInventory(guid, out var item))
                        from[item] = p;
            }

            // 2. by LOOK (owner 11-14: "What they buy is what they get. This can also make it easier for the auto sort"): every item goes to
            // a strongbox whose look's category is its kind, in strongbox order; what has no such box (or no room in it) goes to the
            // General ones (plain chests and bags); what still has no room goes back where it was, or into any strongbox with room. The
            // sort never makes a strongbox and never names one (a name an earlier sort gave is taken off).
            var groups = from.Keys.GroupBy(i => Classify(i).Name).OrderBy(g => g.Min(i => Classify(i).Order))
                .Select(g => (Name: g.Key, Items: g.OrderBy(i => i, ItemOrder.Instance).ToList())).ToList();
            foreach (var p in sortable)
            {
                p.BulkMove = true;
                if (p.GetProperty(PropertyBool.VaultPageAutoLabel) == true)
                {
                    p.RemoveProperty(PropertyString.VaultPageLabel);
                    p.RemoveProperty(PropertyBool.VaultPageAutoLabel);
                }
            }
            var placedIn = sortable.ToDictionary(p => p, p => 0);
            bool Put(VaultPage page, WorldObject item)
            {
                if (placedIn[page] >= VaultPage.PageItems || !page.TryAddToInventory(item, placedIn[page]))
                    return false;
                placedIn[page]++;
                return true;
            }
            var general = sortable.Where(p => CategoryOf(p) == General).ToList();
            var noBox = new Dictionary<string, int>();          // kind -> items that found no box of their own kind
            var leftover = new List<WorldObject>();
            foreach (var g in groups)
            {
                var own = sortable.Where(p => CategoryOf(p) == g.Name).ToList();
                foreach (var item in g.Items)
                {
                    if (own.Any(p => Put(p, item)))
                        continue;
                    if (g.Name != "Other" && g.Name != "Weapons")
                        noBox[g.Name] = noBox.GetValueOrDefault(g.Name) + 1;
                    if (!general.Any(p => Put(p, item)))
                        leftover.Add(item);
                }
            }
            // nothing is ever lost: back where it was, else any strongbox with room (they all fitted before the sort)
            var misfiled = 0;
            foreach (var item in leftover)
            {
                var back = from.GetValueOrDefault(item);
                if (back != null && Put(back, item))
                {
                    misfiled++;
                    continue;
                }
                if (sortable.Any(p => Put(p, item)))
                {
                    misfiled++;
                    continue;
                }
                log.Error($"[VAULT] sort for {player.Name}: {item.Name} 0x{item.Guid.Full:X8} found no strongbox - its saved row still names 0x{back?.Biota.Id ?? 0:X8}");
            }

            // 3. everything is saved once
            foreach (var item in from.Keys)
                item.SaveBiotaToDatabase();
            foreach (var p in sortable)
            {
                p.BulkMove = false;
                p.SaveBiotaToDatabase();
            }

            var used = placedIn.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key.VaultPageNumber).ToList();
            log.Info($"[VAULT] {player.Name} sorted account {accountId}: {from.Count} item(s) into {used.Count} strongbox(es), {misfiled} without a box of their kind or room, {kept.Count} named one(s) left as they were");
            EndSort(player, accountId, null);
            if (player.Session == null)
                return;
            Say(player, $"Sorted {from.Count} item{(from.Count == 1 ? "" : "s")} into {used.Count} strongbox{(used.Count == 1 ? "" : "es")}" +
                (kept.Count > 0 ? $"; {kept.Count} you named stayed as they were." : "."));
            foreach (var u in used)
                Say(player, $"{PageName(u.Key)} ({CategoryOf(u.Key)}): {u.Value} item{(u.Value == 1 ? "" : "s")}");
            if (noBox.Count > 0)
                Say(player, "No strongbox of their own kind for: " + string.Join(", ", noBox.Select(kv => $"{kv.Value} {kv.Key}"))
                    + " - they went to a plain chest. A Quartermaster's Storage Pack of that kind gives them their own.");
            if (misfiled > 0)
                Say(player, $"{misfiled} item{(misfiled == 1 ? "" : "s")} had no room in a fitting strongbox and stayed where there was room.");
        }

        // ---- the categories (retail-readable names, up to 24 characters with a number) ----------------------------------------

        private static readonly (WeaponType Type, string Name)[] WeaponNames =
        {
            (WeaponType.Bow, "Bows"), (WeaponType.Crossbow, "Crossbows"), (WeaponType.Thrown, "Thrown Weapons"), (WeaponType.Magic, "Casters"),
            (WeaponType.Sword, "Swords"), (WeaponType.Axe, "Axes"), (WeaponType.Mace, "Maces"), (WeaponType.Spear, "Spears"),
            (WeaponType.Dagger, "Daggers"), (WeaponType.Staff, "Staves"), (WeaponType.Unarmed, "Unarmed"), (WeaponType.TwoHanded, "Two-Handed"),
        };

        private static (int Order, string Name) Classify(WorldObject wo) =>
            ClassifyParts(wo.ItemType, wo.W_WeaponType, wo.ValidLocations, wo.WeenieClassId);

        /// <summary>Classify from the parts a database row has (the storage plugin's item lists, 11-15) - the same rules.</summary>
        private static (int Order, string Name) ClassifyParts(ItemType t, WeaponType weaponType, EquipMask? validLocations, uint wcid)
        {
            if (IsSalvageBagWcid(wcid) || t.HasFlag(ItemType.TinkeringMaterial))
                return (60, "Salvage");
            if ((t & (ItemType.MeleeWeapon | ItemType.MissileWeapon | ItemType.Caster)) != 0)
            {
                var type = t.HasFlag(ItemType.Caster) ? WeaponType.Magic : weaponType;
                for (var i = 0; i < WeaponNames.Length; i++)
                    if (WeaponNames[i].Type == type)
                        return (10 + i, WeaponNames[i].Name);
                return (29, "Weapons");
            }
            if (t.HasFlag(ItemType.Armor))
                return (validLocations.HasValue && validLocations.Value.HasFlag(EquipMask.Shield)) ? (31, "Shields") : (30, "Armor");
            if (t.HasFlag(ItemType.Jewelry))
                return (40, "Jewelry");
            if (t.HasFlag(ItemType.Clothing))
                return (45, "Clothing");
            if (t.HasFlag(ItemType.Gem))
                return (65, "Gems");
            if ((t & (ItemType.Food | ItemType.ManaStone)) != 0)
                return (70, "Consumables");
            if (t.HasFlag(ItemType.SpellComponents))
                return (75, "Components");
            if ((t & (ItemType.Key | ItemType.PromissoryNote)) != 0)
                return (80, "Keys and Notes");
            return (90, "Other");
        }

        /// <summary>Salvage Bags (live 10-26): by WCID, as the client's loot filter knows them.</summary>
        private static bool IsSalvageBag(WorldObject wo) => IsSalvageBagWcid(wo.WeenieClassId);

        private static bool IsSalvageBagWcid(uint wcid) =>
            (wcid >= 78780310 && wcid <= 78780319) || wcid == 78780323 || wcid == 78780324;

        /// <summary>Inside a category: weapons by element, armor by slot, then the highest tier first, then the name.</summary>
        private sealed class ItemOrder : IComparer<WorldObject>
        {
            public static readonly ItemOrder Instance = new();

            public int Compare(WorldObject a, WorldObject b)
            {
                int c;
                if ((a.ItemType & ItemType.WeaponOrCaster) != 0)
                {
                    if ((c = ((int)a.W_DamageType).CompareTo((int)b.W_DamageType)) != 0) return c;
                }
                else if ((a.ItemType & (ItemType.Armor | ItemType.Clothing | ItemType.Jewelry)) != 0)
                {
                    if ((c = ((uint)(a.ValidLocations ?? 0)).CompareTo((uint)(b.ValidLocations ?? 0))) != 0) return c;
                }
                if ((c = (b.GetProperty(PropertyInt.ZcTier) ?? 0).CompareTo(a.GetProperty(PropertyInt.ZcTier) ?? 0)) != 0) return c;
                if ((c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)) != 0) return c;
                return a.Guid.Full.CompareTo(b.Guid.Full);
            }
        }
    }
}
