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
    }
}
