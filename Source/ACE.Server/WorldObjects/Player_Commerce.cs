using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Entity;
using ACE.Server.Managers;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;

namespace ACE.Server.WorldObjects
{
    partial class Player
    {
        // player buying items from vendor

        /// <summary>
        /// Called when player clicks 'Buy Items'
        /// </summary>
        public void HandleActionBuyItem(uint vendorGuid, List<ItemProfile> items)
        {
            if (IsBusy)
            {
                SendUseDoneEvent(WeenieError.YoureTooBusy);
                return;
            }

            if (IsTrading)
            {
                SendUseDoneEvent(WeenieError.CantDoThatTradeInProgress);
                return;
            }

            var vendor = CurrentLandblock?.GetObject(vendorGuid) as Vendor;

            if (vendor == null)
            {
                SendUseDoneEvent(WeenieError.NoObject);
                return;
            }

            // Player market: "buying" from the broker takes your own item back (MarketService.ShopBuy), at no cost
            if (vendor.GetProperty(PropertyBool.MarketBroker) == true)
            {
                ACE.Server.Market.MarketService.ShopBuy(this, vendor, items.Select(i => i.ObjectGuid));
                SendUseDoneEvent();
                return;
            }

            // if this succeeds, it automatically calls player.FinalizeBuyTransaction()
            vendor.BuyItems_ValidateTransaction(items, this);

            SendUseDoneEvent();
        }

        private static readonly uint coinStackWcid = (uint)ACE.Entity.Enum.WeenieClassName.W_COINSTACK_CLASS;

        /// <summary>
        /// Vendor has validated the transactions and sent a list of items for processing.
        /// </summary>
        public void FinalizeBuyTransaction(Vendor vendor, List<WorldObject> genericItems, List<WorldObject> uniqueItems, uint cost)
        {
            // transaction has been validated by this point

            var currencyWcid = vendor.AlternateCurrency ?? coinStackWcid;

            // pyreal ledger: the currency spent and any currency items bought (trade notes) are VendorBuy. The bought items
            // are saved as they are created and a bank debit with the next character save, like a note withdrawal.
            using var ledgerScope = PyrealLedger.Begin(PyrealLedger.SrcVendorBuy, vendor.WeenieClassId.ToString(), vendor.Name, this, counterpartSaved: true);

            ConsumeCurrency(currencyWcid, cost);

            vendor.MoneyIncome += (int)cost;

            foreach (var item in genericItems)
            {
                var service = item.GetProperty(PropertyBool.VendorService) ?? false;

                if (!service)
                {
                    // errors shouldn't be possible here, since the items were pre-validated, but just in case...
                    if (!TryCreateInInventoryWithNetworking(item))
                    {
                        log.Error($"[VENDOR] {Name}.FinalizeBuyTransaction({vendor.Name}) - couldn't add {item.Name} ({item.Guid}) to player inventory after validation, this shouldn't happen!");

                        item.Destroy();  // cleanup for guid manager
                    }

                    vendor.NumItemsSold++;
                }
                else
                    vendor.ApplyService(item, this);
            }

            foreach (var item in uniqueItems)
            {
                if (TryCreateInInventoryWithNetworking(item))
                {
                    vendor.UniqueItemsForSale.Remove(item.Guid);

                    // this was only for when the unique item was sold to the vendor,
                    // to determine when the item should rot on the vendor. it gets removed now
                    item.SoldTimestamp = null;

                    vendor.NumItemsSold++;
                }
                else
                    log.Error($"[VENDOR] {Name}.FinalizeBuyTransaction({vendor.Name}) - couldn't add {item.Name} ({item.Guid}) to player inventory after validation, this shouldn't happen!");
            }

            Session.Network.EnqueueSend(new GameMessageSound(Guid, Sound.PickUpItem));

            if (ServerConfig.player_receive_immediate_save.Value)
                RushNextPlayerSave(5);

            vendor.ApproachVendor(this, VendorType.Buy, /*justSpentAmount=*/cost);
        }

        // player selling items to vendor

        // whereas most of the logic for buying items is in vendor,
        // most of the logic for selling items is located in player_commerce
        // the functions have similar structure, just in different places
        // there's really no point in there being differences in location,
        // and it might be better to move them all to vendor for consistency.

        /// <summary>
        /// Called when player clicks 'Sell Items'
        /// </summary>
        public void HandleActionSellItem(uint vendorGuid, List<ItemProfile> itemProfiles)
        {
            if (IsBusy)
            {
                SendUseDoneEvent(WeenieError.YoureTooBusy);
                return;
            }

            // Player market: "selling" to the broker pays nothing; each item goes into the account's market stash
            // (MarketService.Stash), one at a time, then her window is refreshed to show it. Ahead of the bank lock: nothing is paid.
            if (CurrentLandblock?.GetObject(vendorGuid) is Vendor broker && broker.GetProperty(PropertyBool.MarketBroker) == true)
            {
                // release the client's sell lock now (a vendor that takes nothing sends this too); whatever is taken leaves the
                // pack as each stash finishes, and Stash re-checks every item, so moving it meanwhile is safe
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, Guid.Full));
                var brokerName = broker.Name;
                void Tell(string msg) => Session?.Network?.EnqueueSend(new GameMessageSystemChat($"{brokerName} tells you, \"{msg}\"", ChatMessageType.Tell));
                var take = new Queue<uint>();
                foreach (var profile in itemProfiles.GroupBy(i => i.ObjectGuid).Select(g => g.First()))
                {
                    var item = FindObject(profile.ObjectGuid, SearchLocations.MyInventory, out _, out _, out _);
                    if (item == null) continue;
                    var refusal = ACE.Server.Market.MarketService.BrokerTakeRefusal(item, profile.Amount);
                    if (refusal != null) { Tell($"{item.Name}: {refusal}"); continue; }
                    take.Enqueue(item.Guid.Full);
                }
                SendUseDoneEvent();
                if (take.Count == 0) return;
                ACE.Server.Market.MarketService.StashEach(this, take, Tell,
                    () => { if (LastOpenedContainerId == broker.Guid && !broker.IsDestroyed) ACE.Server.Market.MarketService.OpenShop(this, broker); });
                return;
            }

            // bank lock (/banklock): a sale is paid into the bank, which takes nothing in while locked - so nothing is sold
            if (IsBankLocked)
            {
                Session.Network.EnqueueSend(new GameMessageSystemChat("Vendors pay into your bank, and your bank is locked.", ChatMessageType.Broadcast));
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, Guid.Full));
                SendUseDoneEvent();
                return;
            }

            var vendor = CurrentLandblock?.GetObject(vendorGuid) as Vendor;

            if (vendor == null)
            {
                SendUseDoneEvent(WeenieError.NoObject);
                return;
            }


            // diagnostic timing, toggled with /modifybool vendor_sell_timing_log
            var timingStart = ServerConfig.vendor_sell_timing_log.Value ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            var timingQueueStart = timingStart != 0 ? ACE.Database.DatabaseManager.Shard.QueueCount : 0;

            // false = the old per-item database save and remove, toggled with /modifybool vendor_sell_batched_saves
            var batched = ServerConfig.vendor_sell_batched_saves.Value;

            // perform validations on requested sell items,
            // and filter to list of validated items

            // one difference between sell and buy is here.
            // when an itemProfile is invalid in buy, the entire transaction is failed immediately.
            // when an itemProfile is invalid in sell, we just remove the invalid itemProfiles, and continue onwards
            // this might not be the best for safety, and it's a tradeoff between safety and player convenience
            // should we fail the entire transaction (similar to buy), if there are any invalids in the transaction request?

            var sellList = VerifySellItems(itemProfiles, vendor);

            var verifiedMs = timingStart != 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(timingStart).TotalMilliseconds : 0;

            if (sellList.Count == 0)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, Guid.Full));
                SendUseDoneEvent();
                return;
            }

            // remove sell items from player inventory
            // when batched, the database save and the encumbrance update are done once for the whole sale, below
            var soldItems = new List<WorldObject>(sellList.Count);

            foreach (var item in sellList.Values)
            {
                if (TryRemoveFromInventoryWithNetworking(item.Guid, out _, RemoveFromInventoryAction.SellItem, deferSave: batched, sendEncumbranceUpdate: !batched)
                    || TryDequipObjectWithNetworking(item.Guid, out _, DequipObjectAction.SellItem, deferSave: batched, sendEncumbranceUpdate: !batched))
                {
                    Session.Network.EnqueueSend(new GameEventItemServerSaysContainId(Session, item, vendor));
                    soldItems.Add(item);
                }
                else
                    log.WarnFormat("[VENDOR] Item 0x{0:X8}:{1} for player {2} not found in HandleActionSellItem.", item.Guid.Full, item.Name, Name); // This shouldn't happen
            }

            if (soldItems.Count == 0)
            {
                Session.Network.EnqueueSend(new GameEventInventoryServerSaveFailed(Session, Guid.Full));
                SendUseDoneEvent();
                return;
            }

            var removedMs = timingStart != 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(timingStart).TotalMilliseconds : 0;

            if (batched)
            {
                Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.EncumbranceVal, EncumbranceVal ?? 0));

                // Persist the removal before the vendor queues the database delete (the shard save queue is FIFO).
                // If that delete fails, the rows no longer point at this player, so the items can't come back on login.
                DeepSaveSoldItems(soldItems);
            }

            var savedMs = timingStart != 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(timingStart).TotalMilliseconds : 0;

            // calculate pyreals to receive, only for items that actually left the player
            var payoutCoinAmount = vendor.CalculatePayoutCoinAmount(soldItems);

            vendor.MoneyOutflow = (int)Math.Min(int.MaxValue, (long)vendor.MoneyOutflow + payoutCoinAmount);

            // send the list of items to the vendor
            // for the vendor to determine what to do with each item (resell, destroy)
            vendor.ProcessItemsForPurchase(this, soldItems, batched, timingStart);

            var processedMs = timingStart != 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(timingStart).TotalMilliseconds : 0;

            // Deposit to bank.
            using (PyrealLedger.BeginFor(PyrealLedger.SrcVendorSell, vendor, this))
            {
                PyrealLedger.OnItemsSold(this, vendor, soldItems);

                BankedPyreals = (BankedPyreals ?? 0) + payoutCoinAmount;
            }
            Session.Network.EnqueueSend(new GameMessageSystemChat($"Sold items for {payoutCoinAmount:N0} pyreals (deposited to bank).", ChatMessageType.System));
            UpdateCoinValue();

            Session.Network.EnqueueSend(new GameMessageSound(Guid, Sound.PickUpItem));

            // the sold items' rows are about to be deleted, so don't leave the payout waiting on the periodic save
            if (ServerConfig.player_receive_immediate_save.Value)
                RushNextPlayerSave(5);

            if (timingStart != 0)
            {
                var totalMs = System.Diagnostics.Stopwatch.GetElapsedTime(timingStart).TotalMilliseconds;

                log.Info($"[VENDOR TIMING] ({(batched ? "batched" : "legacy")}) {Name} sold {soldItems.Count} of {itemProfiles.Count} item(s) to {vendor.Name} (0x{vendor.Guid}): {totalMs:F1} ms on the world thread " +
                    $"(verify {verifiedMs:F1}, remove {removedMs - verifiedMs:F1}, save enqueue {savedMs - removedMs:F1}, vendor process {processedMs - savedMs:F1} incl. list build {vendor.LastApproachVendorBuildMs:F1}) | " +
                    $"vendor list sent: {vendor.LastApproachVendorItemCount} item(s), {vendor.LastApproachVendorBytes:N0} bytes | shard queue {timingQueueStart} -> {ACE.Database.DatabaseManager.Shard.QueueCount}");
            }

            SendUseDoneEvent();
        }

        /// <summary>
        /// Filters the list of ItemProfiles the player is attempting to sell to the vendor
        /// to the list of verified WorldObjects in the player's inventory w/ validations
        /// </summary>
        private Dictionary<uint, WorldObject> VerifySellItems(List<ItemProfile> sellItems, Vendor vendor)
        {
            var allPossessions = GetAllPossessions().ToDictionary(i => i.Guid.Full, i => i);

            var acceptedItemTypes = (ItemType)(vendor.MerchandiseItemTypes ?? 0);

            var verified = new Dictionary<uint, WorldObject>();

            foreach (var sellItem in sellItems)
            {
                if (!allPossessions.TryGetValue(sellItem.ObjectGuid, out var wo))
                {
                    log.Warn($"[VENDOR] {Name} tried to sell item {sellItem.ObjectGuid:X8} not in their inventory to {vendor.Name}");
                    continue;
                }

                // verify item profile (unique guids, amount)
                if (verified.ContainsKey(wo.Guid.Full))
                {
                    log.Warn($"[VENDOR] {Name} tried to sell duplicate item {wo.Name} ({wo.Guid}) to {vendor.Name}");
                    continue;
                }

                if (!sellItem.IsValidAmount)
                {
                    log.Warn($"[VENDOR] {Name} tried to sell {sellItem.Amount}x {wo.Name} ({wo.Guid}) to {vendor.Name}");
                    continue;
                }

                if (sellItem.Amount > (wo.StackSize ?? 1))
                {
                    log.Warn($"[VENDOR] {Name} tried to sell {sellItem.Amount}x {wo.Name} ({wo.Guid}) to {vendor.Name}, but they only have {wo.StackSize ?? 1}x");
                    continue;
                }

                // verify wo / vendor / player properties - an earned augmentation gem is never bought, whatever its properties say:
                // it is bound to its earner (owner 2026-12-05, AugGems.Protect)
                if ((acceptedItemTypes & wo.ItemType) == 0 || !wo.IsSellable || wo.Retained || ACE.Server.Managers.ZoneControl.AugGems.IsEarnedGem(wo))
                {
                    var itemName = (wo.StackSize ?? 1) > 1 ? wo.GetPluralName() : wo.Name;
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"The {itemName} is unsellable.")); // retail message did not include item name, leaving in that for now.
                    continue;
                }

                if (wo.Value < 1)
                {
                    var itemName = (wo.StackSize ?? 1) > 1 ? wo.GetPluralName() : wo.Name;
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"The {itemName} has no value and cannot be sold.")); // retail message did not include item name, leaving in that for now.
                    continue;
                }

                if (IsTrading && wo.IsBeingTradedOrContainsItemBeingTraded(ItemsInTradeWindow))
                {
                    var itemName = (wo.StackSize ?? 1) > 1 ? wo.GetPluralName() : wo.Name;
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"You cannot sell that! The {itemName} is currently being traded.")); // custom message?
                    continue;
                }

                if (wo is Container container && container.Inventory.Count > 0)
                {
                    var itemName = (wo.StackSize ?? 1) > 1 ? wo.GetPluralName() : wo.Name;
                    Session.Network.EnqueueSend(new GameEventCommunicationTransientString(Session, $"You cannot sell that! The {itemName} must be empty.")); // custom message?
                    continue;
                }

                verified.Add(wo.Guid.Full, wo);
            }

            return verified;
        }

        internal void UpdateCoinValue(bool sendUpdateMessageIfChanged = true)   // internal: VaultManager.Anywhere moves coins without a drag
        {
            long coins = 0;

            foreach (var coinStack in GetInventoryItemsOfTypeWeenieType(WeenieType.Coin))
                coins += coinStack.Value ?? 0;

            // Include banked pyreals for total wealth display
            coins += BankedPyreals ?? 0;

            // Clamp for safe display as int
            if (coins > int.MaxValue)
                coins = int.MaxValue;

            if (sendUpdateMessageIfChanged && CoinValue == (int)coins)
                sendUpdateMessageIfChanged = false;

            CoinValue = (int)coins;

            if (sendUpdateMessageIfChanged)
                Session.Network.EnqueueSend(new GameMessagePrivateUpdatePropertyInt(this, PropertyInt.CoinValue, CoinValue ?? 0));
        }

        private void ConsumeCurrency(uint currentWcid, uint amount)
        {
            if (currentWcid == 0 || amount == 0) return;

            long inventoryAmount = 0;

            if (currentWcid == coinStackWcid)
            {
                foreach (var coinStack in GetInventoryItemsOfWCID(coinStackWcid)) inventoryAmount += coinStack.Value ?? 0;
                long takeFromInventory = Math.Min(amount, inventoryAmount);
                long takeFromBank = amount - takeFromInventory;

                if (takeFromInventory > 0)
                    TryConsumeFromInventoryWithNetworking(currentWcid, (int)takeFromInventory);

                if (takeFromBank > 0)
                {
                    BankedPyreals ??= 0;
                    BankedPyreals -= takeFromBank;
                    UpdateCoinValue();
                }
            }
            else if (currentWcid == 20630) // MMD Note
            {
                inventoryAmount = GetNumInventoryItemsOfWCID(currentWcid);
                long takeFromInventory = Math.Min(amount, inventoryAmount);
                long takeFromBank = amount - takeFromInventory;

                if (takeFromInventory > 0)
                    TryConsumeFromInventoryWithNetworking(currentWcid, (int)takeFromInventory);

                if (takeFromBank > 0)
                {
                    // Each MMD is worth 250,000 pyreals
                    long pyrealsNeeded = takeFromBank * 250000;
                    BankedPyreals ??= 0;
                    BankedPyreals -= pyrealsNeeded;
                    UpdateCoinValue();
                }
            }
            else if (currentWcid == 300004) // Enlightened Coin
            {
                inventoryAmount = GetNumInventoryItemsOfWCID(currentWcid);
                long takeFromInventory = Math.Min(amount, inventoryAmount);
                long takeFromBank = amount - takeFromInventory;

                if (takeFromInventory > 0)
                    TryConsumeFromInventoryWithNetworking(currentWcid, (int)takeFromInventory);

                if (takeFromBank > 0)
                {
                    BankedEnlightenedCoins ??= 0;
                    BankedEnlightenedCoins -= takeFromBank;
                }
            }
            else if (currentWcid == 300003) // Weakly Enlightened Coin
            {
                inventoryAmount = GetNumInventoryItemsOfWCID(currentWcid);
                long takeFromInventory = Math.Min(amount, inventoryAmount);
                long takeFromBank = amount - takeFromInventory;

                if (takeFromInventory > 0)
                    TryConsumeFromInventoryWithNetworking(currentWcid, (int)takeFromInventory);

                if (takeFromBank > 0)
                {
                    BankedWeaklyEnlightenedCoins ??= 0;
                    BankedWeaklyEnlightenedCoins -= takeFromBank;
                }
            }
            else if (currentWcid == PRESTIGE_COIN_WCID) // Prestige Coin (2026-10-04): pack first, then the bank
            {
                inventoryAmount = GetNumInventoryItemsOfWCID(currentWcid);
                long takeFromInventory = Math.Min(amount, inventoryAmount);
                long takeFromBank = amount - takeFromInventory;

                if (takeFromInventory > 0)
                    TryConsumeFromInventoryWithNetworking(currentWcid, (int)takeFromInventory);

                if (takeFromBank > 0)
                {
                    BankedPrestigeCoins ??= 0;
                    BankedPrestigeCoins -= takeFromBank;
                }
            }
            else
            {
                // Anything else just gets consumed from inventory.
                TryConsumeFromInventoryWithNetworking(currentWcid, (int)amount);
            }
        }

        /// <summary>
        /// Spend pyreals from inventory coin stacks then banked pyreals (same pools as CoinValue / vendors). Returns false if total wealth is insufficient.
        /// </summary>
        public bool TrySpendPyreals(long amount, string ledgerSource = null, string ledgerKey = "", string ledgerName = "")
        {
            if (amount <= 0)
                return true;

            using var ledgerScope = ledgerSource != null ? PyrealLedger.Begin(ledgerSource, ledgerKey, ledgerName, this) : default;

            UpdateCoinValue(false);
            if ((CoinValue ?? 0) < amount)
                return false;

            // CoinValue is int-capped; successful spend fits uint after the check above.
            ConsumeCurrency(coinStackWcid, (uint)amount);
            return true;
        }
    }
}
