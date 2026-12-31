using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ACE.Server.Managers;
using ACE.Server.Managers.TieredDungeons;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>Activity counters: key rules, the world count, and that tiered logic leaves the player flag alone.</summary>
    [TestClass]
    public class ActivityCountersTests
    {
        private static readonly object Gate = new();
        private Dictionary<string, long> saved;

        [TestInitialize]
        public void Setup()
        {
            Monitor.Enter(Gate);
            // fail fast if an earlier test left work running, instead of replacing hooks under it
            Assert.IsTrue(ActivityCounters.WaitForIdle(), "an earlier test left counter work running");
            saved = new Dictionary<string, long>();
            ActivityCounters.ResetForTest();
            ActivityCounters.LoadHook = () => new Dictionary<string, long> { ["old_key"] = 7 };
            ActivityCounters.SaveHook = (k, v) => { lock (saved) saved[k] = v; };
        }

        [TestCleanup]
        public void Cleanup()
        {
            try
            {
                ActivityCounters.RetryDelay = System.TimeSpan.FromSeconds(30);
                ActivityCounters.RetriesDisabled = true;   // no new timer can start while the work drains
                ActivityCounters.CancelTimers();
                // queued writes and running retry continuations finish before the hooks go; if they do not, leave the hooks in place
                var idle = ActivityCounters.WaitForIdle();
                if (idle)
                {
                    ActivityCounters.LoadHook = null;
                    ActivityCounters.SaveHook = null;
                    ActivityCounters.ResetForTest();
                }
                ActivityCounters.RetriesDisabled = false;
                Assert.IsTrue(idle, "write-behind work was still running at cleanup");
            }
            finally
            {
                Monitor.Exit(Gate);
            }
        }

        [TestMethod]
        public void Keys_AreShortLowercaseAscii()
        {
            foreach (var ok in new[] { "tiered_colo_clears", "a", "x1_y2", new string('a', 40) })
                Assert.IsTrue(ActivityCounters.IsValidKey(ok), ok);
            foreach (var bad in new[] { null, "", "Upper", "1abc", "_abc", "has space", "dash-ed", "caf\u00e9", "a@b", "a~v11", "abc\n", new string('a', 41) })
                Assert.IsFalse(ActivityCounters.IsValidKey(bad), bad ?? "null");
            Assert.AreEqual("ActivityCount_tiered_colo_clears", ActivityCounters.QuestName("tiered_colo_clears"));
            Assert.IsNull(ActivityCounters.QuestName("Bad Key"));
        }

        [TestMethod]
        public void World_LoadsStoredCountsAndAdds()
        {
            Assert.AreEqual(7, ActivityCounters.GetWorld("old_key"));
            Assert.AreEqual(0, ActivityCounters.GetWorld("new_key"));
            Assert.AreEqual(1, ActivityCounters.AddWorld("new_key"));
            Assert.AreEqual(4, ActivityCounters.AddWorld("new_key", 3));
            Assert.AreEqual(4, ActivityCounters.GetWorld("new_key"));
            Assert.AreEqual(2, ActivityCounters.GetAllWorld().Count);
        }

        [TestMethod]
        public void World_RejectsBadKeyAndAmount()
        {
            Assert.AreEqual(-1, ActivityCounters.AddWorld("Bad Key"));
            Assert.AreEqual(-1, ActivityCounters.AddWorld("good_key", 0));
            Assert.AreEqual(-1, ActivityCounters.AddWorld("good_key", -5));
            Assert.AreEqual(0, ActivityCounters.GetWorld("good_key"));
            Assert.AreEqual(0, ActivityCounters.GetWorld("Bad Key"));
        }

        [TestMethod]
        public void World_ParallelAddsAllCountAndPersistTheTotal()
        {
            Parallel.For(0, 200, _ => ActivityCounters.AddWorld("busy"));
            Assert.AreEqual(200, ActivityCounters.GetWorld("busy"));
            // the write-behind tasks have all run once the last one stores the full total
            var deadline = System.DateTime.UtcNow.AddSeconds(5);
            while (System.DateTime.UtcNow < deadline)
            {
                lock (saved)
                    if (saved.TryGetValue("busy", out var v) && v == 200)
                        return;
                Thread.Sleep(10);
            }
            Assert.Fail("the full total was never stored");
        }

        [TestMethod]
        public void World_KeepsCountsMadeWhileTheLoadFails()
        {
            var failing = true;
            ActivityCounters.LoadHook = () => failing ? throw new System.Exception("db down") : new Dictionary<string, long> { ["k"] = 10 };
            ActivityCounters.RetryDelay = System.TimeSpan.FromMilliseconds(150);
            Assert.AreEqual(-1, ActivityCounters.AddWorld("k", 2));
            Assert.AreEqual(-1, ActivityCounters.AddWorld("k", 3));
            Assert.AreEqual(0, saved.Count, "nothing is written from an unread total");
            failing = false;
            // no further count arrives: the timed retry alone merges and saves
            WaitFor("k", 15);
            Assert.AreEqual(15, ActivityCounters.GetWorld("k"));
            ActivityCounters.RetryDelay = System.TimeSpan.FromSeconds(30);
        }

        [TestMethod]
        public void World_RetriesAFailedWrite()
        {
            ActivityCounters.RetryDelay = System.TimeSpan.FromMilliseconds(20);
            var fail = true;
            var failedAttempts = 0;
            ActivityCounters.SaveHook = (k, v) =>
            {
                if (fail) { Interlocked.Increment(ref failedAttempts); throw new System.Exception("db down"); }
                lock (saved) saved[k] = v;
            };
            ActivityCounters.AddWorld("r", 4);
            var until = System.DateTime.UtcNow.AddSeconds(5);
            while (Volatile.Read(ref failedAttempts) == 0 && System.DateTime.UtcNow < until)
                Thread.Sleep(5);
            Assert.IsTrue(Volatile.Read(ref failedAttempts) > 0, "the first write never failed");
            fail = false;
            WaitFor("r", 4);
            ActivityCounters.RetryDelay = System.TimeSpan.FromSeconds(30);
        }

        private void WaitFor(string key, long expected)
        {
            var deadline = System.DateTime.UtcNow.AddSeconds(5);
            while (System.DateTime.UtcNow < deadline)
            {
                lock (saved)
                    if (saved.TryGetValue(key, out var v) && v == expected)
                        return;
                Thread.Sleep(10);
            }
            Assert.Fail("the total was never stored");
        }

        [TestMethod]
        public void World_UnavailableWhileTheLoadFails_AndFlushWritesEverything()
        {
            ActivityCounters.LoadHook = () => throw new System.Exception("db down");
            Assert.IsFalse(ActivityCounters.WorldAvailable);
            Assert.IsFalse(ActivityCounters.FlushAll());

            ActivityCounters.ResetForTest();
            ActivityCounters.LoadHook = () => new Dictionary<string, long> { ["a"] = 1, ["b"] = 2 };
            Assert.IsTrue(ActivityCounters.WorldAvailable);
            lock (saved) saved.Clear();
            Assert.IsTrue(ActivityCounters.FlushAll());
            lock (saved)
            {
                Assert.AreEqual(1, saved["a"]);
                Assert.AreEqual(2, saved["b"]);
            }
        }

        [TestMethod]
        public void World_ConcurrentCallersDuringAFailingLoadReadOnce()
        {
            var reads = 0;
            ActivityCounters.LoadHook = () => { Interlocked.Increment(ref reads); Thread.Sleep(50); throw new System.Exception("db down"); };
            Parallel.For(0, 8, _ => ActivityCounters.AddWorld("c"));
            Assert.AreEqual(1, Volatile.Read(ref reads), "only one caller reads while the back-off holds");
        }

        [TestMethod]
        public void World_FlushRightAfterRecoveryKeepsBufferedCounts()
        {
            var failing = true;
            ActivityCounters.LoadHook = () => failing ? throw new System.Exception("db down") : new Dictionary<string, long> { ["f"] = 10 };
            ActivityCounters.AddWorld("f", 5);        // buffered; the back-off (30 s) now blocks reads
            failing = false;                          // the database is back, the back-off has not run out
            Assert.IsTrue(ActivityCounters.FlushAll());
            ActivityCounters.WaitForIdle();
            lock (saved)
                Assert.AreEqual(15, saved["f"]);
        }

        [TestMethod]
        public void World_SaturatesInsteadOfWrapping()
        {
            ActivityCounters.AddWorld("big", long.MaxValue - 1);
            Assert.AreEqual(long.MaxValue, ActivityCounters.AddWorld("big", 5));
        }

        [TestMethod]
        public void TieredScope_LeavesTheCounterFlagUntagged()
        {
            var flag = ActivityCounters.QuestName("tiered_colo_clears");
            Assert.AreEqual(flag, TieredDungeonRegistry.Tag(flag, 11));
            Assert.AreEqual(flag + "@comment", TieredDungeonRegistry.Tag(flag + "@comment", 11));
            using (TieredDungeonRegistry.EnterScopeForTest(11))
                Assert.AreEqual(flag, TieredDungeonRegistry.ApplyScope(flag));
            // control: an ordinary flag is still tagged
            Assert.AreEqual("SomeQuest~v11", TieredDungeonRegistry.Tag("SomeQuest", 11));
        }

        [TestMethod]
        public void SettleRun_DoesNotEraseTheCounter()
        {
            var flag = ActivityCounters.QuestName(TieredDungeonRuns.ClearsCounterKey);
            Assert.IsFalse(TieredDungeonRuns.SettledQuests.Any(n => string.Equals(n, flag, System.StringComparison.OrdinalIgnoreCase)));
            Assert.IsFalse(TieredDungeonRuns.SettledQuests.Any(n => n.StartsWith(ActivityCounters.QuestPrefix)));
            Assert.AreEqual("tiered_colo_clears", TieredDungeonRuns.ClearsCounterKey);
        }
    }
}
