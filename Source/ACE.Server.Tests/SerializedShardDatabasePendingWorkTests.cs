using System;
using System.Threading;
using ACE.Database;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    [TestClass]
    public class SerializedShardDatabasePendingWorkTests
    {
        [TestMethod]
        public void PendingWork_NeverReadsZero_WhileATaskQueuesAnotherAndFinishes()
        {
            var db = new SerializedShardDatabase(null);
            db.Start();
            try
            {
                using var gate = new ManualResetEventSlim(false);
                var zeroSeen = 0;
                var stop = false;

                // a dispatcher-style task queues a second task and ends at once; the second holds on a gate
                db.GetCurrentQueueWaitTime(_ => db.GetCurrentQueueWaitTime(__ => gate.Wait(TimeSpan.FromSeconds(20))));

                var reader = new Thread(() =>
                {
                    while (!Volatile.Read(ref stop))
                        if (db.PendingWork == 0)
                            Interlocked.Increment(ref zeroSeen);
                });
                reader.Start();
                Thread.Sleep(300);
                Volatile.Write(ref stop, true);
                reader.Join();

                // the task queued by the first one is running or waiting on the gate the whole time
                Assert.AreEqual(0, zeroSeen, "PendingWork read zero while work was pending");
                gate.Set();
            }
            finally
            {
                db.Stop();
            }
        }

        [TestMethod]
        public void PendingWork_CountsTheRunningTask_ThatQueueCountDoesNot()
        {
            var db = new SerializedShardDatabase(null);
            db.Start();
            try
            {
                using var entered = new ManualResetEventSlim(false);
                using var release = new ManualResetEventSlim(false);

                Assert.AreEqual(0, db.PendingWork);

                db.GetCurrentQueueWaitTime(_ =>
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(20));
                });

                Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)), "the worker never started the task");

                // the task has been dequeued and is running: the queue is empty but work is pending
                Assert.AreEqual(0, db.QueueCount);
                Assert.AreEqual(1, db.PendingWork);

                // a second task waiting behind it is counted too
                db.GetCurrentQueueWaitTime(_ => { });
                Assert.AreEqual(1, db.QueueCount);
                Assert.AreEqual(2, db.PendingWork);

                release.Set();

                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (db.PendingWork != 0 && DateTime.UtcNow < deadline)
                    Thread.Sleep(10);
                Assert.AreEqual(0, db.PendingWork, "the busy flag must clear once the queue has drained");
            }
            finally
            {
                db.Stop();
            }
        }
    }
}
