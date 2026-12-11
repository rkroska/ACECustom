using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using ACE.Database.Models.Auth;
using ACE.Server.Managers;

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
        Changed,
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
        /// <summary>How many of the account's reports have a reply it has not opened.</summary>
        int CountUnreadReplies(uint accountId);
        /// <summary>
        /// Marks the reply as opened, if the report is that account's and its reply is still <paramref name="reply"/>.
        /// False when it is not. Changes nothing else.
        /// </summary>
        bool MarkReplyRead(uint accountId, int id, string reply);
        /// <summary>The titles of the account's reports with an unopened reply, newest first.</summary>
        List<string> UnreadReplyTitles(uint accountId);
        /// <summary>All of the account's reports with an unopened reply, whatever their age.</summary>
        List<PortalFeedbackReport> WithUnreadReply(uint accountId);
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

        /// <summary>Characters of the description quoted in the Discord post.</summary>
        public const int DiscordExcerpt = 300;

        public static PortalFeedback Instance { get; internal set; } =
            new PortalFeedback(new DatabaseStorage(), onSaved: PostToDiscord,
                onReply: r => PortalFeedbackNotices.ReplySaved(r.AccountId, r.Title));

        private static readonly log4net.ILog serviceLog = log4net.LogManager.GetLogger(typeof(PortalFeedback));

        private readonly IFeedbackStorage storage;
        private readonly Func<DateTime> now;
        private readonly Action<PortalFeedbackReport> onSaved;
        private readonly Action<PortalFeedbackReport> onReply;
        private readonly object gate = new object();

        public PortalFeedback(IFeedbackStorage storage, Func<DateTime> now = null, Action<PortalFeedbackReport> onSaved = null,
            Action<PortalFeedbackReport> onReply = null)
        {
            this.onReply = onReply;
            this.onSaved = onSaved;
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
            if (page.Length == 0 || page.Length > MaxPage || page[0] != '/' || page.StartsWith("//"))
                page = null;

            PortalFeedbackReport report;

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

                storage.Add(report = new PortalFeedbackReport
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

            // The report is saved: telling staff about it must not turn that into a failure.
            try
            {
                onSaved?.Invoke(report);
            }
            catch (Exception ex)
            {
                serviceLog.Warn($"[FEEDBACK] Could not announce report {report.Id}: {ex.Message}");
            }
            return FeedbackResult.Saved;
        }

        /// <summary>
        /// The staff post for a new report: type, title, character and the start of the description. Never the account.
        /// All of it is a player's text, so Discord formatting and masked links are taken out of it.
        /// </summary>
        internal static string DiscordText(PortalFeedbackReport report)
        {
            static string Plain(string text) => Discord.Format.Sanitize(text.Replace('[', '(').Replace(']', ')'));

            var excerpt = string.Join(" ", report.Description.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            if (excerpt.Length > DiscordExcerpt)
                excerpt = excerpt.Substring(0, DiscordExcerpt) + "...";

            // The link comes before the player's text, so cutting a long post never cuts it.
            var text = $"New {report.Type.ToLowerInvariant()} report #{report.Id}: {Plain(report.Title)}\n"
                + $"<{StaffUrl(report.Id)}>\n"
                + $"Character: {(report.CharacterName == null ? "none chosen" : Plain(report.CharacterName))}\n"
                + Plain(excerpt);
            return text.Length <= 2000 ? text : text.Substring(0, 2000);
        }

        private static void PostToDiscord(PortalFeedbackReport report)
        {
            var channel = ServerConfig.discord_feedback_channel.Value;
            if (channel <= 0)
                return;

            var text = DiscordText(report);
            // Not awaited: the sender's request does not wait for Discord.
            _ = Task.Run(async () =>
            {
                try
                {
                    await DiscordChatManager.SendDiscordChannelMessageWithoutPingsAsync(text, channel);
                }
                catch (Exception ex)
                {
                    serviceLog.Warn($"[FEEDBACK] Discord post failed: {ex.Message}");
                }
            });
        }

        public int UnreadReplies(uint accountId) => storage.CountUnreadReplies(accountId);

        /// <param name="reply">The reply the player was shown.</param>
        public bool MarkReplyRead(uint accountId, int id, string reply)
        {
            // Not between a staff save's read and write, which would put the marker back.
            lock (gate)
            {
                if (!storage.MarkReplyRead(accountId, id, reply))
                    return false;
                readCounts.AddOrUpdate(accountId, 1, (_, n) => n + 1);
                return true;
            }
        }

        /// <summary>
        /// Goes up each time the account opens a reply. A notice built from an earlier read of the unread replies is
        /// stale once this has moved, so it is checked again just before the notice is sent.
        /// </summary>
        public long ReadCount(uint accountId) => readCounts.TryGetValue(accountId, out var n) ? n : 0;

        /// <summary>
        /// Runs <paramref name="send"/> only if no reply was opened since <paramref name="readCount"/> was taken, under
        /// the same lock as <see cref="MarkReplyRead"/>, so a reply cannot be opened between the check and the send.
        /// Never waits for the lock (the caller is the world thread): returns false when it is busy, like a reply read.
        /// </summary>
        public bool SendIfNoneReadSince(uint accountId, long readCount, Action send)
        {
            if (!System.Threading.Monitor.TryEnter(gate))
                return false;
            try
            {
                if (ReadCount(accountId) != readCount)
                    return false;
                send();
                return true;
            }
            finally
            {
                System.Threading.Monitor.Exit(gate);
            }
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, long> readCounts = new();

        public List<string> UnreadReplyTitles(uint accountId) => storage.UnreadReplyTitles(accountId);

        /// <summary>
        /// The newest reports, plus every older one with an unopened reply: a reply that is not listed could never be
        /// opened, so the unread count would never clear. Newest first.
        /// </summary>
        public List<PortalFeedbackReport> Mine(uint accountId)
        {
            var newest = storage.ForAccount(accountId, MineShown);
            var shown = newest.Select(r => r.Id).ToHashSet();
            return newest.Concat(storage.WithUnreadReply(accountId).Where(r => shown.Add(r.Id)))
                .OrderByDescending(r => r.Id).ToList();
        }

        /// <summary>One report for staff, or null.</summary>
        public PortalFeedbackReport Find(int id) => id > 0 ? storage.Get(id) : null;

        /// <summary>The staff page showing just this report, on the public portal address.</summary>
        internal static string StaffUrl(int id) => PatchNotesManager.BuildPublicUrl($"feedback/manage?report={id}");

        /// <summary>The staff list. An empty or unknown filter matches everything.</summary>
        public (List<PortalFeedbackReport> Items, int Total) Search(string type, string status, int page) =>
            storage.Search(Match(Types, type), Match(Statuses, status), (Math.Clamp(page, 1, 100_000) - 1) * PageSize, PageSize);

        /// <summary>Sets the status and the reply shown to the player (an empty reply removes it).</summary>
        /// <param name="seen">What the staff member was looking at; a report that has changed since is not overwritten.</param>
        public FeedbackResult Respond(int id, string status, string reply, string staffName, out string error,
            (string Status, string Reply)? seen = null)
        {
            var next = Match(Statuses, status);
            var text = Clean(reply, multiline: true);
            error = next == null ? "Choose a status."
                : text.Length > MaxReply ? $"The reply can be at most {MaxReply} characters."
                : null;
            if (error != null)
                return FeedbackResult.Invalid;

            PortalFeedbackReport report;
            bool newReply;
            // The read, the check and the write are one step.
            lock (gate)
            {
                report = storage.Get(id);
                if (report == null)
                {
                    error = "That report no longer exists.";
                    return FeedbackResult.NotFound;
                }
                if (seen != null && (seen.Value.Status != report.Status || (seen.Value.Reply ?? "") != (report.Reply ?? "")))
                {
                    error = "Someone else changed this report, so nothing was saved. Check their change before saving again.";
                    return FeedbackResult.Changed;
                }
                report.Status = next;
                newReply = text.Length > 0 && text != report.Reply;
                // Only a new or changed reply is news to the player; a status change alone leaves the marker as it was.
                if (text.Length == 0)
                    report.ReplyUnread = false;
                else if (newReply)
                    report.ReplyUnread = true;
                report.Reply = text.Length == 0 ? null : text;
                report.UpdatedBy = staffName?.Length > 64 ? staffName.Substring(0, 64) : staffName;
                report.UpdatedAt = now();
                storage.Update(report);
            }

            if (newReply)
            {
                try
                {
                    onReply?.Invoke(report);
                }
                catch (Exception ex)
                {
                    serviceLog.Warn($"[FEEDBACK] Could not tell the player about the reply to report {report.Id}: {ex.Message}");
                }
            }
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

            public List<PortalFeedbackReport> WithUnreadReply(uint accountId)
            {
                using var context = Open();
                return context.PortalFeedbackReport.AsNoTracking()
                    .Where(r => r.AccountId == accountId && r.ReplyUnread)
                    .OrderByDescending(r => r.Id).ToList();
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

            public int CountUnreadReplies(uint accountId)
            {
                using var context = Open();
                return context.PortalFeedbackReport.Count(r => r.AccountId == accountId && r.ReplyUnread);
            }

            public bool MarkReplyRead(uint accountId, int id, string reply)
            {
                using var context = Open();
                var report = context.PortalFeedbackReport.Where(r => r.Id == id && r.AccountId == accountId);
                // Compared here: the column's collation would call a change of case or accents the same text.
                if (reply == null || !string.Equals(report.Select(r => r.Reply).FirstOrDefault(), reply, StringComparison.Ordinal))
                    return false;
                report.ExecuteUpdate(s => s.SetProperty(r => r.ReplyUnread, false));
                return true;
            }

            public List<string> UnreadReplyTitles(uint accountId)
            {
                using var context = Open();
                return context.PortalFeedbackReport.Where(r => r.AccountId == accountId && r.ReplyUnread)
                    .OrderByDescending(r => r.Id).Select(r => r.Title).ToList();
            }

            private AuthDbContext Open()
            {
                var context = new AuthDbContext();
                EnsureTable(context);
                return context;
            }

            private static bool HasReadMarker(AuthDbContext context) => context.Database.SqlQueryRaw<long>(
                @"SELECT COUNT(*) AS `Value` FROM information_schema.columns
                  WHERE table_schema = DATABASE() AND table_name = 'portal_feedback_report' AND column_name = 'reply_unread'")
                .AsEnumerable().Single() > 0;

            /// <summary>Same SQL as Database/Updates/Authentication/2026-12-08-00-Portal-Feedback.sql.</summary>
            private void EnsureTable(AuthDbContext context)
            {
                if (tableReady)
                    return;
                try
                {
                    // A finished table needs no DDL, so a login without CREATE (SQL file run by hand) is not asked for it.
                    if (HasReadMarker(context))
                    {
                        tableReady = true;
                        return;
                    }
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
                      `reply_unread` TINYINT(1) NOT NULL DEFAULT 0,
                      PRIMARY KEY (`id`),
                      KEY `ix_portal_feedback_account` (`account_id`, `created_at`),
                      KEY `ix_portal_feedback_status` (`status`)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci");
                    // A table made before replies had a read marker.
                    if (!HasReadMarker(context))
                        context.Database.ExecuteSqlRaw("ALTER TABLE `portal_feedback_report` ADD COLUMN `reply_unread` TINYINT(1) NOT NULL DEFAULT 0");
                    tableReady = true;
                }
                catch (Exception ex)
                {
                    // The read or write that follows fails if the table really is missing.
                    log.Warn($"[FEEDBACK] Could not create the report table: {ex.Message}");
                }
            }
        }
    }
}
