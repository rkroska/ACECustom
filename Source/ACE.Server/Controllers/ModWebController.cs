using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using ACE.Server.Web;
using ACE.Server.Web.Controllers;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;

namespace ACE.Server.Controllers
{
    /// <summary>
    /// Mod pages and API calls (see <see cref="ModWeb"/>): the menu entries, each mod's files at /mods/&lt;mod&gt;/ and
    /// its API calls at /api/mods/&lt;mod&gt;/&lt;route&gt;. Open to guests; each registration says what login it needs.
    /// </summary>
    [ApiController]
    public class ModWebController : BaseController
    {
        private const int MaxBodyBytes = 1024 * 1024;
        private static readonly FileExtensionContentTypeProvider ContentTypes = new FileExtensionContentTypeProvider();

        /// <summary>Menu entries from mods that this caller may see, listed where the menu layout puts them.</summary>
        [AllowAnonymous]
        [HttpGet("/api/mods/pages")]
        public IActionResult Pages() => Ok(ModMenuLayoutStore.Instance.Current().Layout.Apply(ModWeb.PagesFor(Caller())));

        /// <summary>A file from the mod's folder.</summary>
        [AllowAnonymous]
        [HttpGet("/mods/{mod}/{**path}")]
        public IActionResult ServeFile(string mod, string path)
        {
            // /mods/<mod> without the slash: send the browser to the folder, so the page's relative links work.
            // Checked on the request path because routing treats /mods/<mod> and /mods/<mod>/ as the same route.
            if (string.IsNullOrEmpty(path) && Request.Path.Value?.EndsWith('/') != true)
                return Redirect($"/mods/{Uri.EscapeDataString(mod)}/" + Request.QueryString);

            var entry = ModWeb.FindFiles(mod);
            if (entry == null)
                return NotFound();
            // Before looking for the file: otherwise 401 against 404 tells a guest which files a closed folder has.
            if (!ModWeb.Allowed(entry.MinAccess, Caller()))
                return Caller().HasValue ? Forbid() : Unauthorized();
            var file = ModWeb.ResolveInside(entry.Folder, path);
            if (file == null)
                return NotFound();

            // The same for a folder inside it: without the slash, its index.html's relative links would resolve one
            // level up.
            if (Request.Path.Value?.EndsWith('/') != true && ModWeb.IsFolder(entry, path))
                return Redirect(Request.PathBase.Add(Request.Path).ToUriComponent() + "/" + Request.QueryString);

            if (!ContentTypes.TryGetContentType(file, out var type))
                type = "application/octet-stream";
            // Mods rewrite their data files while the server runs: make browsers ask every time.
            // Files behind a login are not for shared caches.
            Response.Headers.CacheControl = entry.MinAccess.HasValue ? "private, no-cache" : "no-cache";
            // A data file can hold player text: the browser must not guess it is a page on the portal's own origin.
            Response.Headers.XContentTypeOptions = "nosniff";
            return PhysicalFile(file, type, enableRangeProcessing: false);
        }

        /// <summary>A mod's API call.</summary>
        [AllowAnonymous]
        // The method list only has to cover what a mod may register; the registration decides what a call answers.
        [AcceptVerbs("GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")]
        [Route("/api/mods/{mod}/{**route}")]
        public async Task<IActionResult> Api(string mod, string route)
        {
            var api = ModWeb.FindApi(mod, route);
            if (api == null)
                return NotFound(new { message = "No such mod call." });
            if (!api.Methods.Contains(Request.Method))
                return StatusCode(405, new { message = $"Use {string.Join(" or ", api.Methods)}." });
            var caller = Caller();
            if (!ModWeb.Allowed(api.MinAccess, caller))
                return caller.HasValue ? StatusCode(403, new { message = "Your login cannot use this." }) : Unauthorized(new { message = "Sign in first." });

            var body = "";
            if (Request.ContentLength is > MaxBodyBytes)
                return StatusCode(413, new { message = "Too large." });
            if (!HttpMethods.IsGet(Request.Method))
            {
                // The limit is in bytes, so count the raw stream: a chunked body has no ContentLength to check.
                var buffer = new byte[MaxBodyBytes + 1];
                var read = await Request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false);
                if (read > MaxBodyBytes)
                    return StatusCode(413, new { message = "Too large." });
                using var reader = new StreamReader(new MemoryStream(buffer, 0, read), Encoding.UTF8);
                body = await reader.ReadToEndAsync();
            }

            var request = new ModWebRequest
            {
                Method = Request.Method.ToUpperInvariant(),
                Route = api.Route,
                Query = Request.Query.ToDictionary(q => q.Key, q => q.Value.ToString(), StringComparer.OrdinalIgnoreCase),
                Body = body,
                SignedIn = caller.HasValue,
                AccountId = CurrentAccountId,
                AccountName = caller.HasValue ? User.Identity?.Name : null,
                AccessLevel = caller ?? ACE.Entity.Enum.AccessLevel.Player,
            };

            ModWebResponse response;
            try
            {
                response = api.Handler(request) ?? ModWebResponse.NotFound();
            }
            catch (Exception ex)
            {
                Log.Error($"[MOD WEB] {api.Mod} {request.Method} /api/mods/{api.Mod}/{api.Route} failed", ex);
                return StatusCode(500, new { message = "The mod failed to answer." });
            }

            return new ModResult(response);
        }

        /// <summary>The caller's access level, or null when not signed in.</summary>
        private ACE.Entity.Enum.AccessLevel? Caller() =>
            User?.Identity?.IsAuthenticated == true ? CurrentAccessLevel : null;
    }

    /// <summary>Writes a mod's answer as it is: status, content type, bytes.</summary>
    internal sealed class ModResult : IActionResult
    {
        private readonly ModWebResponse response;

        public ModResult(ModWebResponse response) => this.response = response;

        public async Task ExecuteResultAsync(ActionContext context)
        {
            var http = context.HttpContext.Response;
            http.StatusCode = response.Status;
            http.ContentType = response.ContentType ?? "application/octet-stream";
            http.Headers.CacheControl = "no-store";
            if (response.Body is { Length: > 0 })
                await http.Body.WriteAsync(response.Body);
        }
    }
}
