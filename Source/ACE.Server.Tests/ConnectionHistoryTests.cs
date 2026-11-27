using System;
using System.Collections.Concurrent;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Server.Managers;
using ACE.Server.Network.Enum;

namespace ACE.Server.Tests
{
    [TestClass]
    public class ConnectionHistoryTests
    {
        [TestMethod]
        public void EveryTerminationReason_HasARealExplanation()
        {
            // None and PongSentClosingConnection are not shown (Pong is never recorded); every other reason must say something
            var skip = new[] { SessionTerminationReason.None, SessionTerminationReason.PongSentClosingConnection };
            foreach (SessionTerminationReason reason in Enum.GetValues(typeof(SessionTerminationReason)))
            {
                if (skip.Contains(reason))
                    continue;
                var (title, explanation, side) = ConnectionHistory.Explain(reason.ToString());
                Assert.AreNotEqual("Disconnected", title, $"{reason} has no explanation");
                Assert.AreNotEqual(ConnectionHistory.Side.Unknown, side, $"{reason} has no side");
                Assert.IsFalse(string.IsNullOrWhiteSpace(explanation));
            }
        }

        [TestMethod]
        public void AllTexts_ArePlainAscii()
        {
            var kinds = Enum.GetNames(typeof(SessionTerminationReason))
                .Concat(new[] { ConnectionHistory.KindRetransmitFlood, ConnectionHistory.KindStuckLoading, ConnectionHistory.KindServerStart, "Whatever" });
            foreach (var k in kinds)
            {
                var (title, explanation, _) = ConnectionHistory.Explain(k);
                Assert.IsTrue((title + explanation).All(c => c < 128 && c != '\r'), k);
            }
        }

        [TestMethod]
        public void RetransmitFloodLogoff_IsPacketLoss_NotAStaffAction()
        {
            var kind = ConnectionHistory.ClassifyEnd("ForcedLogOffRequested", "Tenku Trade - disconnected to prevent retransmit flood (Requested sequence: 462452)");
            Assert.AreEqual(ConnectionHistory.KindRetransmitFlood, kind);
            Assert.AreEqual(ConnectionHistory.Side.YourConnection, ConnectionHistory.Explain(kind).Side);

            Assert.AreEqual("ForcedLogOffRequested", ConnectionHistory.ClassifyEnd("ForcedLogOffRequested", "booted by an admin"));
            Assert.AreEqual("NetworkTimeout", ConnectionHistory.ClassifyEnd("NetworkTimeout", null));
            Assert.AreEqual("None", ConnectionHistory.ClassifyEnd("None", ""));
        }

        [TestMethod]
        public void Sides_MatchWhoseProblemItIs()
        {
            Assert.AreEqual(ConnectionHistory.Side.YourConnection, ConnectionHistory.Explain("NetworkTimeout").Side);
            Assert.AreEqual(ConnectionHistory.Side.YourConnection, ConnectionHistory.Explain("BadHandshake").Side);
            Assert.AreEqual(ConnectionHistory.Side.YourGame, ConnectionHistory.Explain("PacketHeaderDisconnect").Side);
            Assert.AreEqual(ConnectionHistory.Side.YourAccount, ConnectionHistory.Explain("AccountBooted").Side);
            Assert.AreEqual(ConnectionHistory.Side.Server, ConnectionHistory.Explain("CharacterSaveFailed").Side);
            Assert.AreEqual(ConnectionHistory.Side.Server, ConnectionHistory.Explain(ConnectionHistory.KindServerStart).Side);
        }

        [TestMethod]
        public void IpOnlyEvents_OnePerIpAndKindPerWindow()
        {
            // a failing client retried 107 times in 21 minutes on 2026-11-23: store it once per 10 minutes
            var seen = new ConcurrentDictionary<string, DateTime>();
            var t0 = new DateTime(2026, 11, 23, 17, 14, 0, DateTimeKind.Utc);
            var window = TimeSpan.FromMinutes(10);

            var stored = Enumerable.Range(0, 107).Count(i => ConnectionHistory.ShouldStoreIpOnly(seen, "67.48.98.74", "BadHandshake", t0.AddSeconds(i * 12), window));
            Assert.AreEqual(3, stored, "21 minutes of retries: at 0, 10 and 20 minutes");

            Assert.IsTrue(ConnectionHistory.ShouldStoreIpOnly(seen, "67.48.98.74", "NotAuthorizedAccountNotFound", t0.AddMinutes(1), window), "a different kind is its own event");
            Assert.IsTrue(ConnectionHistory.ShouldStoreIpOnly(seen, "1.2.3.4", "BadHandshake", t0.AddMinutes(1), window), "a different IP is its own event");
        }
    }
}
