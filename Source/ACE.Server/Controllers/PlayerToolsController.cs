using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Managers;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACE.Server.Web.Controllers
{
    /// <summary>The new order of the tools on Manage Player Tools, first = top of the page.</summary>
    public sealed class PlayerToolOrder
    {
        public List<string> Ids { get; set; } = new List<string>();
        /// <summary>The revision the page showed for each tool, so an order made from an old list is refused.</summary>
        public Dictionary<string, int> Revisions { get; set; }
    }

    /// <summary>
    /// The portal's Player Tools page (#/tools): the tools a caller may see, each page tool's own page at
    /// /player-tools/&lt;id&gt;, and Manage Player Tools (#/tools/manage) for the admins Portal Security lets in.
    /// </summary>
    [ApiController]
    public class PlayerToolsController : BaseController
    {
        /// <summary>A page is at most 2 MB of text, which JSON escapes can make larger.</summary>
        private const long MaxRequestBytes = 8 * 1024 * 1024;

        private const string TryAgainMessage = "The tools cannot be listed right now. Try again in a minute.";

        /// <summary>A page that cannot be shown for now (storage): 500, because the portal reads a 503 as "portal off".</summary>
        private static ContentResult TryAgainPage() =>
            new ContentResult { StatusCode = 500, ContentType = "text/plain; charset=utf-8", Content = "This tool cannot be shown right now. Try again in a minute." };

        /// <summary>The tools this caller may see, in page order, and whether they may manage them.</summary>
        [AllowAnonymous]
        [HttpGet("/api/player-tools")]
        public IActionResult List()
        {
            var caller = Caller();
            var (tools, available) = PlayerToolStore.Instance.Tools();
            // Until the saved rows are read (again) the list could miss the added tools, or show tools as they were before
            // a save that may have been kept: say so rather than pass it off as current.
            if (!available)
                return StatusCode(500, new { message = TryAgainMessage }); // not 503: the portal reads that as "portal off"
            var visible = PlayerTools.VisibleTo(tools, caller);
            return Ok(new
            {
                tools = visible.Select(PublicView).ToList(),
                categories = PlayerTools.Categories(visible),
                canManage = CanManage(),
            });
        }

        /// <summary>A page tool's page (built in, or uploaded by an admin), framed by the portal or opened on its own.</summary>
        [AllowAnonymous]
        [HttpGet("/player-tools/{id}")]
        public IActionResult Page(string id)
        {
            var caller = Caller();
            var manager = CanManage();
            var (tools, available) = PlayerToolStore.Instance.Tools();
            // Who may open a page (its level, hidden, trusted) is saved with the rows, a built-in page's too. While they are
            // not known to be the stored ones, that could be out of date and an uploaded page could be missing from the
            // list (so a missing id proves nothing): every page waits.
            if (!available)
                return TryAgainPage();
            var tool = tools.FirstOrDefault(t => t.Kind == PlayerToolKind.Page && string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
            // A hidden tool is gone for players; the people who manage tools can still open it to check it.
            if (tool == null || (tool.Hidden && !manager))
                return NotFound();
            if (!ModWeb.Allowed(tool.MinAccess, caller) && !manager)
                return caller.HasValue ? Forbid() : Unauthorized();
            // The page of exactly the version whose access was just checked: a save in between gives none. A page that
            // could not be read (storage failed) may well exist: try again, not 404.
            var unavailable = false;
            var html = tool.Source == PlayerToolSource.BuiltIn ? PlayerTools.BuiltInHtml(tool.Id) : PlayerToolStore.Instance.Html(tool.Id, tool.Revision, out unavailable);
            if (html == null)
                return unavailable ? TryAgainPage() : NotFound();

            Response.Headers.CacheControl = tool.MinAccess.HasValue || tool.Hidden ? "private, no-cache" : "no-cache";
            Response.Headers.XContentTypeOptions = "nosniff";
            // Only the portal may frame it. An upload an admin did not mark trusted runs in a sandbox: it gets an origin of
            // its own, so it never has the portal login, the portal's cookies or its browser storage.
            Response.Headers.ContentSecurityPolicy = tool.Sandboxed
                ? "sandbox allow-scripts allow-forms allow-popups allow-modals allow-downloads; frame-ancestors 'self'"
                : "frame-ancestors 'self'";
            return Content(html, "text/html; charset=utf-8");
        }

        /// <summary>Every tool, hidden ones too, with what the admin changed and what the tool comes with.</summary>
        [HttpGet("/api/player-tools/admin")]
        public IActionResult AdminList()
        {
            if (!CanManage())
                return Forbid();
            var (saved, available) = PlayerToolStore.Instance.Current();
            if (!available)
                return StatusCode(500, new { message = "The saved tools cannot be read. Check the server log, then try again in a minute." });
            return Ok(AdminView(saved));
        }

        /// <summary>Adds a tool: an uploaded HTML page, or a link.</summary>
        [HttpPost("/api/player-tools/admin")]
        [RequestSizeLimit(MaxRequestBytes)]
        public IActionResult Add([FromBody] PlayerToolChange change)
        {
            if (!CanManage())
                return Forbid();
            if (change == null)
                return BadRequest(new { message = "No tool given." });
            return Answer(PlayerToolStore.Instance.Save(null, change, true, Who(), MayTrust(), out var error), error);
        }

        /// <summary>Saves a change to a tool: the whole setup of an added tool, or changes to a built-in or mod tool.</summary>
        [HttpPut("/api/player-tools/admin/{id}")]
        [RequestSizeLimit(MaxRequestBytes)]
        public IActionResult Update(string id, [FromBody] PlayerToolChange change)
        {
            if (!CanManage())
                return Forbid();
            if (change == null)
                return BadRequest(new { message = "No change given." });
            // Someone else may keep an Admin's trusted page as it is; only an Admin trusts new or changed HTML. The store
            // decides that against the record it replaces.
            return Answer(PlayerToolStore.Instance.Save(id, change, false, Who(), MayTrust(), out var error), error);
        }

        /// <summary>Deletes a tool an admin added, or resets a built-in or mod tool to how it comes.</summary>
        [HttpDelete("/api/player-tools/admin/{id}")]
        public IActionResult Delete(string id, [FromQuery] int revision)
        {
            if (!CanManage())
                return Forbid();
            return Answer(PlayerToolStore.Instance.Delete(id, revision, Who(), out var error), error);
        }

        /// <summary>Puts the tools in a new order.</summary>
        [HttpPut("/api/player-tools/admin/order")]
        public IActionResult Reorder([FromBody] PlayerToolOrder order)
        {
            if (!CanManage())
                return Forbid();
            return Answer(PlayerToolStore.Instance.Reorder(order?.Ids, order?.Revisions, Who(), out var error), error);
        }

        // ------------------------------------------------------------------

        private IActionResult Answer(PlayerToolSaveResult result, string error)
        {
            switch (result)
            {
                case PlayerToolSaveResult.Invalid:
                    return BadRequest(new { message = error });
                case PlayerToolSaveResult.Stale:
                    return Conflict(new { message = error });
                case PlayerToolSaveResult.NotFound:
                    return NotFound(new { message = error });
                case PlayerToolSaveResult.Forbidden:
                    return StatusCode(403, new { message = error });
                case PlayerToolSaveResult.Unavailable:
                    return StatusCode(500, new { message = error }); // not 503: the portal reads that as "portal off"
            }
            var (saved, _) = PlayerToolStore.Instance.Current();
            return Ok(AdminView(saved));
        }

        /// <summary>Only an Admin account can let an uploaded page run with the portal login.</summary>
        private bool MayTrust() => Caller() == AccessLevel.Admin;

        /// <summary>The caller's access level, or null when not signed in.</summary>
        private AccessLevel? Caller() => User?.Identity?.IsAuthenticated == true ? CurrentAccessLevel : null;

        private bool CanManage() => Caller().HasValue && HasPortalAccess(PortalPages.PlayerToolsAdmin);

        private string Who() => User.Identity?.Name ?? $"account {CurrentAccountId}";

        private static object PublicView(PlayerTool t) => new
        {
            id = t.Id,
            title = t.Title,
            description = t.Description,
            category = t.Category,
            icon = t.Icon,
            kind = t.Kind,
            url = t.Url,
            newTab = t.NewTab,
            sandboxed = t.Sandboxed,
            minAccess = t.MinAccess.HasValue ? (int?)t.MinAccess.Value : null,
            source = t.Source,
            mod = t.Mod,
            featured = t.Featured,
        };

        private object AdminView(List<PlayerToolRecord> saved)
        {
            var rows = saved.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);
            var modTools = ModWeb.AllTools();
            var tools = PlayerTools.Merge(saved, modTools);
            var listed = new HashSet<string>(tools.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
            return new
            {
                tools = tools.Select(t =>
                {
                    rows.TryGetValue(t.Id, out var row);
                    var builtIn = PlayerTools.FindBuiltIn(t.Id);
                    var mod = t.Source == PlayerToolSource.Mod
                        ? modTools.FirstOrDefault(m => string.Equals(PlayerTools.ModToolId(m.Mod, m.Key), t.Id, StringComparison.OrdinalIgnoreCase))
                        : null;
                    var added = t.Source == PlayerToolSource.Admin;
                    return new
                    {
                        id = t.Id,
                        title = t.Title,
                        description = t.Description,
                        category = t.Category,
                        icon = t.Icon,
                        kind = t.Kind,
                        url = t.Url,
                        newTab = t.NewTab,
                        sandboxed = t.Sandboxed,
                        minAccess = PlayerTools.FromLevel(t.MinAccess),
                        source = t.Source,
                        mod = t.Mod,
                        order = t.Order,
                        hidden = t.Hidden,
                        featured = t.Featured,
                        customized = t.Customized,
                        revision = row?.Revision ?? 0,
                        updatedAt = row?.UpdatedAt,
                        updatedBy = row?.UpdatedBy,
                        fileName = added ? row?.FileName : null,
                        fileSize = added ? row?.HtmlSize ?? 0 : 0,
                        // The link as saved, even one that no longer passes the check (the tool is then hidden).
                        link = added && row?.Settings?.Kind == PlayerToolKind.Link ? row.Settings.Url : null,
                        // What a built-in or mod tool comes with: Reset goes back to it.
                        own = builtIn != null
                            ? Own(builtIn.Title, builtIn.Description, builtIn.Category, builtIn.Icon, builtIn.MinAccess, builtIn.Order)
                            : mod != null ? Own(mod.Title, mod.Description, mod.Category, mod.Icon, mod.MinAccess, mod.Order) : null,
                    };
                }).ToList(),
                // Changes kept for mod tools whose mod is not running: they apply again when it is back.
                notLoaded = saved.Where(r => r.Settings?.Added != true && PlayerTools.HasChanges(r.Settings) && !listed.Contains(r.Id))
                    .Select(r => new { id = r.Id, revision = r.Revision, updatedAt = r.UpdatedAt, updatedBy = r.UpdatedBy }).ToList(),
                categories = PlayerTools.Categories(tools),
                maxHtmlBytes = PlayerTools.MaxHtmlBytes,
                canTrust = CurrentAccessLevel == AccessLevel.Admin,
            };
        }

        private static object Own(string title, string description, string category, string icon, AccessLevel? minAccess, int order) => new
        {
            title,
            description = description ?? "",
            category = PlayerTools.FitCategory(category),
            icon,
            minAccess = PlayerTools.FromLevel(minAccess),
            order,
        };
    }
}
