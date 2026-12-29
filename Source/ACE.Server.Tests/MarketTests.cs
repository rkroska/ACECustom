using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Entity.Enum;
using ACE.Server.Market;

namespace ACE.Server.Tests
{
    /// <summary>Player market pure logic: tax, refusals, amounts, ASCII text, and suggested prices from past sales.</summary>
    [TestClass]
    public class MarketTests
    {
        internal static MarketSnapshot SnapOf(ACE.Entity.Enum.WeenieType wt, Dictionary<ACE.Entity.Enum.Properties.PropertyInt, int> ints,
            Dictionary<ACE.Entity.Enum.Properties.PropertyFloat, double> floats) =>
            MarketSnapshot.From(new ACE.Entity.Models.Biota { Id = 0x80000001, WeenieClassId = 1, WeenieType = wt, PropertiesInt = ints, PropertiesFloat = floats },
                new System.Threading.ReaderWriterLockSlim(), null);

        [TestMethod]
        public void WeaponSnapshot_SurvivesJson_AndTheIdPanelShowsDamageAndSpeed()
        {
            var s = SnapOf(ACE.Entity.Enum.WeenieType.MeleeWeapon,
                new() { [ACE.Entity.Enum.Properties.PropertyInt.ItemType] = (int)ItemType.MeleeWeapon, [ACE.Entity.Enum.Properties.PropertyInt.Damage] = 120,
                        [ACE.Entity.Enum.Properties.PropertyInt.WeaponTime] = 30, [ACE.Entity.Enum.Properties.PropertyInt.WeaponSkill] = 44 },
                new() { [ACE.Entity.Enum.Properties.PropertyFloat.DamageVariance] = 0.5 });
            var back = MarketSnapshot.FromJson(s.ToJson());
            Assert.AreEqual(120, back.Ints["Damage"]);
            Assert.AreEqual(44, back.Ints["WeaponSkill"]);
            var text = MarketIdText.Build(back, _ => ("", ""));
            StringAssert.Contains(text, "Damage: 60 - 120");
            StringAssert.Contains(text, "Speed:");
        }

        [TestMethod]
        public void ArmorSnapshot_SurvivesJson_AndTheIdPanelShowsArmorAndProtections()
        {
            var s = SnapOf(ACE.Entity.Enum.WeenieType.Clothing,
                new() { [ACE.Entity.Enum.Properties.PropertyInt.ItemType] = (int)ItemType.Armor, [ACE.Entity.Enum.Properties.PropertyInt.ArmorLevel] = 650 },
                new() { [ACE.Entity.Enum.Properties.PropertyFloat.ArmorModVsSlash] = 1.2 });
            var back = MarketSnapshot.FromJson(s.ToJson());
            Assert.AreEqual(650, back.Ints["ArmorLevel"]);
            Assert.AreEqual(1.2, back.Floats["ArmorModVsSlash"]);
            var text = MarketIdText.Build(back, _ => ("", ""));
            StringAssert.Contains(text, "Armor Level: 650");
            StringAssert.Contains(text, "Slashing");
        }

        [TestMethod]
        public void Snapshot_KeepsWeaponStatsTheIdPanelAndSearchRead()
        {
            // Damage, WeaponSkill, WeaponTime and DamageVariance carry no [AssessmentProperty] tag
            var biota = new ACE.Entity.Models.Biota
            {
                Id = 0x80000001, WeenieClassId = 1, WeenieType = ACE.Entity.Enum.WeenieType.MeleeWeapon,
                PropertiesInt = new Dictionary<ACE.Entity.Enum.Properties.PropertyInt, int>
                {
                    [ACE.Entity.Enum.Properties.PropertyInt.Damage] = 120,
                    [ACE.Entity.Enum.Properties.PropertyInt.WeaponSkill] = 44,
                    [ACE.Entity.Enum.Properties.PropertyInt.WeaponTime] = 30,
                    [ACE.Entity.Enum.Properties.PropertyInt.CombatMode] = 1, // neither tagged nor on the panel: left out
                },
                PropertiesFloat = new Dictionary<ACE.Entity.Enum.Properties.PropertyFloat, double>
                {
                    [ACE.Entity.Enum.Properties.PropertyFloat.DamageVariance] = 0.5,
                },
            };
            var s = MarketSnapshot.From(biota, new System.Threading.ReaderWriterLockSlim(), null);
            Assert.AreEqual(120, s.Ints["Damage"]);
            Assert.AreEqual(44, s.Ints["WeaponSkill"]);
            Assert.AreEqual(30, s.Ints["WeaponTime"]);
            Assert.AreEqual(0.5, s.Floats["DamageVariance"]);
            Assert.IsFalse(s.Ints.ContainsKey("CombatMode"));
        }

        [TestMethod]
        public void Controller_UsesItsOwnThrottleFilter()
        {
            // [MarketThrottle] on the class must bind to the controller's nested filter, not the MarketThrottle helper
            var attrs = typeof(ACE.Server.Web.Controllers.MarketController).GetCustomAttributes(true);
            Assert.IsTrue(attrs.Any(a => a.GetType().Name == "MarketThrottleAttribute"
                && a.GetType().DeclaringType == typeof(ACE.Server.Web.Controllers.MarketController)));
        }

        [TestMethod]
        public void Tax_IsOnePercentRoundedDown_AtLeastOne_NeverAbovePrice()
        {
            Assert.AreEqual(10_000_000L, MarketRules.Tax(1_000_000_000, 0.01));
            Assert.AreEqual(1L, MarketRules.Tax(50, 0.01), "a tiny sale still pays 1");
            Assert.AreEqual(1L, MarketRules.Tax(1, 0.01));
            Assert.AreEqual(0L, MarketRules.Tax(1000, 0));
            Assert.AreEqual(100L, MarketRules.Tax(1_000_000_000, 1e-7), "tiny rates (the portal mirrors this)");
            Assert.AreEqual(29L, MarketRules.Tax(100, 0.29), "decimal maths, not binary floating point");
            Assert.AreEqual(500L, MarketRules.Tax(500, 1.5), "never more than the price");
            Assert.AreEqual(90_000_000_000_000L, MarketRules.Tax(9_000_000_000_000_000L, 0.01), "largest allowed price");
        }

        [TestMethod]
        public void Snapshot_HidesStaffOnlyAccountNames_FromOldSnapshotsToo()
        {
            var json = "{\"Wcid\":1,\"Name\":\"Note\",\"Strings\":{\"ScribeAccount\":\"secretlogin\",\"HouseOwnerAccount\":\"other\",\"ScribeName\":\"Bob\",\"Inscription\":\"hi\"}}";
            var s = MarketSnapshot.FromJson(json);
            Assert.IsFalse(s.Strings.ContainsKey("ScribeAccount"));
            Assert.IsFalse(s.Strings.ContainsKey("HouseOwnerAccount"));
            Assert.AreEqual("Bob", s.Strings["ScribeName"]);
            Assert.AreEqual("hi", s.Strings["Inscription"]);
        }

        [TestMethod]
        public void Refusal_NameIsAscii()
        {
            var f = Sword(); f.IsEquipped = true; f.Name = "Sword\u2014of\u00e9";
            var r = MarketRules.RefusalReason(f);
            Assert.IsTrue(r.All(ch => ch < 128), r);
            f.Name = "\u00e9";
            Assert.AreEqual("Take off the That item first.", MarketRules.RefusalReason(f), "a name with nothing ASCII falls back");
        }

        private static MarketItemFacts Sword() => new() { Name = "Sword", WeenieType = WeenieType.MeleeWeapon, Attuned = AttunedStatus.Normal };

        [TestMethod]
        public void Refusal_AcceptsAPlainItem()
        {
            Assert.IsNull(MarketRules.RefusalReason(Sword()));
        }

        [TestMethod]
        public void Refusal_CoversEachBlockedCase()
        {
            void Refused(Action<MarketItemFacts> change, string why)
            {
                var f = Sword();
                change(f);
                Assert.IsNotNull(MarketRules.RefusalReason(f), why);
            }
            Refused(f => f.IsEquipped = true, "equipped");
            Refused(f => f.WeenieType = WeenieType.Container, "container");
            Refused(f => f.WeenieType = WeenieType.Coin, "coins");
            Refused(f => f.WeenieType = WeenieType.PetDevice, "pet device");
            Refused(f => f.Attuned = AttunedStatus.Attuned, "attuned");
            Refused(f => f.ContainsAttuned = true, "holds attuned");
            Refused(f => f.InTradeWindow = true, "in trade");
            Refused(f => f.Lifespan = 3600, "decays");
            Refused(f => f.CooldownId = 5, "cooldown");
            Refused(f => { f.Structure = 3; f.MaxStructure = 10; }, "partly used");
            Refused(f => f.SaveInProgress = true, "saving");
            Refused(f => f.Blocked = "Quest items can't be listed.", "blocked");
            Refused(f => f.IsDestroyed = true, "destroyed");
            Assert.IsNotNull(MarketRules.RefusalReason(null));
        }

        [TestMethod]
        public void Refusal_TextIsAscii()
        {
            var f = Sword();
            f.IsEquipped = true;
            var text = MarketRules.RefusalReason(f);
            Assert.IsTrue(text.All(c => c >= 32 && c < 127), text);
        }

        [TestMethod]
        public void PriceProblem_And_Duration()
        {
            Assert.IsNotNull(MarketRules.PriceProblem(0));
            Assert.IsNotNull(MarketRules.PriceProblem(-5));
            Assert.IsNull(MarketRules.PriceProblem(1));
            Assert.IsNotNull(MarketRules.PriceProblem(long.MaxValue));
            Assert.AreEqual(TimeSpan.FromDays(14), MarketRules.Duration(0, 14), "no request = max");
            Assert.AreEqual(TimeSpan.FromDays(14), MarketRules.Duration(99, 14));
            Assert.AreEqual(TimeSpan.FromDays(3), MarketRules.Duration(3, 14));
            Assert.AreEqual(TimeSpan.FromDays(1), MarketRules.Duration(5, 0), "a zero max still allows a day");
        }

        [TestMethod]
        public void Amounts_ParseSuffixesAndRejectJunk()
        {
            long n;
            Assert.IsTrue(MarketCurrencies.TryParseAmount("1.5b", out n)); Assert.AreEqual(1_500_000_000L, n);
            Assert.IsTrue(MarketCurrencies.TryParseAmount("25k", out n)); Assert.AreEqual(25_000L, n);
            Assert.IsTrue(MarketCurrencies.TryParseAmount("2T", out n)); Assert.AreEqual(2_000_000_000_000L, n);
            Assert.IsTrue(MarketCurrencies.TryParseAmount("1,500,000", out n)); Assert.AreEqual(1_500_000L, n);
            Assert.IsFalse(MarketCurrencies.TryParseAmount("1,5M", out _));
            Assert.IsFalse(MarketCurrencies.TryParseAmount("15,00", out _));
            Assert.IsTrue(MarketCurrencies.TryParseAmount("1,500.5k", out n)); Assert.AreEqual(1_500_500L, n);
            Assert.IsFalse(MarketCurrencies.TryParseAmount("0", out _));
            Assert.IsFalse(MarketCurrencies.TryParseAmount("-5", out _));
            Assert.IsFalse(MarketCurrencies.TryParseAmount("1.5", out _), "fractions of a unit");
            Assert.IsFalse(MarketCurrencies.TryParseAmount("abc", out _));
            Assert.IsFalse(MarketCurrencies.TryParseAmount("99999999999t", out _), "beyond long");
            Assert.IsFalse(MarketCurrencies.TryParseAmount("", out _));
            Assert.IsFalse(MarketCurrencies.TryParseAmount("1.000000000000000000000000000001", out _), "digits decimal would round away");
            Assert.IsFalse(MarketCurrencies.TryParseAmount("1.0000001k", out _));
            Assert.IsTrue(MarketCurrencies.TryParseAmount("1.500k", out n)); Assert.AreEqual(1_500L, n);
            Assert.IsTrue(MarketCurrencies.TryParseAmount("2.0", out n)); Assert.AreEqual(2L, n);
        }

        [TestMethod]
        public void Currencies_ParseAliasesAndFormatShort()
        {
            Assert.IsTrue(MarketCurrencies.TryParse("py", out var c)); Assert.AreEqual(MarketCurrency.Pyreals, c);
            Assert.IsTrue(MarketCurrencies.TryParse("lum", out c)); Assert.AreEqual(MarketCurrency.Luminance, c);
            Assert.IsTrue(MarketCurrencies.TryParse("ec", out c)); Assert.AreEqual(MarketCurrency.EnlightenedCoins, c);
            Assert.IsFalse(MarketCurrencies.TryParse("gold", out _));
            Assert.AreEqual("1.25B", MarketCurrencies.Short(1_250_000_000));
            Assert.AreEqual("25k", MarketCurrencies.Short(25_000));
            Assert.AreEqual("9,999", MarketCurrencies.Short(9_999));
        }

        [TestMethod]
        public void AsciiText_MapsDashesAndDropsTheRest()
        {
            Assert.AreEqual("a-b-c 'x' \"y\" 2x3", MarketText.Ascii("a–b—c ‘x’ “y” 2×3", 100));
            Assert.AreEqual("line1\nline2", MarketText.Ascii("line1\r\nline2", 100), "carriage returns dropped");
            Assert.AreEqual("ok", MarketText.Ascii("o★k", 100), "emoji-like characters dropped");
            Assert.AreEqual("abc", MarketText.Ascii("abcdef", 3));
        }

        // ---------------------------------------------------------------------------------------------------------
        // pricing

        private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

        private static uint saleSeq;

        /// <summary>One honest sale: its own item, seller and buyer unless given.</summary>
        private static MarketListing Sale(long price, uint wcid = 100, int? tier = 12, int? set = null, string spells = null, int days = 1, int stack = 1, MarketCurrency c = MarketCurrency.Pyreals, int type = 1,
            uint? item = null, uint? seller = null, uint? buyer = null)
        {
            var n = ++saleSeq;
            return new() { Id = n, ItemGuid = item ?? 0x80000000u + n, SellerAccount = seller ?? 1000 + n, BuyerAccount = buyer ?? 5000 + n, Wcid = wcid, Name = $"item {wcid}", ItemType = type, Tier = tier, SetId = set, Spells = spells, Price = price, StackSize = stack, Currency = c, SoldAt = Now.AddDays(-days) };
        }

        [TestMethod]
        public void Pricing_WashTrades_CountOnce()
        {
            // one item sold back and forth five times: one sale
            var s = MarketPricing.FromSales(Subject(), MarketCurrency.Pyreals, Enumerable.Range(0, 5).Select(i => Sale(100 + i, item: 42, days: i + 1)).ToList(), Now);
            Assert.AreEqual(1, s.Sales);
            Assert.IsFalse(s.HasPrices);

            // one seller selling five items to one buyer: one sale
            s = MarketPricing.FromSales(Subject(), MarketCurrency.Pyreals, Enumerable.Range(0, 5).Select(_ => Sale(100, seller: 7, buyer: 8)).ToList(), Now);
            Assert.AreEqual(1, s.Sales);

            // five buyers but only two sellers: not enough different sellers
            s = MarketPricing.FromSales(Subject(), MarketCurrency.Pyreals, Enumerable.Range(0, 5).Select(i => Sale(100, seller: (uint)(7 + i % 2))).ToList(), Now);
            Assert.AreEqual(5, s.Sales);
            Assert.IsFalse(s.HasPrices, "two sellers can't set a price");

            s = MarketPricing.FromSales(Subject(), MarketCurrency.Pyreals, Enumerable.Range(0, 5).Select(i => Sale(100, seller: (uint)(7 + i % 3))).ToList(), Now);
            Assert.IsTrue(s.HasPrices, "three sellers can");
        }

        [TestMethod]
        public void Throttle_LateEarlierTimestamp_DoesNotRefill()
        {
            var key = "test:" + System.Guid.NewGuid();
            var t = new System.DateTime(2026, 1, 1, 0, 0, 0, System.DateTimeKind.Utc);
            Assert.IsTrue(MarketThrottle.Allow(key, 1, 1, t.AddSeconds(10)));
            Assert.IsFalse(MarketThrottle.Allow(key, 1, 1, t), "an older timestamp arriving late gets nothing");
            Assert.IsFalse(MarketThrottle.Allow(key, 1, 1, t.AddSeconds(10.5)), "and must not rewind the refill clock");
            Assert.IsTrue(MarketThrottle.Allow(key, 1, 1, t.AddSeconds(11)));
        }

        [TestMethod]
        public void Pricing_ExactSampleTooNarrow_UsesTierSales()
        {
            // five exact-item sales from only two sellers can't price alone; same-type same-tier sales from others fill in
            var sales = Enumerable.Range(0, 5).Select(i => Sale(100, seller: (uint)(7 + i % 2)))
                .Concat(Enumerable.Range(0, 3).Select(_ => Sale(120, wcid: 200)))
                .ToList();
            var s = MarketPricing.FromSales(Subject(), MarketCurrency.Pyreals, sales, Now);
            Assert.AreEqual("same type and tier", s.Basis);
            Assert.IsTrue(s.HasPrices);
        }

        private static MarketPricing.Subject Subject(uint wcid = 100, int? tier = 12, int? set = null, int stack = 1, params int[] spells)
            => new() { Wcid = wcid, ItemType = 1, Tier = tier, SetId = set, StackSize = stack, Spells = spells.ToHashSet() };

        [TestMethod]
        public void Pricing_OtherItemSale_DoesNotDisplaceAnExactSale()
        {
            // five exact sales, each its own seller and buyer; a newer sale of another item between the first pair
            var sales = Enumerable.Range(0, 5).Select(i => Sale(100, seller: (uint)(7 + i), buyer: (uint)(20 + i), days: 2)).ToList();
            sales.Add(Sale(500, wcid: 200, seller: 7, buyer: 20, days: 1));
            var s = MarketPricing.FromSales(Subject(), MarketCurrency.Pyreals, sales, Now);
            Assert.IsTrue(s.HasPrices);
            Assert.AreEqual("same item", s.Basis);
            Assert.AreEqual(5, s.Sales);
        }

        [TestMethod]
        public void Pricing_FewerThanFiveSales_GivesNoPrices()
        {
            var s = MarketPricing.FromSales(Subject(), MarketCurrency.Pyreals, new[] { Sale(100), Sale(200), Sale(300), Sale(400) }, Now);
            Assert.IsFalse(s.HasPrices);
            Assert.AreEqual(4, s.Sales);
        }

        [TestMethod]
        public void Pricing_QuartilesOfSameItem()
        {
            var sales = new[] { 100L, 200, 300, 400, 500 }.Select(p => Sale(p)).ToList();
            var s = MarketPricing.FromSales(Subject(), MarketCurrency.Pyreals, sales, Now);
            Assert.IsTrue(s.HasPrices);
            Assert.AreEqual(200L, s.Quick);
            Assert.AreEqual(300L, s.Fair);
            Assert.AreEqual(400L, s.High);
            Assert.AreEqual("same item", s.Basis);
        }

        [TestMethod]
        public void Pricing_IgnoresOtherCurrenciesAndOldSales()
        {
            var sales = new List<MarketListing> { Sale(100), Sale(100), Sale(100), Sale(100) };
            sales.Add(Sale(100, c: MarketCurrency.Luminance));
            sales.Add(Sale(100, days: 61));
            var s = MarketPricing.FromSales(Subject(), MarketCurrency.Pyreals, sales, Now);
            Assert.IsFalse(s.HasPrices, "only 4 sales count");
        }

        [TestMethod]
        public void Pricing_WidensToTypeAndTier_ForTieredGear()
        {
            var sales = new[] { Sale(100, wcid: 1), Sale(200, wcid: 2), Sale(300, wcid: 3), Sale(400, wcid: 4), Sale(500, wcid: 5), Sale(999, wcid: 6, tier: 13) };
            var s = MarketPricing.FromSales(Subject(wcid: 100), MarketCurrency.Pyreals, sales, Now);
            Assert.IsTrue(s.HasPrices);
            Assert.AreEqual("same type and tier", s.Basis);
            Assert.AreEqual(300L, s.Fair, "the tier 13 sale is not a comparable");
        }

        [TestMethod]
        public void Pricing_UntieredItem_NeverWidens()
        {
            var sales = new[] { Sale(100, wcid: 1, tier: null), Sale(200, wcid: 2, tier: null), Sale(300, wcid: 3, tier: null), Sale(400, wcid: 4, tier: null), Sale(500, wcid: 5, tier: null) };
            var s = MarketPricing.FromSales(Subject(wcid: 100, tier: null), MarketCurrency.Pyreals, sales, Now);
            Assert.IsFalse(s.HasPrices);
        }

        [TestMethod]
        public void Pricing_PrefersMatchingSetAndSpells()
        {
            var subject = Subject(set: 7, spells: new[] { 1, 2, 3 });
            var match = Sale(1000, set: 7, spells: "1,2,3");
            var other = Sale(5, set: 9, spells: "8");
            Assert.IsTrue(MarketPricing.Similarity(subject, match) > MarketPricing.Similarity(subject, other));
            var sales = Enumerable.Range(0, 25).Select(_ => Sale(5, set: 9, spells: "8")).Concat(Enumerable.Range(0, 5).Select(_ => Sale(1000, set: 7, spells: "1,2,3"))).ToList();
            var s = MarketPricing.FromSales(subject, MarketCurrency.Pyreals, sales, Now);
            Assert.AreEqual(1000L, s.Closest[0].Price, "best match first");
        }

        [TestMethod]
        public void Pricing_StacksPricePerUnit()
        {
            var sales = Enumerable.Range(0, 5).Select(_ => Sale(1000, stack: 10)).ToList(); // 100 each
            var s = MarketPricing.FromSales(Subject(stack: 3), MarketCurrency.Pyreals, sales, Now);
            Assert.AreEqual(300L, s.Fair);
        }

        [TestMethod]
        public void Pricing_Warnings()
        {
            var s = new MarketPricing.Suggestion { HasPrices = true, Fair = 1000, Currency = MarketCurrency.Pyreals };
            Assert.IsNotNull(MarketPricing.PriceWarning(299, s));
            Assert.IsNull(MarketPricing.PriceWarning(300, s));
            Assert.IsNull(MarketPricing.PriceWarning(3000, s));
            Assert.IsNotNull(MarketPricing.PriceWarning(3001, s));
            Assert.IsNull(MarketPricing.PriceWarning(1, new MarketPricing.Suggestion()), "no prices, no warning");
        }

        [TestMethod]
        public void Percentile_Interpolates()
        {
            var l = new List<decimal> { 10, 20, 30, 40 };
            Assert.AreEqual(17.5m, MarketPricing.Percentile(l, 0.25m));
            Assert.AreEqual(25m, MarketPricing.Percentile(l, 0.5m));
            Assert.AreEqual(5m, MarketPricing.Percentile(new List<decimal> { 5 }, 0.9m));
            Assert.AreEqual(0m, MarketPricing.Percentile(new List<decimal>(), 0.5m));
        }

        [TestMethod]
        public void BrokerShop_ShowsBoughtAndOwnStashOnly()
        {
            const uint me = 7, other = 9;
            MarketListing L(long id, string state, uint seller, uint? buyer, string name, int stack = 1) =>
                new MarketListing { Id = id, State = state, SellerAccount = seller, BuyerAccount = buyer, Name = name, StackSize = stack };
            var rows = new List<MarketListing>
            {
                L(1, ListingState.Sold, other, me, "Bought Sword"),
                L(2, ListingState.Sold, me, other, "Sold To Someone"),       // someone else's to collect
                L(3, ListingState.Stashed, me, null, "Unlisted Helm"),
                L(4, ListingState.Expired, me, null, "Expired Ring"),
                L(5, ListingState.Cancelled, me, null, "Cancelled Bow"),
                L(6, ListingState.Active, me, null, "Still For Sale"),
                L(7, ListingState.Stashed, other, null, "Not Mine"),
                L(8, ListingState.Claiming, other, me, "Being Delivered"),
            };
            var give = MarketService.GiveBackItems(rows, me);
            CollectionAssert.AreEqual(new long[] { 1, 3, 4, 5 }, give.Select(l => l.Id).ToArray());

        }

        [TestMethod]
        public void ClaimRecovery_WaitsWhileASaveMayRun_ThenFollowsTheRow()
        {
            var esc = MarketService.EscrowGuid;
            const uint pack = 0x50000001;
            // give-up took the copy out, but an overlapping save (or a batch that wrote nothing) may still be in flight:
            // while the account is online or saving, a row in escrow is left alone
            Assert.IsNull(MarketService.ClaimRecoveryTarget(ListingState.Claiming, esc, true, quiet: false));
            Assert.IsNull(MarketService.ClaimRecoveryTarget(ListingState.Returning, esc, true, quiet: false));
            // after logout with no save pending: still in escrow -> back to be collected again
            Assert.AreEqual(ListingState.Sold, MarketService.ClaimRecoveryTarget(ListingState.Claiming, esc, true, quiet: true));
            Assert.AreEqual(ListingState.Stashed, MarketService.ClaimRecoveryTarget(ListingState.Returning, esc, true, quiet: true));
            // the overlapping save landed in a pack (before or after logout): delivered, never reopened
            Assert.AreEqual(ListingState.Claimed, MarketService.ClaimRecoveryTarget(ListingState.Claiming, pack, true, quiet: false));
            Assert.AreEqual(ListingState.Returned, MarketService.ClaimRecoveryTarget(ListingState.Returning, pack, true, quiet: true));
            // the row is gone: frozen for staff; a row with no container (dropped on the ground) counts as delivered
            Assert.AreEqual(ListingState.Frozen, MarketService.ClaimRecoveryTarget(ListingState.Claiming, null, false, quiet: true));
            Assert.AreEqual(ListingState.Claimed, MarketService.ClaimRecoveryTarget(ListingState.Claiming, null, true, quiet: false));
        }

        [TestMethod]
        public void Text_NoArticle_AndExactAmounts()
        {
            Assert.AreEqual("Lump of Coal", MarketText.NoArticle("A Lump of Coal"));
            Assert.AreEqual("Ancient Relic", MarketText.NoArticle("An Ancient Relic"));
            Assert.AreEqual("Anvil", MarketText.NoArticle("Anvil"));
            Assert.AreEqual("A", MarketText.NoArticle("A"));
            Assert.AreEqual("1,501,000 py", MarketCurrencies.Exact(1_501_000, MarketCurrency.Pyreals));
        }

        [TestMethod]
        public void SaveClaim_NeverSavesAnItemThatWasUsedUp()
        {
            // SaveClaim needs a live player, a save queue and the market database, so the order is pinned in the source:
            // a claimed item that was consumed or merged away is destroyed, and saving it again would write its row back
            var source = TestSource.Read("ACE.Server", "Market", "MarketService.cs");
            var start = source.IndexOf("private static void SaveClaim(", System.StringComparison.Ordinal);
            var end = source.IndexOf("// sweeps", start, System.StringComparison.Ordinal);
            Assert.IsTrue(start >= 0 && end > start, "SaveClaim not found");
            var body = source.Substring(start, end - start);

            const string guard = "if (wo.IsDestroyed) { UsedUp(); return; }";
            var first = body.IndexOf(guard, System.StringComparison.Ordinal);
            var save = body.IndexOf("wo.SaveBiotaToDatabase(", System.StringComparison.Ordinal);
            Assert.IsTrue(first >= 0 && first < save, "a destroyed item is checked before it is saved");

            var retry = body.IndexOf("void Retry(bool unreadable)", System.StringComparison.Ordinal);
            var inRetry = body.IndexOf(guard, retry, System.StringComparison.Ordinal);
            var dirty = body.IndexOf("wo.ChangesDetected = true;", retry, System.StringComparison.Ordinal);
            Assert.IsTrue(inRetry > retry && inRetry < dirty, "a destroyed item is not marked for another save");

            // used up means delivered: the listing closes, it is never handed back
            var usedUp = body.Substring(body.IndexOf("void UsedUp()", System.StringComparison.Ordinal), retry - body.IndexOf("void UsedUp()", System.StringComparison.Ordinal));
            StringAssert.Contains(usedUp, "MarketDb.SetState(listingId, to, final);");
            StringAssert.Contains(usedUp, "NotBusy(p.Guid.Full, busyToken);");
        }
    }
}
