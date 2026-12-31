using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Server.Market;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// An item handed to the market keeps its guid, and the object delivered by a claim is built again on that guid. The
    /// client must only ever be sent that guid as the item itself: the broker's window shows each held item as a display
    /// copy under a guid of its own. A claim and a hand-in also wait while an action of the character is under way.
    /// </summary>
    [TestClass]
    public class MarketClaimGuardTests
    {
        private const uint ItemA = 0xF0000A05, ItemB = 0xF0000948;

        private static uint nextGuid;
        private static uint NewGuid() => ++nextGuid;

        [TestMethod]
        public void TheWindow_ShowsEachHeldListing_UnderAGuidOfItsOwn()
        {
            nextGuid = 0x90000000;
            var back = new List<uint>();
            var built = new List<(long Listing, uint Guid)>();
            var next = MarketService.NextShopItems<string>(null, new long[] { 57, 58 }, NewGuid,
                (listing, guid) => { built.Add((listing, guid)); return "copy of " + listing; }, back.Add);

            Assert.AreEqual(2, next.Count);
            CollectionAssert.AreEquivalent(new long[] { 57, 58 }, next.Values.Select(v => v.Listing).ToList());
            Assert.IsFalse(next.ContainsKey(ItemA) || next.ContainsKey(ItemB), "never the guid of a held item");
            Assert.AreEqual(2, next.Keys.Distinct().Count());
            foreach (var (listing, guid) in built)
                Assert.AreEqual(listing, next[guid].Listing, "the copy is built under the guid it is shown under");
            Assert.AreEqual(0, back.Count);
        }

        [TestMethod]
        public void TheWindow_KeepsTheGuidOfAListingItStillShows_AndGivesBackTheRest()
        {
            nextGuid = 0x90000100;
            var shown = new Dictionary<uint, (string Item, long Listing)> { [0x90000001] = ("first", 57), [0x90000002] = ("second", 58) };
            var back = new List<uint>();
            var next = MarketService.NextShopItems(shown, new long[] { 58, 60 }, NewGuid, (listing, guid) => "new " + listing, back.Add);

            Assert.AreEqual(("second", 58L), next[0x90000002], "a listing still held keeps its copy and its guid");
            Assert.AreEqual(("new 60", 60L), next[0x90000101]);
            Assert.AreEqual(2, next.Count);
            CollectionAssert.AreEqual(new uint[] { 0x90000001 }, back, "the guid of a listing no longer held is given back, once");
        }

        [TestMethod]
        public void TheWindow_LeavesOutACopyThatCannotBeBuilt_AndGivesItsGuidBack()
        {
            nextGuid = 0x90000200;
            var back = new List<uint>();
            var next = MarketService.NextShopItems<string>(null, new long[] { 1, 2, 2 }, NewGuid, (listing, guid) => listing == 1 ? null : "ok", back.Add);

            Assert.AreEqual(1, next.Count, "a listing named twice is shown once");
            Assert.AreEqual(2L, next.Values.Single().Listing);
            CollectionAssert.AreEqual(new uint[] { 0x90000201 }, back);

            // no guid to be had: nothing is shown and nothing is given back
            back.Clear();
            // (the allocator returns GuidManager.InvalidGuid then; 0 is refused as well)
            StringAssert.Contains(TestSource.Read("ACE.Server", "Managers", "GuidManager.cs"), "public static uint InvalidGuid { get; } = uint.MaxValue;");
            Assert.AreEqual(uint.MaxValue, MarketService.NoGuidLeft);
            foreach (var noGuid in new[] { uint.MaxValue, ACE.Entity.ObjectGuid.Invalid.Full })
            {
                var built = 0;
                var none = MarketService.NextShopItems<string>(null, new long[] { 1 }, () => noGuid, (listing, guid) => { built++; return "ok"; }, back.Add);
                Assert.AreEqual(0, none.Count);
                Assert.AreEqual(0, built, "no copy is built without a guid");
                Assert.AreEqual(0, back.Count);
            }
        }

        [TestMethod]
        public void TheWindow_IsBuiltFromCopiesUnderTheirOwnGuids_AndGivesThemBackWhenDropped()
        {
            var source = TestSource.Read("ACE.Server", "Market", "MarketService.cs");
            var open = source.IndexOf("public static void OpenShop(", StringComparison.Ordinal);
            var end = source.IndexOf("public static bool TryGetShopItem(", open, StringComparison.Ordinal);
            Assert.IsTrue(open >= 0 && end > open);
            var body = source.Substring(open, end - open);

            var plan = body.IndexOf("NextShopItems(shown,", StringComparison.Ordinal);
            var own = body.IndexOf("shownAs.Id = guid;", plan, StringComparison.Ordinal);
            var made = body.IndexOf("WorldObjectFactory.CreateWorldObject(shownAs)", plan, StringComparison.Ordinal);
            Assert.IsTrue(plan >= 0 && own > plan && made > own, "each copy takes the window's guid before it is built");
            Assert.AreEqual(1, body.Split("WorldObjectFactory.CreateWorldObject(").Length - 1, "no copy is built any other way");
            StringAssert.Contains(body, "GuidManager.NewDynamicGuid().Full");

            // a copy taken out of the window, and a view dropped unused, give their guids back
            var buy = source.IndexOf("public static void ShopBuy(", StringComparison.Ordinal);
            StringAssert.Contains(source.Substring(buy, 1600), "GuidManager.RecycleDynamicGuid(new ObjectGuid(g));");
            StringAssert.Contains(source, "shopViews.TryRemove(kv)) CloseShopView(kv.Value);");
        }

        [TestMethod]
        public void AClaim_DeliversTheItemAsItWasBuilt_AndSavesTheClaimAfterIt()
        {
            var source = TestSource.Read("ACE.Server", "Market", "MarketService.cs");
            var deliver = source.IndexOf("void Deliver()", StringComparison.Ordinal);
            Assert.IsTrue(deliver >= 0, "Deliver not found");

            var built = source.IndexOf("var wo = WorldObjectFactory.CreateWorldObject(dbBiota);", deliver, StringComparison.Ordinal);
            var uniques = source.IndexOf("if (!p.CheckUniques(wo))", deliver, StringComparison.Ordinal);
            var sent = source.IndexOf("p.TryCreateInInventoryWithNetworking(wo)", deliver, StringComparison.Ordinal);
            var save = source.IndexOf("SaveClaim(p, wo, listingId, to, final, 0, false, busyToken, done);", deliver, StringComparison.Ordinal);
            Assert.IsTrue(built > deliver && uniques > built && sent > uniques && save > sent,
                "the item is built from its row, checked, put in the pack, and only then is the claim saved");
        }

        [TestMethod]
        public void Claim_WaitsWhileAnActionOfTheCharacterIsUnderWay()
        {
            Assert.IsFalse(ACE.Server.Market.MarketService.ActionUnderWay(false, false, false, false));
            Assert.IsTrue(ACE.Server.Market.MarketService.ActionUnderWay(true, false, false, false), "a walk to a target");
            Assert.IsTrue(ACE.Server.Market.MarketService.ActionUnderWay(false, true, false, false), "a walk in the other movement mode");
            Assert.IsTrue(ACE.Server.Market.MarketService.ActionUnderWay(false, false, true, false), "a pickup motion");
            Assert.IsTrue(ACE.Server.Market.MarketService.ActionUnderWay(false, false, false, true), "a pickup waiting behind another");

            var source = TestSource.Read("ACE.Server", "Market", "MarketService.cs");
            Assert.IsTrue(ACE.Server.Market.MarketService.ActionUnderWay(false, false, false, false, true, false), "an interrupted walk whose action is not settled yet");
            Assert.IsTrue(ACE.Server.Market.MarketService.ActionUnderWay(false, false, false, false, false, true), "a turn in place or a drop motion");
            StringAssert.Contains(source, "ActionUnderWay(p.IsPlayerMovingTo, p.IsPlayerMovingTo2, p.IsBusy, p.NextPickup != null,");
            StringAssert.Contains(source, "p.MoveToParams?.Callback != null, p.HasDelayedActionPending);");

            var deliver = source.IndexOf("void Deliver()", StringComparison.Ordinal);
            var gate = source.IndexOf("if (!GateLive(p.Guid.Full, busyToken))", deliver, StringComparison.Ordinal);
            var wait = source.IndexOf("if (HasActionUnderWay(p)) { Undo(ClaimWaitsForAction); return; }", deliver, StringComparison.Ordinal);
            var built = source.IndexOf("var wo = WorldObjectFactory.CreateWorldObject(dbBiota);", deliver, StringComparison.Ordinal);
            Assert.IsTrue(deliver >= 0 && gate > deliver && wait > gate && wait < built,
                "the claim is put back (Undo) before any item is built, so it stays collectable");
        }

        [TestMethod]
        public void HandIn_WaitsWhileAnActionOfTheCharacterIsUnderWay()
        {
            var source = TestSource.Read("ACE.Server", "Market", "MarketService.cs");
            var move = source.IndexOf("void Move()", StringComparison.Ordinal);
            var wait = source.IndexOf("else if (HasActionUnderWay(p)) again = StashWaitsForAction;", move, StringComparison.Ordinal);
            var fail = source.IndexOf("MarketDb.SetState(listingId, ListingState.PendingEscrow, ListingState.Failed)", move, StringComparison.Ordinal);
            var remove = source.IndexOf("p.TryRemoveFromInventoryWithNetworking(item.Guid, out var removed", move, StringComparison.Ordinal);
            Assert.IsTrue(move >= 0 && wait > move && wait < fail && fail < remove,
                "the hand-in is refused, and its pending listing failed, before the item leaves the pack");
        }

        [TestMethod]
        public void StopMessages_ArePlainAscii_AndARunOfClaimsStopsOnThem()
        {
            foreach (var text in new[] { ACE.Server.Market.MarketService.ClaimPackFull, ACE.Server.Market.MarketService.ClaimWaitsForAction, ACE.Server.Market.MarketService.StashWaitsForAction })
                foreach (var c in text)
                    Assert.IsTrue(c >= 32 && c < 127, "text sent to the client must be 7-bit ASCII");

            var source = TestSource.Read("ACE.Server", "Market", "MarketService.cs");
            var each = source.IndexOf("public static void ClaimEach(", StringComparison.Ordinal);
            StringAssert.Contains(source.Substring(each, 1200), "msg != ClaimPackFull && !waits");
            StringAssert.Contains(source.Substring(each, 1200), "var waits = msg == ClaimWaitsForAction;");
            StringAssert.Contains(source, "Undo(ClaimPackFull)");
        }

        [TestMethod]
        public void ARunOfHandIns_StopsOnAReplyThatWouldRepeat_AndGoesOnAfterARefusalOfOneItem()
        {
            Assert.IsTrue(MarketService.StashRunStops(0, "The market could not take that right now."), "a general failure");
            Assert.IsTrue(MarketService.StashRunStops(-1, MarketService.StashWaitsForAction), "an action under way");
            Assert.IsFalse(MarketService.StashRunStops(-1, "That item isn't in your pack."), "a refusal of this one item");
            Assert.IsFalse(MarketService.StashRunStops(57, "Taken."), "an item taken");

            var source = TestSource.Read("ACE.Server", "Market", "MarketService.cs");
            var each = source.IndexOf("public static void StashEach(", StringComparison.Ordinal);
            Assert.IsTrue(each >= 0, "StashEach not found");
            StringAssert.Contains(source.Substring(each, 1200), "if (StashRunStops(id, msg) && itemGuids.Count > 0)");
        }

        [TestMethod]
        public void PlayersCollectAtTheBroker_NotByChatCommand()
        {
            var handler = TestSource.Read("ACE.Server", "Command", "Handlers", "MarketCommands.cs");
            var claim = handler.IndexOf("private static void Claim(", StringComparison.Ordinal);
            Assert.IsTrue(claim >= 0, "the chat claim");
            var gate = handler.IndexOf("if (session.AccessLevel <= AccessLevel.Player) { Tagged(session, \"Collect your items from a Market Broker.\"); return; }", claim, StringComparison.Ordinal);
            var collects = handler.IndexOf("MarketService.ClaimEach(", claim, StringComparison.Ordinal);
            Assert.IsTrue(gate > claim && collects > gate, "players are refused before anything is collected");
            Assert.IsFalse(handler.Contains("  /market claim"), "the help does not offer it");

            var bought = MarketService.BuyMessage(BuyResult.Ok, new MarketListing { Name = "Lead Scarab", Price = 3 });
            StringAssert.EndsWith(bought, "Collect it from a Market Broker.");
            Assert.IsFalse(TestSource.Read("ACE.Server", "Market", "MarketService.cs").Contains("/market claim <"), "no tell asks a player to type it");
        }

        [TestMethod]
        public void ATurnInPlace_AndADropMotion_CountAsAnActionUnderWayUntilTheirActionRuns()
        {
            var move = TestSource.Read("ACE.Server", "WorldObjects", "Player_Move.cs");
            var turn = move.IndexOf("var rotateTime = Rotate(target);", StringComparison.Ordinal);
            Assert.IsTrue(turn >= 0, "the turn in place");
            var queued = move.IndexOf("DelayedActionQueued();", turn, StringComparison.Ordinal);
            var action = move.IndexOf("ActionType.PlayerMove_SetLastMoveAndCallCallback", turn, StringComparison.Ordinal);
            var runs = move.IndexOf("DelayedActionRuns();", action, StringComparison.Ordinal);
            var callback = move.IndexOf("callback(true);", action, StringComparison.Ordinal);
            Assert.IsTrue(queued > turn && action > queued && runs > action && callback > runs, "counted when queued, and no longer once the delayed action runs");

            var inventory = TestSource.Read("ACE.Server", "WorldObjects", "Player_Inventory.cs");
            var chain = inventory.IndexOf("private ActionChain StartPickupChain()", StringComparison.Ordinal);
            Assert.IsTrue(chain >= 0, "the drop motion");
            var counted = inventory.IndexOf("DelayedActionQueued();", chain, StringComparison.Ordinal);
            Assert.IsTrue(counted > chain && counted < inventory.IndexOf("return pickupChain;", chain, StringComparison.Ordinal));

            // every chain started there lowers the count first thing in its own action
            var kinds = new[] { "ActionType.PlayerInventory_DropItem, () =>", "ActionType.PlayerInventory_StackableSplitToLandblock, () =>" };
            Assert.AreEqual(kinds.Length, inventory.Split("= StartPickupChain();").Length - 1);
            foreach (var kind in kinds)
            {
                var at = inventory.IndexOf(kind, StringComparison.Ordinal);
                Assert.IsTrue(at >= 0, kind);
                var first = string.Concat(inventory.Substring(at + kind.Length, 80).Where(c => !char.IsWhiteSpace(c)));
                Assert.IsTrue(first.StartsWith("{DelayedActionRuns();", StringComparison.Ordinal), "the count is lowered before anything can return");
            }
        }

        [TestMethod]
        public void ATurnInPlace_NeverLowersTheLastFinishedMove()
        {
            var source = TestSource.Read("ACE.Server", "WorldObjects", "Player_Move.cs");
            var turn = source.IndexOf("ActionType.PlayerMove_SetLastMoveAndCallCallback", StringComparison.Ordinal);
            Assert.IsTrue(turn >= 0);
            StringAssert.Contains(source.Substring(turn, 400), "if (thisMoveToChainNumber > lastCompletedMove)");
        }

    }
}
