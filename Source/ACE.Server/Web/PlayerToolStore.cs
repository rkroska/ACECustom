using System;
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
        /// <summary>
        /// Goes up with every save, so two admins cannot overwrite each other unseen. A deleted or reset tool keeps its
        /// row (with no changes), so its next save never reuses an old revision.
        /// </summary>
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
        /// <summary>A tool's uploaded page and the revision it belongs to (null page = none). Throws when storage cannot be read.</summary>
        (int Revision, string Html) ReadHtml(string id);
        /// <summary>
        /// Saves one record. <paramref name="html"/> not null replaces the page; a record with no page (HtmlSize 0)
        /// removes it. Throws when storage cannot be written.
        /// </summary>
        void Write(PlayerToolRecord record, string html);
        /// <summary>
        /// Saves several records in one transaction: all of them or none. Pages are kept, or removed where a record has
        /// none. Throws when storage cannot be written.
        /// </summary>
        void WriteAll(IReadOnlyList<PlayerToolRecord> records);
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
        /// <summary>The caller may not make this change (trusting a page needs an Admin account).</summary>
        Forbidden,
        /// <summary>Storage could not be read or written. After a failed write it may still have been kept: reload first.</summary>
        Unavailable,
    }

    /// <summary>
    /// The tools admins added and their changes to the built-in and mod tools (ace_auth.portal_player_tool), read once and
    /// kept in memory; a save applies at once. Uploaded pages are read when first opened and kept until changed. When the
    /// rows cannot be read (or read back after a failed save), the tools are not Available: the portal's list and tool
    /// pages ask to try again, saving is refused (it could overwrite rows that were not seen) and reading is tried again
    /// later. One server process owns the rows, like the Menu Layout store.
    /// </summary>
    public sealed class PlayerToolStore
    {
        private static readonly log4net.ILog log = log4net.LogManager.GetLogger(typeof(PlayerToolStore));
        private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);
        /// <summary>Uploaded pages kept in memory, in characters, before the cache starts over.</summary>
        private const long MaxCachedChars = 32L * 1024 * 1024;
        private const int MaxReorder = 500;

        public const string TrustRefusedMessage =
            "Only an Admin account can let a page use the portal login. Leave 'Trusted' off, or ask an Admin.";

        public static PlayerToolStore Instance { get; internal set; } = new PlayerToolStore(new DatabaseStorage());

        private readonly IPlayerToolStorage storage;
        private readonly Func<DateTime> now;
        private readonly object gate = new object();
        private Dictionary<string, PlayerToolRecord> records;
        /// <summary>A write failed, so a row may or may not hold it: read them again before saving or serving a page.</summary>
        private bool unsure;
        private DateTime failedAt = DateTime.MinValue;

        private readonly object cacheGate = new object();
        private readonly Dictionary<string, (int Revision, string Html)> pages =
            new Dictionary<string, (int Revision, string Html)>(StringComparer.OrdinalIgnoreCase);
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

        /// <summary>
        /// An added page tool's uploaded HTML at <paramref name="revision"/>, the one its access was checked against; null
        /// when the tool has no page, is not known to be current, or has been saved again since.
        /// </summary>
        public string Html(string id, int revision) => Html(id, revision, out _);

        /// <summary>
        /// As <see cref="Html(string, int)"/>; <paramref name="unavailable"/> is true when the page could not be read (the
        /// rows are not known to be current, or storage failed): it may well exist, so the caller should ask to try again
        /// rather than say it is not there.
        /// </summary>
        public string Html(string id, int revision, out bool unavailable)
        {
            unavailable = false;
            PlayerToolRecord current;
            lock (gate)
            {
                if ((records == null || unsure) && now() - failedAt >= RetryAfter)
                    Load();
                if (records == null || unsure)
                {
                    unavailable = true;
                    return null;
                }
                if (!records.TryGetValue(id ?? "", out current) || current.HtmlSize <= 0 || current.Revision != revision)
                    return null;
            }
            lock (cacheGate)
            {
                if (pages.TryGetValue(current.Id, out var cached) && cached.Revision == revision)
                    return cached.Html;
            }
            (int Revision, string Html) read;
            try
            {
                read = storage.ReadHtml(current.Id);
            }
            catch (Exception ex)
            {
                log.Error($"[PLAYER TOOLS] Reading the page of '{current.Id}' failed", ex);
                unavailable = true;
                return null;
            }
            // The row moved on between the check and the read: the page may not match the access that was checked.
            if (read.Html == null || read.Revision != revision)
                return null;
            // Cached only while it is still the tool's page, so a read that finishes late cannot replace a newer page's
            // entry. Held through Cache: the lock order is gate, then cacheGate, as in a save.
            lock (gate)
            {
                if (records != null && !unsure && records.TryGetValue(current.Id, out var latest) && latest.Revision == revision)
                    Cache(current.Id, revision, read.Html);
            }
            return read.Html;
        }

        /// <summary>
        /// Adds a tool (<paramref name="adding"/>), or saves a change to one: the whole setup of a tool an admin added, or
        /// an admin's changes to a built-in or mod tool. <paramref name="change"/>.Revision must be the one loaded.
        /// <paramref name="mayTrust"/> is whether the caller may let a page run with the portal login (Admin accounts):
        /// without it, a page can only stay trusted while its HTML is not replaced.
        /// </summary>
        public PlayerToolSaveResult Save(string id, PlayerToolChange change, bool adding, string savedBy, bool mayTrust, out string error)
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
                var addedNow = current?.Settings?.Added == true;

                if (adding)
                {
                    if (!PlayerTools.IsUsableNewId(id, out error))
                        return PlayerToolSaveResult.Invalid;
                    // A row without changes is a deleted tool: its id can be used again (its revision keeps counting).
                    if (addedNow || modTool != null)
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
                    if (builtIn == null && modTool == null && !addedNow)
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
                var fileName = current?.FileName;
                var htmlSize = current?.HtmlSize ?? 0;
                PlayerToolSettings settings;
                // What the tool is now decides: a built-in or mod tool only ever takes changes, even over a row that
                // once held an added tool with its id.
                if (adding || (addedNow && builtIn == null && modTool == null))
                {
                    settings = AddedSettings(change, adding ? null : current, out html, out error);
                    if (settings == null)
                        return PlayerToolSaveResult.Invalid;

                    // Decided here, against the record this save replaces, so a check made before the lock cannot be
                    // outdated by a delete and a new upload in between.
                    if (settings.Trusted == true && !mayTrust
                        && (adding || html != null || current?.Settings?.Trusted != true))
                    {
                        error = TrustRefusedMessage;
                        return PlayerToolSaveResult.Forbidden;
                    }

                    if (adding)
                    {
                        // A deleted tool's leftover row says nothing about the new one.
                        fileName = null;
                        htmlSize = 0;
                    }
                    if (html != null)
                    {
                        fileName = PlayerTools.FitLine(change.FileName, PlayerTools.MaxFileNameLength);
                        if (fileName.Length == 0)
                            fileName = id + ".html";
                        htmlSize = Encoding.UTF8.GetByteCount(html);
                    }
                    else if (settings.Kind == PlayerToolKind.Link)
                    {
                        // A page tool turned into a link: its page goes.
                        fileName = null;
                        htmlSize = 0;
                    }
                }
                else
                {
                    settings = ChangesTo(change, builtIn, modTool, out error);
                    if (settings == null)
                        return PlayerToolSaveResult.Invalid;
                    // Changes have no page of their own.
                    fileName = null;
                    htmlSize = 0;
                    if (!PlayerTools.HasChanges(settings))
                    {
                        if (current == null || !PlayerTools.HasChanges(current.Settings))
                            return PlayerToolSaveResult.Saved; // nothing saved, nothing to save
                        return ClearRow(current, savedBy, "reset", out error);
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
                if (!Write(record, html, out error))
                    return PlayerToolSaveResult.Unavailable;
                log.Info($"[PLAYER TOOLS] '{id}' {(adding ? "added" : "saved")} by {savedBy} (revision {record.Revision})");
                return PlayerToolSaveResult.Saved;
            }
        }

        /// <summary>
        /// Deletes a tool an admin added, or resets a built-in or mod tool to how it comes. The row stays, with no
        /// changes, so the tool's revision keeps going up.
        /// </summary>
        public PlayerToolSaveResult Delete(string id, int revision, string savedBy, out string error)
        {
            id = id?.Trim().ToLowerInvariant() ?? "";
            lock (gate)
            {
                if (!Ready(out error))
                    return PlayerToolSaveResult.Unavailable;
                if (!records.TryGetValue(id, out var current) || !PlayerTools.HasChanges(current.Settings))
                {
                    error = "Nothing is saved for this tool. Reload the page.";
                    return PlayerToolSaveResult.NotFound;
                }
                if (current.Revision != revision)
                {
                    error = "Someone else saved this tool after you opened it. Reload the page and try again.";
                    return PlayerToolSaveResult.Stale;
                }
                return ClearRow(current, savedBy, current.Settings?.Added == true ? "deleted" : "reset", out error);
            }
        }

        /// <summary>
        /// Puts the tools in this order (first = top of the page). <paramref name="revisions"/> holds the revision the
        /// caller saw for each id it sends: if any tool was saved since, nothing changes (Stale). Ids not known are
        /// skipped; tools not named keep their order. A built-in or mod tool that lands on its own order keeps no saved
        /// change for it. All the rows are written in one transaction.
        /// </summary>
        public PlayerToolSaveResult Reorder(IReadOnlyList<string> ids, IReadOnlyDictionary<string, int> revisions, string savedBy, out string error)
        {
            if (ids == null || ids.Count == 0 || ids.Count > MaxReorder)
            {
                error = $"Send 1 to {MaxReorder} tool ids.";
                return PlayerToolSaveResult.Invalid;
            }
            if (revisions == null)
            {
                error = "Send the revision of each tool you put in order. Reload the page.";
                return PlayerToolSaveResult.Invalid;
            }
            var seenRevisions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in revisions)
                if (pair.Key != null)
                    seenRevisions[pair.Key.Trim()] = pair.Value;

            lock (gate)
            {
                if (!Ready(out error))
                    return PlayerToolSaveResult.Unavailable;

                var writes = new List<PlayerToolRecord>();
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
                    var added = current?.Settings?.Added == true && builtIn == null && modTool == null;
                    if (!added && builtIn == null && modTool == null)
                        continue;
                    if (!seenRevisions.TryGetValue(id, out var expected) || expected != (current?.Revision ?? 0))
                    {
                        error = "Someone else changed the tools after you opened the page. Reload it and put them in order again.";
                        return PlayerToolSaveResult.Stale;
                    }
                    order += 10;

                    // A built-in or mod tool only takes changes (see Save).
                    var settings = added ? Copy(current.Settings) : Copy(current?.Settings) ?? new PlayerToolSettings();
                    if (!added && settings.Added)
                        settings = new PlayerToolSettings();
                    var own = builtIn?.Order ?? modTool?.Order;
                    settings.Order = !added && own == order ? null : order;
                    if (current != null && current.Settings?.Order == settings.Order && current.Settings?.Added == settings.Added)
                        continue;
                    if (current == null && !PlayerTools.HasChanges(settings))
                        continue;

                    var keepsPage = added && current.HtmlSize > 0;
                    writes.Add(new PlayerToolRecord
                    {
                        Id = id,
                        Revision = (current?.Revision ?? 0) + 1,
                        Settings = settings,
                        FileName = keepsPage ? current.FileName : null,
                        HtmlSize = keepsPage ? current.HtmlSize : 0,
                        UpdatedBy = Fit(savedBy, 64),
                        UpdatedAt = now(),
                    });
                }

                if (writes.Count > 0)
                {
                    try
                    {
                        storage.WriteAll(writes);
                    }
                    catch (Exception ex)
                    {
                        log.Error("[PLAYER TOOLS] Saving the order failed", ex);
                        unsure = true;
                        Load();
                        error = "The order may not have been saved. Reload the page to see what is stored, and check the server log.";
                        return PlayerToolSaveResult.Unavailable;
                    }
                    foreach (var record in writes)
                    {
                        records[record.Id] = record;
                        if (record.HtmlSize == 0)
                            Uncache(record.Id);
                    }
                }
                log.Info($"[PLAYER TOOLS] Order saved by {savedBy} ({seen.Count} tools, {writes.Count} rows)");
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

        private bool Write(PlayerToolRecord record, string html, out string error)
        {
            error = null;
            try
            {
                storage.Write(record, html);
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
            if (html != null || record.HtmlSize == 0)
                Uncache(record.Id);
            return true;
        }

        /// <summary>Leaves the tool's row with no changes and no page, one revision on (a delete or a reset).</summary>
        private PlayerToolSaveResult ClearRow(PlayerToolRecord current, string savedBy, string what, out string error)
        {
            var record = new PlayerToolRecord
            {
                Id = current.Id,
                Revision = current.Revision + 1,
                Settings = new PlayerToolSettings(),
                UpdatedBy = Fit(savedBy, 64),
                UpdatedAt = now(),
            };
            if (!Write(record, null, out error))
                return PlayerToolSaveResult.Unavailable;
            log.Info($"[PLAYER TOOLS] '{current.Id}' {what} by {savedBy} (revision {record.Revision})");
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
                log.Error("[PLAYER TOOLS] Reading the saved tools failed; Player Tools asks to try again until they can be read", ex);
            }
        }

        // ------------------------------------------------------------------ the page cache

        private void Cache(string id, int revision, string html)
        {
            lock (cacheGate)
            {
                if (pages.Remove(id, out var old))
                    cachedChars -= old.Html.Length;
                if (cachedChars + html.Length > MaxCachedChars)
                {
                    pages.Clear();
                    cachedChars = 0;
                }
                pages[id] = (revision, html);
                cachedChars += html.Length;
            }
        }

        private void Uncache(string id)
        {
            lock (cacheGate)
            {
                if (pages.Remove(id, out var old))
                    cachedChars -= old.Html.Length;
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

            public (int Revision, string Html) ReadHtml(string id)
            {
                using var context = new AuthDbContext();
                EnsureTable(context);
                // One row, one query: the page comes with the revision it belongs to.
                var row = context.PortalPlayerTool.AsNoTracking().Where(r => r.ToolId == id)
                    .Select(r => new { r.Revision, r.Html }).FirstOrDefault();
                return row == null ? (0, null) : (row.Revision, row.Html);
            }

            public void Write(PlayerToolRecord record, string html)
            {
                using var context = new AuthDbContext();
                EnsureTable(context);
                var exists = context.PortalPlayerTool.AsNoTracking().Any(r => r.ToolId == record.Id);
                Stage(context, record, html, exists);
                context.SaveChanges();
            }

            public void WriteAll(IReadOnlyList<PlayerToolRecord> records)
            {
                using var context = new AuthDbContext();
                EnsureTable(context);
                var ids = records.Select(r => r.Id).ToList();
                var existing = new HashSet<string>(
                    context.PortalPlayerTool.AsNoTracking().Where(r => ids.Contains(r.ToolId)).Select(r => r.ToolId).ToList(),
                    StringComparer.OrdinalIgnoreCase);
                foreach (var record in records)
                    Stage(context, record, null, existing.Contains(record.Id));
                context.SaveChanges(); // one transaction: every row or none
            }

            /// <summary>
            /// Queues one row's insert or update without reading its page (up to 2 MB) back from the database. The page
            /// is replaced when <paramref name="html"/> is given, removed when the record has none, and otherwise kept.
            /// </summary>
            private static void Stage(AuthDbContext context, PlayerToolRecord record, string html, bool exists)
            {
                var settingsJson = JsonSerializer.Serialize(record.Settings, ModWebResponse.JsonOptions);
                var clearPage = html == null && record.HtmlSize <= 0;
                if (!exists)
                {
                    context.PortalPlayerTool.Add(new PortalPlayerTool
                    {
                        ToolId = record.Id,
                        Revision = record.Revision,
                        SettingsJson = settingsJson,
                        FileName = record.FileName,
                        Html = html,
                        HtmlSize = record.HtmlSize,
                        UpdatedBy = record.UpdatedBy,
                        UpdatedAt = record.UpdatedAt,
                    });
                    return;
                }

                var row = new PortalPlayerTool { ToolId = record.Id };
                var entry = context.PortalPlayerTool.Attach(row);
                row.Revision = record.Revision;
                row.SettingsJson = settingsJson;
                row.FileName = record.FileName;
                row.HtmlSize = record.HtmlSize;
                row.UpdatedBy = record.UpdatedBy;
                row.UpdatedAt = record.UpdatedAt;
                // The stub's values are not the stored ones, so name every column that changes.
                entry.Property(r => r.Revision).IsModified = true;
                entry.Property(r => r.SettingsJson).IsModified = true;
                entry.Property(r => r.FileName).IsModified = true;
                entry.Property(r => r.HtmlSize).IsModified = true;
                entry.Property(r => r.UpdatedBy).IsModified = true;
                entry.Property(r => r.UpdatedAt).IsModified = true;
                if (html != null || clearPage)
                {
                    row.Html = html;
                    entry.Property(r => r.Html).IsModified = true;
                }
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
