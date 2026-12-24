using ACE.Common;
using ACE.Database;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Factories;
using ACE.Server.Managers;
using ACE.Server.Network.GameEvent.Events;
using log4net;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// ** Buy Data Flow **
    ///
    /// Player.HandleActionBuyItem -> Vendor.BuyItems_ValidateTransaction -> Player.FinalizeBuyTransaction -> Vendor.BuyItems_FinalTransaction
    ///     
    /// </summary>
    public class Vendor : Creature
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public readonly Dictionary<ObjectGuid, WorldObject> DefaultItemsForSale = new Dictionary<ObjectGuid, WorldObject>();

        // unique items purchased from other players
        public readonly Dictionary<ObjectGuid, WorldObject> UniqueItemsForSale = new Dictionary<ObjectGuid, WorldObject>();

        private bool inventoryloaded { get; set; }

        /// <summary>
        ///  The last player who used this vendor
        /// </summary>
        private WorldObjectInfo lastPlayerInfo { get; set; }

        public uint? AlternateCurrency
        {
            get => GetProperty(PropertyDataId.AlternateCurrency);
            set { if (!value.HasValue) RemoveProperty(PropertyDataId.AlternateCurrency); else SetProperty(PropertyDataId.AlternateCurrency, value.Value); }
        }

        /// <summary>
        /// A new biota be created taking all of its values from weenie.
        /// </summary>
        public Vendor(Weenie weenie, ObjectGuid guid) : base(weenie, guid)
        {
            SetEphemeralValues();
        }

        /// <summary>
        /// Restore a WorldObject from the database.
        /// </summary>
        public Vendor(Biota biota) : base(biota)
        {
            SetEphemeralValues();
        }

        private void SetEphemeralValues()
        {
            ObjectDescriptionFlags |= ObjectDescriptionFlag.Vendor;

            if (!ServerConfig.vendor_shop_uses_generator.Value)
            {
                GeneratorProfiles.RemoveAll(p => p.Biota.WhereCreate.HasFlag(RegenLocationType.Shop));
            }

            OpenForBusiness = ValidateVendorRequirements();
        }

        private bool ValidateVendorRequirements()
        {
            var success = true;

            var currencyWCID = AlternateCurrency ?? (uint)ACE.Entity.Enum.WeenieClassName.W_COINSTACK_CLASS;
            var currencyWeenie = DatabaseManager.World.GetCachedWeenie(currencyWCID);
            if (currencyWeenie == null)
            {
                var errorMsg = $"WCID {currencyWCID}{(AlternateCurrency.HasValue ? ", which comes from PropertyDataId.AlternateCurrency," : "")} is not found in the database, Vendor has been disabled as a result!";
                log.Error($"[VENDOR] {Name} (0x{Guid}:{WeenieClassId}) Currency {errorMsg}");
                success = false;
            }

            if (!MerchandiseItemTypes.HasValue)
            {
                log.Error($"[VENDOR] {Name} (0x{Guid}:{WeenieClassId}) MerchandiseItemTypes is NULL, Vendor has been disabled as a result!");
                success = false;
            }

            if (!MerchandiseMinValue.HasValue)
            {
                log.Error($"[VENDOR] {Name} (0x{Guid}:{WeenieClassId}) MerchandiseMinValue is NULL, Vendor has been disabled as a result!");
                success = false;
            }

            if (!MerchandiseMaxValue.HasValue)
            {
                log.Error($"[VENDOR] {Name} (0x{Guid}:{WeenieClassId}) MerchandiseMaxValue is NULL, Vendor has been disabled as a result!");
                success = false;
            }

            if (!BuyPrice.HasValue)
            {
                log.Error($"[VENDOR] {Name} (0x{Guid}:{WeenieClassId}) BuyPrice is NULL, Vendor has been disabled as a result!");
                success = false;
            }

            if (!SellPrice.HasValue)
            {
                log.Error($"[VENDOR] {Name} (0x{Guid}:{WeenieClassId}) SellPrice is NULL, Vendor has been disabled as a result!");
                success = false;
            }

            return success;
        }

        /// <summary>
        /// Populates this vendor's DefaultItemsForSale
        /// </summary>
        private void LoadInventory()
        {
            if (inventoryloaded) return;

            var itemsForSale = new Dictionary<(uint weenieClassId, int paletteTemplate, double shade), uint>();

            foreach (var item in Biota.PropertiesCreateList.Where(x => x.DestinationType == DestinationType.Shop))
                LoadInventoryItem(itemsForSale, item.WeenieClassId, item.Palette, item.Shade, item.StackSize);

            //if (Biota.PropertiesGenerator != null && !ServerConfig.vendor_shop_uses_generator.Value)
            //{
            //    foreach (var item in Biota.PropertiesGenerator.Where(x => x.WhereCreate.HasFlag(RegenLocationType.Shop)))
            //        LoadInventoryItem(itemsForSale, item.WeenieClassId, (int?)item.PaletteId, item.Shade, item.StackSize);
            //}

            inventoryloaded = true;
        }

        private void LoadInventoryItem(Dictionary<(uint weenieClassId, int paletteTemplate, double shade), uint> itemsForSale,
            uint weenieClassId, int? palette, float? shade, int? stackSize)
        {
            //var itemProfile = (weenieClassId, palette ?? 0, shade ?? 0);

            // let's skip dupes if there are any
            //if (itemsForSale.ContainsKey(itemProfile))
            //    return;

            var wo = WorldObjectFactory.CreateNewWorldObject(weenieClassId);

            if (wo == null) return;

            if (palette > 0)
                wo.PaletteTemplate = palette;

            if (shade > 0)
                wo.Shade = shade;

            wo.ContainerId = Guid.Full;

            wo.CalculateObjDesc();

            //itemsForSale.Add(itemProfile, wo.Guid.Full);

            wo.VendorShopCreateListStackSize = stackSize ?? -1;

            DefaultItemsForSale.Add(wo.Guid, wo);
        }

        public void AddDefaultItem(WorldObject item)
        {
            var existing = GetDefaultItemsByWcid(item.WeenieClassId);

            // add to existing stack?
            if (existing.Count > 0)
            {
                // an item bounty only joins a stack with the same terms (stacks since 2026-12-04, ItemBounties.StacksMatch)
                var stackLeft = existing.FirstOrDefault(i => (i.StackSize ?? 1) < (i.MaxStackSize ?? 1) && ItemBounties.StacksMatch(item, i)
                    && ACE.Server.Entity.GearEssences.VengeanceStacksMatch(item, i));
                if (stackLeft != null)
                {
                    stackLeft.SetStackSize((stackLeft.StackSize ?? 1) + 1);
                    return;
                }
            }

            // create new item
            item.ContainerId = Guid.Full;

            item.CalculateObjDesc();

            DefaultItemsForSale.Add(item.Guid, item);
        }

        /// <summary>
        /// Helper function to replace the previous 'AllItemsForSale' combiner
        /// While AllItemsForSale was a useful concept, it was only used in 2 places, and was inefficient
        /// </summary>
        public void forEachItem(Action<WorldObject> action)
        {
            foreach (var kvp in DefaultItemsForSale)
                action(kvp.Value);

            foreach (var kvp in UniqueItemsForSale)
                action(kvp.Value);
        }

        public List<WorldObject> GetDefaultItemsByWcid(uint wcid)
        {
            return DefaultItemsForSale.Values.Where(i => i.WeenieClassId == wcid).ToList();
        }

        /// <summary>
        /// Searches the vendor's inventory for an item
        /// </summary>
        public bool TryGetItemForSale(ObjectGuid itemGuid, out WorldObject itemForSale)
        {
            return DefaultItemsForSale.TryGetValue(itemGuid, out itemForSale) || UniqueItemsForSale.TryGetValue(itemGuid, out itemForSale);
        }

        /// <summary>
        /// This is raised by Player.HandleActionUseItem.<para />
        /// The item does not exist in the players possession.<para />
        /// If the item was outside of range, the player will have been commanded to move using DoMoveTo before ActOnUse is called.<para />
        /// When this is called, it should be assumed that the player is within range.
        /// </summary>
        public override void ActOnUse(WorldObject wo)
        {
            var player = wo as Player;
            if (player == null) return;

            if (player.IsBusy)
            {
                player.SendWeenieError(WeenieError.YoureTooBusy);
                return;
            }

            if (!OpenForBusiness || !ValidateVendorRequirements())
            {
                // should there be some sort of feedback to player here?
                return;
            }

            // Player market: the broker's window shows only this player's own items (MarketService.OpenShop)
            if (GetProperty(PropertyBool.MarketBroker) == true)
            {
                Rotate(player);
                ACE.Server.Market.MarketService.OpenShop(player, this);
                // same close check as a normal vendor, so walking away clears LastOpenedContainerId (no far-away reopen)
                StartCloseCheck(player);
                return;
            }

            var rotateTime = Rotate(player);    // vendor rotates towards player

            // TODO: remove this when DelayManager is not forward propagating current tick time

            var actionChain = new ActionChain();
            actionChain.AddDelaySeconds(0.001f);  // force to run after rotate.EnqueueBroadcastAction
            actionChain.AddAction(this, ActionType.Vendor_LoadInventory, LoadInventory);
            actionChain.AddDelaySeconds(rotateTime);
            actionChain.AddAction(this, ActionType.Vendor_Approach, () => ApproachVendor(player, VendorType.Open));
            actionChain.EnqueueChain();

            StartCloseCheck(player);
        }

        private void StartCloseCheck(Player player)
        {
            if (lastPlayerInfo == null)
            {
                var closeChain = new ActionChain();
                closeChain.AddDelaySeconds(closeInterval);
                closeChain.AddAction(this, ActionType.Vendor_CheckClose, CheckClose);
                closeChain.EnqueueChain();
            }

            lastPlayerInfo = new WorldObjectInfo(player);
        }

        /// <summary>
        /// Sends the latest vendor inventory list to player, rotates vendor towards player, and performs the appropriate emote.
        /// </summary>
        /// <param name="action">The action performed by the player</param>
        /// <param name="justSpentAmount">The amount of currency that was just spent (if this is being done as part of a vendor update)</param>
        // Filled in by ApproachVendor while vendor_sell_timing_log is enabled
        public int LastApproachVendorItemCount { get; private set; }
        public long LastApproachVendorBytes { get; private set; }
        public double LastApproachVendorBuildMs { get; private set; }

        /// <summary>Player market: opens this vendor's window showing <paramref name="items"/> (display copies kept by
        /// MarketService) instead of its own stock.</summary>
        public void ApproachMarketShop(Player player, IReadOnlyList<WorldObject> items)
        {
            player.Session?.Network.EnqueueSend(new GameEventApproachVendor(player.Session, this, 0, items));
            player.LastOpenedContainerId = Guid;
            // the window opens after a database read: the close check started on use may have ended meanwhile, so arm it
            // again, or walking away would leave the window open with nothing to close it
            StartCloseCheck(player);
        }

        public void ApproachVendor(Player player, VendorType action = VendorType.Undef, long justSpentAmount = 0)
        {
            RotUniques();

            if (ServerConfig.vendor_sell_timing_log.Value)
            {
                var buildStart = System.Diagnostics.Stopwatch.GetTimestamp();
                var approachVendor = new GameEventApproachVendor(player.Session, this, justSpentAmount);
                LastApproachVendorBuildMs = System.Diagnostics.Stopwatch.GetElapsedTime(buildStart).TotalMilliseconds;
                LastApproachVendorItemCount = DefaultItemsForSale.Count + UniqueItemsForSale.Count;
                LastApproachVendorBytes = approachVendor.Data.Length;

                player.Session.Network.EnqueueSend(approachVendor);
            }
            else
                player.Session.Network.EnqueueSend(new GameEventApproachVendor(player.Session, this, justSpentAmount));

            var rotateTime = Rotate(player); // vendor rotates to player

            if (action != VendorType.Undef)
                DoVendorEmote(action, player);

            player.LastOpenedContainerId = Guid;
        }

        public void DoVendorEmote(VendorType vendorType, WorldObject player)
        {
            switch (vendorType)
            {
                case VendorType.Open:
                    EmoteManager.DoVendorEmote(vendorType, player);
                    break;

                case VendorType.Buy:    // player buys item from vendor
                    EmoteManager.DoVendorEmote(vendorType, player);
                    break;

                case VendorType.Sell:   // player sells item to vendor
                    EmoteManager.DoVendorEmote(vendorType, player);
                    break;

                default:
                    log.Warn($"Vendor.DoVendorEmote - Encountered Unhandled VendorType {vendorType} for {Name} ({WeenieClassId})");
                    break;
            }
        }

        private static readonly float closeInterval = 1.5f;

        /// <summary>
        /// After a player approaches a vendor, this is called every closeInterval seconds
        /// to see if the player is still within the UseRadius of the vendor.
        /// 
        /// If the player has moved away, the vendor Close emote is called (waving goodbye, saying farewell)
        /// </summary>
        public void CheckClose()
        {
            if (lastPlayerInfo == null)
                return;

            var lastPlayer = lastPlayerInfo.TryGetWorldObject() as Player;

            if (lastPlayer == null)
            {
                lastPlayerInfo = null;
                return;
            }

            // handles player logging out at vendor
            if (lastPlayer.CurrentLandblock == null)
            {
                lastPlayerInfo = null;
                return;
            }

            var dist = GetCylinderDistance(lastPlayer);

            if (dist > UseRadius)
            {
                if (lastPlayer.LastOpenedContainerId == Guid)
                    lastPlayer.LastOpenedContainerId = ObjectGuid.Invalid;

                EmoteManager.DoVendorEmote(VendorType.Close, lastPlayer);
                lastPlayerInfo = null;

                return;
            }

            var closeChain = new ActionChain();
            closeChain.AddDelaySeconds(closeInterval);
            closeChain.AddAction(this, ActionType.Vendor_CheckClose, CheckClose);
            closeChain.EnqueueChain();
        }

        /// <summary>
        /// Creates world objects for generic items
        /// </summary>
        private List<WorldObject> ItemProfileToWorldObjects(ItemProfile itemProfile)
        {
            var results = new List<WorldObject>();

            var remaining = itemProfile.Amount;

            while (remaining > 0)
            {
                var wo = WorldObjectFactory.CreateNewWorldObject(itemProfile.WeenieClassId);

                // item bounties: the bounty bought asks the kill count the one on display shows (each copy rolls its own)
                if (DefaultItemsForSale.TryGetValue(new ObjectGuid(itemProfile.ObjectGuid), out var shown))
                    ItemBounties.CopyRolledTerms(shown, wo);

                if (itemProfile.Palette != null)
                    wo.PaletteTemplate = itemProfile.Palette;

                if (itemProfile.Shade != null)
                    wo.Shade = itemProfile.Shade;

                if ((wo.MaxStackSize ?? 0) > 0)
                {
                    // stackable
                    var currentStackSize = Math.Min(remaining, wo.MaxStackSize.Value);

                    wo.SetStackSize(currentStackSize);
                    results.Add(wo);
                    remaining -= currentStackSize;
                }
                else
                {
                    // non-stackable
                    wo.StackSize = null;
                    results.Add(wo);
                    remaining--;
                }
            }
            return results;
        }

        /// <summary>
        /// Handles validation for player buying items from vendor
        /// </summary>
        public bool BuyItems_ValidateTransaction(List<ItemProfile> itemProfiles, Player player)
        {
            // one difference between buy and sell currently
            // is that if *any* items in the buy transactions are detected as invalid,
            // we reject the entire transaction.
            // this seems to be the "safest" route, however in terms of player convenience
            // where only 1 item has an error from a large purchase set,
            // this might not be the most convenient for the player.

            var defaultItemProfiles = new List<ItemProfile>();
            var uniqueItems = new List<WorldObject>();

            // find item profiles in default and unique items
            foreach (var itemProfile in itemProfiles)
            {
                if (!itemProfile.IsValidAmount)
                {
                    // reject entire transaction immediately
                    player.SendTransientError($"Invalid amount");
                    return false;
                }

                var itemGuid = new ObjectGuid(itemProfile.ObjectGuid);

                // check default items
                if (DefaultItemsForSale.TryGetValue(itemGuid, out var defaultItemForSale))
                {
                    itemProfile.WeenieClassId = defaultItemForSale.WeenieClassId;
                    itemProfile.Palette = defaultItemForSale.PaletteTemplate;
                    itemProfile.Shade = defaultItemForSale.Shade;

                    defaultItemProfiles.Add(itemProfile);
                }
                // check unique items
                else if (UniqueItemsForSale.TryGetValue(itemGuid, out var uniqueItemForSale))
                {
                    uniqueItems.Add(uniqueItemForSale);
                }
            }

            // ensure player has enough free inventory slots / container slots / available burden to receive items
            var itemsToReceive = new ItemsToReceive(player);

            foreach (var defaultItemProfile in defaultItemProfiles)
            {
                itemsToReceive.Add(defaultItemProfile.WeenieClassId, defaultItemProfile.Amount);

                if (itemsToReceive.PlayerExceedsLimits)
                    break;
            }

            if (!itemsToReceive.PlayerExceedsLimits)
            {
                foreach (var uniqueItem in uniqueItems)
                {
                    itemsToReceive.Add(uniqueItem.WeenieClassId, uniqueItem.StackSize ?? 1);

                    if (itemsToReceive.PlayerExceedsLimits)
                        break;
                }
            }

            if (itemsToReceive.PlayerExceedsLimits)
            {
                if (itemsToReceive.PlayerExceedsAvailableBurden)
                    player.Session.Network.EnqueueSend(new GameEventCommunicationTransientString(player.Session, "You are too encumbered to buy that!"));
                else if (itemsToReceive.PlayerOutOfInventorySlots)
                    player.Session.Network.EnqueueSend(new GameEventCommunicationTransientString(player.Session, "You do not have enough pack space to buy that!"));
                else if (itemsToReceive.PlayerOutOfContainerSlots)
                    player.Session.Network.EnqueueSend(new GameEventCommunicationTransientString(player.Session, "You do not have enough container slots to buy that!"));

                return false;
            }

            // We mainly care about preventing exploits where the user attempts to trigger a race where they send currency and then spend it.
            // Failing to catch this type of race would still result in a negative balance for the player, but we still shorten the gap as much as possible.
            var bankCommandLimit = ServerConfig.bank_command_limit.Value;
            if ((DateTime.UtcNow - player.Session.LastBankCommandTime).TotalSeconds < bankCommandLimit)
            {
                player.Session.Network.EnqueueSend(new GameEventCommunicationTransientString(player.Session, $"You cannot purchase items within {bankCommandLimit} seconds of using the bank."));
                return false;
            }

            // ideally the creation of the wo's would be delayed even further,
            // and all validations would be performed on weenies beforehand
            // this would require:
            // - a forEach helper function to iterate through both defaultItemProfiles (ItemProfiles) and uniqueItems (WorldObjects),
            //   so that 2 foreach iterators don't have to be written each time
            // - weenie to have more functions that mimic the functionality of WorldObject

            // create world objects for default items
            var defaultItems = new List<WorldObject>();

            foreach (var defaultItemProfile in defaultItemProfiles)
                defaultItems.AddRange(ItemProfileToWorldObjects(defaultItemProfile));

            var purchaseItems = defaultItems.Concat(uniqueItems).ToList();

            if (IsBusy && purchaseItems.Any(i => i.GetProperty(PropertyBool.VendorService) == true))
            {
                player.SendWeenieErrorWithString(WeenieErrorWithString._IsTooBusyToAcceptGifts, Name);
                CleanupCreatedItems(defaultItems);
                return false;
            }

            // check uniques
            if (!player.CheckUniques(purchaseItems, this))
            {
                CleanupCreatedItems(defaultItems);
                return false;
            }

            // calculate price
            // summed as long: a uint total wrapped past 4.29B and let a huge purchase through for a small amount
            long totalPrice = 0;

            foreach (var item in purchaseItems)
            {
                // a stack whose Value overflowed int (unit price x count) would otherwise be charged 1 pyreal
                if ((item.Value ?? 0) < 0)
                {
                    player.SendTransientError("That purchase is too large.");
                    CleanupCreatedItems(defaultItems);
                    return false;
                }

                // priced wide, so a single item past uint is refused instead of relying on how the cast rounds it
                var cost = GetSellCostWide(item.Value, item.ItemType);
                if (cost > uint.MaxValue)
                {
                    player.SendTransientError("That purchase is too large.");
                    CleanupCreatedItems(defaultItems);
                    return false;
                }

                totalPrice += cost;
            }

            if (totalPrice > uint.MaxValue)
            {
                player.SendTransientError("That purchase is too large.");
                CleanupCreatedItems(defaultItems);
                return false;
            }

            // verify player has enough currency
            if (AlternateCurrency == null)
            {
                // bank lock (/banklock): CoinValue is a cached total that counts banked pyreals, and it can predate the lock -
                // a locked buyer is measured again, against the coins they carry, before anything is sold to them
                if (player.IsBankLocked)
                    player.RefreshCoinValueAfterBankChange();

                if (player.CoinValue < totalPrice)
                {
                    CleanupCreatedItems(defaultItems);
                    return false;
                }
            }
            else
            {
                var playerAltCurrency = (long)player.GetNumInventoryItemsOfWCID(AlternateCurrency.Value);

                if (AlternateCurrency.Value == 20630) // MMD Note
                {
                    playerAltCurrency += (player.BankedPyreals ?? 0) / 250000;
                }
                else if (AlternateCurrency.Value == 300004) // Enlightened Coin
                {
                    playerAltCurrency += player.BankedEnlightenedCoins ?? 0;
                }
                else if (AlternateCurrency.Value == 300003) // Weakly Enlightened Coin
                {
                    playerAltCurrency += player.BankedWeaklyEnlightenedCoins ?? 0;
                }
                else if (AlternateCurrency.Value == Player.PRESTIGE_COIN_WCID) // Prestige Coin (2026-10-04)
                {
                    playerAltCurrency += player.BankedPrestigeCoins ?? 0;
                }

                if (playerAltCurrency < totalPrice)
                {
                    CleanupCreatedItems(defaultItems);
                    return false;
                }
            }

            // everything is verified at this point

            // send transaction to player for further processing
            player.FinalizeBuyTransaction(this, defaultItems, uniqueItems, (uint)totalPrice);

            return true;
        }

        public uint GetSellCost(WorldObject item) => GetSellCost(item.Value, item.ItemType);

        public uint GetSellCost(Weenie item) => GetSellCost(item.GetValue(), item.GetItemType());

        private uint GetSellCost(int? value, ItemType? itemType)
            => (uint)Math.Min(GetSellCostWide(value, itemType), uint.MaxValue);

        /// <summary>
        /// The sell price without narrowing to uint. Same float arithmetic as before, so normal prices are
        /// unchanged; a negative Value still prices at 1.
        /// </summary>
        private long GetSellCostWide(int? value, ItemType? itemType) => SellCostFor(SellPrice, value, itemType);

        /// <summary>
        /// The sell price for a vendor with the given SellPrice rate, without a live Vendor object. The web
        /// portal's pet guide prices a vendor's shop from its weenie with this, so the page and the vendor
        /// can never disagree.
        /// </summary>
        public static long SellCostFor(double? vendorSellPrice, int? value, ItemType? itemType)
        {
            var sellRate = vendorSellPrice ?? 1.0;
            if (itemType == ItemType.PromissoryNote)
                sellRate = 1.15;

            var raw = Math.Ceiling(((float)sellRate * (value ?? 0)) - 0.1);
            return Math.Max(1L, (long)raw);
        }

        public int GetBuyCost(WorldObject item) => GetBuyCost(item.Value, item.ItemType);

        public int GetBuyCost(Weenie item) => GetBuyCost(item.GetValue(), item.GetItemType());

        private int GetBuyCost(int? value, ItemType? itemType)
        {
            var buyRate = BuyPrice ?? 1;
            if (itemType == ItemType.PromissoryNote)
                buyRate = 1.0;

            var cost = Math.Max(1, (int)Math.Floor(((float)buyRate * (value ?? 0)) + 0.1));
            return cost;
        }

        public long CalculatePayoutCoinAmount(IReadOnlyCollection<WorldObject> items)
        {
            long payout = 0;

            foreach (var item in items)
                payout += GetBuyCost(item);

            return payout;
        }

        /// <summary>
        /// This will either add the item to the vendors temporary sellables, or destroy it.<para />
        /// In both cases, the item will be removed from the database.<para />
        /// The items should already have been removed from the players inventory, and the player should have already
        /// queued their save (Player.DeepSaveSoldItems), so the database removal queued here runs after it.
        /// </summary>
        /// <param name="batched">false uses the old path (vendor_sell_batched_saves): one queued remove per item, only for objects that look saved</param>
        /// <param name="timingStart">Stopwatch timestamp of the sale start when vendor_sell_timing_log is enabled, otherwise 0</param>
        public void ProcessItemsForPurchase(Player player, List<WorldObject> items, bool batched = true, long timingStart = 0)
        {
            var removeIds = new List<uint>(items.Count);

            foreach (var item in items)
            {
                // the old path's RemoveBiotaFromDatabase check; must be read before the calls below reset LastRequestedDatabaseSave
                var legacyRemove = !batched && item.BiotaOriginatedFromOrHasBeenSavedToDatabase();

                var resellItem = true;

                // don't resell DestroyOnSell
                if (item.GetProperty(PropertyBool.DestroyOnSell) ?? false)
                    resellItem = false;

                // don't resell Attuned items that can be sold
                if (item.Attuned == AttunedStatus.Attuned)
                    resellItem = false;

                // don't resell stackables?
                if (item.MaxStackSize != null || item.MaxStructure != null)
                    resellItem = false;

                if (resellItem)
                {
                    item.ContainerId = Guid.Full;

                    if (!UniqueItemsForSale.TryAdd(item.Guid, item))
                    {
                        var sellItems = string.Join(", ", items.Select(i => $"{i.Name} ({i.Guid})"));
                        log.Error($"[VENDOR] {Name}.ProcessItemsForPurchase({player.Name}): duplicate item found, sell list: {sellItems}");
                    }

                    item.SoldTimestamp = Time.GetUnixTime();

                    // verify no gap: even though the guid is technically free in the database at this point,
                    // is it still marked as consumed in guid manager, and not marked as freed here?
                    // if player repurchases item sometime later, we must ensure the guid is still marked as consumed for re-add

                    // remove object from shard db, but keep a reference to it in memory
                    // for DestroyOnSell items, these will effectively be destroyed immediately
                    // for other items, if a player re-purchases, it will be added to the shard db again
                    // (the player's pre-delete save may write ContainerId = this vendor; harmless, the row is deleted right after
                    // and player inventory loads filter on the player's guid)
                    item.RemoveBiotaFromDatabase(enqueueRemove: false);
                }
                else
                    item.Destroy(enqueueDatabaseRemove: false);

                // Batched: removed unconditionally. RemoveBiotaFromDatabase skips objects that look like they were never saved,
                // but the player's DeepSaveSoldItems may have just inserted one (e.g. corpse loot sold before the next player save).
                // Removing a row that doesn't exist is a no-op.
                if (batched || legacyRemove)
                    removeIds.Add(item.Biota.Id);

                NumItemsBought++;
            }

            if (batched)
                RemoveSoldItemsFromDatabase(player.Name, items, removeIds, retry: true, timingStart);
            else
                RemoveSoldItemsIndividually(Name, player.Name, removeIds, timingStart);

            ApproachVendor(player, VendorType.Sell);
        }

        /// <summary>
        /// Queues one database removal for every item in a sale, retrying once on failure.<para />
        /// The player saved these items without itself as their container first, so a row that survives both attempts
        /// is orphaned rather than restored to the player on login.
        /// </summary>
        private void RemoveSoldItemsFromDatabase(string playerName, List<WorldObject> soldItems, List<uint> ids, bool retry, long timingStart = 0)
        {
            if (ids.Count == 0)
                return;

            var vendorName = Name;

            DatabaseManager.Shard.RemoveBiotasInParallel(ids, result =>
            {
                // This runs on the database thread: log, and hand anything touching world objects back to the vendor.

                // the remove is queued after the sale's saves (FIFO), so both are done at this point
                if (timingStart != 0)
                    log.Info($"[VENDOR TIMING] {playerName} sale to {vendorName}: database save + remove of {ids.Count} item(s) finished {System.Diagnostics.Stopwatch.GetElapsedTime(timingStart).TotalMilliseconds:F0} ms after the sale started (result {result}), shard queue now {DatabaseManager.Shard.QueueCount}");

                if (result)
                    return;

                log.Error($"[VENDOR] {vendorName}: database remove of {ids.Count} item(s) sold by {playerName} failed{(retry ? ", retrying once" : "")}: {string.Join(", ", ids.Select(id => $"0x{id:X8}"))}");

                if (!retry)
                    return;

                var retryChain = new ActionChain();
                retryChain.AddAction(this, ActionType.Vendor_RetrySoldItemRemove, () => RetrySoldItemRemove(playerName, soldItems, timingStart));
                retryChain.EnqueueChain();
            }, null);
        }

        /// <summary>
        /// The retry lands at the back of the save queue, so by then a resold item may have been bought back and saved into
        /// the buyer's inventory. Deleting that row would lose the item on their next login, so only rows that are still meant
        /// to be gone are retried: items that were destroyed, or that are still up for resale on this vendor.
        /// </summary>
        private void RetrySoldItemRemove(string playerName, List<WorldObject> soldItems, long timingStart)
        {
            var retryIds = new List<uint>(soldItems.Count);

            foreach (var item in soldItems)
            {
                if (item.IsDestroyed || UniqueItemsForSale.ContainsKey(item.Guid))
                    retryIds.Add(item.Biota.Id);
            }

            var skipped = soldItems.Count - retryIds.Count;
            if (skipped > 0)
                log.Warn($"[VENDOR] {Name}: not retrying the database remove for {skipped} item(s) sold by {playerName} that have since left this vendor (bought back).");

            RemoveSoldItemsFromDatabase(playerName, soldItems, retryIds, retry: false, timingStart);
        }

        /// <summary>
        /// The pre-batching behavior (vendor_sell_batched_saves = false): one queued remove per item, no retry. Kept for A/B timing.
        /// </summary>
        private static void RemoveSoldItemsIndividually(string vendorName, string playerName, List<uint> ids, long timingStart)
        {
            for (var i = 0; i < ids.Count; i++)
            {
                Action<bool> callback = null;

                // the last remove is queued after every per-item save and remove from this sale (FIFO)
                if (timingStart != 0 && i == ids.Count - 1)
                {
                    var count = ids.Count;
                    callback = result => log.Info($"[VENDOR TIMING] (legacy) {playerName} sale to {vendorName}: database saves + {count} individual remove(s) finished {System.Diagnostics.Stopwatch.GetElapsedTime(timingStart).TotalMilliseconds:F0} ms after the sale started (last remove result {result}), shard queue now {DatabaseManager.Shard.QueueCount}");
                }

                DatabaseManager.Shard.RemoveBiota(ids[i], callback);
            }
        }

        public void ApplyService(WorldObject item, Player target)
        {
            // verify -- players purchasing multiple services in 1 transaction, and IsBusy state?
            var spell = new Spell(item.SpellDID ?? 0);

            if (spell.NotFound)
                return;

            IsBusy = true;

            var preCastTime = PreCastMotion(target);

            var castChain = new ActionChain();
            castChain.AddDelaySeconds(preCastTime);
            castChain.AddAction(this, ActionType.Vendor_ApplyService, () =>
            {
                TryCastSpell(spell, target, this);
                PostCastMotion();
            });

            var postCastTime = GetPostCastTime(spell);

            castChain.AddDelaySeconds(postCastTime);
            castChain.AddAction(this, ActionType.Vendor_SetNotBusy, () => IsBusy = false);

            castChain.EnqueueChain();

            NumServicesSold++;
        }

        /// <summary>
        /// Unique items in the vendor's inventory sold to the vendor by players
        /// expire after vendor_unique_rot_time seconds
        /// </summary>
        private void RotUniques()
        {
            List<WorldObject> itemsToRemove = null;

            foreach (var uniqueItem in UniqueItemsForSale.Values)
            {
                var soldTime = uniqueItem.SoldTimestamp;

                if (soldTime == null)
                {
                    log.Warn($"[VENDOR] Vendor {Name} has unique item {uniqueItem.Name} ({uniqueItem.Guid}) without a SoldTimestamp -- this shouldn't happen");
                    continue;   // keep in list?
                }

                var rotTime = Time.GetDateTimeFromTimestamp(soldTime.Value);

                rotTime = rotTime.AddSeconds(ServerConfig.vendor_unique_rot_time.Value);

                if (DateTime.UtcNow >= rotTime)
                {
                    if (itemsToRemove == null)
                        itemsToRemove = new List<WorldObject>();

                    itemsToRemove.Add(uniqueItem);
                }
            }
            if (itemsToRemove != null)
            {
                foreach (var itemToRemove in itemsToRemove)
                {
                    log.Debug($"[VENDOR] Vendor {Name} has discontinued sale of {itemToRemove.Name} and removed it from its UniqueItemsForSale list.");
                    UniqueItemsForSale.Remove(itemToRemove.Guid);

                    itemToRemove.Destroy();     // even though it has already been removed from the db at this point, we want to mark as freed in guid manager now
                }
            }
        }

        private static void CleanupCreatedItems(List<WorldObject> createdItems)
        {
            foreach (var createdItem in createdItems)
                createdItem.Destroy();
        }

        public bool OpenForBusiness
        {
            get => GetProperty(PropertyBool.OpenForBusiness) ?? true;
            set { if (value) RemoveProperty(PropertyBool.OpenForBusiness); else SetProperty(PropertyBool.OpenForBusiness, value); }
        }

        public int? MerchandiseItemTypes
        {
            get => GetProperty(PropertyInt.MerchandiseItemTypes);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.MerchandiseItemTypes); else SetProperty(PropertyInt.MerchandiseItemTypes, value.Value); }
        }

        public int? MerchandiseMinValue
        {
            get => GetProperty(PropertyInt.MerchandiseMinValue);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.MerchandiseMinValue); else SetProperty(PropertyInt.MerchandiseMinValue, value.Value); }
        }

        public int? MerchandiseMaxValue
        {
            get => GetProperty(PropertyInt.MerchandiseMaxValue);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.MerchandiseMaxValue); else SetProperty(PropertyInt.MerchandiseMaxValue, value.Value); }
        }

        public double? BuyPrice
        {
            get => GetProperty(PropertyFloat.BuyPrice);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.BuyPrice); else SetProperty(PropertyFloat.BuyPrice, value.Value); }
        }

        public double? SellPrice
        {
            get => GetProperty(PropertyFloat.SellPrice);
            set { if (!value.HasValue) RemoveProperty(PropertyFloat.SellPrice); else SetProperty(PropertyFloat.SellPrice, value.Value); }
        }

        public bool? DealMagicalItems
        {
            get => GetProperty(PropertyBool.DealMagicalItems);
            set { if (!value.HasValue) RemoveProperty(PropertyBool.DealMagicalItems); else SetProperty(PropertyBool.DealMagicalItems, value.Value); }
        }

        public bool? VendorService
        {
            get => GetProperty(PropertyBool.VendorService);
            set { if (!value.HasValue) RemoveProperty(PropertyBool.VendorService); else SetProperty(PropertyBool.VendorService, value.Value); }
        }

        public int? VendorHappyMean
        {
            get => GetProperty(PropertyInt.VendorHappyMean);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.VendorHappyMean); else SetProperty(PropertyInt.VendorHappyMean, value.Value); }
        }

        public int? VendorHappyVariance
        {
            get => GetProperty(PropertyInt.VendorHappyVariance);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.VendorHappyVariance); else SetProperty(PropertyInt.VendorHappyVariance, value.Value); }
        }

        public int? VendorHappyMaxItems
        {
            get => GetProperty(PropertyInt.VendorHappyMaxItems);
            set { if (!value.HasValue) RemoveProperty(PropertyInt.VendorHappyMaxItems); else SetProperty(PropertyInt.VendorHappyMaxItems, value.Value); }
        }

        public int NumItemsSold
        {
            get => GetProperty(PropertyInt.NumItemsSold) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyInt.NumItemsSold); else SetProperty(PropertyInt.NumItemsSold, value); }
        }

        public int NumItemsBought
        {
            get => GetProperty(PropertyInt.NumItemsBought) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyInt.NumItemsBought); else SetProperty(PropertyInt.NumItemsBought, value); }
        }

        public int NumServicesSold
        {
            get => GetProperty(PropertyInt.NumServicesSold) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyInt.NumServicesSold); else SetProperty(PropertyInt.NumServicesSold, value); }
        }

        public int MoneyIncome
        {
            get => GetProperty(PropertyInt.MoneyIncome) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyInt.MoneyIncome); else SetProperty(PropertyInt.MoneyIncome, value); }
        }

        public int MoneyOutflow
        {
            get => GetProperty(PropertyInt.MoneyOutflow) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyInt.MoneyOutflow); else SetProperty(PropertyInt.MoneyOutflow, value); }
        }
    }
}
