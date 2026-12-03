using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

using ACE.Database.Models.Auth;

using Microsoft.EntityFrameworkCore;

namespace ACE.Server.Web
{
    /// <summary>One saved tool: its settings, and whether it has an uploaded page (the page itself is read on demand).</summary>
    public sealed class PlayerToolRecord
    {
        public string Id { get; set; } = "";
        /// <summary>Goes up with every save, so two admins cannot overwrite each other unseen.</summary>
        public int Revision { get; set; }
        public PlayerToolSettings Settings { get; set; } = new PlayerToolSettings();
        public string FileName { get; set; }
        /// <summary>The uploaded page's size in UTF-8 bytes; 0 = none.</summary>
        public int HtmlSize { get; set; }
        public string UpdatedBy { get; set; }
        public DateTime UpdatedAt { get; set; }
    }

    /// <summary>What the Manage Player Tools page sends to add or change a tool.</summary>
    public sealed class PlayerToolChange
    {
        /// <summary>The revision the admin loaded (0 when nothing was saved for the tool yet).</summary>
        public int Revision { get; set; }
        /// <summary>A new tool's id (adding only).</summary>
        public string Id { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public string Category { get; set; }
        public string Icon { get; set; }
        /// <summary>Added tools: "page" or "link".</summary>
        public string Kind { get; set; }
        public string Url { get; set; }
        public bool? NewTab { get; set; }
        public bool? Trusted { get; set; }
        public bool? Hidden { get; set; }
        public bool? Featured { get; set; }
        /// <summary>-1 = everyone (guests too), 0 = signed-in players, 1-5 = that staff level and higher.</summary>
        public int? MinAccess { get; set; }
        public int? Order { get; set; }
        public string FileName { get; set; }
        /// <summary>A new page for an added page tool; null keeps the saved one.</summary>
        public string Html { get; set; }
    }

    /// <summary>Where the saved tools are kept. The server uses the database; tests use memory.</summary>
    public interface IPlayerToolStorage
    {
        /// <summary>Every saved tool, without the uploaded pages. Throws when storage cannot be read.</summary>
        List<PlayerToolRecord> ReadAll();
        /// <summary>A tool's uploaded page, or null. Throws when storage cannot be read.</summary>
        string ReadHtml(string id);
        /// <summary>
        /// Saves the record. <paramref name="html"/> not null replaces the page; <paramref name="clearHtml"/> removes it.
        /// Throws when storage cannot be written.
        /// </summary>
        void Write(PlayerToolRecord record, string html, bool clearHtml);
        /// <summary>Removes the tool's row. Throws when storage cannot be written.</summary>
        void Delete(string id);
    }

    public enum PlayerToolSaveResult
    {
        Saved,
        /// <summary>The change was not valid.</summary>
        Invalid,
        /// <summary>Someone else saved this tool since the caller loaded it.</summary>
        Stale,
        /// <summary>There is no such tool.</summary>
        NotFound,
        /// <summary>Storage could not be read or written. After a failed write it may still have been kept: reload first.</summary>
        Unavailable,
    }

    /// <summary>
    /// The tools admins added and their changes to the built-in and mod tools (ace_auth.portal_player_tool), read once and
    /// kept in memory; a save applies at once. Uploaded pages are read when first opened and kept until changed. When the
    /// rows cannot be read, the page lists the built-in and mod tools as they come, saving is refused (it could overwrite
    /// rows that were not seen) and reading is tried again later.
    /// </summary>
    public sealed class PlayerToolStore
    {
        private static readonly log4net.ILog log = log4net.LogManager.GetLogger(typeof(PlayerToolStore));
        private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);
        /// <summary>Uploaded pages kept in memory, in characters, before the cache starts over.</summary>
        private const long MaxCachedChars = 32L * 1024 * 1024;
        private const int MaxReorder = 500;

        public static PlayerToolStore Instance { get; internal set; } = new PlayerToolStore(new DatabaseStorage());

        private readonly IPlayerToolStorage storage;
        private readonly Func<DateTime> now;
        private readonly object gate = new object();
        private Dictionary<string, PlayerToolRecord> records;
        /// <summary>A write failed, so a row may or may not hold it: read them again before saving.</summary>
        private bool unsure;
        private DateTime failedAt = DateTime.MinValue;
        private readonly ConcurrentDictionary<string, (int Revision, string Html)> pages =
            new ConcurrentDictionary<string, (int Revision, string Html)>(StringComparer.OrdinalIgnoreCase);
        private long cachedChars;

        public PlayerToolStore(IPlayerToolStorage storage, Func<DateTime> now = null)
        {
            this.storage = storage;
            this.now = now ?? (() => DateTime.UtcNow);
        }

        /// <summary>
        /// The saved tools. <paramref name="available"/> is false when they are not known to be the stored ones: they could
        /// not be read, or not read again after a failed write.
        /// </summary>
        public (List<PlayerToolRecord> Records, bool Available) Current()
        {
            lock (gate)
            {
                if ((records == null || unsure) && now() - failedAt >= RetryAfter)
                    Load();
                return records != null ? (records.Values.ToList(), !unsure) : (new List<PlayerToolRecord>(), false);
            }
        }

        /// <summary>Every tool with the saved settings applied, hidden ones included (see <see cref="PlayerTools.Merge"/>).</summary>
        public (List<PlayerTool> Tools, bool Available) Tools()
        {
            var (saved, available) = Current();
            return (PlayerTools.Merge(saved, ModWeb.AllTools()), available);
        }

        /// <summary>An added page tool's uploaded HTML, or null.</summary>
        public string Html(string id)
        {
            PlayerToolRecord current;
            lock (gate)
            {
                if ((records == null || unsure) && now() - failedAt >= RetryAfter)
                    Load();
                if (records == null || !records.TryGetValue(id ?? "", out current) || current.HtmlSize <= 0)
                    return null;
            }
            if (pages.TryGetValue(current.Id, out var cached) && cached.Revision == current.Revision)
                return cached.Html;
            string html;
            try
            {
                html = storage.ReadHtml(current.Id);
            }
            catch (Exception ex)
            {
                log.Error($"[PLAYER TOOLS] Reading the page of '{current.Id}' failed", ex);
                return null;
            }
            if (html != null)
            {
                if (System.Threading.Interlocked.Add(ref cachedChars, html.Length) > MaxCachedChars)
                {
                    pages.Clear();
                    System.Threading.Interlocked.Exchange(ref cachedChars, html.Length);
                }
                pages[current.Id] = (current.Revision, html);
            }
            return html;
        }

        /// <summary>
        /// Adds a tool (<paramref name="adding"/>), or saves a change to one: the whole setup of a tool an admin added, or
        /// an admin's changes to a built-in or mod tool. <paramref name="change"/>.Revision must be the one loaded.
        /// </summary>
        public PlayerToolSaveResult Save(string id, PlayerToolChange change, bool adding, string savedBy, out string error)
        {
            error = null;
            if (change == null)
            {
                error = "No change given.";
                return PlayerToolSaveResult.Invalid;
            }
            id = (adding ? change.Id : id)?.Trim().ToLowerInvariant() ?? "";

            lock (gate)
            {
                if (!Ready(out error))
                    return PlayerToolSaveResult.Unavailable;

                records.TryGetValue(id, out var current);
                var builtIn = PlayerTools.FindBuiltIn(id);
                var modTool = FindModTool(id);

                if (adding)
                {
                    if (!PlayerTools.IsUsableNewId(id, out error))
                        return PlayerToolSaveResult.Invalid;
                    if (current != null || modTool != null)
                    {
                        error = "A tool with that id already exists. Pick another id.";
                        return PlayerToolSaveResult.Invalid;
                    }
                    if (records.Values.Count(r => r.Settings?.Added == true) >= PlayerTools.MaxAddedTools)
                    {
                        error = $"There are already {PlayerTools.MaxAddedTools} added tools. Delete one first.";
                        return PlayerToolSaveResult.Invalid;
                    }
                }
                else
                {
                    if (current == null && builtIn == null && modTool == null)
                    {
                        error = "There is no such tool. Reload the page.";
                        return PlayerToolSaveResult.NotFound;
                    }
                    if ((current?.Revision ?? 0) != change.Revision)
                    {
                        error = "Someone else saved this tool after you opened it. Reload the page and make your change again.";
                        return PlayerToolSaveResult.Stale;
                    }
                }

                string html = null;
                var clearHtml = false;
                var fileName = current?.FileName;
                var htmlSize = current?.HtmlSize ?? 0;
                PlayerToolSettings settings;
                // What the tool is now decides: a built-in or mod tool only ever takes changes, even over a row that
                // once held an added tool with its id.
                if (adding || (current?.Settings?.Added == true && builtIn == null && modTool == null))
                {
                    settings = AddedSettings(change, current, out html, out error);
                    if (settings == null)
                        return PlayerToolSaveResult.Invalid;
                    if (html != null)
                    {
                        fileName = PlayerTools.FitLine(change.FileName, PlayerTools.MaxFileNameLength);
                        if (fileName.Length == 0)
                            fileName = id + ".html";
                        htmlSize = Encoding.UTF8.GetByteCount(html);
                    }
                    else if (settings.Kind == PlayerToolKind.Link && htmlSize > 0)
                    {
                        // A page tool turned into a link: its page goes.
                        clearHtml = true;
                        fileName = null;
                        htmlSize = 0;
                    }
                }
                else
                {
                    settings = ChangesTo(change, builtIn, modTool, out error);
                    if (settings == null)
                        return PlayerToolSaveResult.Invalid;
                    if (IsEmpty(settings))
                        return RemoveRow(id, current, savedBy, "reset", out error);
                    if (htmlSize > 0)
                    {
                        // Changes have no page of their own.
                        clearHtml = true;
                        fileName = null;
                        htmlSize = 0;
                    }
                }

                var record = new PlayerToolRecord
                {
                    Id = id,
                    Revision = (current?.Revision ?? 0) + 1,
                    Settings = settings,
                    FileName = fileName,
                    HtmlSize = htmlSize,
                    UpdatedBy = Fit(savedBy, 64),
                    UpdatedAt = now(),
                };
                if (!Write(record, html, clearHtml, out error))
                    return PlayerToolSaveResult.Unavailable;
                log.Info($"[PLAYER TOOLS] '{id}' {(adding ? "added" : "saved")} by {savedBy} (revision {record.Revision})");
                return PlayerToolSaveResult.Saved;
            }
        }

        /// <summary>
        /// Deletes a tool an admin added, or resets a built-in or mod tool to how it comes (its saved changes go).
        /// </summary>
        public PlayerToolSaveResult Delete(string id, int revision, string savedBy, out string error)
        {
            id = id?.Trim().ToLowerInvariant() ?? "";
            lock (gate)
            {
                if (!Ready(out error))
                    return PlayerToolSaveResult.Unavailable;
                if (!records.TryGetValue(id, out var current))
                {
                    error = "Nothing is saved for this tool. Reload the page.";
                    return PlayerToolSaveResult.NotFound;
                }
                if (current.Revision != revision)
                {
                    error = "Someone else saved this tool after you opened it. Reload the page and try again.";
                    return PlayerToolSaveResult.Stale;
                }
                return RemoveRow(id, current, savedBy, current.Settings?.Added == true ? "deleted" : "reset", out error);
            }
        }

        /// <summary>
        /// Puts the tools in this order (first = top of the page). Ids not known are skipped; tools not named keep their
        /// order. A built-in or mod tool that lands on its own order keeps no saved change for it.
        /// </summary>
        public PlayerToolSaveResult Reorder(IReadOnlyList<string> ids, string savedBy, out string error)
        {
            if (ids == null || ids.Count == 0 || ids.Count > MaxReorder)
            {
                error = $"Send 1 to {MaxReorder} tool ids.";
                return PlayerToolSaveResult.Invalid;
            }
            lock (gate)
            {
                if (!Ready(out error))
                    return PlayerToolSaveResult.Unavailable;

                var order = 0;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in ids)
                {
                    var id = raw?.Trim().ToLowerInvariant() ?? "";
                    if (!seen.Add(id))
                        continue;
                    records.TryGetValue(id, out var current);
                    var builtIn = PlayerTools.FindBuiltIn(id);
                    var modTool = FindModTool(id);
                    if (current == null && builtIn == null && modTool == null)
                        continue;
                    order += 10;

                    var settings = Copy(current?.Settings) ?? new PlayerToolSettings();
                    if (settings.Added && (builtIn != null || modTool != null))
                        settings = new PlayerToolSettings(); // see Save: a built-in or mod tool only takes changes
                    var own = builtIn?.Order ?? modTool?.Order;
                    settings.Order = !settings.Added && own == order ? null : order;
                    if (current != null && current.Settings?.Order == settings.Order)
                        continue;
                    if (!settings.Added && IsEmpty(settings))
                    {
                        if (current != null && RemoveRow(id, current, savedBy, "order reset", out error) != PlayerToolSaveResult.Saved)
                            return PlayerToolSaveResult.Unavailable;
                        continue;
                    }
                    if (current == null && settings.Order == null)
                        continue;

                    var keepsPage = settings.Added && (current?.HtmlSize ?? 0) > 0;
                    var record = new PlayerToolRecord
                    {
                        Id = id,
                        Revision = (current?.Revision ?? 0) + 1,
                        Settings = settings,
                        FileName = keepsPage ? current.FileName : null,
                        HtmlSize = keepsPage ? current.HtmlSize : 0,
                        UpdatedBy = Fit(savedBy, 64),
                        UpdatedAt = now(),
                    };
                    if (!Write(record, null, !keepsPage && (current?.HtmlSize ?? 0) > 0, out error))
                        return PlayerToolSaveResult.Unavailable;
                }
                log.Info($"[PLAYER TOOLS] Order saved by {savedBy} ({seen.Count} tools)");
                error = null;
                return PlayerToolSaveResult.Saved;
            }
        }

        // ------------------------------------------------------------------ inside the lock

        private bool Ready(out string error)
        {
            error = null;
            // An admin asking to save is worth another try right away.
            if (records == null || unsure)
                Load();
            if (records != null && !unsure)
                return true;
            error = "The saved tools cannot be read, so nothing was changed. Check the server log.";
            return false;
        }

        private bool Write(PlayerToolRecord record, string html, bool clearHtml, out string error)
        {
            error = null;
            try
            {
                storage.Write(record, html, clearHtml);
            }
            catch (Exception ex)
            {
                log.Error($"[PLAYER TOOLS] Saving '{record.Id}' failed", ex);
                // The database can keep a write it reported as failed (a connection lost during the commit).
                unsure = true;
                Load();
                error = "The tool may not have been saved. Reload the page to see what is stored, and check the server log.";
                return false;
            }
            records[record.Id] = record;
            if (html != null || clearHtml)
                pages.TryRemove(record.Id, out _);
            return true;
        }

        private PlayerToolSaveResult RemoveRow(string id, PlayerToolRecord current, string savedBy, string what, out string error)
        {
            error = null;
            if (current == null)
                return PlayerToolSaveResult.Saved;
            try
            {
                storage.Delete(id);
            }
            catch (Exception ex)
            {
                log.Error($"[PLAYER TOOLS] Removing '{id}' failed", ex);
                unsure = true;
                Load();
                error = "The tool may not have been changed. Reload the page to see what is stored, and check the server log.";
                return PlayerToolSaveResult.Unavailable;
            }
            records.Remove(id);
            pages.TryRemove(id, out _);
            log.Info($"[PLAYER TOOLS] '{id}' {what} by {savedBy}");
            return PlayerToolSaveResult.Saved;
        }

        private void Load()
        {
            try
            {
                records = storage.ReadAll().Where(r => !string.IsNullOrEmpty(r?.Id))
                    .ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);
                unsure = false;
            }
            catch (Exception ex)
            {
                failedAt = now();
                log.Error("[PLAYER TOOLS] Reading the saved tools failed; the page lists the built-in and mod tools only", ex);
            }
        }

        // ------------------------------------------------------------------ checks (pure)

        private static ModWebTool FindModTool(string id) =>
            ModWeb.AllTools().FirstOrDefault(t => string.Equals(PlayerTools.ModToolId(t.Mod, t.Key), id, StringComparison.OrdinalIgnoreCase));

        /// <summary>The whole setup of a tool an admin adds or edits, or null with <paramref name="error"/>.</summary>
        internal static PlayerToolSettings AddedSettings(PlayerToolChange change, PlayerToolRecord current, out string html, out string error)
        {
            html = null;
            var s = new PlayerToolSettings { Added = true };
            s.Title = PlayerTools.FitLine(change.Title, PlayerTools.MaxTitleLength);
            if (s.Title.Length == 0)
            {
                error = "Give the tool a title.";
                return null;
            }
            s.Description = PlayerTools.FitLine(change.Description, PlayerTools.MaxDescriptionLength);
            s.Category = PlayerTools.FitCategory(change.Category);
            s.Icon = PlayerTools.FitIcon(change.Icon);
            if (!CheckLevel(change.MinAccess, out error) || !CheckOrder(change.Order, out error))
                return null;
            s.MinAccess = change.MinAccess ?? -1;
            s.Order = change.Order ?? current?.Settings?.Order ?? PlayerTools.DefaultAddedOrder;
            s.Hidden = change.Hidden == true;
            s.Featured = change.Featured == true;

            s.Kind = change.Kind ?? current?.Settings?.Kind;
            if (s.Kind == PlayerToolKind.Link)
            {
                if (!PlayerTools.TryNormalizeLink(change.Url, out var url, out error))
                    return null;
                s.Url = url;
                s.NewTab = change.NewTab == true || PlayerTools.IsExternal(url);
                if (change.Html != null)
                {
                    error = "A link tool has no page: choose 'Upload a page' to upload one.";
                    return null;
                }
            }
            else if (s.Kind == PlayerToolKind.Page)
            {
                s.Trusted = change.Trusted == true;
                if (change.Html != null)
                {
                    if (string.IsNullOrWhiteSpace(change.Html))
                    {
                        error = "The page is empty.";
                        return null;
                    }
                    if (change.Html.Contains('\0'))
                    {
                        error = "That file is not a text page. Upload an .html file.";
                        return null;
                    }
                    if (Encoding.UTF8.GetByteCount(change.Html) > PlayerTools.MaxHtmlBytes)
                    {
                        error = $"The page is larger than {PlayerTools.MaxHtmlBytes / (1024 * 1024)} MB.";
                        return null;
                    }
                    html = change.Html;
                }
                else if ((current?.HtmlSize ?? 0) <= 0)
                {
                    error = "Upload the tool's HTML page.";
                    return null;
                }
            }
            else
            {
                error = "Choose whether the tool is an uploaded page or a link.";
                return null;
            }
            error = null;
            return s;
        }

        /// <summary>
        /// An admin's changes to a built-in or mod tool: only what differs from the tool's own values is kept (so a mod's
        /// later change to its title still shows where the admin left it alone). Null with <paramref name="error"/>.
        /// </summary>
        internal static PlayerToolSettings ChangesTo(PlayerToolChange change, BuiltInPlayerTool builtIn, ModWebTool modTool, out string error)
        {
            if (change.Html != null || !string.IsNullOrEmpty(change.Url) || change.Kind != null || change.Trusted.HasValue)
            {
                error = "A built-in or mod tool's page cannot be replaced here. Add a new tool instead.";
                return null;
            }
            if (!CheckLevel(change.MinAccess, out error) || !CheckOrder(change.Order, out error))
                return null;

            var ownTitle = builtIn?.Title ?? modTool?.Title;
            var ownDescription = builtIn?.Description ?? modTool?.Description ?? "";
            var ownCategory = PlayerTools.FitCategory(builtIn?.Category ?? modTool?.Category);
            var ownIcon = builtIn?.Icon ?? modTool?.Icon;
            var ownLevel = PlayerTools.FromLevel(builtIn != null ? builtIn.MinAccess : modTool?.MinAccess);
            var ownOrder = builtIn?.Order ?? modTool?.Order;

            var s = new PlayerToolSettings();
            if (change.Title != null)
            {
                var title = PlayerTools.FitLine(change.Title, PlayerTools.MaxTitleLength);
                s.Title = title.Length == 0 || title == ownTitle ? null : title;
            }
            if (change.Description != null)
            {
                var description = PlayerTools.FitLine(change.Description, PlayerTools.MaxDescriptionLength);
                s.Description = description == ownDescription ? null : description;
            }
            if (change.Category != null)
            {
                var category = PlayerTools.FitCategory(change.Category);
                s.Category = string.Equals(category, ownCategory, StringComparison.OrdinalIgnoreCase) ? null : category;
            }
            if (change.Icon != null)
            {
                var icon = PlayerTools.FitIcon(change.Icon);
                s.Icon = icon == null || icon == ownIcon ? null : icon;
            }
            if (change.MinAccess.HasValue && (builtIn != null || modTool != null))
                s.MinAccess = change.MinAccess.Value == ownLevel ? null : change.MinAccess.Value;
            if (change.Order.HasValue && (builtIn != null || modTool != null))
                s.Order = change.Order.Value == ownOrder ? null : change.Order.Value;
            s.Hidden = change.Hidden == true ? true : null;
            s.Featured = change.Featured == true ? true : null;
            s.NewTab = change.NewTab == true ? true : null;
            error = null;
            return s;
        }

        private static bool CheckLevel(int? level, out string error)
        {
            error = level is < -1 or > 5 ? "Pick who can see the tool from the list." : null;
            return error == null;
        }

        private static bool CheckOrder(int? order, out string error)
        {
            error = order is < 0 or > PlayerTools.MaxOrder ? $"The order must be 0 to {PlayerTools.MaxOrder}." : null;
            return error == null;
        }

        private static bool IsEmpty(PlayerToolSettings s) =>
            !s.Added && s.Title == null && s.Description == null && s.Category == null && s.Icon == null && s.MinAccess == null
            && s.Order == null && s.Hidden == null && s.Featured == null && s.NewTab == null;

        private static PlayerToolSettings Copy(PlayerToolSettings s) =>
            s == null ? null : JsonSerializer.Deserialize<PlayerToolSettings>(JsonSerializer.Serialize(s, ModWebResponse.JsonOptions), ModWebResponse.JsonOptions);

        private static string Fit(string text, int max) => text?.Length > max ? text.Substring(0, max) : text;

        // ------------------------------------------------------------------ the database

        /// <summary>Rows in ace_auth.portal_player_tool, created on first use.</summary>
        private sealed class DatabaseStorage : IPlayerToolStorage
        {
            private bool tableReady;

            public List<PlayerToolRecord> ReadAll()
            {
                using var context = new AuthDbContext();
                EnsureTable(context);
                return context.PortalPlayerTool.AsNoTracking()
                    .Select(r => new { r.ToolId, r.Revision, r.SettingsJson, r.FileName, r.HtmlSize, r.UpdatedBy, r.UpdatedAt })
                    .ToList()
                    .Select(r => new PlayerToolRecord
                    {
                        Id = r.ToolId,
                        Revision = r.Revision,
                        Settings = ParseSettings(r.ToolId, r.SettingsJson),
                        FileName = r.FileName,
                        HtmlSize = r.HtmlSize,
                        UpdatedBy = r.UpdatedBy,
                        UpdatedAt = r.UpdatedAt,
                    })
                    .ToList();
            }

            public string ReadHtml(string id)
            {
                using var context = new AuthDbContext();
                EnsureTable(context);
                return context.PortalPlayerTool.AsNoTracking().Where(r => r.ToolId == id).Select(r => r.Html).FirstOrDefault();
            }

            public void Write(PlayerToolRecord record, string html, bool clearHtml)
            {
                using var context = new AuthDbContext();
                EnsureTable(context);
                var row = context.PortalPlayerTool.FirstOrDefault(r => r.ToolId == record.Id);
                if (row == null)
                    context.PortalPlayerTool.Add(row = new PortalPlayerTool { ToolId = record.Id });
                row.Revision = record.Revision;
                row.SettingsJson = JsonSerializer.Serialize(record.Settings, ModWebResponse.JsonOptions);
                row.FileName = record.FileName;
                if (html != null)
                    row.Html = html;
                else if (clearHtml)
                    row.Html = null;
                row.HtmlSize = record.HtmlSize;
                row.UpdatedBy = record.UpdatedBy;
                row.UpdatedAt = record.UpdatedAt;
                context.SaveChanges();
            }

            public void Delete(string id)
            {
                using var context = new AuthDbContext();
                EnsureTable(context);
                var row = context.PortalPlayerTool.FirstOrDefault(r => r.ToolId == id);
                if (row == null)
                    return;
                context.PortalPlayerTool.Remove(row);
                context.SaveChanges();
            }

            /// <summary>A row whose settings cannot be read counts as no changes, so an admin can still reset it.</summary>
            private static PlayerToolSettings ParseSettings(string id, string json)
            {
                try
                {
                    return JsonSerializer.Deserialize<PlayerToolSettings>(json ?? "", ModWebResponse.JsonOptions) ?? new PlayerToolSettings();
                }
                catch (JsonException ex)
                {
                    log.Warn($"[PLAYER TOOLS] The saved settings of '{id}' cannot be read ({ex.Message}); it is listed as not changed");
                    return new PlayerToolSettings();
                }
            }

            /// <summary>Same SQL as Database/Updates/Authentication/2026-12-03-00-Portal-Player-Tools.sql.</summary>
            private void EnsureTable(AuthDbContext context)
            {
                if (tableReady)
                    return;
                try
                {
                    context.Database.ExecuteSqlRaw(@"
                    CREATE TABLE IF NOT EXISTS `portal_player_tool` (
                      `tool_id` VARCHAR(100) NOT NULL,
                      `revision` INT NOT NULL,
                      `settings_json` TEXT NOT NULL,
                      `file_name` VARCHAR(255) NULL,
                      `html` MEDIUMTEXT NULL,
                      `html_size` INT NOT NULL DEFAULT 0,
                      `updated_by` VARCHAR(64) NULL,
                      `updated_at` DATETIME NOT NULL,
                      PRIMARY KEY (`tool_id`)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci");
                    tableReady = true;
                }
                catch (Exception ex)
                {
                    // It needs CREATE permission even when the table is there (made from the SQL file), so go on: the
                    // read or write that follows fails if the table really is missing.
                    log.Warn($"[PLAYER TOOLS] Could not create the player tools table: {ex.Message}");
                }
            }
        }
    }
}
