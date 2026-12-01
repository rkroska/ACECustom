using System;
using System.Linq;
using System.Text.Json;

using ACE.Database.Models.Auth;

using Microsoft.EntityFrameworkCore;

namespace ACE.Server.Web
{
    /// <summary>The saved row: the layout as JSON, and a revision that goes up with every save.</summary>
    public sealed class ModMenuLayoutRecord
    {
        public int Revision { get; set; }
        public string Json { get; set; } = "";
    }

    /// <summary>Where the layout is kept. The server uses the database; tests use memory.</summary>
    public interface IModMenuLayoutStorage
    {
        /// <summary>The saved record, or null when nothing was ever saved. Throws when storage cannot be read.</summary>
        ModMenuLayoutRecord Read();
        /// <summary>Replaces the saved record. Throws when storage cannot be written.</summary>
        void Write(ModMenuLayoutRecord record, string savedBy);
    }

    public enum ModMenuSaveResult
    {
        Saved,
        /// <summary>The change was not valid.</summary>
        Invalid,
        /// <summary>Someone else saved since the caller loaded the layout.</summary>
        Stale,
        /// <summary>
        /// Storage could not be read or written. After a failed write it may still have been kept: reload before retrying.
        /// </summary>
        Unavailable,
    }

    /// <summary>
    /// The saved <see cref="ModMenuLayout"/>, read once and kept in memory; a save applies at once. When it cannot be
    /// read, the menu falls back to where the mods put their pages, saving is refused (it would overwrite a layout that
    /// was not seen) and reading is tried again later.
    /// </summary>
    public sealed class ModMenuLayoutStore
    {
        private static readonly log4net.ILog log = log4net.LogManager.GetLogger(typeof(ModMenuLayoutStore));
        private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

        public static ModMenuLayoutStore Instance { get; internal set; } = new ModMenuLayoutStore(new DatabaseStorage());

        private readonly IModMenuLayoutStorage storage;
        private readonly Func<DateTime> now;
        private readonly object gate = new object();
        private ModMenuLayout layout;
        private int revision;
        /// <summary>A write failed, so the row may or may not hold it: read it again before saving.</summary>
        private bool unsure;
        private DateTime failedAt = DateTime.MinValue;

        public ModMenuLayoutStore(IModMenuLayoutStorage storage, Func<DateTime> now = null)
        {
            this.storage = storage;
            this.now = now ?? (() => DateTime.UtcNow);
        }

        /// <summary>
        /// The layout in use. <paramref name="available"/> is false when it is not known to be the saved one: it could not
        /// be read, or not read again after a failed write. The menu still lists pages by it.
        /// </summary>
        public (ModMenuLayout Layout, int Revision, bool Available) Current()
        {
            lock (gate)
            {
                if ((layout == null || unsure) && now() - failedAt >= RetryAfter)
                    Load();
                return layout != null ? (layout, revision, !unsure) : (new ModMenuLayout(), 0, false);
            }
        }

        public ModMenuSaveResult Save(ModMenuLayoutChange change, string savedBy, out string error)
        {
            lock (gate)
            {
                // An admin asking to save is worth another try right away.
                if (layout == null || unsure)
                    Load();
                if (layout == null || unsure)
                {
                    error = "The saved layout cannot be read, so nothing was changed. Check the server log.";
                    return ModMenuSaveResult.Unavailable;
                }
                if (change.Revision != revision)
                {
                    error = "Someone else saved the layout after you opened it. Reload the page and make your change again.";
                    return ModMenuSaveResult.Stale;
                }
                var next = layout.With(change, out error);
                if (next == null)
                    return ModMenuSaveResult.Invalid;
                try
                {
                    storage.Write(new ModMenuLayoutRecord
                    {
                        Revision = revision + 1,
                        Json = JsonSerializer.Serialize(next, ModWebResponse.JsonOptions),
                    }, savedBy);
                }
                catch (Exception ex)
                {
                    log.Error("[MOD WEB] Saving the menu layout failed", ex);
                    // The database can keep a write it reported as failed (a connection lost during the commit).
                    unsure = true;
                    Load();
                    error = "The layout may not have been saved. Reload the page to see what is stored, and check the server log.";
                    return ModMenuSaveResult.Unavailable;
                }
                layout = next;
                revision++;
                log.Info($"[MOD WEB] Menu layout saved by {savedBy} (revision {revision}, {next.Pages.Count} placed pages)");
                return ModMenuSaveResult.Saved;
            }
        }

        private void Load()
        {
            try
            {
                var record = storage.Read();
                if (record == null)
                {
                    layout = new ModMenuLayout();
                    revision = 0;
                    unsure = false;
                    return;
                }
                // Throws on text that is not a layout, which leaves it in place for someone to repair.
                var read = JsonSerializer.Deserialize<ModMenuLayout>(record.Json, ModWebResponse.JsonOptions)
                    ?? throw new JsonException("The saved menu layout is empty.");
                layout = read.Cleaned();
                revision = record.Revision;
                unsure = false;
            }
            catch (Exception ex)
            {
                failedAt = now();
                log.Error("[MOD WEB] Reading the menu layout failed; mod pages are listed where their mods put them", ex);
            }
        }

        /// <summary>One row in ace_auth.portal_mod_menu_layout, created on first use.</summary>
        private sealed class DatabaseStorage : IModMenuLayoutStorage
        {
            private const int RowId = 1;
            private bool tableReady;

            public ModMenuLayoutRecord Read()
            {
                using var context = new AuthDbContext();
                EnsureTable(context);
                var row = context.PortalModMenuLayout.AsNoTracking().FirstOrDefault(r => r.Id == RowId);
                return row == null ? null : new ModMenuLayoutRecord { Revision = row.Revision, Json = row.LayoutJson };
            }

            public void Write(ModMenuLayoutRecord record, string savedBy)
            {
                using var context = new AuthDbContext();
                EnsureTable(context);
                var row = context.PortalModMenuLayout.FirstOrDefault(r => r.Id == RowId);
                if (row == null)
                    context.PortalModMenuLayout.Add(row = new PortalModMenuLayout { Id = RowId });
                row.Revision = record.Revision;
                row.LayoutJson = record.Json;
                row.UpdatedBy = savedBy?.Length > 64 ? savedBy.Substring(0, 64) : savedBy;
                row.UpdatedAt = DateTime.UtcNow;
                context.SaveChanges();
            }

            /// <summary>Same SQL as Database/Updates/Authentication/2026-11-30-00-Portal-Mod-Menu-Layout.sql.</summary>
            private void EnsureTable(AuthDbContext context)
            {
                if (tableReady)
                    return;
                try
                {
                    context.Database.ExecuteSqlRaw(@"
                    CREATE TABLE IF NOT EXISTS `portal_mod_menu_layout` (
                      `id` TINYINT UNSIGNED NOT NULL,
                      `revision` INT NOT NULL,
                      `layout_json` MEDIUMTEXT NOT NULL,
                      `updated_by` VARCHAR(64) NULL,
                      `updated_at` DATETIME NOT NULL,
                      PRIMARY KEY (`id`)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci");
                    tableReady = true;
                }
                catch (Exception ex)
                {
                    // It needs CREATE permission even when the table is there (made from the SQL file), so go on: the
                    // read or write that follows fails if the table really is missing.
                    log.Warn($"[MOD WEB] Could not create the menu layout table: {ex.Message}");
                }
            }
        }
    }
}
