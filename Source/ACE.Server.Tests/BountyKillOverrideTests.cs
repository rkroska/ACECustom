using System;
using System.Collections.Generic;

using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Managers;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.WorldObjects;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Kill count overrides set on the portal Bounties page (2026-12-06): new items take the override, items without one keep
    /// their weenie's count, bad stored values are dropped on load, and an edit that fails to save leaves nothing behind.
    /// </summary>
    [TestClass]
    public class BountyKillOverrideTests
    {
        private static uint nextGuid = 0x80F00000;

        private static Weenie BountyWeenie(uint wcid, params (PropertyInt Prop, int Value)[] ints)
        {
            var w = new Weenie
            {
                WeenieClassId = wcid, ClassName = "testbounty" + wcid, WeenieType = WeenieType.Generic,
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesString = new Dictionary<PropertyString, string>
                {
                    [PropertyString.Name] = "Test Bounty",
                    [PropertyString.ItemBountyRewardTable] = "secret_box",
                },
            };
            foreach (var (p, v) in ints) w.PropertiesInt[p] = v;
            // a mystery REWARD, so the description needs no reward name (no DB)
            w.PropertiesInt[PropertyInt.ItemBountyMystery] = w.PropertiesInt.TryGetValue(PropertyInt.ItemBountyMystery, out var m)
                ? m | ItemBounties.MysteryReward : ItemBounties.MysteryReward;
            return w;
        }

        private static WorldObject Make(Weenie w, Func<uint, BountyKillRange> killsFor)
        {
            var made = ACE.Server.Factories.WorldObjectFactory.CreateWorldObject(w, new ObjectGuid(nextGuid++));
            ItemBounties.OnNewItem(made, w, killsFor);
            return made;
        }

        private static BountyKillRange R(int min, int max) => new() { Min = min, Max = max };

        [TestMethod]
        public void NewItem_FixedCountOverride_ReplacesTheWeeniesCount()
        {
            var w = BountyWeenie(99985101, (PropertyInt.ItemBountyKills, 5000));
            var item = Make(w, id => id == 99985101 ? R(300, 300) : null);
            Assert.AreEqual(300, item.GetProperty(PropertyInt.ItemBountyKills));
            Assert.AreEqual(5000, w.PropertiesInt[PropertyInt.ItemBountyKills], "the cached weenie is never changed");
        }

        [TestMethod]
        public void NewItem_RangeOverride_RollsInsideTheRange()
        {
            var w = BountyWeenie(99985102, (PropertyInt.ItemBountyKills, 5000));
            for (var i = 0; i < 50; i++)
            {
                var kills = Make(w, _ => R(300, 800)).GetProperty(PropertyInt.ItemBountyKills) ?? 0;
                Assert.IsTrue(kills >= 300 && kills <= 800, $"rolled {kills}");
            }
        }

        [TestMethod]
        public void NewItem_OverrideReplacesTheWeeniesRange()
        {
            var w = BountyWeenie(99985103, (PropertyInt.ItemBountyKillsMin, 2000), (PropertyInt.ItemBountyKillsMax, 3000));
            for (var i = 0; i < 50; i++)
            {
                var kills = Make(w, _ => R(10, 20)).GetProperty(PropertyInt.ItemBountyKills) ?? 0;
                Assert.IsTrue(kills >= 10 && kills <= 20, $"rolled {kills}");
            }
        }

        [TestMethod]
        public void NewItem_NoOverride_KeepsTheWeeniesCount()
        {
            var fixedCount = BountyWeenie(99985104, (PropertyInt.ItemBountyKills, 5000));
            Assert.AreEqual(5000, Make(fixedCount, _ => null).GetProperty(PropertyInt.ItemBountyKills));
            Assert.AreEqual(5000, Make(fixedCount, id => id == 1 ? R(1, 1) : null).GetProperty(PropertyInt.ItemBountyKills),
                "another bounty's override is not used");

            var range = BountyWeenie(99985105, (PropertyInt.ItemBountyKillsMin, 2000), (PropertyInt.ItemBountyKillsMax, 3000));
            var kills = Make(range, _ => null).GetProperty(PropertyInt.ItemBountyKills) ?? 0;
            Assert.IsTrue(kills >= 2000 && kills <= 3000, $"rolled {kills}");
        }

        [TestMethod]
        public void NewItem_NotABounty_OverrideIgnored()
        {
            var plain = new Weenie
            {
                WeenieClassId = 99985106, ClassName = "plain", WeenieType = WeenieType.Generic,
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesString = new Dictionary<PropertyString, string> { [PropertyString.Name] = "Plain" },
            };
            var item = Make(plain, _ => R(300, 300));
            Assert.IsNull(item.GetProperty(PropertyInt.ItemBountyKills));
            Assert.IsNull(item.GetProperty(PropertyInt.ItemBountyKillsMin));
        }

        [TestMethod]
        public void NewItem_HiddenCount_TakesTheOverrideRangeUnrolled()
        {
            var w = BountyWeenie(99985107, (PropertyInt.ItemBountyKillsMin, 2000), (PropertyInt.ItemBountyKillsMax, 3000),
                (PropertyInt.ItemBountyMystery, ItemBounties.MysteryKills));
            var item = Make(w, _ => R(300, 800));
            Assert.AreEqual(300, item.GetProperty(PropertyInt.ItemBountyKillsMin));
            Assert.AreEqual(800, item.GetProperty(PropertyInt.ItemBountyKillsMax));
        }

        [TestMethod]
        public void Load_DropsBadStoredValues()
        {
            var dropped = new List<uint>();
            var valid = ZoneControlManager.ValidBountyKills(new Dictionary<uint, BountyKillRange>
            {
                [1] = R(300, 800),
                [2] = R(0, 10),        // below 1
                [3] = R(50, 10),       // min above max
                [4] = R(1, 1001),      // above the cap
                [5] = null,
                [0] = R(1, 1),         // no id
                [6] = R(1000, 1000),   // exactly the cap
            }, 1000, (id, _) => dropped.Add(id));

            CollectionAssert.AreEquivalent(new uint[] { 1, 6 }, new List<uint>(valid.Keys));
            CollectionAssert.AreEquivalent(new uint[] { 2, 3, 4 }, dropped);
            Assert.AreEqual(0, ZoneControlManager.ValidBountyKills(null, 1000).Count);
        }

        [TestMethod]
        public void Edit_SetChangeAndClear()
        {
            var kills = new Dictionary<uint, BountyKillRange>();
            var saves = 0;
            void Save() => saves++;

            Assert.IsNull(ZoneControlManager.ApplyBountyKillEdit(kills, 7, R(300, 800), null, 1000, Save, out var conflict));
            Assert.IsFalse(conflict);
            Assert.AreEqual(800, kills[7].Max);

            Assert.IsNull(ZoneControlManager.ApplyBountyKillEdit(kills, 7, R(400, 400), R(300, 800), 1000, Save, out _));
            Assert.AreEqual(400, kills[7].Min);

            Assert.IsNull(ZoneControlManager.ApplyBountyKillEdit(kills, 7, null, R(400, 400), 1000, Save, out _));
            Assert.IsFalse(kills.ContainsKey(7));
            Assert.AreEqual(3, saves);
        }

        [TestMethod]
        public void Edit_RefusalsChangeNothing()
        {
            var kills = new Dictionary<uint, BountyKillRange> { [7] = R(300, 800) };
            var saves = 0;
            void Save() => saves++;

            Assert.IsNotNull(ZoneControlManager.ApplyBountyKillEdit(kills, 7, R(1, 1), null, 1000, Save, out var conflict));
            Assert.IsTrue(conflict, "the editor saw no override, but there is one");
            Assert.IsNotNull(ZoneControlManager.ApplyBountyKillEdit(kills, 7, R(1, 1), R(300, 801), 1000, Save, out conflict));
            Assert.IsTrue(conflict, "the editor saw a different override");
            Assert.IsNotNull(ZoneControlManager.ApplyBountyKillEdit(kills, 7, R(900, 1001), R(300, 800), 1000, Save, out conflict));
            Assert.IsFalse(conflict, "out of range is not a conflict");
            Assert.IsNotNull(ZoneControlManager.ApplyBountyKillEdit(kills, 7, R(800, 300), R(300, 800), 1000, Save, out _));
            Assert.IsNotNull(ZoneControlManager.ApplyBountyKillEdit(kills, 7, R(300, 800), R(300, 800), 1000, Save, out _), "no change");
            Assert.IsNotNull(ZoneControlManager.ApplyBountyKillEdit(kills, 8, null, null, 1000, Save, out _), "nothing to clear");

            Assert.AreEqual(0, saves);
            Assert.AreEqual(1, kills.Count);
            Assert.AreEqual(300, kills[7].Min);
            Assert.AreEqual(800, kills[7].Max);
        }

        [TestMethod]
        public void Edit_FailedSave_LeavesNothingBehind()
        {
            void Fail() => throw new InvalidOperationException("db down");

            var kills = new Dictionary<uint, BountyKillRange>();
            Assert.ThrowsExactly<InvalidOperationException>(() => ZoneControlManager.ApplyBountyKillEdit(kills, 7, R(300, 800), null, 1000, Fail, out _));
            Assert.AreEqual(0, kills.Count, "a new override is taken off again");

            kills[7] = R(300, 800);
            Assert.ThrowsExactly<InvalidOperationException>(() => ZoneControlManager.ApplyBountyKillEdit(kills, 7, R(1, 1), R(300, 800), 1000, Fail, out _));
            Assert.AreEqual(300, kills[7].Min, "a changed override is put back");
            Assert.AreEqual(800, kills[7].Max);

            Assert.ThrowsExactly<InvalidOperationException>(() => ZoneControlManager.ApplyBountyKillEdit(kills, 7, null, R(300, 800), 1000, Fail, out _));
            Assert.AreEqual(300, kills[7].Min, "a cleared override is put back");

            // and the retry is not refused as "already its kill count"
            Assert.IsNull(ZoneControlManager.ApplyBountyKillEdit(kills, 7, R(1, 1), R(300, 800), 1000, () => { }, out _));
            Assert.AreEqual(1, kills[7].Min);
        }
    }
}
