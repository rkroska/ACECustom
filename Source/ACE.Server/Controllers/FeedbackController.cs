using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Database;
using ACE.Database.Models.Auth;
using ACE.Server.Managers;

using Microsoft.AspNetCore.Mvc;

namespace ACE.Server.Web.Controllers
{
    /// <summary>
    /// Bug reports and ideas. Any signed-in account can send one and read its own; the account always comes from the
    /// login. Reading everybody's, and answering them, needs the Bug Reports staff page.
    /// </summary>
    [ApiController]
    [Route("api/feedback")]
    public class FeedbackController : BaseController
    {
        /// <summary>Test seam: the account's name and its characters by id.</summary>
        internal static Func<uint, (string AccountName, Dictionary<uint, string> Characters)> LookUpSender = accountId =>
            (DatabaseManager.Authentication.GetAccountById(accountId)?.AccountName,
             DatabaseManager.Shard.BaseDatabase.GetCharacters(accountId, false).ToDictionary(c => c.Id, c => c.Name));

        public sealed class ResponseInput
        {
            public string Status { get; set; }
            public string Reply { get; set; }
            /// <summary>The status and reply the staff page was showing.</summary>
            public string SeenStatus { get; set; }
            public string SeenReply { get; set; }
        }

        public sealed class ReadInput
        {
            /// <summary>The reply the player was shown.</summary>
            public string Reply { get; set; }
        }

        /// <summary>The sender's own reports, and the characters they can name in a new one.</summary>
        [HttpGet("mine")]
        public IActionResult Mine()
        {
            var accountId = CurrentAccountId;
            if (accountId == null)
                return Unauthorized();

            return Guard(() => Ok(new
            {
                reports = PortalFeedback.Instance.Mine(accountId.Value).Select(ForPlayer),
                characters = LookUpSender(accountId.Value).Characters
                    .OrderBy(c => c.Value).Select(c => new { id = c.Key, name = c.Value }),
            }));
        }

        /// <summary>The sender's replies they have not opened, for the menu and dashboard markers.</summary>
        [HttpGet("mine/unread")]
        public IActionResult Unread()
        {
            var accountId = CurrentAccountId;
            if (accountId == null)
                return Unauthorized();

            return Guard(() => Ok(new { count = PortalFeedback.Instance.UnreadReplies(accountId.Value) }));
        }

        [HttpPost("mine/{id:int}/read")]
        [RequestSizeLimit(32 * 1024)]
        public IActionResult Read(int id, [FromBody] ReadInput input)
        {
            var accountId = CurrentAccountId;
            if (accountId == null)
                return Unauthorized();

            return Guard(() =>
            {
                var saved = PortalFeedback.Instance.MarkReplyRead(accountId.Value, id, input?.Reply);
                return Ok(new { saved });
            });
        }

        [HttpPost]
        [RequestSizeLimit(32 * 1024)]
        public IActionResult Submit([FromBody] FeedbackInput input)
        {
            var accountId = CurrentAccountId;
            if (accountId == null)
                return Unauthorized();

            return Guard(() =>
            {
                var (accountName, characters) = LookUpSender(accountId.Value);
                var result = PortalFeedback.Instance.Submit(accountId.Value, accountName, input, characters, out var error);
                return Answer(result, error);
            });
        }

        [HttpGet("admin")]
        public IActionResult AdminList([FromQuery] string type, [FromQuery] string status, [FromQuery] int page = 1)
        {
            if (!HasPortalAccess(PortalPages.FeedbackAdmin))
                return Forbid();

            return Guard(() =>
            {
                var (items, total) = PortalFeedback.Instance.Search(type, status, page);
                return Ok(new
                {
                    items = items.Select(ForStaff),
                    total,
                    pageSize = PortalFeedback.PageSize,
                    newCount = PortalFeedback.Instance.NewCount(),
                });
            });
        }

        /// <summary>One report, for the link in the staff Discord post.</summary>
        [HttpGet("admin/{id:int}")]
        public IActionResult AdminGet(int id)
        {
            if (!HasPortalAccess(PortalPages.FeedbackAdmin))
                return Forbid();

            return Guard(() =>
            {
                var report = PortalFeedback.Instance.Find(id);
                return report == null ? NotFound(new { message = "That report does not exist." }) : Ok(ForStaff(report));
            });
        }

        [HttpGet("admin/new-count")]
        public IActionResult NewCount()
        {
            if (!HasPortalAccess(PortalPages.FeedbackAdmin))
                return Forbid();

            return Guard(() => Ok(new { count = PortalFeedback.Instance.NewCount() }));
        }

        [HttpPut("admin/{id:int}")]
        [RequestSizeLimit(32 * 1024)]
        public IActionResult Respond(int id, [FromBody] ResponseInput input)
        {
            var accountId = CurrentAccountId;
            if (accountId == null)
                return Unauthorized();
            if (!HasPortalAccess(PortalPages.FeedbackAdmin))
                return Forbid();

            return Guard(() =>
            {
                var staffName = LookUpSender(accountId.Value).AccountName;
                var result = PortalFeedback.Instance.Respond(id, input?.Status, input?.Reply, staffName, out var error,
                    (input?.SeenStatus, input?.SeenReply));
                return Answer(result, error);
            });
        }

        private IActionResult Answer(FeedbackResult result, string error) => result switch
        {
            FeedbackResult.Saved => Ok(new { saved = true }),
            FeedbackResult.TooMany => StatusCode(429, new { message = error }),
            FeedbackResult.NotFound => NotFound(new { message = error }),
            FeedbackResult.Changed => Conflict(new { message = error }),
            _ => BadRequest(new { message = error }),
        };

        private IActionResult Guard(Func<IActionResult> action)
        {
            try
            {
                return action();
            }
            catch (Exception ex)
            {
                Log.Error("[FEEDBACK] request failed", ex);
                return StatusCode(500, new { message = "Reports are unavailable right now. Please try again later." });
            }
        }

        /// <summary>What the sender sees: no account ids, and not which staff member answered.</summary>
        private static object ForPlayer(PortalFeedbackReport r) => new
        {
            id = r.Id,
            type = r.Type,
            title = r.Title,
            description = r.Description,
            character = r.CharacterName,
            page = r.Page,
            status = r.Status,
            reply = r.Reply,
            replyUnread = r.ReplyUnread,
            createdAt = Utc(r.CreatedAt),
            updatedAt = Utc(r.UpdatedAt),
        };

        private static object ForStaff(PortalFeedbackReport r) => new
        {
            id = r.Id,
            type = r.Type,
            title = r.Title,
            description = r.Description,
            account = r.AccountName,
            character = r.CharacterName,
            page = r.Page,
            status = r.Status,
            reply = r.Reply,
            updatedBy = r.UpdatedBy,
            createdAt = Utc(r.CreatedAt),
            updatedAt = Utc(r.UpdatedAt),
        };

        // The database drops the kind; without it the browser would read the time as its own local time.
        private static DateTime Utc(DateTime time) => DateTime.SpecifyKind(time, DateTimeKind.Utc);
    }
}
