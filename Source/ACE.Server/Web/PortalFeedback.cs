using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using ACE.Database.Models.Auth;

using Microsoft.EntityFrameworkCore;

namespace ACE.Server.Web
{
    /// <summary>What a player sends. There is deliberately no account field: the account is the one in the login.</summary>
    public sealed class FeedbackInput
    {
        public string Type { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public uint? CharacterId { get; set; }
        public string Page { get; set; }
    }

    public enum FeedbackResult
    {
        Saved,
        Invalid,
        TooMany,
        NotFound,
    }

    /// <summary>Where reports are kept. The server uses the database; tests use memory.</summary>
    public interface IFeedbackStorage
    {
        int CountSince(uint accountId, DateTime since);
        void Add(PortalFeedbackReport report);
        /// <summary>One account's reports, newest first.</summary>
        List<PortalFeedbackReport> ForAccount(uint accountId, int take);
        /// <summary>Everybody's reports, newest first; a null filter matches all.</summary>
        (List<PortalFeedbackReport> Items, int Total) Search(string type, string status, int skip, int take);
        PortalFeedbackReport Get(int id);
        void Update(PortalFeedbackReport report);
        int CountWithStatus(string status);
    }

    /// <summary>
    /// Bug reports and ideas from the web portal. All text is stored as typed (minus control characters) and the portal
    /// only ever shows it as plain text.
    /// </summary>
    public sealed class PortalFeedback
    {
        public const int MaxTitle = 120;
        public const int MaxDescription = 4000;
        public const int MaxReply = 2000;
        public const int MaxPage = 200;
        public const int PerHour = 5;
        public const int PerDay = 20;
        public const int MineShown = 50;
        public const int PageSize = 25;
        public const string NewStatus = "New";

        public static readonly IReadOnlyList<string> Types = new[] { "Bug", "Idea", "Other" };
        public static readonly IReadOnlyList<string> Statuses = new[] { NewStatus, "Looking", "Planned", "Fixed", "Closed" };

        public static PortalFeedback Instance { get; internal set; } = new PortalFeedback(new DatabaseStorage());

        private readonly IFeedbackStorage storage;
        private readonly Func<DateTime> now;
        private readonly object gate = new object();

        public PortalFeedback(IFeedbackStorage storage, Func<DateTime> now = null)
        {
            this.storage = storage;
            this.now = now ?? (() => DateTime.UtcNow);
        }

        /// <param name="ownCharacters">The names of the sender's own characters by id.</param>
        public FeedbackResult Submit(uint accountId, string accountName, FeedbackInput input,
            IReadOnlyDictionary<uint, string> ownCharacters, out string error)
        {
            var type = Match(Types, input?.Type);
            var title = Clean(input?.Title, multiline: false);
            var description = Clean(input?.Description, multiline: true);

            error = type == null ? "Choose a type."
                : title.Length == 0 ? "Give your report a title."
                : title.Length > MaxTitle ? $"The title can be at most {MaxTitle} characters."
                : description.Length == 0 ? "Describe what happened."
                : description.Length > MaxDescription ? $"The description can be at most {MaxDescription} characters."
                : null;
            if (error != null)
                return FeedbackResult.Invalid;

            string character = null;
            if (input.CharacterId != null && !ownCharacters.TryGetValue(input.CharacterId.Value, out character))
            {
                error = "That character is not on your account.";
                return FeedbackResult.Invalid;
            }

            // Only a portal path is kept; anything else (a full address, script) is dropped, not refused.
            var page = Clean(input.Page, multiline: false);
            if (page.Length == 0 || page.Length > MaxPage || page[0] != '/')
                page = null;

            // The count and the insert are one step, so parallel requests cannot all slip under the limit.
            lock (gate)
            {
                var time = now();
                if (storage.CountSince(accountId, time.AddHours(-1)) >= PerHour)
                    error = $"You can send {PerHour} reports an hour. Please try again later.";
                else if (storage.CountSince(accountId, time.AddDays(-1)) >= PerDay)
                    error = $"You can send {PerDay} reports a day. Please try again tomorrow.";
                if (error != null)
                    return FeedbackResult.TooMany;

                storage.Add(new PortalFeedbackReport
                {
                    AccountId = accountId,
                    AccountName = accountName,
                    Type = type,
                    Title = title,
                    Description = description,
                    CharacterName = character,
                    Page = page,
                    Status = NewStatus,
                    CreatedAt = time,
                    UpdatedAt = time,
                });
            }
            return FeedbackResult.Saved;
        }

        public List<PortalFeedbackReport> Mine(uint accountId) => storage.ForAccount(accountId, MineShown);

        /// <summary>The staff list. An empty or unknown filter matches everything.</summary>
        public (List<PortalFeedbackReport> Items, int Total) Search(string type, string status, int page) =>
            storage.Search(Match(Types, type), Match(Statuses, status), (Math.Clamp(page, 1, 100_000) - 1) * PageSize, PageSize);

        /// <summary>Sets the status and the reply shown to the player (an empty reply removes it).</summary>
        public FeedbackResult Respond(int id, string status, string reply, string staffName, out string error)
        {
            var next = Match(Statuses, status);
            var text = Clean(reply, multiline: true);
            error = next == null ? "Choose a status."
                : text.Length > MaxReply ? $"The reply can be at most {MaxReply} characters."
                : null;
            if (error != null)
                return FeedbackResult.Invalid;

            var report = storage.Get(id);
            if (report == null)
            {
                error = "That report no longer exists.";
                return FeedbackResult.NotFound;
            }
            report.Status = next;
            report.Reply = text.Length == 0 ? null : text;
            report.UpdatedBy = staffName?.Length > 64 ? staffName.Substring(0, 64) : staffName;
            report.UpdatedAt = now();
            storage.Update(report);
            return FeedbackResult.Saved;
        }

        public int NewCount() => storage.CountWithStatus(NewStatus);

        private static string Match(IReadOnlyList<string> allowed, string value) =>
            allowed.FirstOrDefault(a => string.Equals(a, value?.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>Trims and drops control characters; a multiline text keeps its line breaks and tabs.</summary>
        private static string Clean(string value, bool multiline)
        {
            if (value == null)
                return "";
            var text = new StringBuilder(value.Length);
            foreach (var c in value.Replace("\r\n", "\n"))
            {
                if (!char.IsControl(c))
                    text.Append(c);
                else if (c == '\n' || c == '\t')
                    text.Append(multiline ? c : ' ');
            }
            return text.ToString().Trim();
        }

        /// <summary>ace_auth.portal_feedback_report, created on first use.</summary>
        private sealed class DatabaseStorage : IFeedbackStorage
        {
            private static readonly log4net.ILog log = log4net.LogManager.GetLogger(typeof(PortalFeedback));
            private bool tableReady;

            public int CountSince(uint accountId, DateTime since)
            {
                using var context = Open();
                return context.PortalFeedbackReport.Count(r => r.AccountId == accountId && r.CreatedAt > since);
            }

            public void Add(PortalFeedbackReport report)
            {
                using var context = Open();
                context.PortalFeedbackReport.Add(report);
                context.SaveChanges();
            }

            public List<PortalFeedbackReport> ForAccount(uint accountId, int take)
            {
                using var context = Open();
                return context.PortalFeedbackReport.AsNoTracking()
                    .Where(r => r.AccountId == accountId)
                    .OrderByDescending(r => r.Id).Take(take).ToList();
            }

            public (List<PortalFeedbackReport> Items, int Total) Search(string type, string status, int skip, int take)
            {
                using var context = Open();
                var query = context.PortalFeedbackReport.AsNoTracking().AsQueryable();
                if (type != null)
                    query = query.Where(r => r.Type == type);
                if (status != null)
                    query = query.Where(r => r.Status == status);
                return (query.OrderByDescending(r => r.Id).Skip(skip).Take(take).ToList(), query.Count());
            }

            public PortalFeedbackReport Get(int id)
            {
                using var context = Open();
                return context.PortalFeedbackReport.AsNoTracking().FirstOrDefault(r => r.Id == id);
            }

            public void Update(PortalFeedbackReport report)
            {
                using var context = Open();
                context.PortalFeedbackReport.Update(report);
                context.SaveChanges();
            }

            public int CountWithStatus(string status)
            {
                using var context = Open();
                return context.PortalFeedbackReport.Count(r => r.Status == status);
            }

            private AuthDbContext Open()
            {
                var context = new AuthDbContext();
                EnsureTable(context);
                return context;
            }

            /// <summary>Same SQL as Database/Updates/Authentication/2026-12-08-00-Portal-Feedback.sql.</summary>
            private void EnsureTable(AuthDbContext context)
            {
                if (tableReady)
                    return;
                try
                {
                    context.Database.ExecuteSqlRaw(@"
                    CREATE TABLE IF NOT EXISTS `portal_feedback_report` (
                      `id` INT NOT NULL AUTO_INCREMENT,
                      `account_id` INT UNSIGNED NOT NULL,
                      `account_name` VARCHAR(64) NULL,
                      `type` VARCHAR(8) NOT NULL,
                      `title` VARCHAR(120) NOT NULL,
                      `description` TEXT NOT NULL,
                      `character_name` VARCHAR(64) NULL,
                      `page` VARCHAR(200) NULL,
                      `status` VARCHAR(8) NOT NULL,
                      `reply` TEXT NULL,
                      `updated_by` VARCHAR(64) NULL,
                      `created_at` DATETIME NOT NULL,
                      `updated_at` DATETIME NOT NULL,
                      PRIMARY KEY (`id`),
                      KEY `ix_portal_feedback_account` (`account_id`, `created_at`),
                      KEY `ix_portal_feedback_status` (`status`)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci");
                    tableReady = true;
                }
                catch (Exception ex)
                {
                    // It needs CREATE permission even when the table is there (made from the SQL file), so go on: the
                    // read or write that follows fails if the table really is missing.
                    log.Warn($"[FEEDBACK] Could not create the report table: {ex.Message}");
                }
            }
        }
    }
}
