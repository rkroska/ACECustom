using System;
using System.Collections.Generic;
using System.Linq;

namespace ACE.Server.Managers
{
    /// <summary>
    /// The "What's going on" card on the portal's Connection History page: looks across a player's recent connection rows
    /// (and, without names, the other accounts on the same home address) for a known pattern, and says what it most likely
    /// is and what to try.
    ///
    /// Guardrails (owner, 2026-12-05):
    /// - A cause is named only when its evidence clearly matches (the thresholds below). Anything else gets "no clear cause
    ///   yet" and the plain list, never a guess.
    /// - Every finding lists the evidence it rests on, so a player or staff member can check it.
    /// - Steps are only simple, undoable things on the player's own side (close the game, restart the router, VPN off,
    ///   plugins off, repair game files). Never router/Windows settings, never deleting files. Passwords are never asked
    ///   for or handled here; only the wrong-password finding mentions them (check the saved one, or change your own).
    /// - Never blame the player when the server-side evidence says many players were hit at once.
    /// - Pure and read-only: no database, no sessions, no admin actions. All text is plain ASCII.
    /// </summary>
    public static class ConnectionDiagnosis
    {
        /// <summary>How far back the card looks.</summary>
        public static readonly TimeSpan Window = TimeSpan.FromHours(3);

        /// <summary>The window as the texts say it, e.g. "3 hours".</summary>
        private static string WindowText => Window.TotalHours == 1 ? "hour" : $"{Window.TotalHours:0.##} hours";

        /// <summary>A finding whose last evidence is newer than this is "still happening".</summary>
        public static readonly TimeSpan StillHappeningWindow = TimeSpan.FromMinutes(30);

        /// <summary>Failed handshakes must cluster: at least MinHandshakeFailures inside any BurstWindow.</summary>
        public static readonly TimeSpan BurstWindow = TimeSpan.FromMinutes(30);
        public const int MinHandshakeFailures = 5;

        /// <summary>Share of the failed handshakes that must come from one port to call it "one port".</summary>
        public const double OnePortShare = 0.8;

        /// <summary>From this many OTHER addresses failing the handshake in the same period, it is the server or the route.</summary>
        public const int ServerCrowdThreshold = ConnectionHistory.CrowdSharedThreshold;

        public const int MinDrops = 3;
        public const int MinGameCloses = 3;
        public const int MinWrongPasswords = 3;

        /// <summary>Below this many problems with no pattern, the card stays quiet: one-off drops are normal.</summary>
        public const int MinUnclear = 3;

        /// <summary>Drops this close to a server start are the restart.</summary>
        public static readonly TimeSpan RestartNear = TimeSpan.FromMinutes(10);

        public const string KindBadHandshake = "BadHandshake";
        public const string KindPacketHeaderDisconnect = "PacketHeaderDisconnect";
        public const string KindPasswordMismatch = "NotAuthorizedPasswordMismatch";
        public const string KindNetworkTimeout = "NetworkTimeout";
        public static readonly string[] AccountInUseKinds = { "AccountInUse", "AccountLoggedIn", "AccountBooted" };

        // ---------------------------------------------------------------- input / output

        public sealed class Attempt
        {
            public DateTime Utc { get; set; }
            public string Kind { get; set; }
            public int? Port { get; set; }
            /// <summary>Got past the handshake (session ends only; null on older rows).</summary>
            public bool? Connected { get; set; }
            /// <summary>The player's own account (false: another account on the same address, no names).</summary>
            public bool Own { get; set; }
            /// <summary>A character entered the world at some point in this session, even if it was back at character select
            /// when it ended (null on older rows: no game-closing finding rests on those).</summary>
            public bool? EnteredWorld { get; set; }
            /// <summary>Own connection drops: other accounts that dropped within 30 seconds (null: not measured).</summary>
            public int? OthersDropped { get; set; }
            /// <summary>The public address the game connected from (ports are only compared within one address).</summary>
            public string Ip { get; set; }
        }

        public sealed class LiveSession
        {
            public bool Own { get; set; }
            public int Port { get; set; }
            public bool Connected { get; set; }
            public bool InWorld { get; set; }
            /// <summary>Own sessions only.</summary>
            public string Character { get; set; }
            public string Ip { get; set; }
            /// <summary>When the handshake completed (null: not completed or unknown, so it can't prove it overlapped anything).</summary>
            public DateTime? ConnectedSinceUtc { get; set; }
        }

        public sealed class Input
        {
            public DateTime NowUtc { get; set; }
            public List<Attempt> Attempts { get; set; } = new List<Attempt>();
            public List<LiveSession> Live { get; set; } = new List<LiveSession>();
            public List<DateTime> ServerStarts { get; set; } = new List<DateTime>();
            /// <summary>
            /// Other addresses with a failed handshake during this player's failures (see QualifyingHandshakeFailures for
            /// the interval). Null when the count couldn't be taken: then neither "many" nor "none" is claimed.
            /// </summary>
            public int? OtherIpsWithHandshakeFailures { get; set; } = 0;
        }

        public sealed class Finding
        {
            public string Code { get; set; }
            public string Title { get; set; }
            public string Explanation { get; set; }
            public ConnectionHistory.Side Side { get; set; }
            public List<string> Steps { get; set; } = new List<string>();
            public List<string> Evidence { get; set; } = new List<string>();
            public DateTime? LastSeenUtc { get; set; }
            public bool StillHappening { get; set; }
        }

        public sealed class Result
        {
            public List<Finding> Findings { get; set; } = new List<Finding>();
            public List<string> Status { get; set; } = new List<string>();
            /// <summary>Own problems in the window (0 = nothing to explain).</summary>
            public int ProblemCount { get; set; }
        }

        // ---------------------------------------------------------------- rules

        public static Result Diagnose(Input input)
        {
            var now = input.NowUtc;
            var since = now - Window;
            var attempts = (input.Attempts ?? new List<Attempt>()).Where(a => a.Utc >= since && a.Utc <= now.AddMinutes(1)).OrderBy(a => a.Utc).ToList();
            var live = input.Live ?? new List<LiveSession>();
            // a restart just before the window still explains failures at its start
            var starts = (input.ServerStarts ?? new List<DateTime>()).Where(s => s >= since - RestartNear).ToList();
            var result = new Result();

            result.Status.AddRange(StatusLines(live));

            var own = attempts.Where(a => a.Own).ToList();
            result.ProblemCount = own.Count(IsProblem);

            var findings = new List<Finding>();

            // restarts first: drops around a restart are the server's, whatever else is going on
            foreach (var start in starts)
            {
                var near = own.Count(a => RestartCompatible(a) && a.Utc >= start - RestartNear && a.Utc <= start + RestartNear);
                if (near == 0)
                    continue;
                findings.Add(new Finding
                {
                    Code = "ServerRestart",
                    Title = "The server restarted",
                    Explanation = "The server restarted while you were playing or logging in. Disconnects and failed logins around that time were the restart, not your connection.",
                    Side = ConnectionHistory.Side.Server,
                    Steps = { "Nothing to do on your side. Log back in once the server is up." },
                    Evidence = { $"The server started {Ago(now, start)}.", $"{Plural(near, "problem")} on your account happened within 10 minutes of it." },
                    LastSeenUtc = start,
                    StillHappening = false,
                });
            }

            var handshake = HandshakeFinding(attempts, live, input.OtherIpsWithHandshakeFailures, now, starts);
            if (handshake != null)
                findings.Add(handshake);

            var drops = DropsFinding(own, starts, now);
            if (drops != null)
                findings.Add(drops);

            var closes = GameClosingFinding(own, now);
            if (closes != null)
                findings.Add(closes);

            var wrong = own.Where(a => a.Kind == KindPasswordMismatch).ToList();
            if (wrong.Count >= MinWrongPasswords)
            {
                findings.Add(new Finding
                {
                    Code = "WrongPassword",
                    Title = "Wrong password several times",
                    Explanation = "Logins to this account were refused because the password didn't match.",
                    Side = ConnectionHistory.Side.YourAccount,
                    Steps =
                    {
                        "Check the password saved in your launcher.",
                        "If you didn't try to log in at these times, change your password.",
                    },
                    // (at most one refusal is recorded per address per minute, so this is a minimum)
                    Evidence = { $"At least {Plural(wrong.Count, "wrong password")} in the last {WindowText} (one is recorded per minute), most recently {Ago(now, wrong.Last().Utc)}." },
                    LastSeenUtc = wrong.Last().Utc,
                    StillHappening = now - wrong.Last().Utc <= StillHappeningWindow,
                });
            }

            // server-side findings first, so the card never opens by blaming the player for a shared problem
            result.Findings = findings
                .OrderBy(f => f.Side == ConnectionHistory.Side.Server ? 0 : 1)
                .ThenByDescending(f => f.StillHappening)
                .ThenByDescending(f => f.LastSeenUtc ?? DateTime.MinValue)
                .ToList();

            if (result.Findings.Count == 0 && result.ProblemCount >= MinUnclear)
            {
                var last = own.Where(IsProblem).Last();
                result.Findings.Add(new Finding
                {
                    Code = "Unclear",
                    Title = "No clear cause yet",
                    Explanation = $"We saw connection problems in the last {WindowText}, but not enough of a pattern to say what is causing them. Each one is listed below with what it means.",
                    Side = ConnectionHistory.Side.Unknown,
                    Steps = { "If it keeps happening, tell staff the times shown below." },
                    Evidence = { $"{Plural(result.ProblemCount, "problem")} in the last {WindowText}, most recently {Ago(now, last.Utc)}." },
                    LastSeenUtc = last.Utc,
                    StillHappening = now - last.Utc <= StillHappeningWindow,
                });
            }

            return result;
        }

        /// <summary>
        /// A session that ended before its handshake finished: BadHandshake (the game retried its login while the server
        /// waited for the answer) or NetworkTimeout (no answer and no retry before the timeout), with Connected == false.
        /// The same definition is used for the burst, the other-addresses count and the failed ports sent to the download.
        /// Rows without the flag are not counted: "nothing got through" must never rest on missing data.
        /// </summary>
        public static bool IsUnfinishedHandshake(string kind, bool? connected) =>
            connected == false && (kind == KindBadHandshake || kind == KindNetworkTimeout);

        /// <summary>
        /// Handshake failures that count (see IsUnfinishedHandshake; ACE also ends a session as BadHandshake when the reply
        /// comes just after a retry, which is Connected == true, so that reply did get out and back), away from server restarts.
        /// </summary>
        public static List<Attempt> CountedHandshakeFailures(IEnumerable<Attempt> attempts, IEnumerable<DateTime> starts)
        {
            var startList = (starts ?? Enumerable.Empty<DateTime>()).ToList();
            return (attempts ?? Enumerable.Empty<Attempt>())
                .Where(a => IsUnfinishedHandshake(a.Kind, a.Connected)
                    && !startList.Any(s => a.Utc >= s - RestartNear && a.Utc <= s + RestartNear))
                .OrderBy(a => a.Utc).ToList();
        }

        /// <summary>
        /// The most recent burst (MinHandshakeFailures within BurstWindow, on one address) that itself includes a failure
        /// from the requesting account: other accounts on the address only support it, never diagnose this player alone.
        /// Only that burst's failures come back, so the crowd count, port share and overlap checks all use its window.
        /// Null if no address qualifies.
        /// </summary>
        public static List<Attempt> QualifyingHandshakeFailures(IEnumerable<Attempt> attempts, IEnumerable<DateTime> starts)
        {
            List<Attempt> best = null;
            foreach (var group in CountedHandshakeFailures(attempts, starts).GroupBy(f => f.Ip ?? ""))
            {
                var list = group.ToList();   // sorted by time
                // windows that END at each failure, latest first: the burst closest to now, with every failure in the
                // BurstWindow before its end
                for (var j = list.Count - 1; j >= 0; j--)
                {
                    var end = list[j].Utc;
                    var window = list.Take(j + 1).Where(f => end - f.Utc <= BurstWindow).ToList();
                    if (window.Count >= MinHandshakeFailures && window.Any(f => f.Own))
                    {
                        if (best == null || window.Last().Utc > best.Last().Utc)
                            best = window;
                        break;
                    }
                }
            }
            return best;
        }

        private static Finding HandshakeFinding(List<Attempt> attempts, List<LiveSession> live, int? otherIps, DateTime now, List<DateTime> starts)
        {
            var failures = QualifyingHandshakeFailures(attempts, starts);
            if (failures == null)
                return null;

            // everything below compares within the failing address only
            var ip = failures[0].Ip ?? "";
            var atIp = attempts.Where(a => (a.Ip ?? "") == ip).ToList();
            var liveAtIp = live.Where(s => (s.Ip ?? "") == ip).ToList();

            var first = failures.First().Utc;
            var last = failures.Last().Utc;
            var minutes = Math.Max(1, (int)Math.Round((last - first).TotalMinutes));
            var still = now - last <= StillHappeningWindow;

            if (otherIps >= ServerCrowdThreshold)
            {
                return new Finding
                {
                    Code = "ServerHandshake",
                    Title = "Many players couldn't finish connecting",
                    Explanation = "Your logins didn't finish connecting, and players at many other addresses had the same problem at the same time. That points at the server or the internet route to it, not your home connection.",
                    Side = ConnectionHistory.Side.Server,
                    Steps =
                    {
                        "Nothing to do on your side. Wait a few minutes and try again.",
                        "If it lasts more than 15 minutes, tell staff the time it started.",
                    },
                    Evidence =
                    {
                        $"{Plural(failures.Count, "login")} from your address didn't finish connecting over {Plural(minutes, "minute")}.",
                        $"{Plural(otherIps.Value, "other address", "other addresses")} had the same failure in that period.",
                    },
                    LastSeenUtc = last,
                    StillHappening = still,
                };
            }

            // a login that got through on the same port after the failures: it fixed itself, nothing to say
            var withPort = failures.Where(f => f.Port.HasValue).ToList();
            var topGroup = withPort.GroupBy(f => f.Port.Value).OrderByDescending(g => g.Count()).FirstOrDefault();
            // (recovery is judged against the last failure ON that port; a later failure on another port doesn't undo it)
            var topLast = topGroup?.Max(f => f.Utc);
            var recoveredOnSamePort = topGroup != null &&
                (atIp.Any(a => a.Connected == true && a.Port == topGroup.Key && a.Utc > topLast) || liveAtIp.Any(s => s.Connected && s.Port == topGroup.Key));
            if (recoveredOnSamePort)
                return null;

            var anyConnectedSince = atIp.Any(a => a.Connected == true && a.Utc >= first) || liveAtIp.Any(s => s.Connected);

            // the port must have at least one failure of this player's own: other accounts' failures only support it
            if (topGroup != null && topGroup.Count() >= MinHandshakeFailures && (double)topGroup.Count() / failures.Count >= OnePortShare
                && topGroup.Any(f => f.Own))
            {
                var port = topGroup.Key;
                // the overlap checks use this port's own failure times, not the whole burst
                var portFirst = topGroup.Min(f => f.Utc);
                var portLast = topGroup.Max(f => f.Utc);
                var portMinutes = Math.Max(1, (int)Math.Round((portLast - portFirst).TotalMinutes));
                // another port of the same address was connected WHILE this one failed. An ended row only gives the end
                // time, so it proves overlap only if it ended inside the failure interval; a live session needs its start
                // time before the last failure. A connection made after the failures proves nothing about the router.
                bool EndedDuring(Attempt a) => a.Connected == true && a.Kind != KindBadHandshake && a.Port.HasValue && a.Port != port
                    && a.Utc >= portFirst && a.Utc <= portLast;
                bool LiveDuring(LiveSession s) => s.Connected && s.Port != port && s.ConnectedSinceUtc.HasValue && s.ConnectedSinceUtc.Value <= portLast;

                var liveOther = liveAtIp.FirstOrDefault(LiveDuring);
                var endedOther = atIp.LastOrDefault(EndedDuring);
                if (liveOther != null || endedOther != null)
                {
                    // another account's port is never shown (the history helper gives other accounts as counts only)
                    var otherIsOwn = liveOther != null ? liveOther.Own : endedOther.Own;
                    var otherPort = liveOther != null ? liveOther.Port : endedOther.Port.Value;
                    return new Finding
                    {
                        Code = "StaleRouterPort",
                        Title = "Your router is stuck on one connection",
                        Explanation = "Logins that come in on one port of your internet connection never finish connecting, while another game window on the same connection works. The account and password are accepted, but the connection stops before it is complete. This usually means your router is holding on to an old connection for that port.",
                        Side = ConnectionHistory.Side.YourConnection,
                        Steps =
                        {
                            "Close every game window and the launcher.",
                            "Unplug your modem and router for 30 seconds, then plug them back in.",
                            "Start one game window and log in, then start the next one.",
                        },
                        Evidence =
                        {
                            $"{Plural(topGroup.Count(), "login")} on port {port} didn't finish connecting over {Plural(portMinutes, "minute")}, most recently {Ago(now, portLast)}.",
                            otherIsOwn ? $"A connection on port {otherPort} worked during that time." : "Another connection from the same address worked during that time.",
                            "The account and password were accepted every time, so this is not an account problem.",
                        },
                        LastSeenUtc = portLast,
                        StillHappening = now - portLast <= StillHappeningWindow,
                    };
                }
            }

            if (!anyConnectedSince)
            {
                var evidence = new List<string>
                {
                    $"{Plural(failures.Count, "login")} from your address didn't finish connecting over {Plural(minutes, "minute")}, most recently {Ago(now, last)}.",
                    "None got through in that time.",
                    "The account and password were accepted every time, so this is not an account problem.",
                };
                // unknown crowd count (query failed): say nothing about other addresses
                if (otherIps == 0)
                    evidence.Add("No other address had this problem at the same time.");
                else if (otherIps > 0)
                    evidence.Add($"Only {Plural(otherIps.Value, "other address", "other addresses")} had this problem at the same time, which is normal background.");

                return new Finding
                {
                    Code = "HandshakeBlocked",
                    Title = "Your logins aren't finishing connecting",
                    Explanation = "Your game logs in and the server accepts the account and password, but the connection never finishes, so the login can't complete. Something between your game and the server is interrupting it.",
                    Side = ConnectionHistory.Side.YourConnection,
                    Steps =
                    {
                        "Close every game window and the launcher, then start again.",
                        "Unplug your modem and router for 30 seconds, then plug them back in.",
                        "If you use a VPN, turn it off and try again.",
                        "If you have a firewall or security program besides Windows' own, check that it isn't blocking acclient.exe.",
                    },
                    Evidence = evidence,
                    LastSeenUtc = last,
                    StillHappening = still,
                };
            }

            // some logins failed, others got through on the same ports: not a clear enough pattern to name
            return null;
        }

        private static Finding DropsFinding(List<Attempt> own, List<DateTime> starts, DateTime now)
        {
            // drops right around a restart belong to the restart finding
            // (a session that never finished its handshake is a failed login, not a connection that dropped; legacy rows
            // without the flag stay)
            var drops = own.Where(a => ConnectionHistory.ConnectionDropKinds.Contains(a.Kind) && a.Connected != false
                && !starts.Any(s => a.Utc >= s - RestartNear && a.Utc <= s + RestartNear)).ToList();
            if (drops.Count < MinDrops)
                return null;

            // a drop whose crowd count wasn't measured (the count query failed) is neither shared nor alone
            var sharedDrops = drops.Where(d => d.OthersDropped.HasValue && d.OthersDropped.Value >= ConnectionHistory.CrowdSharedThreshold).ToList();
            var aloneDrops = drops.Where(d => d.OthersDropped.HasValue && d.OthersDropped.Value < ConnectionHistory.CrowdSharedThreshold).ToList();
            var shared = sharedDrops.Count;
            var alone = aloneDrops.Count;

            if (shared * 2 >= drops.Count)
            {
                // recency from the drops that support this finding only
                var lastShared = sharedDrops.Last().Utc;
                return new Finding
                {
                    Code = "SharedDrops",
                    Title = "Many players dropped at the same times as you",
                    Explanation = "At least half of your disconnects happened while many other players disconnected too. That points at the server or the internet route to it, not your home connection.",
                    Side = ConnectionHistory.Side.Server,
                    Steps =
                    {
                        "Nothing to do on your side.",
                        "If it keeps happening, tell staff the times shown below.",
                    },
                    Evidence = { $"{shared} of your {drops.Count} disconnects in the last {WindowText} happened while 5 or more other players dropped within 30 seconds." },
                    LastSeenUtc = lastShared,
                    StillHappening = now - lastShared <= StillHappeningWindow,
                };
            }

            if (alone < MinDrops)
                return null;
            var last = aloneDrops.Last().Utc;

            return new Finding
            {
                Code = "UnstableConnection",
                Title = "Your connection keeps dropping",
                Explanation = "Your game lost its connection several times while other players stayed connected. That points at the connection between your computer and the internet: Wi-Fi, a VPN, or something else using your internet at the same time.",
                Side = ConnectionHistory.Side.YourConnection,
                Steps =
                {
                    "Use a wired connection instead of Wi-Fi if you can.",
                    "If you use a VPN, turn it off and try again.",
                    "Pause downloads, streams and updates while you play.",
                    "If it keeps happening, unplug your modem and router for 30 seconds, then plug them back in.",
                },
                Evidence =
                {
                    $"{Plural(drops.Count, "disconnect")} in the last {WindowText}.",
                    $"{Plural(alone, "of them", "of them")} happened while almost no one else dropped, most recently {Ago(now, last)}.",
                },
                LastSeenUtc = last,
                StillHappening = now - last <= StillHappeningWindow,
            };
        }

        private static Finding GameClosingFinding(List<Attempt> own, DateTime now)
        {
            // the game itself said goodbye right after logging in, before any character entered the world
            var closes = own.Where(a => a.Kind == KindPacketHeaderDisconnect && a.Connected == true && a.EnteredWorld == false).ToList();
            var burst = BestBurst(closes.Select(c => c.Utc).ToList(), BurstWindow);
            if (burst < MinGameCloses)
                return null;

            var last = closes.Last().Utc;
            return new Finding
            {
                Code = "GameClosing",
                Title = "Your game closed at character select several times",
                Explanation = "Your game logged in and then closed the connection itself before any character entered the world. If you didn't close it yourself, the usual causes are a plugin or damaged game files.",
                Side = ConnectionHistory.Side.YourGame,
                Steps =
                {
                    "Nothing to do if you closed the game yourself.",
                    "Otherwise, try once with all plugins turned off (untick them in Decal), then turn them back on one at a time.",
                    "If it still happens with plugins off, repair or update your game files.",
                },
                Evidence = { $"{Plural(closes.Count, "time")} in the last {WindowText} ({burst} within 30 minutes), most recently {Ago(now, last)}." },
                LastSeenUtc = last,
                StillHappening = now - last <= StillHappeningWindow,
            };
        }

        private static IEnumerable<string> StatusLines(List<LiveSession> live)
        {
            var mine = live.Where(s => s.Own).ToList();
            if (mine.Count == 0)
                yield return "Your account is not connected to the server right now, so nothing is stuck on our side.";
            else if (mine.Count > 1)
                yield return $"Your account has {mine.Count} connections open right now. If one is from a game window you already closed, the server drops it by itself once it stops hearing from it.";
            else if (mine[0].InWorld)
                yield return string.IsNullOrEmpty(mine[0].Character) ? "Your account is in the game right now." : $"Your account is in the game right now as {mine[0].Character}.";
            else if (mine[0].Connected)
                yield return "Your account is at character select right now.";
            else
                yield return "Your account is in the middle of logging in right now.";

            var others = live.Count(s => !s.Own);
            if (others > 0)
                yield return $"{Plural(others, "other connection")} from your address {(others == 1 ? "is" : "are")} open right now.";
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>The kinds that count as a problem worth explaining (normal quits and server starts are not).</summary>
        public static bool IsProblem(Attempt a)
        {
            if (a.Kind == ConnectionHistory.KindServerStart)
                return false;
            // a new login replacing the player's own lingering connection is the normal reconnect flow (2026-12-05 prod
            // rows: hundreds a day, the new-login side carries no account), and a staff boot explains itself: no finding
            if (AccountInUseKinds.Contains(a.Kind))
                return false;
            if (a.Kind == KindPacketHeaderDisconnect)
                return a.Connected == true && a.EnteredWorld == false;   // only closes before any character entered are odd
            // a BadHandshake whose reply arrived late (Connected == true) still ended the session, so it counts as a problem;
            // it is only kept out of the "reply never arrived" evidence (CountedHandshakeFailures)
            var (_, _, side) = ConnectionHistory.Explain(a.Kind);
            return side != ConnectionHistory.Side.Server || OwnServerErrorKinds.Contains(a.Kind);
        }

        /// <summary>Server errors that name their own cause: being near a restart doesn't make the restart the cause.</summary>
        public static readonly string[] OwnServerErrorKinds = { "CharacterSaveFailed", "BiotaSaveFailed", "AccountSelectCallbackException" };

        /// <summary>The only kinds a restart can explain: connection drops, logins that never finished, stuck loading.</summary>
        public static readonly HashSet<string> RestartKinds = new HashSet<string>(ConnectionHistory.ConnectionDropKinds)
        {
            KindBadHandshake, ConnectionHistory.KindStuckLoading,
        };

        /// <summary>
        /// A problem a server restart can explain. An explicit list: account refusals, game-file mismatches, server errors
        /// that name their own cause, the game closing itself and unknown kinds are never put down to a nearby restart.
        /// </summary>
        public static bool RestartCompatible(Attempt a) => IsProblem(a) && RestartKinds.Contains(a.Kind);

        /// <summary>The most timestamps that fit inside any one window of the given length.</summary>
        public static int BestBurst(List<DateTime> times, TimeSpan window)
        {
            times = times.OrderBy(t => t).ToList();
            var best = 0;
            var start = 0;
            for (var end = 0; end < times.Count; end++)
            {
                while (times[end] - times[start] > window)
                    start++;
                best = Math.Max(best, end - start + 1);
            }
            return best;
        }

        public static string Ago(DateTime now, DateTime then)
        {
            var m = (int)Math.Round((now - then).TotalMinutes);
            if (m < 1)
                return "just now";
            if (m < 90)
                return $"{Plural(m, "minute")} ago";
            var h = (int)Math.Round((now - then).TotalHours);
            return $"{Plural(h, "hour")} ago";
        }

        public static string Plural(int n, string one, string many = null) => $"{n} {(n == 1 ? one : many ?? one + "s")}";
    }
}
