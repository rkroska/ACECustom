using System;

using ACE.Database;
using ACE.Entity.Models;
using ACE.Server.WorldObjects;

namespace ACE.Server.Network.GameEvent.Events
{
    public class GameEventApproachVendor : GameEventMessage
    {
        public GameEventApproachVendor(Session session, Vendor vendor, long justSpentAmount, System.Collections.Generic.IReadOnlyList<WorldObject> items = null)
            : base(GameEventType.ApproachVendor, GameMessageGroup.UIQueue, session)
        {        
            Writer.Write(vendor.Guid.Full);

            // the types of items vendor will purchase
            Writer.Write((uint)vendor.MerchandiseItemTypes);
            Writer.Write((uint)vendor.MerchandiseMinValue);
            Writer.Write((uint)vendor.MerchandiseMaxValue);

            Writer.Write(Convert.ToUInt32(vendor.DealMagicalItems ?? false));

            Writer.Write((float)vendor.BuyPrice);
            Writer.Write((float)vendor.SellPrice);

            // the wcid of the alternate currency
            Writer.Write(vendor.AlternateCurrency ?? 0);

            // if this vendor accepts items as alternate currency, instead of pyreals
            if (vendor.AlternateCurrency != null)
            {
                var altCurrency = DatabaseManager.World.GetCachedWeenie(vendor.AlternateCurrency.Value);
                var pluralName = altCurrency.GetPluralName();

                // the total amount of alternate currency the player currently has
                long altCurrencyCount = (long)session.Player.GetNumInventoryItemsOfWCID(vendor.AlternateCurrency.Value);

                // Add banked amounts for specific currencies
                if (vendor.AlternateCurrency.Value == 20630) // MMD Note
                {
                    altCurrencyCount += (session.Player.BankedPyreals ?? 0) / 250000;
                }
                else if (vendor.AlternateCurrency.Value == 300004) // Enlightened Coin
                {
                    altCurrencyCount += (session.Player.BankedEnlightenedCoins ?? 0);
                }
                else if (vendor.AlternateCurrency.Value == 300003) // Weakly Enlightened Coin
                {
                    altCurrencyCount += (session.Player.BankedWeaklyEnlightenedCoins ?? 0);
                }
                else if (vendor.AlternateCurrency.Value == ACE.Server.WorldObjects.Player.PRESTIGE_COIN_WCID) // Prestige Coin (2026-10-04)
                {
                    altCurrencyCount += (session.Player.BankedPrestigeCoins ?? 0);
                }

                // The amount of alt currency that was just spent on a transaction that led to this call.
                // We need to re-add this amount, since the client will subtract the amount locally as well.
                // If we don't re-add it, the vendor UI will show an incorrect total reflecting a double
                // debit of the spent amount (which can be corrected by re-opening the vendor).
                altCurrencyCount += justSpentAmount;

                // Clamp to uint.MaxValue for the packet
                Writer.Write((uint)Math.Min(altCurrencyCount, uint.MaxValue));

                // the plural name of alt currency
                Writer.WriteString16L(pluralName);
            }
            else
            {
                Writer.Write(0);
                Writer.WriteString16L(string.Empty);
            }

            // items: a list shown instead of the vendor's stock (the player market broker's per-player window)
            var numItems = items?.Count ?? vendor.DefaultItemsForSale.Count + vendor.UniqueItemsForSale.Count;

            Writer.Write(numItems);

            System.Action<WorldObject> write = (obj) =>
            {
                int stackSize = obj.VendorShopCreateListStackSize ?? obj.StackSize ?? 1; // -1 = unlimited supply

                // packed value: (stackSize & 0xFFFFFF) | (pwdType << 24)
                // pwdType: flag indicating whether the new or old PublicWeenieDesc is used; -1 = PublicWeenieDesc, 1 = OldPublicWeenieDesc; -1 always used.
                Writer.Write(stackSize & 0xFFFFFF | -1 << 24);

                obj.SerializeGameDataOnly(Writer);
            };
            if (items != null) { foreach (var obj in items) write(obj); }
            else vendor.forEachItem(write);

            Writer.Align();
        }
    }
}
