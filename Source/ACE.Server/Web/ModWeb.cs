using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using ACE.Entity.Enum;

namespace ACE.Server.Web
{
    /// <summary>
    /// Lets server mods add their own pages and API calls to the web portal, with no portal code per mod.
    ///
    /// A mod can:
    /// <list type="bullet">
    /// <item><see cref="RegisterFiles"/>: serve a folder of its own (html, js, css, json, images) at <c>/mods/&lt;mod&gt;/</c>.</item>
    /// <item><see cref="RegisterPage"/>: add an entry to the portal menu that opens one of those files inside the portal.</item>
    /// <item><see cref="RegisterApi"/>: answer requests at <c>/api/mods/&lt;mod&gt;/&lt;route&gt;</c>, with the caller's
    /// portal login (account, access level) handed in. Pages shown inside the portal send the login cookie, so a page's
    /// own fetch() calls are signed in.</item>
    /// <item><see cref="RegisterTool"/>: add one of those files to the portal's Player Tools page.</item>
    /// </list>
    /// Everything a mod registered goes with <see cref="Unregister"/>, which a mod calls when it stops (hot reload).
    /// All methods are thread-safe; handlers run on web request threads, not the world thread.
    /// </summary>
    public static class ModWeb
    {
        private static readonly log4net.ILog log = log4net.LogManager.GetLogger(typeof(ModWeb));

        /// <summary>Mod names in addresses: lower case letters, digits and dashes.</summary>
        public static readonly Regex NamePattern = new Regex("^[a-z0-9][a-z0-9-]{0,47}$", RegexOptions.Compiled);

        /// <summary>Names the portal itself uses under /api/mods.</summary>
        private static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "pages" };

        private static readonly ConcurrentDictionary<string, ModFiles> files = new ConcurrentDictionary<string, ModFiles>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, ModWebPage> pages = new ConcurrentDictionary<string, ModWebPage>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, ModApi> apis = new ConcurrentDictionary<string, ModApi>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, ModWebTool> tools = new ConcurrentDictionary<string, ModWebTool>(StringComparer.OrdinalIgnoreCase);

        internal sealed class ModFiles
        {
            public string Mod = "";
            public string Folder = "";
            public AccessLevel? MinAccess;
        }

        internal sealed class ModApi
        {
            public string Mod = "";
            public string Route = "";
            public Func<ModWebRequest, ModWebResponse> Handler = _ => ModWebResponse.NotFound();
            public AccessLevel? MinAccess;
            public HashSet<string> Methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Serves <paramref name="folder"/> at <c>/mods/&lt;mod&gt;/</c> (index.html for the folder itself). Files are read
        /// from disk on each request, so a mod can rewrite them (data files) while the server runs.
        /// <paramref name="minAccess"/> null = anyone, signed in or not; otherwise the portal login must have at least that level.
        /// </summary>
        public static string RegisterFiles(string mod, string folder, AccessLevel? minAccess = null)
        {
            mod = CheckName(mod);
            if (string.IsNullOrWhiteSpace(folder))
                throw new ArgumentException("A folder is required.", nameof(folder));

            files[mod] = new ModFiles { Mod = mod, Folder = Path.GetFullPath(folder), MinAccess = minAccess };
            log.Info($"[MOD WEB] {mod}: files at /mods/{mod}/ from {folder}" + (minAccess.HasValue ? $" (login {minAccess} or higher)" : ""));
            return $"/mods/{mod}/";
        }

        /// <summary>
        /// Adds a portal menu entry under <paramref name="section"/> (null = the mods' own "Community" group). It opens
        /// <c>/mods/&lt;mod&gt;/&lt;path&gt;</c> inside the portal at <c>#/mod/&lt;mod&gt;/&lt;key&gt;</c>.
        /// <paramref name="minAccess"/> null = anyone, including guests who are not signed in. <paramref name="icon"/> is a
        /// name from the portal's small icon set (see ModPageIcons in the portal); unknown names get a puzzle piece.
        /// Lower <paramref name="order"/> comes first.
        /// </summary>
        public static void RegisterPage(string mod, string key, string title, string path = "", string section = null,
            string icon = null, AccessLevel? minAccess = null, int order = 0)
        {
            mod = CheckName(mod);
            key = CheckName(key);
            if (string.IsNullOrWhiteSpace(title))
                throw new ArgumentException("A title is required.", nameof(title));
            path = (path ?? "").Replace('\\', '/').TrimStart('/');
            if (path.Contains("..") || path.Contains("://"))
                throw new ArgumentException("The path must be a file inside the mod's folder.", nameof(path));

            pages[$"{mod}/{key}"] = new ModWebPage
            {
                Mod = mod,
                Key = key,
                Title = title.Trim(),
                Url = $"/mods/{mod}/{path}",
                Section = ModMenuLayout.FitHeading(section),
                Icon = icon,
                MinAccess = minAccess,
                Order = order,
            };
            log.Info($"[MOD WEB] {mod}: page '{title}' -> /mods/{mod}/{path}");
        }

        /// <summary>
        /// Adds a tool to the portal's Player Tools page (#/tools). It opens <c>/mods/&lt;mod&gt;/&lt;path&gt;</c> inside
        /// the portal at <c>#/tools/&lt;mod&gt;.&lt;key&gt;</c>, so register the folder with <see cref="RegisterFiles"/> too.
        /// <paramref name="path"/> is a file inside the folder (its names are URL-encoded for the link).
        /// <paramref name="description"/> is the line under the title (at most 400 characters); <paramref name="category"/>
        /// the heading it is listed under (null = "General"); <paramref name="icon"/> a name from the portal's icon set.
        /// <paramref name="minAccess"/> null = anyone, including guests; it only decides who sees the entry, like a page's:
        /// the files keep their own level from RegisterFiles. Lower <paramref name="order"/> comes first (the built-in tools
        /// start at 10). An admin can rename, move, hide or re-level the entry on Manage Player Tools.
        /// </summary>
        public static void RegisterTool(string mod, string key, string title, string description = null, string path = "",
            string category = null, string icon = null, AccessLevel? minAccess = null, int order = 0)
        {
            mod = CheckName(mod);
            key = CheckName(key);
            if (string.IsNullOrWhiteSpace(title))
                throw new ArgumentException("A title is required.", nameof(title));
            path = (path ?? "").Replace('\\', '/').TrimStart('/');
            if (path.Contains(".."))
                throw new ArgumentException("The path must be a file inside the mod's folder.", nameof(path));
            // What ResolveInside refuses when the link is opened (a colon, which also rules out "https://"): the tool
            // would only ever open a 404.
            if (path.Contains(':') || path.Contains('\0'))
                throw new ArgumentException("The mod's file route cannot open a name with ':' or a NUL in it. Rename the file.", nameof(path));

            tools[$"{mod}/{key}"] = new ModWebTool
            {
                Mod = mod,
                Key = key,
                Title = PlayerTools.FitLine(title, PlayerTools.MaxTitleLength),
                Description = PlayerTools.FitLine(description, PlayerTools.MaxDescriptionLength),
                // Each name is encoded, so a file called "notes#1.html" is asked for as a file, not a fragment.
                Url = $"/mods/{mod}/" + string.Join("/", path.Split('/').Select(part => Uri.EscapeDataString(part))),
                Category = PlayerTools.FitCategory(category),
                Icon = PlayerTools.FitIcon(icon),
                MinAccess = minAccess,
                Order = Math.Clamp(order, 0, PlayerTools.MaxOrder),
            };
            log.Info($"[MOD WEB] {mod}: player tool '{title}' -> /mods/{mod}/{path}");
        }

        /// <summary>
        /// Answers <c>/api/mods/&lt;mod&gt;/&lt;route&gt;</c> (route "" = the mod's root; a route can have slashes, e.g.
        /// "signups/list"). <paramref name="methods"/> empty = GET only. <paramref name="minAccess"/> null = anyone; a level
        /// means signed in with at least that level (AccessLevel.Player = any signed-in player).
        /// The handler gets the request and the caller's login, and must be quick and thread-safe: hand game changes to
        /// the world thread (WorldManager.ActionQueue) instead of touching objects from the request thread.
        /// </summary>
        public static void RegisterApi(string mod, string route, Func<ModWebRequest, ModWebResponse> handler,
            AccessLevel? minAccess = null, params string[] methods)
        {
            mod = CheckName(mod);
            route = NormalizeRoute(route);
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));

            var api = new ModApi { Mod = mod, Route = route, Handler = handler, MinAccess = minAccess };
            foreach (var m in methods == null || methods.Length == 0 ? new[] { "GET" } : methods)
                api.Methods.Add(m.Trim().ToUpperInvariant());
            apis[$"{mod}/{route}"] = api;
            log.Info($"[MOD WEB] {mod}: api {string.Join(",", api.Methods)} /api/mods/{mod}/{route}");
        }

        /// <summary>Removes the mod's files, pages, API calls and player tools (call it when the mod stops).</summary>
        public static void Unregister(string mod)
        {
            if (string.IsNullOrWhiteSpace(mod))
                return;
            mod = mod.Trim(); // registrations are stored under the trimmed name
            files.TryRemove(mod, out _);
            foreach (var k in pages.Keys.Where(k => k.StartsWith(mod + "/", StringComparison.OrdinalIgnoreCase)).ToList())
                pages.TryRemove(k, out _);
            foreach (var k in apis.Keys.Where(k => k.StartsWith(mod + "/", StringComparison.OrdinalIgnoreCase)).ToList())
                apis.TryRemove(k, out _);
            foreach (var k in tools.Keys.Where(k => k.StartsWith(mod + "/", StringComparison.OrdinalIgnoreCase)).ToList())
                tools.TryRemove(k, out _);
            log.Info($"[MOD WEB] {mod}: unregistered");
        }

        // ------------------------------------------------------------------ used by the portal

        /// <summary>Menu entries this caller may see (null level = a guest who is not signed in).</summary>
        public static List<ModWebPage> PagesFor(AccessLevel? level) =>
            pages.Values.Where(p => Allowed(p.MinAccess, level))
                .OrderBy(p => p.Order).ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>Every running mod's player tools (the Player Tools page filters them for each caller).</summary>
        public static List<ModWebTool> AllTools() => tools.Values.ToList();

        internal static ModApi FindApi(string mod, string route) =>
            apis.TryGetValue($"{mod}/{NormalizeRoute(route)}", out var api) ? api : null;

        /// <summary>The folder registered for /mods/&lt;mod&gt;/ and the login it needs, or null.</summary>
        internal static ModFiles FindFiles(string mod) =>
            !string.IsNullOrEmpty(mod) && files.TryGetValue(mod, out var entry) ? entry : null;

        /// <summary>Whether a path that <see cref="ResolveInside"/> accepted names a folder (served as its index.html).</summary>
        internal static bool IsFolder(ModFiles entry, string path) =>
            Directory.Exists(Path.Combine(entry.Folder, (path ?? "").Replace('\\', '/').TrimStart('/')));

        /// <summary>
        /// A path under root (no escaping it with .. or absolute paths), a folder meaning its index.html; null if none.
        /// The check is on the path as requested: a link that someone put inside the folder is followed.
        /// </summary>
        public static string ResolveInside(string root, string path)
        {
            if (string.IsNullOrEmpty(root))
                return null;
            path = (path ?? "").Replace('\\', '/').TrimStart('/');
            if (path.Contains('\0') || path.Contains(':'))
                return null;
            var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(rootFull, path));
            // The file system's own case rules: on Linux a sibling folder may differ from this one only by case.
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!full.StartsWith(rootFull, comparison) && !string.Equals(full + Path.DirectorySeparatorChar, rootFull, comparison))
                return null;
            if (Directory.Exists(full))
                full = Path.Combine(full, "index.html");
            return File.Exists(full) ? full : null;
        }

        /// <summary>null minimum = anyone; otherwise a signed-in caller at that level or higher.</summary>
        public static bool Allowed(AccessLevel? min, AccessLevel? caller) =>
            !min.HasValue || caller.HasValue && caller.Value >= min.Value;

        private static string NormalizeRoute(string route) =>
            (route ?? "").Replace('\\', '/').Trim('/').ToLowerInvariant();

        private static string CheckName(string name)
        {
            name = (name ?? "").Trim().ToLowerInvariant();
            if (!NamePattern.IsMatch(name) || Reserved.Contains(name))
                throw new ArgumentException($"'{name}' is not a usable name: lower case letters, digits and dashes, not 'pages'.");
            return name;
        }
    }

    /// <summary>A portal menu entry added by a mod.</summary>
    public sealed class ModWebPage
    {
        public string Mod { get; set; } = "";
        public string Key { get; set; } = "";
        public string Title { get; set; } = "";
        public string Url { get; set; } = "";
        public string Section { get; set; }
        public string Icon { get; set; }
        public AccessLevel? MinAccess { get; set; }
        public int Order { get; set; }
    }

    /// <summary>An entry on the portal's Player Tools page added by a mod.</summary>
    public sealed class ModWebTool
    {
        public string Mod { get; set; } = "";
        public string Key { get; set; } = "";
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public string Url { get; set; } = "";
        public string Category { get; set; } = PlayerTools.DefaultCategory;
        public string Icon { get; set; }
        public AccessLevel? MinAccess { get; set; }
        public int Order { get; set; }
    }

    /// <summary>A request to a mod's API call, with the caller's portal login.</summary>
    public sealed class ModWebRequest
    {
        public string Method { get; init; } = "GET";
        /// <summary>The route after /api/mods/&lt;mod&gt;/, lower case, no leading or trailing slash.</summary>
        public string Route { get; init; } = "";
        public IReadOnlyDictionary<string, string> Query { get; init; } = new Dictionary<string, string>();
        /// <summary>The request body as text (empty for GET). At most 1 MB.</summary>
        public string Body { get; init; } = "";
        public bool SignedIn { get; init; }
        public uint? AccountId { get; init; }
        public string AccountName { get; init; }
        /// <summary>The caller's access level; Player when not signed in (check SignedIn).</summary>
        public AccessLevel AccessLevel { get; init; } = AccessLevel.Player;

        /// <summary>The body parsed as JSON into T (null when empty or not valid).</summary>
        public T BodyAs<T>() where T : class
        {
            if (string.IsNullOrWhiteSpace(Body))
                return null;
            try { return JsonSerializer.Deserialize<T>(Body, ModWebResponse.JsonOptions); }
            catch (JsonException) { return null; }
        }
    }

    /// <summary>What a mod's API call answers.</summary>
    public sealed class ModWebResponse
    {
        public static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
        };

        public int Status { get; set; } = 200;
        public string ContentType { get; set; } = "application/json; charset=utf-8";
        public byte[] Body { get; set; } = Array.Empty<byte>();

        /// <summary>Any object as camelCase JSON.</summary>
        public static ModWebResponse Json(object value, int status = 200) =>
            new ModWebResponse { Status = status, Body = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions) };

        public static ModWebResponse Text(string text, int status = 200, string contentType = "text/plain; charset=utf-8") =>
            new ModWebResponse { Status = status, ContentType = contentType, Body = Encoding.UTF8.GetBytes(text ?? "") };

        /// <summary>An error as JSON: { "message": "..." }.</summary>
        public static ModWebResponse Error(int status, string message) => Json(new { message }, status);

        public static ModWebResponse NotFound() => Error(404, "Not found.");
    }
}
