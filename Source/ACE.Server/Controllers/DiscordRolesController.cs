using System;
using System.Security.Claims;
using System.Threading.Tasks;

using ACE.Server.Managers;
using ACE.Server.Web.Controllers;

using Microsoft.AspNetCore.Mvc;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// The portal's Discord Roles page (owner 2026-12-02): the Event role, moving people between the active Dev roles and the
    /// Retired Dev role, and giving or taking any role. Admin accounts only, and of those only the accounts owning a character
    /// in discord_roles_admin_characters (DiscordRolesAccess); Portal Security can't lower it.
    /// </summary>
    [ApiController]
    [Route("api/discord-roles")]
    public class DiscordRolesController : BaseController
    {
        private string AccountName => User.FindFirst(ClaimTypes.Name)?.Value ?? $"account {CurrentAccountId}";

        private bool CanUsePage =>
            HasPortalAccess(PortalPages.DiscordRoles) && DiscordRolesAccess.IsAllowed(CurrentAccountId, CurrentAccessLevel);

        [HttpGet("status")]
        public IActionResult GetStatus()
        {
            if (!CanUsePage)
                return Forbid();

            return Ok(DiscordRoleManager.GetStatus());
        }

        [HttpPut("settings")]
        public Task<IActionResult> SaveSettings([FromBody] DiscordRoleSettingsDto settings) =>
            Run(async () => Ok(await DiscordRoleManager.SaveSettingsAsync(settings, AccountName)));

        [HttpPost("event-command")]
        public Task<IActionResult> RegisterEventCommand() =>
            Run(async () =>
            {
                await DiscordRoleManager.SyncEventCommandAsync();
                return Ok(DiscordRoleManager.GetStatus());
            });

        [HttpGet("roster")]
        public Task<IActionResult> GetRoster() =>
            Run(async () => Ok(await DiscordRoleManager.GetRosterAsync()));

        [HttpGet("members/search")]
        public Task<IActionResult> SearchMembers([FromQuery] string q) =>
            Run(async () => Ok(await DiscordRoleManager.SearchMembersAsync(q)));

        [HttpPost("preview")]
        public Task<IActionResult> Preview([FromBody] DiscordRoleChangeRequest request) =>
            Run(async () => Ok(await DiscordRoleManager.PreviewAsync(request)));

        [HttpPost("jobs")]
        public Task<IActionResult> StartJob([FromBody] DiscordRoleChangeRequest request) =>
            Run(() => Task.FromResult<IActionResult>(Ok(DiscordRoleManager.StartJob(request, AccountName))));

        [HttpGet("jobs/{id}")]
        public IActionResult GetJob(string id)
        {
            if (!CanUsePage)
                return Forbid();

            var job = DiscordRoleManager.GetJob(id);
            if (job == null)
                return NotFound(new { message = "That change isn't known any more (the server restarted, or it's old)." });

            return Ok(job);
        }

        [HttpPost("event-panel")]
        public Task<IActionResult> PostEventPanel([FromBody] DiscordEventPanelRequest request) =>
            Run(async () => Ok(await DiscordRoleManager.PostEventPanelAsync(request, AccountName)));

        /// <summary>Checks access, then answers a DiscordRolesException with its message (409 when a change is already running).</summary>
        private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
        {
            if (!CanUsePage)
                return Forbid();

            try
            {
                return await action();
            }
            catch (DiscordRolesException ex)
            {
                if (ex.Busy)
                    return Conflict(new { message = ex.Message });

                return BadRequest(new { message = ex.Message });
            }
            catch (Exception ex)
            {
                Log.Error("[DiscordRoles] Portal request failed", ex);
                return StatusCode(500, new { message = $"Something went wrong talking to Discord: {ex.Message}" });
            }
        }
    }
}
