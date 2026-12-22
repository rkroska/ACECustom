using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

using log4net;

using ACE.Database.Models.Shard;
using ACE.Database;
using ACE.Server.Managers.CommunityGoals;
using ACE.Server.WorldObjects;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Reusable activity counters (2026-12-22). One short ASCII key per activity ("tiered_colo_clears") gives two counts:
    ///   - per player: a quest row "ActivityCount_&lt;key&gt;" on the character, stamped once per count. It is a plain quest
    ///     flag, so a Community Goal of kind Quest on that flag counts it with no extra code.
    ///   - per world: one long in the shard config ("activity_counter_&lt;key&gt;"), kept in memory and written behind.
    /// See docs/ACTIVITY_COUNTERS.md.
    /// </summary>
    public static class ActivityCounters
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>Quest flag prefix of every per-player counter. Tiered dungeons leave names with this prefix untagged
        /// (TieredDungeonRegistry.Tag): the count is account-wide history, not part of one tier's run, so a clear
        /// stamped from inside a tier scope lands on the same flag a Community Goal reads.</summary>
        public const string QuestPrefix = "ActivityCount_";

        /// <summary>Shard config key prefix of every world counter.</summary>
        public const string WorldPrefix = "activity_counter_";

        public const int MaxKeyLength = 40;

        private static readonly Regex KeyRegex = new Regex("^[a-z][a-z0-9_]{0," + (MaxKeyLength - 1) + "}\\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>Lowercase ASCII letters, digits and underscores, starting with a letter, up to 40 characters.</summary>
        public static bool IsValidKey(string key) => key != null && KeyRegex.IsMatch(key);

        /// <summary>The quest flag behind a key; the name to type into the Goals form. Null for an invalid key.</summary>
        public static string QuestName(string key) => IsValidKey(key) ? QuestPrefix + key : null;

        // ------------------------------------------------------------------ world counters

        private static readonly ConcurrentDictionary<string, long> world = new(StringComparer.Ordinal);
        private static readonly object persistLock = new();
        private static int loaded;

        /// <summary>Counts made while the stored totals could not be read; added once they can be, so none is lost.</summary>
        private static readonly ConcurrentDictionary<string, long> unloaded = new(StringComparer.Ordinal);

        /// <summary>Keys whose last write failed; every later write and a timed retry try them again.</summary>
        private static readonly ConcurrentDictionary<string, byte> unsaved = new(StringComparer.Ordinal);
        private static int retryQueued;

        /// <summary>Taken for the check-and-buffer of an early count and for the merge that ends buffering, so a count
        /// is either buffered before the merge or added after it, never stranded.</summary>
        private static readonly object bufferLock = new();

        /// <summary>Test seam: how long a failed write waits before its timed retry.</summary>
        internal static TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

        /// <summary>Test seams: how world counts are read at first use and written behind. Null = the shard config.</summary>
        internal static Func<Dictionary<string, long>> LoadHook;
        internal static Action<string, long> SaveHook;

        /// <summary>For tests: forget everything in memory so the next call loads again.</summary>
        internal static void ResetForTest()
        {
            lock (persistLock)
            {
                world.Clear();
                unloaded.Clear();
                unsaved.Clear();
                System.Threading.Volatile.Write(ref loaded, 0);
            }
        }

        private static void EnsureLoaded()
        {
            if (System.Threading.Volatile.Read(ref loaded) != 0)
                return;
            List<string> merged = null;
            lock (persistLock)
            {
                if (loaded != 0)
                    return;
                try
                {
                    if (LoadHook != null)
                    {
                        foreach (var kv in LoadHook())
                            world.TryAdd(kv.Key, kv.Value);
                    }
                    else
                    {
                        foreach (var row in DatabaseManager.ShardConfig.GetAllLongs().Where(r => r.Key.StartsWith(WorldPrefix, StringComparison.Ordinal)))
                            world.TryAdd(row.Key.Substring(WorldPrefix.Length), row.Value);
                    }
                }
                catch (Exception ex)
                {
                    // stay unloaded: a later call retries, and nothing is written until the stored totals have been read
                    // (a write from zero would overwrite them)
                    log.Error($"[ActivityCounters] world counts could not be read; will try again: {ex.Message}");
                    QueueLoadRetry();
                    return;
                }
                // counts made while the read was failing go on top of the stored totals, then get saved
                lock (bufferLock)
                {
                    merged = unloaded.Keys.ToList();
                    foreach (var key in merged)
                        if (unloaded.TryRemove(key, out var delta))
                            world.AddOrUpdate(key, delta, (_, old) => old > long.MaxValue - delta ? long.MaxValue : old + delta);
                    System.Threading.Volatile.Write(ref loaded, 1);
                }
            }
            foreach (var key in merged)
                Task.Run(() => Persist(key));
        }

        /// <summary>The server-wide count for a key (0 for an unknown or invalid key).</summary>
        public static long GetWorld(string key)
        {
            if (!IsValidKey(key))
                return 0;
            EnsureLoaded();
            return world.TryGetValue(key, out var n) ? n : 0;
        }

        /// <summary>Every world counter, by key.</summary>
        public static IReadOnlyDictionary<string, long> GetAllWorld()
        {
            EnsureLoaded();
            return world.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => kv.Value);
        }

        /// <summary>Adds to the world count only. Most callers want <see cref="Increment"/>. Returns the new total, or -1 when
        /// the key or amount is rejected.</summary>
        public static long AddWorld(string key, long amount = 1)
        {
            if (!IsValidKey(key) || amount <= 0)
                return -1;
            EnsureLoaded();
            lock (bufferLock)
            {
                if (System.Threading.Volatile.Read(ref loaded) == 0)
                {
                    // the stored totals cannot be read yet: keep the count aside, it is added when they can
                    unloaded.AddOrUpdate(key, amount, (_, old) => old > long.MaxValue - amount ? long.MaxValue : old + amount);
                    return -1;
                }
            }
            var total = world.AddOrUpdate(key, amount, (_, old) => old > long.MaxValue - amount ? long.MaxValue : old + amount);

            // write behind, off the calling thread: a clear is rare, but the player thread never waits on the database
            Task.Run(() => Persist(key));
            return total;
        }

        private static void Persist(string key)
        {
            lock (persistLock)
            {
                // the live value is read under the lock: the last writer always stores the highest count
                if (!TryWrite(key))
                {
                    unsaved[key] = 0;
                    QueueRetry();
                    return;
                }
                unsaved.TryRemove(key, out _);

                // a database that is back takes the keys that failed before too
                foreach (var other in unsaved.Keys.ToList())
                    if (TryWrite(other))
                        unsaved.TryRemove(other, out _);
                if (!unsaved.IsEmpty)
                    QueueRetry();
            }
        }

        private static bool TryWrite(string key)
        {
            try
            {
                var value = world.TryGetValue(key, out var n) ? n : 0;
                if (SaveHook != null)
                {
                    SaveHook(key, value);
                    return true;
                }
                var dbKey = WorldPrefix + key;
                var description = "Activity counter (world total), see ActivityCounters";
                if (DatabaseManager.ShardConfig.LongExists(dbKey))
                    DatabaseManager.ShardConfig.SaveLong(new ConfigPropertiesLong { Key = dbKey, Value = value, Description = description });
                else
                    DatabaseManager.ShardConfig.AddLong(dbKey, value, description);
                return true;
            }
            catch (Exception ex)
            {
                log.Error($"[ActivityCounters] could not save the world count for {key}, will retry: {ex.Message}");
                return false;
            }
        }

        private static int loadRetryQueued;

        /// <summary>Tries the first read again on a timer, so counts buffered during an outage are merged and saved
        /// even if no further count arrives.</summary>
        private static void QueueLoadRetry()
        {
            if (System.Threading.Interlocked.Exchange(ref loadRetryQueued, 1) != 0)
                return;
            Task.Delay(RetryDelay).ContinueWith(_ =>
            {
                System.Threading.Volatile.Write(ref loadRetryQueued, 0);
                EnsureLoaded();
            });
        }

        private static void QueueRetry()
        {
            if (System.Threading.Interlocked.Exchange(ref retryQueued, 1) != 0)
                return;
            Task.Delay(RetryDelay).ContinueWith(_ =>
            {
                System.Threading.Volatile.Write(ref retryQueued, 0);
                var key = unsaved.Keys.FirstOrDefault();
                if (key != null)
                    Persist(key);
            });
        }

        // ------------------------------------------------------------------ player counters

        /// <summary>
        /// Counts one (or <paramref name="amount"/>) of an activity for this player and for the world, and lets Community Goals
        /// on the flag count it. Call it once, after the activity really succeeded. Returns the player's new count, or -1
        /// when the key or amount is rejected or there is no player.
        /// </summary>
        public static int Increment(Player player, string key, int amount = 1)
        {
            if (player == null || amount <= 0 || !IsValidKey(key))
                return -1;

            var quest = QuestPrefix + key;
            var quests = player.QuestManager;
            var before = quests.GetCurrentSolves(quest);
            quests.Increment(quest, amount);
            var after = quests.GetCurrentSolves(quest);

            AddWorld(key, amount);

            // goals only count what really went up (a quest row with a solve limit would stop it)
            CommunityGoalManager.OnQuestStamped(player, quest, after - before);
            return after;
        }

        /// <summary>The player's own count for a key (0 for an invalid key).</summary>
        public static int GetPlayer(Player player, string key)
            => player == null || !IsValidKey(key) ? 0 : player.QuestManager.GetCurrentSolves(QuestPrefix + key);
    }
}
