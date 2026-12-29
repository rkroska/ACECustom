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
        public void SplitGive_ChecksTheStackBeforeItTakesUnitsOff()
        {
            var source = TestSource.Read("ACE.Server", "WorldObjects", "Player_Inventory.cs");
            var start = source.IndexOf("private bool RemoveItemForGive(", StringComparison.Ordinal);
            Assert.IsTrue(start >= 0, "RemoveItemForGive not found");

            var guard = source.IndexOf("!GiveStackStillHeld(item, FindObject(item.Guid, SearchLocations.MyInventory | SearchLocations.MyEquippedItems", start, StringComparison.Ordinal);
            var adjust = source.IndexOf("AdjustStack(item, -amount, itemFoundInContainer, itemRootOwner)", start, StringComparison.Ordinal);
            var whole = source.IndexOf("// We're giving the whole object", start, StringComparison.Ordinal);

            Assert.IsTrue(guard > start, "the split give must look the stack up again");
            Assert.IsTrue(guard < adjust, "the look-up comes before the stack is reduced");
            Assert.IsTrue(adjust < whole, "both sit in the split branch");

            // a stack that went into account storage keeps its own message from AdjustStack
            StringAssert.Contains(source.Substring(guard - 80, 80), "!(item.Container is VaultPage)");
        }
    }
}
