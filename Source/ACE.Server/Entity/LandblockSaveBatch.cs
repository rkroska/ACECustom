using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;

using log4net;

using ACE.Entity.Models;
using ACE.Server.WorldObjects;

namespace ACE.Server.Entity
{
    /// <summary>
    /// One landblock bulk save: which objects go into it, and what happens to their ChangesDetected / SaveInProgress flags.
    /// <para />
    /// ChangesDetected is cleared when a changed object is collected (it was set by every change since the last save, and this
    /// save reads the live biota at write time, so it carries all of them). A change made after collection raises the flag again
    /// through the property setters and is saved by the next batch. If the batch fails, <see cref="RestoreChangesDetected"/>
    /// raises the flag again so the object is retried. Before 2026-12 the flag was never cleared here, so every object dirtied
    /// once was written again every 5 minutes until its landblock unloaded.
    /// <para />
    /// Threads: <see cref="Collect"/> runs in the landblock tick phase; <see cref="Resolve"/> runs in the world ActionQueue
    /// phase. The two phases never overlap. The database thread only reads the biotas under their read locks.
    /// <para />
    /// Two kinds of member: changed objects (<see cref="Objects"/>) hold SaveInProgress until the batch ends and get their flag
    /// back if it fails. Idle objects (<see cref="Idle"/>: the hourly full re-save, and the one-cycle recheck) are only written:
    /// they hold no flag, so an individual save of one (a stack split in a chest) is never rejected because of this batch.
    /// </summary>
    internal sealed class LandblockSaveBatch
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>A landblock writes every persisted object it owns, flagged or not, at least this often (staggered per landblock).</summary>
        internal static readonly TimeSpan FullResaveInterval = TimeSpan.FromHours(1);

        /// <summary>Unload and DestroyAllNonPlayerObjects write every persisted object only if the landblock has gone this long without a full pass (a landblock that was just loaded holds exactly what the database holds, so only its changes need writing).</summary>
        internal static readonly TimeSpan UnloadFullResaveMinAge = TimeSpan.FromMinutes(15);

        private static long sequence;

        /// <summary>The biotas to write: <see cref="Objects"/> then <see cref="Idle"/>, in collection order.</summary>
        public Collection<(Biota biota, ReaderWriterLockSlim rwLock)> Biotas { get; } = new();

        /// <summary>Changed objects: SaveInProgress raised, ChangesDetected cleared by this batch.</summary>
        public List<WorldObject> Objects { get; } = new();

        /// <summary>Unchanged objects written anyway (full re-save, recheck): no flag is held or changed.</summary>
        public List<WorldObject> Idle { get; } = new();

        /// <summary>Every object in the batch.</summary>
        public IEnumerable<WorldObject> All => Objects.Concat(Idle);

        public bool IsFullResave { get; }

        /// <summary>True when collecting threw: the batch is empty and nothing was queued (see <see cref="Collect"/>).</summary>
        public bool CollectFailed { get; private set; }

        /// <summary>Objects whose own collection threw: left out of the batch with their flag raised so a later cycle retries them; the rest of the batch is unaffected.</summary>
        public List<WorldObject> FailedObjects { get; } = new();

        /// <summary>The batch is complete only if nothing failed to collect.</summary>
        public bool HasFailures => CollectFailed || FailedObjects.Count > 0;

        // Saves that were queued for a landblock and have not yet reported back, by landblock (raw id and variation). A landblock that
        // loads while one is pending reads rows from the database that the pending save is about to replace (a reload reads the rows
        // directly, not through the save queue), so it must not write unflagged objects from memory (see Landblock.loadedWhileSavePending).
        private static readonly Dictionary<string, int> pendingSaves = new();

        internal static string PendingId(uint landblockRaw, int? variation) => $"{landblockRaw}:{variation}";

        /// <summary>True while a save queued for this landblock, by any instance of it, has not finished.</summary>
        internal static bool HasPendingSave(uint landblockRaw, int? variation)
        {
            lock (pendingSaves)
                return pendingSaves.TryGetValue(PendingId(landblockRaw, variation), out var n) && n > 0;
        }

        /// <summary>
        /// A landblock instance that loads while its own bulk save is pending, or while the shard save queue holds any backlog (an
        /// individual item save of this landblock may be waiting in it), may have read rows that are about to be replaced, so it never
        /// writes unflagged objects from memory.
        /// </summary>
        internal static bool ShouldLatchAtLoad(bool ownBulkSavePending, int shardQueueCount) => ownBulkSavePending || shardQueueCount > 0;

        /// <summary>
        /// Keeps a freshly loaded landblock from writing unflagged objects from memory while writes queued BEFORE its load may still land
        /// (it read rows those writes are about to replace). It lifts as soon as a marker queued behind them has run: the shard queue is
        /// strictly ordered, so then everything that was pending at load has been written. If the marker cannot be queued the latch
        /// stays on for the life of the instance (the safe side).
        /// </summary>
        internal sealed class ReloadLatch
        {
            private int markers;
            private volatile bool stuck;

            public bool Active => stuck || Volatile.Read(ref markers) > 0;

            /// <summary>A marker is about to be queued behind the pending writes.</summary>
            public void Begin() => Interlocked.Increment(ref markers);

            /// <summary>The marker ran (or its queueing failed and the latch must hold): lift one hold.</summary>
            public void End(bool queuedOk)
            {
                if (!queuedOk)
                    stuck = true;
                Interlocked.Decrement(ref markers);
            }
        }

        private string pendingId;

        private void CountPending(string id)
        {
            pendingId = id;
            lock (pendingSaves)
                pendingSaves[id] = pendingSaves.TryGetValue(id, out var n) ? n + 1 : 1;
        }

        private void UncountPending()
        {
            var id = pendingId;
            if (id == null)
                return;

            pendingId = null;
            lock (pendingSaves)
            {
                if (pendingSaves.TryGetValue(id, out var n) && n > 1)
                    pendingSaves[id] = n - 1;
                else
                    pendingSaves.Remove(id);
            }
        }

        public LandblockSaveBatch(bool isFullResave) { IsFullResave = isFullResave; }

        /// <summary>
        /// The queue key of one batch. The queue replaces a queued task that has the same key and never runs the replaced
        /// task's callback, which would leave SaveInProgress raised on its objects and (now) their dirty flags cleared
        /// with nothing written. So every batch gets a key of its own: <c>SaveDB:Landblock:{raw}[:v{variation}]:{s|f}{n}</c>
        /// (s = changed objects only, f = full re-save, n = a running number), and its watchdog task adds <c>:w</c>.
        /// </summary>
        internal static string BuildKey(uint landblockRaw, int? variation, bool full)
        {
            var seq = Interlocked.Increment(ref sequence);
            return $"SaveDB:Landblock:{landblockRaw}{(variation.HasValue ? $":v{variation.Value}" : string.Empty)}:{(full ? "f" : "s")}{seq}";
        }

        /// <summary>
        /// Whether this save is a full re-save. The hourly pass (<paramref name="nextFull"/>, staggered per landblock) always is.
        /// Unload and DestroyAllNonPlayerObjects (<paramref name="forced"/>) are only if the last full pass is old enough.
        /// </summary>
        internal static bool ShouldFullResave(bool forced, DateTime lastFull, DateTime nextFull, DateTime now)
        {
            return now >= nextFull || (forced && now - lastFull >= UnloadFullResaveMinAge);
        }

        /// <summary>Whether a landblock-owned object belongs in a batch.</summary>
        /// <param name="recheck">objects the previous successful batch wrote while they were changed (see <see cref="Collect"/>)</param>
        internal static bool ShouldCollect(WorldObject wo, bool fullResave, ISet<WorldObject> recheck = null)
        {
            // SuppressShardPersistence: an ephemeral object never gets a row, even when it sits inside a persisted container.
            if (wo.IsDestroyed || wo.SaveInProgress || wo.SuppressShardPersistence)
                return false;

            if (wo.ChangesDetected)
                return true;

            // Full re-save / recheck: an unflagged object is written only if it already has a row (or has been sent to be written). An
            // object that was never saved and never changed (a regenerated chest item, a spawn) must not get a row from a safety net.
            return (fullResave || (recheck != null && recheck.Contains(wo))) && wo.BiotaOriginatedFromOrHasBeenSavedToDatabase();
        }

        /// <summary>
        /// The persist filter the periodic save always used. IsDynamicThatShouldPersistToShard lets a generator-linked dynamic object
        /// through only while ChangesDetected is raised, and this batch now lowers it, so a container of that kind that already has a
        /// row would drop out and its items' changes would never be reached. A container that has a row stays eligible.
        /// </summary>
        internal static bool IsPersistable(WorldObject wo)
        {
            if (wo.IsStaticThatShouldPersistToShard() || wo.IsDynamicThatShouldPersistToShard())
                return true;

            return wo is Container && !wo.IsDestroyed && !wo.SuppressShardPersistence && wo.Guid.IsDynamic()
                && wo.BiotaOriginatedFromOrHasBeenSavedToDatabase();
        }

        /// <summary>
        /// Walks the landblock's objects with the same rules the periodic save always used: the object must be a persistable
        /// static or dynamic, and every container is searched for flagged items. A full re-save also takes unflagged objects
        /// (see <see cref="ShouldCollect"/>).
        /// <para />
        /// <paramref name="recheck"/> is the set of objects the previous batch wrote while they were changed and reported success.
        /// They are written once more, even if nothing changed since. The database layer reports success for a write it skipped
        /// on a concurrency conflict (ShardDatabase.DoSaveBiota), and this batch cleared the flag when it collected them, so
        /// without the second write such a change would wait for the hourly pass. Cost: a changed object is written twice.
        /// <para />
        /// If anything throws part-way, the objects already collected are released and their flags restored, no save is queued,
        /// and the next cycle collects them again. The returned batch is then empty.
        /// </summary>
        public static LandblockSaveBatch Collect(IEnumerable<WorldObject> worldObjects, bool fullResave, ISet<WorldObject> recheck = null)
        {
            var batch = new LandblockSaveBatch(fullResave);

            try
            {
                foreach (var wo in worldObjects)
                {
                    // Skip objects that don't need persistence entirely
                    if (!IsPersistable(wo))
                        continue;

                    // Early exit optimization: skip objects with no changes and no inventory
                    if (!fullResave && !wo.ChangesDetected && wo is not Container && (recheck == null || !recheck.Contains(wo)))
                        continue;

                    batch.Add(wo, recheck);
                }
            }
            catch (Exception ex)
            {
                log.Error($"[LANDBLOCK SAVE] Collecting a bulk save threw after {batch.Biotas.Count} object(s); they are released with their changes restored and nothing is queued this cycle: {ex}");
                batch.Resolve(false);
                batch.CollectFailed = true;
                batch.Biotas.Clear();
                batch.Objects.Clear();
                batch.Idle.Clear();
                batch.FailedObjects.Clear();
            }

            return batch;
        }

        private void Add(WorldObject wo, ISet<WorldObject> recheck)
        {
            if (ShouldCollect(wo, IsFullResave, recheck))
            {
                var changed = wo.ChangesDetected;

                var collected = true;

                try
                {
                    wo.SaveBiotaToDatabase(false);
                }
                catch (Exception ex)
                {
                    // One bad object must not stop the rest of the landblock from saving. ShouldCollect saw SaveInProgress down, so any
                    // raised flag is this call's. The object stays (or becomes) dirty, so the next cycle retries it.
                    collected = false;
                    wo.SaveInProgress = false;
                    wo.SaveStartTime = DateTime.MinValue;
                    wo.ChangesDetected = true;
                    FailedObjects.Add(wo);
                    log.Error($"[LANDBLOCK SAVE] Collecting 0x{wo.Guid.Full:X8} ({wo.Name}) for a bulk save threw; it is left out of this save and stays flagged for retry: {ex}");
                }

                if (collected)
                {
                    if (changed)
                    {
                        wo.ChangesDetected = false;
                        Objects.Add(wo);
                    }
                    else
                    {
                        // nothing to retry if this write fails, and no reason to hold other saves of it out meanwhile
                        wo.SaveInProgress = false;
                        wo.SaveStartTime = DateTime.MinValue;
                        Idle.Add(wo);
                    }

                    Biotas.Add((wo.Biota, wo.BiotaDatabaseLock));
                }
            }

            // Only recurse into containers - most objects don't have inventory
            if (wo is Container container)
            {
                if (container.Inventory.Count == 0)
                    return;

                foreach (var item in container.Inventory.Values)
                    Add(item, recheck);
            }
        }

        /// <summary>Where a batch's save goes: the shard queue's SaveBiotasInParallel (callback gets the result), or a fake in a test.</summary>
        internal delegate void SaveQueue(IEnumerable<(Biota biota, ReaderWriterLockSlim rwLock)> biotas, Action<bool> callback, string key);

        /// <summary>
        /// Queues the batch and, right behind it, an empty watchdog batch. The shard queue runs one task at a time in order, and an
        /// exception inside a task is swallowed without running its callback (the database down, a bad row). If the real batch never
        /// reports back, the watchdog's callback ends it as failed; after a normal report it finds the batch resolved and does nothing.
        /// </summary>
        /// <param name="onWorldThread">runs an action in the world ActionQueue (flags change there only)</param>
        /// <param name="afterResolve">runs on the world thread, once, when the batch ends: (result, fromWatchdog)</param>
        /// <param name="landblockPendingId">the landblock's <see cref="PendingId"/>: counted as having a save pending until the batch ends, null for none</param>
        public void Submit(string key, SaveQueue queue, Action<Action> onWorldThread, Action<bool, bool> afterResolve, string landblockPendingId = null)
        {
            if (landblockPendingId != null)
                CountPending(landblockPendingId);

            void Finish(bool result, bool fromWatchdog)
            {
                onWorldThread(() =>
                {
                    if (!Resolve(result))
                        return;

                    afterResolve(result, fromWatchdog);
                });
            }

            queue(Biotas, result => Finish(result, false), key);
            queue(Array.Empty<(Biota biota, ReaderWriterLockSlim rwLock)>(), _ => Finish(false, true), key + ":w");
        }

        private bool resolved;

        /// <summary>
        /// Ends the batch exactly once, world thread only: releases SaveInProgress and, when the save did not write, raises the
        /// flags again. The save callback and the watchdog callback both come here; the second one is a no-op. Returns false when
        /// the batch was already resolved.
        /// </summary>
        public bool Resolve(bool success)
        {
            if (resolved)
                return false;

            resolved = true;
            UncountPending();
            ClearSaveInProgress();
            if (!success)
                RestoreChangesDetected();
            return true;
        }

        /// <summary>Releases SaveInProgress on every changed object of the batch. World thread, from the save callback.</summary>
        public void ClearSaveInProgress()
        {
            foreach (var wo in Objects)
            {
                if (!wo.IsDestroyed)
                {
                    wo.SaveInProgress = false;
                    wo.SaveStartTime = DateTime.MinValue;
                }
            }
        }

        /// <summary>
        /// The batch did not write: raise ChangesDetected again so the next batch retries. A destroyed object is left alone: its
        /// row is being removed, and a raised flag could save it back. World thread, from the save callback.
        /// </summary>
        public void RestoreChangesDetected()
        {
            foreach (var wo in Objects)
            {
                if (!wo.IsDestroyed)
                    wo.ChangesDetected = true;
            }
        }

        /// <summary>The unchanged objects this batch wrote (a failed recheck is retried), or null if there are none.</summary>
        public HashSet<WorldObject> IdleSet()
        {
            var live = Idle.Where(o => !o.IsDestroyed).ToList();
            return live.Count == 0 ? null : new HashSet<WorldObject>(live);
        }

        /// <summary>The union of two recheck sets (either may be null); null when both are.</summary>
        internal static HashSet<WorldObject> Merge(HashSet<WorldObject> a, HashSet<WorldObject> b)
        {
            if (a == null) return b;
            if (b == null) return a;
            var merged = new HashSet<WorldObject>(a);
            merged.UnionWith(b);
            return merged;
        }

        /// <summary>The changed objects to write once more next cycle (see <see cref="Collect"/>), or null if there are none.</summary>
        public HashSet<WorldObject> RecheckSet()
        {
            var live = Objects.Where(o => !o.IsDestroyed).ToList();
            return live.Count == 0 ? null : new HashSet<WorldObject>(live);
        }
    }
}
