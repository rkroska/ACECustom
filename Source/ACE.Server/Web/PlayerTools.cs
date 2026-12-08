using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using ACE.Entity.Enum;

namespace ACE.Server.Web
{
    /// <summary>Where a Player Tools entry comes from.</summary>
    public static class PlayerToolSource
    {
        /// <summary>Shipped with the server (an HTML page built into ACE.Server).</summary>
        public const string BuiltIn = "built-in";
        /// <summary>Added by an admin on the portal's Manage Player Tools page.</summary>
        public const string Admin = "admin";
        /// <summary>Registered by a server mod (<see cref="ModWeb.RegisterTool"/>).</summary>
        public const string Mod = "mod";
    }

    /// <summary>How a Player Tools entry opens.</summary>
    public static class PlayerToolKind
    {
        /// <summary>One HTML page the server keeps (built in, or uploaded by an admin), shown inside the portal.</summary>
        public const string Page = "page";
        /// <summary>A link: a portal page (#/...), a mod's file (/mods/...), or another website (a new browser tab).</summary>
        public const string Link = "link";
        /// <summary>A file from a mod's own folder (<see cref="ModWeb.RegisterTool"/>), shown inside the portal.</summary>
        public const string ModPage = "mod-page";
    }

    /// <summary>One entry on the Player Tools page, with the admin's settings applied.</summary>
    public sealed class PlayerTool
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public string Category { get; set; } = PlayerTools.DefaultCategory;
        /// <summary>A name from the portal's icon set; unknown names get the default icon.</summary>
        public string Icon { get; set; }
        public string Kind { get; set; } = PlayerToolKind.Page;
        /// <summary>Where it opens: /player-tools/&lt;id&gt; for a page, the link itself, or the mod's file.</summary>
        public string Url { get; set; } = "";
        /// <summary>Opens in a new browser tab instead of inside the portal (always for another website).</summary>
        public bool NewTab { get; set; }
        /// <summary>
        /// An uploaded page an admin has not marked trusted: it runs in a sandbox, without the portal login or browser
        /// storage. Built-in pages and mod files are trusted (they are server code).
        /// </summary>
        public bool Sandboxed { get; set; }
        /// <summary>null = everyone, including guests; otherwise a signed-in login at this level or higher.</summary>
        public AccessLevel? MinAccess { get; set; }
        public string Source { get; set; } = PlayerToolSource.Admin;
        /// <summary>The mod that registered it (mod tools only).</summary>
        public string Mod { get; set; }
        public int Order { get; set; }
        /// <summary>Hidden by an admin: listed on the manage page only.</summary>
        public bool Hidden { get; set; }
        /// <summary>Shown first, in the page's featured row.</summary>
        public bool Featured { get; set; }
        /// <summary>An admin added it or changed it (a saved row holds changes).</summary>
        public bool Customized { get; set; }
        public DateTime? UpdatedAt { get; set; }
        /// <summary>The revision of the saved row it was built from; 0 = none. A page is served only for this revision.</summary>
        public int Revision { get; set; }
    }

    /// <summary>
    /// What an admin saved for one tool: a whole tool they added (<see cref="Added"/>), or their changes to a built-in or
    /// mod tool, where null keeps the tool's own value.
    /// </summary>
    public sealed class PlayerToolSettings
    {
        public bool Added { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public string Category { get; set; }
        public string Icon { get; set; }
        /// <summary>Added tools: <see cref="PlayerToolKind.Page"/> or <see cref="PlayerToolKind.Link"/>.</summary>
        public string Kind { get; set; }
        /// <summary>Added links: where they go (checked by <see cref="PlayerTools.TryNormalizeLink"/>).</summary>
        public string Url { get; set; }
        public bool? NewTab { get; set; }
        /// <summary>Added pages: run with the portal login and browser storage instead of in a sandbox.</summary>
        public bool? Trusted { get; set; }
        public bool? Hidden { get; set; }
        public bool? Featured { get; set; }
        /// <summary>-1 = everyone (guests too), 0 = signed-in players, 1-5 = that staff level and higher.</summary>
        public int? MinAccess { get; set; }
        public int? Order { get; set; }
    }

    /// <summary>A tool that ships with the server: an HTML page built into ACE.Server as a resource.</summary>
    public sealed class BuiltInPlayerTool
    {
        public string Id { get; init; } = "";
        public string Title { get; init; } = "";
        public string Description { get; init; } = "";
        public string Category { get; init; } = PlayerTools.DefaultCategory;
        public string Icon { get; init; }
        /// <summary>The manifest resource name (see the EmbeddedResource items in ACE.Server.csproj).</summary>
        public string Resource { get; init; } = "";
        public AccessLevel? MinAccess { get; init; }
        public int Order { get; init; }
    }

    /// <summary>
    /// The portal's Player Tools page: the tools built into the server, the ones admins add (an uploaded HTML page or a
    /// link) and the ones mods register (<see cref="ModWeb.RegisterTool"/>), merged with the admin's settings
    /// (<see cref="PlayerToolStore"/>).
    /// </summary>
    public static class PlayerTools
    {
        public const string DefaultCategory = "General";
        public const int MaxTitleLength = 80;
        public const int MaxDescriptionLength = 400;
        public const int MaxCategoryLength = 40;
        public const int MaxIconLength = 32;
        public const int MaxUrlLength = 500;
        public const int MaxFileNameLength = 255;
        /// <summary>The largest page an admin can upload (UTF-8 bytes).</summary>
        public const int MaxHtmlBytes = 2 * 1024 * 1024;
        public const int MaxAddedTools = 200;
        public const int MaxOrder = 100000;
        /// <summary>Where an added tool goes when no order was given: after the built-in ones.</summary>
        public const int DefaultAddedOrder = 1000;

        /// <summary>Ids of built-in and added tools: lower case letters, digits and dashes. Mod tools are "mod.key".</summary>
        public static readonly Regex IdPattern = new Regex("^[a-z0-9][a-z0-9-]{0,47}$", RegexOptions.Compiled);

        private static readonly Regex IconPattern = new Regex("^[a-z0-9-]{1,32}$", RegexOptions.Compiled);

        /// <summary>Words the portal uses in its own addresses (#/tools/manage, /api/player-tools/admin/order).</summary>
        private static readonly HashSet<string> ReservedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "manage", "admin", "order", "new",
        };

        public static IReadOnlyList<BuiltInPlayerTool> BuiltIns { get; } = new[]
        {
            new BuiltInPlayerTool
            {
                Id = "aug-planner",
                Title = "Aug Planner",
                Description = "Paste your /aug to see your kill-roll drop weights, predict how long your tier takes and plan what to buy with luminance. Compare an hour at your tier with an hour farming luminance, and see what the T15 attack-skill floor costs. Your plans save in your browser.",
                Category = "Augmentations",
                Icon = "calculator",
                Resource = "PlayerTools.aug-planner.html",
                Order = 10,
            },
        };

        private static readonly ConcurrentDictionary<string, string> builtInPages = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static BuiltInPlayerTool FindBuiltIn(string id) =>
            BuiltIns.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

        /// <summary>A built-in tool's page, read once from the server's resources; null when there is none.</summary>
        public static string BuiltInHtml(string id)
        {
            var tool = FindBuiltIn(id);
            if (tool == null)
                return null;
            if (builtInPages.TryGetValue(tool.Id, out var html))
                return html;
            using var stream = typeof(PlayerTools).Assembly.GetManifestResourceStream(tool.Resource);
            if (stream == null)
                return null;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return builtInPages.GetOrAdd(tool.Id, reader.ReadToEnd());
        }

        /// <summary>The id a mod's tool goes by: "&lt;mod&gt;.&lt;key&gt;". Built-in and added tools have no dot.</summary>
        public static string ModToolId(string mod, string key) => $"{mod}.{key}";

        /// <summary>Where a page tool's HTML is served (<c>PlayerToolsController.Page</c>).</summary>
        public static string PageUrl(string id) => $"/player-tools/{id}";

        /// <summary>Whether a new tool may use this id: the pattern, not reserved, and not a built-in's.</summary>
        public static bool IsUsableNewId(string id, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(id) || !IdPattern.IsMatch(id))
                error = "Use 1 to 48 lower case letters, digits and dashes for the tool's id, starting with a letter or digit.";
            else if (ReservedIds.Contains(id))
                error = $"'{id}' is a word the portal uses. Pick another id.";
            else if (FindBuiltIn(id) != null)
                error = "A built-in tool already has that id.";
            return error == null;
        }

        /// <summary>Who may see it: stored -1 = everyone, 0-5 = that access level and higher.</summary>
        public static AccessLevel? ToLevel(int? stored) =>
            stored is >= (int)AccessLevel.Player and <= (int)AccessLevel.Admin ? (AccessLevel)stored.Value : null;

        public static int FromLevel(AccessLevel? level) => level.HasValue ? (int)level.Value : -1;

        /// <summary>A heading as the page shows it: one line, at most <see cref="MaxCategoryLength"/> characters.</summary>
        public static string FitCategory(string category)
        {
            var text = new string((category ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
            if (text.Length > MaxCategoryLength)
                text = text.Substring(0, MaxCategoryLength).TrimEnd();
            return text.Length == 0 ? DefaultCategory : text;
        }

        /// <summary>One line of text, control characters as spaces, cut to <paramref name="max"/>.</summary>
        public static string FitLine(string text, int max)
        {
            text = new string((text ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
            return text.Length > max ? text.Substring(0, max).TrimEnd() : text;
        }

        /// <summary>An icon name the portal can look up (lower case letters, digits and dashes), or null.</summary>
        public static string FitIcon(string icon)
        {
            icon = (icon ?? "").Trim().ToLowerInvariant();
            return IconPattern.IsMatch(icon) ? icon : null;
        }

        public static bool IsExternal(string url) =>
            url != null && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// A link an added tool may open: a portal page (<c>#/pets</c>), a mod's file (<c>/mods/mymod/...</c>) or a web
        /// address (http or https). Anything else (javascript:, data:, //host, relative paths) is refused.
        /// </summary>
        public static bool TryNormalizeLink(string url, out string normalized, out string error)
        {
            normalized = null;
            error = null;
            url = (url ?? "").Trim();
            if (url.Length == 0)
                error = "Give the link the tool opens.";
            else if (url.Length > MaxUrlLength)
                error = $"The link is longer than {MaxUrlLength} characters.";
            else if (url.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) || url.Contains('\\'))
                error = "The link has spaces or other characters a link cannot have.";
            else if (url.StartsWith("#/", StringComparison.Ordinal))
                normalized = url;
            else if (url.StartsWith("/mods/", StringComparison.OrdinalIgnoreCase) && !url.Contains("..") && StaysInModFolder(url))
                normalized = url;
            else if (IsExternal(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host)
                && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                normalized = uri.AbsoluteUri;
            else
                error = "Use a web address (https://...), a portal page (#/pets) or a mod's file (/mods/<mod>/...).";

            // The stored form can be longer than what was typed (non-ASCII letters are percent-encoded).
            if (normalized != null && normalized.Length > MaxUrlLength)
            {
                normalized = null;
                error = $"The link is longer than {MaxUrlLength} characters once encoded.";
            }
            return normalized != null;
        }

        /// <summary>
        /// Whether a /mods/ link opens a file in the folder of the mod it names once a browser resolves it: a mod name, and
        /// no "." or ".." path segment, written out or percent-encoded (%2e), which would move it to another folder.
        /// </summary>
        private static bool StaysInModFolder(string url)
        {
            var end = url.IndexOfAny(new[] { '?', '#' });
            var segments = (end < 0 ? url : url.Substring(0, end)).Substring("/mods/".Length).Split('/');
            if (segments[0].Length == 0)
                return false;
            foreach (var segment in segments)
            {
                var plain = segment.Replace("%2e", ".", StringComparison.OrdinalIgnoreCase);
                if (plain == "." || plain == "..")
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Whether a saved row holds anything: a whole added tool, or at least one change to a built-in or mod tool. A row
        /// without changes is what is left after a reset or a delete; it keeps the tool's revision going up.
        /// </summary>
        public static bool HasChanges(PlayerToolSettings s) =>
            s != null && (s.Added || s.Title != null || s.Description != null || s.Category != null || s.Icon != null
                || s.MinAccess != null || s.Order != null || s.Hidden != null || s.Featured != null || s.NewTab != null);

        /// <summary>
        /// Every tool, hidden ones included, with the admin's settings applied, in page order (lower order first, then
        /// title). <paramref name="saved"/> are the stored rows; <paramref name="modTools"/> the running mods' tools.
        /// </summary>
        public static List<PlayerTool> Merge(IEnumerable<PlayerToolRecord> saved, IEnumerable<ModWebTool> modTools)
        {
            var rows = new Dictionary<string, PlayerToolRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in saved ?? Enumerable.Empty<PlayerToolRecord>())
                rows[row.Id] = row;

            var tools = new List<PlayerTool>();
            foreach (var b in BuiltIns)
            {
                rows.TryGetValue(b.Id, out var row);
                tools.Add(ApplyChanges(new PlayerTool
                {
                    Id = b.Id,
                    Title = b.Title,
                    Description = b.Description,
                    Category = FitCategory(b.Category),
                    Icon = b.Icon,
                    Kind = PlayerToolKind.Page,
                    Url = PageUrl(b.Id),
                    MinAccess = b.MinAccess,
                    Source = PlayerToolSource.BuiltIn,
                    Order = b.Order,
                }, row));
            }

            foreach (var m in modTools ?? Enumerable.Empty<ModWebTool>())
            {
                var id = ModToolId(m.Mod, m.Key);
                rows.TryGetValue(id, out var row);
                tools.Add(ApplyChanges(new PlayerTool
                {
                    Id = id,
                    Title = m.Title,
                    Description = m.Description ?? "",
                    Category = FitCategory(m.Category),
                    Icon = m.Icon,
                    Kind = PlayerToolKind.ModPage,
                    Url = m.Url,
                    MinAccess = m.MinAccess,
                    Source = PlayerToolSource.Mod,
                    Mod = m.Mod,
                    Order = m.Order,
                }, row));
            }

            foreach (var row in rows.Values)
            {
                var s = row.Settings;
                // A row for a built-in or mod tool only holds changes; an added tool can never take a built-in's or
                // mod's id (no dot, not a built-in's).
                if (s?.Added != true || FindBuiltIn(row.Id) != null || row.Id.Contains('.'))
                    continue;
                var link = s.Kind == PlayerToolKind.Link;
                var url = link ? (TryNormalizeLink(s.Url, out var normalized, out _) ? normalized : "") : PageUrl(row.Id);
                tools.Add(new PlayerTool
                {
                    Id = row.Id,
                    Title = string.IsNullOrWhiteSpace(s.Title) ? row.Id : s.Title,
                    Description = s.Description ?? "",
                    Category = FitCategory(s.Category),
                    Icon = s.Icon,
                    Kind = link ? PlayerToolKind.Link : PlayerToolKind.Page,
                    Url = url,
                    NewTab = link && (s.NewTab == true || IsExternal(url)),
                    Sandboxed = !link && s.Trusted != true,
                    MinAccess = ToLevel(s.MinAccess),
                    Source = PlayerToolSource.Admin,
                    Order = s.Order ?? DefaultAddedOrder,
                    // A link that no longer passes the check is not shown to players.
                    Hidden = s.Hidden == true || url.Length == 0,
                    Featured = s.Featured == true,
                    Customized = true,
                    UpdatedAt = row.UpdatedAt,
                    Revision = row.Revision,
                });
            }

            return tools.OrderBy(t => t.Order).ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id, StringComparer.Ordinal).ToList();
        }

        /// <summary>The tools this caller may see on the page (null level = a guest who is not signed in).</summary>
        public static List<PlayerTool> VisibleTo(IEnumerable<PlayerTool> tools, AccessLevel? caller) =>
            tools.Where(t => !t.Hidden && ModWeb.Allowed(t.MinAccess, caller)).ToList();

        /// <summary>The headings of these tools in page order: a heading's place is that of its first tool.</summary>
        public static List<string> Categories(IEnumerable<PlayerTool> tools) =>
            tools.Select(t => t.Category).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>
        /// A built-in or mod tool with an admin's changes: a null setting keeps the tool's own value. A row that holds a
        /// whole added tool (one a later built-in took the id of) is not a change, so the tool shows as it comes.
        /// </summary>
        private static PlayerTool ApplyChanges(PlayerTool tool, PlayerToolRecord row)
        {
            tool.Revision = row?.Revision ?? 0;
            var s = row?.Settings;
            if (s == null || s.Added || !HasChanges(s))
                return tool;
            if (!string.IsNullOrWhiteSpace(s.Title))
                tool.Title = s.Title;
            if (s.Description != null)
                tool.Description = s.Description;
            if (!string.IsNullOrWhiteSpace(s.Category))
                tool.Category = FitCategory(s.Category);
            if (!string.IsNullOrWhiteSpace(s.Icon))
                tool.Icon = s.Icon;
            if (s.MinAccess.HasValue)
                tool.MinAccess = ToLevel(s.MinAccess);
            if (s.Order.HasValue)
                tool.Order = s.Order.Value;
            if (s.Hidden.HasValue)
                tool.Hidden = s.Hidden.Value;
            if (s.Featured.HasValue)
                tool.Featured = s.Featured.Value;
            if (s.NewTab.HasValue)
                tool.NewTab = s.NewTab.Value;
            tool.Customized = true;
            tool.UpdatedAt = row.UpdatedAt;
            return tool;
        }
    }
}
