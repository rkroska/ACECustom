using System;
using System.Collections.Generic;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.WorldObjects;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// A give looks its item up, walks to the target, then removes the item. A partial give needs the same object,
    /// still held, when it lands.
    /// </summary>
    [TestClass]
    public class GiveStackRecheckTests
    {
        private static uint nextGuid = 0x8F200001;

        private static WorldObject Stack(int size)
        {
            var w = new Weenie
            {
                WeenieClassId = 990001, ClassName = "testgivestack", WeenieType = WeenieType.Stackable,
                PropertiesInt = new Dictionary<PropertyInt, int> { [PropertyInt.MaxStackSize] = 1000 },
                PropertiesString = new Dictionary<PropertyString, string> { [PropertyString.Name] = "Test Stack" },
            };
            var wo = ACE.Server.Factories.WorldObjectFactory.CreateWorldObject(w, new ACE.Entity.ObjectGuid(nextGuid++));
            wo.SetStackSize(size);
            return wo;
        }

        [TestMethod]
        public void StillHeld_WhenTheSearchReturnsTheSameObject()
        {
            var stack = Stack(100);
            Assert.IsTrue(Player.GiveStackStillHeld(stack, stack));
        }

        [TestMethod]
        public void NotHeld_WhenTheStackLeftThePack()
        {
            // the guid is no longer found on the giver
            Assert.IsFalse(Player.GiveStackStillHeld(Stack(100), null));
        }

        [TestMethod]
        public void NotHeld_WhenAnotherObjectAnswersToTheSearch()
        {
            Assert.IsFalse(Player.GiveStackStillHeld(Stack(100), Stack(100)));
            Assert.IsFalse(Player.GiveStackStillHeld(null, null));
        }

        [TestMethod]
        public void NotHeld_WhenAWholeStackWasReplacedUnderTheSameGuid()
        {
            // a whole-stack give: the object now held under the guid is not the one the give looked up
            var captured = Stack(100);
            var heldNow = ACE.Server.Factories.WorldObjectFactory.CreateWorldObject(captured.Weenie, captured.Guid);
            heldNow.SetStackSize(1);
            Assert.AreEqual(captured.Guid, heldNow.Guid);
            Assert.IsFalse(Player.GiveStackStillHeld(captured, heldNow));
        }

        [TestMethod]
        public void Give_ChecksTheItemBeforeAnyPathTakesIt()
        {
            var source = TestSource.Read("ACE.Server", "WorldObjects", "Player_Inventory.cs");
            var start = source.IndexOf("private bool RemoveItemForGive(", StringComparison.Ordinal);
            Assert.IsTrue(start >= 0, "RemoveItemForGive not found");

            var guard = source.IndexOf("!GiveStackStillHeld(item, FindObject(item.Guid, SearchLocations.MyInventory | SearchLocations.MyEquippedItems", start, StringComparison.Ordinal);
            var split = source.IndexOf("if (splitting) // We're splitting a stack", start, StringComparison.Ordinal);
            var adjust = source.IndexOf("AdjustStack(item, -amount, itemFoundInContainer, itemRootOwner)", start, StringComparison.Ordinal);
            var whole = source.IndexOf("// We're giving the whole object", start, StringComparison.Ordinal);
            var dequip = source.IndexOf("TryDequipObjectWithNetworking(item.Guid", start, StringComparison.Ordinal);
            var remove = source.IndexOf("TryRemoveFromInventoryWithNetworking(item.Guid, out _, RemoveFromInventoryAction.GiveItem)", start, StringComparison.Ordinal);

            Assert.IsTrue(guard > start, "the give must look the item up again");
            Assert.IsTrue(split > guard, "the look-up comes before the split branch, so every path passes it");
            Assert.IsTrue(split < adjust && adjust < whole, "the split branch reduces the stack after the look-up");
            Assert.IsTrue(whole < dequip && whole < remove, "the worn and whole-item paths come after the look-up");

            // only a stack being split that went into account storage keeps its own message from AdjustStack
            StringAssert.Contains(source.Substring(guard - 80, 80), "!(splitting && item.Container is VaultPage)");
        }
    }
}
