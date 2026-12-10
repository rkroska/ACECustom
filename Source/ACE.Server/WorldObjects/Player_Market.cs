using ACE.Entity.Enum.Properties;
using ACE.Server.Market;

namespace ACE.Server.WorldObjects
{
    partial class Player
    {
        /// <summary>
        /// Player market: changes one banked currency by <paramref name="delta"/> and stamps the market op id on the character,
        /// under the bank's balance lock, so the next save of this character writes both together. False (nothing changed)
        /// when the bank is locked or a debit would go below 0.
        /// </summary>
        public bool MarketAdjustBank(MarketCurrency currency, long delta, long opId)
        {
            var prop = MarketCurrencies.BankProperty(currency);
            using var ledgerScope = ACE.Server.Managers.PyrealLedger.Begin(ACE.Server.Managers.PyrealLedger.SrcMarket, delta < 0 ? "deposit" : "withdraw", "Market wallet", this);
            lock (balanceLock)
            {
                if (ACE.Server.Managers.BankLock.IsLocked(this))
                    return false;
                var current = GetProperty(prop) ?? 0;
                var next = current + delta;
                if (next < 0)
                    return false;
                SetProperty(prop, next);
                if ((GetProperty(prop) ?? 0) != next)
                    return false; // refused by a bank guard
                SetProperty(PropertyInt64.MarketLastOpId, opId);
                return true;
            }
        }

        /// <summary>The market op id stamped on this character in memory (saved or not).</summary>
        public long MarketStampInMemory => GetProperty(PropertyInt64.MarketLastOpId) ?? 0;
    }
}
