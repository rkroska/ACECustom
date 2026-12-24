using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;

using ACE.Database.Entity;
using ACE.Database.Models.Shard;
using ACE.Entity;

namespace ACE.Database
{
    public class ShardDatabaseWithCaching : ShardDatabase
    {
        public TimeSpan PlayerBiotaRetentionTime { get; set; }
        public TimeSpan NonPlayerBiotaRetentionTime { get; set; }

        public ShardDatabaseWithCaching(TimeSpan playerBiotaRetentionTime, TimeSpan nonPlayerBiotaRetentionTime)
        {
            PlayerBiotaRetentionTime = playerBiotaRetentionTime;
            NonPlayerBiotaRetentionTime = nonPlayerBiotaRetentionTime;
        }


        private class CacheObject<T>
        {
            public DateTime LastSeen;
            public T CachedObject;
        }

        private readonly object biotaCacheMutex = new object();

        private readonly Dictionary<uint, CacheObject<Biota>> biotaCache = new Dictionary<uint, CacheObject<Biota>>();

        private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromMinutes(1);

        private DateTime lastMaintenanceInterval;

        // Invalidations by biota id (2026-12-05, CodeRabbit on PR #668): a read that began before its id was invalidated - by a
        // save, a removal or a stack fold - must not put its older copy into the cache when it ends, or the next read of that id
        // returns the old copy. Each invalidation stamps its id with the next generation; a read notes the generation it began
        // at and is cached only if its id has not been stamped since. Stamps older than InvalidationMemory are dropped at
        // maintenance: no read takes that long. All of it under biotaCacheMutex.
        private long cacheGeneration;

        private readonly Dictionary<uint, (long Generation, DateTime At)> invalidations = new Dictionary<uint, (long Generation, DateTime At)>();

        private static readonly TimeSpan InvalidationMemory = TimeSpan.FromMinutes(10);

        /// <summary>
        /// Make sure this is called from within a lock(biotaCacheMutex)
        /// </summary>
        private void TryPerformMaintenance()
        {
            if (lastMaintenanceInterval + MaintenanceInterval > DateTime.UtcNow)
                return;

            var removals = new Collection<uint>();

            foreach (var kvp in biotaCache)
            {
                if (kvp.Value == null || kvp.Value.CachedObject == null)
                {
                    removals.Add(kvp.Key);
                    continue;
                }

                if (ObjectGuid.IsPlayer(kvp.Key))
                {
                    if (kvp.Value.LastSeen + PlayerBiotaRetentionTime < DateTime.UtcNow)
                        removals.Add(kvp.Key);
                }
                else
                {
                    if (kvp.Value.LastSeen + NonPlayerBiotaRetentionTime < DateTime.UtcNow)
                        removals.Add(kvp.Key);
                }
            }

            foreach (var removal in removals)
                biotaCache.Remove(removal);

            if (invalidations.Count > 0)
            {
                var forgetBefore = DateTime.UtcNow - InvalidationMemory;
                var forgotten = invalidations.Where(kvp => kvp.Value.At < forgetBefore).Select(kvp => kvp.Key).ToList();
                foreach (var id in forgotten)
                    invalidations.Remove(id);
            }

            lastMaintenanceInterval = DateTime.UtcNow;
        }

        /// <summary>
        /// Caches <paramref name="biota"/>, read from the database by a read that began at generation
        /// <paramref name="readBegan"/> - unless its id was invalidated since: then this copy may be older than the database.
        /// </summary>
        private void TryAddToCache(Biota biota, long readBegan)
        {
            lock (biotaCacheMutex)
            {
                if (invalidations.TryGetValue(biota.Id, out var stamp) && stamp.Generation > readBegan)
                    return;

                if (ObjectGuid.IsPlayer(biota.Id))
                {
                    if (PlayerBiotaRetentionTime > TimeSpan.Zero)
                        biotaCache[biota.Id] = new CacheObject<Biota> {LastSeen = DateTime.UtcNow, CachedObject = biota};
                }
                else if (NonPlayerBiotaRetentionTime > TimeSpan.Zero)
                    biotaCache[biota.Id] = new CacheObject<Biota> {LastSeen = DateTime.UtcNow, CachedObject = biota};
            }
        }

        public List<uint> GetBiotaCacheKeys()
        {
            lock (biotaCacheMutex)
                return biotaCache.Keys.ToList();
        }


        public override Biota GetBiota(ShardDbContext context, uint id, bool skipCache = false)
        {
            long readBegan;

            lock (biotaCacheMutex)
            {
                TryPerformMaintenance();

                if (biotaCache.TryGetValue(id, out var cachedBiota))
                {
                    cachedBiota.LastSeen = DateTime.UtcNow;
                    return cachedBiota.CachedObject;
                }

                readBegan = cacheGeneration;
            }

            var biota = base.GetBiota(context, id);

            if (biota != null && !skipCache)
                TryAddToCache(biota, readBegan);

            return biota;
        }

        public override Biota GetBiota(uint id, bool skipCache = false)
        {
            if (ObjectGuid.IsPlayer(id))
            {
                if (PlayerBiotaRetentionTime > TimeSpan.Zero)
                {
                    using (var context = new ShardDbContext())
                    {
                        var biota = GetBiota(context, id, skipCache); // This will add the result into the caches
                        return biota;
                    }
                }
            }
            else if (NonPlayerBiotaRetentionTime > TimeSpan.Zero)
            {
                using (var context = new ShardDbContext())
                {
                    var biota = GetBiota(context, id, skipCache); // This will add the result into the caches
                    return biota;
                }
            }

            return base.GetBiota(id, skipCache);
        }

        // Caller is responsible for holding this `rwLock` the entire time the biota is being read from
        // or written back to the shard database. It keeps the world-thread mutations (inventory updates,
        // physics ticks, etc.) from racing with the serialization work done here so we don't stamp over
        // in-flight changes or capture a half-mutated object graph.
        public override bool SaveBiota(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim rwLock)
        {
            CacheObject<Biota> cachedBiota;

            lock (biotaCacheMutex)
                biotaCache.TryGetValue(biota.Id, out cachedBiota);

            if (cachedBiota != null)
            {
                cachedBiota.LastSeen = DateTime.UtcNow;

                using (var context = new ShardDbContext())
                {
                    var existingBiota = base.GetBiota(context, biota.Id);

                    bool hasBankedPyreals;
                    long bankedPyreals;

                    rwLock.EnterReadLock();
                    try
                    {
                        if (existingBiota == null)
                        {
                            existingBiota = ACE.Database.Adapter.BiotaConverter.ConvertFromEntityBiota(biota);
                            context.Biota.Add(existingBiota);
                        }
                        else
                        {
                            ACE.Database.Adapter.BiotaUpdater.UpdateDatabaseBiota(context, biota, existingBiota);
                        }

                        hasBankedPyreals = TryReadBankedPyreals(biota, out bankedPyreals);
                    }
                    finally
                    {
                        rwLock.ExitReadLock();
                    }

                    if (WrittenElsewhere?.Invoke(biota.Id) == true)
                        return true;

                    if (DoSaveBiota(context, existingBiota, out var persisted))
                    {
                        if (persisted && hasBankedPyreals)
                            NotifyBankedPyrealsSaved(biota.Id, bankedPyreals);

                        InvalidateBiotaCache(biota.Id);
                        return true;
                    }

                    return false;
                }
            }

            using (var context = new ShardDbContext())
            {
                var existingBiota = base.GetBiota(context, biota.Id);

                bool hasBankedPyreals;
                long bankedPyreals;

                rwLock.EnterReadLock();
                try
                {
                    if (existingBiota == null)
                    {
                        existingBiota = ACE.Database.Adapter.BiotaConverter.ConvertFromEntityBiota(biota);

                        context.Biota.Add(existingBiota);
                    }
                    else
                    {
                        ACE.Database.Adapter.BiotaUpdater.UpdateDatabaseBiota(context, biota, existingBiota);
                    }

                    hasBankedPyreals = TryReadBankedPyreals(biota, out bankedPyreals);
                }
                finally
                {
                    rwLock.ExitReadLock();
                }

                if (WrittenElsewhere?.Invoke(biota.Id) == true)
                    return true;

                if (DoSaveBiota(context, existingBiota, out var persisted))
                {
                    if (persisted && hasBankedPyreals)
                        NotifyBankedPyrealsSaved(biota.Id, bankedPyreals);

                    InvalidateBiotaCache(biota.Id);
                    return true;
                }

                return false;
            }
        }

        protected override Biota ReadBiotaRow(ShardDbContext context, uint id) => base.GetBiota(context, id);

        public override bool SaveBiotasTogether(Func<(IReadOnlyList<(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim rwLock)> biotas, IReadOnlyList<uint> removed, long version)> what)
        {
            var asked = new HashSet<uint>();

            try
            {
                return base.SaveBiotasTogether(() =>
                {
                    var (biotas, removed, version) = what();
                    asked.UnionWith(biotas.Select(b => b.biota.Id));
                    asked.UnionWith(removed);
                    return (biotas, removed, version);
                });
            }
            finally
            {
                foreach (var id in asked)
                    InvalidateBiotaCache(id);
            }
        }

        public override void MoveItems(IReadOnlyList<(uint item, uint container, int place)> moves)
        {
            try
            {
                base.MoveItems(moves);
            }
            finally
            {
                foreach (var (item, _, _) in moves)
                    InvalidateBiotaCache(item);
            }
        }

        public override bool SaveBiotasTogether(IReadOnlyList<(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim rwLock)> biotas)
        {
            if (!base.SaveBiotasTogether(biotas))
                return false;

            foreach (var (biota, _) in biotas)
                InvalidateBiotaCache(biota.Id);

            return true;
        }

        public override bool RemoveBiota(uint id)
        {
            InvalidateBiotaCache(id);
            var removed = base.RemoveBiota(id);
            InvalidateBiotaCache(id);   // and after: a read that began during the delete may have found the row still there
            return removed;
        }

        /// <summary>
        /// The cached copies are of the stacks as they were read, before the fold: a target read back from the cache would come
        /// back at its old size. Dropped whether or not the fold committed.
        /// </summary>
        public override bool FoldStacks(IReadOnlyList<StackFold> folds)
        {
            var folded = base.FoldStacks(folds);

            if (folds != null)
            {
                foreach (var fold in folds)
                {
                    if (fold == null)
                        continue;

                    InvalidateBiotaCache(fold.TargetId);
                    if (fold.Sources != null)
                    {
                        foreach (var source in fold.Sources)
                            InvalidateBiotaCache(source.Id);
                    }
                }
            }

            return folded;
        }

        /// <summary>
        /// Invalidates the biota cache for the specified ID without removing it from the database.
        /// This is useful when we're about to save new data and want to prevent stale cache from being used.
        /// </summary>
        public void InvalidateBiotaCache(uint id)
        {
            lock (biotaCacheMutex)
            {
                TryPerformMaintenance();

                biotaCache.Remove(id);
                invalidations[id] = (++cacheGeneration, DateTime.UtcNow);
            }
        }
    }
}
