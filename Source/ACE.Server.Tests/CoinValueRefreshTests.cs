using System;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Player.CoinValue is a cached wealth total that counts banked pyreals. These pin its refresh after each bank
    /// change, and at the vendor, in the source: none of them can be reached without a live player and session.
    /// </summary>
    [TestClass]
    public class CoinValueRefreshTests
    {
        private const string Refresh = "RefreshCoinValueAfterBankChange()";

        /// <summary>The text of <paramref name="source"/> from <paramref name="start"/> up to the next <paramref name="end"/>.</summary>
        private static string Between(string source, string start, string end)
        {
            var from = source.IndexOf(start, StringComparison.Ordinal);
            Assert.IsTrue(from >= 0, $"'{start}' not found");
            var to = source.IndexOf(end, from + start.Length, StringComparison.Ordinal);
            Assert.IsTrue(to > from, $"'{end}' not found after '{start}'");
            return source.Substring(from, to - from);
        }

        [TestMethod]
        public void ForgeChargeFee_RefreshesCoinValueAfterTheBankDebit()
        {
            var source = TestSource.Read("ACE.Server", "Entity", "ForgeService.cs");
            var body = Between(source, "public static bool ChargeFee(", "// ---");

            var debit = body.IndexOf("player.BankedPyreals = bank - fromBank;", StringComparison.Ordinal);
            Assert.IsTrue(debit >= 0, "the bank debit moved: update this test");
            Assert.IsTrue(body.IndexOf(Refresh, debit, StringComparison.Ordinal) > debit,
                "ChargeFee must refresh CoinValue after it lowers the bank");
        }

        [TestMethod]
        public void Clap_RefreshesCoinValueAfterTheBankDebit()
        {
            var source = TestSource.Read("ACE.Server", "Command", "Handlers", "PlayerCommands.cs");
            var debit = source.IndexOf("session.Player.BankedPyreals -= totalClapCost;", StringComparison.Ordinal);
            Assert.IsTrue(debit >= 0, "the /clap bank debit moved: update this test");

            var after = source.Substring(debit, 400);
            Assert.IsTrue(after.Contains(Refresh), "/clap must refresh CoinValue right after it lowers the bank");
        }

        [TestMethod]
        public void Vendor_MeasuresEveryBuyerAgainBeforeThePyrealCheck()
        {
            var source = TestSource.Read("ACE.Server", "WorldObjects", "Vendor.cs");
            var check = source.IndexOf("if (player.CoinValue < totalPrice)", StringComparison.Ordinal);
            Assert.IsTrue(check >= 0, "the vendor pyreal check moved: update this test");

            var before = source.Substring(check - 400, 400);
            var refresh = before.LastIndexOf("player." + Refresh, StringComparison.Ordinal);
            Assert.IsTrue(refresh >= 0, "the vendor must refresh CoinValue just before it checks the price");

            // unconditional: nothing between the refresh and the check, and no 'if' guarding the refresh
            var line = before.Substring(0, refresh).TrimEnd();
            Assert.IsFalse(line.EndsWith(")"), "the refresh must not sit behind a condition");
        }
    }
}
