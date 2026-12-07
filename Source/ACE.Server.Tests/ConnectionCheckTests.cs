using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Server.Managers;

namespace ACE.Server.Tests
{
    [TestClass]
    public class ConnectionCheckTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

        [TestMethod]
        public void Link_TokenFitsTheProgramsFileNameRule()
        {
            var token = new ConnectionCheckStore().Issue(7, Now);
            Assert.IsTrue(Regex.IsMatch(token, "^[A-Za-z0-9_-]{20,64}$"), token);
        }

        [TestMethod]
        public void Link_TakesOneReport_ForItsOwnerOnly()
        {
            var store = new ConnectionCheckStore();
            var token = store.Issue(7, Now);

            Assert.IsTrue(store.TrySubmit(token, "hello\r\nworld\u0007", Now.AddMinutes(1)));
            Assert.IsFalse(store.TrySubmit(token, "again", Now.AddMinutes(2)));
            Assert.IsNull(store.Owner(token, Now.AddMinutes(2)));
            Assert.AreEqual("hello\nworld", store.ReportFor(7, Now.AddMinutes(2)).Text);
            Assert.IsNull(store.ReportFor(8, Now.AddMinutes(2)));
            Assert.IsNull(store.ReportFor(7, Now.AddHours(26)));
        }

        [TestMethod]
        public void Link_Expires_AndANewOneReplacesIt()
        {
            var store = new ConnectionCheckStore();
            var first = store.Issue(7, Now);
            var second = store.Issue(7, Now.AddMinutes(1));

            Assert.IsNull(store.Owner(first, Now.AddMinutes(2)));
            Assert.AreEqual(7u, store.Owner(second, Now.AddMinutes(2)));
            Assert.IsNull(store.Owner(second, Now.AddMinutes(32)));
            Assert.IsFalse(store.TrySubmit(second, "late", Now.AddMinutes(32)));
            Assert.IsNull(store.Owner("made-up", Now));
            Assert.IsNull(store.Owner(null, Now));
        }

        [TestMethod]
        public void Link_IssueAndDownloadAreLimited()
        {
            var store = new ConnectionCheckStore();
            string token = null;
            for (var i = 0; i < ConnectionCheckStore.MaxIssuesPerWindow; i++)
                token = store.Issue(7, Now.AddSeconds(i));
            Assert.IsNull(store.Issue(7, Now.AddMinutes(1)));
            Assert.IsNotNull(store.Issue(8, Now.AddMinutes(1)));

            Assert.IsFalse(store.CanDownload("not-a-link", Now));
            for (var i = 0; i < ConnectionCheckStore.MaxDownloadsPerLink; i++)
            {
                Assert.IsTrue(store.CanDownload(token, Now.AddMinutes(1)), "asking counts nothing");
                Assert.IsTrue(store.TryDownload(token, Now.AddMinutes(1)));
            }
            Assert.IsFalse(store.CanDownload(token, Now.AddMinutes(1)));
            Assert.IsFalse(store.TryDownload(token, Now.AddMinutes(1)));

            Assert.IsNotNull(store.Issue(7, Now.AddMinutes(11)));
        }

        [TestMethod]
        public void Report_EmptyOrOversizedIsRefused()
        {
            Assert.IsNull(ConnectionCheckStore.Clean("  \n "));
            Assert.IsNull(ConnectionCheckStore.Clean(new string('a', ConnectionCheckStore.MaxReportChars + 1)));
        }

        [TestMethod]
        public void Program_IsOfferedOnlyWhenItsHashMatches()
        {
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
                var good = Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3 }));

                Assert.IsNull(ConnectionCheckStore.LoadProgram(path, new string('0', 64), out var problem));
                StringAssert.Contains(problem, "SHA-256");
                Assert.AreEqual(3, ConnectionCheckStore.LoadProgram(path, good, out _).Length);
                Assert.IsNull(ConnectionCheckStore.LoadProgram("", good, out _));
            }
            finally { File.Delete(path); }
        }

        [TestMethod]
        public void Program_AMismatchIsHashedOnce_AndRecoversWhenTheFileChanges()
        {
            var path = Path.GetTempFileName();
            try
            {
                var stamp = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
                File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
                File.SetLastWriteTimeUtc(path, stamp);
                var wanted = Convert.ToHexString(SHA256.HashData(new byte[] { 9, 9, 9 }));

                Assert.IsNull(ConnectionCheckStore.LoadProgram(path, wanted, out var first));
                StringAssert.Contains(first, "SHA-256");

                // same name, size, write time and wanted hash: the earlier answer is reused, the file is not read again
                // (the bytes now WOULD match; only a cached refusal can still say no)
                File.WriteAllBytes(path, new byte[] { 9, 9, 9 });
                File.SetLastWriteTimeUtc(path, stamp);
                Assert.IsNull(ConnectionCheckStore.LoadProgram(path, wanted, out var again));
                Assert.AreEqual(first, again);

                // a changed file is looked at again
                File.SetLastWriteTimeUtc(path, stamp.AddMinutes(1));
                Assert.AreEqual(3, ConnectionCheckStore.LoadProgram(path, wanted, out _).Length);
            }
            finally { File.Delete(path); }
        }

        [TestMethod]
        public void Link_ARefusedRequestKeepsThePlayersExistingLink()
        {
            var store = new ConnectionCheckStore();
            // ask until the per-player limit refuses; the link from the last accepted request must still work
            string latest = null;
            for (var i = 0; i < 50; i++)
            {
                var t = store.Issue(1, Now);
                if (t == null)
                    break;
                latest = t;
            }
            Assert.IsNotNull(latest);
            Assert.IsNull(store.Issue(1, Now), "the limit has been reached");
            Assert.AreEqual(1u, store.Owner(latest, Now), "the refusal removed the player's link");
        }

        [TestMethod]
        public void Link_WhenTheStoreIsFull_AReplacementStillWorks_AndANewPlayerIsRefused()
        {
            var store = new ConnectionCheckStore();
            string mine = null;
            for (uint a = 1; a <= ConnectionCheckStore.MaxLinks; a++)
            {
                var t = store.Issue(a, Now);
                Assert.IsNotNull(t);
                if (a == 1) mine = t;
            }
            Assert.IsNull(store.Issue(ConnectionCheckStore.MaxLinks + 1, Now), "a new player is refused when the store is full");
            Assert.AreEqual(1u, store.Owner(mine, Now), "the refusal removed nobody's link");

            // a player who already holds a link swaps it for a new one: the count does not grow
            var replacement = store.Issue(1, Now.AddMinutes(11));
            Assert.IsNotNull(replacement);
            Assert.IsNull(store.Owner(mine, Now.AddMinutes(11)));
        }
    }
}
