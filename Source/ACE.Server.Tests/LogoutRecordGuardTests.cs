using ACE.Server.Network;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    [TestClass]
    public class LogoutRecordGuardTests
    {
        [TestMethod]
        public void OnlyFirstClaimWins()
        {
            var g = new LogoutRecordGuard();
            Assert.IsTrue(g.TryClaim());
            for (var i = 0; i < 1000; i++)
                Assert.IsFalse(g.TryClaim());
        }

        [TestMethod]
        public void ResetAllowsNextLogin()
        {
            var g = new LogoutRecordGuard();
            Assert.IsTrue(g.TryClaim());
            g.Reset();
            Assert.IsTrue(g.TryClaim());
            Assert.IsFalse(g.TryClaim());
        }
    }
}
