using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;

using log4net;
using Microsoft.EntityFrameworkCore;

using ACE.Database.Models.Shard;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Why each connection ended, in plain words, so a player can look it up on the web portal ("Connection History")
    /// instead of asking staff whether it was them or the server.
    ///
    /// One row per session end (every SessionTerminationReason, plus a retransmit-flood logoff told apart by its text),
    /// one per "stuck loading" rescue, and one per server start, kept connection_history_retention_days (14). Rows with no
    /// account (a failed connect before login) are shown only to a portal visitor from the same IP, with no names. Server
    /// starts are shown to everyone.
    ///
    /// Writes are queued and flushed in the background every few seconds, so the network and world threads never wait on
    /// the database. Same self-creating table pattern as CharacterTracker (plain SQL, no EF model).
    /// </summary>
    public static class ConnectionHistory
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const string KindRetransmitFlood = "RetransmitFlood";
        public const string KindStuckLoading = "StuckLoading";
        public const string KindServerStart = "ServerStart";

        private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan IpOnlyRepeatWindow = TimeSpan.FromMinutes(10);
        private const int MaxQueue = 20000;

        /// <summary>Width of the Kind column; the longest SessionTerminationReason name is 52 characters.</summary>
        public const int KindMaxLength = 64;

        public sealed class Event
        {
            public long Id { get; set; }
            public DateTime Utc { get; set; }
            public string Kind { get; set; }
            public uint? AccountId { get; set; }
            public string AccountName { get; set; }
            public string CharacterName { get; set; }
            public string Ip { get; set; }
            public string Detail { get; set; }
            /// <summary>The client's UDP port as the server saw it (after the player's router). Null on older rows.</summary>
            public int? Port { get; set; }
            /// <summary>Session ends only: true if the login got past the handshake. Null on older rows and other kinds.</summary>
            public bool? Connected { get; set; }
            /// <summary>Whether a character ever entered the world in this session (null on older rows).</summary>
            public bool? EnteredWorld { get; set; }

            /// <summary>Failed inserts so far (writer only).</summary>
            internal int Attempts;
        }

        private const int MaxInsertAttempts = 3;

        private static readonly ConcurrentQueue<Event> queue = new ConcurrentQueue<Event>();
        private static readonly ConcurrentDictionary<string, DateTime> lastIpOnly = new ConcurrentDictionary<string, DateTime>();
        private static readonly ConcurrentDictionary<string, DateTime> lastFlood = new ConcurrentDictionary<string, DateTime>();
        private static readonly TimeSpan FloodRepeatWindow = TimeSpan.FromMinutes(1);
        private static Timer flushTimer;
        private static int ready;
        // false when the shard account could not add Port/Connected/EnteredWorld (no ALTER rights): recording continues without them
        private static volatile bool hasNewColumns = true;
        private static int flushing;
        private static DateTime lastCleanup = DateTime.MinValue;

        private static bool Enabled => ServerConfig.connection_history_enabled.Value;

        // ---------------------------------------------------------------- what the player reads (pure, unit tested)

        public enum Side { YourConnection, YourGame, YourAccount, Server, Unknown }

        /// <summary>A short title, the plain-words explanation, and whose side it was on. Plain ASCII.</summary>
        public static (string Title, string Explanation, Side Side) Explain(string kind)
        {
            switch (kind)
            {
                case KindRetransmitFlood:
                    return ("Connection dropped (packet loss)",
                        "Your connection lost too many packets in a row, so the server disconnected you to protect the game. This is almost always Wi-Fi, your internet provider or a VPN, not the server.",
                        Side.YourConnection);
                case "NetworkTimeout":
                case "StaleSessionSweeper":
                    return ("Connection timed out",
                        "The server stopped hearing from your game for about a minute: your connection dropped, or the game froze.",
                        Side.YourConnection);
                case "ClientSentNetworkErrorDisconnect":
                case "ClientConnectionFailure":
                case "SendToSocketException":
                    return ("Connection lost",
                        "The connection between your game and the server broke. This is usually a network problem on your side.",
                        Side.YourConnection);
                case "AbnormalSequenceReceived":
                    return ("Game fell out of sync",
                        "Your game fell too far behind on packets for the server to catch it up, so the connection was reset. This usually comes from packet loss or a lag spike on your side.",
                        Side.YourConnection);
                case "BadHandshake":
                    return ("Connection attempt failed",
                        "Your game started a connection the server couldn't understand, usually a retry left over from an earlier attempt. If it keeps happening, close the game completely and start it again.",
                        Side.YourConnection);
                case "PacketHeaderDisconnect":
                    return ("Your game closed the connection",
                        "Your game ended the connection: you logged out, closed the game, or it crashed.",
                        Side.YourGame);
                case KindStuckLoading:
                    return ("Stuck loading",
                        "Your game didn't finish loading the area in time, so the server moved you in. If you still see portal space, recall or relog.",
                        Side.YourGame);
                case "ClientVersionIncorrect":
                case "DATsPatchingDisabled":
                case "DATsNewerThanServer":
                    return ("Game files don't match",
                        "Your game files are a different version from the server's. Update or repair your game files.",
                        Side.YourGame);
                case "AccountBooted":
                case "AccountLoggedIn":
                case "AccountInUse":
                    return ("Logged in somewhere else",
                        "This account was logged in from another connection, so one of the two was disconnected.",
                        Side.YourAccount);
                case "NotAuthorizedPasswordMismatch":
                    return ("Wrong password", "The password didn't match.", Side.YourAccount);
                case "NotAuthorizedAccountNotFound":
                case "AccountInformationInvalid":
                case "NotAuthorizedNoPasswordOrGlsTicketIncludedInLoginReq":
                case "NotAuthorizedGlsTicketNotImplementedToProcLoginReq":
                    return ("Login refused", "The server couldn't sign in that account with what the game sent.", Side.YourAccount);
                case "AccountBanned":
                    return ("Account banned", "This account is banned.", Side.YourAccount);
                case "ForcedLogOffRequested":
                    return ("Logged off by the server",
                        "The server logged this character off, for example by a staff action.",
                        Side.Server);
                case "ServerShuttingDown":
                case "WorldClosed":
                    return ("Server shutting down", "The server was shutting down or closed the world.", Side.Server);
                case "CharacterSaveFailed":
                case "BiotaSaveFailed":
                    return ("Server couldn't save your character",
                        "The server failed to save your character and disconnected you to protect it. This was on the server's side.",
                        Side.Server);
                case "AccountSelectCallbackException":
                    return ("Server error at character select", "The server hit an error loading your characters. This was on the server's side.", Side.Server);
                case KindServerStart:
                    return ("Server restarted",
                        "The server started up at this time. Anyone online just before it was disconnected; if it wasn't a planned restart, it was a crash.",
                        Side.Server);
                default:
                    return ("Disconnected", "The connection ended.", Side.Unknown);
            }
        }

        /// <summary>
        /// One thing the player can do about it. Plain ASCII; empty when there is nothing useful to say.
        /// </summary>
        public static string Tip(string kind)
        {
            switch (kind)
            {
                case KindRetransmitFlood:
                case "AbnormalSequenceReceived":
                    return "If it keeps happening: use a wired connection instead of Wi-Fi, turn off any VPN, and close downloads or streams while you play.";
                case "NetworkTimeout":
                case "StaleSessionSweeper":
                case "ClientSentNetworkErrorDisconnect":
                case "ClientConnectionFailure":
                case "SendToSocketException":
                    return "If it keeps happening: restart your router, try a wired connection, and check whether other games or video calls drop at the same times.";
                case "BadHandshake":
                    return "Close every game window (and the launcher) completely, then start it again.";
                case "PacketHeaderDisconnect":
                    return "Nothing to do if you closed the game yourself. If it crashed, update your graphics driver and check your plugins.";
                case KindStuckLoading:
                    return "If it happens often in one place, tell staff where. Recall or relog if you still see portal space.";
                case "ClientVersionIncorrect":
                case "DATsPatchingDisabled":
                case "DATsNewerThanServer":
                    return "Update or repair your game files, then start the game again.";
                case "AccountBooted":
                case "AccountLoggedIn":
                case "AccountInUse":
                    return "Check that no other game window or computer is logged in to this account. If it wasn't you, change your password.";
                case "NotAuthorizedPasswordMismatch":
                    return "Check the password in your launcher. If you didn't try to log in at this time, change your password.";
                case "NotAuthorizedAccountNotFound":
                case "AccountInformationInvalid":
                case "NotAuthorizedNoPasswordOrGlsTicketIncludedInLoginReq":
                case "NotAuthorizedGlsTicketNotImplementedToProcLoginReq":
                    return "Check the account name and server settings in your launcher.";
                case "AccountBanned":
                    return "Contact staff if you think this is a mistake.";
                case "ForcedLogOffRequested":
                case "ServerShuttingDown":
                case "WorldClosed":
                case KindServerStart:
                    return "Nothing to do on your side. Log back in once the server is up.";
                case "CharacterSaveFailed":
                case "BiotaSaveFailed":
                case "AccountSelectCallbackException":
                    return "Nothing to do on your side. If it happens again, tell staff the time shown here.";
                default:
                    return "";
            }
        }

        /// <summary>The kinds that mean "the connection dropped": the ones worth comparing with other players at the same moment.</summary>
        public static readonly string[] ConnectionDropKinds =
        {
            KindRetransmitFlood, "NetworkTimeout", "StaleSessionSweeper", "ClientSentNetworkErrorDisconnect",
            "ClientConnectionFailure", "SendToSocketException", "AbnormalSequenceReceived",
        };

        /// <summary>How close in time another player's drop must be to count as "at the same time".</summary>
        public const int CrowdWindowSeconds = 30;

        /// <summary>From this many other players dropping at once, it reads as a shared problem rather than coincidence.</summary>
        public const int CrowdSharedThreshold = 5;

        /// <summary>
        /// What the number of other players who dropped within CrowdWindowSeconds says about whose problem it was. Plain ASCII.
        /// </summary>
        public static string CrowdNote(int others)
        {
            if (others <= 0)
                return "No other player lost their connection within 30 seconds of you, so this was most likely your connection alone.";
            if (others < CrowdSharedThreshold)
                return $"{others} other player{(others == 1 ? "" : "s")} also lost their connection within 30 seconds of you. A few at once is normal on a busy server, so this was most likely still your connection.";
            return $"{others} other players lost their connection within 30 seconds of you, so this was probably a server or internet-route problem shared by many players, not your home connection.";
        }

        /// <summary>
        /// The kind to store for a session end: the termination reason, except a forced logoff whose text says it was to
        /// stop a retransmit flood, which is packet loss rather than a staff action.
        /// </summary>
        public static string ClassifyEnd(string reasonName, string extraReason)
        {
            if (!string.IsNullOrEmpty(extraReason) && extraReason.IndexOf("retransmit flood", StringComparison.OrdinalIgnoreCase) >= 0)
                return KindRetransmitFlood;
            return string.IsNullOrEmpty(reasonName) || reasonName == "None" ? "None" : reasonName;
        }

        /// <summary>
        /// True when an event with no account should be stored: one per IP and kind per window, since a failing client can
        /// retry a hundred times in twenty minutes.
        /// </summary>
        public static bool ShouldStoreIpOnly(ConcurrentDictionary<string, DateTime> seen, string ip, string kind, DateTime nowUtc, TimeSpan window)
        {
            var key = ip + "|" + kind;
            // check and update as one step: two sessions failing at once must not both get a row
            lock (seen)
            {
                if (seen.TryGetValue(key, out var last) && nowUtc - last < window)
                    return false;
                seen[key] = nowUtc;
                return true;
            }
        }

        // ---------------------------------------------------------------- recording

        /// <summary>Creates the table if needed, records the server start, and starts the background writer.</summary>
        public static void Initialize()
        {
            if (!Enabled)
            {
                log.Info("[CONNECTION HISTORY] Off (connection_history_enabled is false).");
                return;
            }

            try
            {
                using (var context = new ShardDbContext())
                {
                    context.Database.ExecuteSqlRaw(@"
                        CREATE TABLE IF NOT EXISTS `connection_event` (
                            `Id` bigint NOT NULL AUTO_INCREMENT,
                            `EventTime` datetime(6) NOT NULL,
                            `Kind` varchar(64) NOT NULL,
                            `AccountId` int unsigned DEFAULT NULL,
                            `AccountName` varchar(255) DEFAULT NULL,
                            `CharacterName` varchar(255) DEFAULT NULL,
                            `Ip` varchar(50) DEFAULT NULL,
                            `Detail` varchar(255) DEFAULT NULL,
                            `Port` int DEFAULT NULL,
                            `Connected` tinyint(1) DEFAULT NULL,
                            `EnteredWorld` tinyint(1) DEFAULT NULL,
                            PRIMARY KEY (`Id`),
                            KEY `IX_connection_event_Account` (`AccountId`, `EventTime`),
                            KEY `IX_connection_event_Ip` (`Ip`, `EventTime`),
                            KEY `IX_connection_event_Time` (`EventTime`)
                        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci");

                    // tables made before Kind was widened: the longest reason name (52 characters) didn't fit in 40
                    var conn = context.Database.GetDbConnection();
                    conn.Open();
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT CHARACTER_MAXIMUM_LENGTH FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'connection_event' AND COLUMN_NAME = 'Kind'";
                        var len = cmd.ExecuteScalar();
                        if (len != null && len != DBNull.Value && Convert.ToInt64(len) < KindMaxLength)
                        {
                            try
                            {
                                cmd.CommandText = $"ALTER TABLE `connection_event` MODIFY `Kind` varchar({KindMaxLength}) NOT NULL";
                                cmd.ExecuteNonQuery();
                                log.Info($"[CONNECTION HISTORY] Widened connection_event.Kind to {KindMaxLength}.");
                            }
                            catch (Exception ex)
                            {
                                log.Error($"[CONNECTION HISTORY] Could not widen connection_event.Kind (needs ALTER rights; long kind names are cut off until it is widened by hand to varchar({KindMaxLength})): {ex.Message}");
                            }
                        }

                        // tables made before the troubleshooter: add the client port and the handshake flag
                        foreach (var (column, type) in new[] { ("Port", "int DEFAULT NULL"), ("Connected", "tinyint(1) DEFAULT NULL"), ("EnteredWorld", "tinyint(1) DEFAULT NULL") })
                        {
                            cmd.CommandText = $"SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'connection_event' AND COLUMN_NAME = '{column}'";
                            if (Convert.ToInt64(cmd.ExecuteScalar()) == 0)
                            {
                                try
                                {
                                    cmd.CommandText = $"ALTER TABLE `connection_event` ADD COLUMN `{column}` {type}";
                                    cmd.ExecuteNonQuery();
                                    log.Info($"[CONNECTION HISTORY] Added connection_event.{column}.");
                                }
                                catch (Exception ex)
                                {
                                    hasNewColumns = false;
                                    log.Error($"[CONNECTION HISTORY] Could not add connection_event.{column} (needs ALTER rights; connection history keeps recording without the port and handshake details until the columns are added by hand and the server restarted): {ex.Message}");
                                }
                            }
                        }
                    }
                }
                Interlocked.Exchange(ref ready, 1);
            }
            catch (Exception ex)
            {
                log.Error($"[CONNECTION HISTORY] Could not create or upgrade connection_event (the shard database account needs CREATE rights; without ALTER rights, add Port int NULL, Connected tinyint(1) NULL and EnteredWorld tinyint(1) NULL by hand and widen Kind to varchar(64), but CREATE is still required; recording stays off until the server is restarted): {ex.Message}");
                return;
            }

            Enqueue(new Event { Utc = DateTime.UtcNow, Kind = KindServerStart });
            flushTimer = new Timer(_ => Flush(), null, FlushInterval, FlushInterval);
            log.Info("[CONNECTION HISTORY] Recording connection events.");
        }

        /// <summary>Call when a session ends (Session.DropSession).</summary>
        public static void RecordSessionEnd(uint accountId, string accountName, string characterName, string ip, string reasonName, string extraReason,
            int? port = null, bool? connected = null, bool? enteredWorld = null)
        {
            try
            {
                if (!Enabled || Volatile.Read(ref ready) == 0 || reasonName == "PongSentClosingConnection")
                    return;

                var kind = ClassifyEnd(reasonName, extraReason);
                var hasAccount = accountId != 0;
                // the repeat-window stamp is taken before the row is queued: remember it so a dropped row gives it back
                string stampKey = null;
                if (!hasAccount)
                {
                    if (string.IsNullOrEmpty(ip) || !ShouldStoreIpOnly(lastIpOnly, ip, kind, DateTime.UtcNow, IpOnlyRepeatWindow))
                        return;
                    stampKey = ip + "|" + kind;
                }
                var detail = Truncate(extraReason, 255);
                // wrong-password rows carry the account (Session.RefusedAccountId) but no login cost limits them: one per account
                // per address per minute, and a few per account per minute across all addresses, so repeated guessing (from
                // one address or many) can't flood the owner's history
                if (hasAccount && kind == "NotAuthorizedPasswordMismatch")
                {
                    if (!ShouldStoreIpOnly(lastIpOnly, $"acct:{accountId}:{ip}", kind, DateTime.UtcNow, FloodRepeatWindow))
                        return;
                    stampKey = $"acct:{accountId}:{ip}|{kind}";
                    if (!AllowPasswordRow(accountId, DateTime.UtcNow, out var suppressed))
                    {
                        lastIpOnly.TryRemove(stampKey, out _);
                        return;
                    }
                    if (suppressed > 0)
                        detail = Truncate($"{extraReason} (+{suppressed} more wrong-password attempts in the previous minute not listed)", 255);
                }

                if (!Enqueue(new Event
                {
                    Utc = DateTime.UtcNow,
                    Kind = kind,
                    AccountId = hasAccount ? accountId : null,
                    AccountName = hasAccount ? accountName : null,
                    CharacterName = hasAccount ? characterName : null,
                    Ip = ip,
                    Detail = detail,
                    Port = port,
                    Connected = connected,
                    EnteredWorld = enteredWorld,
                }) && stampKey != null)
                    lastIpOnly.TryRemove(stampKey, out _);
            }
            catch (Exception ex)
            {
                log.Error($"[CONNECTION HISTORY] Record failed: {ex.Message}");
            }
        }

        /// <summary>Call when the server rescues a player stuck loading (Player.ForceEndPortalSpaceStuck).</summary>
        public static void RecordStuckLoading(uint accountId, string accountName, string characterName, string ip, string landblock, int? port = null)
        {
            if (!Enabled || Volatile.Read(ref ready) == 0 || accountId == 0)
                return;
            Enqueue(new Event { Utc = DateTime.UtcNow, Kind = KindStuckLoading, AccountId = accountId, AccountName = accountName, CharacterName = characterName, Ip = ip, Detail = landblock, Port = port });
        }

        /// <summary>
        /// Call when the server logs a character off to stop a retransmit flood (NetworkSession). That logoff goes back to
        /// character select without ending the session, so RecordSessionEnd never sees it. One row per account per minute,
        /// since every further out-of-cache request repeats the logoff.
        /// </summary>
        public static void RecordRetransmitFlood(uint accountId, string accountName, string characterName, string ip, string detail, int? port = null)
        {
            try
            {
                if (!Enabled || Volatile.Read(ref ready) == 0 || accountId == 0)
                    return;
                if (!ShouldStoreIpOnly(lastFlood, accountId.ToString(), KindRetransmitFlood, DateTime.UtcNow, FloodRepeatWindow))
                    return;
                if (!Enqueue(new Event { Utc = DateTime.UtcNow, Kind = KindRetransmitFlood, AccountId = accountId, AccountName = accountName, CharacterName = characterName, Ip = ip, Detail = Truncate(detail, 255), Port = port, Connected = true }))
                    lastFlood.TryRemove(accountId.ToString() + "|" + KindRetransmitFlood, out _);   // dropped: give the stamp back
            }
            catch (Exception ex)
            {
                log.Error($"[CONNECTION HISTORY] Record failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Stops the background writer and writes whatever is still queued. Call once at shutdown, before the process exits,
        /// or the "Server shutting down" rows queued in the last few seconds are lost.
        /// </summary>
        public static void Shutdown()
        {
            if (Volatile.Read(ref ready) == 0)
                return;

            flushTimer?.Dispose();
            flushTimer = null;

            // a timer flush may be running: let it finish (Flush skips while one is in progress), then write the rest
            SpinWait.SpinUntil(() => Volatile.Read(ref flushing) == 0, TimeSpan.FromSeconds(10));
            Flush();

            if (!queue.IsEmpty)
                log.Warn($"[CONNECTION HISTORY] {queue.Count} events not written at shutdown.");
        }

        /// <summary>Queues the event; false if it was dropped (the database is far behind).</summary>
        private static bool Enqueue(Event e)
        {
            if (queue.Count >= MaxQueue)
                return false;   // drop rather than grow without bound
            queue.Enqueue(e);
            return true;
        }

        private const int PasswordRowsPerAccountPerMinute = 5;
        private static readonly Dictionary<uint, (DateTime Start, int Stored, int Suppressed)> passwordRows = new Dictionary<uint, (DateTime, int, int)>();

        /// <summary>
        /// Wrong-password rows per account across all addresses. False once the account has used its rows for the minute;
        /// <paramref name="suppressedBefore"/> is how many were skipped in the minute that just ended.
        /// </summary>
        private static bool AllowPasswordRow(uint accountId, DateTime nowUtc, out int suppressedBefore)
        {
            lock (passwordRows)
            {
                suppressedBefore = 0;
                if (!passwordRows.TryGetValue(accountId, out var e) || nowUtc - e.Start >= FloodRepeatWindow)
                {
                    suppressedBefore = e.Suppressed;
                    passwordRows[accountId] = (nowUtc, 1, 0);
                    return true;
                }
                if (e.Stored >= PasswordRowsPerAccountPerMinute)
                {
                    passwordRows[accountId] = (e.Start, e.Stored, e.Suppressed + 1);
                    return false;
                }
                passwordRows[accountId] = (e.Start, e.Stored + 1, e.Suppressed);
                return true;
            }
        }

        private static string Truncate(string s, int max) => s == null ? null : s.Length <= max ? s : s.Substring(0, max);

        private static void Flush()
        {
            if (Interlocked.Exchange(ref flushing, 1) == 1)
                return;
            try
            {
                if (!queue.IsEmpty)
                {
                    // plain DbCommand, not ExecuteSqlRaw: EF Core can't map DBNull.Value as a raw-SQL argument
                    using var context = new ShardDbContext();
                    var conn = context.Database.GetDbConnection();
                    conn.Open();
                    // peek, insert, then dequeue: a failed insert leaves the event queued for the next flush (only this
                    // method dequeues, guarded by 'flushing'). After MaxInsertAttempts it is dropped, so one bad row can't
                    // block the queue for good.
                    while (queue.TryPeek(out var e))
                    {
                        try
                        {
                            InsertEvent(conn, e);
                        }
                        catch
                        {
                            if (++e.Attempts >= MaxInsertAttempts)
                            {
                                queue.TryDequeue(out _);
                                log.Warn($"[CONNECTION HISTORY] Dropped a {e.Kind} event after {e.Attempts} failed inserts.");
                            }
                            throw;
                        }
                        queue.TryDequeue(out _);
                    }
                }

                // forget old one-per-window keys (only if not refreshed meanwhile), and prune old rows once a day
                var now = DateTime.UtcNow;
                foreach (var kv in lastIpOnly)
                    if (now - kv.Value > IpOnlyRepeatWindow)
                        lastIpOnly.TryRemove(kv);
                foreach (var kv in lastFlood)
                    if (now - kv.Value > FloodRepeatWindow)
                        lastFlood.TryRemove(kv);
                lock (passwordRows)
                {
                    var old = new List<uint>();
                    foreach (var kv in passwordRows)
                        if (now - kv.Value.Start > TimeSpan.FromMinutes(10))
                            old.Add(kv.Key);
                    foreach (var id in old)
                        passwordRows.Remove(id);
                }

                if (now - lastCleanup > TimeSpan.FromDays(1))
                {
                    lastCleanup = now;
                    var days = Math.Max(1, ServerConfig.connection_history_retention_days.Value);
                    using var context = new ShardDbContext();
                    var deleted = context.Database.ExecuteSqlRaw("DELETE FROM connection_event WHERE EventTime < {0}", now.AddDays(-days));
                    if (deleted > 0)
                        log.Info($"[CONNECTION HISTORY] Pruned {deleted} rows older than {days} days.");
                }
            }
            catch (Exception ex)
            {
                log.Error($"[CONNECTION HISTORY] Flush failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref flushing, 0);
            }
        }

        private static void InsertEvent(DbConnection conn, Event e)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = hasNewColumns
                ? "INSERT INTO connection_event (EventTime, Kind, AccountId, AccountName, CharacterName, Ip, Detail, Port, Connected, EnteredWorld) VALUES (@t, @k, @a, @an, @c, @ip, @d, @p, @cn, @ew)"
                : "INSERT INTO connection_event (EventTime, Kind, AccountId, AccountName, CharacterName, Ip, Detail) VALUES (@t, @k, @a, @an, @c, @ip, @d)";
            AddParam(cmd, "@t", e.Utc);
            AddParam(cmd, "@k", Truncate(e.Kind, KindMaxLength));
            AddParam(cmd, "@a", (object)e.AccountId ?? DBNull.Value);
            AddParam(cmd, "@an", (object)e.AccountName ?? DBNull.Value);
            AddParam(cmd, "@c", (object)e.CharacterName ?? DBNull.Value);
            AddParam(cmd, "@ip", (object)e.Ip ?? DBNull.Value);
            AddParam(cmd, "@d", (object)e.Detail ?? DBNull.Value);
            if (hasNewColumns)
            {
                AddParam(cmd, "@p", (object)e.Port ?? DBNull.Value);
                AddParam(cmd, "@cn", e.Connected.HasValue ? (e.Connected.Value ? 1 : 0) : DBNull.Value);
                AddParam(cmd, "@ew", e.EnteredWorld.HasValue ? (e.EnteredWorld.Value ? 1 : 0) : DBNull.Value);
            }
            cmd.ExecuteNonQuery();
        }

        // ---------------------------------------------------------------- reading (portal)

        /// <summary>
        /// What one player may see: their account's rows, rows with no account from the IP they are visiting from (no names
        /// are stored on those), and server starts. Newest first.
        /// </summary>
        public static List<Event> ForAccount(uint accountId, string visitorIp, int days, int limit = 300)
        {
            var list = new List<Event>();
            using var context = new ShardDbContext();
            var conn = context.Database.GetDbConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"SELECT {SelectColumns} FROM connection_event
                WHERE EventTime >= @since AND (AccountId = @acct OR (AccountId IS NULL AND Ip = @ip AND Kind <> @serverStart) OR Kind = @serverStart)
                ORDER BY EventTime DESC LIMIT @limit";
            AddParam(cmd, "@since", DateTime.UtcNow.AddDays(-Math.Max(1, days)));
            AddParam(cmd, "@acct", accountId);
            AddParam(cmd, "@ip", visitorIp ?? "");
            AddParam(cmd, "@serverStart", KindServerStart);
            AddParam(cmd, "@limit", limit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(ReadEvent(reader));
            return list;
        }

        private static string SelectColumns => hasNewColumns
            ? "Id, EventTime, Kind, AccountId, AccountName, CharacterName, Ip, Detail, Port, Connected, EnteredWorld"
            : "Id, EventTime, Kind, AccountId, AccountName, CharacterName, Ip, Detail, NULL AS Port, NULL AS Connected, NULL AS EnteredWorld";

        private static Event ReadEvent(DbDataReader reader) => new Event
        {
            Id = Convert.ToInt64(reader.GetValue(0)),
            Utc = DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc),
            Kind = reader.GetString(2),
            AccountId = reader.IsDBNull(3) ? null : Convert.ToUInt32(reader.GetValue(3)),
            AccountName = reader.IsDBNull(4) ? null : reader.GetString(4),
            CharacterName = reader.IsDBNull(5) ? null : reader.GetString(5),
            Ip = reader.IsDBNull(6) ? null : reader.GetString(6),
            Detail = reader.IsDBNull(7) ? null : reader.GetString(7),
            Port = reader.IsDBNull(8) ? null : Convert.ToInt32(reader.GetValue(8)),
            Connected = reader.IsDBNull(9) ? null : Convert.ToInt32(reader.GetValue(9)) != 0,
            EnteredWorld = reader.IsDBNull(10) ? null : Convert.ToInt32(reader.GetValue(10)) != 0,
        };

        /// <summary>
        /// For the troubleshooter: OTHER accounts' rows from the given IPs (a household with two accounts shares one address),
        /// newest first. Names are stripped before they leave this method: only time, kind, port and the handshake flag are
        /// used, and only as counts.
        /// </summary>
        public static List<Event> OtherAccountsAtIps(uint accountId, IReadOnlyCollection<string> ips, DateTime sinceUtc, int limit = 500)
        {
            var list = new List<Event>();
            if (ips == null || ips.Count == 0)
                return list;
            using var context = new ShardDbContext();
            var conn = context.Database.GetDbConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            var ipParams = new List<string>();
            var i = 0;
            foreach (var ip in StoredForms(ips))
            {
                ipParams.Add("@ip" + i);
                AddParam(cmd, "@ip" + i, ip);
                i++;
            }
            cmd.CommandText = $@"SELECT {SelectColumns} FROM connection_event
                WHERE EventTime >= @since AND AccountId IS NOT NULL AND AccountId <> @acct AND Ip IN ({string.Join(", ", ipParams)})
                ORDER BY EventTime DESC LIMIT @limit";
            AddParam(cmd, "@since", sinceUtc);
            AddParam(cmd, "@acct", accountId);
            AddParam(cmd, "@limit", limit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var e = ReadEvent(reader);
                e.AccountId = null;
                e.AccountName = null;
                e.CharacterName = null;
                list.Add(e);
            }
            return list;
        }

        /// <summary>
        /// Rows store EndPoint.Address.ToString(), which on a dual-mode socket is "::ffff:a.b.c.d" for IPv4. The callers pass
        /// normalized addresses, so match both spellings of each IPv4 address.
        /// </summary>
        public static List<string> StoredForms(IEnumerable<string> ips)
        {
            var forms = new List<string>();
            foreach (var ip in ips ?? Array.Empty<string>())
            {
                if (string.IsNullOrEmpty(ip))
                    continue;
                forms.Add(ip);
                if (System.Net.IPAddress.TryParse(ip, out var a) && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    forms.Add("::ffff:" + ip);
            }
            return forms.Distinct().ToList();
        }

        /// <summary>
        /// How many OTHER addresses had a confirmed failed handshake (Connected = 0: the game's reply never arrived) between
        /// the two times, leaving out the minutes around server starts, when every reconnecting game logs some. Many at once
        /// means the server or the route to it, not one player's router. A count only.
        /// </summary>
        public static int? OtherIpsWithFailedHandshake(DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<string> excludeIps,
            IReadOnlyCollection<DateTime> serverStarts, TimeSpan restartNear)
        {
            if (!hasNewColumns)
                return null;   // no Connected flag stored: unavailable, not zero (a zero would read as 'nobody else is failing')
            using var context = new ShardDbContext();
            var conn = context.Database.GetDbConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            var sql = new System.Text.StringBuilder(
                "SELECT COUNT(DISTINCT REPLACE(Ip, '::ffff:', '')) FROM connection_event WHERE Kind IN (@k, @t) AND AccountId IS NOT NULL AND Connected = 0 AND EventTime BETWEEN @from AND @to AND Ip IS NOT NULL");
            var exclude = new List<string>();
            var i = 0;
            foreach (var ip in StoredForms(excludeIps))
            {
                exclude.Add("@x" + i);
                AddParam(cmd, "@x" + i, ip);
                i++;
            }
            if (exclude.Count > 0)
                sql.Append($" AND Ip NOT IN ({string.Join(", ", exclude)})");
            i = 0;
            foreach (var start in serverStarts ?? Array.Empty<DateTime>())
            {
                sql.Append($" AND EventTime NOT BETWEEN @s{i}a AND @s{i}b");
                AddParam(cmd, $"@s{i}a", start - restartNear);
                AddParam(cmd, $"@s{i}b", start + restartNear);
                i++;
            }
            cmd.CommandText = sql.ToString();
            AddParam(cmd, "@k", "BadHandshake");
            AddParam(cmd, "@t", "NetworkTimeout");   // before the handshake finished (Connected = 0)
            AddParam(cmd, "@from", fromUtc);
            AddParam(cmd, "@to", toUtc);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        /// <summary>Server starts since the time, newest first: asked for on their own so a long account history can't push them out.</summary>
        public static List<DateTime> ServerStartsSince(DateTime sinceUtc)
        {
            var list = new List<DateTime>();
            using var context = new ShardDbContext();
            var conn = context.Database.GetDbConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT EventTime FROM connection_event WHERE Kind = @k AND EventTime >= @since ORDER BY EventTime DESC LIMIT 200";
            AddParam(cmd, "@k", KindServerStart);
            AddParam(cmd, "@since", sinceUtc);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(reader.GetDateTime(0));
            return list;
        }

        /// <summary>
        /// The client ports of this account's unfinished handshakes (BadHandshake, or NetworkTimeout, with Connected = 0)
        /// since the time: one entry per port, the ports that failed most recently first. Grouped in the query, so many
        /// failures on one port can't push another port out before the limit.
        /// </summary>
        public static List<int> UnfinishedHandshakePorts(uint accountId, DateTime sinceUtc, int limit = 3)
        {
            var ports = new List<int>();
            if (!hasNewColumns)
                return ports;
            using var context = new ShardDbContext();
            var conn = context.Database.GetDbConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT Port FROM connection_event
                WHERE AccountId = @acct AND EventTime >= @since AND Connected = 0 AND Port IS NOT NULL AND Kind IN (@k, @t)
                GROUP BY Port ORDER BY MAX(EventTime) DESC LIMIT @limit";
            AddParam(cmd, "@acct", accountId);
            AddParam(cmd, "@since", sinceUtc);
            AddParam(cmd, "@k", "BadHandshake");
            AddParam(cmd, "@t", "NetworkTimeout");
            AddParam(cmd, "@limit", limit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                ports.Add(Convert.ToInt32(reader.GetValue(0)));
            return ports;
        }

        /// <summary>
        /// For each of this account's connection drops in the last N days: how many OTHER accounts also dropped within
        /// CrowdWindowSeconds. Only counts come back, never who. Keyed by row Id; a drop nobody else shared is absent.
        /// </summary>
        public static Dictionary<long, int> OthersDroppedNear(uint accountId, int days)
        {
            var result = new Dictionary<long, int>();
            using var context = new ShardDbContext();
            var conn = context.Database.GetDbConnection();
            conn.Open();
            using var cmd = conn.CreateCommand();

            var kindParams = new List<string>();
            for (var i = 0; i < ConnectionDropKinds.Length; i++)
            {
                kindParams.Add("@k" + i);
                AddParam(cmd, "@k" + i, ConnectionDropKinds[i]);
            }
            var kinds = string.Join(", ", kindParams);

            cmd.CommandText = $@"SELECT a.Id, COUNT(DISTINCT b.AccountId) FROM connection_event a
                JOIN connection_event b ON b.EventTime BETWEEN a.EventTime - INTERVAL {CrowdWindowSeconds} SECOND AND a.EventTime + INTERVAL {CrowdWindowSeconds} SECOND
                    AND b.AccountId IS NOT NULL AND b.AccountId <> @acct AND b.Kind IN ({kinds})
                WHERE a.AccountId = @acct AND a.EventTime >= @since AND a.Kind IN ({kinds})
                GROUP BY a.Id";
            AddParam(cmd, "@acct", accountId);
            AddParam(cmd, "@since", DateTime.UtcNow.AddDays(-Math.Max(1, days)));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                result[Convert.ToInt64(reader.GetValue(0))] = Convert.ToInt32(reader.GetValue(1));
            return result;
        }

        private static void AddParam(DbCommand cmd, string name, object value)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = value;
            cmd.Parameters.Add(p);
        }
    }
}
