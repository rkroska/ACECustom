using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Entity.Models;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.WorldObjects;

namespace ACE.Server.Tests
{
    /// <summary>The landblock bulk save's flag handling (no database: the batch is built, never written).</summary>
    [TestClass]
    public class LandblockSaveBatchTests
    {
        private static uint nextStatic = 0x7A000001;
        private static uint nextDynamic = 0xF0000001;

        private static Weenie W(WeenieType t) => new Weenie { WeenieClassId = 9999, ClassName = "TestSave" + t, WeenieType = t };

        private static Chest StaticChest() => new Chest(W(WeenieType.Chest), new ObjectGuid(nextStatic++));
        private static Chest DynamicChest() => new Chest(W(WeenieType.Chest), new ObjectGuid(nextDynamic++));
        private static WorldObject Item() => new GenericObject(W(WeenieType.Generic), new ObjectGuid(nextDynamic++));

        private static WorldObject WorldItem() => new GenericObject(W(WeenieType.Generic), new ObjectGuid(nextDynamic++));

        /// <summary>Puts the object in the state of one that has a row and nothing to write.</summary>
        private static T Persisted<T>(T wo) where T : WorldObject
        {
            wo.SaveBiotaToDatabase(false);
            wo.SaveInProgress = false;
            wo.ChangesDetected = false;
            return wo;
        }

        private static void Add(Container c, WorldObject item) => c.Inventory[item.Guid] = item;

        [TestMethod]
        public void Collect_ClearsChangesDetected_AndRaisesSaveInProgress()
        {
            var chest = Persisted(StaticChest());
            chest.ChangesDetected = true;

            var batch = LandblockSaveBatch.Collect(new[] { chest }, false);

            Assert.AreEqual(1, batch.Objects.Count);
            Assert.AreEqual(1, batch.Biotas.Count);
            Assert.IsFalse(chest.ChangesDetected, "the flag is cleared when the object goes into the batch");
            Assert.IsTrue(chest.SaveInProgress);
            Assert.AreSame(chest.Biota, batch.Biotas[0].biota);
        }

        [TestMethod]
        public void IdleObject_IsSavedOnceThenNeverAgain()
        {
            var chest = Persisted(StaticChest());
            chest.ChangesDetected = true;
            var objs = new[] { chest };

            var first = LandblockSaveBatch.Collect(objs, false);
            Assert.AreEqual(1, first.Objects.Count);
            first.ClearSaveInProgress();

            // nothing changed since: every later cycle collects nothing (the 5-minute re-save of an idle object is gone)
            for (var i = 0; i < 5; i++)
                Assert.AreEqual(0, LandblockSaveBatch.Collect(objs, false).Objects.Count, "cycle " + i);
        }

        [TestMethod]
        public void RestoreChangesDetected_RaisesTheFlagAgain_SoTheNextCycleRetries()
        {
            var chest = Persisted(StaticChest());
            chest.ChangesDetected = true;
            var batch = LandblockSaveBatch.Collect(new[] { chest }, false);

            batch.ClearSaveInProgress();
            batch.RestoreChangesDetected();

            Assert.IsTrue(chest.ChangesDetected);
            Assert.IsFalse(chest.SaveInProgress);
            Assert.AreEqual(1, LandblockSaveBatch.Collect(new[] { chest }, false).Objects.Count);
        }

        [TestMethod]
        public void Resolve_EndsTheBatchOnce_ForTheCallbackAndTheWatchdog()
        {
            var chest = Persisted(StaticChest());
            chest.ChangesDetected = true;
            var batch = LandblockSaveBatch.Collect(new[] { chest }, false);

            Assert.IsTrue(batch.Resolve(true));          // the save reported success
            chest.SetProperty(PropertyInt.StackSize, 3);   // a change made afterwards
            Assert.IsFalse(batch.Resolve(false));        // the watchdog arrives late: nothing happens
            Assert.IsTrue(chest.ChangesDetected, "the later change is still pending");
            Assert.IsFalse(chest.SaveInProgress);
        }

        [TestMethod]
        public void Resolve_ForABatchThatNeverReported_ReleasesTheFlagsAndRestoresTheChanges()
        {
            var chest = Persisted(StaticChest());
            var item = Persisted(Item());
            Add(chest, item);
            item.ChangesDetected = true;
            var batch = LandblockSaveBatch.Collect(new[] { chest }, false);
            Assert.IsTrue(item.SaveInProgress);
            Assert.IsFalse(item.ChangesDetected);

            Assert.IsTrue(batch.Resolve(false));         // the watchdog: the task threw

            Assert.IsFalse(item.SaveInProgress);
            Assert.IsTrue(item.ChangesDetected);
            Assert.AreEqual(1, LandblockSaveBatch.Collect(new[] { chest }, false).Objects.Count);
        }

        [TestMethod]
        public void Resolve_DoesNotRestoreADestroyedObject()
        {
            var chest = Persisted(StaticChest());
            chest.ChangesDetected = true;
            var batch = LandblockSaveBatch.Collect(new[] { chest }, false);
            chest.Destroy(false, false, false);
            chest.ChangesDetected = false;

            batch.Resolve(false);

            Assert.IsFalse(chest.ChangesDetected);
        }

        [TestMethod]
        public void SuccessfulBatch_LeavesTheFlagDown()
        {
            var chest = Persisted(StaticChest());
            chest.ChangesDetected = true;
            var batch = LandblockSaveBatch.Collect(new[] { chest }, false);

            batch.ClearSaveInProgress();   // result == true: no restore

            Assert.IsFalse(chest.ChangesDetected);
            Assert.IsFalse(chest.SaveInProgress);
        }

        [TestMethod]
        public void SuppressedItemInsideAPersistedContainer_IsNeverCollected()
        {
            var chest = Persisted(StaticChest());
            var item = Persisted(Item());
            item.SuppressShardPersistence = true;
            item.ChangesDetected = true;
            Add(chest, item);

            foreach (var full in new[] { false, true })
            {
                var batch = LandblockSaveBatch.Collect(new[] { chest }, full);
                CollectionAssert.DoesNotContain(batch.Objects, item);
            }
            Assert.IsTrue(item.ChangesDetected, "an ephemeral object is left untouched");
        }

        [TestMethod]
        public void DestroyedObject_IsNotRestored_AndNotCollected()
        {
            var chest = Persisted(StaticChest());
            chest.ChangesDetected = true;
            var batch = LandblockSaveBatch.Collect(new[] { chest }, false);

            chest.Destroy(false, false, false);   // destroyed while its batch is in flight; the database removal is the caller's
            chest.ChangesDetected = false;

            batch.ClearSaveInProgress();
            batch.RestoreChangesDetected();

            Assert.IsFalse(chest.ChangesDetected, "a destroyed object's flag is never raised again");

            // and a destroyed object that is still dirty is not collected, in either mode
            chest.ChangesDetected = true;
            Assert.AreEqual(0, LandblockSaveBatch.Collect(new[] { chest }, false).Objects.Count);
            Assert.AreEqual(0, LandblockSaveBatch.Collect(new[] { chest }, true).Objects.Count);
        }

        [TestMethod]
        public void ObjectWithSaveInProgress_IsSkippedAndUntouched()
        {
            var chest = Persisted(StaticChest());
            chest.ChangesDetected = true;
            chest.SaveInProgress = true;   // another batch holds it

            var batch = LandblockSaveBatch.Collect(new[] { chest }, false);

            Assert.AreEqual(0, batch.Objects.Count);
            Assert.IsTrue(chest.ChangesDetected, "its change is still waiting");
            Assert.IsTrue(chest.SaveInProgress, "the other batch's flag is not ours to clear");

            batch.ClearSaveInProgress();
            batch.RestoreChangesDetected();
            Assert.IsTrue(chest.SaveInProgress);

            var full = LandblockSaveBatch.Collect(new[] { chest }, true);
            Assert.AreEqual(0, full.Objects.Count);
            Assert.IsTrue(chest.SaveInProgress);
        }

        [TestMethod]
        public void ChangeAfterCollect_LeavesTheFlagRaised_ForTheNextCycle()
        {
            var item = Persisted(Item());
            var chest = Persisted(StaticChest());
            Add(chest, item);
            item.ChangesDetected = true;

            var batch = LandblockSaveBatch.Collect(new[] { chest }, false);
            Assert.AreEqual(1, batch.Objects.Count);
            Assert.IsFalse(item.ChangesDetected);

            item.SetProperty(PropertyInt.StackSize, 7);   // a split or merge while the batch is in flight
            Assert.IsTrue(item.ChangesDetected);

            batch.ClearSaveInProgress();   // success
            Assert.IsTrue(item.ChangesDetected, "the batch's success must not wipe a later change");
            Assert.AreEqual(1, LandblockSaveBatch.Collect(new[] { chest }, false).Objects.Count);
        }

        [TestMethod]
        public void BiotaList_AndFlagList_AreTheSameSet()
        {
            var chest = Persisted(StaticChest());
            var a = Persisted(Item()); var b = Persisted(Item()); var c = Persisted(Item());
            Add(chest, a); Add(chest, b); Add(chest, c);
            a.ChangesDetected = true; c.ChangesDetected = true;

            var batch = LandblockSaveBatch.Collect(new[] { chest }, false);

            CollectionAssert.AreEquivalent(new[] { a, c }, batch.Objects);
            CollectionAssert.AreEqual(batch.Objects.Select(o => o.Biota).ToList(), batch.Biotas.Select(x => x.biota).ToList());
            Assert.IsTrue(batch.Objects.All(o => o.SaveInProgress));
            Assert.IsFalse(b.SaveInProgress);
        }

        [TestMethod]
        public void UnflaggedNonContainer_IsNotCollected_InAnIncrementalSave()
        {
            var item = Persisted(WorldItem());
            Assert.AreEqual(0, LandblockSaveBatch.Collect(new[] { item }, false).Objects.Count);
        }

        // ---- the hourly / unload / shutdown full re-save ----

        [TestMethod]
        public void FullResave_IncludesEveryPersistedObjectOnce_FlaggedOrNot()
        {
            var chest = Persisted(StaticChest());
            var a = Persisted(Item()); var b = Persisted(Item());
            Add(chest, a); Add(chest, b);
            b.ChangesDetected = true;
            var ground = Persisted(WorldItem());
            var hook = Persisted(new Hook(W(WeenieType.Hook), new ObjectGuid(nextStatic++)));

            var batch = LandblockSaveBatch.Collect(new WorldObject[] { chest, ground, hook }, true);

            Assert.AreEqual(5, batch.All.Count());
            Assert.AreEqual(5, batch.All.Distinct().Count(), "once each");
            foreach (var wo in new WorldObject[] { chest, a, b, ground, hook })
                Assert.IsTrue(batch.All.Contains(wo));
            Assert.IsTrue(batch.All.All(o => !o.ChangesDetected));
            CollectionAssert.AreEqual(new[] { b }, batch.Objects, "only the changed one holds a flag");
            Assert.AreEqual(4, batch.Idle.Count);
            Assert.IsTrue(batch.Idle.All(o => !o.SaveInProgress), "an idle object does not block other saves of it");
            Assert.IsTrue(b.SaveInProgress);
        }

        [TestMethod]
        public void FullResave_NeverInsertsAnUnsavedUnchangedObject()
        {
            // a static chest that has a row, holding a regenerated loot item that was never saved and never changed
            var chest = Persisted(StaticChest());
            var loot = Item();
            loot.ChangesDetected = false;
            Assert.IsFalse(loot.BiotaOriginatedFromOrHasBeenSavedToDatabase());
            Add(chest, loot);

            // a world item that was never saved and is not flagged
            var ground = WorldItem();
            ground.ChangesDetected = false;

            // a hook with something on it that has no row yet and no flag
            var hook = new Hook(W(WeenieType.Hook), new ObjectGuid(nextStatic++));
            hook.Inventory[loot.Guid] = loot;
            hook.ChangesDetected = false;
            Assert.IsTrue(hook.IsStaticThatShouldPersistToShard(), "the predicate alone would take it");

            var batch = LandblockSaveBatch.Collect(new WorldObject[] { chest, ground, hook }, true);

            CollectionAssert.AreEquivalent(new WorldObject[] { chest }, batch.All.ToList());
            Assert.IsFalse(loot.SaveInProgress);
            Assert.IsFalse(ground.SaveInProgress);
            Assert.IsFalse(hook.SaveInProgress);
            Assert.IsFalse(loot.BiotaOriginatedFromOrHasBeenSavedToDatabase(), "no save was even requested for it");
        }

        [TestMethod]
        public void FullResave_SkipsObjectsThePredicateRejects()
        {
            var spawn = DynamicChest();               // a generator spawn that was never saved
            spawn.Generator = Persisted(DynamicChest());
            spawn.ChangesDetected = true;
            Assert.IsFalse(spawn.IsDynamicThatShouldPersistToShard());

            var suppressed = DynamicChest();
            suppressed.SuppressShardPersistence = true;
            suppressed.ChangesDetected = true;

            var batch = LandblockSaveBatch.Collect(new WorldObject[] { spawn, suppressed }, true);

            Assert.AreEqual(0, batch.All.Count());
            Assert.IsTrue(spawn.ChangesDetected, "untouched");
        }

        [TestMethod]
        public void GeneratorLinkedContainerWithARow_StillReachesItsItems_AfterItsFlagIsCleared()
        {
            var chest = Persisted(DynamicChest());
            chest.Generator = Persisted(DynamicChest());
            var item = Persisted(Item());
            Add(chest, item);
            Assert.IsFalse(chest.IsDynamicThatShouldPersistToShard(), "the predicate drops it once its flag is down");

            item.ChangesDetected = true;
            var batch = LandblockSaveBatch.Collect(new WorldObject[] { chest }, false);

            CollectionAssert.AreEquivalent(new WorldObject[] { item }, batch.Objects);
        }

        [TestMethod]
        public void GeneratorLinkedContainerNeverSaved_IsStillNotReached()
        {
            var chest = DynamicChest();
            chest.Generator = Persisted(DynamicChest());
            var item = Item();
            Add(chest, item);
            item.ChangesDetected = true; chest.ChangesDetected = true;

            Assert.AreEqual(0, LandblockSaveBatch.Collect(new WorldObject[] { chest }, false).Objects.Count);
            Assert.AreEqual(0, LandblockSaveBatch.Collect(new WorldObject[] { chest }, true).Objects.Count);
        }

        [TestMethod]
        public void FullResave_IsASupersetOfTheIncrementalSelection()
        {
            var chest = Persisted(StaticChest());
            var items = Enumerable.Range(0, 6).Select(_ => Persisted(Item())).ToList();
            foreach (var i in items) Add(chest, i);
            items[1].ChangesDetected = true; items[4].ChangesDetected = true;

            var inc = LandblockSaveBatch.Collect(new[] { chest }, false).Objects.ToList();
            foreach (var o in inc) { o.SaveInProgress = false; o.ChangesDetected = true; }   // undo, same starting state
            var full = LandblockSaveBatch.Collect(new[] { chest }, true).All.ToList();

            foreach (var o in inc)
                CollectionAssert.Contains(full, o);
            Assert.AreEqual(7, full.Count);
        }

        // ---- idle objects, recheck, collect failure, unload cadence, watchdog wiring, player guard ----

        private sealed class ThrowingItem : GenericObject
        {
            public ThrowingItem(Weenie weenie, ObjectGuid guid) : base(weenie, guid) { }
            public bool Armed = true;
            public override void SaveBiotaToDatabase(bool enqueueSave = true) { if (Armed) throw new System.InvalidOperationException("test"); base.SaveBiotaToDatabase(enqueueSave); }
        }

        [TestMethod]
        public void IdleObjectInAFullResave_HoldsNoFlag_AndAFailureRestoresNothingForIt()
        {
            var chest = Persisted(StaticChest());
            var idle = Persisted(Item());
            Add(chest, idle);

            var batch = LandblockSaveBatch.Collect(new[] { chest }, true);

            CollectionAssert.Contains(batch.Idle, idle);
            Assert.IsFalse(idle.SaveInProgress, "an individual save of it (a stack split) is not rejected while the batch waits in the queue");
            batch.Resolve(false);
            Assert.IsFalse(idle.ChangesDetected, "nothing to retry for an object that had no change");
            Assert.IsFalse(idle.SaveInProgress);
        }

        [TestMethod]
        public void ChangedObjectWrittenInASuccessfulBatch_IsWrittenOnceMoreNextCycle_ButOnlyOnce()
        {
            // the database layer can report success for a write it skipped on a concurrency conflict; the second write covers it
            var chest = Persisted(StaticChest());
            var item = Persisted(Item());
            Add(chest, item);
            item.ChangesDetected = true;

            var first = LandblockSaveBatch.Collect(new[] { chest }, false);
            Assert.IsTrue(first.Resolve(true));
            var recheck = first.RecheckSet();
            Assert.IsNotNull(recheck);

            var second = LandblockSaveBatch.Collect(new[] { chest }, false, recheck);
            CollectionAssert.AreEqual(new[] { item }, second.Idle);
            Assert.IsFalse(item.SaveInProgress);
            Assert.IsNull(second.RecheckSet(), "a recheck write is not rechecked again");

            Assert.AreEqual(0, LandblockSaveBatch.Collect(new[] { chest }, false, null).All.Count(), "without a recheck set the idle object is left alone");
        }

        [TestMethod]
        public void Recheck_SkipsADestroyedObject_AndAnObjectWithNoRow()
        {
            var chest = Persisted(StaticChest());
            var gone = Persisted(new GenericObject(W(WeenieType.Generic), new ObjectGuid(nextStatic++))); var never = Item();   // static guid: Destroy would recycle a dynamic one through the guid manager
            Add(chest, gone); Add(chest, never);
            gone.ChangesDetected = true; never.ChangesDetected = false;   // a new object starts flagged
            var batch = LandblockSaveBatch.Collect(new[] { chest }, false);
            batch.Resolve(true);
            gone.Destroy(false, false, false);

            Assert.IsNull(batch.RecheckSet());
            var set = new HashSet<WorldObject> { gone, never };
            Assert.AreEqual(0, LandblockSaveBatch.Collect(new[] { chest }, false, set).All.Count());
        }

        private static IEnumerable<WorldObject> ThenThrow(params WorldObject[] first)
        {
            foreach (var wo in first)
                yield return wo;
            throw new System.InvalidOperationException("walk failed");
        }

        [TestMethod]
        public void CollectThatThrows_ReleasesWhatItCollected_RestoresItsFlags_AndQueuesNothing()
        {
            var chest = Persisted(StaticChest());
            var a = Persisted(Item());
            var c = Persisted(Item());
            Add(chest, a); Add(chest, c);
            a.ChangesDetected = true; c.ChangesDetected = true;

            var batch = LandblockSaveBatch.Collect(ThenThrow(chest), false);

            Assert.AreEqual(0, batch.Biotas.Count, "nothing is queued");
            Assert.IsTrue(batch.CollectFailed, "the caller keeps its rechecks and its full pass stays due");
            Assert.IsTrue(batch.HasFailures);
            Assert.AreEqual(0, batch.All.Count());
            foreach (var o in new WorldObject[] { a, c })
            {
                Assert.IsFalse(o.SaveInProgress, "nothing is left holding a flag");
                Assert.IsTrue(o.ChangesDetected, "every change is still waiting for the next cycle");
            }
        }

        [TestMethod]
        public void OneObjectThatThrowsWhileCollecting_IsSkippedAndFlagged_TheRestAreSaved()
        {
            var chest = Persisted(StaticChest());
            var a = Persisted(Item());
            var bad = new ThrowingItem(W(WeenieType.Generic), new ObjectGuid(nextDynamic++));
            var c = Persisted(Item());
            Add(chest, a); Add(chest, bad); Add(chest, c);
            a.ChangesDetected = true; bad.ChangesDetected = true; c.ChangesDetected = true;

            var batch = LandblockSaveBatch.Collect(new[] { chest }, false);

            Assert.IsFalse(batch.CollectFailed, "the batch itself is fine");
            Assert.IsTrue(batch.HasFailures, "but the caller is told something was left out");
            CollectionAssert.AreEqual(new[] { bad }, batch.FailedObjects);
            CollectionAssert.Contains(batch.Objects, a);
            CollectionAssert.Contains(batch.Objects, c);
            CollectionAssert.DoesNotContain(batch.Objects, bad);
            Assert.IsFalse(batch.Biotas.Any(x => ReferenceEquals(x.biota, bad.Biota)), "the bad object is not written");
            Assert.IsTrue(bad.ChangesDetected, "its change waits for the next cycle");
            Assert.IsFalse(bad.SaveInProgress);
            Assert.IsFalse(a.ChangesDetected);
            Assert.IsFalse(c.ChangesDetected);
        }

        [TestMethod]
        public void IdleObjectThatThrowsInAFullResave_IsFlaggedSoItIsRetried()
        {
            var chest = Persisted(StaticChest());
            var bad = new ThrowingItem(W(WeenieType.Generic), new ObjectGuid(nextDynamic++));
            bad.Armed = false; Persisted(bad); bad.Armed = true;
            Add(chest, bad);
            bad.ChangesDetected = false;

            var batch = LandblockSaveBatch.Collect(new[] { chest }, true);

            CollectionAssert.AreEqual(new[] { bad }, batch.FailedObjects);
            Assert.IsTrue(bad.ChangesDetected, "raised so the next cycle writes it");
        }

        [TestMethod]
        public void ShouldLatchAtLoad_WhenOwnBulkSaveIsPending_OrAnyShardQueueBacklogExists()
        {
            // A reload that finds the shard queue non-empty cannot tell whether an individual item save of this landblock (a player
            // taking an item out of a chest) is still waiting in it, so it must not write unflagged objects from memory.
            Assert.IsFalse(LandblockSaveBatch.ShouldLatchAtLoad(false, 0));
            Assert.IsTrue(LandblockSaveBatch.ShouldLatchAtLoad(true, 0));
            Assert.IsTrue(LandblockSaveBatch.ShouldLatchAtLoad(false, 1));
            Assert.IsTrue(LandblockSaveBatch.ShouldLatchAtLoad(false, 250));
            Assert.IsTrue(LandblockSaveBatch.ShouldLatchAtLoad(true, 3));
            Assert.IsTrue(LandblockSaveBatch.ShouldLatchAtLoad(false, 0, true), "a save that finished while the rows were being read can have committed after the read");
        }

        [TestMethod]
        public void PendingSaves_AreCounted_UntilTheBatchEnds_ByLandblockAndVariation()
        {
            const uint lb = 0x7E7E0000;
            Assert.IsFalse(LandblockSaveBatch.HasPendingSave(lb, null));

            var (batch, _, q, _) = Submitted(LandblockSaveBatch.PendingId(lb, null));

            Assert.IsTrue(LandblockSaveBatch.HasPendingSave(lb, null), "queued and not yet reported");
            Assert.IsFalse(LandblockSaveBatch.HasPendingSave(lb, 3), "another variation is a different landblock");
            q.Run();
            Assert.IsFalse(LandblockSaveBatch.HasPendingSave(lb, null), "ended");
        }

        [TestMethod]
        public void PendingSave_IsReleased_WhenTheTaskThrew_ByTheWatchdog()
        {
            const uint lb = 0x7E7E0001;
            var (batch, _, q, _) = Submitted(LandblockSaveBatch.PendingId(lb, 5));

            q.Run(0);

            Assert.IsFalse(LandblockSaveBatch.HasPendingSave(lb, 5));
        }

        [TestMethod]
        public void PendingSave_IsReleased_WhenQueueingThrows_ByResolve()
        {
            const uint lb = 0x7E7E0002;
            var chest = Persisted(StaticChest());
            var item = Persisted(Item());
            Add(chest, item);
            item.ChangesDetected = true;
            var batch = LandblockSaveBatch.Collect(new[] { chest }, false);

            Assert.ThrowsExactly<System.InvalidOperationException>(() =>
                batch.Submit("k", (b, c, k) => throw new System.InvalidOperationException("queue gone"), a => a(), (r, w) => { }, LandblockSaveBatch.PendingId(lb, null)));

            Assert.IsTrue(LandblockSaveBatch.HasPendingSave(lb, null), "counted before the failure");
            Assert.IsTrue(batch.Resolve(false), "the caller's catch resolves the batch");
            Assert.IsFalse(LandblockSaveBatch.HasPendingSave(lb, null));
            Assert.IsTrue(item.ChangesDetected, "the change is restored");
        }

        [TestMethod]
        public void Merge_UnionsTwoRecheckSets_AndKeepsOneSideWhenTheOtherIsNull()
        {
            var x = Item(); var y = Item();
            var a = new HashSet<WorldObject> { x };
            var b = new HashSet<WorldObject> { y };

            var both = LandblockSaveBatch.Merge(a, b);
            Assert.AreEqual(2, both.Count);
            Assert.AreEqual(1, a.Count, "the inputs are not changed");
            Assert.AreSame(a, LandblockSaveBatch.Merge(a, null));
            Assert.AreSame(b, LandblockSaveBatch.Merge(null, b));
            Assert.IsNull(LandblockSaveBatch.Merge(null, null));
        }

        [TestMethod]
        public void FailedRecheckBatch_ReportsItsIdleObjects_SoTheyStayPending()
        {
            var chest = Persisted(StaticChest());
            var item = Persisted(Item());
            Add(chest, item);
            var batch = LandblockSaveBatch.Collect(new[] { chest }, false, new HashSet<WorldObject> { item });

            Assert.IsNull(batch.RecheckSet(), "nothing changed");
            CollectionAssert.AreEquivalent(new[] { item }, batch.IdleSet().ToList());
        }

        [TestMethod]
        public void ShouldFullResave_HourlyAlways_UnloadOnlyWhenTheLastFullPassIsOld()
        {
            var now = new System.DateTime(2026, 12, 24, 12, 0, 0, System.DateTimeKind.Utc);
            var later = now.AddMinutes(30);
            var past = now.AddMinutes(-1);

            Assert.IsTrue(LandblockSaveBatch.ShouldFullResave(false, now, past, now), "the hourly pass is due");
            Assert.IsFalse(LandblockSaveBatch.ShouldFullResave(false, now.AddHours(-3), later, now), "not due, not forced");
            Assert.IsFalse(LandblockSaveBatch.ShouldFullResave(true, now.AddMinutes(-5), later, now), "unload of a landblock loaded 5 minutes ago: changed objects only");
            Assert.IsTrue(LandblockSaveBatch.ShouldFullResave(true, now.AddMinutes(-15), later, now), "unload after 15 minutes without a full pass");
            Assert.IsTrue(LandblockSaveBatch.ShouldFullResave(true, now.AddHours(-2), later, now));
        }

        [TestMethod]
        public void ShouldRunFullPass_NeedsTheSettingNoPassInFlightNoLatchAndADuePass()
        {
            var now = new System.DateTime(2026, 12, 24, 12, 0, 0, System.DateTimeKind.Utc);
            var due = now.AddMinutes(-1);

            Assert.IsTrue(LandblockSaveBatch.ShouldRunFullPass(true, false, false, false, now, due, now));
            Assert.IsFalse(LandblockSaveBatch.ShouldRunFullPass(false, false, false, false, now, due, now), "setting off (the default): never");
            Assert.IsFalse(LandblockSaveBatch.ShouldRunFullPass(false, false, false, true, now.AddHours(-2), due, now), "setting off: not even on unload");
            Assert.IsFalse(LandblockSaveBatch.ShouldRunFullPass(true, true, false, false, now, due, now), "one already queued");
            Assert.IsFalse(LandblockSaveBatch.ShouldRunFullPass(true, false, true, false, now, due, now), "latched: loaded while a save was pending");
            Assert.IsFalse(LandblockSaveBatch.ShouldRunFullPass(true, false, false, false, now, now.AddMinutes(30), now), "not due");
        }

        [TestMethod]
        public void PendingId_IsTheSameForEveryCellOfALandblock_AndDiffersByVariation()
        {
            Assert.AreEqual(LandblockSaveBatch.PendingId(0x00660114, null), LandblockSaveBatch.PendingId(0x0066FFFF, null));
            Assert.AreNotEqual(LandblockSaveBatch.PendingId(0x00660114, null), LandblockSaveBatch.PendingId(0x00670114, null));
            Assert.AreNotEqual(LandblockSaveBatch.PendingId(0x00660114, 1), LandblockSaveBatch.PendingId(0x00660114, 2));
        }

        [TestMethod]
        public void ObjectWithAPlayerGuid_IsNeverCollected_NorItsInventoryWalked()
        {
            var player = new Chest(W(WeenieType.Chest), new ObjectGuid(0x50000001));
            Persisted(player);
            var item = Persisted(Item());
            Add(player, item);
            item.ChangesDetected = true; player.ChangesDetected = true;

            foreach (var full in new[] { false, true })
            {
                var batch = LandblockSaveBatch.Collect(new[] { player }, full);
                Assert.AreEqual(0, batch.Biotas.Count);
            }
            Assert.IsTrue(item.ChangesDetected, "the item's flag belongs to the player save");
            Assert.IsFalse(item.SaveInProgress);
        }

        /// <summary>A stand-in for the shard queue: one task at a time, in order, and a task that throws never runs its callback.</summary>
        private sealed class FakeQueue
        {
            public readonly List<(string key, System.Action<bool> callback, int count)> Tasks = new();
            public readonly List<System.Action> World = new();

            public void Queue(IEnumerable<(Biota biota, System.Threading.ReaderWriterLockSlim rwLock)> biotas, System.Action<bool> callback, string key)
                => Tasks.Add((key, callback, biotas.Count()));

            public void OnWorld(System.Action a) => World.Add(a);

            /// <summary>Runs the queued tasks in order; tasks[i] in <paramref name="throwing"/> never report back.</summary>
            public void Run(params int[] throwing)
            {
                for (var i = 0; i < Tasks.Count; i++)
                {
                    if (throwing.Contains(i)) continue;
                    Tasks[i].callback(true);   // an empty task (the watchdog) reports true; the real batch's result is passed below
                }
                foreach (var a in World.ToList()) a();
            }
        }

        private static (LandblockSaveBatch batch, WorldObject item, FakeQueue q, List<(bool result, bool watchdog)> ended) Submitted(string pendingId = null)
        {
            var chest = Persisted(StaticChest());
            var item = Persisted(Item());
            Add(chest, item);
            item.ChangesDetected = true;
            var batch = LandblockSaveBatch.Collect(new[] { chest }, false);
            var q = new FakeQueue();
            var ended = new List<(bool, bool)>();
            batch.Submit("SaveDB:Landblock:1:s1", q.Queue, q.OnWorld, (r, w) => ended.Add((r, w)), pendingId);
            return (batch, item, q, ended);
        }

        [TestMethod]
        public void Submit_QueuesTheBatchThenAnEmptyWatchdog_WithDistinctKeys()
        {
            var (batch, _, q, _) = Submitted();

            Assert.AreEqual(2, q.Tasks.Count);
            Assert.AreEqual("SaveDB:Landblock:1:s1", q.Tasks[0].key);
            Assert.AreEqual("SaveDB:Landblock:1:s1:w", q.Tasks[1].key);
            Assert.AreEqual(batch.Biotas.Count, q.Tasks[0].count);
            Assert.AreEqual(0, q.Tasks[1].count, "the watchdog writes nothing");
        }

        [TestMethod]
        public void Watchdog_AfterASuccessfulBatch_DoesNothing()
        {
            var (_, item, q, ended) = Submitted();

            q.Run();   // both tasks report back; the real one with true, the watchdog with its own (ignored) true

            CollectionAssert.AreEqual(new[] { (true, false) }, ended, "ended once, by the real callback");
            Assert.IsFalse(item.SaveInProgress);
            Assert.IsFalse(item.ChangesDetected, "the watchdog must not restore a batch that wrote");
        }

        [TestMethod]
        public void Watchdog_WhenTheBatchTaskThrew_EndsItAsFailed_AndRestoresTheFlags()
        {
            var (_, item, q, ended) = Submitted();

            q.Run(0);   // the real task threw: its callback never runs; the watchdog still does

            CollectionAssert.AreEqual(new[] { (false, true) }, ended, "ended once, by the watchdog");
            Assert.IsFalse(item.SaveInProgress);
            Assert.IsTrue(item.ChangesDetected, "the change is retried next cycle");
        }

        [TestMethod]
        public void BatchThatReportsFalse_IsRestoredOnce_AndTheWatchdogAddsNothing()
        {
            var (_, item, q, ended) = Submitted();

            q.Tasks[0].callback(false);   // the save ran and returned false
            q.Tasks[1].callback(true);
            foreach (var a in q.World.ToList()) a();

            CollectionAssert.AreEqual(new[] { (false, false) }, ended);
            Assert.IsTrue(item.ChangesDetected);
            Assert.IsFalse(item.SaveInProgress);
        }

        // ---- queue keys ----

        [TestMethod]
        public void Keys_AreUnique_AndKeepThePrefixAndIdFirst()
        {
            var keys = new HashSet<string>();
            for (var i = 0; i < 1000; i++)
                Assert.IsTrue(keys.Add(LandblockSaveBatch.BuildKey(1946157441, null, false)), "same landblock, same moment: still distinct");

            var k = LandblockSaveBatch.BuildKey(1946157441, null, false);
            StringAssert.StartsWith(k, "SaveDB:Landblock:1946157441:");
            var v = LandblockSaveBatch.BuildKey(1946157441, 4, true);
            StringAssert.StartsWith(v, "SaveDB:Landblock:1946157441:v4:f");
            Assert.AreNotEqual(LandblockSaveBatch.BuildKey(5, 1, false), LandblockSaveBatch.BuildKey(5, 1, false));
        }
    }
}
