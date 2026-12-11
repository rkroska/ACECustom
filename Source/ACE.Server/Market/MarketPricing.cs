using System;
using System.Collections.Generic;
using System.Linq;

namespace ACE.Server.Market
{
    /// <summary>
    /// Suggested prices from comparable past sales: same weenie first, then (for tiered gear) the same item type and tier.
    /// Comparables are ranked by set match and spell overlap, then by how recent the sale was. Quick / fair / high are the
    /// 25th / 50th / 75th percentile of the closest sales, per unit for stacks. Fewer than <see cref="MinSales"/> sales
    /// gives no suggestion: a made-up number would be worse than none.
    /// </summary>
    public static class MarketPricing
    {
        public const int MinSales = 5;

        /// <summary>Prices need sales from at least this many different seller accounts, so one account (or two trading
        /// back and forth) can't set them. A heuristic, not proof: three or more accounts on different IPs trading only
        /// with each other can still pass, which is what the staff outlier list is for.</summary>
        public const int MinSellers = 3;
        public const int MaxComps = 20;
        public static readonly TimeSpan Window = TimeSpan.FromDays(60);

        public sealed class Comp
        {
            public long ListingId { get; set; }
            public string Name { get; set; }
            public long Price { get; set; }
            public int StackSize { get; set; }
            public int? Tier { get; set; }
            public int? SetId { get; set; }
            public DateTime SoldAt { get; set; }
            public double Score { get; set; }
            public bool SameWeenie { get; set; }
        }

        public sealed class Suggestion
        {
            public MarketCurrency Currency { get; set; }
            public int Sales { get; set; }
            /// <summary>True when there were enough sales to suggest prices.</summary>
            public bool HasPrices { get; set; }
            public long Quick { get; set; }
            public long Fair { get; set; }
            public long High { get; set; }
            /// <summary>"same item" or "same type and tier".</summary>
            public string Basis { get; set; }
            public List<Comp> Closest { get; set; } = new();
        }

        /// <summary>The thing being priced: wcid, type, tier, set, spells and stack.</summary>
        public sealed class Subject
        {
            public uint Wcid;
            public int ItemType;
            public int? Tier;
            public int? SetId;
            public HashSet<int> Spells = new();
            public int StackSize = 1;

            public static Subject From(MarketSnapshot s) => new()
            {
                Wcid = s.Wcid,
                ItemType = s.ItemType,
                Tier = s.Tier,
                SetId = s.SetId,
                Spells = s.Spells.Select(x => x.Id).ToHashSet(),
                StackSize = Math.Max(1, s.StackSize),
            };
        }

        public static HashSet<int> ParseSpells(string list)
        {
            var set = new HashSet<int>();
            if (string.IsNullOrEmpty(list)) return set;
            foreach (var part in list.Split(','))
                if (int.TryParse(part, out var id)) set.Add(id);
            return set;
        }

        /// <summary>How alike a sale is to the subject: 0..1 (set match weighs as much as full spell overlap).</summary>
        public static double Similarity(Subject subject, MarketListing sale)
        {
            double score = 0;
            if (subject.SetId.HasValue || sale.SetId.HasValue)
                score += subject.SetId == sale.SetId ? 0.5 : 0;
            else
                score += 0.5;
            var theirs = ParseSpells(sale.Spells);
            if (subject.Spells.Count == 0 && theirs.Count == 0)
                score += 0.5;
            else
            {
                var union = subject.Spells.Union(theirs).Count();
                var inter = subject.Spells.Intersect(theirs).Count();
                score += union == 0 ? 0 : 0.5 * inter / union;
            }
            return score;
        }

        /// <summary>Scores and caps a pool: the comps a suggestion would use, best first, with each one's seller.</summary>
        private static List<(Comp Comp, uint Seller)> Rank(Subject subject, IEnumerable<MarketListing> pool) => pool
            .Select(s => (Comp: new Comp
            {
                ListingId = s.Id,
                Name = s.Name,
                Price = s.Price,
                StackSize = Math.Max(1, s.StackSize),
                Tier = s.Tier,
                SetId = s.SetId,
                SoldAt = s.SoldAt.Value,
                SameWeenie = s.Wcid == subject.Wcid,
                Score = Similarity(subject, s) + (s.Wcid == subject.Wcid ? 0.25 : 0),
            }, Seller: s.SellerAccount))
            .OrderByDescending(x => x.Comp.Score)
            .ThenByDescending(x => x.Comp.SoldAt)
            .Take(MaxComps)
            .ToList();

        /// <summary>Enough sales from enough sellers, judged on the capped sample a price would come from.</summary>
        private static bool Eligible(List<(Comp Comp, uint Seller)> ranked) =>
            ranked.Count >= MinSales && ranked.Select(x => x.Seller).Distinct().Count() >= MinSellers;

        /// <summary>Pure core: picks and ranks comparables from candidate sales and returns the suggestion.</summary>
        public static Suggestion FromSales(Subject subject, MarketCurrency currency, IEnumerable<MarketListing> sales, DateTime now)
        {
            var inWindow = sales.Where(s => s.SoldAt.HasValue && s.Currency == currency && now - s.SoldAt.Value <= Window && s.Price > 0).ToList();
            // the exact item is filtered on its own, so a sale of some other item can't knock an exact sale out of the pool
            var ranked = Rank(subject, Honest(inWindow.Where(s => s.Wcid == subject.Wcid)));
            var basis = "same item";
            // the exact item alone only when it could give a price by itself (same tests as below)
            if (!Eligible(ranked) && subject.Tier.HasValue)
            {
                ranked = Rank(subject, Honest(inWindow.Where(s => s.Wcid == subject.Wcid || (s.ItemType == subject.ItemType && s.Tier == subject.Tier))));
                basis = "same type and tier";
            }

            var comps = ranked.Select(x => x.Comp).ToList();
            var result = new Suggestion { Currency = currency, Sales = comps.Count, Basis = basis, Closest = comps.Take(8).ToList() };
            if (!Eligible(ranked))
                return result;

            var unit = comps.Select(c => (decimal)c.Price / c.StackSize).OrderBy(x => x).ToList();
            long Scale(decimal perUnit) => (long)Math.Max(1m, Math.Min(9_000_000_000_000_000m, Math.Round(perUnit * subject.StackSize)));
            result.HasPrices = true;
            result.Quick = Scale(Percentile(unit, 0.25m));
            result.Fair = Scale(Percentile(unit, 0.50m));
            result.High = Scale(Percentile(unit, 0.75m));
            return result;
        }

        /// <summary>
        /// Wash-trade filter: an item sold back and forth counts once (its latest sale), and so does a seller selling to the
        /// same buyer again and again. Same-IP sales are already left out by the query.
        /// </summary>
        public static List<MarketListing> Honest(IEnumerable<MarketListing> sales)
        {
            return sales
                .OrderByDescending(s => s.SoldAt)
                .GroupBy(s => s.ItemGuid).Select(g => g.First())
                .GroupBy(s => (s.SellerAccount, s.BuyerAccount)).Select(g => g.First())
                .ToList();
        }

        /// <summary>Linear-interpolated percentile of a sorted list.</summary>
        public static decimal Percentile(IReadOnlyList<decimal> sorted, decimal p)
        {
            if (sorted.Count == 0) return 0;
            if (sorted.Count == 1) return sorted[0];
            var pos = p * (sorted.Count - 1);
            var lo = (int)Math.Floor(pos);
            var hi = Math.Min(lo + 1, sorted.Count - 1);
            return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
        }

        /// <summary>A warning for a price far from the fair one (under 30% or over 3x), or null.</summary>
        public static string PriceWarning(long price, Suggestion s)
        {
            if (s == null || !s.HasPrices || s.Fair <= 0) return null;
            if (price < s.Fair * 0.3m) return $"That is far below the usual price (about {MarketCurrencies.Format(s.Fair, s.Currency)}).";
            if (price > s.Fair * 3m) return $"That is far above the usual price (about {MarketCurrencies.Format(s.Fair, s.Currency)}).";
            return null;
        }

        /// <summary>Reads recent sales from the database and suggests prices for <paramref name="snap"/>.</summary>
        /// <param name="excludeListingId">a sale to leave out of its own baseline (the outlier check of a sale just made)</param>
        public static Suggestion Suggest(MarketSnapshot snap, MarketCurrency currency, long? excludeListingId = null)
        {
            var subject = Subject.From(snap);
            var since = DateTime.UtcNow - Window;
            var sales = MarketDb.RecentSales(since, wcid: subject.Wcid, currency: currency, limit: 200, forPricing: true, excludeId: excludeListingId);
            // same type and tier too whenever the item has a tier: Honest() may drop exact-item sales, so the raw count
            // can't tell yet whether the exact item alone will be enough
            if (subject.Tier.HasValue)
                sales = sales.Concat(MarketDb.RecentSales(since, itemType: subject.ItemType, currency: currency, limit: 500, tier: subject.Tier, forPricing: true, excludeId: excludeListingId)
                    .Where(s => s.Wcid != subject.Wcid)).ToList();
            return FromSales(subject, currency, sales, DateTime.UtcNow);
        }
    }
}
