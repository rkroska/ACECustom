using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using ACE.Common;
using ACE.Database;
using ACE.Database.Models.Shard;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Rearranging the strongboxes (owner 11-15: "yes, build the drag to rearrange"): dropping one on another place in the
    /// plugin's window moves it there, or /storage move (the retail client cannot drag one in the storage slot's list). Personal Strongboxes move among themselves, strongboxes among themselves. The place is
    /// saved on each strongbox (PropertyInt.VaultPageOrder), so every character on the account sees the same order - box numbers, names
    /// and looks never change (/storage list 3 is still strongbox 3).
    /// </summary>
    public static partial class VaultManager
    {
        /// <summary>A strongbox's place in the list: its saved place (an open strongbox's own copy first - its row may still be on its
        /// way to the database), else after every placed one, by number.</summary>
        private static int ListOrder(PageRow p)
        {
            VaultPage loaded;
            lock (Sync)
                Instances.TryGetValue(p.Id, out loaded);
            return (loaded != null ? loaded.GetProperty(PropertyInt.VaultPageOrder) : p.Order) ?? 100000 + p.Number;
        }

        /// <summary>/storage move: one strongbox to a place among its own kind (1 = first; past the end = last).</summary>
        public static void MoveBox(Player player, PageKind kind, int number, int place)
        {
            var bound = kind == PageKind.Attuned;
            Query(player, (pages, items) =>
            {
                var order = pages.Where(p => p.Attuned == bound).OrderBy(ListOrder).ThenBy(p => p.Number).Select(p => p.Number).ToList();
                var name = PlainName(bound, number);
                if (!order.Remove(number))
                {
                    Say(player, $"You have no {name}. /storage boxes lists yours.");
                    return;
                }
                var to = Math.Clamp(place, 1, order.Count + 1);
                order.Insert(to - 1, number);
                SaveOrder(player, bound, order, () =>
                {
                    ListChanged(player);
                    Say(player, $"{name} is now number {to} in the list of your {(bound ? "Personal Strongboxes" : "strongboxes")}. Click another pack and back to see it.");
                });
            });
        }

        /// <summary>Saves a group's order (Personal Strongboxes or strongboxes, by number, first to last) - the storage plugin's
        /// drag (11-15), /storage move. A strongbox in memory takes its place there (and saves it); the rest are written to their rows. Then
        /// <paramref name="after"/> on the world queue, while the player is still on.</summary>
        public static void SaveOrder(Player player, bool bound, List<int> order, Action after)
        {
            var accountId = player.Account.AccountId;
            var characterId = player.Guid.Full;
            if (!LookupBegins(player))
            {
                WireChangedAll(player);   // the plugin shows the new order already
                return;
            }
            Task.Run(() =>
            {
                List<PageRow> pages;
                try { pages = Pages(accountId, characterId); }
                catch (Exception e)
                {
                    LookupEnds(characterId);
                    log.Error($"[VAULT] strongbox order for {player.Name} failed: {e}");
                    WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                    {
                        if (Gone(player))
                            return;
                        Say(player, "Your storage could not be read - the order was not changed. Try it again.");
                        WireChangedAll(player);
                    }));
                    return;
                }
                LookupEnds(characterId);
                var places = order.Select((n, i) => (Page: pages.FirstOrDefault(p => p.Attuned == bound && p.Number == n), Place: i + 1))
                    .Where(x => x.Page != null).Select(x => (x.Page.Id, x.Place)).ToList();
                SavePlaces(places, player.Name, written =>
                {
                    if (Gone(player))
                        return;
                    if (written)
                    {
                        after?.Invoke();
                        return;
                    }
                    // never "New order saved" for an order that was not (review 12-11)
                    Say(player, "The new order could not be saved - try it again.");
                    WireChangedAll(player);
                });
            });
        }

        /// <summary>Strongboxes to their places in the list: in memory, else to their rows. Then <paramref name="after"/> on the world queue: are they
        /// written? Any thread.</summary>
        private static void SavePlaces(List<(uint Id, int Place)> places, string who, Action<bool> after)
        {
            WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
            {
                var rows = new List<(uint Id, int Place)>();
                var stamps = new Dictionary<uint, long>();
                foreach (var (id, place) in places)
                {
                    VaultPage loaded;
                    lock (Sync)
                    {
                        Instances.TryGetValue(id, out loaded);
                        stamps[id] = PlaceStamps[id] = ++placeStamp;   // the newest place of this strongbox
                    }
                    if (loaded != null && !loaded.IsDestroyed)
                    {
                        lock (Sync)
                            RowPlaces.Remove(id);   // the copy in memory has the newest place from here on
                        loaded.SetProperty(PropertyInt.VaultPageOrder, place);
                        SaveChangedItems(loaded, 20);
                    }
                    else
                        rows.Add((id, place));
                }
                lock (Sync)
                    foreach (var (id, _) in rows)
                        PendingOrderRows[id] = PendingOrderRows.GetValueOrDefault(id) + 1;   // it stays in memory until the callback below (LetGo)
                Task.Run(() =>
                {
                    var written = true;
                    var wrote = new List<(uint Id, int Place)>();
                    try
                    {
                        lock (OrderWrites)   // one write at a time, and one that a newer order passed writes nothing of it
                        {
                            wrote = rows.Where(r => IsNewestPlace(r.Id, stamps[r.Id])).ToList();
                            WriteOrders(wrote);
                        }
                    }
                    catch (Exception e)
                    {
                        written = false;
                        log.Error($"[VAULT] strongbox order save for {who} failed: {e}");
                    }
                    WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                    {
                        try
                        {
                            if (written)
                                foreach (var (id, place) in rows)   // loaded while the rows were written: give the copy in memory its place too
                                {
                                    VaultPage late = null;
                                    lock (Sync)
                                        if (IsNewestPlaceLocked(id, stamps[id]))
                                            Instances.TryGetValue(id, out late);
                                    if (late == null)
                                    {
                                        lock (Sync)
                                            if (IsNewestPlaceLocked(id, stamps[id]) && wrote.Contains((id, place)))
                                            {
                                                var now = Time.GetUnixTime();
                                                foreach (var old in RowPlaces.Where(r => now - r.Value.At > RowPlaceKeeps).Select(r => r.Key).ToList())
                                                    RowPlaces.Remove(old);
                                                RowPlaces[id] = (place, now);   // a load that read the row before this write takes this place (Track)
                                            }
                                    }
                                    else if (!late.IsDestroyed)
                                    {
                                        late.SetProperty(PropertyInt.VaultPageOrder, place);
                                        late.ChangesDetected = true;
                                        SaveChangedItems(late, 20);   // the newest order's save goes last: an older resave of this copy never stays in the row
                                    }
                                }
                            if (written)
                                foreach (var (id, place) in wrote)
                                {
                                    // a newer order came while this one was written: if it found the strongbox in memory, its own save may have come
                                    // first, and this older place is now in the row - the copy in memory, with the newer place, is written again
                                    VaultPage newer = null;
                                    lock (Sync)
                                        if (!IsNewestPlaceLocked(id, stamps[id]))
                                            Instances.TryGetValue(id, out newer);
                                    if (newer != null && !newer.IsDestroyed && newer.GetProperty(PropertyInt.VaultPageOrder) != place)   // same place: loaded from this row
                                    {
                                        newer.ChangesDetected = true;
                                        SaveChangedItems(newer, 20);
                                    }
                                }
                        }
                        finally
                        {
                            lock (Sync)   // whatever the resaves did: no strongbox kept in memory for good, no stamp left behind
                            {
                                foreach (var id in stamps.Keys)
                                    if (IsNewestPlaceLocked(id, stamps[id]))
                                        PlaceStamps.Remove(id);   // nothing newer under way
                                foreach (var (id, _) in rows)
                                    if (PendingOrderRows.TryGetValue(id, out var n) && n > 1)
                                        PendingOrderRows[id] = n - 1;
                                    else
                                        PendingOrderRows.Remove(id);
                            }
                        }
                        after(written);
                    }));
                });
            }));
        }

        /// <summary>Per strongbox, the stamp of the newest order given (under Sync): two orders close together write in any order, and only the
        /// newer one may write its place (CodeRabbit #699).</summary>
        private static readonly Dictionary<uint, long> PlaceStamps = new();
        /// <summary>The place last written to the row of a strongbox that was not in memory then (under Sync). A load that read the row before
        /// that write (LookupPage's read, then the write, then the copy is made) would hold the old place - and write it back on its next
        /// save (CodeRabbit #699). Track gives such a copy this place; an order that finds the strongbox in memory removes it.</summary>
        private static readonly Dictionary<uint, (int Place, double At)> RowPlaces = new();
        /// <summary>A load reads and builds within seconds: an entry older than this is not needed any more (and is dropped).</summary>
        private const double RowPlaceKeeps = 600;

        /// <summary>A copy of a strongbox made from its row: the place written after that row was read, if any. Under Sync.</summary>
        private static void TakeRowPlaceLocked(VaultPage page)
        {
            if (!RowPlaces.Remove(page.Biota.Id, out var row) || Time.GetUnixTime() - row.At > RowPlaceKeeps || page.GetProperty(PropertyInt.VaultPageOrder) == row.Place)
                return;
            var place = row.Place;
            log.Warn($"[VAULT] page 0x{page.Biota.Id:X8} was read before its new place {place} was written - given that place");
            page.SetProperty(PropertyInt.VaultPageOrder, place);
            page.ChangesDetected = true;
        }
        private static long placeStamp;
        private static readonly object OrderWrites = new();

        /// <summary>Strongboxes with a row write of their place under way (under Sync): one loaded meanwhile does not leave memory before it is
        /// done, so a newer place given to the copy in memory can still be written after it (CodeRabbit #699).</summary>
        private static readonly Dictionary<uint, int> PendingOrderRows = new();

        private static bool IsNewestPlaceLocked(uint id, long stamp) => PlaceStamps.TryGetValue(id, out var newest) && newest == stamp;

        private static bool IsNewestPlace(uint id, long stamp)
        {
            lock (Sync)
                return IsNewestPlaceLocked(id, stamp);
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
            if (DatabaseManager.Shard.BaseDatabase is ShardDatabaseWithCaching cache)   // a row kept from an earlier read has the old place
                foreach (var id in ids)
                    cache.InvalidateBiotaCache(id);
        }
    }
}
