using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ACE.Common;
using ACE.Database;
using ACE.Database.Entity;
using ACE.Database.Models.Shard;
using ACE.Entity;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity.Actions;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// What keeps a stored item from being lost or doubled when the server stops at a bad moment or the database fails (owner 12-13: "Not
    /// losing items is a massive deal"). An item is one row that names its container, so a move is whole by itself. What is not, is here:
    /// - a split or merge changes two rows: they are written together or not at all (SaveStacks), and no other save writes one of them alone
    ///   meanwhile (ShardDatabase.WrittenElsewhere);
    /// - a strongbox leaves memory only when the database lists exactly the items that are in it (LetGo): loaded again from older rows it
    ///   would show an item that is in somebody's packs by now, or miss one;
    /// - a character that logs in gets no second copy of an item that is in a strongbox in memory (LeaveStoredItems);
    /// - a server stop writes whatever is still unwritten, and waits for it (SaveAllAtShutdown).
    /// </summary>
    public static partial class VaultManager
    {
        private static long saveStacksSequence;

        /// <summary>Moves and stack changes not written yet (waiting in the save queue, or for the next try after a failure). An array here keeps
        /// pointing at the objects in use: a character that logs in again gets new ones (TakeOver).</summary>
        private static readonly Dictionary<long, (WorldObject[] Items, uint Removed)> UnwrittenStacks = new();

        /// <summary>The ids in UnwrittenStacks, and how often each. A character's own save (its whole inventory, queued at any moment) leaves these
        /// rows to the change they belong to: written alone, one half of a split was in the database without the other (review 12-13).</summary>
        private static readonly ConcurrentDictionary<uint, int> UnwrittenIds = new();

        static VaultManager()
        {
            ShardDatabase.WrittenElsewhere = UnwrittenIds.ContainsKey;
        }

        /// <summary>Changes that were written only after a failure, and when. A character that logs in just then was read from the database before
        /// that: for a minute they count as not written (LeaveStoredItems). Shorter than any strongbox stays in memory. Under Sync.</summary>
        private static readonly Dictionary<long, (double At, WorldObject[] Items, uint Removed)> WrittenLate = new();
        private const double WrittenLateSeconds = 60;

        private static void DropOldLateLocked()
        {
            var now = Time.GetUnixTime();
            foreach (var old in WrittenLate.Where(kv => now - kv.Value.At > WrittenLateSeconds).Select(kv => kv.Key).ToList())
                WrittenLate.Remove(old);
        }

        /// <summary>Is this item part of a strongbox change that is not written yet? True for a while also for a stack that is carried by now:
        /// a split or merge of it goes together with that change (CodeRabbit #699).</summary>
        public static bool IsUnwritten(WorldObject item) => UnwrittenIds.ContainsKey(item.Biota.Id);

        private static void SetUnwrittenLocked(long id, WorldObject[] items, uint removed)
        {
            foreach (var i in items.Select(i => i.Biota.Id).Append(removed).Where(i => i != 0))
                UnwrittenIds.AddOrUpdate(i, 1, (_, n) => n + 1);
            SetWrittenLocked(id);   // the last try's entry, after the new one: an id in both is never free in between
            UnwrittenStacks[id] = (items, removed);
        }

        private static void SetWrittenLocked(long id)
        {
            if (!UnwrittenStacks.Remove(id, out var was))
                return;
            foreach (var i in was.Items.Select(i => i.Biota.Id).Append(was.Removed).Where(i => i != 0))
                if (UnwrittenIds.AddOrUpdate(i, 0, (_, n) => n - 1) <= 0)
                    UnwrittenIds.TryRemove(i, out _);
        }

        /// <summary>A stack split or merged into, out of or inside a strongbox: every row it changed in one transaction.
        /// <paramref name="removed"/>: the stack a merge used up (destroyed without a database removal of its own).</summary>
        /// <summary>Before a split or merge changes a stack in or out of a strongbox: a save already under way could read the smaller stack and
        /// write it alone. From here until SaveStacks has both halves, every save that touches one takes the other along or tries again (its
        /// version check). ReleaseHold right after SaveStacks, or when the change did not happen.</summary>
        public static long HoldStacks(WorldObject a, WorldObject b)
        {
            var id = Interlocked.Increment(ref saveStacksSequence);
            lock (Sync)
            {
                SetUnwrittenLocked(id, new[] { a, b }.Where(i => i != null).ToArray(), 0);
                Holds.Add(id);
            }
            return id;
        }

        /// <summary><paramref name="rewrite"/>: when the change did not happen, the held stacks that are still carried or stored. A plain save
        /// that met them during the hold skipped them and cleared their save flag, so they are written now, before the hold ends (CodeRabbit #699).</summary>
        public static void ReleaseHold(long id, params WorldObject[] rewrite)
        {
            var again = rewrite.Where(i => i != null && !i.IsDestroyed && (i.ContainerId != null || i.WielderId != null)).ToArray();
            if (again.Length > 0)
                SaveStacks(Interlocked.Increment(ref saveStacksSequence), again, 0, 0);   // its own entry first: never free in between
            lock (Sync)
            {
                Holds.Remove(id);
                SetWrittenLocked(id);
            }
        }

        /// <summary>The HoldStacks entries in UnwrittenStacks (under Sync): a save that takes one along read the stacks mid-change, so it never
        /// counts as written - it tries again until the hold has become the change's own SaveStacks.</summary>
        private static readonly HashSet<long> Holds = new();
        private static long holdReads;

        public static void SaveStacks(WorldObject a, WorldObject b, uint removed = 0) =>
            SaveStacks(Interlocked.Increment(ref saveStacksSequence), new[] { a, b }, removed, 0);

        /// <summary>One item that went into or out of a strongbox, written at once whatever its save flag says (a plain save is skipped while the
        /// last one is under way, and its row would go on naming the old place), and tried again until it is.</summary>
        public static void SaveItem(WorldObject item) => SaveStacks(item, null);

        /// <summary>Many items that were moved in one go, as SaveItem: a save of its own for each of 250 held up the save queue everybody shares.</summary>
        private static void SaveItems(IEnumerable<WorldObject> items)
        {
            foreach (var chunk in items.Chunk(32))
                SaveStacks(Interlocked.Increment(ref saveStacksSequence), chunk, 0, 0, true);
        }

        private static void SaveStacks(long id, WorldObject[] stacks, uint removed, int tries, bool apart = false)
        {
            var items = stacks.Where(i => i != null && !i.IsDestroyed && !i.SuppressShardPersistence).ToArray();
            lock (Sync)
            {
                if (items.Length == 0 && removed == 0)
                {
                    SetWrittenLocked(id);
                    return;
                }
                SetUnwrittenLocked(id, items, removed);
            }
            var tokens = MarkSaving(items);
            DatabaseManager.Shard.SaveBiotasTogether(() => WithOtherHalves(items, removed), saved =>
            {
                if (saved)
                {
                    // here, before the next save in the line runs: it would leave these rows out, as if this write still had to come, and a change
                    // made since this one was read would count as saved (review 12-13)
                    lock (Sync)
                    {
                        if (tries > 0)
                        {
                            DropOldLateLocked();
                            WrittenLate[id] = (Time.GetUnixTime(), items, removed);
                        }
                        SetWrittenLocked(id);
                    }
                }
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    MarkSaved(items, tokens, saved);
                    if (saved)
                        return;
                    log.Error($"[VAULT] a change was not written: {string.Join(", ", items.Select(i => $"{i.Name} 0x{i.Guid.Full:X8} x{i.StackSize ?? 1}"))}"
                        + $"{(removed != 0 ? $", used up 0x{removed:X8}" : "")} - tried again");
                    var chain = new ActionChain();
                    chain.AddDelaySeconds(Math.Min(60, 5 * (tries + 1)));
                    chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () =>
                    {
                        if (!apart)
                        {
                            SaveStacks(id, items, removed, tries + 1);
                            return;
                        }
                        // moved items (SaveItems), each whole by itself: one that can never be written does not hold up the others
                        foreach (var item in items)
                            SaveStacks(Interlocked.Increment(ref saveStacksSequence), new[] { item }, 0, tries + 1);
                        lock (Sync)
                            SetWrittenLocked(id);   // after the new entries: no id is free in between
                    });
                    chain.EnqueueChain();
                }));
            }, $"Vault stacks : {Interlocked.Increment(ref saveTogetherSequence)}");
        }

        /// <summary>What one write really has to hold, asked on the database thread when its turn comes. A save writes a stack as it is NOW, and
        /// one asked for before a split could write the smaller stack before the split's own write made the new one (12-13: 7 ms in which a crash
        /// lost the split part). So the other half of every stack change that is not written yet comes along - in the same transaction - and a new
        /// strongbox whose own row is not written yet.</summary>
        private static (IReadOnlyList<(ACE.Entity.Models.Biota, ReaderWriterLockSlim)>, IReadOnlyList<uint>, long) WithOtherHalves(IEnumerable<WorldObject> asked, uint removed)
        {
            HashSet<WorldObject> items;
            var gone = new HashSet<uint>();
            if (removed != 0)
                gone.Add(removed);
            var version = 0L;   // the newest of those changes: another one = something changed since
            var held = false;
            lock (Sync)
            {
                items = asked.ToHashSet();   // under the lock: TakeOver puts a relogged character's objects in
                var waiting = UnwrittenStacks.ToList();
                int more;
                do
                {
                    foreach (var page in items.Select(i => i.Container).OfType<VaultPage>().Where(IsUnwritten).ToList())
                        items.Add(page);
                    more = waiting.RemoveAll(u =>
                    {
                        var w = u.Value;
                        if (!w.Items.Any(i => items.Contains(i) || gone.Contains(i.Guid.Full)) && !(w.Removed != 0 && (gone.Contains(w.Removed) || items.Any(i => i.Guid.Full == w.Removed))))
                            return false;
                        version = Math.Max(version, u.Key);
                        held |= Holds.Contains(u.Key);
                        items.UnionWith(w.Items);
                        if (w.Removed != 0)
                            gone.Add(w.Removed);
                        return true;
                    });
                }
                while (more > 0);
            }
            if (held)
                version = -Interlocked.Increment(ref holdReads);   // matches no other read: this try is never written
            return (items.Where(i => !i.IsDestroyed && !gone.Contains(i.Guid.Full)).Select(i => (i.Biota, i.BiotaDatabaseLock)).ToList(), gone.ToList(), version);
        }

        /// <summary>Before a batch write is queued: marked as being saved, and a change from here on counts as a new one.</summary>
        private static long[] MarkSaving(WorldObject[] items)
        {
            var tokens = new long[items.Length];
            for (var i = 0; i < items.Length; i++)
            {
                items[i].SaveBiotaToDatabase(false);
                items[i].ChangesDetected = false;
                tokens[i] = items[i].SaveToken;
            }
            return tokens;
        }

        /// <summary>The batch write is done (world queue). Not written = changed again, for the next try.</summary>
        private static void MarkSaved(WorldObject[] items, long[] tokens, bool saved)
        {
            for (var i = 0; i < items.Length; i++)
            {
                if (items[i].IsDestroyed)
                    continue;
                if (!saved)
                    items[i].ChangesDetected = true;
                if (items[i].SaveInProgress && items[i].SaveToken == tokens[i])
                {
                    items[i].SaveInProgress = false;
                    items[i].SaveStartTime = DateTime.MinValue;
                }
            }
        }

        private static readonly HashSet<uint> RetryPages = new();

        /// <summary>A write of this strongbox's items failed: tried again in a while, not only when it closes next.</summary>
        private static void RetrySave(VaultPage page)
        {
            lock (Sync)
                if (!RetryPages.Add(page.Biota.Id))
                    return;
            var chain = new ActionChain();
            chain.AddDelaySeconds(10);
            chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () =>
            {
                lock (Sync)
                    RetryPages.Remove(page.Biota.Id);
                SaveChangedItems(page, 20, alone: true);   // one that can never be written does not hold up the others
            });
            chain.EnqueueChain();
        }

        // ---- a strongbox leaves memory ---------------------------------------------------------------------------------------

        // ---- the places in a strongbox ---------------------------------------------------------------------------------------

        private const double PlacesDelaySeconds = 2;

        /// <summary>Items moved up or down because one came or went (VaultPage.ShiftPlace). Taking the first of 250 moves 249: their places are
        /// written a moment later, all in one statement, however many went meanwhile - as item saves they filled the one save queue everybody
        /// shares (review 12-13).</summary>
        public static void PlacesChanged(VaultPage page) => PlacesChanged(page, 0);

        private static void PlacesChanged(VaultPage page, int tries)
        {
            page.PlacesUnsaved = true;
            if (page.PlacesTimer)
                return;
            page.PlacesTimer = true;
            var chain = new ActionChain();
            chain.AddDelaySeconds(Math.Min(60, PlacesDelaySeconds * (tries + 1)));
            chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () =>
            {
                page.PlacesTimer = false;
                if (!page.PlacesUnsaved || !IsLiveCopy(page))
                    return;
                page.PlacesUnsaved = false;
                // one being saved right now may have been read with its old place, and is left out here: once more after that
                if (page.Inventory.Values.Any(i => !i.IsDestroyed && (i.SaveInProgress || IsUnwritten(i))))
                    PlacesChanged(page, tries + 1);
                page.PlacesSaving++;
                SavePlaces(page, saved => WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    page.PlacesSaving--;
                    if (!saved)
                        PlacesChanged(page, tries + 1);
                })));
            });
            chain.EnqueueChain();
        }

        /// <summary>(an item with changes of its own writes its place with them, and may not have a row yet)</summary>
        private static void SavePlaces(VaultPage page, Action<bool> done)
        {
            var places = page.Inventory.Values.Where(i => !i.IsDestroyed && !i.SuppressShardPersistence && !i.ChangesDetected && !i.SaveInProgress && !IsUnwritten(i))
                .Select(i => (i.Biota.Id, 0u, i.PlacementPosition ?? 0)).ToList();
            if (places.Count == 0)
                done(true);
            else
                DatabaseManager.Shard.MoveItems(places, done, $"Vault places : {Interlocked.Increment(ref saveTogetherSequence)}");
        }

        /// <summary>Anything about this item - or this strongbox's own row and places - that is not in the database yet.</summary>
        private static bool Unwritten(WorldObject i) => !i.IsDestroyed && !i.SuppressShardPersistence
            && (i.ChangesDetected || i.SaveInProgress || IsUnwritten(i) || i is VaultPage { PlacesUnsaved: true } or VaultPage { PlacesSaving: > 0 });

        // ---- leaving memory --------------------------------------------------------------------------------------------------

        private static readonly HashSet<uint> LettingGo = new();
        private const int LetGoAtOnce = 25;
        private const double SweepSeconds = 15;
        private static bool sweepTimer;

        /// <summary>Caller holds Sync. Looks again as long as there are closed strongboxes in memory.</summary>
        private static void SweepLaterLocked()
        {
            if (sweepTimer)
                return;
            sweepTimer = true;
            var chain = new ActionChain();
            chain.AddDelaySeconds(SweepSeconds);
            chain.AddAction(WorldManager.ActionQueue, ActionType.Vault_Page, () =>
            {
                lock (Sync)
                {
                    sweepTimer = false;
                    SweepClosedPages(Time.GetUnixTime());
                    if (ClosedAt.Count > 0)
                        SweepLaterLocked();
                }
            });
            chain.EnqueueChain();
        }

        /// <summary>Is this strongbox in memory? If it is, it stays there for now: whoever asks is about to use that copy.</summary>
        private static bool StaysInMemory(uint pageId)
        {
            lock (Sync)
            {
                if (!Instances.ContainsKey(pageId))
                    return false;
                if (ClosedAt.TryGetValue(pageId, out var closed))
                    ClosedAt[pageId] = Math.Max(closed, Time.GetUnixTime() - KeepClosedPageSeconds + KeepAskedPageSeconds);
                return true;
            }
        }

        /// <summary>Strongboxes closed for KeepClosedPageSeconds leave memory, each once the database is seen to list what is in it.
        /// Caller holds Sync.</summary>
        private static void SweepClosedPages(double now)
        {
            var due = new List<(VaultPage Page, double Closed)>();
            foreach (var (id, closed) in ClosedAt.ToList())
            {
                if (now - closed <= KeepClosedPageSeconds)
                    continue;
                if (!Instances.TryGetValue(id, out var page) || page.IsOpen || IsOpenPageLocked(page))
                {
                    ClosedAt.Remove(id);
                    continue;
                }
                if (page.VaultAccount is long account && SortingAccounts.Contains((uint)account))
                    continue;
                if (due.Count < LetGoAtOnce && LettingGo.Add(id))
                    due.Add((page, closed));
            }
            if (due.Count == 0)
                return;
            Task.Run(() =>
            {
                Dictionary<uint, HashSet<uint>> rows = null;
                try
                {
                    var ids = due.Select(d => d.Page.Biota.Id).ToList();
                    using var ctx = new ShardDbContext();
                    rows = ctx.BiotaPropertiesIID.Where(r => r.Type == (ushort)PropertyInstanceId.Container && ids.Contains(r.Value))
                        .Select(r => new { r.ObjectId, r.Value }).ToList()
                        .GroupBy(r => r.Value).ToDictionary(g => g.Key, g => g.Select(r => r.ObjectId).ToHashSet());
                }
                catch (Exception e)
                {
                    log.Error($"[VAULT] the closed strongboxes could not be checked, they stay in memory: {e.Message}");
                }
                WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, () =>
                {
                    foreach (var (page, closed) in due)
                    {
                        lock (Sync)
                            LettingGo.Remove(page.Biota.Id);
                        if (rows != null)
                            LetGo(page, closed, rows.GetValueOrDefault(page.Biota.Id) ?? new HashSet<uint>());
                    }
                }));
            });
        }

        /// <summary><paramref name="rows"/>: the items the database lists in this strongbox. The same ones that are in it, with nothing left to
        /// write = it leaves memory. Else it stays, and what is missing there is written again.</summary>
        private static void LetGo(VaultPage page, double closed, HashSet<uint> rows)
        {
            var id = page.Biota.Id;
            lock (Sync)
            {
                // opened, or loaded for a move, since it was asked about
                if (!ClosedAt.TryGetValue(id, out var at) || at != closed || page.IsOpen || IsOpenPageLocked(page) || !Instances.TryGetValue(id, out var live) || live != page)
                    return;
            }
            var missing = page.Inventory.Values.Where(i => !rows.Contains(i.Guid.Full)).ToList();
            var gone = rows.Where(r => !page.Inventory.ContainsKey(new ObjectGuid(r))).ToList();
            var unwritten = page.Inventory.Values.Prepend(page).Any(Unwritten);
            if (page.InventoryLoaded && !unwritten && missing.Count == 0 && gone.Count == 0)
            {
                lock (Sync)
                {
                    // asked for again meanwhile (StaysInMemory, from a web or worker thread): it stays
                    if (!ClosedAt.TryGetValue(id, out var again) || again != closed || IsOpenPageLocked(page) || PendingOrderRows.ContainsKey(id))
                        return;
                    Instances.Remove(id);
                    ClosedAt.Remove(id);
                }
                // the next open reads the rows, not a copy of them from an earlier read
                if (DatabaseManager.Shard.BaseDatabase is ShardDatabaseWithCaching cache)
                    foreach (var item in page.Inventory.Values.Prepend(page))
                        cache.InvalidateBiotaCache(item.Biota.Id);
                return;
            }
            lock (Sync)
                ClosedAt[id] = Time.GetUnixTime();
            if (missing.Count > 0)
                log.Error($"[VAULT] page 0x{id:X8}: {missing.Count} item(s) in it are not listed in it by the database - written again, first 0x{missing[0].Guid.Full:X8}");
            if (page.InventoryLoaded && gone.Count > 0)
                log.Error($"[VAULT] page 0x{id:X8}: the database lists {gone.Count} item(s) that are not in it any more, first 0x{gone[0]:X8} - it stays in memory");
            foreach (var item in missing)
                item.ChangesDetected = true;
            SaveChangedItems(page, 20);
        }

        /// <summary>A strongbox whose items never finished loading (the read failed): the next open reads it again instead of waiting for
        /// this copy until a restart. Nothing was ever moved in or out of it - every move waits for its items.</summary>
        private static void ForgetUnloaded(VaultPage page)
        {
            lock (Sync)
            {
                if (page.InventoryLoaded || IsOpenPageLocked(page) || !Instances.TryGetValue(page.Biota.Id, out var live) || live != page)
                    return;
                Instances.Remove(page.Biota.Id);
                ClosedAt.Remove(page.Biota.Id);
            }
            log.Error($"[VAULT] page 0x{page.Biota.Id:X8} never loaded its items - the next use reads it again");
        }

        // ---- a character logs in ---------------------------------------------------------------------------------------------

        /// <summary>WorldManager.DoPlayerEnterWorld, before the character is made: the rows just read do not know of changes still to be written (the
        /// database failed, or is slow). An item of such a change is loaded as it is now if the character has it, and not at all if it is somewhere
        /// else by now; one that is in a strongbox in memory stays there - both copies would be real items otherwise.</summary>
        public static void LeaveStoredItems(uint accountId, uint characterId, PossessedBiotas possessed)
        {
            List<VaultPage> pages;
            List<WorldObject> changed;
            HashSet<uint> unwritten;   // one moment for both: a write may be done any time
            lock (Sync)
            {
                DropOldLateLocked();
                var late = WrittenLate.Values.Select(l => (l.Items, l.Removed)).ToList();
                unwritten = UnwrittenIds.Keys.Concat(late.SelectMany(l => l.Items.Select(i => i.Biota.Id).Append(l.Removed))).Where(i => i != 0).ToHashSet();
                pages = Instances.Values.Where(p => p.IsAttunedPage ? p.VaultCharacter == characterId : p.VaultAccount == accountId).ToList();
                changed = UnwrittenStacks.Values.Concat(late).SelectMany(u => u.Items).Where(i => i is not VaultPage && !i.IsDestroyed).DistinctBy(i => i.Guid).ToList();
            }
            if (unwritten.Count > 0)
            {
                var left = possessed.Inventory.RemoveAll(row => unwritten.Contains(row.Id)) + possessed.WieldedItems.RemoveAll(row => unwritten.Contains(row.Id));
                var kept = 0;
                foreach (var item in changed.Where(i => HolderOf(i)?.Guid.Full == characterId))
                {
                    ACE.Database.Models.Shard.Biota row;
                    item.BiotaDatabaseLock.EnterReadLock();
                    try { row = ACE.Database.Adapter.BiotaConverter.ConvertFromEntityBiota(item.Biota); }
                    finally { item.BiotaDatabaseLock.ExitReadLock(); }
                    (item.Wielder != null ? possessed.WieldedItems : possessed.Inventory).Add(row);
                    kept++;
                }
                if (left + kept > 0)
                    log.Warn($"[VAULT] character 0x{characterId:X8} logs in with storage changes still to be written: {left} row(s) not used, {kept} item(s) loaded as they are now");
            }
            foreach (var page in pages)
            {
                bool Stored(ACE.Database.Models.Shard.Biota row)
                {
                    if (row == null || !page.Inventory.TryGetValue(new ObjectGuid(row.Id), out var item))
                        return false;
                    log.Error($"[VAULT] {item.Name} 0x{row.Id:X8} is in page 0x{page.Biota.Id:X8} but its row still names character 0x{characterId:X8} - left in the strongbox, written again");
                    item.ChangesDetected = true;
                    return true;
                }
                if (possessed.Inventory.RemoveAll(Stored) + possessed.WieldedItems.RemoveAll(Stored) > 0)
                    SaveChangedItems(page, 20);
            }
        }

        private static Player HolderOf(WorldObject item)
        {
            for (var (holder, deep) = (item.Wielder ?? item.Container, 0); holder != null && deep < 3; holder = holder.Container, deep++)
                if (holder is Player player)
                    return player;
            return null;
        }

        /// <summary>The character is made: a change still to be written goes on with the objects it has now, not with those of the last login.</summary>
        public static void TakeOver(Player player)
        {
            lock (Sync)
            {
                // a sort asked for before the relog, waiting or under way, answers to the character now on
                foreach (var run in SortLine.Append(sortRunning))
                    if (run != null && run.AccountId == player.Account?.AccountId)
                    {
                        run.Player = player;
                        run.Name = player.Name;
                        run.GoneSince = 0;
                        WorldManager.EnqueueAction(new ActionEventDelegate(ActionType.Vault_Page, NextSort));
                    }
                DropOldLateLocked();
                foreach (var items in UnwrittenStacks.Values.Select(u => u.Items).Concat(WrittenLate.Values.Select(l => l.Items)))
                    for (var i = 0; i < items.Length; i++)
                        if (HolderOf(items[i]) is Player old && old != player && old.Guid == player.Guid
                            && player.FindObject(items[i].Guid, Player.SearchLocations.MyInventory | Player.SearchLocations.MyEquippedItems, out _, out _, out _) is WorldObject now)
                            items[i] = now;
            }
        }

        // ---- the server stops ------------------------------------------------------------------------------------------------

        /// <summary>ServerManager, when the world has stopped: everything in a strongbox that is not written yet, and the wait for it. (The
        /// world queue runs no more: no retry and no "closed" step comes after this.)</summary>
        public static void SaveAllAtShutdown()
        {
            try
            {
                SettleOrdersAtShutdown();   // order row writes ended, the newest places in memory and marked changed: written below
            }
            catch (Exception e)
            {
                log.Error($"[VAULT] server stop: the strongbox order could not be settled - the storage is written anyway: {e}");
            }
            List<VaultPage> pages;
            List<(WorldObject[] Items, uint Removed)> stacks;
            lock (Sync)
            {
                pages = Instances.Values.ToList();
                stacks = UnwrittenStacks.Values.ToList();
            }
            var chunks = pages.SelectMany(p => p.Inventory.Values.Prepend(p)).Where(i => !i.IsDestroyed && !i.SuppressShardPersistence && (i.ChangesDetected || i.SaveInProgress))
                .Distinct().Chunk(32).ToList();
            var places = pages.Where(p => p.PlacesUnsaved || p.PlacesSaving > 0).ToList();
            var written = new CountdownEvent(stacks.Count + chunks.Count + places.Count + 1);
            void Write(IReadOnlyList<WorldObject> items, uint removed, int tries = 0)
            {
                DatabaseManager.Shard.SaveBiotasTogether(() => WithOtherHalves(items, removed), saved =>
                    {
                        if (!saved && tries < 5)
                        {
                            Thread.Sleep(1000);   // (the save queue's own thread: the database gets a moment)
                            // one that can never be written does not hold up the others
                            if (tries == 1 && items.Count > 1 && removed == 0)
                            {
                                written.AddCount(items.Count - 1);
                                foreach (var item in items)
                                    Write(new[] { item }, 0, tries + 1);
                            }
                            else
                                Write(items, removed, tries + 1);
                            return;
                        }
                        if (!saved)
                            log.Error($"[VAULT] storage changes could not be written at the server stop: {string.Join(", ", items.Select(i => $"{i.Name} 0x{i.Guid.Full:X8}"))}");
                        written.Signal();
                    }, $"Vault stop : {Interlocked.Increment(ref saveTogetherSequence)}");
            }
            foreach (var (items, removed) in stacks)
                Write(items, removed);
            foreach (var chunk in chunks)
                Write(chunk, 0);
            void Places(VaultPage page, int tries = 0)
            {
                SavePlaces(page, saved =>
                {
                    if (!saved && tries < 5)
                    {
                        Thread.Sleep(1000);
                        Places(page, tries + 1);
                        return;
                    }
                    if (!saved)
                        log.Error($"[VAULT] the order of the items in page 0x{page.Biota.Id:X8} could not be written at the server stop");
                    written.Signal();
                });
            }
            foreach (var page in places)
                Places(page);
            Write(Array.Empty<WorldObject>(), 0);   // last in the queue: every save asked for before it has run
            log.Info($"[VAULT] server stop: {chunks.Sum(c => c.Length)} change(s) in {pages.Count} strongbox(es) to write");
            // until every one is written: the stop never ends in the middle of a storage write (CodeRabbit #699). Each one answers - its
            // retries end after a few tries - so this does not hang a stop that the server's own queue wait would not hang too
            var waited = 0;
            while (!written.Wait(TimeSpan.FromMinutes(1)))
                log.Error($"[VAULT] server stop: {written.CurrentCount} storage write(s) still under way after {++waited} minute(s) - waiting for them");
        }
    }
}
