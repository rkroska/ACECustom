using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;

using ACE.Entity.Models;
using ACE.Server.WorldObjects;

namespace ACE.Server.Entity
{
    /// <summary>
    /// One landblock bulk save: which objects go into it, and what happens to their ChangesDetected / SaveInProgress flags.
    /// <para />
    /// ChangesDetected is cleared on the world thread when an object is collected (it was set by every change since the
    /// last save, and this save reads the live biota at write time, so it carries all of them). A change made after
    /// collection raises the flag again through the property setters and is saved by the next batch. If the batch fails,
    /// <see cref="RestoreChangesDetected"/> raises the flag again so the object is retried. Before 2026-12 the flag was
    /// never cleared here, so every object dirtied once was written again every 5 minutes until its landblock unloaded.
    /// <para />
    /// All flag changes happen on the world thread (collection in the landblock tick, the two finish methods in the
    /// world ActionQueue). The database thread only reads the biotas under their read locks.
    /// </summary>
    internal sealed class LandblockSaveBatch
    {
        /// <summary>A landblock writes every persisted object it owns, flagged or not, at least this often (staggered per landblock).</summary>
        internal static readonly TimeSpan FullResaveInterval = TimeSpan.FromHours(1);

        private static long sequence;

        /// <summary>The biotas to write, the same set as <see cref="Objects"/>, in the same order.</summary>
        public Collection<(Biota biota, ReaderWriterLockSlim rwLock)> Biotas { get; } = new();

        /// <summary>The objects whose flags this batch owns (SaveInProgress raised, ChangesDetected cleared).</summary>
        public List<WorldObject> Objects { get; } = new();

        public bool IsFullResave { get; }

        public LandblockSaveBatch(bool isFullResave) { IsFullResave = isFullResave; }

        /// <summary>
        /// The queue key of one batch. The queue replaces a queued task that has the same key and never runs the replaced
        /// task's callback, which would leave SaveInProgress raised on its objects and (now) their dirty flags cleared
        /// with nothing written. So every batch gets a key of its own; the number goes after the id and any variation so the
        /// "SaveDB:Landblock:" prefix that tools match on is unchanged.
        /// </summary>
        internal static string BuildKey(uint landblockRaw, int? variation, bool full)
        {
            var seq = Interlocked.Increment(ref sequence);
            return $"SaveDB:Landblock:{landblockRaw}{(variation.HasValue ? $":v{variation.Value}" : string.Empty)}:{(full ? "f" : "s")}{seq}";
        }

        /// <summary>Whether a landblock-owned object belongs in a batch.</summary>
        internal static bool ShouldCollect(WorldObject wo, bool fullResave)
        {
            // SuppressShardPersistence: an ephemeral object never gets a row, even when it sits inside a persisted container.
            if (wo.IsDestroyed || wo.SaveInProgress || wo.SuppressShardPersistence)
                return false;

            if (wo.ChangesDetected)
                return true;

            // Full re-save: an unflagged object is written only if it already has a row (or has been sent to be written). An object
            // that was never saved and never changed (a regenerated chest item, a spawn) must not get a row from a safety net.
            return fullResave && wo.BiotaOriginatedFromOrHasBeenSavedToDatabase();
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
        /// (see <see cref="ShouldCollect"/>). World thread only.
        /// </summary>
        public static LandblockSaveBatch Collect(IEnumerable<WorldObject> worldObjects, bool fullResave)
        {
            var batch = new LandblockSaveBatch(fullResave);

            foreach (var wo in worldObjects)
            {
                // Skip objects that don't need persistence entirely
                if (!IsPersistable(wo))
                    continue;

                // Early exit optimization: skip objects with no changes and no inventory
                if (!fullResave && !wo.ChangesDetected && wo is not Container)
                    continue;

                batch.Add(wo);
            }

            return batch;
        }

        private void Add(WorldObject wo)
        {
            if (ShouldCollect(wo, IsFullResave))
            {
                wo.SaveBiotaToDatabase(false);
                wo.ChangesDetected = false;
                Biotas.Add((wo.Biota, wo.BiotaDatabaseLock));
                Objects.Add(wo);
            }

            // Only recurse into containers - most objects don't have inventory
            if (wo is Container container)
            {
                if (container.Inventory.Count == 0)
                    return;

                foreach (var item in container.Inventory.Values)
                    Add(item);
            }
        }

        private bool resolved;

        /// <summary>
        /// Ends the batch exactly once, world thread only: releases SaveInProgress and, when the save did not write, raises the
        /// flags again. The save callback and the watchdog callback (queued right behind the batch, for a batch whose task threw so
        /// its own callback never ran) both come here; the second one is a no-op. Returns false when the batch was already resolved.
        /// </summary>
        public bool Resolve(bool success)
        {
            if (resolved)
                return false;

            resolved = true;
            ClearSaveInProgress();
            if (!success)
                RestoreChangesDetected();
            return true;
        }

        /// <summary>Releases SaveInProgress on every object of the batch. World thread, from the save callback.</summary>
        public void ClearSaveInProgress()
        {
            foreach (var wo in Objects)
            {
                if (!wo.IsDestroyed)
                    wo.SaveInProgress = false;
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
    }
}
