using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;

using ACE.Entity.Enum;
using ACE.Server.Web;
using ACE.Server.Web.Controllers;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>The portal's Player Tools page: links, merging, the saved tools, mod tools and the controller.</summary>
    [TestClass]
    [DoNotParallelize] // PlayerToolStore.Instance and ModWeb's registrations are shared
    public class PlayerToolsTests
    {
        private PlayerToolStore original;

        [TestInitialize]
        public void Setup() => original = PlayerToolStore.Instance;

        [TestCleanup]
        public void Cleanup()
        {
            PlayerToolStore.Instance = original;
            ModWeb.Unregister("toolmod");
        }

        // ------------------------------------------------------------------ helpers

        private sealed class MemoryStorage : IPlayerToolStorage
        {
            public readonly Dictionary<string, PlayerToolRecord> Rows = new Dictionary<string, PlayerToolRecord>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> Pages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public bool FailReads;
            public bool FailWrites;
            /// <summary>The write is kept, but the caller is told it failed.</summary>
            public bool LoseWriteReplies;
            public int PageReads;
            /// <summary>Runs inside a page read, after the page was read and before it is returned.</summary>
            public Action OnPageRead;

            public List<PlayerToolRecord> ReadAll() =>
                FailReads ? throw new InvalidOperationException("down") : Rows.Values.Select(Copy).ToList();

            public (int Revision, string Html) ReadHtml(string id)
            {
                PageReads++;
                if (FailReads)
                    throw new InvalidOperationException("down");
                (int Revision, string Html) read = (Rows.TryGetValue(id, out var row) ? row.Revision : 0, Pages.TryGetValue(id, out var html) ? html : null);
                OnPageRead?.Invoke();
                return read;
            }

            public void Write(PlayerToolRecord record, string html)
            {
                if (FailWrites)
                    throw new InvalidOperationException("down");
                Apply(record, html);
                if (LoseWriteReplies)
                    throw new InvalidOperationException("connection lost");
            }

            public void WriteAll(IReadOnlyList<PlayerToolRecord> records)
            {
                if (FailWrites)
                    throw new InvalidOperationException("down"); // one transaction: nothing was kept
                foreach (var record in records)
                    Apply(record, null);
                if (LoseWriteReplies)
                    throw new InvalidOperationException("connection lost");
            }

            private void Apply(PlayerToolRecord record, string html)
            {
                Rows[record.Id] = Copy(record);
                if (html != null)
                    Pages[record.Id] = html;
                else if (record.HtmlSize <= 0)
                    Pages.Remove(record.Id);
            }

            private static PlayerToolRecord Copy(PlayerToolRecord r) => new PlayerToolRecord
            {
                Id = r.Id,
                Revision = r.Revision,
                Settings = JsonSerializer.Deserialize<PlayerToolSettings>(JsonSerializer.Serialize(r.Settings)),
                FileName = r.FileName,
                HtmlSize = r.HtmlSize,
                UpdatedBy = r.UpdatedBy,
                UpdatedAt = r.UpdatedAt,
            };
        }

        private static PlayerToolRecord Row(string id, PlayerToolSettings settings, int htmlSize = 0, int revision = 1) =>
            new PlayerToolRecord { Id = id, Revision = revision, Settings = settings, HtmlSize = htmlSize, FileName = htmlSize > 0 ? id + ".html" : null };

        private static PlayerToolChange NewPage(string id, string html = "<p>tool</p>", string title = "Tool") =>
            new PlayerToolChange { Id = id, Title = title, Kind = PlayerToolKind.Page, Html = html, FileName = id + ".html" };

        private static PlayerToolChange NewLink(string id, string url, string title = "Link") =>
            new PlayerToolChange { Id = id, Title = title, Kind = PlayerToolKind.Link, Url = url };

        /// <summary>The revision the manage page shows for each tool, as it sends with an order.</summary>
        private static Dictionary<string, int> Revisions(PlayerToolStore store) =>
            store.Tools().Tools.ToDictionary(t => t.Id, t => t.Revision, StringComparer.OrdinalIgnoreCase);

        private static PlayerToolsController Controller(string role = null)
        {
            var user = role == null
                ? new ClaimsPrincipal(new ClaimsIdentity())
                : new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, role), new Claim(ClaimTypes.Name, "tester") }, "test"));
            return new PlayerToolsController
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } },
            };
        }

        private static JsonElement Body(IActionResult result)
        {
            Assert.IsInstanceOfType<OkObjectResult>(result);
            return JsonDocument.Parse(JsonSerializer.Serialize(((OkObjectResult)result).Value)).RootElement;
        }

        private static string[] Ids(JsonElement body) =>
            body.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("id").GetString()).ToArray();

        // ------------------------------------------------------------------ links and ids

        [TestMethod]
        public void TryNormalizeLink_AllowsPortalPagesModFilesAndWebAddressesOnly()
        {
            var good = new Dictionary<string, string>
            {
                ["#/pets"] = "#/pets",
                ["  #/pet-breeding  "] = "#/pet-breeding",
                ["/mods/mymod/index.html"] = "/mods/mymod/index.html",
                ["/mods/mymod/"] = "/mods/mymod/",
                ["/mods/mymod/sub/page.html?x=1#top"] = "/mods/mymod/sub/page.html?x=1#top",
                ["https://example.com/guide?x=1"] = "https://example.com/guide?x=1",
                ["http://acpedia.org"] = "http://acpedia.org/",
                ["HTTPS://Example.com/A"] = "https://example.com/A",
            };
            foreach (var (url, expected) in good)
            {
                Assert.IsTrue(PlayerTools.TryNormalizeLink(url, out var normalized, out var error), url + ": " + error);
                Assert.AreEqual(expected, normalized, url);
            }

            var bad = new[]
            {
                null, "", "   ", "javascript:alert(1)", "JavaScript://example.com/%0aalert(1)", "data:text/html,<p>x</p>",
                "//evil.example/x", "/api/player-tools", "mods/x", "/mods/../api/auth", "ftp://example.com/", "https://",
                // A browser reads %2e as a dot, so these leave the folder of the mod they name (or name none).
                "/mods/toolmod/%2e%2e/guide.html", "/mods/toolmod/%2E%2e/x.html", "/mods/%2e%2e/api/auth", "/mods/./x.html",
                "/mods//x.html", "/mods/",
                "https://exa mple.com/", "#/x\ny", "/mods/x\\..\\y", "vbscript:x", new string('a', 10) + "#/x",
                "https://example.com/" + new string('a', PlayerTools.MaxUrlLength),
                // Short as typed, but too long once its letters are percent-encoded for storage.
                "https://example.com/" + new string('\u00e9', 100),
            };
            foreach (var url in bad)
            {
                Assert.IsFalse(PlayerTools.TryNormalizeLink(url, out var normalized, out var error), url);
                Assert.IsNull(normalized, url);
                Assert.IsFalse(string.IsNullOrEmpty(error), url);
            }
        }

        [TestMethod]
        public void IsUsableNewId_TakesLowerCaseNamesThatAreNotThePortalsOrABuiltIns()
        {
            foreach (var id in new[] { "loot-tracker", "a", "a1-b2", new string('x', 48) })
                Assert.IsTrue(PlayerTools.IsUsableNewId(id, out var error), id + ": " + error);

            foreach (var id in new[] { null, "", "-x", "Loot", "has space", "mod.key", "manage", "ORDER", "new", "admin", "aug-planner", new string('x', 49) })
            {
                Assert.IsFalse(PlayerTools.IsUsableNewId(id, out var error), id);
                Assert.IsFalse(string.IsNullOrEmpty(error), id);
            }
        }

        // ------------------------------------------------------------------ merging

        [TestMethod]
        public void Merge_AppliesChangesAndListsEveryKindOfTool_InPageOrder()
        {
            var saved = new List<PlayerToolRecord>
            {
                Row("aug-planner", new PlayerToolSettings { Title = "Plan Your Augs", Hidden = true, Order = 5 }),
                Row("guide", new PlayerToolSettings { Added = true, Title = "Guide", Kind = PlayerToolKind.Link, Url = "https://example.com/guide", Category = "Guides", Order = 1 }),
                Row("calc", new PlayerToolSettings { Added = true, Title = "Calc", Kind = PlayerToolKind.Page, Trusted = true, MinAccess = 0, Order = 1 }, htmlSize: 10),
                Row("upload", new PlayerToolSettings { Added = true, Title = "Upload", Kind = PlayerToolKind.Page, Order = 2 }, htmlSize: 10),
                Row("toolmod.board", new PlayerToolSettings { Title = "Renamed Board" }),
            };
            var mods = new List<ModWebTool>
            {
                new ModWebTool { Mod = "toolmod", Key = "board", Title = "Board", Url = "/mods/toolmod/board.html", Category = "Events", MinAccess = AccessLevel.Player, Order = 3 },
            };

            var tools = PlayerTools.Merge(saved, mods);

            CollectionAssert.AreEqual(new[] { "calc", "guide", "upload", "toolmod.board", "aug-planner" }, tools.Select(t => t.Id).ToArray());

            var guide = tools.Single(t => t.Id == "guide");
            Assert.AreEqual(PlayerToolKind.Link, guide.Kind);
            Assert.AreEqual("https://example.com/guide", guide.Url);
            Assert.IsTrue(guide.NewTab, "another website always opens in a new tab");
            Assert.AreEqual(PlayerToolSource.Admin, guide.Source);

            var calc = tools.Single(t => t.Id == "calc");
            Assert.AreEqual("/player-tools/calc", calc.Url);
            Assert.IsFalse(calc.Sandboxed, "an admin marked it trusted");
            Assert.AreEqual((AccessLevel?)AccessLevel.Player, calc.MinAccess);
            Assert.AreEqual(PlayerTools.DefaultCategory, calc.Category);

            var upload = tools.Single(t => t.Id == "upload");
            Assert.IsTrue(upload.Sandboxed, "an upload runs in a sandbox until an admin trusts it");
            Assert.IsNull(upload.MinAccess);

            var board = tools.Single(t => t.Id == "toolmod.board");
            Assert.AreEqual("Renamed Board", board.Title);
            Assert.AreEqual(PlayerToolKind.ModPage, board.Kind);
            Assert.AreEqual("/mods/toolmod/board.html", board.Url);
            Assert.AreEqual("Events", board.Category);
            Assert.AreEqual((AccessLevel?)AccessLevel.Player, board.MinAccess);
            Assert.AreEqual(PlayerToolSource.Mod, board.Source);
            Assert.IsTrue(board.Customized);

            var planner = tools.Single(t => t.Id == "aug-planner");
            Assert.AreEqual("Plan Your Augs", planner.Title);
            Assert.IsTrue(planner.Hidden);
            Assert.IsFalse(planner.Sandboxed, "built-in pages are server code");
            Assert.AreEqual(PlayerToolSource.BuiltIn, planner.Source);
        }

        [TestMethod]
        public void Merge_HidesALinkThatNoLongerPassesTheCheck_AndIgnoresRowsThatTakeAnotherToolsId()
        {
            var saved = new List<PlayerToolRecord>
            {
                Row("old-link", new PlayerToolSettings { Added = true, Title = "Old", Kind = PlayerToolKind.Link, Url = "javascript:alert(1)" }),
                Row("aug-planner", new PlayerToolSettings { Added = true, Title = "Fake planner", Kind = PlayerToolKind.Link, Url = "https://example.com/" }),
                Row("toolmod.board", new PlayerToolSettings { Added = true, Title = "Fake board", Kind = PlayerToolKind.Link, Url = "https://example.com/" }),
            };

            var tools = PlayerTools.Merge(saved, null);

            var old = tools.Single(t => t.Id == "old-link");
            Assert.IsTrue(old.Hidden);
            Assert.AreEqual("", old.Url);
            Assert.AreEqual("Aug Planner", tools.Single(t => t.Id == "aug-planner").Title);
            Assert.IsFalse(tools.Any(t => t.Id == "toolmod.board"));
            Assert.IsFalse(PlayerTools.VisibleTo(tools, AccessLevel.Admin).Any(t => t.Id == "old-link"));
        }

        [TestMethod]
        public void VisibleTo_ShowsEachLoginOnlyItsTools()
        {
            var saved = new List<PlayerToolRecord>
            {
                Row("open", new PlayerToolSettings { Added = true, Title = "Open", Kind = PlayerToolKind.Link, Url = "#/pets", MinAccess = -1 }),
                Row("players", new PlayerToolSettings { Added = true, Title = "Players", Kind = PlayerToolKind.Link, Url = "#/pets", MinAccess = 0 }),
                Row("staff", new PlayerToolSettings { Added = true, Title = "Staff", Kind = PlayerToolKind.Link, Url = "#/pets", MinAccess = 3 }),
                Row("hidden", new PlayerToolSettings { Added = true, Title = "Hidden", Kind = PlayerToolKind.Link, Url = "#/pets", Hidden = true }),
            };
            var tools = PlayerTools.Merge(saved, null).Where(t => t.Source == PlayerToolSource.Admin).ToList();

            string[] For(AccessLevel? caller) => PlayerTools.VisibleTo(tools, caller).Select(t => t.Id).OrderBy(id => id).ToArray();

            CollectionAssert.AreEqual(new[] { "open" }, For(null));
            CollectionAssert.AreEqual(new[] { "open", "players" }, For(AccessLevel.Player));
            CollectionAssert.AreEqual(new[] { "open", "players" }, For(AccessLevel.Sentinel));
            CollectionAssert.AreEqual(new[] { "open", "players", "staff" }, For(AccessLevel.Envoy));
            CollectionAssert.AreEqual(new[] { "open", "players", "staff" }, For(AccessLevel.Admin));
        }

        [TestMethod]
        public void Categories_FollowPageOrder_WithOneSpellingEach()
        {
            var tools = new List<PlayerTool>
            {
                new PlayerTool { Id = "a", Category = "Crafting" },
                new PlayerTool { Id = "b", Category = "Guides" },
                new PlayerTool { Id = "c", Category = "crafting" },
            };

            CollectionAssert.AreEqual(new[] { "Crafting", "Guides" }, PlayerTools.Categories(tools));
        }

        [TestMethod]
        public void TheAugPlannerShipsInsideTheServer()
        {
            var html = PlayerTools.BuiltInHtml("aug-planner");

            Assert.IsNotNull(html, "the EmbeddedResource LogicalName in ACE.Server.csproj must match BuiltIns' Resource");
            StringAssert.StartsWith(html.ToLowerInvariant(), "<!doctype html>");
            StringAssert.Contains(html, "Aug Planner");
            Assert.IsNull(PlayerTools.BuiltInHtml("no-such-tool"));
            foreach (var tool in PlayerTools.BuiltIns)
            {
                Assert.IsNotNull(PlayerTools.BuiltInHtml(tool.Id), tool.Id);
                Assert.IsTrue(PlayerTools.IdPattern.IsMatch(tool.Id), tool.Id);
            }
        }

        // ------------------------------------------------------------------ the store

        [TestMethod]
        public void Store_AddsAPageTool_AndItSurvivesARestart()
        {
            var storage = new MemoryStorage();
            var store = new PlayerToolStore(storage);

            var change = NewPage("Loot-Tracker", "<p>loot</p>", "  Loot Tracker  ");
            change.Category = "Crafting";
            change.Icon = "Hammer";
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, change, true, "admin", true, out var error), error);

            var again = new PlayerToolStore(storage);
            var (tools, available) = again.Tools();
            Assert.IsTrue(available);
            var tool = tools.Single(t => t.Id == "loot-tracker");
            Assert.AreEqual("Loot Tracker", tool.Title);
            Assert.AreEqual("Crafting", tool.Category);
            Assert.AreEqual("hammer", tool.Icon);
            Assert.AreEqual("/player-tools/loot-tracker", tool.Url);
            Assert.IsTrue(tool.Sandboxed);
            Assert.IsNull(tool.MinAccess);
            Assert.AreEqual(PlayerTools.DefaultAddedOrder, tool.Order);
            Assert.AreEqual("<p>loot</p>", again.Html("loot-tracker", 1));
            Assert.AreEqual(1, tool.Revision);

            var row = again.Current().Records.Single();
            Assert.AreEqual(1, row.Revision);
            Assert.AreEqual("Loot-Tracker.html", row.FileName);
            Assert.AreEqual(11, row.HtmlSize);
            Assert.AreEqual("admin", row.UpdatedBy);
        }

        [TestMethod]
        public void Store_RefusesBadTools_AndSavesNothing()
        {
            var store = new PlayerToolStore(new MemoryStorage());
            PlayerToolChange With(Action<PlayerToolChange> edit)
            {
                var change = NewPage("t1");
                edit(change);
                return change;
            }

            var bad = new[]
            {
                With(c => c.Title = "  "),
                With(c => c.Id = "Bad Id"),
                With(c => c.Id = "manage"),
                With(c => c.Id = "aug-planner"),
                With(c => c.Id = "mod.key"),
                With(c => c.Id = null),
                With(c => c.Html = null),
                With(c => c.Html = "   "),
                With(c => c.Html = "a\0b"),
                With(c => c.Html = new string('a', PlayerTools.MaxHtmlBytes + 1)),
                With(c => c.Kind = null),
                With(c => c.Kind = "other"),
                With(c => c.MinAccess = 6),
                With(c => c.MinAccess = -2),
                With(c => c.Order = -1),
                With(c => c.Order = PlayerTools.MaxOrder + 1),
                NewLink("l1", "javascript:alert(1)"),
                NewLink("l1", ""),
                With(c => { c.Kind = PlayerToolKind.Link; c.Url = "https://example.com/"; }),
            };
            foreach (var change in bad)
            {
                Assert.AreEqual(PlayerToolSaveResult.Invalid, store.Save(null, change, true, "admin", true, out var error), JsonSerializer.Serialize(change));
                Assert.IsFalse(string.IsNullOrEmpty(error), JsonSerializer.Serialize(change));
            }
            Assert.AreEqual(PlayerToolSaveResult.Invalid, store.Save(null, null, true, "admin", true, out _));

            Assert.AreEqual(0, store.Current().Records.Count);
        }

        [TestMethod]
        public void Store_RefusesASecondToolWithTheSameId()
        {
            var store = new PlayerToolStore(new MemoryStorage());
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("t1"), true, "one", true, out _));

            Assert.AreEqual(PlayerToolSaveResult.Invalid, store.Save(null, NewLink("T1", "#/pets"), true, "two", true, out var error));

            StringAssert.Contains(error, "already exists");
            Assert.AreEqual(PlayerToolKind.Page, store.Tools().Tools.Single(t => t.Id == "t1").Kind);
        }

        [TestMethod]
        public void Store_ChangesToABuiltIn_KeepOnlyWhatDiffers_AndGoingBackLeavesNoChange()
        {
            var store = new PlayerToolStore(new MemoryStorage());

            var change = new PlayerToolChange { Title = "Aug Planner", Category = "Planning", Featured = true, Hidden = false, MinAccess = -1 };
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save("aug-planner", change, false, "admin", true, out var error), error);

            var row = store.Current().Records.Single();
            Assert.IsNull(row.Settings.Title, "the title it comes with is not stored");
            Assert.IsNull(row.Settings.MinAccess, "nor its own level");
            Assert.IsNull(row.Settings.Hidden);
            Assert.AreEqual("Planning", row.Settings.Category);
            Assert.IsTrue(row.Settings.Featured == true);
            var tool = store.Tools().Tools.Single(t => t.Id == "aug-planner");
            Assert.AreEqual("Planning", tool.Category);
            Assert.IsTrue(tool.Featured);
            Assert.IsTrue(tool.Customized);

            // Back to how it comes: no change is left, and the row keeps counting revisions.
            var back = new PlayerToolChange { Revision = 1, Title = "Aug Planner", Category = "augmentations", Featured = false };
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save("aug-planner", back, false, "admin", true, out error), error);
            row = store.Current().Records.Single();
            Assert.IsFalse(PlayerTools.HasChanges(row.Settings));
            Assert.AreEqual(2, row.Revision);
            tool = store.Tools().Tools.Single(t => t.Id == "aug-planner");
            Assert.IsFalse(tool.Customized);
            Assert.AreEqual("Augmentations", tool.Category);

            // Nothing saved and nothing to save: no write at all.
            var fresh = new PlayerToolStore(new MemoryStorage());
            Assert.AreEqual(PlayerToolSaveResult.Saved, fresh.Save("aug-planner", new PlayerToolChange { Title = "Aug Planner" }, false, "admin", true, out _));
            Assert.AreEqual(0, fresh.Current().Records.Count);
        }

        [TestMethod]
        public void Store_ABuiltInsPageCannotBeReplaced()
        {
            var store = new PlayerToolStore(new MemoryStorage());
            var attempts = new[]
            {
                new PlayerToolChange { Title = "X", Html = "<p>mine</p>" },
                new PlayerToolChange { Title = "X", Url = "https://example.com/" },
                new PlayerToolChange { Title = "X", Kind = PlayerToolKind.Link },
                new PlayerToolChange { Title = "X", Trusted = false },
            };
            foreach (var change in attempts)
                Assert.AreEqual(PlayerToolSaveResult.Invalid, store.Save("aug-planner", change, false, "admin", true, out _), JsonSerializer.Serialize(change));
            Assert.AreEqual(PlayerToolSaveResult.NotFound, store.Save("no-such-tool", new PlayerToolChange { Title = "X" }, false, "admin", true, out _));
            Assert.AreEqual(0, store.Current().Records.Count);
        }

        [TestMethod]
        public void Store_ARowThatHeldAnAddedToolUnderABuiltInsId_IsNotApplied_AndTheFirstChangeReplacesIt()
        {
            // An admin's tool whose id a later server version gave to a built-in.
            var storage = new MemoryStorage();
            storage.Rows["aug-planner"] = Row("aug-planner", new PlayerToolSettings { Added = true, Title = "Mine", Kind = PlayerToolKind.Page }, htmlSize: 8);
            storage.Pages["aug-planner"] = "<p>x</p>";
            var store = new PlayerToolStore(storage);

            var planner = store.Tools().Tools.Single(t => t.Id == "aug-planner");
            Assert.AreEqual("Aug Planner", planner.Title);
            Assert.AreEqual(PlayerToolSource.BuiltIn, planner.Source);

            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save("aug-planner", new PlayerToolChange { Revision = 1, Category = "Planning" }, false, "admin", true, out var error), error);

            var row = storage.Rows["aug-planner"];
            Assert.IsFalse(row.Settings.Added);
            Assert.AreEqual(0, row.HtmlSize);
            Assert.IsFalse(storage.Pages.ContainsKey("aug-planner"));
            Assert.AreEqual("Planning", store.Tools().Tools.Single(t => t.Id == "aug-planner").Category);
        }

        [TestMethod]
        public void Store_RefusesASaveBasedOnAnOlderRevision()
        {
            var store = new PlayerToolStore(new MemoryStorage());
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save("aug-planner", new PlayerToolChange { Category = "First" }, false, "one", true, out _));

            var result = store.Save("aug-planner", new PlayerToolChange { Revision = 0, Category = "Second" }, false, "two", true, out var error);

            Assert.AreEqual(PlayerToolSaveResult.Stale, result);
            StringAssert.Contains(error, "Reload");
            Assert.AreEqual("First", store.Tools().Tools.Single(t => t.Id == "aug-planner").Category);
        }

        [TestMethod]
        public void Store_APageReadThatFinishesLate_DoesNotReplaceANewerCachedPage()
        {
            var storage = new MemoryStorage();
            var store = new PlayerToolStore(storage);
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("t1", "<p>one</p>"), true, "admin", true, out _));

            // While one request reads revision 1, the page is replaced, and revision 2 is read and kept.
            storage.OnPageRead = () =>
            {
                storage.OnPageRead = null;
                var upload = NewPage("t1", "<p>two</p>");
                upload.Id = null;
                upload.Revision = 1;
                Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save("t1", upload, false, "admin", true, out var error), error);
                Assert.AreEqual("<p>two</p>", store.Html("t1", 2));
            };
            Assert.AreEqual("<p>one</p>", store.Html("t1", 1), "the request gets the page whose access it checked");

            var reads = storage.PageReads;
            Assert.AreEqual("<p>two</p>", store.Html("t1", 2));
            Assert.AreEqual(reads, storage.PageReads, "revision 2 is still kept: the late read did not replace it");
        }

        [TestMethod]
        public void Store_EditingAnAddedPage_KeepsItsPageUntilANewOneIsUploaded()
        {
            var storage = new MemoryStorage();
            var store = new PlayerToolStore(storage);
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("t1", "<p>one</p>"), true, "admin", true, out _));
            Assert.AreEqual("<p>one</p>", store.Html("t1", 1));
            Assert.AreEqual("<p>one</p>", store.Html("t1", 1));
            Assert.AreEqual(1, storage.PageReads, "a page is read once, then kept");

            var rename = new PlayerToolChange { Revision = 1, Title = "Renamed", Kind = PlayerToolKind.Page };
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save("t1", rename, false, "admin", true, out var error), error);
            Assert.AreEqual("Renamed", store.Tools().Tools.Single(t => t.Id == "t1").Title);
            Assert.IsNull(store.Html("t1", 1), "a page is only given for the revision whose access was checked");
            Assert.AreEqual("<p>one</p>", store.Html("t1", 2));
            Assert.AreEqual("t1.html", store.Current().Records.Single().FileName);

            var upload = NewPage("t1", "<p>two</p>", "Renamed");
            upload.Id = null;
            upload.Revision = 2;
            upload.FileName = "two.html";
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save("t1", upload, false, "admin", true, out error), error);
            Assert.AreEqual("<p>two</p>", store.Html("t1", 3));
            Assert.AreEqual("two.html", store.Current().Records.Single().FileName);

            // A save between the access check and the read: the stored row is newer than the one checked.
            var other = new PlayerToolStore(storage);
            Assert.AreEqual(3, other.Current().Records.Single().Revision);
            storage.Rows["t1"].Revision = 4;
            storage.Pages["t1"] = "<p>secret</p>";
            Assert.IsNull(other.Html("t1", 3));
        }

        [TestMethod]
        public void Store_TurningAPageIntoALink_DropsThePage()
        {
            var storage = new MemoryStorage();
            var store = new PlayerToolStore(storage);
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("t1"), true, "admin", true, out _));

            var link = new PlayerToolChange { Revision = 1, Title = "Now a link", Kind = PlayerToolKind.Link, Url = "https://example.com/" };
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save("t1", link, false, "admin", true, out var error), error);

            Assert.IsFalse(storage.Pages.ContainsKey("t1"));
            Assert.IsNull(store.Html("t1", 2));
            var tool = store.Tools().Tools.Single(t => t.Id == "t1");
            Assert.AreEqual(PlayerToolKind.Link, tool.Kind);
            Assert.IsTrue(tool.NewTab);
            var row = store.Current().Records.Single();
            Assert.AreEqual(0, row.HtmlSize);
            Assert.IsNull(row.FileName);
        }

        [TestMethod]
        public void Store_DeleteRemovesAnAddedTool_AndResetsABuiltIn()
        {
            var storage = new MemoryStorage();
            var store = new PlayerToolStore(storage);
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("t1"), true, "admin", true, out _));
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save("aug-planner", new PlayerToolChange { Title = "Planner" }, false, "admin", true, out _));

            Assert.AreEqual(PlayerToolSaveResult.Stale, store.Delete("t1", 0, "admin", out _));
            Assert.AreEqual(PlayerToolSaveResult.NotFound, store.Delete("never-saved", 0, "admin", out _));

            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Delete("T1", 1, "admin", out var error), error);
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Delete("aug-planner", 1, "admin", out error), error);

            // The rows stay, with no changes and no page, so the next save of either id gets a new revision.
            Assert.AreEqual(2, storage.Rows.Count);
            Assert.IsTrue(storage.Rows.Values.All(r => !PlayerTools.HasChanges(r.Settings) && r.Revision == 2 && r.HtmlSize == 0));
            Assert.AreEqual(0, storage.Pages.Count);
            Assert.IsNull(store.Html("t1", 1));
            Assert.IsNull(store.Html("t1", 2));
            var tools = store.Tools().Tools;
            Assert.IsFalse(tools.Any(t => t.Id == "t1"));
            Assert.AreEqual("Aug Planner", tools.Single(t => t.Id == "aug-planner").Title);

            // Nothing is left to delete or reset.
            Assert.AreEqual(PlayerToolSaveResult.NotFound, store.Delete("t1", 2, "admin", out _));
            Assert.AreEqual(PlayerToolSaveResult.NotFound, store.Delete("aug-planner", 2, "admin", out _));
            Assert.AreEqual(PlayerToolSaveResult.NotFound, store.Save("t1", new PlayerToolChange { Revision = 2, Title = "Back", Kind = PlayerToolKind.Page }, false, "admin", true, out _));
        }

        [TestMethod]
        public void Store_ADeletedOrResetToolNeverGetsAnOldRevisionBack()
        {
            var storage = new MemoryStorage();
            var store = new PlayerToolStore(storage);

            // Another manager opened the tool at revision 1; meanwhile it is deleted and added again.
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("t1", "<p>one</p>"), true, "a", true, out _));
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Delete("t1", 1, "b", out _));
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("t1", "<p>two</p>"), true, "b", true, out var error), error);
            Assert.AreEqual(3, storage.Rows["t1"].Revision);
            Assert.AreEqual(PlayerToolSaveResult.Stale, store.Save("t1", new PlayerToolChange { Revision = 1, Title = "Old", Kind = PlayerToolKind.Page }, false, "a", true, out _));
            Assert.AreEqual(PlayerToolSaveResult.Stale, store.Delete("t1", 1, "a", out _));
            Assert.AreEqual("<p>two</p>", store.Html("t1", 3));
            Assert.AreEqual(PlayerTools.DefaultAddedOrder, store.Tools().Tools.Single(t => t.Id == "t1").Order, "nothing of the deleted tool carries over");

            // The same for a built-in tool that is reset and changed again.
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save("aug-planner", new PlayerToolChange { Category = "A" }, false, "a", true, out _));
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Delete("aug-planner", 1, "b", out _));
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save("aug-planner", new PlayerToolChange { Revision = 2, Category = "B" }, false, "b", true, out error), error);
            Assert.AreEqual(PlayerToolSaveResult.Stale, store.Save("aug-planner", new PlayerToolChange { Revision = 1, Category = "Old" }, false, "a", true, out _));
            Assert.AreEqual("B", store.Tools().Tools.Single(t => t.Id == "aug-planner").Category);
        }

        [TestMethod]
        public void Store_OnlyAnAdminTrustsAPage_ButAnyManagerCanKeepOrRemoveTrust()
        {
            var store = new PlayerToolStore(new MemoryStorage());
            var trusted = NewPage("calc", "<p>calc</p>");
            trusted.Trusted = true;

            Assert.AreEqual(PlayerToolSaveResult.Forbidden, store.Save(null, trusted, true, "dev", false, out var error));
            StringAssert.Contains(error, "Admin");
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, trusted, true, "admin", true, out error), error);

            // Renaming keeps the trust an Admin gave...
            var rename = new PlayerToolChange { Revision = 1, Title = "Calc 2", Kind = PlayerToolKind.Page, Trusted = true };
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save("calc", rename, false, "dev", false, out error), error);
            // ...but a new page is not trusted without an Admin...
            var upload = new PlayerToolChange { Revision = 2, Title = "Calc 2", Kind = PlayerToolKind.Page, Trusted = true, Html = "<p>new</p>" };
            Assert.AreEqual(PlayerToolSaveResult.Forbidden, store.Save("calc", upload, false, "dev", false, out _));
            // ...and trust taken away stays away until an Admin gives it back.
            upload.Trusted = false;
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save("calc", upload, false, "dev", false, out error), error);
            var again = new PlayerToolChange { Revision = 3, Title = "Calc 2", Kind = PlayerToolKind.Page, Trusted = true };
            Assert.AreEqual(PlayerToolSaveResult.Forbidden, store.Save("calc", again, false, "dev", false, out _));

            var tool = store.Tools().Tools.Single(t => t.Id == "calc");
            Assert.IsTrue(tool.Sandboxed);
            Assert.AreEqual("<p>new</p>", store.Html("calc", 3));
        }

        [TestMethod]
        public void Store_Reorder_SavesWhatMoved_AndABuiltInBackInItsOwnPlaceKeepsNoRow()
        {
            var storage = new MemoryStorage();
            var store = new PlayerToolStore(storage);
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("b-tool", title: "B"), true, "admin", true, out _));
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("a-tool", title: "A"), true, "admin", true, out _));
            CollectionAssert.AreEqual(new[] { "aug-planner", "a-tool", "b-tool" }, store.Tools().Tools.Select(t => t.Id).ToArray());

            Assert.AreEqual(PlayerToolSaveResult.Saved,
                store.Reorder(new[] { "b-tool", "unknown", "AUG-PLANNER", "b-tool", "a-tool" }, Revisions(store), "admin", out var error), error);

            CollectionAssert.AreEqual(new[] { "b-tool", "aug-planner", "a-tool" }, store.Tools().Tools.Select(t => t.Id).ToArray());
            Assert.AreEqual((int?)20, storage.Rows["aug-planner"].Settings.Order);

            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Reorder(new[] { "aug-planner", "b-tool", "a-tool" }, Revisions(store), "admin", out error), error);

            CollectionAssert.AreEqual(new[] { "aug-planner", "b-tool", "a-tool" }, store.Tools().Tools.Select(t => t.Id).ToArray());
            Assert.IsFalse(PlayerTools.HasChanges(storage.Rows["aug-planner"].Settings), "at its own order the planner has no change left");
            Assert.IsFalse(store.Tools().Tools.Single(t => t.Id == "aug-planner").Customized);
            Assert.AreEqual(2, storage.Rows["a-tool"].Revision, "a tool that did not move is not saved again");

            Assert.AreEqual(PlayerToolSaveResult.Invalid, store.Reorder(new string[0], Revisions(store), "admin", out _));
            Assert.AreEqual(PlayerToolSaveResult.Invalid, store.Reorder(null, Revisions(store), "admin", out _));
            Assert.AreEqual(PlayerToolSaveResult.Invalid, store.Reorder(new[] { "a-tool" }, null, "admin", out _));
        }

        [TestMethod]
        public void Store_RefusesAnOrderMadeFromAnOldList()
        {
            var storage = new MemoryStorage();
            var store = new PlayerToolStore(storage);
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("b-tool", title: "B"), true, "admin", true, out _));
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("a-tool", title: "A"), true, "admin", true, out _));
            var seen = Revisions(store);

            // Another manager puts them in order first.
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Reorder(new[] { "b-tool", "a-tool" }, Revisions(store), "one", out _));

            Assert.AreEqual(PlayerToolSaveResult.Stale, store.Reorder(new[] { "aug-planner", "a-tool", "b-tool" }, seen, "two", out var error));
            StringAssert.Contains(error, "Reload");
            CollectionAssert.AreEqual(new[] { "aug-planner", "b-tool", "a-tool" }, store.Tools().Tools.Select(t => t.Id).ToArray());
        }

        [TestMethod]
        public void Store_AnOrderIsSavedWholeOrNotAtAll()
        {
            var storage = new MemoryStorage();
            var store = new PlayerToolStore(storage);
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("b-tool", title: "B"), true, "admin", true, out _));
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("a-tool", title: "A"), true, "admin", true, out _));

            storage.FailWrites = true;
            Assert.AreEqual(PlayerToolSaveResult.Unavailable, store.Reorder(new[] { "b-tool", "a-tool", "aug-planner" }, Revisions(store), "admin", out _));
            storage.FailWrites = false;

            Assert.AreEqual(1, storage.Rows["a-tool"].Revision);
            Assert.AreEqual(1, storage.Rows["b-tool"].Revision);
            Assert.IsFalse(storage.Rows.ContainsKey("aug-planner"));
            CollectionAssert.AreEqual(new[] { "aug-planner", "a-tool", "b-tool" }, store.Tools().Tools.Select(t => t.Id).ToArray());
        }

        [TestMethod]
        public void Store_WhenTheRowsCannotBeRead_ListsTheBuiltInsAndRefusesToSave()
        {
            var time = new DateTime(2026, 12, 3);
            var storage = new MemoryStorage { FailReads = true };
            var store = new PlayerToolStore(storage, () => time);

            var (tools, available) = store.Tools();
            Assert.IsFalse(available);
            Assert.IsTrue(tools.Any(t => t.Id == "aug-planner"));
            Assert.AreEqual(PlayerToolSaveResult.Unavailable, store.Save("aug-planner", new PlayerToolChange { Title = "X" }, false, "admin", true, out var error));
            StringAssert.Contains(error, "cannot be read");
            Assert.AreEqual(0, storage.Rows.Count);

            storage.FailReads = false;
            Assert.IsFalse(store.Current().Available, "reading is not tried again at once");
            time = time.AddMinutes(1);
            Assert.IsTrue(store.Current().Available);
        }

        [TestMethod]
        public void Store_AWriteThatWasKeptButReportedAsFailed_IsReadBackBeforeTheNextSave()
        {
            var storage = new MemoryStorage { LoseWriteReplies = true };
            var store = new PlayerToolStore(storage);

            Assert.AreEqual(PlayerToolSaveResult.Unavailable, store.Save("aug-planner", new PlayerToolChange { Category = "Planning" }, false, "admin", true, out _));
            Assert.AreEqual(1, store.Current().Records.Single().Revision);

            // A change made on the page as it was loaded before must not overwrite what was kept.
            storage.LoseWriteReplies = false;
            Assert.AreEqual(PlayerToolSaveResult.Stale, store.Save("aug-planner", new PlayerToolChange { Category = "Other" }, false, "admin", true, out _));
            Assert.AreEqual("Planning", store.Tools().Tools.Single(t => t.Id == "aug-planner").Category);
        }

        // ------------------------------------------------------------------ mod tools

        [TestMethod]
        public void RegisterTool_ListsTheToolWhileTheModRuns_AndKeepsAnAdminsChangeForItsReturn()
        {
            var store = new PlayerToolStore(new MemoryStorage());
            ModWeb.RegisterTool("ToolMod", "board", "Bounty Board", "This week's bounties.", "/board.html",
                category: "Events", icon: "Trophy", minAccess: AccessLevel.Player, order: 5);

            var registered = ModWeb.AllTools().Single(t => t.Mod == "toolmod");
            Assert.AreEqual("/mods/toolmod/board.html", registered.Url);
            Assert.AreEqual("trophy", registered.Icon);
            var tool = store.Tools().Tools.Single(t => t.Id == "toolmod.board");
            Assert.AreEqual(PlayerToolKind.ModPage, tool.Kind);
            Assert.AreEqual(5, tool.Order);

            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save("toolmod.board", new PlayerToolChange { Title = "Bounties", MinAccess = -1 }, false, "admin", true, out var error), error);
            tool = store.Tools().Tools.Single(t => t.Id == "toolmod.board");
            Assert.AreEqual("Bounties", tool.Title);
            Assert.IsNull(tool.MinAccess, "an admin can open a mod's tool to everyone");

            ModWeb.Unregister("toolmod");
            Assert.IsFalse(ModWeb.AllTools().Any(t => t.Mod == "toolmod"));
            Assert.IsFalse(store.Tools().Tools.Any(t => t.Id == "toolmod.board"));
            Assert.AreEqual(1, store.Current().Records.Count, "the change waits for the mod");

            ModWeb.RegisterTool("toolmod", "board", "Bounty Board", path: "board.html");
            Assert.AreEqual("Bounties", store.Tools().Tools.Single(t => t.Id == "toolmod.board").Title);

            ModWeb.Unregister("toolmod");
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Delete("toolmod.board", 1, "admin", out error), error);
            Assert.IsFalse(store.Current().Records.Any(r => PlayerTools.HasChanges(r.Settings)));
        }

        [TestMethod]
        public void RegisterTool_EncodesTheFileNamesInItsLink()
        {
            ModWeb.RegisterTool("toolmod", "notes", "Notes", path: "guide#notes.html");
            ModWeb.RegisterTool("toolmod", "spaced", "Spaced", path: "sub dir/a b.html");
            ModWeb.RegisterTool("toolmod", "plain", "Plain", path: "guides/index.html");

            var urls = ModWeb.AllTools().Where(t => t.Mod == "toolmod").ToDictionary(t => t.Key, t => t.Url);
            Assert.AreEqual("/mods/toolmod/guide%23notes.html", urls["notes"]);
            Assert.AreEqual("/mods/toolmod/sub%20dir/a%20b.html", urls["spaced"]);
            Assert.AreEqual("/mods/toolmod/guides/index.html", urls["plain"]);
        }

        [TestMethod]
        public void RegisterTool_RefusesBadNamesAndPathsOutsideTheModsFolder()
        {
            Assert.ThrowsExactly<ArgumentException>(() => ModWeb.RegisterTool("toolmod", "board", "Board", path: "../secret.html"));
            Assert.ThrowsExactly<ArgumentException>(() => ModWeb.RegisterTool("toolmod", "board", "Board", path: "https://evil.example/x"));
            // The file route refuses a colon, so the tool could only ever open a 404.
            Assert.ThrowsExactly<ArgumentException>(() => ModWeb.RegisterTool("toolmod", "board", "Board", path: "notes:2026.html"));
            Assert.ThrowsExactly<ArgumentException>(() => ModWeb.RegisterTool("tool mod", "board", "Board"));
            Assert.ThrowsExactly<ArgumentException>(() => ModWeb.RegisterTool("toolmod", "bo.ard", "Board"));
            Assert.ThrowsExactly<ArgumentException>(() => ModWeb.RegisterTool("toolmod", "board", "  "));
            Assert.IsFalse(ModWeb.AllTools().Any(t => t.Mod == "toolmod"));
        }

        // ------------------------------------------------------------------ the controller

        [TestMethod]
        public void OnlyTheListAndThePagesAreOpenToGuests()
        {
            var type = typeof(PlayerToolsController);
            Assert.IsTrue(type.IsDefined(typeof(AuthorizeAttribute), true));
            Assert.IsFalse(type.IsDefined(typeof(AllowAnonymousAttribute), true));
            var open = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.IsDefined(typeof(AllowAnonymousAttribute), true))
                .Select(m => m.Name).OrderBy(n => n).ToArray();
            CollectionAssert.AreEqual(new[] { "List", "Page" }, open);
        }

        [TestMethod]
        public void List_GivesEachLoginItsTools_AndOnlyManagersTheManageButton()
        {
            var store = new PlayerToolStore(new MemoryStorage());
            PlayerToolStore.Instance = store;
            var members = NewLink("members", "#/pets");
            members.MinAccess = 0;
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, members, true, "admin", true, out _));
            var gone = NewLink("gone", "#/pets");
            gone.Hidden = true;
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, gone, true, "admin", true, out _));

            var guest = Body(Controller().List());
            CollectionAssert.AreEqual(new[] { "aug-planner" }, Ids(guest));
            Assert.IsFalse(guest.GetProperty("canManage").GetBoolean());

            var player = Body(Controller("Player").List());
            CollectionAssert.AreEqual(new[] { "aug-planner", "members" }, Ids(player));
            Assert.IsFalse(player.GetProperty("canManage").GetBoolean());
            var listed = player.GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("id").GetString() == "members");
            Assert.AreEqual(0, listed.GetProperty("minAccess").GetInt32());
            Assert.AreEqual(JsonValueKind.Null, player.GetProperty("tools")[0].GetProperty("minAccess").ValueKind);

            var admin = Body(Controller("Admin").List());
            CollectionAssert.AreEqual(new[] { "aug-planner", "members" }, Ids(admin), "hidden tools are only on the manage page");
            Assert.IsTrue(admin.GetProperty("canManage").GetBoolean());
        }

        [TestMethod]
        public void Page_ServesAnUntrustedUploadInASandbox_AndATrustedOneWithout()
        {
            var store = new PlayerToolStore(new MemoryStorage());
            PlayerToolStore.Instance = store;
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("upload", "<p>up</p>"), true, "admin", true, out _));
            var trusted = NewPage("trusted", "<p>ok</p>");
            trusted.Trusted = true;
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, trusted, true, "admin", true, out _));

            var guest = Controller();
            var result = guest.Page("upload");
            Assert.IsInstanceOfType<ContentResult>(result);
            Assert.AreEqual("<p>up</p>", ((ContentResult)result).Content);
            StringAssert.StartsWith(guest.Response.Headers.ContentSecurityPolicy.ToString(), "sandbox allow-scripts");
            Assert.IsFalse(guest.Response.Headers.ContentSecurityPolicy.ToString().Contains("allow-same-origin"));
            Assert.AreEqual("nosniff", guest.Response.Headers.XContentTypeOptions.ToString());

            var other = Controller();
            Assert.IsInstanceOfType<ContentResult>(other.Page("trusted"));
            Assert.AreEqual("frame-ancestors 'self'", other.Response.Headers.ContentSecurityPolicy.ToString());

            var planner = Controller();
            var page = planner.Page("aug-planner");
            Assert.IsInstanceOfType<ContentResult>(page);
            StringAssert.Contains(((ContentResult)page).Content, "Aug Planner");
            Assert.IsFalse(planner.Response.Headers.ContentSecurityPolicy.ToString().Contains("sandbox"));

            Assert.IsInstanceOfType<NotFoundResult>(Controller().Page("no-such-tool"));
        }

        [TestMethod]
        public void Page_EveryPageWaitsWhileTheSavedAccessIsUncertain()
        {
            var storage = new MemoryStorage();
            var store = new PlayerToolStore(storage);
            PlayerToolStore.Instance = store;
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("upload", "<p>up</p>"), true, "admin", true, out _));

            // Hiding it reaches the database, the reply is lost, and the rows cannot be read back.
            storage.LoseWriteReplies = true;
            storage.FailReads = true;
            var hide = new PlayerToolChange { Revision = 1, Title = "Tool", Kind = PlayerToolKind.Page, Hidden = true };
            Assert.AreEqual(PlayerToolSaveResult.Unavailable, store.Save("upload", hide, false, "admin", true, out _));

            var result = Controller().Page("upload");
            Assert.IsInstanceOfType<ContentResult>(result);
            Assert.AreEqual((int?)500, ((ContentResult)result).StatusCode);
            Assert.IsNull(store.Html("upload", 1));

            // A built-in page's access is saved with the rows too: an admin may have hidden it or raised its level.
            var planner = Controller().Page("aug-planner");
            Assert.IsInstanceOfType<ContentResult>(planner);
            Assert.AreEqual((int?)500, ((ContentResult)planner).StatusCode);

            // The list would show the upload as it was before a hide that may have been kept.
            var list = Controller().List();
            Assert.IsInstanceOfType<ObjectResult>(list);
            Assert.AreEqual((int?)500, ((ObjectResult)list).StatusCode);
        }

        [TestMethod]
        public void Page_AndList_AskToTryAgainUntilTheSavedToolsCanBeRead()
        {
            var time = new DateTime(2026, 12, 3);
            var storage = new MemoryStorage();
            Assert.AreEqual(PlayerToolSaveResult.Saved, new PlayerToolStore(storage).Save(null, NewPage("upload", "<p>up</p>"), true, "admin", true, out _));

            // The server starts while the database is down: an upload it cannot see yet is not "not found".
            storage.FailReads = true;
            PlayerToolStore.Instance = new PlayerToolStore(storage, () => time);
            foreach (var id in new[] { "upload", "aug-planner", "no-such-tool" })
            {
                var page = Controller().Page(id);
                Assert.IsInstanceOfType<ContentResult>(page, id);
                Assert.AreEqual((int?)500, ((ContentResult)page).StatusCode, id);
            }
            Assert.AreEqual((int?)500, ((ObjectResult)Controller().List()).StatusCode);

            // Once the rows can be read: the page opens, and an id that is not there is not found.
            storage.FailReads = false;
            time = time.AddMinutes(1);
            var served = Controller().Page("upload");
            Assert.IsInstanceOfType<ContentResult>(served);
            Assert.AreEqual("<p>up</p>", ((ContentResult)served).Content);
            Assert.IsInstanceOfType<NotFoundResult>(Controller().Page("no-such-tool"));
            CollectionAssert.Contains(Ids(Body(Controller().List())), "upload");
        }

        [TestMethod]
        public void Page_AnUploadThatCannotBeReadAsksToTryAgain_NotNotFound()
        {
            var storage = new MemoryStorage();
            var store = new PlayerToolStore(storage);
            PlayerToolStore.Instance = store;
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, NewPage("upload", "<p>up</p>"), true, "admin", true, out _));

            // The rows were read; then the database goes down before the page is first opened (it is not cached yet).
            storage.FailReads = true;
            Assert.IsNull(store.Html("upload", 1, out var unavailable));
            Assert.IsTrue(unavailable);
            var page = Controller().Page("upload");
            Assert.IsInstanceOfType<ContentResult>(page);
            Assert.AreEqual((int?)500, ((ContentResult)page).StatusCode);

            storage.FailReads = false;
            Assert.AreEqual("<p>up</p>", ((ContentResult)Controller().Page("upload")).Content);
            Assert.IsNull(store.Html("upload", 7, out unavailable), "a revision that is not the current one");
            Assert.IsFalse(unavailable);
        }

        [TestMethod]
        public void Page_KeepsToolsFromLoginsThatCannotSeeThem()
        {
            var store = new PlayerToolStore(new MemoryStorage());
            PlayerToolStore.Instance = store;
            var staff = NewPage("staff");
            staff.MinAccess = (int)AccessLevel.Sentinel;
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, staff, true, "admin", true, out _));
            var hidden = NewPage("hidden");
            hidden.Hidden = true;
            Assert.AreEqual(PlayerToolSaveResult.Saved, store.Save(null, hidden, true, "admin", true, out _));

            Assert.IsInstanceOfType<UnauthorizedResult>(Controller().Page("staff"));
            Assert.IsInstanceOfType<ForbidResult>(Controller("Player").Page("staff"));
            Assert.IsInstanceOfType<ContentResult>(Controller("Sentinel").Page("staff"));

            Assert.IsInstanceOfType<NotFoundResult>(Controller("Developer").Page("hidden"));
            Assert.IsInstanceOfType<ContentResult>(Controller("Admin").Page("hidden"), "the people who manage tools can check a hidden one");
        }

        [TestMethod]
        public void Managing_NeedsThePortalSecurityLevel_AdminByDefault()
        {
            PlayerToolStore.Instance = new PlayerToolStore(new MemoryStorage());

            foreach (var role in new[] { null, "Player", "Advocate", "Sentinel", "Envoy", "Developer", "nonsense" })
            {
                var controller = Controller(role);
                Assert.IsInstanceOfType<ForbidResult>(controller.AdminList(), role);
                Assert.IsInstanceOfType<ForbidResult>(controller.Add(NewPage("t1")), role);
                Assert.IsInstanceOfType<ForbidResult>(controller.Update("aug-planner", new PlayerToolChange { Title = "X" }), role);
                Assert.IsInstanceOfType<ForbidResult>(controller.Delete("aug-planner", 0), role);
                Assert.IsInstanceOfType<ForbidResult>(controller.Reorder(new PlayerToolOrder { Ids = { "aug-planner" } }), role);
            }
            Assert.AreEqual(0, PlayerToolStore.Instance.Current().Records.Count);
        }

        [TestMethod]
        public void Managing_AnAdminAddsChangesAndDeletes_AndGetsTheNewListBack()
        {
            PlayerToolStore.Instance = new PlayerToolStore(new MemoryStorage());
            var admin = Controller("Admin");

            var start = Body(admin.AdminList());
            Assert.IsTrue(start.GetProperty("canTrust").GetBoolean());
            Assert.AreEqual(PlayerTools.MaxHtmlBytes, start.GetProperty("maxHtmlBytes").GetInt32());
            var planner = start.GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("id").GetString() == "aug-planner");
            Assert.AreEqual("Aug Planner", planner.GetProperty("own").GetProperty("title").GetString());
            Assert.AreEqual(-1, planner.GetProperty("minAccess").GetInt32());

            var trusted = NewPage("calc", "<p>calc</p>");
            trusted.Trusted = true;
            var added = Body(admin.Add(trusted));
            var calc = added.GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("id").GetString() == "calc");
            Assert.IsFalse(calc.GetProperty("sandboxed").GetBoolean());
            Assert.AreEqual("calc.html", calc.GetProperty("fileName").GetString());
            Assert.AreEqual(1, calc.GetProperty("revision").GetInt32());
            Assert.AreEqual("tester", calc.GetProperty("updatedBy").GetString());

            Assert.IsInstanceOfType<BadRequestObjectResult>(admin.Add(NewLink("bad", "javascript:alert(1)")));
            Assert.IsInstanceOfType<ConflictObjectResult>(admin.Update("calc", new PlayerToolChange { Revision = 0, Title = "Late", Kind = PlayerToolKind.Page }));
            Assert.IsInstanceOfType<NotFoundObjectResult>(admin.Update("no-such-tool", new PlayerToolChange { Title = "X" }));
            Assert.IsInstanceOfType<BadRequestObjectResult>(admin.Add(null));

            var order = Body(admin.Reorder(new PlayerToolOrder
            {
                Ids = { "calc", "aug-planner" },
                Revisions = new Dictionary<string, int> { ["calc"] = 1, ["aug-planner"] = 0 },
            }));
            CollectionAssert.AreEqual(new[] { "calc", "aug-planner" }, Ids(order));
            Assert.IsInstanceOfType<ConflictObjectResult>(admin.Reorder(new PlayerToolOrder
            {
                Ids = { "aug-planner", "calc" },
                Revisions = new Dictionary<string, int> { ["calc"] = 1, ["aug-planner"] = 0 },
            }));

            var deleted = Body(admin.Delete("calc", 2));
            CollectionAssert.AreEqual(new[] { "aug-planner" }, Ids(deleted));
        }
    }
}
