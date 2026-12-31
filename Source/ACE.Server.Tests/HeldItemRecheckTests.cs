using System;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// An action that looks an item up, waits (a walk, a motion), and then takes the item out by guid must find the same
    /// object again first. These pin that look-up ahead of every removal, in each action that has such a wait.
    /// </summary>
    [TestClass]
    public class HeldItemRecheckTests
    {
        private static readonly string Source = TestSource.Read("ACE.Server", "WorldObjects", "Player_Inventory.cs");

        private static int At(string text, int from, string what)
        {
            var i = Source.IndexOf(text, from, StringComparison.Ordinal);
            Assert.IsTrue(i >= 0, $"{what} not found");
            return i;
        }

        [TestMethod]
        public void Consume_TakesAWholeItemOnlyFromTheObjectPassed()
        {
            var start = At("public bool TryConsumeFromInventoryWithNetworking(WorldObject item, int amount", 0, "the consume method");
            var end = At("public bool TryConsumeFromInventoryWithNetworking(uint wcid", start, "the next method");

            var guard = At("if (!ReferenceEquals(GetInventoryItem(item.Guid), item))", start, "the same-object check");
            var remove = At("TryRemoveFromInventory(item.Guid, out item)", start, "the removal");
            var destroy = At("item.Destroy();", start, "the destroy");

            Assert.IsTrue(guard < remove && remove < destroy && destroy < end, "the item must still be the same object before it is removed and destroyed");
        }

        [TestMethod]
        public void Consume_TakesPartOfAStackOnlyFromTheObjectPassed()
        {
            var start = At("public bool TryConsumeFromInventoryWithNetworking(WorldObject item, int amount", 0, "the consume method");
            var end = At("public bool TryConsumeFromInventoryWithNetworking(uint wcid", start, "the next method");

            var guard = At("if (stack == null || stackRootOwner == null || !ReferenceEquals(stack, item))", start, "the same-object check");
            var adjust = At("AdjustStack(stack, -amount, stackFoundInContainer, stackRootOwner)", start, "the stack change");

            Assert.IsTrue(guard < adjust && adjust < end, "the stack must still be the same object before it is reduced");
        }

        [TestMethod]
        public void PutInContainer_ChecksTheItemBeforeAnyPathTakesItOut()
        {
            var start = At("private bool DoHandleActionPutItemInContainer(", 0, "the move method");

            var guard = At("if (!StillHeldBy(item, itemRootOwner))", start, "the same-object check");
            var fromGround = At("item.CurrentLandblock.RemoveWorldObject(item.Guid", start, "the pickup branch");
            var dequip = At("TryDequipObjectWithNetworking(item.Guid, out _, dequipObjectAction", start, "the worn branch");
            var remove = At("itemRootOwner.TryRemoveFromInventory(item.Guid)", start, "the pack branch");
            var add = At("container.TryAddToInventory(item,", start, "the add");

            Assert.IsTrue(guard < fromGround && guard < dequip && guard < remove, "every branch that takes the item out comes after the check");
            Assert.IsTrue(remove < add, "the item is added after it was taken out");
        }

        [TestMethod]
        public void StillHeldBy_LooksWhereTheOwnerHoldsItems()
        {
            var start = At("private bool StillHeldBy(WorldObject item, Container rootOwner)", 0, "the helper");
            var end = At("private bool DoHandleActionPutItemInContainer(", start, "the next method");
            var body = Source.Substring(start, end - start);

            // an item on the ground has no owner to ask
            StringAssert.Contains(body, "if (rootOwner == null)");
            // the player's own items: carried or worn
            StringAssert.Contains(body, "FindObject(item.Guid, SearchLocations.MyInventory | SearchLocations.MyEquippedItems");
            // another container's contents
            StringAssert.Contains(body, "rootOwner.GetInventoryItem(item.Guid)");
            StringAssert.Contains(body, "return GiveStackStillHeld(item, heldNow);");
        }

        [TestMethod]
        public void Drop_ChecksTheItemAfterTheMotionAndBeforeItIsTakenOut()
        {
            var start = At("public void HandleActionDropItem(uint itemGuid)", 0, "the drop method");
            var end = At("private bool TryDropItem(WorldObject item)", start, "the next method");

            var motion = At("var actionChain = StartPickupChain();", start, "the drop motion");
            var guard = At("if (!StillHeldBy(item, this))", motion, "the same-object check");
            var dequip = At("TryDequipObjectWithNetworking(item.Guid.Full, out _, DequipObjectAction.DropItem)", start, "the worn branch");
            var remove = At("TryRemoveFromInventoryWithNetworking(item.Guid.Full, out _, RemoveFromInventoryAction.DropItem)", start, "the pack branch");
            var drop = At("if (TryDropItem(item))", start, "the drop");

            Assert.IsTrue(motion < guard, "the check runs when the drop lands, not when it was asked for");
            Assert.IsTrue(guard < dequip && guard < remove && dequip < drop && remove < drop && drop < end, "both branches take the item out after the check");
        }

        [TestMethod]
        public void IouTurnIn_HandsNothingOverUnlessTheIouWasTaken()
        {
            var start = At("private void HandleIOUTurnIn(WorldObject target, WorldObject iouToTurnIn)", 0, "the IOU method");

            var room = At("if (!CanAddToInventory(item) && !iouSlotFrees)", start, "the room check");
            // a full pack still takes a plain reward for a single IOU: the IOU's own slot comes free
            At("var iouSlotFrees = (iouToTurnIn.StackSize ?? 1) <= 1 && !item.UseBackpackSlot && HasEnoughBurdenToAddToInventory(item);", start, "the IOU slot rule");
            var take = At("if (!RemoveItemForGive(iouToTurnIn, null, false, null, 1, out _, true))", start, "the checked removal");
            var reward = At("success = TryCreateInInventoryWithNetworking(item);", start, "the reward");
            var end = At("Something isn't quite right with this IOU", start, "the end of the method");

            Assert.IsTrue(room < take, "the IOU is only taken when the reward fits");
            Assert.IsTrue(take < reward && reward < end, "the reward is handed over only after the IOU was taken");

            // a reward that is not handed over is released: no room, the IOU not taken, the add failed
            var releases = 0;
            for (var i = Source.IndexOf("item.Destroy();", room, StringComparison.Ordinal); i >= 0 && i < end; i = Source.IndexOf("item.Destroy();", i + 1, StringComparison.Ordinal))
                releases++;
            Assert.AreEqual(3, releases);
            Assert.IsTrue(At("item.Destroy();", room, "the release for no room") < take);
            Assert.IsTrue(At("item.Destroy();", take, "the release when the IOU was not taken") < reward);
            Assert.IsTrue(At("item.Destroy();", reward, "the release when the add failed") < end);
        }

        [TestMethod]
        public void AUseThatWaits_GoesOnOnlyWithTheObjectStillHeld()
        {
            // a use on a target, after the walk or turn
            var use = TestSource.Read("ACE.Server", "WorldObjects", "Player_Use.cs");
            var walk = use.IndexOf("CreateMoveToChain(target, (success) =>", StringComparison.Ordinal);
            Assert.IsTrue(walk >= 0, "the walk of a use on a target");
            var check = use.IndexOf("if (success && !StillHeldBy(sourceItem, this))", walk, StringComparison.Ordinal);
            var used = use.IndexOf("sourceItem.HandleActionUseOnTarget(this, target);", walk, StringComparison.Ordinal);
            Assert.IsTrue(check > walk && used > check, "the item is checked when the walk ends, before it is used");

            // a gem with a Yes / No: the gem is looked up again on Yes, and its use checks the object itself
            var gem = TestSource.Read("ACE.Server", "WorldObjects", "Gem.cs");
            var answer = gem.IndexOf("void onResponse(bool response, bool _)", StringComparison.Ordinal);
            Assert.IsTrue(answer >= 0, "the answer handler");
            var body = gem.Substring(answer, 500);
            StringAssert.Contains(body, "if (player.FindObject(Guid.Full, Player.SearchLocations.MyInventory) is Gem held)");
            StringAssert.Contains(body, "held.ActOnUse(player, true);");
            Assert.IsFalse(body.Contains("ActOnUse(activator, true)"), "never the object the question was asked for");
            var useGem = gem.IndexOf("public void UseGem(Player player)", StringComparison.Ordinal);
            Assert.IsTrue(useGem >= 0, "the gem's use");
            var same = gem.IndexOf("if (!ReferenceEquals(player.FindObject(Guid.Full, Player.SearchLocations.MyInventory), this))", useGem, StringComparison.Ordinal);
            var cast = gem.IndexOf("if (SpellDID.HasValue)", useGem, StringComparison.Ordinal);
            Assert.IsTrue(same > useGem && cast > same, "the effect comes after the same-object check");

            // food and drink, after the motion
            StringAssert.Contains(TestSource.Read("ACE.Server", "WorldObjects", "Food.cs"),
                "if (!ReferenceEquals(player.FindObject(Guid.Full, Player.SearchLocations.MyInventory), this))");

            // tailoring and essence refills check both items again after the motion, as objects
            foreach (var file in new[] { TestSource.Read("ACE.Server", "Entity", "Tailoring.cs"), TestSource.Read("ACE.Server", "WorldObjects", "PetDevice.cs") })
            {
                StringAssert.Contains(file, "if (!ReferenceEquals(player.FindObject(source.Guid.Full, Player.SearchLocations.MyInventory), source))");
                StringAssert.Contains(file, "if (!ReferenceEquals(player.FindObject(target.Guid.Full, Player.SearchLocations.MyInventory), target))");
            }
        }

        [TestMethod]
        public void AdjustStack_ChangesOnlyTheObjectItsOwnerStillHolds()
        {
            var start = At("private bool AdjustStack(WorldObject stack, int amount, Container container, Container rootContainer)", 0, "the stack change");

            var storage = At("is in your storage now", start, "the storage message");
            var guard = At("if (!StillHeldBy(stack, rootContainer))", start, "the same-object check");
            var change = At("stack.StackSize += amount;", start, "the size change");

            Assert.IsTrue(storage < guard, "a stack that went into storage keeps its own message");
            Assert.IsTrue(guard < change, "the size changes only after the check");
        }

        [TestMethod]
        public void Splits_ReduceTheStackThroughAdjustStack_BeforeTheNewStackIsUsed()
        {
            // into a container: the new stack is announced only after the original was reduced
            var toContainer = At("private bool DoHandleActionStackableSplitToContainer(", 0, "split to container");
            var adjust = At("if (!AdjustStack(stack, -amount, stackFoundInContainer, stackRootOwner))", toContainer, "its stack change");
            var announce = At("Session.Network.EnqueueSend(new GameMessageCreateObject(newStack));", toContainer, "its new stack");
            Assert.IsTrue(adjust < announce);

            // to the ground
            var toGround = At("public void HandleActionStackableSplitTo3D(uint stackId, int amount)", 0, "split to the ground");
            var same = At("out var foundInNow, out _, out _) != stack", toGround, "its same-object check");
            adjust = At("if (!AdjustStack(stack, -amount, stackFoundInContainer, stackRootOwner))", toGround, "its stack change");
            Assert.IsTrue(same < adjust);
            var wieldSplit = Source.IndexOf("public void HandleActionStackableSplitToWield(", StringComparison.Ordinal);
            Assert.IsTrue(wieldSplit < toGround || adjust < wieldSplit, "the ground split's checks are its own, not the wield split's");

            // to a wield slot, after a walk
            var toWield = At("public void HandleActionStackableSplitToWield(uint stackId, EquipMask wieldedLocation, int amount)", 0, "split to wield");
            adjust = At("if (!AdjustStack(stack, -amount, stackFoundInContainer, stackRootOwner))", toWield, "its stack change");
            var wield = At("DoHandleActionGetAndWieldItem(newStack, stackFoundInContainer, stackRootOwner, false, wieldedLocation, true)", toWield, "its wield");
            Assert.IsTrue(adjust < wield);
        }

        [TestMethod]
        public void Merge_FindsBothStacksAgainWhenItLands()
        {
            var start = At("private bool DoHandleActionStackableMerge(WorldObject sourceStack, WorldObject targetStack, int amount)", 0, "the merge");
            var source = At("sourceStack = FindObject(sourceStack.Guid, SearchLocations.LocationsICanMove", start, "the source look-up");
            var target = At("targetStack = FindObject(targetStack.Guid, SearchLocations.LocationsICanMove", start, "the target look-up");
            var whole = At("if (amount == sourceStack.StackSize", start, "the size test");
            Assert.IsTrue(source < whole && target < whole, "sizes are read from the stacks held when the merge lands");
        }

        [TestMethod]
        public void WieldAfterAWalk_ChecksTheItemBeforeItIsTakenOut()
        {
            var start = At("public void HandleActionGetAndWieldItem(uint itemGuid, EquipMask wieldedLocation)", 0, "the wield method");
            var walk = At("CreateMoveToChain(rootOwner ?? item", start, "the walk");
            var guard = At("if (!StillHeldBy(item, rootOwner))", walk, "the same-object check");
            var wield = At("if (DoHandleActionGetAndWieldItem(item, fromContainer, rootOwner, wasEquipped, wieldedLocation))", walk, "the wield");
            Assert.IsTrue(guard < wield);
        }

        [TestMethod]
        public void RefusalText_IsPlainAscii()
        {
            var i = 0;
            var seen = 0;
            while ((i = Source.IndexOf("is no longer there\")", i, StringComparison.Ordinal)) >= 0)
            {
                var lineStart = Source.LastIndexOf('\n', i) + 1;
                foreach (var c in Source.Substring(lineStart, i - lineStart))
                    Assert.IsTrue(c < 128, "text sent to the client must be 7-bit ASCII");
                seen++;
                i++;
            }
            Assert.AreEqual(6, seen, "each of the six re-checks (splits, give, move, wield, drop) tells the player");
        }
    }
}
