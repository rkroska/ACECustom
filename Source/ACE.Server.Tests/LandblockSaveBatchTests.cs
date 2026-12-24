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

            Assert.AreEqual(5, batch.Objects.Count);
            Assert.AreEqual(5, batch.Objects.Distinct().Count(), "once each");
            foreach (var wo in new WorldObject[] { chest, a, b, ground, hook })
                CollectionAssert.Contains(batch.Objects, wo);
            Assert.IsTrue(batch.Objects.All(o => !o.ChangesDetected));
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

            CollectionAssert.AreEquivalent(new WorldObject[] { chest }, batch.Objects);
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

            Assert.AreEqual(0, batch.Objects.Count);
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
            var full = LandblockSaveBatch.Collect(new[] { chest }, true).Objects.ToList();

            foreach (var o in inc)
                CollectionAssert.Contains(full, o);
            Assert.AreEqual(7, full.Count);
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
