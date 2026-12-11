using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using ACE.Database.Models.Shard;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Rearranging the Ledger (owner 11-15: "How do we rearrange the order of our chests, while the vault is open?" - "yes, build the drag
    /// to rearrange"). Dropping a strongbox's line on another slot of the same Ledger moves it there; a click (Use) or a drag out still
    /// opens it (OnTokenTaken). Bound Strongboxes move among themselves, strongboxes among themselves; Sort stays first, the "More" line
    /// and the free "new" lines stay put. The place is saved on each strongbox (PropertyInt.VaultPageOrder), so every character on the
    /// account sees the same order - box numbers, names and looks never change (/storage box 3 is still box 3).
    /// </summary>
    public static partial class VaultManager
    {
        /// <summary>A strongbox's place in the Ledger: its saved place (an open strongbox's own copy first - its row may still be on its
        /// way to the database), else after every placed one, by number.</summary>
        private static int LedgerOrder(PageRow p)
        {
            VaultPage loaded;
            lock (Sync)
                Instances.TryGetValue(p.Id, out loaded);
            return loaded?.GetProperty(PropertyInt.VaultPageOrder) ?? p.Order ?? 100000 + p.Number;
        }

        /// <summary>Player_Inventory: a Ledger line dropped somewhere. True = it was dropped on its own Ledger (moved, or left where it
        /// was); false = anywhere else, so the caller opens the strongbox as before.</summary>
        public static bool MoveToken(Player player, WorldObject token, uint containerGuid, int placement)
        {
            VaultIndex index;
            lock (Sync)
                OpenIndexByPlayer.TryGetValue(player.Guid.Full, out index);
            if (index == null || index.IsDestroyed || index.Guid.Full != containerGuid || !index.Inventory.ContainsKey(token.Guid))
                return false;

            int Number(WorldObject t) => t.GetProperty(PropertyInt.VaultPageNumber) ?? 0;
            bool Bound(WorldObject t) => (t.GetProperty(PropertyInstanceId.VaultCharacter) ?? 0) != 0;
            bool Movable(WorldObject t) => Number(t) > 0 && t.IconId != NewBoxTokenIcon;   // not Sort, not More, not a free "new" line

            if (!Movable(token))
                return true;   // Sort / More / a new box: they keep their place

            var lines = index.Inventory.Values.OrderBy(t => t.PlacementPosition ?? 0).ToList();
            var group = lines.Where(t => Movable(t) && Bound(t) == Bound(token)).ToList();
            var from = group.IndexOf(token);
            var to = Math.Clamp(placement - lines.IndexOf(group[0]), 0, group.Count - 1);   // a drop outside its group = its group's end
            if (from < 0 || to == from)
                return true;

            var order = group.Select(Number).ToList();
            var moved = order[from];
            order.RemoveAt(from);
            order.Insert(to, moved);

            var bound = Bound(token);
            log.Info($"[VAULT] {player.Name} moved {(bound ? "Bound Strongbox" : "Strongbox")} {moved} to place {to + 1}: {string.Join(",", order)}");
            SaveOrder(player, bound, order, () =>
            {
                if (index is VaultCabinet cabinet)
                {
                    // the open Vault keeps its old tokens: it closes, its next double-click lists the new order
                    if (cabinet.IsOpen && cabinet.Viewer == player.Guid.Full)
                        cabinet.Close(player);
                    Say(player, "New order saved - double-click your Vault to see it.");
                }
                else
                    OpenIndex(player, true);   // the Ledger again, in the new order
                WireChangedAll(player);
            });
            return true;
        }

        /// <summary>Saves a group's order (Bound Strongboxes or strongboxes, by number, first to last) - the Ledger's drag and the storage
        /// plugin's (11-15). A strongbox in memory takes its place there (and saves it); the rest are written to their rows. Then
        /// <paramref name="after"/> on the world queue, while the player is still on.</summary>
        public static void SaveOrder(Player player, bool bound, List<int> order, Action after)
        {
            var accountId = player.Account.AccountId;
            var characterId = player.Guid.Full;
            Task.Run(() =>
            {
                List<PageRow> pages;
                try { pages = Pages(accountId, characterId); }
                catch (Exception e)
                {
                    log.Error($"[VAULT] Ledger move for {player.Name} failed: {e}");
                    return;
                }
                var places = order.Select((n, i) => (Page: pages.FirstOrDefault(p => p.Attuned == bound && p.Number == n), Place: i + 1))
                    .Where(x => x.Page != null).ToList();

                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    var rows = new List<(uint Id, int Place)>();
                    foreach (var (page, place) in places)
                    {
                        VaultPage loaded;
                        lock (Sync)
                            Instances.TryGetValue(page.Id, out loaded);
                        if (loaded != null && !loaded.IsDestroyed)
                        {
                            loaded.SetProperty(PropertyInt.VaultPageOrder, place);
                            loaded.SaveBiotaToDatabase();
                        }
                        else
                            rows.Add((page.Id, place));
                    }
                    Task.Run(() =>
                    {
                        try { WriteOrders(rows); }
                        catch (Exception e) { log.Error($"[VAULT] Ledger order save for {player.Name} failed: {e}"); }
                        WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                        {
                            foreach (var (id, place) in rows)   // loaded while the rows were written: give the copy in memory its place too
                            {
                                VaultPage late;
                                lock (Sync)
                                    Instances.TryGetValue(id, out late);
                                late?.SetProperty(PropertyInt.VaultPageOrder, place);
                            }
                            if (player.Session != null)
                                after?.Invoke();
                        }));
                    });
                }));
            });
        }

        private static void WriteOrders(List<(uint Id, int Place)> rows)
        {
            if (rows.Count == 0)
                return;
            using var ctx = new ShardDbContext();
            var type = (ushort)PropertyInt.VaultPageOrder;
            var ids = rows.Select(r => r.Id).ToList();
            var have = ctx.BiotaPropertiesInt.Where(r => r.Type == type && ids.Contains(r.ObjectId)).ToDictionary(r => r.ObjectId);
            foreach (var (id, place) in rows)
            {
                if (have.TryGetValue(id, out var row))
                    row.Value = place;
                else
                    ctx.BiotaPropertiesInt.Add(new BiotaPropertiesInt { ObjectId = id, Type = type, Value = place });
            }
            ctx.SaveChanges();
        }
    }
}
