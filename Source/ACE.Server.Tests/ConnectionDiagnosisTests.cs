using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Server.Managers;
using ACE.Server.Network;

using static ACE.Server.Managers.ConnectionDiagnosis;

namespace ACE.Server.Tests
{
    [TestClass]
    public class ConnectionDiagnosisTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 5, 15, 12, 0, DateTimeKind.Utc);

        private static Attempt Fail(double minutesAgo, int port, bool own = true) =>
            new Attempt { Utc = Now.AddMinutes(-minutesAgo), Kind = KindBadHandshake, Port = port, Connected = false, Own = own };

        private static Attempt Ended(double minutesAgo, string kind, int port, bool connected = true, bool? enteredWorld = true, int? othersDropped = null) =>
            new Attempt { Utc = Now.AddMinutes(-minutesAgo), Kind = kind, Port = port, Connected = connected, Own = true, EnteredWorld = enteredWorld, OthersDropped = othersDropped };

        /// <summary>Once a minute on one port, like a client retrying.</summary>
        private static IEnumerable<Attempt> Retrying(int count, double startMinutesAgo, int port, bool own = true) =>
            Enumerable.Range(0, count).Select(i => Fail(startMinutesAgo - i * 1.0, port, own));

        private static Result Run(IEnumerable<Attempt> attempts, IEnumerable<LiveSession> live = null, int? otherIps = 0, IEnumerable<DateTime> starts = null) =>
            Diagnose(new Input
            {
                NowUtc = Now,
                Attempts = attempts.ToList(),
                Live = (live ?? Enumerable.Empty<LiveSession>()).ToList(),
                ServerStarts = (starts ?? Enumerable.Empty<DateTime>()).ToList(),
                OtherIpsWithHandshakeFailures = otherIps,
            });

        private static string[] Codes(Result r) => r.Findings.Select(f => f.Code).ToArray();

        [TestMethod]
        public void BadHandshakes_WhoseReplyArrivedLate_AreNotFailures()
        {
            // seen locally 2026-12-05: the game retried, then its reply arrived before the session closed, so the row says
            // Connected = true. The reply got through, so this is no handshake problem.
            var attempts = Enumerable.Range(0, 10).Select(i => new Attempt { Utc = Now.AddMinutes(-20 + i), Kind = KindBadHandshake, Port = 13000 + i * 256, Connected = true, Own = true });

            var r = Run(attempts);

            Assert.IsFalse(Codes(r).Any(c => c == "StaleRouterPort" || c == "HandshakeBlocked" || c == "ServerHandshake"));
        }

        // ---------------------------------------------------------------- review fixes (2026-12-05)

        [TestMethod]
        public void QualifyingFailures_LeaveOutLateRepliesAndRestarts()
        {
            var start = Now.AddMinutes(-60);
            var attempts = Enumerable.Range(0, 6).Select(i => new Attempt { Utc = start.AddMinutes(i), Kind = KindBadHandshake, Port = 1, Connected = false, Own = true })
                .Concat(Enumerable.Range(0, 6).Select(i => new Attempt { Utc = Now.AddMinutes(-20 + i), Kind = KindBadHandshake, Port = 1, Connected = true, Own = true }))
                .ToList();

            Assert.IsNull(QualifyingHandshakeFailures(attempts, new[] { start }));
            Assert.AreEqual(6, QualifyingHandshakeFailures(attempts, null).Count);
        }

        [TestMethod]
        public void OtherAccountFailuresAlone_DoNotDiagnoseThisPlayer()
        {
            var r = Run(Retrying(10, 20, 10551, own: false));
            Assert.AreEqual(0, r.Findings.Count);
            Assert.AreEqual(0, r.ProblemCount);
        }

        [TestMethod]
        public void OwnFailureOutsideTheBurst_DoesNotQualify()
        {
            // one own failure two hours earlier, the burst is all the other account's
            var attempts = Retrying(9, 20, 10551, own: false).Append(Fail(140, 10551, own: true));
            Assert.IsNull(QualifyingHandshakeFailures(attempts, null));
            Assert.IsFalse(Codes(Run(attempts)).Any(c => c.Contains("Handshake") || c == "StaleRouterPort"));
        }

        [TestMethod]
        public void StoredForms_MatchBothIpv4Spellings()
        {
            CollectionAssert.AreEquivalent(new[] { "1.2.3.4", "::ffff:1.2.3.4", "2001:db8::1" },
                ConnectionHistory.StoredForms(new[] { "1.2.3.4", "2001:db8::1", null, "1.2.3.4" }));
        }

        [TestMethod]
        public void OtherAccountFailures_SupportOwnFailure()
        {
            var attempts = Retrying(9, 20, 10551, own: false).Append(Fail(10, 10551, own: true));
            CollectionAssert.AreEqual(new[] { "HandshakeBlocked" }, Codes(Run(attempts)));
        }

        [TestMethod]
        public void OtherPortConnectedOnlyAfterTheFailures_IsNoRouterFault()
        {
            // failures 40..31 min ago; a session on another port that ended 5 min ago may have started after them
            var attempts = Retrying(10, 40, 10551).Append(Ended(5, "PacketHeaderDisconnect", 10807, connected: true, enteredWorld: true));
            var live = new[] { new LiveSession { Own = true, Port = 10900, Connected = true, ConnectedSinceUtc = Now.AddMinutes(-10) } };

            var r = Run(attempts, live);

            Assert.IsFalse(Codes(r).Contains("StaleRouterPort"));
        }

        [TestMethod]
        public void OtherPortLiveWithUnknownStart_IsNoRouterFault()
        {
            var live = new[] { new LiveSession { Own = false, Port = 10807, Connected = true } };
            Assert.IsFalse(Codes(Run(Retrying(10, 20, 10551), live)).Contains("StaleRouterPort"));
        }

        [TestMethod]
        public void PortsAreComparedWithinOneAddress()
        {
            // login fails from address A; the player plays from address B (a VPN): not a stuck router at A
            var attempts = Retrying(10, 20, 10551).Select(a => { a.Ip = "1.1.1.1"; return a; }).ToList();
            var liveB = new[] { new LiveSession { Own = true, Port = 10807, Connected = true, InWorld = true, Ip = "2.2.2.2", ConnectedSinceUtc = Now.AddHours(-1) } };
            Assert.IsFalse(Codes(Run(attempts, liveB)).Contains("StaleRouterPort"));

            // B happens to use the failing port number: still not "recovered" at A
            var liveSamePort = new[] { new LiveSession { Own = true, Port = 10551, Connected = true, Ip = "2.2.2.2", ConnectedSinceUtc = Now.AddHours(-1) } };
            CollectionAssert.AreEqual(new[] { "HandshakeBlocked" }, Codes(Run(attempts, liveSamePort)));

            // same address, other port: the stuck-router case still works
            var liveA = new[] { new LiveSession { Own = false, Port = 10807, Connected = true, Ip = "1.1.1.1", ConnectedSinceUtc = Now.AddHours(-1) } };
            CollectionAssert.AreEqual(new[] { "StaleRouterPort" }, Codes(Run(attempts, liveA)));
        }

        [TestMethod]
        public void CrowdCountUnknown_ClaimsNeitherManyNorNone()
        {
            var r = Run(Retrying(10, 20, 10551), otherIps: null);
            CollectionAssert.AreEqual(new[] { "HandshakeBlocked" }, Codes(r));
            Assert.IsFalse(r.Findings[0].Evidence.Any(e => e.Contains("other address")));
        }

        [TestMethod]
        public void DropsWithUnmeasuredCrowd_AreNotCalledIsolated()
        {
            var attempts = new[] { 100.0, 60, 20 }.Select(m => Ended(m, "NetworkTimeout", 5000, othersDropped: null));
            Assert.IsFalse(Codes(Run(attempts)).Contains("UnstableConnection"));
        }

        [TestMethod]
        public void SharedDrops_AtHalf_DoNotSayMost()
        {
            var attempts = new[] { 100.0, 60 }.Select(m => Ended(m, "NetworkTimeout", 5000, othersDropped: 12))
                .Concat(new[] { 40.0, 20 }.Select(m => Ended(m, "NetworkTimeout", 5000, othersDropped: 0)));
            var f = Run(attempts).Findings.Single(x => x.Code == "SharedDrops");
            Assert.IsFalse(f.Explanation.StartsWith("Most"));
        }

        [TestMethod]
        public void WrongPasswordNearRestart_IsNotBlamedOnTheRestart()
        {
            var attempts = Enumerable.Range(0, 3).Select(i => Ended(20 - i, KindPasswordMismatch, 5000, connected: false, enteredWorld: false));
            var r = Run(attempts, starts: new[] { Now.AddMinutes(-19) });
            CollectionAssert.AreEqual(new[] { "WrongPassword" }, Codes(r));
        }

        [TestMethod]
        public void LateReplyHandshakes_CountAsProblems_ButNotAsBlockedReplies()
        {
            // the late reply doesn't cancel the termination: the session still closed, so it is a problem, but the reply
            // did arrive, so it is never evidence that replies are blocked
            var attempts = new[] { 50.0, 30, 10 }.Select(m => new Attempt { Utc = Now.AddMinutes(-m), Kind = KindBadHandshake, Port = 1, Connected = true, Own = true });
            var r = Run(attempts);
            Assert.AreEqual(3, r.ProblemCount);
            Assert.IsFalse(Codes(r).Any(c => c == "StaleRouterPort" || c == "HandshakeBlocked" || c == "ServerHandshake"));
        }

        // ---------------------------------------------------------------- the MPB case (2026-12-05)

        [TestMethod]
        public void Mpb_OnePortFailing_WhileOtherWindowPlays_IsStaleRouterPort()
        {
            // mpb2 retrying on 10551 while mpb1 plays on 10807 (live, same address, other account)
            var attempts = Retrying(30, 40, 10551, own: true);
            var live = new[] { new LiveSession { Own = false, Port = 10807, Connected = true, ConnectedSinceUtc = Now.AddHours(-1), InWorld = true } };

            var r = Run(attempts, live);

            CollectionAssert.AreEqual(new[] { "StaleRouterPort" }, Codes(r));
            var f = r.Findings[0];
            Assert.IsTrue(f.StillHappening);
            Assert.AreEqual(ConnectionHistory.Side.YourConnection, f.Side);
            Assert.IsTrue(f.Evidence.Any(e => e.Contains("port 10551")));
            // the working window belongs to another account: its port is never shown
            Assert.IsFalse(f.Evidence.Any(e => e.Contains("10807")));
            Assert.IsTrue(f.Evidence.Any(e => e.Contains("Another connection from the same address")));
            Assert.IsTrue(f.Steps.Any(s => s.Contains("modem and router")));
        }

        [TestMethod]
        public void Mpb_AfterTheWorkingWindowLoggedOut_StillStaleRouterPort()
        {
            // failures on 10551 from 46 min ago; the 10807 session ended (connected) 28 min ago; mpb1 now fails on 10551 too
            var attempts = Retrying(20, 46, 10551, own: false)
                .Append(Ended(28, "PacketHeaderDisconnect", 10807, connected: true, enteredWorld: false))
                .Concat(Retrying(5, 5, 10551, own: true));

            var r = Run(attempts);

            CollectionAssert.AreEqual(new[] { "StaleRouterPort" }, Codes(r));
        }

        // ---------------------------------------------------------------- handshake variants

        [TestMethod]
        public void NothingGetsThrough_IsHandshakeBlocked()
        {
            var attempts = Retrying(8, 20, 10551).Concat(Retrying(8, 10, 23001));
            var r = Run(attempts);
            CollectionAssert.AreEqual(new[] { "HandshakeBlocked" }, Codes(r));
            Assert.IsTrue(r.Findings[0].Evidence.Any(e => e.Contains("No other address")));
        }

        [TestMethod]
        public void ManyOtherAddressesFailing_IsTheServer_NeverThePlayer()
        {
            var live = new[] { new LiveSession { Own = false, Port = 10807, Connected = true, ConnectedSinceUtc = Now.AddHours(-1) } };
            var r = Run(Retrying(15, 15, 10551), live, otherIps: ServerCrowdThreshold);
            CollectionAssert.AreEqual(new[] { "ServerHandshake" }, Codes(r));
            Assert.AreEqual(ConnectionHistory.Side.Server, r.Findings[0].Side);
        }

        [TestMethod]
        public void NearMiss_TooFewFailures_IsUnclear()
        {
            var r = Run(Retrying(MinHandshakeFailures - 1, 10, 10551));
            CollectionAssert.AreEqual(new[] { "Unclear" }, Codes(r));
            Assert.AreEqual(0, Run(Retrying(MinUnclear - 1, 10, 10551)).Findings.Count, "one-off problems stay quiet");
        }

        [TestMethod]
        public void NearMiss_FailuresSpreadOut_NoHandshakeFinding()
        {
            // 5 failures, 40 minutes apart: never 5 inside 30 minutes
            var attempts = Enumerable.Range(0, 5).Select(i => Fail(10 + i * 40, 10551));
            var r = Run(attempts);
            CollectionAssert.AreEqual(new[] { "Unclear" }, Codes(r));
        }

        [TestMethod]
        public void NearMiss_SamePortLaterConnected_FixedItself()
        {
            var attempts = Retrying(10, 30, 10551).Append(Ended(5, "NetworkTimeout", 10551, connected: true));
            var r = Run(attempts);
            Assert.IsFalse(Codes(r).Any(c => c.Contains("Handshake") || c == "StaleRouterPort"));
        }

        [TestMethod]
        public void NearMiss_FailuresSplitAcrossPorts_WithSuccesses_NotOnePort()
        {
            var attempts = Retrying(5, 30, 10551).Concat(Retrying(5, 20, 10807))
                .Append(Ended(10, "NetworkTimeout", 23000, connected: true));
            var r = Run(attempts);
            Assert.IsFalse(Codes(r).Contains("StaleRouterPort"));
            Assert.IsFalse(Codes(r).Contains("HandshakeBlocked"));
        }

        [TestMethod]
        public void OlderRowsWithoutPort_NeverClaimOnePort()
        {
            var attempts = Enumerable.Range(0, 10).Select(i => new Attempt { Utc = Now.AddMinutes(-20 + i), Kind = KindBadHandshake, Own = true });
            var live = new[] { new LiveSession { Own = false, Port = 10807, Connected = true, ConnectedSinceUtc = Now.AddHours(-1) } };
            var r = Run(attempts, live);
            Assert.IsFalse(Codes(r).Contains("StaleRouterPort"));
        }

        // ---------------------------------------------------------------- drops, restarts, game, account

        [TestMethod]
        public void DropsAlone_IsUnstableConnection()
        {
            var attempts = new[] { 100.0, 60, 20 }.Select(m => Ended(m, "NetworkTimeout", 5000, othersDropped: 0));
            CollectionAssert.AreEqual(new[] { "UnstableConnection" }, Codes(Run(attempts)));
        }

        [TestMethod]
        public void DropsShared_IsTheServer_NotUnstable()
        {
            var attempts = new[] { 100.0, 60, 20 }.Select(m => Ended(m, "NetworkTimeout", 5000, othersDropped: 12));
            var r = Run(attempts);
            CollectionAssert.AreEqual(new[] { "SharedDrops" }, Codes(r));
            Assert.AreEqual(ConnectionHistory.Side.Server, r.Findings[0].Side);
        }

        [TestMethod]
        public void NearMiss_TwoDrops_NoDropFinding()
        {
            var attempts = new[] { 60.0, 20 }.Select(m => Ended(m, "NetworkTimeout", 5000, othersDropped: 0));
            Assert.AreEqual(0, Run(attempts).Findings.Count);
        }

        [TestMethod]
        public void DropsAroundARestart_AreTheRestart()
        {
            var start = Now.AddMinutes(-30);
            var attempts = new[] { 33.0, 31, 29 }.Select(m => Ended(m, "NetworkTimeout", 5000, othersDropped: 0));
            var r = Run(attempts, starts: new[] { start });
            CollectionAssert.AreEqual(new[] { "ServerRestart" }, Codes(r));
        }

        [TestMethod]
        public void HandshakeFailuresRightAfterARestart_AreTheRestart()
        {
            var start = Now.AddMinutes(-20);
            var r = Run(Retrying(8, 20, 10551), starts: new[] { start });
            CollectionAssert.AreEqual(new[] { "ServerRestart" }, Codes(r));
        }

        [TestMethod]
        public void QuickClosesAtCharacterSelect_IsGameClosing()
        {
            var attempts = new[] { 20.0, 15, 10 }.Select(m => Ended(m, KindPacketHeaderDisconnect, 10551, connected: true, enteredWorld: false));
            CollectionAssert.AreEqual(new[] { "GameClosing" }, Codes(Run(attempts)));
        }

        [TestMethod]
        public void NormalQuitsFromTheWorld_AreNotProblems()
        {
            var attempts = new[] { 100.0, 50, 10 }.Select(m => Ended(m, KindPacketHeaderDisconnect, 10551, connected: true, enteredWorld: true));
            var r = Run(attempts);
            Assert.AreEqual(0, r.Findings.Count);
            Assert.AreEqual(0, r.ProblemCount);
        }

        [TestMethod]
        public void WrongPasswords_ThreeOrMore()
        {
            var attempts = Enumerable.Range(0, 3).Select(i => Ended(20 - i, KindPasswordMismatch, 5000, connected: false, enteredWorld: false));
            CollectionAssert.AreEqual(new[] { "WrongPassword" }, Codes(Run(attempts)));
            Assert.AreEqual(0, Run(attempts.Take(2)).Findings.Count);
        }

        [TestMethod]
        public void Reconnects_ReplacingTheOwnOldConnection_AreNotProblems()
        {
            var attempts = new[] { 30.0, 20, 10, 5 }.Select(m => Ended(m, "AccountLoggedIn", 5000, connected: true, enteredWorld: true))
                .Append(Ended(4, "AccountInUse", 5000, connected: false, enteredWorld: false));
            var r = Run(attempts);
            Assert.AreEqual(0, r.Findings.Count);
            Assert.AreEqual(0, r.ProblemCount);
        }

        [TestMethod]
        public void OldRowsOutsideTheWindow_AreIgnored()
        {
            var attempts = Retrying(30, Window.TotalMinutes + 30, 10551);
            var r = Run(attempts);
            Assert.AreEqual(0, r.Findings.Count);
        }

        // ---------------------------------------------------------------- status and text

        [TestMethod]
        public void Status_SaysNothingIsStuck_WhenNotConnected()
        {
            var r = Run(Enumerable.Empty<Attempt>());
            Assert.AreEqual(0, r.Findings.Count);
            Assert.IsTrue(r.Status[0].Contains("nothing is stuck"));
        }

        [TestMethod]
        public void Status_NamesOnlyTheOwnCharacter()
        {
            var live = new[]
            {
                new LiveSession { Own = true, Port = 1, Connected = true, InWorld = true, Character = "Most Precious Blood" },
                new LiveSession { Own = false, Port = 2, Connected = true, InWorld = true, Character = "Should Not Show" },
            };
            var r = Run(Enumerable.Empty<Attempt>(), live);
            Assert.IsTrue(r.Status[0].Contains("Most Precious Blood"));
            Assert.IsTrue(r.Status[1].StartsWith("1 other connection"));
            Assert.IsFalse(string.Join(" ", r.Status).Contains("Should Not Show"));
        }

        [TestMethod]
        public void EveryFindingAndStatus_IsPlainAscii_WithEvidenceAndSteps()
        {
            var scenarios = new List<Result>
            {
                Run(Retrying(30, 40, 10551), new[] { new LiveSession { Own = false, Port = 10807, Connected = true, ConnectedSinceUtc = Now.AddHours(-1) } }),
                Run(Retrying(8, 20, 10551)),
                Run(Retrying(15, 15, 10551), otherIps: 9),
                Run(Retrying(3, 10, 10551)),
                Run(new[] { 100.0, 60, 20 }.Select(m => Ended(m, "NetworkTimeout", 5000, othersDropped: 0))),
                Run(new[] { 100.0, 60, 20 }.Select(m => Ended(m, "NetworkTimeout", 5000, othersDropped: 12))),
                Run(new[] { 33.0, 31, 29 }.Select(m => Ended(m, "NetworkTimeout", 5000)), starts: new[] { Now.AddMinutes(-30) }),
                Run(new[] { 20.0, 15, 10 }.Select(m => Ended(m, KindPacketHeaderDisconnect, 1, true, false))),
                Run(Enumerable.Range(0, 3).Select(i => Ended(10 + i, KindPasswordMismatch, 1, false, false))),
                Run(Enumerable.Empty<Attempt>(), new[] { new LiveSession { Own = true, Connected = true }, new LiveSession { Own = true } }),
            };
            var seen = new HashSet<string>();
            foreach (var r in scenarios)
            {
                foreach (var s in r.Status)
                    AssertAscii(s);
                foreach (var f in r.Findings)
                {
                    seen.Add(f.Code);
                    Assert.IsTrue(f.Evidence.Count > 0, f.Code + " has no evidence");
                    Assert.IsTrue(f.Steps.Count > 0, f.Code + " has no steps");
                    foreach (var s in new[] { f.Title, f.Explanation }.Concat(f.Steps).Concat(f.Evidence))
                        AssertAscii(s);
                }
            }
            foreach (var code in new[] { "StaleRouterPort", "HandshakeBlocked", "ServerHandshake", "Unclear", "UnstableConnection", "SharedDrops", "ServerRestart", "GameClosing", "WrongPassword" })
                Assert.IsTrue(seen.Contains(code), code + " was never produced");
        }

        private static void AssertAscii(string s)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(s));
            Assert.IsTrue(s.All(c => c < 128 && c != '\r' && c != '\n'), s);
        }

        // ---------------------------------------------------------------- helpers

        [TestMethod]
        public void BestBurst_CountsTheDensestWindow()
        {
            var t = new List<DateTime> { Now, Now.AddMinutes(1), Now.AddMinutes(2), Now.AddMinutes(40), Now.AddMinutes(41) };
            Assert.AreEqual(3, BestBurst(t, TimeSpan.FromMinutes(30)));
            Assert.AreEqual(0, BestBurst(new List<DateTime>(), TimeSpan.FromMinutes(30)));
        }

        // ---------------------------------------------------------------- PR review fixes (2026-12-05, CodeRabbit on #666)

        [TestMethod]
        public void RestartJustBeforeTheWindow_StillExplainsFailuresAfterIt()
        {
            // window starts 180 min ago; restart 185 min ago; five failures 178-174 min ago
            var start = Now.AddMinutes(-185);
            var attempts = Enumerable.Range(0, 5).Select(i => Fail(178 - i, 10551)).ToList();

            Assert.IsNull(QualifyingHandshakeFailures(attempts, new[] { start }));
            var r = Run(attempts, starts: new[] { start });
            Assert.IsFalse(Codes(r).Contains("HandshakeBlocked"));
            Assert.IsFalse(Codes(r).Contains("StaleRouterPort"));
            Assert.IsTrue(Codes(r).Contains("ServerRestart"));
        }

        [TestMethod]
        public void QualifyingFailures_AreOnlyTheRecentBurst()
        {
            var attempts = new[] { Fail(170, 10551) }.Concat(Enumerable.Range(0, 5).Select(i => Fail(20 - i, 10551))).ToList();

            var burst = QualifyingHandshakeFailures(attempts, null);

            Assert.AreEqual(5, burst.Count);
            Assert.AreEqual(Now.AddMinutes(-20), burst.First().Utc);
        }

        [TestMethod]
        public void UnstableConnection_RecencyComesFromItsOwnDrops()
        {
            var attempts = new[] { 150.0, 140, 130 }.Select(m => Ended(m, "NetworkTimeout", 5000, othersDropped: 0))
                .Append(Ended(5, "NetworkTimeout", 5000, othersDropped: 12));

            var f = Run(attempts).Findings.Single(x => x.Code == "UnstableConnection");

            Assert.AreEqual(Now.AddMinutes(-130), f.LastSeenUtc);
            Assert.IsFalse(f.StillHappening);
        }

        [TestMethod]
        public void SharedDrops_RecencyComesFromTheSharedDrops()
        {
            var attempts = new[] { 150.0, 140 }.Select(m => Ended(m, "NetworkTimeout", 5000, othersDropped: 12))
                .Append(Ended(5, "NetworkTimeout", 5000, othersDropped: 0));

            var f = Run(attempts).Findings.Single(x => x.Code == "SharedDrops");

            Assert.AreEqual(Now.AddMinutes(-140), f.LastSeenUtc);
            Assert.IsFalse(f.StillHappening);
        }

        [TestMethod]
        public void GameClosing_IgnoresSessionsThatPlayed_AndOlderRows()
        {
            // play, log out to character select, close the game: three times. Normal, not a game problem.
            var played = new[] { 25.0, 15, 5 }.Select(m => Ended(m, KindPacketHeaderDisconnect, 10551, connected: true, enteredWorld: true));
            Assert.IsFalse(Codes(Run(played)).Contains("GameClosing"));
            Assert.AreEqual(0, Run(played).ProblemCount);

            // older rows don't know: no finding rests on them
            var unknown = new[] { 25.0, 15, 5 }.Select(m => Ended(m, KindPacketHeaderDisconnect, 10551, connected: true, enteredWorld: null));
            Assert.IsFalse(Codes(Run(unknown)).Contains("GameClosing"));

            var neverEntered = new[] { 25.0, 15, 5 }.Select(m => Ended(m, KindPacketHeaderDisconnect, 10551, connected: true, enteredWorld: false));
            Assert.IsTrue(Codes(Run(neverEntered)).Contains("GameClosing"));
        }

        [TestMethod]
        public void SaveFailuresNearARestart_AreNotBlamedOnIt()
        {
            var start = Now.AddMinutes(-60);
            foreach (var kind in OwnServerErrorKinds)
            {
                var a = Ended(58, kind, 5000);
                Assert.IsFalse(RestartCompatible(a), kind);
                Assert.IsFalse(Codes(Run(new[] { a }, starts: new[] { start })).Contains("ServerRestart"), kind);
            }
        }

        [TestMethod]
        public void Stun_RejectsAnAttributeLongerThanThePacket()
        {
            var req = BindingRequest(new byte[12]);
            var bad = req.Concat(new byte[] { 0x00, 0x06, 0x00, 0x08 }).ToArray();
            bad[3] = 4;   // message length: the 4-byte attribute header only
            Assert.IsNull(StunResponder.BuildReply(bad, new IPEndPoint(IPAddress.Loopback, 1)));

            // a complete attribute (USERNAME, 3 bytes padded to 4) is fine
            var good = req.Concat(new byte[] { 0x00, 0x06, 0x00, 0x03, 0x61, 0x62, 0x63, 0x00 }).ToArray();
            good[3] = 8;
            Assert.IsNotNull(StunResponder.BuildReply(good, new IPEndPoint(IPAddress.Loopback, 1)));
        }

        [TestMethod]
        public void OnlyListedKinds_AreBlamedOnARestart()
        {
            var start = Now.AddMinutes(-60);
            // the game closing itself before entering the world, and kinds we don't know, are never the restart's
            var close = Ended(58, KindPacketHeaderDisconnect, 5000, connected: true, enteredWorld: false);
            var unknown = Ended(58, "SomethingNew", 5000);
            Assert.IsFalse(RestartCompatible(close));
            Assert.IsFalse(RestartCompatible(unknown));
            Assert.IsFalse(Codes(Run(new[] { close, unknown }, starts: new[] { start })).Contains("ServerRestart"));

            Assert.IsTrue(RestartCompatible(Ended(58, "NetworkTimeout", 5000)));
            Assert.IsTrue(RestartCompatible(Fail(58, 5000)));
        }

        [TestMethod]
        public void UnstableConnection_MostRecentlyNamesTheIsolatedDrop()
        {
            var attempts = new[] { 150.0, 140, 130 }.Select(m => Ended(m, "NetworkTimeout", 5000, othersDropped: 0))
                .Append(Ended(5, "NetworkTimeout", 5000, othersDropped: 12));

            var f = Run(attempts).Findings.Single(x => x.Code == "UnstableConnection");

            Assert.IsFalse(f.Evidence[0].Contains("most recently"));
            StringAssert.Contains(f.Evidence[1], "most recently 2 hours ago");
        }

        // ---------------------------------------------------------------- STUN responder

        private static byte[] BindingRequest(byte[] txId)
        {
            var req = new byte[20];
            req[0] = 0x00; req[1] = 0x01;
            req[4] = 0x21; req[5] = 0x12; req[6] = 0xA4; req[7] = 0x42;
            Buffer.BlockCopy(txId, 0, req, 8, 12);
            return req;
        }

        [TestMethod]
        public void Stun_ReplyCarriesTheXoredAddress()
        {
            var tx = Enumerable.Range(1, 12).Select(i => (byte)i).ToArray();
            var reply = StunResponder.BuildReply(BindingRequest(tx), new IPEndPoint(IPAddress.Parse("97.120.140.236"), 10551));
            Assert.IsNotNull(reply);
            Assert.AreEqual(0x01, reply[0]); Assert.AreEqual(0x01, reply[1]);
            CollectionAssert.AreEqual(tx, reply.Skip(8).Take(12).ToArray());
            Assert.AreEqual(0x00, reply[20]); Assert.AreEqual(0x20, reply[21]);
            var port = ((reply[26] << 8) | reply[27]) ^ 0x2112;
            Assert.AreEqual(10551, port);
            var cookie = new byte[] { 0x21, 0x12, 0xA4, 0x42 };
            var addr = Enumerable.Range(0, 4).Select(i => (byte)(reply[28 + i] ^ cookie[i])).ToArray();
            Assert.AreEqual("97.120.140.236", new IPAddress(addr).ToString());
        }

        [TestMethod]
        public void OwnWorkingConnection_ShowsItsPort()
        {
            var live = new[] { new LiveSession { Own = true, Port = 10807, Connected = true, ConnectedSinceUtc = Now.AddHours(-1), InWorld = true } };
            var f = Run(Retrying(30, 40, 10551), live).Findings.Single();
            Assert.IsTrue(f.Evidence.Any(e => e.Contains("A connection on port 10807 worked")));
        }

        [TestMethod]
        public void TimeoutBeforeTheHandshakeFinished_CountsAsAHandshakeFailure()
        {
            // no answer and no retry: the session ends as NetworkTimeout, still Connected = false
            var attempts = Enumerable.Range(0, 6).Select(i => new Attempt { Utc = Now.AddMinutes(-40 + i), Kind = KindNetworkTimeout, Port = 10551, Connected = false, Own = true });
            var live = new[] { new LiveSession { Own = true, Port = 10807, Connected = true, ConnectedSinceUtc = Now.AddHours(-1), InWorld = true } };
            CollectionAssert.AreEqual(new[] { "StaleRouterPort" }, Codes(Run(attempts, live)));
            Assert.IsTrue(IsUnfinishedHandshake(KindBadHandshake, false));
            Assert.IsTrue(IsUnfinishedHandshake(KindNetworkTimeout, false));
            Assert.IsFalse(IsUnfinishedHandshake(KindNetworkTimeout, true));
            Assert.IsFalse(IsUnfinishedHandshake(KindNetworkTimeout, null));
            Assert.IsFalse(IsUnfinishedHandshake(KindPasswordMismatch, false));
        }

        [TestMethod]
        public void TimeoutBeforeTheHandshakeFinished_IsNotAConnectionDrop()
        {
            var unfinished = Enumerable.Range(0, 3).Select(i => Ended(30 - i, KindNetworkTimeout, 5000, connected: false, enteredWorld: false, othersDropped: 0));
            CollectionAssert.DoesNotContain(Codes(Run(unfinished)), "UnstableConnection");
            var established = Enumerable.Range(0, 3).Select(i => Ended(30 - i, KindNetworkTimeout, 5000, connected: true, othersDropped: 0));
            CollectionAssert.Contains(Codes(Run(established)), "UnstableConnection");
        }

        [TestMethod]
        public void StaleRouterPort_NeedsAnOwnFailureOnThatPort()
        {
            // one failure of the player's on 41000, five from another account on 42000; 43000 worked
            var attempts = new[] { Fail(30, 41000, own: true) }.Concat(Retrying(5, 29, 42000, own: false));
            var live = new[] { new LiveSession { Own = true, Port = 43000, Connected = true, ConnectedSinceUtc = Now.AddHours(-1), InWorld = true } };
            CollectionAssert.DoesNotContain(Codes(Run(attempts, live)), "StaleRouterPort");
        }

        [TestMethod]
        public void StaleRouterPort_OverlapUsesThatPortsOwnFailureTimes()
        {
            // port 5000 failed in minutes 40-36 ago, port 5001 once 15 ago; a connection that started 20 minutes ago
            // did not overlap the port 5000 failures
            var attempts = Enumerable.Range(0, 5).Select(i => Fail(40 - i, 5000)).Concat(new[] { Fail(15, 5001) });
            var live = new[] { new LiveSession { Own = true, Port = 5002, Connected = true, ConnectedSinceUtc = Now.AddMinutes(-20), InWorld = true } };
            CollectionAssert.DoesNotContain(Codes(Run(attempts, live)), "StaleRouterPort");
        }

        [TestMethod]
        public void HandshakeFindings_DoNotSayWhichPacketWasLost()
        {
            var f = Run(Retrying(6, 20, 10551)).Findings.Single();
            Assert.AreEqual("HandshakeBlocked", f.Code);
            Assert.AreEqual("Your logins aren't finishing connecting", f.Title);
            StringAssert.DoesNotMatch(f.Explanation, new System.Text.RegularExpressions.Regex("never answers back|answer never reaches|isn't reaching"));
            var stale = Run(Retrying(30, 40, 10551), new[] { new LiveSession { Own = true, Port = 10807, Connected = true, ConnectedSinceUtc = Now.AddHours(-1) } }).Findings.Single();
            StringAssert.DoesNotMatch(stale.Explanation, new System.Text.RegularExpressions.Regex("never reaches the game|answers"));
        }

        [TestMethod]
        public void Stun_UnknownRequiredAttribute_IsIgnored_OptionalOneIsFine()
        {
            byte[] WithAttribute(ushort attr)
            {
                var r = new byte[24];
                Array.Copy(BindingRequest(new byte[12]), r, 20);
                r[3] = 4;
                r[20] = (byte)(attr >> 8); r[21] = (byte)(attr & 0xFF);   // zero-length attribute
                return r;
            }
            var ep = new IPEndPoint(IPAddress.Loopback, 1);
            Assert.IsNull(StunResponder.BuildReply(WithAttribute(0x7FFE), ep));
            Assert.IsNotNull(StunResponder.BuildReply(WithAttribute(0x8022), ep));
            Assert.IsNotNull(StunResponder.BuildReply(BindingRequest(new byte[12]), ep));
        }

        [TestMethod]
        public void StaleRouterPort_RecoveryOnThePortIsJudgedAgainstThatPortsLastFailure()
        {
            // port A failed in minutes 40-36 ago, then connected and closed 30 minutes ago; one failure on port B 20 minutes ago
            var attempts = Enumerable.Range(0, 5).Select(i => Fail(40 - i, 5000)).Concat(new[] { Fail(20, 5001), Ended(30, KindPacketHeaderDisconnect, 5000) });
            var live = new[] { new LiveSession { Own = true, Port = 5002, Connected = true, ConnectedSinceUtc = Now.AddMinutes(-60), InWorld = true } };
            CollectionAssert.DoesNotContain(Codes(Run(attempts, live)), "StaleRouterPort");
        }

        [TestMethod]
        public void Stun_IgnoresAnythingElse()
        {
            var tx = new byte[12];
            var ok = BindingRequest(tx);
            var badType = (byte[])ok.Clone(); badType[1] = 0x02;
            var badCookie = (byte[])ok.Clone(); badCookie[4] = 0x00;
            var badLength = (byte[])ok.Clone(); badLength[3] = 0x04;
            var ep = new IPEndPoint(IPAddress.Loopback, 1);
            Assert.IsNull(StunResponder.BuildReply(badType, ep));
            Assert.IsNull(StunResponder.BuildReply(badCookie, ep));
            Assert.IsNull(StunResponder.BuildReply(badLength, ep));
            Assert.IsNull(StunResponder.BuildReply(new byte[5], ep));
            Assert.IsNull(StunResponder.BuildReply(null, ep));
        }
    }
}
