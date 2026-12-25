using System;

using ACE.Entity.Enum;

namespace ACE.Server.Market
{
    /// <summary>The facts about an item that decide whether the market takes it. Filled from a live item or an offline row.</summary>
    public sealed class MarketItemFacts
    {
        public string Name;
        public WeenieType WeenieType;
        public int ItemType;
        public AttunedStatus Attuned;
        public bool ContainsAttuned;
        public bool IsEquipped;
        public bool InTradeWindow;
        public int? CooldownId;
        public int? Lifespan;
        public int StackSize = 1;
        public int? MaxStackSize;
        public int? Structure;
        public int? MaxStructure;
        public bool SaveInProgress;
        public bool IsDestroyed;
        /// <summary>The owner marked it retained (kept from vendors); the sell tab must not take it by accident.</summary>
        public bool Retained;
        /// <summary>A server-side reason this exact weenie may not be sold (quest key, pet device, ...), or null.</summary>
        public string Blocked;
    }

    public static class MarketRules
    {
        /// <summary>Tax on a sale: price x rate rounded down, at least 1 when the rate is above 0, never more than the price.</summary>
        public static long Tax(long price, double rate)
        {
            if (price <= 0 || !(rate > 0)) return 0;
            if (rate >= 1) return price;
            var t = (long)Math.Floor((decimal)price * (decimal)rate);
            return Math.Clamp(t, 1, price);
        }

        /// <summary>Why the market will not take this item, as a line for the player (ASCII), or null when it will.</summary>
        public static string RefusalReason(MarketItemFacts f)
        {
            if (f == null || f.IsDestroyed) return "That item is gone.";
            var clean = MarketText.Ascii(f.Name ?? "", 64);
            var name = string.IsNullOrWhiteSpace(clean) ? "That item" : clean;
            if (f.IsEquipped) return $"Take off the {name} first.";
            if (f.WeenieType == WeenieType.Container) return "Packs and other containers can't be listed.";
            if (f.WeenieType == WeenieType.Coin || f.WeenieType == WeenieType.Corpse || f.WeenieType == WeenieType.PetDevice
                || f.WeenieType == WeenieType.Pet || f.WeenieType == WeenieType.Key
                || f.WeenieType == WeenieType.Hook || f.WeenieType == WeenieType.House || f.WeenieType == WeenieType.Storage)
                return $"The {name} can't be listed.";
            if (f.Attuned != AttunedStatus.Normal || f.ContainsAttuned) return $"The {name} is attuned and can't be traded.";
            if (f.InTradeWindow) return $"The {name} is in a trade window.";
            if (f.Retained) return $"The {name} is retained. Un-retain it first if you really want to sell it.";
            if (f.Lifespan.HasValue) return $"The {name} has a timer and would decay in escrow.";
            if (f.CooldownId.HasValue && f.CooldownId.Value != 0) return $"Items with a use cooldown can't be listed yet.";
            if (f.MaxStackSize.HasValue && f.MaxStackSize.Value > 1 && f.StackSize < 1) return "That stack is empty.";
            if (f.Structure.HasValue && f.MaxStructure.HasValue && f.Structure.Value < f.MaxStructure.Value)
                return $"The {name} is partly used. Only full items can be listed.";
            if (f.SaveInProgress) return "That item is being saved. Try again in a moment.";
            if (f.Blocked != null) return f.Blocked;
            return null;
        }

        /// <summary>Why this price can't be used, or null. Positive, below the long range, and within a sane ceiling.</summary>
        public static string PriceProblem(long price)
        {
            if (price <= 0) return "The price must be more than 0.";
            if (price > 9_000_000_000_000_000L) return "That price is too large.";
            return null;
        }

        /// <summary>Clamps a requested duration to 1 day .. max days.</summary>
        public static TimeSpan Duration(int requestedDays, int maxDays)
        {
            maxDays = Math.Max(1, maxDays);
            return TimeSpan.FromDays(Math.Clamp(requestedDays <= 0 ? maxDays : requestedDays, 1, maxDays));
        }
    }
}
