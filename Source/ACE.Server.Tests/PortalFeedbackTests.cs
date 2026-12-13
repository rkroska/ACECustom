using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;

using ACE.Database.Models.Auth;
using ACE.Server.Web;
using ACE.Server.Web.Controllers;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    [TestClass]
    public class PortalFeedbackTests
    {
        private sealed class MemoryStorage : IFeedbackStorage
        {
            public readonly List<PortalFeedbackReport> Rows = new();

            public int CountSince(uint accountId, DateTime since) => Rows.Count(r => r.AccountId == accountId && r.CreatedAt > since);
            public void Add(PortalFeedbackReport report) { report.Id = Rows.Count + 1; Rows.Add(report); }
            public List<PortalFeedbackReport> ForAccount(uint accountId, int take) =>
                Rows.Where(r => r.AccountId == accountId).OrderByDescending(r => r.Id).Take(take).ToList();
            public (List<PortalFeedbackReport> Items, int Total) Search(string type, string status, int skip, int take)
            {
                var found = Rows.Where(r => (type == null || r.Type == type) && (status == null || r.Status == status))
                    .OrderByDescending(r => r.Id).ToList();
                return (found.Skip(skip).Take(take).ToList(), found.Count);
            }
            // Copies, as the database gives: a change is only kept when it is written back.
            public PortalFeedbackReport Get(int id) => Copy(Rows.FirstOrDefault(r => r.Id == id));
            private static PortalFeedbackReport Copy(PortalFeedbackReport r) =>
                r == null ? null : JsonSerializer.Deserialize<PortalFeedbackReport>(JsonSerializer.Serialize(r));
            public void Update(PortalFeedbackReport report) => Rows[Rows.FindIndex(r => r.Id == report.Id)] = Copy(report);
            public int CountWithStatus(string status) => Rows.Count(r => r.Status == status);
            public int CountUnreadReplies(uint accountId) => Rows.Count(r => r.AccountId == accountId && r.ReplyUnread);
            public List<string> UnreadReplyTitles(uint accountId) =>
                Rows.Where(r => r.AccountId == accountId && r.ReplyUnread).OrderByDescending(r => r.Id).Select(r => r.Title).ToList();
            public List<PortalFeedbackReport> WithUnreadReply(uint accountId) =>
                Rows.Where(r => r.AccountId == accountId && r.ReplyUnread).OrderByDescending(r => r.Id).ToList();
            public bool MarkReplyRead(uint accountId, int id, string reply)
            {
                var row = Rows.FirstOrDefault(r => r.Id == id && r.AccountId == accountId && r.Reply == reply);
                if (row == null)
                    return false;
                row.ReplyUnread = false;
                return true;
            }
        }

        private static readonly Dictionary<uint, string> Characters = new() { [10] = "Mine" };

        private MemoryStorage storage;
        private DateTime time;
        private PortalFeedback feedback;

        [TestInitialize]
        public void Setup()
        {
            storage = new MemoryStorage();
            time = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
            feedback = new PortalFeedback(storage, () => time);
        }

        private static FeedbackInput Input(string title = "Door stuck", string description = "It will not open.") =>
            new() { Type = "bug", Title = title, Description = description };

        private FeedbackResult Send(FeedbackInput input, uint account = 1) =>
            feedback.Submit(account, "player", input, Characters, out _);

        [TestMethod]
        public void Submit_StoresTheReportAsNew()
        {
            var input = Input("  Door\r\nstuck\u0007 ", "line one\r\nline two");
            input.CharacterId = 10;
            input.Page = "/characters";

            Assert.AreEqual(FeedbackResult.Saved, Send(input));

            var row = storage.Rows.Single();
            Assert.AreEqual("Bug", row.Type);
            Assert.AreEqual("Door stuck", row.Title);
            Assert.AreEqual("line one\nline two", row.Description);
            Assert.AreEqual("Mine", row.CharacterName);
            Assert.AreEqual("/characters", row.Page);
            Assert.AreEqual("New", row.Status);
            Assert.AreEqual(1u, row.AccountId);
        }

        [TestMethod]
        public void Submit_RefusesBadInput()
        {
            Assert.AreEqual(FeedbackResult.Invalid, Send(null));
            Assert.AreEqual(FeedbackResult.Invalid, Send(new FeedbackInput { Type = "Rant", Title = "t", Description = "d" }));
            Assert.AreEqual(FeedbackResult.Invalid, Send(Input(title: "   ")));
            Assert.AreEqual(FeedbackResult.Invalid, Send(Input(title: new string('a', PortalFeedback.MaxTitle + 1))));
            Assert.AreEqual(FeedbackResult.Invalid, Send(Input(description: "")));
            Assert.AreEqual(FeedbackResult.Invalid, Send(Input(description: new string('a', PortalFeedback.MaxDescription + 1))));
            Assert.AreEqual(0, storage.Rows.Count);
        }

        [TestMethod]
        public void Submit_RefusesSomeoneElsesCharacter()
        {
            var input = Input();
            input.CharacterId = 99;

            Assert.AreEqual(FeedbackResult.Invalid, Send(input));
            Assert.AreEqual(0, storage.Rows.Count);
        }

        [TestMethod]
        public void Submit_DropsAPageThatIsNotAPortalPath()
        {
            var input = Input();
            input.Page = "https://example.com/";

            Assert.AreEqual(FeedbackResult.Saved, Send(input));
            Assert.IsNull(storage.Rows.Single().Page);
        }

        [TestMethod]
        public void Submit_LimitsEachAccountPerHourAndPerDay()
        {
            for (var i = 0; i < PortalFeedback.PerHour; i++)
                Assert.AreEqual(FeedbackResult.Saved, Send(Input()));
            Assert.AreEqual(FeedbackResult.TooMany, Send(Input()));
            // another account is not held back by this one
            Assert.AreEqual(FeedbackResult.Saved, Send(Input(), account: 2));

            while (storage.Rows.Count(r => r.AccountId == 1) < PortalFeedback.PerDay)
            {
                time = time.AddHours(2);
                for (var i = 0; i < PortalFeedback.PerHour; i++)
                    Send(Input());
            }
            time = time.AddHours(2);
            Assert.AreEqual(FeedbackResult.TooMany, Send(Input()));
            time = time.AddDays(1);
            Assert.AreEqual(FeedbackResult.Saved, Send(Input()));
        }

        [TestMethod]
        public void Respond_SetsStatusAndReply()
        {
            Send(Input());

            Assert.AreEqual(FeedbackResult.Saved, feedback.Respond(1, "fixed", " Done. ", "staff", out _));

            var row = storage.Rows.Single();
            Assert.AreEqual("Fixed", row.Status);
            Assert.AreEqual("Done.", row.Reply);
            Assert.AreEqual(0, feedback.NewCount());
            Assert.AreEqual(FeedbackResult.Invalid, feedback.Respond(1, "Gone", null, "staff", out _));
            Assert.AreEqual(FeedbackResult.Invalid, feedback.Respond(1, "Fixed", new string('a', PortalFeedback.MaxReply + 1), "staff", out _));
            Assert.AreEqual(FeedbackResult.NotFound, feedback.Respond(2, "Fixed", null, "staff", out _));
        }

        [TestMethod]
        public void Respond_DoesNotOverwriteSomebodyElsesChange()
        {
            Send(Input());
            Assert.AreEqual(FeedbackResult.Saved, feedback.Respond(1, "Looking", "Mine first.", "one", out _, ("New", null)));

            Assert.AreEqual(FeedbackResult.Changed, feedback.Respond(1, "Closed", "", "two", out _, ("New", null)));

            Assert.AreEqual("Mine first.", storage.Rows.Single().Reply);
            Assert.AreEqual(FeedbackResult.Saved, feedback.Respond(1, "Closed", "", "two", out _, ("Looking", "Mine first.")));
        }

        [TestMethod]
        public void Reply_IsUnreadUntilItsOwnerOpensIt()
        {
            Send(Input());

            feedback.Respond(1, "Looking", null, "staff", out _);
            Assert.AreEqual(0, feedback.UnreadReplies(1), "a status change alone is not a reply");

            feedback.Respond(1, "Looking", "On it.", "staff", out _);
            Assert.AreEqual(1, feedback.UnreadReplies(1));
            feedback.MarkReplyRead(2, 1, "On it.");
            Assert.AreEqual(1, feedback.UnreadReplies(1), "another account cannot clear it");
            Assert.IsFalse(feedback.MarkReplyRead(1, 1, "An older reply."));
            Assert.AreEqual(1, feedback.UnreadReplies(1), "only the reply that was shown is acknowledged");
            Assert.IsTrue(feedback.MarkReplyRead(1, 1, "On it."));
            Assert.AreEqual(0, feedback.UnreadReplies(1));

            feedback.Respond(1, "Fixed", "On it.", "staff", out _);
            Assert.AreEqual(0, feedback.UnreadReplies(1), "the same reply again is not news");
            feedback.Respond(1, "Fixed", "Done.", "staff", out _);
            Assert.AreEqual(1, feedback.UnreadReplies(1));
            feedback.Respond(1, "Fixed", "", "staff", out _);
            Assert.AreEqual(0, feedback.UnreadReplies(1));
        }

        [TestMethod]
        public void ReadCount_MovesOnlyWhenTheOwnerOpensAReply()
        {
            // The login notice compares this before and at send time, so a reply opened meanwhile is not announced.
            Send(Input());
            feedback.Respond(1, "Looking", "On it.", "staff", out _);
            Assert.AreEqual(0, feedback.ReadCount(1));

            feedback.MarkReplyRead(2, 1, "On it.");
            feedback.MarkReplyRead(1, 1, "Something else.");
            Assert.AreEqual(0, feedback.ReadCount(1), "a refused mark is not a read");
            Assert.AreEqual(0, feedback.ReadCount(2));

            Assert.IsTrue(feedback.MarkReplyRead(1, 1, "On it."));
            Assert.AreEqual(1, feedback.ReadCount(1));
        }

        [TestMethod]
        public void Mine_ListsEveryUnreadReply_EvenBeyondTheNewest()
        {
            var older = PortalFeedback.MineShown + 10;
            for (var i = 0; i < older; i++)
                storage.Add(new PortalFeedbackReport { AccountId = 1, Type = "Bug", Title = $"r{i}", Description = "d", Status = "New" });
            storage.Add(new PortalFeedbackReport { AccountId = 2, Type = "Bug", Title = "other", Description = "d", Status = "New" });
            feedback.Respond(1, "Looking", "Oldest reply.", "staff", out _);
            feedback.Respond(older, "Looking", "Newest reply.", "staff", out _);
            feedback.Respond(older + 1, "Looking", "Not yours.", "staff", out _);

            var mine = feedback.Mine(1);

            Assert.AreEqual(PortalFeedback.MineShown + 1, mine.Count);
            Assert.AreEqual(1, mine.Last().Id, "the old unread reply is listed, last");
            Assert.AreEqual(older, mine.First().Id);
            Assert.AreEqual(mine.Count, mine.Select(r => r.Id).Distinct().Count(), "no report twice");
            Assert.IsTrue(mine.All(r => r.AccountId == 1));
        }

        [TestMethod]
        public void Submit_AnnouncesSavedReportsOnly_AndSurvivesAFailedAnnouncement()
        {
            var announced = new List<PortalFeedbackReport>();
            feedback = new PortalFeedback(storage, () => time, r =>
            {
                announced.Add(r);
                throw new InvalidOperationException("Discord is down");
            });

            Assert.AreEqual(FeedbackResult.Invalid, Send(Input(title: " ")));
            for (var i = 0; i < PortalFeedback.PerHour; i++)
                Assert.AreEqual(FeedbackResult.Saved, Send(Input()));
            Assert.AreEqual(FeedbackResult.TooMany, Send(Input()));

            Assert.AreEqual(PortalFeedback.PerHour, announced.Count);
        }

        [TestMethod]
        public void DiscordPost_QuotesTheReportWithoutTheAccount()
        {
            var input = Input("[click](http://example.com) **now**", "first\nsecond " + new string('a', 5000));
            input.Description = input.Description.Substring(0, PortalFeedback.MaxDescription);
            input.CharacterId = 10;
            feedback.Submit(1, "secretaccount", input, Characters, out _);

            var text = PortalFeedback.DiscordText(storage.Rows.Single());

            StringAssert.StartsWith(text, "New bug report #1:");
            StringAssert.Contains(text, "Character: Mine");
            StringAssert.Contains(text, "#/feedback/manage?report=1>", "links to the report");
            StringAssert.Contains(text, "first second");
            Assert.IsFalse(text.Contains("secretaccount"));
            Assert.IsFalse(text.Contains("]("), "no masked links");
            Assert.IsFalse(text.Contains(" **now**"), "formatting is escaped");
            Assert.IsTrue(text.Length < 1000);
        }

        [TestMethod]
        public void Reply_TellsTheSenderOnlyWhenTheReplyIsNew_AndSurvivesAFailure()
        {
            var told = new List<(uint, string)>();
            feedback = new PortalFeedback(storage, () => time, onReply: r =>
            {
                told.Add((r.AccountId, r.Title));
                throw new InvalidOperationException("world not running");
            });
            Send(Input(), account: 7);

            Assert.AreEqual(FeedbackResult.Saved, feedback.Respond(1, "Looking", null, "staff", out _));
            Assert.AreEqual(0, told.Count, "a status change alone says nothing");
            Assert.AreEqual(FeedbackResult.Saved, feedback.Respond(1, "Looking", "On it.", "staff", out _));
            feedback.Respond(1, "Fixed", "On it.", "staff", out _);
            feedback.Respond(1, "Fixed", "", "staff", out _);

            Assert.AreEqual((7u, "Door stuck"), told.Single());
        }

        [TestMethod]
        public void InGameNotice_IsPlainAsciiAndNeverTheReply()
        {
            Assert.AreEqual("Staff replied to your report \"Door stuck\". Read it on the website under Report a bug.",
                PortalFeedbackNotices.Text(new[] { "Door stuck" }));

            var hostile = PortalFeedbackNotices.Text(new[] { "a\r\nb \u2014 \"c\" <Tell:IIDString:1:x>d\t" + new string('z', 200) });
            Assert.IsTrue(hostile.All(ch => ch >= ' ' && ch <= '~'), hostile);
            Assert.IsFalse(hostile.Contains('<'));
            StringAssert.Contains(hostile, "a b 'c' Tell:IIDString:1:xd z");
            StringAssert.Contains(hostile, "...\". Read it");
            Assert.IsTrue(hostile.Length < 160);

            StringAssert.StartsWith(PortalFeedbackNotices.Text(new[] { "\u00e9\u00e8" }), "Staff replied to your report. ");
            StringAssert.StartsWith(PortalFeedbackNotices.Text(new[] { "one", "two" }), "Staff replied to 2 of your reports.");
        }

        [TestMethod]
        public void Search_FiltersByTypeAndStatus()
        {
            Send(Input());
            Send(new FeedbackInput { Type = "Idea", Title = "t", Description = "d" });
            feedback.Respond(1, "Looking", null, "staff", out _);

            Assert.AreEqual(2, feedback.Search("", "", 1).Total);
            Assert.AreEqual("Idea", feedback.Search("Idea", null, 1).Items.Single().Type);
            Assert.AreEqual(1, feedback.Search(null, "Looking", 1).Items.Single().Id);
        }

        [TestMethod]
        public void Controller_UsesTheAccountInTheLogin()
        {
            var previous = PortalFeedback.Instance;
            var lookUp = FeedbackController.LookUpSender;
            try
            {
                PortalFeedback.Instance = feedback;
                FeedbackController.LookUpSender = id => ($"account{id}", Characters);
                Send(Input("theirs"), account: 2);
                var controller = new FeedbackController
                {
                    ControllerContext = new ControllerContext
                    {
                        HttpContext = new DefaultHttpContext
                        {
                            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "1") }, "test")),
                        },
                    },
                };

                Assert.IsInstanceOfType(controller.Submit(Input("mine")), typeof(OkObjectResult));
                var mine = JsonSerializer.Serialize(((OkObjectResult)controller.Mine()).Value);

                Assert.AreEqual(1u, storage.Rows.Last().AccountId);
                StringAssert.Contains(mine, "mine");
                Assert.IsFalse(mine.Contains("theirs"));
                Assert.IsFalse(mine.Contains("account1"));
            }
            finally
            {
                PortalFeedback.Instance = previous;
                FeedbackController.LookUpSender = lookUp;
            }
        }
    }
}
