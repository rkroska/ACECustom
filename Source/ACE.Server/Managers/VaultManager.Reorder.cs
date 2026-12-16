using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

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
                        NewestPlace[id] = place;
                        OrdersUnderWay[id] = OrdersUnderWay.GetValueOrDefault(id) + 1;
                    }
                    if (loaded != null && !loaded.IsDestroyed)
                    {
                        lock (Sync)
                        {
                            RowPlaces.Remove(id);   // the copy in memory has the newest place from here on
                            LateCopies.Remove(id);
                        }
                        loaded.SetProperty(PropertyInt.VaultPageOrder, place);
                        SaveChangedItems(loaded, 20);
                    }
                    else
                        rows.Add((id, place));
                }
                lock (Sync)
                    foreach (var (id, _) in rows)
                        PendingOrderRows[id] = PendingOrderRows.GetValueOrDefault(id) + 1;   // it stays in memory until the callback below (LetGo)
                Interlocked.Increment(ref orderWritesRunning);   // the server stop waits for it (SaveAllAtShutdown)
                Task.Run(() =>
                {
                    var written = true;
                    var wrote = new List<(uint Id, int Place)>();
                    try
                    {
                        lock (OrderWrites)   // one write at a time, and one that a newer order passed writes nothing of it
                        {
                            try
                            {
                                wrote = rows.Where(r => IsNewestPlace(r.Id, stamps[r.Id])).ToList();
                                WriteOrders(wrote);
                                // what the rows hold now, in the order they were written (not the order the callbacks run - review r5): a copy
                                // built later from a row read before this write takes this place (Track); one in memory is corrected below
                                lock (Sync)
                                    foreach (var (id, place) in wrote)
                                        if (Instances.ContainsKey(id) && !LateCopies.Contains(id))
                                            RowPlaces.Remove(id);   // an order set the copy in memory
                                        else
                                            RowPlaces[id] = place;   // not loaded, or loaded from a row read before this write (late copy)
                            }
                            catch (Exception e)
                            {
                                written = false;
                                log.Error($"[VAULT] strongbox order save for {who} failed: {e}");
                                // the rows may or may not hold these places now: read back what they hold, so a copy built from a row read
                                // before an earlier order's write still gets that order's place (CodeRabbit #699). Still under OrderWrites,
                                // so no write lands between this read and the corrections set from it
                                Dictionary<uint, int> held = null;
                                // the database is out (its retries are used up): a read-back would wait through them all again under OrderWrites
                                if (e is not Microsoft.EntityFrameworkCore.Storage.RetryLimitExceededException)
                                {
                                    try { held = ReadOrders(wrote.Select(r => r.Id).ToList()); }
                                    catch (Exception e2) { log.Error($"[VAULT] strongbox order read-back for {who} failed too - the places earlier orders wrote stay as they are: {e2}"); }
                                }
                                // not read back (the database is out): a write that fails that way has, as a rule, written nothing, so a
                                // correction an earlier order left still matches its row and stays (CodeRabbit #699). Had it written after all
                                // (its answer lost), a strongbox with such a correction goes back to that place when it is next loaded - this
                                // order was reported as not saved - and the others keep this order's place; after a server stop the rows hold
                                if (held != null)
                                    lock (Sync)
                                        foreach (var (id, _) in wrote)
                                        {
                                            var late = LateCopies.Contains(id);
                                            // a late copy's own saves (a rename, a look, items) write the old place it was read with into the
                                            // row: the place an order wrote since it was made stands, not what the row is read back as (CodeRabbit #699)
                                            if (late && RowPlaces.ContainsKey(id))
                                                continue;
                                            if ((!Instances.ContainsKey(id) || late) && held.TryGetValue(id, out var place))
                                                RowPlaces[id] = place;
                                            else
                                                RowPlaces.Remove(id);   // set in memory by an order, or no row: no correction is needed
                                        }
                            }
                        }
                    }
                    finally
                    {
                        Interlocked.Decrement(ref orderWritesRunning);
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
                                    if (late != null && !late.IsDestroyed)
                                    {
                                        lock (Sync)
                                        {
                                            LateCopies.Remove(id);
                                            RowPlaces.Remove(id);
                                        }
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
                                        if (!IsNewestPlaceLocked(id, stamps[id]) && !LateCopies.Contains(id))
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
                            var settled = new List<VaultPage>();
                            lock (Sync)   // whatever the resaves did: no strongbox kept in memory for good, no stamp left behind
                            {
                                foreach (var id in stamps.Keys)
                                {
                                    if (IsNewestPlaceLocked(id, stamps[id]))
                                        PlaceStamps.Remove(id);   // nothing newer under way
                                    // the newest place is kept while ANY order of this strongbox has not got here: an older one may have
                                    // written its row and not yet corrected the copy in memory (CodeRabbit #699, at the server stop)
                                    if (OrdersUnderWay.TryGetValue(id, out var under) && under > 1)
                                        OrdersUnderWay[id] = under - 1;
                                    else
                                    {
                                        OrdersUnderWay.Remove(id);
                                        NewestPlace.Remove(id);
                                    }
                                }
                                foreach (var (id, _) in rows)
                                    if (PendingOrderRows.TryGetValue(id, out var n) && n > 1)
                                        PendingOrderRows[id] = n - 1;
                                    else
                                    {
                                        PendingOrderRows.Remove(id);
                                        // no row write of it under way any more: a copy loaded from a row read before one of them gets the
                                        // place the row holds now - nothing else gave it a place (CodeRabbit #699)
                                        if (LateCopies.Remove(id) && Instances.TryGetValue(id, out var copy) && !copy.IsDestroyed)
                                        {
                                            TakeRowPlaceLocked(copy);
                                            if (copy.ChangesDetected)
                                                settled.Add(copy);
                                        }
                                    }
                            }
                            foreach (var copy in settled)
                                SaveChangedItems(copy, 20);
                        }
                        after(written);
                    }));
                });
            }));
        }

        /// <summary>Strongboxes whose copy in memory was made while a row write of their place was under way (under Sync): the copy holds the
        /// place of a row read that a write may have passed, so it is not one an order set in memory. It gets the place the row holds when the
        /// last of those writes has run its callback, unless an order sets its place in memory first (CodeRabbit #699).</summary>
        private static readonly HashSet<uint> LateCopies = new();

        /// <summary>Per strongbox, the stamp of the newest order given (under Sync): two orders close together write in any order, and only the
        /// newer one may write its place (CodeRabbit #699).</summary>
        private static readonly Dictionary<uint, long> PlaceStamps = new();
        /// <summary>The place last written to the row of a strongbox that was not in memory then (under Sync). A load that read the row before
        /// that write (LookupPage's read, then the write, then the copy is made) would hold the old place - and write it back on its next
        /// save (CodeRabbit #699). Track gives such a copy this place; an order that finds the strongbox in memory removes it.
        /// No time limit (a read held longer than any limit would bring the old place back). It stays small: one entry per strongbox at
        /// most, only for one not loaded since its row was written. It follows the row: set by the write itself (under OrderWrites, so in
        /// the order the rows were written); when a write fails, set to the place read back from the row (kept as it is if it cannot be read) -
        /// WriteOrders is the only writer of an unloaded row.</summary>
        private static readonly Dictionary<uint, int> RowPlaces = new();

        /// <summary>The newest place of a strongbox while any order of it is under way (under Sync; set with PlaceStamps, removed when the
        /// last order's callback has run - OrdersUnderWay). At the
        /// server stop the world queue no longer runs the callbacks that would correct a copy in memory: SaveAllAtShutdown gives every
        /// loaded strongbox in here this place and saves it last (CodeRabbit #699).</summary>
        private static readonly Dictionary<uint, int> NewestPlace = new();
        /// <summary>Per strongbox, the orders given whose callback has not run yet (under Sync). NewestPlace goes only when this is 0.</summary>
        private static readonly Dictionary<uint, int> OrdersUnderWay = new();
        private static int orderWritesRunning;

        /// <summary>The server stop, before the storage is written: every order row write has ended, and each loaded strongbox with an order
        /// still under way holds the newest place and is written again - after any older row write, whichever order wrote the row last.</summary>
        private static void SettleOrdersAtShutdown()
        {
            var waited = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (Volatile.Read(ref orderWritesRunning) > 0)
            {
                Thread.Sleep(100);
                if (clock.Elapsed.TotalSeconds >= (waited + 1) * 5)   // early and often: a server manager may end the process 30 s into a stop
                    log.Warn($"[VAULT] server stop: strongbox order write(s) still under way after {++waited * 5} s - waiting for them");
            }
            lock (Sync)
                foreach (var (id, place) in NewestPlace)
                    if (Instances.TryGetValue(id, out var page) && !page.IsDestroyed)
                    {
                        if (page.GetProperty(PropertyInt.VaultPageOrder) != place)
                            page.SetProperty(PropertyInt.VaultPageOrder, place);
                        page.ChangesDetected = true;
                    }
        }

        /// <summary>A copy of a strongbox made from its row: the place written after that row was read, if any. Under Sync.</summary>
        private static void TakeRowPlaceLocked(VaultPage page)
        {
            if (!RowPlaces.Remove(page.Biota.Id, out var place) || page.GetProperty(PropertyInt.VaultPageOrder) == place)
                return;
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

        /// <summary>the places the order rows of these strongboxes hold now (a strongbox with no row is left out)</summary>
        private static Dictionary<uint, int> ReadOrders(List<uint> ids)
        {
            if (ids.Count == 0)
                return new Dictionary<uint, int>();
            using var ctx = new ShardDbContext();
            var type = (ushort)PropertyInt.VaultPageOrder;
            return ctx.BiotaPropertiesInt.Where(r => r.Type == type && ids.Contains(r.ObjectId)).ToDictionary(r => r.ObjectId, r => r.Value);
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
