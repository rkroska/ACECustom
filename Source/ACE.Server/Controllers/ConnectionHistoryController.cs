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
