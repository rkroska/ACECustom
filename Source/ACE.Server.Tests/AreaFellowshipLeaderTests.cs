using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Server.Entity;

namespace ACE.Server.Tests
{
    /// <summary>The client crashes on a fellowship leader that is not a member (#673).</summary>
    [TestClass]
    public class AreaFellowshipLeaderTests
    {
        [TestMethod]
        public void CurrentLeaderStaysWhileAMember() =>
            Assert.AreEqual(0x50000005u, Fellowship.PickShownLeader(0x50000005u, new[] { 0x50000001u, 0x50000005u }));

        [TestMethod]
        public void DepartedOrMadeUpLeaderIsReplacedByTheLowestMember()
        {
            Assert.AreEqual(0x50000002u, Fellowship.PickShownLeader(0x50000009u, new[] { 0x50000007u, 0x50000002u }));
            Assert.AreEqual(0x50000002u, Fellowship.PickShownLeader(0x60000001u, new[] { 0x50000002u }));
        }

        [TestMethod]
        public void NoMembersKeepsTheCurrentValue() =>
            Assert.AreEqual(0x50000005u, Fellowship.PickShownLeader(0x50000005u, new uint[0]));
    }
}
