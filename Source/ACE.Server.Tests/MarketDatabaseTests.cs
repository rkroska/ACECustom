using System;
using System.IO;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Common;
using ACE.Database;
using ACE.Server.Market;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Player market tables against a real MySQL server, in a SCRATCH schema (ace_market_test_<process id>, dropped at the
    /// end) on the server named in Config.js, so two runs at once never share tables. Never touches the shard schema itself. Each test starts from empty tables, and every test ends by
    /// checking that the books balance.
    ///
    /// Runs only when ACE_MARKET_DB_TESTS=1 (otherwise Inconclusive); with the flag set, a setup failure fails every test.
    /// </summary>
    [TestClass]
    [TestCategory("MarketDatabase")]
    [DoNotParallelize]
    public class MarketDatabaseTests
    {
        private static readonly string Schema = $"ace_market_test_{Environment.ProcessId}_{Guid.NewGuid():N}";
        private static bool opted, ready;
        private static string notReady = "set ACE_MARKET_DB_TESTS=1 to run the database-backed market tests";

        [ClassInitialize]
        public static void Setup(TestContext context)
        {
            opted = Environment.GetEnvironmentVariable("ACE_MARKET_DB_TESTS") == "1";
            if (!opted) return;
            try
            {
                var here = Environment.CurrentDirectory;
                var config = new[]
                {
                    Environment.GetEnvironmentVariable("ACE_CONFIG"),
                    Path.Combine(here, @"..\..\..\..\..\ACE.Server\bin\x64\Release\net10.0\Config.js"),
                    Path.Combine(here, @"..\..\..\..\..\ACE.Server\Config.js"),
                }.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));
                if (config == null) { notReady = "no Config.js found (set ACE_CONFIG)"; return; }
                ConfigManager.Initialize(config);
                var c = ConfigManager.Config.MySql.Shard;
                if (c.Database.StartsWith("ace_market_test", StringComparison.OrdinalIgnoreCase)) { notReady = "Config.js already points at a scratch schema"; return; }

                // create the scratch schema through the shard connection, then point the market at it
                MarketDb.ConnectionStringOverride = MarketDb.BuildConnectionString(c.Host, c.Port, c.Username, c.Password, c.Database);
                MarketDb.RunRawForTests($"CREATE DATABASE IF NOT EXISTS `{Schema}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
                MarketDb.ConnectionStringOverride = MarketDb.BuildConnectionString(c.Host, c.Port, c.Username, c.Password, Schema);
                MarketDb.ResetSchemaFlag();
                ready = true;
            }
            catch (Exception ex) { notReady = "setup failed: " + ex.Message; }
        }

        [ClassCleanup]
        public static void DropSchema()
        {
            if (!ready) return;
            try { MarketDb.RunRawForTests($"DROP DATABASE IF EXISTS `{Schema}`"); }
            catch (Exception ex) { Console.WriteLine($"could not drop {Schema}: {ex.Message}"); }
        }

        [TestInitialize]
        public void Clean()
        {
            if (!ready)
            {
                if (opted) Assert.Fail(notReady); // asked for the database tests: a broken setup must not look like a pass
                Assert.Inconclusive(notReady);
            }
            foreach (var t in new[] { "market_journal", "market_listing", "market_wallet_op", "market_wallet", "market_tax", "market_config", "market_flag" })
                MarketDb.RunRawForTests($"DROP TABLE IF EXISTS `{t}`");
            MarketDb.ResetSchemaFlag();
        }

        [TestCleanup]
        public void BooksBalance()
        {
            if (!ready) return;
            var books = MarketDb.CheckBooks();
            CollectionAssert.AreEquivalent(Enum.GetValues<MarketCurrency>(), books.Select(b => b.Currency).ToArray(), "every currency is checked once");
            foreach (var b in books)
                Assert.IsTrue(b.Balanced, $"{b.Currency}: gap {b.Gap}, journal gap {b.JournalGap}");
        }

        [TestMethod]
        public void ConnectionString_KeepsAPasswordWithDelimiters()
        {
            if (!ready) return;
            var cs = MarketDb.BuildConnectionString("h", 3306, "u", "a;b=c'\"d", "db");
            var b = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = cs };
            Assert.AreEqual("a;b=c'\"d", b["password"]);
            Assert.AreEqual("db", b["database"]);
        }

        private const uint Seller = 9001, Buyer = 9002;

        private static void Fund(uint account, long amount, MarketCurrency c = MarketCurrency.Pyreals)
        {
            var op = MarketDb.CreateDepositOp(account, account + 0x50000000u, c, amount);
            Assert.IsTrue(MarketDb.FinishDeposit(op));
        }

        private static long Free(uint account, MarketCurrency c = MarketCurrency.Pyreals) => MarketDb.GetWallet(account)[c].Free;

        /// <summary>An item handed to the broker: a stashed row with no price.</summary>
        private static long Stashed(uint itemGuid = 0x80000001, uint seller = Seller, int stashCap = 25, string snapshot = "{}")
        {
            var id = MarketDb.InsertListing(new MarketListing
            {
                ItemGuid = itemGuid, Wcid = 100, StackSize = 1, Name = "Test Sword", ItemType = 1, Tier = 12,
                SellerAccount = seller, SellerChar = seller + 0x50000000u, SellerName = "Seller", Currency = MarketCurrency.Pyreals, Price = 0,
                EndsAt = DateTime.UtcNow, SnapshotJson = snapshot,
            }, stashCap);
            Assert.IsNotNull(id);
            Assert.IsTrue(MarketDb.SetState(id.Value, ListingState.PendingEscrow, ListingState.Stashed));
            return id.Value;
        }

        /// <summary>A stashed item put up for sale, the way /market list and the website do it.</summary>
        private static long OpenListing(uint itemGuid = 0x80000001, long price = 1000, MarketCurrency c = MarketCurrency.Pyreals, uint seller = Seller, string snapshot = "{}")
        {
            var id = Stashed(itemGuid, seller, snapshot: snapshot);
            Assert.AreEqual(MarketDb.ListResult.Ok, MarketDb.ListFromStash(id, seller, c, price, DateTime.UtcNow.AddDays(1), null, 25));
            return id;
        }

        [TestMethod]
        public void ListFromStash_Guards()
        {
            var id = Stashed(0x80000010);
            Assert.AreEqual(MarketDb.ListResult.NotFound, MarketDb.ListFromStash(999999999, Seller, MarketCurrency.Pyreals, 5, DateTime.UtcNow.AddDays(1), null, 25));
            Assert.AreEqual(MarketDb.ListResult.NotYours, MarketDb.ListFromStash(id, Buyer, MarketCurrency.Pyreals, 5, DateTime.UtcNow.AddDays(1), null, 25));
            Assert.AreEqual(MarketDb.ListResult.Ok, MarketDb.ListFromStash(id, Seller, MarketCurrency.Luminance, 5, DateTime.UtcNow.AddDays(1), "note", 25));
            var l = MarketDb.GetListing(id);
            Assert.AreEqual(ListingState.Active, l.State);
            Assert.AreEqual(MarketCurrency.Luminance, l.Currency);
            Assert.AreEqual(5L, l.Price);
            Assert.AreEqual(MarketDb.ListResult.NotInStash, MarketDb.ListFromStash(id, Seller, MarketCurrency.Pyreals, 7, DateTime.UtcNow.AddDays(1), null, 25), "re-pricing needs an unlist first");

            // the for-sale cap counts active listings only
            var second = Stashed(0x80000011);
            Assert.AreEqual(MarketDb.ListResult.TooMany, MarketDb.ListFromStash(second, Seller, MarketCurrency.Pyreals, 5, DateTime.UtcNow.AddDays(1), null, 1));
            Assert.IsTrue(MarketDb.CancelBySeller(id, Seller));
            Assert.AreEqual(ListingState.Stashed, MarketDb.GetListing(id).State, "unlisting puts it back in the stash");
            Assert.AreEqual(MarketDb.ListResult.Ok, MarketDb.ListFromStash(second, Seller, MarketCurrency.Pyreals, 5, DateTime.UtcNow.AddDays(1), null, 1));
            Assert.AreEqual(MarketDb.ListResult.Ok, MarketDb.ListFromStash(id, Seller, MarketCurrency.Pyreals, 9, DateTime.UtcNow.AddDays(1), null, 2), "re-listed at a new price");
        }

        [TestMethod]
        public void Race_TwoBuyersOneListing_OneSale_MoneyKept()
        {
            const uint Other = Buyer + 1;
            Fund(Buyer, 5_000);
            Fund(Other, 5_000);
            for (var round = 0; round < 20; round++)
            {
                var id = OpenListing(itemGuid: 0x80000100u + (uint)round, price: 100);
                var results = new BuyResult[2];
                using var go = new System.Threading.ManualResetEventSlim();
                var a = System.Threading.Tasks.Task.Run(() => { go.Wait(); results[0] = MarketDb.Buy(id, Buyer, 2, "A", 0, TimeSpan.Zero, null, out _); });
                var b = System.Threading.Tasks.Task.Run(() => { go.Wait(); results[1] = MarketDb.Buy(id, Other, 3, "B", 0, TimeSpan.Zero, null, out _); });
                go.Set();
                System.Threading.Tasks.Task.WaitAll(a, b);
                Assert.AreEqual(1, results.Count(r => r == BuyResult.Ok), $"round {round}: exactly one sale ({results[0]}, {results[1]})");
            }
            Assert.AreEqual(10_000L - 20 * 100, Free(Buyer) + Free(Other), "the buyers paid for exactly 20 sales");
            Assert.AreEqual(20 * 100L, Free(Seller), "the seller got exactly 20 sales");
            Assert.IsTrue(MarketDb.CheckBooks().All(x => x.Balanced));
        }

        [TestMethod]
        public void Race_CrossingBuys_NoDeadlock()
        {
            // A buys B's listing while B buys A's: both wallets are locked in one order, so neither waits on the other
            const uint A = Seller, B = Buyer;
            Fund(A, 10_000);
            Fund(B, 10_000);
            for (var round = 0; round < 20; round++)
            {
                var ofA = OpenListing(itemGuid: 0x80000200u + (uint)round, price: 10, seller: A);
                var ofB = OpenListing(itemGuid: 0x80000300u + (uint)round, price: 10, seller: B);
                var results = new BuyResult[2];
                using var go = new System.Threading.ManualResetEventSlim();
                var t1 = System.Threading.Tasks.Task.Run(() => { go.Wait(); results[0] = MarketDb.Buy(ofB, A, 2, "A", 0, TimeSpan.Zero, null, out _); });
                var t2 = System.Threading.Tasks.Task.Run(() => { go.Wait(); results[1] = MarketDb.Buy(ofA, B, 3, "B", 0, TimeSpan.Zero, null, out _); });
                go.Set();
                Assert.IsTrue(System.Threading.Tasks.Task.WaitAll(new[] { t1, t2 }, TimeSpan.FromSeconds(30)), $"round {round} hung");
                Assert.AreEqual(BuyResult.Ok, results[0], $"round {round}");
                Assert.AreEqual(BuyResult.Ok, results[1], $"round {round}");
            }
            Assert.AreEqual(10_000L, Free(A));
            Assert.AreEqual(10_000L, Free(B));
            Assert.IsTrue(MarketDb.CheckBooks().All(x => x.Balanced));
        }

        [TestMethod]
        public void StashCap_IgnoresItemsAlreadySold()
        {
            Fund(Buyer, 10_000);
            var id = OpenListing(itemGuid: 0x80000012, price: 100);
            Assert.AreEqual(BuyResult.Ok, MarketDb.Buy(id, Buyer, 2, "Buyer", 0, TimeSpan.Zero, null, out _));
            // the seller's one stash slot is free again once the item is sold, even before the buyer collects it
            Stashed(0x80000013, stashCap: 1);
        }

        [TestMethod]
        public void Deposit_CreditsOnlyWhenFinished_AndOnlyOnce()
        {
            var op = MarketDb.CreateDepositOp(Buyer, 1, MarketCurrency.Luminance, 500);
            Assert.AreEqual(0L, Free(Buyer, MarketCurrency.Luminance), "pending deposit credits nothing");
            Assert.IsTrue(MarketDb.FinishDeposit(op));
            Assert.IsFalse(MarketDb.FinishDeposit(op), "second finish does nothing");
            Assert.IsFalse(MarketDb.CancelOp(op, "late"), "a finished op can't be cancelled");
            Assert.AreEqual(500L, Free(Buyer, MarketCurrency.Luminance));
        }

        [TestMethod]
        public void Deposit_CancelledByTheSweep_CreditsNothing()
        {
            var op = MarketDb.CreateDepositOp(Buyer, 1, MarketCurrency.Pyreals, 500);
            Assert.IsTrue(MarketDb.CancelOp(op, "bank debit never saved"));
            Assert.IsFalse(MarketDb.FinishDeposit(op));
            Assert.AreEqual(0L, Free(Buyer));
        }

        [TestMethod]
        public void Withdraw_DebitsAtOnce_RefundsOnCancel_RefusesOverdraw()
        {
            Fund(Buyer, 1000);
            Assert.IsNull(MarketDb.CreateWithdrawOp(Buyer, 1, MarketCurrency.Pyreals, 1001));
            var op = MarketDb.CreateWithdrawOp(Buyer, 1, MarketCurrency.Pyreals, 400);
            Assert.IsNotNull(op);
            Assert.AreEqual(600L, Free(Buyer));
            Assert.IsTrue(MarketDb.CancelOp(op.Value, "bank credit never saved"));
            Assert.AreEqual(1000L, Free(Buyer));
            var op2 = MarketDb.CreateWithdrawOp(Buyer, 1, MarketCurrency.Pyreals, 1000).Value;
            Assert.IsTrue(MarketDb.FinishWithdraw(op2));
            Assert.IsFalse(MarketDb.CancelOp(op2, "late"), "a finished withdrawal can't be refunded");
            Assert.AreEqual(0L, Free(Buyer));
        }

        private static long Due(uint account, MarketCurrency c = MarketCurrency.Pyreals) => MarketDb.PayoutDue(account).TryGetValue(c, out var v) ? v : 0;

        [TestMethod]
        public void Payout_OnlySaleMoneyIsOwed_PaidDown_OwedAgainOnCancel()
        {
            Fund(Buyer, 5000);
            Assert.AreEqual(0L, Due(Buyer), "deposited money is never paid out by itself");
            var id = OpenListing(itemGuid: 0x80000300, price: 1000);
            Assert.AreEqual(BuyResult.Ok, MarketDb.Buy(id, Buyer, 2, "Buyer", 0, TimeSpan.Zero, null, out _));
            Assert.AreEqual(1000L, Due(Seller), "the sale is owed to the seller's bank");
            Assert.IsTrue(MarketDb.AccountsOwedPayout().Contains(Seller));
            Fund(Seller, 500);
            Assert.AreEqual(1000L, Due(Seller), "a deposit doesn't add to what is owed");

            var op = MarketDb.CreateWithdrawOp(Seller, 1, MarketCurrency.Pyreals, 1000, payout: true).Value;
            Assert.AreEqual(0L, Due(Seller));
            Assert.AreEqual(500L, Free(Seller), "the deposit stays in the wallet");
            Assert.IsTrue(MarketDb.CancelOp(op, "bank refused"));
            Assert.AreEqual(1000L, Due(Seller), "a cancelled payout is owed again");
            Assert.AreEqual(1500L, Free(Seller));

            // spending lowers what is owed to what is left
            var w = MarketDb.CreateWithdrawOp(Seller, 1, MarketCurrency.Pyreals, 1200).Value;
            Assert.IsTrue(MarketDb.FinishWithdraw(w));
            Assert.AreEqual(300L, Due(Seller));

            // a stale payout (read 300 owed, but the money was spent and a deposit refilled the wallet) is refused: it
            // would pay out deposited money
            var spend = MarketDb.CreateWithdrawOp(Seller, 1, MarketCurrency.Pyreals, 300).Value;
            Assert.IsTrue(MarketDb.FinishWithdraw(spend));
            Fund(Seller, 400);
            Assert.AreEqual(0L, Due(Seller));
            Assert.IsNull(MarketDb.CreateWithdrawOp(Seller, 1, MarketCurrency.Pyreals, 300, payout: true), "nothing is owed, so no payout");
            Assert.AreEqual(400L, Free(Seller));
            Assert.IsTrue(MarketDb.CheckBooks().All(x => x.Balanced));
        }

        [TestMethod]
        public void Withdraw_CancelOwesBackOnlyTheSaleMoneyItTook()
        {
            Fund(Buyer, 5000);
            var id = OpenListing(itemGuid: 0x80000310, price: 1000);
            Assert.AreEqual(BuyResult.Ok, MarketDb.Buy(id, Buyer, 2, "Buyer", 0, TimeSpan.Zero, null, out _));
            Fund(Seller, 500);
            Assert.AreEqual(1000L, Due(Seller));

            // a manual withdrawal of everything takes the owed sale money too; a cancel owes it again
            var all = MarketDb.CreateWithdrawOp(Seller, 1, MarketCurrency.Pyreals, 1500).Value;
            Assert.AreEqual(0L, Due(Seller));
            Assert.IsTrue(MarketDb.CancelOp(all, "bank refused"));
            Assert.AreEqual(1000L, Due(Seller), "the sale money is owed again");
            Assert.AreEqual(1500L, Free(Seller));

            // one that takes only part of it owes back only that part
            var part = MarketDb.CreateWithdrawOp(Seller, 1, MarketCurrency.Pyreals, 600).Value;
            Assert.AreEqual(900L, Due(Seller));
            Assert.IsTrue(MarketDb.CancelOp(part, "bank refused"));
            Assert.AreEqual(1000L, Due(Seller));

            // one that takes only deposited money owes nothing new
            var dep = MarketDb.CreateWithdrawOp(Seller, 1, MarketCurrency.Pyreals, 500).Value;
            Assert.AreEqual(1000L, Due(Seller));
            Assert.IsTrue(MarketDb.CancelOp(dep, "bank refused"));
            Assert.AreEqual(1000L, Due(Seller), "a refunded deposit is not sale money");
            Assert.AreEqual(1500L, Free(Seller));
            Assert.IsTrue(MarketDb.CheckBooks().All(x => x.Balanced));
        }

        [TestMethod]
        public void Buy_MovesMoneyAndTax_Once()
        {
            Fund(Buyer, 5000);
            var id = OpenListing(price: 1000);
            var r = MarketDb.Buy(id, Buyer, 2, "Buyer", 0.01, TimeSpan.Zero, 1000, out var l);
            Assert.AreEqual(BuyResult.Ok, r);
            Assert.AreEqual(ListingState.Sold, l.State);
            Assert.IsNotNull(l.SoldAt, "Buy returns the sale time it wrote");
            Assert.AreEqual(MarketDb.GetListing(id).SoldAt?.ToString("s"), l.SoldAt?.ToString("s"));
            Assert.AreEqual(10L, l.Tax);
            Assert.AreEqual(4000L, Free(Buyer));
            Assert.AreEqual(990L, Free(Seller));
            Assert.AreEqual(BuyResult.NotActive, MarketDb.Buy(id, Buyer, 2, "Buyer", 0.01, TimeSpan.Zero, 1000, out _), "no second sale");
            Assert.AreEqual(4000L, Free(Buyer));
            Assert.AreEqual(1, MarketDb.Claimable(Buyer).Count);
        }

        [TestMethod]
        public void ReviewLog_RecordsFlags_AndCountsRepeatTrades()
        {
            Fund(Buyer, 5000);
            var id = OpenListing(price: 1000);
            Assert.AreEqual(0, MarketDb.SalesBetween(Seller, Buyer, 7));
            Assert.AreEqual(BuyResult.Ok, MarketDb.Buy(id, Buyer, 2, "Buyer", 0, TimeSpan.Zero, 1000, out var l));
            Assert.AreEqual(1, MarketDb.SalesBetween(Seller, Buyer, 7));
            Assert.AreEqual(1, MarketDb.SalesBetween(Buyer, Seller, 7), "either direction counts");
            MarketDb.AddFlag("same_ip_blocked", l, Buyer, "Buyer", "shared IP 10.0.0.1");
            MarketDb.AddFlag("cheap_sale", l, Buyer, "Buyer", "under a tenth");
            var all = MarketDb.RecentFlags(10);
            Assert.AreEqual(2, all.Count);
            Assert.AreEqual("cheap_sale", all[0].Kind, "newest first");
            Assert.AreEqual(id, all[1].ListingId);
            Assert.AreEqual(Seller, all[1].SellerAccount);
            Assert.AreEqual(1000L, all[1].Price);
            var ip = MarketDb.RecentFlags(10, "same_ip_blocked");
            Assert.AreEqual(1, ip.Count);
            Assert.AreEqual("shared IP 10.0.0.1", ip[0].Detail);
        }

        [TestMethod]
        public void Buy_Refusals()
        {
            Fund(Buyer, 500);
            var id = OpenListing(price: 1000);
            Assert.AreEqual(BuyResult.NotEnoughMoney, MarketDb.Buy(id, Buyer, 2, "Buyer", 0.01, TimeSpan.Zero, 1000, out _));
            Assert.AreEqual(BuyResult.OwnListing, MarketDb.Buy(id, Seller, 1, "Seller", 0.01, TimeSpan.Zero, 1000, out _));
            Assert.AreEqual(BuyResult.TooSoon, MarketDb.Buy(id, Buyer, 2, "Buyer", 0.01, TimeSpan.FromMinutes(5), 1000, out _));
            Assert.AreEqual(BuyResult.PriceChanged, MarketDb.Buy(id, Buyer, 2, "Buyer", 0.01, TimeSpan.Zero, 999, out _), "price changed");
            Assert.AreEqual(BuyResult.PriceChanged, MarketDb.Buy(id, Buyer, 2, "Buyer", 0.01, TimeSpan.Zero, 1000, out _, expectedCurrency: MarketCurrency.Luminance), "currency changed");
            Assert.AreEqual(BuyResult.NotFound, MarketDb.Buy(id + 99, Buyer, 2, "Buyer", 0.01, TimeSpan.Zero, null, out _));
            Assert.AreEqual(500L, Free(Buyer));
            Assert.AreEqual(ListingState.Active, MarketDb.GetListing(id).State);
        }

        [TestMethod]
        public void OneOpenListingPerItem_AndTheAccountCap()
        {
            OpenListing(itemGuid: 0x80000005);
            var dup = MarketDb.InsertListing(new MarketListing
            {
                ItemGuid = 0x80000005, Wcid = 100, StackSize = 1, Name = "Dup", ItemType = 1, SellerAccount = Seller, SellerName = "Seller",
                Currency = MarketCurrency.Pyreals, Price = 5, EndsAt = DateTime.UtcNow.AddDays(1),
            }, 25);
            Assert.IsNull(dup, "the same item can't be open twice");

            var capped = MarketDb.InsertListing(new MarketListing
            {
                ItemGuid = 0x80000006, Wcid = 100, StackSize = 1, Name = "Over cap", ItemType = 1, SellerAccount = Seller, SellerName = "Seller",
                Currency = MarketCurrency.Pyreals, Price = 5, EndsAt = DateTime.UtcNow.AddDays(1),
            }, 1);
            Assert.IsNull(capped, "cap of 1 already used");
        }

        [TestMethod]
        public void Cancel_ThenClaimFlow_StateGuards()
        {
            var id = OpenListing();
            Assert.IsFalse(MarketDb.CancelBySeller(id, Buyer), "only the seller");
            Assert.IsTrue(MarketDb.CancelBySeller(id, Seller));
            Assert.IsFalse(MarketDb.CancelBySeller(id, Seller), "only once");
            Assert.AreEqual(1, MarketDb.Claimable(Seller).Count);
            Assert.IsTrue(MarketDb.SetState(id, ListingState.Stashed, ListingState.Returning));
            Assert.IsFalse(MarketDb.SetState(id, ListingState.Stashed, ListingState.Returning), "a second claim can't start");
            Assert.IsTrue(MarketDb.SetState(id, ListingState.Returning, ListingState.Returned));
            Assert.AreEqual(0, MarketDb.Claimable(Seller).Count);
        }

        [TestMethod]
        public void Expire_OnlyPastEnd()
        {
            var id = OpenListing();
            Assert.AreEqual(0, MarketDb.ExpireDue());
            MarketDb.RunRawForTests($"UPDATE market_listing SET ends_at = UTC_TIMESTAMP() - INTERVAL 1 MINUTE WHERE id={id}");
            MarketDb.SearchActive(new MarketDb.SearchFilter(), out var shown);
            Assert.AreEqual(0, shown, "past its end, not for sale, even before the sweep");
            Assert.AreEqual(1, MarketDb.ExpireDue());
            Assert.AreEqual(ListingState.Stashed, MarketDb.GetListing(id).State, "an unsold listing goes back to the stash");
            Assert.AreEqual(BuyResult.NotActive, MarketDb.Buy(id, Buyer, 2, "Buyer", 0.01, TimeSpan.Zero, null, out _));
        }

        [TestMethod]
        public void Search_And_History()
        {
            Fund(Buyer, 10_000);
            var a = OpenListing(itemGuid: 0x80000010, price: 100);
            OpenListing(itemGuid: 0x80000011, price: 200, c: MarketCurrency.Luminance);
            var all = MarketDb.SearchActive(new MarketDb.SearchFilter { Text = "sword" }, out var total);
            Assert.AreEqual(2, total);
            MarketDb.SearchActive(new MarketDb.SearchFilter { Currency = MarketCurrency.Luminance }, out total);
            Assert.AreEqual(1, total);
            MarketDb.SearchActive(new MarketDb.SearchFilter { MaxPrice = 150 }, out total);
            Assert.AreEqual(2, total, "a price ceiling without a currency is ignored");
            MarketDb.SearchActive(new MarketDb.SearchFilter { MaxPrice = 150, Currency = MarketCurrency.Pyreals }, out total);
            Assert.AreEqual(1, total);
            Assert.AreEqual(BuyResult.Ok, MarketDb.Buy(a, Buyer, 2, "Buyer", 0.01, TimeSpan.Zero, 100, out _));
            Assert.AreEqual(1, MarketDb.RecentSales(DateTime.UtcNow.AddDays(-1)).Count);
            Assert.AreEqual(1, MarketDb.RecentSales(DateTime.UtcNow.AddDays(-1), wcid: 100, currency: MarketCurrency.Pyreals).Count);
        }

        [TestMethod]
        public void TransferState_ChangesWhenAnOpStartsOrSettles()
        {
            Fund(Buyer, 1000);
            var a = MarketDb.ReadTransferState();
            Assert.IsTrue(a.SameAs(MarketDb.ReadTransferState()));
            Assert.AreEqual(0, a.Pending.Count);
            var op = MarketDb.CreateWithdrawOp(Buyer, Buyer + 0x50000000u, MarketCurrency.Pyreals, 400, false);
            Assert.IsNotNull(op);
            var b = MarketDb.ReadTransferState();
            Assert.IsFalse(a.SameAs(b), "a new op moves the state");
            Assert.AreEqual(1, b.Pending.Count);
            Assert.IsFalse(b.Pending[0].Deposit);
            Assert.AreEqual(400, b.Pending[0].Amount);
            Assert.IsTrue(MarketDb.FinishWithdraw(op.Value));
            var c = MarketDb.ReadTransferState();
            Assert.IsFalse(b.SameAs(c), "a settled op moves the state");
            Assert.AreEqual(0, c.Pending.Count);
        }

        [TestMethod]
        public void Search_SpellNameIgnoresCase()
        {
            OpenListing(itemGuid: 0x80000020, snapshot: "{\"Spells\":[{\"Id\":1,\"Name\":\"Blood Drinker Self VIII\"}]}");
            OpenListing(itemGuid: 0x80000021, snapshot: "{\"Spells\":[{\"Id\":2,\"Name\":\"Swift Killer Self VIII\"}]}");
            MarketDb.SearchActive(new MarketDb.SearchFilter { Spell = "blood drinker" }, out var total);
            Assert.AreEqual(1, total);
            MarketDb.SearchActive(new MarketDb.SearchFilter { Spell = "SELF viii" }, out total);
            Assert.AreEqual(2, total);
            MarketDb.SearchActive(new MarketDb.SearchFilter { Spell = "Heart Seeker" }, out total);
            Assert.AreEqual(0, total);
        }

        [TestMethod]
        public void ListingsInState_ReadsPastTheFirstPage()
        {
            var ids = new[] { Stashed(itemGuid: 0x80000030), Stashed(itemGuid: 0x80000031), Stashed(itemGuid: 0x80000032) };
            foreach (var id in ids)
                Assert.IsTrue(MarketDb.SetState(id, ListingState.Stashed, ListingState.Returning));
            var seen = MarketDb.ListingsInState(ListingState.Returning, pageSize: 2).Select(l => l.Id).ToList();
            CollectionAssert.AreEquivalent(ids, seen);
        }

        [TestMethod]
        public void Search_WeaponSkillMatchesACapturedWeapon()
        {
            var sword = MarketTests.SnapOf(ACE.Entity.Enum.WeenieType.MeleeWeapon,
                new() { [ACE.Entity.Enum.Properties.PropertyInt.WeaponSkill] = 44, [ACE.Entity.Enum.Properties.PropertyInt.Damage] = 100 }, new());
            OpenListing(itemGuid: 0x80000040, snapshot: sword.ToJson());
            OpenListing(itemGuid: 0x80000041);
            MarketDb.SearchActive(new MarketDb.SearchFilter { WeaponSkill = 44 }, out var total);
            Assert.AreEqual(1, total);
        }

        [TestMethod]
        public void SameIpSales_ShowInHistory_ButNotInPricing()
        {
            Fund(Buyer, 10_000);
            var a = OpenListing(itemGuid: 0x80000020, price: 100);
            var b = OpenListing(itemGuid: 0x80000021, price: 300);
            Assert.AreEqual(BuyResult.Ok, MarketDb.Buy(a, Buyer, 2, "Buyer", 0, TimeSpan.Zero, 100, out _, sameIp: true));
            Assert.AreEqual(BuyResult.Ok, MarketDb.Buy(b, Buyer, 2, "Buyer", 0, TimeSpan.Zero, 300, out var lb));
            Assert.AreEqual(0L, lb.Tax, "no tax at rate 0");
            Assert.AreEqual(2, MarketDb.RecentSales(DateTime.UtcNow.AddDays(-1)).Count);
            var priced = MarketDb.RecentSales(DateTime.UtcNow.AddDays(-1), forPricing: true);
            Assert.AreEqual(1, priced.Count);
            Assert.AreEqual(b, priced[0].Id);
        }

        [TestMethod]
        public void Books_DetectATamperedWallet()
        {
            Fund(Buyer, 1000);
            MarketDb.RunRawForTests($"UPDATE market_wallet SET free = free + 1 WHERE account_id={Buyer}");
            var py = MarketDb.CheckBooks().First(b => b.Currency == MarketCurrency.Pyreals);
            Assert.IsFalse(py.Balanced);
            MarketDb.RunRawForTests($"UPDATE market_wallet SET free = free - 1 WHERE account_id={Buyer}");
        }

        [TestMethod]
        public void Books_DetectMoneyMovedBetweenAccounts()
        {
            Fund(Buyer, 1000);
            Fund(Seller, 1000);
            // totals unchanged, but 1 left one account for another with no journal rows
            MarketDb.RunRawForTests($"UPDATE market_wallet SET free = free - 1 WHERE account_id={Buyer} AND currency=1");
            MarketDb.RunRawForTests($"UPDATE market_wallet SET free = free + 1 WHERE account_id={Seller} AND currency=1");
            var py = MarketDb.CheckBooks().First(b => b.Currency == MarketCurrency.Pyreals);
            Assert.AreEqual(0, py.Gap);
            Assert.AreEqual(0, py.JournalGap);
            Assert.AreEqual(2, py.AccountsOff);
            Assert.IsFalse(py.Balanced);
            MarketDb.RunRawForTests($"UPDATE market_wallet SET free = free + 1 WHERE account_id={Buyer} AND currency=1");
            MarketDb.RunRawForTests($"UPDATE market_wallet SET free = free - 1 WHERE account_id={Seller} AND currency=1");
        }
    }
}
