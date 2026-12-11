using System;
using System.Security.Claims;
using System.Threading.Tasks;

using ACE.Server.Managers;
using ACE.Server.Web.Controllers;

using Microsoft.AspNetCore.Mvc;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// The portal's Player Reports page (owner 2026-12-11): the daily action items Claude ranks from what players wrote on
    /// Discord, the reports so far, Run now and the settings. Admin accounts only; Portal Security can't lower it.
    /// </summary>
    [ApiController]
    [Route("api/player-reports")]
    public class PlayerReportsController : BaseController
    {
        private string AccountName => User.FindFirst(ClaimTypes.Name)?.Value ?? $"account {CurrentAccountId}";

        private bool CanUsePage => HasPortalAccess(PortalPages.PlayerReports);

        [HttpGet("status")]
        public IActionResult GetStatus()
        {
            if (!CanUsePage)
                return Forbid();

            return Ok(PlayerReportManager.GetStatus());
        }

        [HttpGet]
        public Task<IActionResult> List() =>
            Run(async () => Ok(await Task.Run(() => PlayerReportManager.ListReports())));

        [HttpGet("{id:long}")]
        public Task<IActionResult> Get(long id) =>
            Run(async () =>
            {
                var report = await Task.Run(() => PlayerReportManager.GetReport(id));
                if (report == null)
                    return NotFound(new { message = "That report isn't kept any more." });

                return Ok(report);
            });

        [HttpPost("run")]
        public Task<IActionResult> RunNow() =>
            Run(() => Task.FromResult<IActionResult>(Ok(PlayerReportManager.Start(AccountName))));

        [HttpPut("settings")]
        public Task<IActionResult> SaveSettings([FromBody] PlayerReportSettingsDto settings) =>
            Run(async () => Ok(await PlayerReportManager.SaveSettingsAsync(settings, AccountName)));

        /// <summary>Checks access, then answers a PlayerReportsException with its message (409 when a report is being made).</summary>
        private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
        {
            if (!CanUsePage)
                return Forbid();

            try
            {
                return await action();
            }
            catch (PlayerReportsException ex)
            {
                if (ex.Busy)
                    return Conflict(new { message = ex.Message });

                return BadRequest(new { message = ex.Message });
            }
            catch (Exception ex)
            {
                Log.Error("[PlayerReports] Portal request failed", ex);
                return StatusCode(500, new { message = $"Something went wrong: {ex.GetBaseException().Message}" });
            }
        }
    }
}
