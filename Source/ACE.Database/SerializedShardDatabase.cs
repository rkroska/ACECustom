using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

using log4net;

using ACE.Database.Entity;
using ACE.Database.Models.Shard;
using ACE.Entity.Enum;
using System.Diagnostics;
using System.Linq;

namespace ACE.Database
{
    public class SerializedShardDatabase
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        // Given a task, returns the string key that uniquely identifies it, or throws an exception if a string key does not exist.
        private static string GetUniqueTaskKey(Task t)
        {
            string key = t.AsyncState as string;
            if (string.IsNullOrEmpty(key))
            {
                throw new InvalidOperationException("UniqueQueue keying failed: Task.AsyncState must be a non-null, non-empty string.");
            }
            return key;
        }

        /// <summary>
        /// This is the base database that SerializedShardDatabase is a wrapper for.
        /// </summary>
        public readonly ShardDatabase BaseDatabase;

        protected readonly Stopwatch stopwatch = new Stopwatch();

        private readonly BlockingCollection<Task> _readOnlyQueue = new BlockingCollection<Task>();
        private readonly UniqueQueue<Task, string> _uniqueQueue = new(t => GetUniqueTaskKey(t));
        private bool _workerThreadRunning = true;

        private Thread _workerThreadReadOnly;
        private Thread _workerThread;

        internal SerializedShardDatabase(ShardDatabase shardDatabase)
        {
            BaseDatabase = shardDatabase;
        }

        public void Start()
        {

            _workerThreadReadOnly = new Thread(DoReadOnlyWork)
            {
                Name = "Serialized Shard Database - Reading"
            };
            _workerThread = new Thread(DoSaves)
            {
                Name = "Serialized Shard Database - Character Saves"
            };

            _workerThreadReadOnly.Start();
            _workerThread.Start();
            stopwatch.Start();
        }

        public void Stop()
        {
            _workerThreadRunning = false;
            _readOnlyQueue.CompleteAdding();
            _workerThreadReadOnly.Join();
            _workerThread.Join();

            // Dispose collections to release sync primitives
            _readOnlyQueue.Dispose();
            _uniqueQueue.Dispose();
        }

        public List<string> QueueReport()
        {
            return _uniqueQueue.ToArray().Select(t => t.AsyncState as string ?? $"Task#{t.Id}").ToList();
        }

        public List<string> ReadOnlyQueueReport()
        {
            return _readOnlyQueue.Select(t => t.AsyncState as string ?? $"Task#{t.Id}").ToList();
        }

        private void DoReadOnlyWork()
        {
            // Block when empty (GetConsumingEnumerable) instead of spinning on TryTake + continue.
            try
            {
                foreach (var t in _readOnlyQueue.GetConsumingEnumerable())
                {
                    try
                    {
                        if (t == null)
                            continue;

                        t.Start();
                    }
                    catch (Exception e)
                    {
                        log.Error($"[DATABASE] DoReadOnlyWork task failed with exception: {e}");
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                // the _readOnlyQueue has been disposed, we're good
            }
        }
        private void DoSaves()
        {
            while (_workerThreadRunning || _uniqueQueue.Count > 0)
            {
                try
                {
                    if (_uniqueQueue.Count == 0)
                    {
                        Thread.Sleep(10); //thread sleep to avoid busy waiting
                        continue;
                    }
                    // Marks the worker as occupied from before the dequeue until the task has finished, so PendingWork never reads
                    // zero while a task is queued OR running (QueueCount alone drops to zero the moment the running task is dequeued).
                    Volatile.Write(ref _workerBusy, 1);
                    Interlocked.Increment(ref _stateVersion);
                    Task t = _uniqueQueue.Dequeue();

                    try
                    {
                        if (t == null)
                        {
                            continue; // no task to process, continue
                        }
                        stopwatch.Restart();
                        t.Start();

                        t.Wait();


                        if (stopwatch.ElapsedMilliseconds >= 5000)
                        {
                            log.Error(
                                $"Task: {t.AsyncState as string ?? $"Task#{t.Id}"} taken {stopwatch.ElapsedMilliseconds}ms, queue: {_uniqueQueue.Count}");
                        }
                    }
                    catch (Exception ex)
                    {
                        log.Error($"[DATABASE] DoCharacterSaves task failed with exception: {ex}");
                        // perhaps add failure callbacks?
                        // swallow for now.  can't block other db work because 1 fails.
                    }

                }
                catch (ObjectDisposedException)
                {
                    // the _uniqueQueue has been disposed, we're good
                    break;
                }
                catch (InvalidOperationException)
                {
                    // _uniqueQueue is empty and CompleteForAdding has been called -- we're done here
                    if (!_workerThreadRunning)
                    {
                        log.Info("[DATABASE] DoSaves: No more tasks to process, exiting.");
                        break;
                    }
                    else
                    {
                        log.Warn("[DATABASE] DoSaves: Queue is empty but worker thread is still running.");
                        continue; // keep waiting for more tasks
                    }
                }
                catch (NullReferenceException)
                {
                    break;
                }
                finally
                {
                    Volatile.Write(ref _workerBusy, 0);
                    Interlocked.Increment(ref _stateVersion);
                }
            }
        }

        private int _workerBusy;
        private long _stateVersion;


        public int QueueCount => _uniqueQueue.Count;

        /// <summary>Queued tasks plus the one the worker is running right now (QueueCount does not include the running task).</summary>
        public int PendingWork
        {
            get
            {
                // The worker raises busy BEFORE it dequeues and lowers it only after the task ends, and bumps _stateVersion at both
                // changes. A reading counts only if the version did not move while busy and the queue count were read: then busy
                // was steady and the count is a true snapshot (a running task can queue more work and finish between two reads,
                // which would otherwise make both look empty). Enqueues only raise the count, so they cannot hide work.
                for (var attempt = 0; attempt < 1000; attempt++)
                {
                    var before = Interlocked.Read(ref _stateVersion);
                    var busy = Volatile.Read(ref _workerBusy);
                    var queued = _uniqueQueue.Count;
                    if (Interlocked.Read(ref _stateVersion) == before)
                        return queued + busy;
                }

                // the worker kept changing state under every attempt: it is working, so report work pending
                return Math.Max(1, _uniqueQueue.Count);
            }
        }

        public void GetCurrentQueueWaitTime(Action<TimeSpan> callback)
        {
            var initialCallTime = DateTime.UtcNow;
            // Use unique key per request to prevent callback dropping
            var taskId = $"GetCurrentQueueWaitTime:{initialCallTime.Ticks}";

            _uniqueQueue.Enqueue(new Task((x) =>
            {
                callback?.Invoke(DateTime.UtcNow - initialCallTime);
            }, taskId));
        }


        /// <summary>
        /// Will return uint.MaxValue if no records were found within the range provided.
        /// </summary>
        public void GetMaxGuidFoundInRange(uint min, uint max, Action<uint> callback)
        {
            _readOnlyQueue.Add(new Task((x) =>
            {
                var result = BaseDatabase.GetMaxGuidFoundInRange(min, max);
                callback?.Invoke(result);
            }, "GetMaxGuidFoundInRange: " + min));
        }

        /// <summary>
        /// This will return available id's, in the form of sequence gaps starting from min.<para />
        /// If a gap is just 1 value wide, then both start and end will be the same number.
        /// </summary>
        public void GetSequenceGaps(uint min, uint limitAvailableIDsReturned, Action<List<(uint start, uint end)>> callback)
        {
            _readOnlyQueue.Add(new Task((x) =>
            {
                var result = BaseDatabase.GetSequenceGaps(min, limitAvailableIDsReturned);
                callback?.Invoke(result);
            }, "GetSequenceGaps: " + min));
        }


        public void SaveBiota(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim rwLock, Action<bool> callback)
        {
            _uniqueQueue.Enqueue(new Task((x) =>
            {
                // A save that throws still reports failure: callers clear their save-in-progress state and retry in the
                // callback (OfflinePlayer, PlayerManager.SaveOfflinePlayerNow), so skipping it would leave the character
                // marked as saving and never saved again.
                bool result;
                try
                {
                    result = BaseDatabase.SaveBiota(biota, rwLock);
                }
                catch (Exception ex)
                {
                    log.Error($"[DATABASE] SaveBiota failed for biota 0x{biota.Id:X8}: {ex}");
                    result = false;
                }

                callback?.Invoke(result);
            }, "SaveBiota: " + biota.Id));
        }


        internal const int SaveTogetherAttempts = 3;
        private long saveTogetherSequence;

        /// <summary>
        /// Queues <see cref="ShardDatabase.SaveBiotasTogether"/>. A failed save is tried again for all of them at once, before
        /// the saves queued behind it. Every call has its own queue key: a pending save is never
        /// replaced by a later one, so its callback always runs, with false only when every attempt failed.
        /// </summary>
        public void SaveBiotasTogether(IReadOnlyList<(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim rwLock)> biotas, Action<bool> callback)
        {
            _uniqueQueue.Enqueue(new Task((x) =>
            {
                var result = false;
                for (var attempt = 1; !result && attempt <= SaveTogetherAttempts; attempt++)
                {
                    // a save that throws still reports failure, as in SaveBiota
                    try
                    {
                        result = BaseDatabase.SaveBiotasTogether(biotas);
                    }
                    catch (Exception ex)
                    {
                        log.Error($"[DATABASE] SaveBiotasTogether attempt {attempt} of {SaveTogetherAttempts} failed: {ex}");
                    }
                }

                callback?.Invoke(result);
            }, "SaveBiotasTogether: " + Interlocked.Increment(ref saveTogetherSequence)));
        }

        public void SaveBiotasInParallel(IEnumerable<(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim rwLock)> biotas, Action<bool> callback, string sourceTrace, ParallelOptions options = null)
        {
            _uniqueQueue.Enqueue(new Task((x) =>
            {
                var result = BaseDatabase.SaveBiotasInParallel(biotas, options);
                callback?.Invoke(result);
            }, "SaveBiotasInParallel " + sourceTrace));
        }

        /// <summary>Account Vault: ShardDatabase.SaveBiotasTogether in turn with the other saves. The callback always runs: a save that
        /// throws reports false (nothing was written). <paramref name="what"/> is asked when its turn comes: what has to be written together may
        /// have grown since. <paramref name="key"/> must be one of a kind: a waiting task with the same key is replaced.</summary>
        public void SaveBiotasTogether(Func<(IReadOnlyList<(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim rwLock)> biotas, IReadOnlyList<uint> removed, long version)> what, Action<bool> callback, string key)
        {
            _uniqueQueue.Enqueue(new Task((x) =>
            {
                bool result;
                try
                {
                    result = BaseDatabase.SaveBiotasTogether(what);
                }
                catch (Exception ex)
                {
                    log.Error($"[DATABASE] SaveBiotasTogether {key} failed, nothing of it was written: {ex}");
                    result = false;
                }

                callback?.Invoke(result);
            }, "SaveBiotasTogether " + key));
        }

        /// <summary>Account Vault: ShardDatabase.MoveItems in turn with the other saves. The callback always runs, false = nothing
        /// was written.</summary>
        public void MoveItems(IReadOnlyList<(uint item, uint container, int place)> moves, Action<bool> callback, string key)
        {
            _uniqueQueue.Enqueue(new Task((x) =>
            {
                bool result;
                try
                {
                    BaseDatabase.MoveItems(moves);
                    result = true;
                }
                catch (Exception ex)
                {
                    log.Error($"[DATABASE] MoveItems {key} failed, nothing of it was written: {ex}");
                    result = false;
                }

                callback?.Invoke(result);
            }, "MoveItems " + key));
        }

        public void RemoveBiota(uint id, Action<bool> callback)
        {
            _uniqueQueue.Enqueue(new Task((x) =>
            {
                var result = BaseDatabase.RemoveBiota(id);
                callback?.Invoke(result);
            }, "RemoveBiota: " + id));
        }

        private static long stackFoldRequests;

        /// <summary>
        /// ShardDatabase.FoldStacks for the stacks <paramref name="ownerId"/> carries (item bounties at login, 2026-12-05), on
        /// this save queue: it runs after every save queued before it, and no other save runs while it does. The callback always
        /// runs, with true only when the fold committed. Every request has a key of its own - the queue replaces a queued task
        /// that has the same key, and this one's callback carries a login.
        /// </summary>
        public void FoldStacks(uint ownerId, IReadOnlyList<StackFold> folds, Action<bool> callback)
        {
            _uniqueQueue.Enqueue(new Task((x) =>
            {
                bool result;
                try
                {
                    result = BaseDatabase.FoldStacks(folds);
                }
                catch (Exception ex)
                {
                    log.Error($"[DATABASE] FoldStacks failed for 0x{ownerId:X8}: {ex}");
                    result = false;
                }

                callback?.Invoke(result);
            }, $"FoldStacks: {ownerId} #{Interlocked.Increment(ref stackFoldRequests)}"));
        }

        public void RemoveBiota(uint id, Action<bool> callback, Action<TimeSpan, TimeSpan> performanceResults)
        {
            var initialCallTime = DateTime.UtcNow;

            _uniqueQueue.Enqueue(new Task((x) =>
            {
                var taskStartTime = DateTime.UtcNow;
                var result = BaseDatabase.RemoveBiota(id);
                var taskCompletedTime = DateTime.UtcNow;
                callback?.Invoke(result);
                performanceResults?.Invoke(taskStartTime - initialCallTime, taskCompletedTime - taskStartTime);
            }, "RemoveBiota2:" + id));
        }

        public void RemoveBiotasInParallel(IEnumerable<uint> ids, Action<bool> callback, Action<TimeSpan, TimeSpan> performanceResults)
        {
            var initialCallTime = DateTime.UtcNow;
            // Create a deterministic key so repeated calls for the same set coalesce
            var idKey = "RemoveBiotasInParallel:" + string.Join(",", ids.OrderBy(i => i));

            _uniqueQueue.Enqueue(new Task((x) =>
            {
                var taskStartTime = DateTime.UtcNow;
                var result = BaseDatabase.RemoveBiotasInParallel(ids);
                var taskCompletedTime = DateTime.UtcNow;
                callback?.Invoke(result);
                performanceResults?.Invoke(taskStartTime - initialCallTime, taskCompletedTime - taskStartTime);
            }, idKey));
        }


        public void GetPossessedBiotasInParallel(uint id, Action<PossessedBiotas> callback)
        {
            _readOnlyQueue.Add(new Task((x) =>
            {
                var c = BaseDatabase.GetPossessedBiotasInParallel(id);
                callback?.Invoke(c);
            }, "GetPossessedBiotasInParallel: " + id));
        }

        /// <summary>
        /// GetPossessedBiotasInParallel whose callback always runs: with null when the read failed (logged), so the caller can
        /// go on (item bounties' login fold reads a character's possessions again after the fold, 2026-12-05).
        /// </summary>
        public void TryGetPossessedBiotasInParallel(uint id, Action<PossessedBiotas> callback)
        {
            _readOnlyQueue.Add(new Task((x) =>
            {
                PossessedBiotas c;
                try
                {
                    c = BaseDatabase.GetPossessedBiotasInParallel(id);
                }
                catch (Exception ex)
                {
                    log.Error($"[DATABASE] TryGetPossessedBiotasInParallel failed for 0x{id:X8}: {ex}");
                    c = null;
                }

                callback?.Invoke(c);
            }, "TryGetPossessedBiotasInParallel: " + id));
        }

        public void GetInventoryInParallel(uint parentId, bool includedNestedItems, Action<List<Biota>> callback)
        {
            _readOnlyQueue.Add(new Task((x) =>
            {
                var c = BaseDatabase.GetInventoryInParallel(parentId, includedNestedItems);
                callback?.Invoke(c);
            }, "GetInventoryInParallel: " + parentId));

        }


        public void IsCharacterNameAvailable(string name, Action<bool> callback)
        {
            _readOnlyQueue.Add(new Task((x) =>
            {
                var result = BaseDatabase.IsCharacterNameAvailable(name);
                callback?.Invoke(result);
            }, "IsCharacterNameAvailable: " + name));
        }

        public void GetCharacters(uint accountId, bool includeDeleted, Action<List<Character>> callback)
        {
            _readOnlyQueue.Add(new Task((x) =>
            {
                var result = BaseDatabase.GetCharacters(accountId, includeDeleted);
                callback?.Invoke(result);
            }, "GetCharacters: " + accountId));
        }

        public void GetLoginCharacters(uint accountId, bool includeDeleted, Action<List<LoginCharacter>> callback)
        {
            _readOnlyQueue.Add(new Task((x) =>
            {
                var result = BaseDatabase.GetCharacterListForLogin(accountId, includeDeleted);
                callback?.Invoke(result);
            }, "GetCharacterListForLogin: " + accountId));
        }

        public void GetCharacter(uint characterId, Action<Character> callback)
        {
            _readOnlyQueue.Add(new Task((x) =>
            {
                var result = BaseDatabase.GetCharacter(characterId);
                callback?.Invoke(result);
            }, "GetCharacter: " + characterId));
        }

        public Character GetCharacterSynchronous(uint characterId)
        {
            return BaseDatabase.GetCharacter(characterId);
        }

        public void SaveCharacter(Character character, ReaderWriterLockSlim rwLock, Action<bool> callback)
        {
            _uniqueQueue.Enqueue(new Task((x) =>
            {
                var result = BaseDatabase.SaveCharacter(character, rwLock);
                callback?.Invoke(result);
            }, "SaveCharacter: " + character.Id));
        }

        public void RenameCharacter(Character character, string newName, ReaderWriterLockSlim rwLock, Action<bool> callback)
        {
            _uniqueQueue.Enqueue(new Task((x) =>
            {
                var result = BaseDatabase.RenameCharacter(character, newName, rwLock);
                callback?.Invoke(result);
            }, "RenameCharacter: " + character.Id));
        }

        public void SetCharacterAccessLevelByName(string name, AccessLevel accessLevel, Action<uint> callback)
        {
            // TODO
            throw new NotImplementedException();
        }


        public void AddCharacterInParallel(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim biotaLock, IEnumerable<(ACE.Entity.Models.Biota biota, ReaderWriterLockSlim rwLock)> possessions, Character character, ReaderWriterLockSlim characterLock, Action<bool> callback)
        {
            _uniqueQueue.Enqueue(new Task((x) =>
            {
                var result = BaseDatabase.AddCharacterInParallel(biota, biotaLock, possessions, character, characterLock);
                callback?.Invoke(result);
            }, "AddCharacterInParallel: " + character.Id));
        }

        /// <summary>
        /// Queues offline player saves to be processed in the background
        /// </summary>
        public void QueueOfflinePlayerSaves(Action<bool> callback = null)
        {
            // Use a stable key so multiple enqueues collapse to the most recent
            var taskId = "OfflinePlayerSaves";
            _uniqueQueue.Enqueue(new Task((x) =>
            {
                var success = false;
                var startTime = DateTime.UtcNow;
                try
                {
                    // Import the PlayerManager to avoid circular dependencies
                    var playerManagerType = Type.GetType("ACE.Server.Managers.PlayerManager, ACE.Server");
                    if (playerManagerType == null)
                    {
                        log.Warn("[DATABASE] PlayerManager type not found; offline save skipped.");
                    }
                    else
                    {
                        // Call the existing SaveOfflinePlayersWithChanges method directly
                        var saveMethod = playerManagerType.GetMethod(
                            "PerformOfflinePlayerSaves",
                            System.Reflection.BindingFlags.Public
                              | System.Reflection.BindingFlags.Static
                              | System.Reflection.BindingFlags.NonPublic,
                            null,
                            Type.EmptyTypes,
                            null);

                        if (saveMethod == null)
                        {
                            log.Warn("[DATABASE] PerformOfflinePlayerSaves method not found on PlayerManager; offline save skipped.");
                        }
                        else
                        {
                            log.Info("[DATABASE] Calling PlayerManager.PerformOfflinePlayerSaves() via reflection");
                            saveMethod.Invoke(null, null);
                            success = true;
                            log.Info("[DATABASE] Successfully called PerformOfflinePlayerSaves");
                        }
                    }
                }
                catch (Exception ex)
                {
                    log.Error($"[DATABASE] Offline player save task failed with exception: {ex}");
                }
                finally
                {
                    var elapsed = DateTime.UtcNow - startTime;
                    if (elapsed.TotalMilliseconds >= 5000)
                    {
                        log.Warn($"[DATABASE] OfflinePlayerSaves task took {elapsed.TotalMilliseconds:N0}ms to complete");
                    }
                    callback?.Invoke(success);
                }
            }, taskId));
        }


        public void GetLandblockName(uint landblockId, int? variationId, Action<string> callback)
        {
            _readOnlyQueue.Add(new Task((x) =>
            {
                var result = BaseDatabase.GetLandblockName(landblockId, variationId);
                callback?.Invoke(result);
            }, $"GetLandblockName: {landblockId}.{variationId}"));
        }
    }
}
