using System;
using System.Linq;

using ACE.Common;
using ACE.Server.Managers;
using ACE.Server.Web.Controllers;

using log4net;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// The downloadable connection check. Signed-in players get a one-time link and read their own report; the program
    /// itself is signed out and holds only that link. Nothing here changes accounts, sessions or the game.
    /// </summary>
    [Authorize]
    [Route("api/[controller]")]
    public class ConnectionCheckController : BaseController
    {
        private static readonly ILog Log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly ConnectionCheckStore Store = ConnectionCheckStore.Instance;

        public sealed class ReportDto
        {
            public string Token { get; set; }
            public string Report { get; set; }
        }

        private static bool Enabled => ServerConfig.connection_check_enabled.Value && ServerConfig.connection_history_enabled.Value;

        private static byte[] Program()
        {
            var bytes = ConnectionCheckStore.LoadProgram(ServerConfig.connection_check_exe_path.Value,
                ServerConfig.connection_check_exe_sha256.Value, out var problem);
            if (bytes == null)
                Log.Warn($"[CONNECTION CHECK] No download offered: {problem}.");
            return bytes;
        }

        [HttpGet("status")]
        public IActionResult Status()
        {
            if (!HasPortalAccess(PortalPages.ConnectionHistory))
                return Forbid();
            var accountId = CurrentAccountId;
            if (accountId == null)
                return Unauthorized();

            var available = Enabled && Program() != null;
            return Ok(new
            {
                available,
                sha256 = available ? ServerConfig.connection_check_exe_sha256.Value.Trim().ToLowerInvariant() : null,
                report = Enabled ? Store.ReportFor(accountId.Value, DateTime.UtcNow) : null,
            });
        }

        [HttpPost("link")]
        public IActionResult Link()
        {
            if (!HasPortalAccess(PortalPages.ConnectionHistory))
                return Forbid();
            var accountId = CurrentAccountId;
            if (accountId == null)
                return Unauthorized();
            if (!Enabled || Program() == null)
                return NotFound(new { message = "The connection check isn't available right now." });

            var token = Store.Issue(accountId.Value, DateTime.UtcNow);
            if (token == null)
                return StatusCode(429, new { message = "Too many downloads. Wait a few minutes and try again." });
            return Ok(new { download = $"/api/connectioncheck/download?token={token}" });
        }

        [AllowAnonymous]
        [HttpGet("download")]
        public IActionResult Download([FromQuery] string token)
        {
            // the link is checked before the program is loaded (a mismatched file is re-read and hashed on every try), and
            // counted only once there is a program to send
            var bytes = Enabled && Store.CanDownload(token, DateTime.UtcNow) ? Program() : null;
            if (bytes == null || !Store.TryDownload(token, DateTime.UtcNow))
                return NotFound("This download link has expired. Get a new one from your Connection History page.");
            Response.Headers["Cache-Control"] = "no-store";
            return File(bytes, "application/octet-stream", $"LeaftideCheck-{token}.exe");
        }

        [AllowAnonymous]
        [HttpGet("plan")]
        public IActionResult Plan([FromQuery] string token)
        {
            if (!Enabled)
                return NotFound();
            var now = DateTime.UtcNow;
            var accountId = Store.Owner(token, now);
            if (accountId == null)
                return NotFound();

            var historyPorts = Array.Empty<int>();
            try
            {
                // filtered in the query (newest first), so newer unrelated rows can't hide an older failed port; the same
                // "handshake didn't finish" definition the diagnosis uses
                historyPorts = ConnectionHistory.UnfinishedHandshakes(accountId.Value, now - TimeSpan.FromHours(24))
                    .Where(r => ConnectionDiagnosis.IsUnfinishedHandshake(r.Kind, r.Connected) && r.Port.HasValue)
                    .Select(r => r.Port.Value).Distinct().Take(3).ToArray();
            }
            catch (Exception ex) { Log.Error($"[CONNECTION CHECK] Failed-port lookup failed: {ex.Message}"); }

            // the same "game server's public name" setting the browser test uses
            var host = ServerConfig.connection_test_stun_host.Value;
            return Ok(new
            {
                gameHost = string.IsNullOrWhiteSpace(host) ? Request.Host.Host : host.Trim(),
                gamePort = (int)ConfigManager.Config.Server.Network.Port,
                historyPorts,
            });
        }

        [AllowAnonymous]
        [HttpPost("report")]
        [RequestSizeLimit(64 * 1024)]
        public IActionResult Report([FromBody] ReportDto dto)
        {
            if (!Enabled || dto == null || !Store.TrySubmit(dto.Token, dto.Report, DateTime.UtcNow))
                return NotFound();
            return Ok();
        }
    }
}
