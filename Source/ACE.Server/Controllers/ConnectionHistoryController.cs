using System;
using System.Linq;

using ACE.Server.Managers;
using ACE.Server.Web.Controllers;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// The signed-in player's Connection History: why each of their connections ended, in plain words, so they can tell a
    /// problem on their side from one on the server's. See ConnectionHistory for what is recorded and who sees what.
    /// </summary>
    [Authorize]
    [Route("api/[controller]")]
    public class ConnectionHistoryController : BaseController
    {
        public sealed class EntryDto
        {
            public DateTime Time { get; set; }
            public string Kind { get; set; }
            public string Title { get; set; }
            public string Explanation { get; set; }
            /// <summary>"connection", "game", "account", "server" or "unknown": whose side it was on.</summary>
            public string Side { get; set; }
            public string Character { get; set; }
            /// <summary>Only on the player's own rows.</summary>
            public string Ip { get; set; }
            /// <summary>A failed connect before login from the visitor's current IP (no account, no names).</summary>
            public bool BeforeLogin { get; set; }
            public bool ServerWide { get; set; }
            /// <summary>What the player can do about it; may be empty.</summary>
            public string Tip { get; set; }
            /// <summary>Own connection drops only: how many other players dropped within 30 seconds (a count, never who).</summary>
            public int? OthersDropped { get; set; }
            /// <summary>Own connection drops only: what that count means, in plain words.</summary>
            public string CrowdNote { get; set; }
        }

        [HttpGet]
        public IActionResult Get([FromQuery] int days = 7)
        {
            if (!HasPortalAccess(PortalPages.ConnectionHistory))
                return Forbid();

            if (!ServerConfig.connection_history_enabled.Value)
                return Ok(new { enabled = false, yourIp = (string)null, entries = Array.Empty<EntryDto>() });

            var accountId = CurrentAccountId;
            if (accountId == null)
                return Unauthorized();

            var ip = HttpContext.Connection.RemoteIpAddress;
            var visitorIp = ip == null ? null : (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
            days = Math.Clamp(days, 1, (int)Math.Max(1, ServerConfig.connection_history_retention_days.Value));

            try
            {
                var rows = ConnectionHistory.ForAccount(accountId.Value, visitorIp, days);

                // a failed count only loses the extra line, never the page
                System.Collections.Generic.Dictionary<long, int> crowd = null;
                try { crowd = ConnectionHistory.OthersDroppedNear(accountId.Value, days); }
                catch (Exception ex) { Log.Error($"[CONNECTION HISTORY] Nearby-drop count failed: {ex.Message}"); }

                var entries = rows.Select(r =>
                {
                    var (title, explanation, side) = ConnectionHistory.Explain(r.Kind);
                    var own = r.AccountId == accountId;
                    int? others = null;
                    if (own && crowd != null && ConnectionHistory.ConnectionDropKinds.Contains(r.Kind))
                        others = crowd.TryGetValue(r.Id, out var n) ? n : 0;
                    return new EntryDto
                    {
                        Time = r.Utc,
                        Kind = r.Kind,
                        Title = title,
                        Explanation = explanation,
                        Side = SideName(side),
                        Character = own ? r.CharacterName : null,
                        Ip = own ? r.Ip : null,
                        BeforeLogin = r.AccountId == null && r.Kind != ConnectionHistory.KindServerStart,
                        ServerWide = r.Kind == ConnectionHistory.KindServerStart,
                        Tip = ConnectionHistory.Tip(r.Kind),
                        OthersDropped = others,
                        CrowdNote = others.HasValue ? ConnectionHistory.CrowdNote(others.Value) : null,
                    };
                }).ToList();

                return Ok(new { enabled = true, yourIp = visitorIp, days, entries });
            }
            catch (Exception ex)
            {
                Log.Error($"[CONNECTION HISTORY] Portal read failed: {ex.Message}");
                return StatusCode(500, new { message = "Could not read connection history." });
            }
        }

        /// <summary>
        /// The "What's going on" card: a diagnosis over the last few hours (see ConnectionDiagnosis for the rules and the
        /// guardrails), the account's live connection status, and where the browser check should send its UDP test.
        /// Read-only for players: nothing here changes a session, an account or the game. The one side effect is that a page
        /// load applies the connection_test_stun_* settings (starts or stops the answer-only STUN responder).
        /// </summary>
        [HttpGet("diagnosis")]
        public IActionResult Diagnosis()
        {
            if (!HasPortalAccess(PortalPages.ConnectionHistory))
                return Forbid();

            Network.StunResponder.Sync();
            var stunNow = Network.StunResponder.Snapshot();
            // the STUN test must reach the game server itself: when the portal is served through a proxy or CDN, set
            // connection_test_stun_host to the game server's public name or address
            var stunHost = ServerConfig.connection_test_stun_host.Value;
            var stun = new
            {
                enabled = stunNow.Running,
                host = string.IsNullOrWhiteSpace(stunHost) ? Request.Host.Host : stunHost.Trim(),
                port = stunNow.Port,
            };

            if (!ServerConfig.connection_history_enabled.Value)
                return Ok(new { enabled = false, findings = Array.Empty<object>(), status = Array.Empty<string>(), stun });

            var accountId = CurrentAccountId;
            if (accountId == null)
                return Unauthorized();

            try
            {
                var now = DateTime.UtcNow;
                var since = now - ConnectionDiagnosis.Window;
                var hours = (int)Math.Ceiling(ConnectionDiagnosis.Window.TotalHours);

                var fetched = ConnectionHistory.ForAccount(accountId.Value, null, 1, 1000);
                var rows = fetched.Where(r => r.Utc >= since).ToList();
                var ownRows = rows.Where(r => r.AccountId == accountId).ToList();

                System.Collections.Generic.Dictionary<long, int> crowd = null;
                try { crowd = ConnectionHistory.OthersDroppedNear(accountId.Value, 1); }
                catch (Exception ex) { Log.Error($"[CONNECTION HISTORY] Nearby-drop count failed: {ex.Message}"); }

                // live connections: this account's, and (without names) others from the same addresses
                var ownLive = Network.Managers.NetworkManager.FindAllByAccount(accountId.Value);
                // every own address, so none of them is ever counted as "another address"; the per-address lookups below
                // (other accounts, live sessions) use the five most recent only
                var allIps = ownLive.Where(s => s.EndPoint != null).Select(s => NormalizeIp(s.EndPoint.Address))
                    .Concat(ownRows.OrderByDescending(r => r.Utc).Where(r => !string.IsNullOrEmpty(r.Ip)).Select(r => NormalizeIp(r.Ip)))
                    .Distinct().ToList();
                var ips = allIps.Take(5).ToList();

                var otherRows = ConnectionHistory.OtherAccountsAtIps(accountId.Value, ips, since);
                var live = new System.Collections.Generic.List<ConnectionDiagnosis.LiveSession>();
                foreach (var s in ownLive)
                    live.Add(ToLive(s, true));
                foreach (var ip in ips)
                {
                    if (!System.Net.IPAddress.TryParse(ip, out var address))
                        continue;
                    foreach (var s in Network.Managers.NetworkManager.FindAllByAddress(address))
                        if (s.AccountId != accountId.Value && !ownLive.Contains(s))
                            live.Add(ToLive(s, false));
                }

                var attempts = ownRows.Where(r => r.Kind != ConnectionHistory.KindServerStart).Select(r => new ConnectionDiagnosis.Attempt
                {
                    Utc = r.Utc,
                    Kind = r.Kind,
                    Port = r.Port,
                    Connected = r.Connected,
                    Own = true,
                    EnteredWorld = r.EnteredWorld,
                    OthersDropped = crowd != null && ConnectionHistory.ConnectionDropKinds.Contains(r.Kind) ? (crowd.TryGetValue(r.Id, out var n) ? n : 0) : null,
                    Ip = NormalizeIp(r.Ip),
                }).Concat(otherRows.Select(r => new ConnectionDiagnosis.Attempt
                {
                    Utc = r.Utc,
                    Kind = r.Kind,
                    Port = r.Port,
                    Connected = r.Connected,
                    Own = false,
                    Ip = NormalizeIp(r.Ip),
                })).ToList();

                // starts from just before the window too: a restart at its edge still explains the failures that follow it
                // (asked for on its own: the capped account list above may not reach back to the restart)
                System.Collections.Generic.List<DateTime> starts;
                try { starts = ConnectionHistory.ServerStartsSince(since - ConnectionDiagnosis.RestartNear); }
                catch (Exception ex)
                {
                    Log.Error($"[CONNECTION HISTORY] Server start lookup failed: {ex.Message}");
                    starts = fetched.Where(r => r.Kind == ConnectionHistory.KindServerStart && r.Utc >= since - ConnectionDiagnosis.RestartNear)
                        .Select(r => r.Utc).ToList();
                }

                // other addresses failing the handshake while this player's did: the server-or-route check. Same failures
                // and interval as the rule uses (confirmed failures only, away from restarts); null if the count failed.
                int? otherIps = 0;
                // same upper time bound as Diagnose uses, so both pick the same burst
                var failures = ConnectionDiagnosis.QualifyingHandshakeFailures(attempts.Where(a => a.Utc >= since && a.Utc <= now.AddMinutes(1)), starts);
                if (failures != null)
                {
                    try { otherIps = ConnectionHistory.OtherIpsWithFailedHandshake(failures.First().Utc, failures.Last().Utc, allIps, starts, ConnectionDiagnosis.RestartNear); }
                    catch (Exception ex) { otherIps = null; Log.Error($"[CONNECTION HISTORY] Handshake crowd count failed: {ex.Message}"); }
                }

                var result = ConnectionDiagnosis.Diagnose(new ConnectionDiagnosis.Input
                {
                    NowUtc = now,
                    Attempts = attempts,
                    Live = live,
                    ServerStarts = starts,
                    OtherIpsWithHandshakeFailures = otherIps,
                });

                return Ok(new
                {
                    enabled = true,
                    hours,
                    yourIp = NormalizeIp(HttpContext.Connection.RemoteIpAddress),
                    gameIps = allIps,
                    status = result.Status,
                    problemCount = result.ProblemCount,
                    findings = result.Findings.Select(f => new
                    {
                        code = f.Code,
                        title = f.Title,
                        explanation = f.Explanation,
                        side = SideName(f.Side),
                        steps = f.Steps,
                        evidence = f.Evidence,
                        lastSeen = f.LastSeenUtc,
                        stillHappening = f.StillHappening,
                    }),
                    stun,
                });
            }
            catch (Exception ex)
            {
                Log.Error($"[CONNECTION HISTORY] Diagnosis failed: {ex.Message}");
                return StatusCode(500, new { message = "Could not check your connection." });
            }
        }

        private static ConnectionDiagnosis.LiveSession ToLive(Network.Session s, bool own) => new ConnectionDiagnosis.LiveSession
        {
            Own = own,
            Port = s.EndPoint?.Port ?? 0,
            Connected = s.HandshakeCompleted,
            InWorld = s.Player != null,
            Character = own ? s.Player?.Name : null,
            Ip = NormalizeIp(s.EndPoint?.Address),
            ConnectedSinceUtc = s.HandshakeCompletedUtc,
        };

        private static string NormalizeIp(System.Net.IPAddress ip) => ip == null ? null : (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();

        private static string NormalizeIp(string ip) => string.IsNullOrEmpty(ip) ? null : System.Net.IPAddress.TryParse(ip, out var a) ? NormalizeIp(a) : ip;

        private static string SideName(ConnectionHistory.Side side) => side switch
        {
            ConnectionHistory.Side.YourConnection => "connection",
            ConnectionHistory.Side.YourGame => "game",
            ConnectionHistory.Side.YourAccount => "account",
            ConnectionHistory.Side.Server => "server",
            _ => "unknown",
        };
    }
}
