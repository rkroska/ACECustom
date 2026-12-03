using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Web;
using ACE.Server.Web.Controllers;

using Microsoft.AspNetCore.Mvc;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// The portal's Menu Layout page: where mod menu entries are listed. Admins only, and fixed there: it is not one of
    /// the pages whose level Portal Security can change.
    /// </summary>
    [ApiController]
    [Route("api/mod-menu-layout")]
    public class ModMenuLayoutController : BaseController
    {
        [HttpGet]
        public IActionResult Get()
        {
            if (CurrentAccessLevel != AccessLevel.Admin)
                return Forbid();

            var (layout, revision, available) = ModMenuLayoutStore.Instance.Current();
            if (!available)
                return StatusCode(500, new { message = "The saved layout cannot be read. Check the server log, then try again in a minute." });
            return Ok(View(layout, revision));
        }

        [HttpPut]
        public IActionResult Put([FromBody] ModMenuLayoutChange change)
        {
            if (CurrentAccessLevel != AccessLevel.Admin)
                return Forbid();
            if (change == null)
                return BadRequest(new { message = "No change given." });

            var store = ModMenuLayoutStore.Instance;
            var result = store.Save(change, User.Identity?.Name ?? $"account {CurrentAccountId}", out var error);
            switch (result)
            {
                case ModMenuSaveResult.Invalid:
                    return BadRequest(new { message = error });
                case ModMenuSaveResult.Stale:
                    return Conflict(new { message = error });
                case ModMenuSaveResult.Unavailable:
                    return StatusCode(500, new { message = error }); // not 503: the portal reads that as "portal off"
            }
            var (layout, revision, _) = store.Current();
            return Ok(View(layout, revision));
        }

        /// <summary>
        /// Every loaded mod page with where its mod put it and where the admin put it, plus the saved heading orders.
        /// </summary>
        private static object View(ModMenuLayout layout, int revision)
        {
            // An Admin may see every page.
            var registered = ModWeb.PagesFor(AccessLevel.Admin);
            var defaults = registered.ToDictionary(ModMenuLayout.PageId);
            return new
            {
                revision,
                playerHeadings = layout.PlayerHeadings,
                adminHeadings = layout.AdminHeadings,
                notLoaded = layout.Pages.Keys.Count(id => !defaults.ContainsKey(id.ToLowerInvariant())),
                pages = layout.Apply(registered).Select(entry =>
                {
                    var id = $"{entry.Mod}/{entry.Key}";
                    layout.Pages.TryGetValue(id, out var placed);
                    return new
                    {
                        id,
                        title = entry.Title,
                        icon = entry.Icon,
                        minAccess = entry.MinAccess.HasValue ? (int?)entry.MinAccess.Value : null,
                        modOrder = entry.Order,
                        modHeading = defaults[id].Section ?? ModMenuLayout.DefaultHeading,
                        area = entry.Area,
                        heading = entry.Section,
                        placedOrder = placed?.Order,
                    };
                }).ToList(),
            };
        }
    }
}
