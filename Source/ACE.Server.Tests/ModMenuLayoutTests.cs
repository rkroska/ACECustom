using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;

using ACE.Entity.Enum;
using ACE.Server.Controllers;
using ACE.Server.Web;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    [TestClass]
    public class ModMenuLayoutTests
    {
        private static ModWebPage Page(string key, string section = null, int order = 0, AccessLevel? min = null) =>
            new ModWebPage { Mod = "menumod", Key = key, Title = key, Url = "/mods/menumod/", Section = section, Order = order, MinAccess = min };

        private static ModMenuPlacement At(string area, string heading, int order = 0) =>
            new ModMenuPlacement { Area = area, Heading = heading, Order = order };

        private static ModMenuLayoutChange Change(string id, ModMenuPlacement placement, int revision = 0) =>
            new ModMenuLayoutChange { Revision = revision, Pages = new Dictionary<string, ModMenuPlacement> { [id] = placement } };

        private static string[] Listing(IEnumerable<ModMenuEntry> entries) =>
            entries.Select(e => $"{e.Area}/{e.Section}/{e.Key}").ToArray();

        // ------------------------------------------------------------------ ordering

        [TestMethod]
        public void Apply_WithNothingSaved_KeepsTheModsPlacement()
        {
            var pages = new[] { Page("late", "Games", 5), Page("b", null, 1), Page("a", null, 1), Page("early", "Games", 0) };

            var listed = new ModMenuLayout().Apply(pages);

            CollectionAssert.AreEqual(
                new[] { "player/Games/early", "player/Games/late", "player/Community/a", "player/Community/b" },
                Listing(listed));
        }

        [TestMethod]
        public void Apply_PlacedPagesComeFirstInTheirHeading_ThenNewOnesInModOrder()
        {
            var layout = new ModMenuLayout();
            layout.Pages["menumod/x"] = At("admin", "Content Tools", 1);
            layout.Pages["menumod/y"] = At("admin", "content tools", 0);

            var listed = layout.Apply(new[] { Page("x"), Page("y"), Page("added", "Content Tools", -5) });

            // "added" was never placed: it stays in the player menu, where its mod put it. One heading, one spelling.
            CollectionAssert.AreEqual(new[] { "player/Content Tools/added", "admin/Content Tools/y", "admin/Content Tools/x" }, Listing(listed));

            var shared = new ModMenuLayout();
            shared.Pages["menumod/x"] = At("player", "Games", 0);
            CollectionAssert.AreEqual(new[] { "player/Games/x", "player/Games/new" },
                Listing(shared.Apply(new[] { Page("new", "Games", -5), Page("x") })));
        }

        [TestMethod]
        public void Apply_HeadingsFollowTheSavedOrder_AndUnlistedOnesComeAfter()
        {
            var layout = new ModMenuLayout { PlayerHeadings = new List<string> { "Zed", "gone", "Games" } };

            var listed = layout.Apply(new[] { Page("g", "Games", 0), Page("n", "New", 1), Page("z", "zed", 9) });

            // The saved list's spelling is used; a saved heading with no pages adds nothing.
            CollectionAssert.AreEqual(new[] { "player/Zed/z", "player/Games/g", "player/New/n" }, Listing(listed));
        }

        // ------------------------------------------------------------------ access

        [TestMethod]
        public void Apply_NeverChangesWhoSeesAPage()
        {
            var layout = new ModMenuLayout();
            layout.Pages["menumod/staff"] = At("player", "Community");
            layout.Pages["menumod/open"] = At("admin", "Server Management");
            layout.Pages["menumod/hidden"] = At("player", "Community");
            try
            {
                ModWeb.RegisterPage("menumod", "open", "Open");
                ModWeb.RegisterPage("menumod", "staff", "Staff", minAccess: AccessLevel.Sentinel);

                foreach (AccessLevel? caller in new AccessLevel?[] { null, AccessLevel.Player, AccessLevel.Sentinel, AccessLevel.Admin })
                {
                    var mine = ModWeb.PagesFor(caller).Where(p => p.Mod == "menumod").ToList();
                    var listed = layout.Apply(mine);

                    CollectionAssert.AreEquivalent(mine.Select(p => p.Key).ToList(), listed.Select(e => e.Key).ToList());
                    foreach (var entry in listed)
                        Assert.AreEqual(mine.Single(p => p.Key == entry.Key).MinAccess, entry.MinAccess);
                }
                CollectionAssert.AreEqual(new[] { "open" },
                    layout.Apply(ModWeb.PagesFor(null).Where(p => p.Mod == "menumod")).Select(e => e.Key).ToList());
            }
            finally
            {
                ModWeb.Unregister("menumod");
            }
        }

        [TestMethod]
        public void ASavedChangeCannotCarryAccess()
        {
            var json = "{\"revision\":0,\"pages\":{\"menumod/staff\":{\"area\":\"player\",\"heading\":\"Open\",\"order\":0,\"minAccess\":null}},\"minAccess\":0}";
            var change = JsonSerializer.Deserialize<ModMenuLayoutChange>(json, ModWebResponse.JsonOptions);

            var next = new ModMenuLayout().With(change, out var error);

            Assert.IsNull(error);
            var entry = next.Apply(new[] { Page("staff", min: AccessLevel.Admin) }).Single();
            Assert.AreEqual(AccessLevel.Admin, entry.MinAccess);
            Assert.IsFalse(JsonSerializer.Serialize(next, ModWebResponse.JsonOptions).Contains("access", StringComparison.OrdinalIgnoreCase));
        }

        [TestMethod]
        public void OnlyAdminsMayReadOrSaveTheLayout()
        {
            // Every level below Admin, and a login with no usable level.
            foreach (var role in new[] { "Player", "Advocate", "Sentinel", "Envoy", "Developer", "nonsense" })
            {
                var controller = Controller(role);
                Assert.IsInstanceOfType<ForbidResult>(controller.Get(), role);
                Assert.IsInstanceOfType<ForbidResult>(controller.Put(Change("menumod/a", At("player", "X"))), role);
            }
        }

        [TestMethod]
        public void TheLayoutControllerRequiresASignIn()
        {
            var type = typeof(ModMenuLayoutController);
            Assert.IsTrue(type.IsDefined(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true));
            Assert.IsFalse(type.IsDefined(typeof(Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute), true));
            Assert.IsFalse(type.GetMethods().Any(m => m.IsDefined(typeof(Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute), true)));
        }

        private static ModMenuLayoutController Controller(string role)
        {
            var user = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, role) }, "test"));
            return new ModMenuLayoutController
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } },
            };
        }

        // ------------------------------------------------------------------ validation

        [TestMethod]
        public void With_RefusesBadInput()
        {
            var bad = new[]
            {
                Change("no-slash", At("player", "X")),
                Change("a/b/c", At("player", "X")),
                Change("menumod/a", At("elsewhere", "X")),
                Change("menumod/a", At("Admin", "X")),
                Change("menumod/a", At("player", "  ")),
                Change("menumod/a", At("player", new string('x', 41))),
                Change("menumod/a", At("player", "two\nlines")),
                Change("menumod/a", At("player", "X", -1)),
                Change("menumod/a", At("player", "X", ModMenuLayout.MaxOrder + 1)),
                new ModMenuLayoutChange { PlayerHeadings = new List<string> { "ok", "" } },
                new ModMenuLayoutChange { AdminHeadings = Enumerable.Range(0, 101).Select(i => $"h{i}").ToList() },
                new ModMenuLayoutChange
                {
                    Pages = Enumerable.Range(0, 501).ToDictionary(i => $"menumod/p{i}", i => At("player", "X")),
                },
            };
            foreach (var change in bad)
            {
                Assert.IsNull(new ModMenuLayout().With(change, out var error), JsonSerializer.Serialize(change));
                Assert.IsFalse(string.IsNullOrEmpty(error));
            }
        }

        [TestMethod]
        public void With_RefusesAPageIdWithATrailingLineBreak()
        {
            Assert.IsNull(new ModMenuLayout().With(Change("menumod/a" + (char)10, At("admin", "Events", 0)), out var error));
            Assert.IsNotNull(error);
        }

        [TestMethod]
        public void With_ChangesOnlyWhatItNames_AndResetAllForgetsEverything()
        {
            var start = new ModMenuLayout { PlayerHeadings = new List<string> { "A" } };
            start.Pages["menumod/keep"] = At("admin", "Kept", 3);
            start.Pages["menumod/drop"] = At("admin", "Gone");

            var next = start.With(new ModMenuLayoutChange
            {
                Pages = new Dictionary<string, ModMenuPlacement> { ["menumod/drop"] = null, ["MenuMod/New"] = At("player", "  Spaced  ") },
                AdminHeadings = new List<string> { "Kept", "kept" },
            }, out _);

            CollectionAssert.AreEquivalent(new[] { "menumod/keep", "menumod/new" }, next.Pages.Keys.ToList());
            Assert.AreEqual("Spaced", next.Pages["menumod/new"].Heading);
            CollectionAssert.AreEqual(new[] { "A" }, next.PlayerHeadings);
            CollectionAssert.AreEqual(new[] { "Kept" }, next.AdminHeadings);
            Assert.AreEqual(2, start.Pages.Count, "the layout in use must not change before the save succeeds");

            var cleared = next.With(new ModMenuLayoutChange { ResetAll = true }, out _);
            Assert.AreEqual(0, cleared.Pages.Count + cleared.PlayerHeadings.Count + cleared.AdminHeadings.Count);
        }

        // ------------------------------------------------------------------ the store

        private sealed class MemoryStorage : IModMenuLayoutStorage
        {
            public ModMenuLayoutRecord Record;
            public bool FailReads;
            public bool FailWrites;
            /// <summary>The write is kept, but the caller is told it failed.</summary>
            public bool LoseWriteReplies;
            public ModMenuLayoutRecord Read() => FailReads ? throw new InvalidOperationException("down") : Record;
            public void Write(ModMenuLayoutRecord record, string savedBy)
            {
                if (FailWrites)
                    throw new InvalidOperationException("down");
                Record = record;
                if (LoseWriteReplies)
                    throw new InvalidOperationException("connection lost");
            }
        }

        [TestMethod]
        public void Store_SavesAndSurvivesARestart()
        {
            var storage = new MemoryStorage();
            var store = new ModMenuLayoutStore(storage);

            Assert.AreEqual(ModMenuSaveResult.Saved, store.Save(Change("menumod/a", At("admin", "Events", 2)), "admin", out _));

            var (layout, revision, available) = new ModMenuLayoutStore(storage).Current();
            Assert.IsTrue(available);
            Assert.AreEqual(1, revision);
            Assert.AreEqual("Events", layout.Pages["MENUMOD/A"].Heading);
            Assert.AreEqual("admin", layout.Pages["menumod/a"].Area);
            Assert.AreEqual(2, layout.Pages["menumod/a"].Order);
        }

        [TestMethod]
        public void Store_RefusesASaveBasedOnAnOlderLayout()
        {
            var store = new ModMenuLayoutStore(new MemoryStorage());
            store.Save(Change("menumod/a", At("admin", "First")), "one", out _);

            var result = store.Save(Change("menumod/a", At("admin", "Second"), revision: 0), "two", out var error);

            Assert.AreEqual(ModMenuSaveResult.Stale, result);
            StringAssert.Contains(error, "Reload");
            Assert.AreEqual("First", store.Current().Layout.Pages["menumod/a"].Heading);
        }

        [TestMethod]
        public void Store_AFailedWriteChangesNothing()
        {
            var storage = new MemoryStorage { FailWrites = true };
            var store = new ModMenuLayoutStore(storage);

            Assert.AreEqual(ModMenuSaveResult.Unavailable, store.Save(Change("menumod/a", At("admin", "X")), "one", out _));

            Assert.AreEqual(0, store.Current().Revision);
            Assert.AreEqual(0, store.Current().Layout.Pages.Count);
        }

        [TestMethod]
        public void Store_AWriteThatWasKeptButReportedAsFailed_IsReadBackBeforeTheNextSave()
        {
            var storage = new MemoryStorage { LoseWriteReplies = true };
            var store = new ModMenuLayoutStore(storage);

            Assert.AreEqual(ModMenuSaveResult.Unavailable, store.Save(Change("menumod/a", At("admin", "Events", 2)), "admin", out _));
            Assert.AreEqual(1, store.Current().Revision);
            Assert.IsTrue(store.Current().Layout.Pages.ContainsKey("menumod/a"));

            // A save from the page as it was loaded before must not overwrite what was kept.
            storage.LoseWriteReplies = false;
            Assert.AreEqual(ModMenuSaveResult.Stale, store.Save(Change("menumod/b", At("admin", "Events", 0)), "admin", out _));
        }

        [TestMethod]
        public void Store_UntilAFailedWriteIsReadBack_TheMenuKeepsTheOldLayout_ButItIsNotOfferedForEditing()
        {
            var time = new DateTime(2026, 1, 1);
            var storage = new MemoryStorage();
            var store = new ModMenuLayoutStore(storage, () => time);
            Assert.AreEqual(ModMenuSaveResult.Saved, store.Save(Change("menumod/a", At("admin", "Events", 2)), "admin", out _));

            storage.LoseWriteReplies = true;
            storage.FailReads = true;
            var next = Change("menumod/b", At("admin", "Events", 0));
            next.Revision = 1;
            Assert.AreEqual(ModMenuSaveResult.Unavailable, store.Save(next, "admin", out _));

            var (kept, _, available) = store.Current();
            Assert.IsFalse(available);
            Assert.IsTrue(kept.Pages.ContainsKey("menumod/a"));

            storage.FailReads = false;
            time = time.AddMinutes(1);
            var (read, revision, availableAgain) = store.Current();
            Assert.IsTrue(availableAgain);
            Assert.AreEqual(2, revision);
            Assert.IsTrue(read.Pages.ContainsKey("menumod/b"));
        }

        [TestMethod]
        public void Store_WhenItCannotRead_ListsTheModsPlacement_RefusesToSave_AndTriesAgain()
        {
            var time = new DateTime(2026, 1, 1);
            var storage = new MemoryStorage { FailReads = true };
            var store = new ModMenuLayoutStore(storage, () => time);

            Assert.IsFalse(store.Current().Available);
            Assert.AreEqual(0, store.Current().Layout.Pages.Count);
            Assert.AreEqual(ModMenuSaveResult.Unavailable, store.Save(Change("menumod/a", At("admin", "X")), "one", out _));
            Assert.IsNull(storage.Record);

            storage.FailReads = false;
            Assert.IsFalse(store.Current().Available, "not read again at once");
            time = time.AddMinutes(1);
            Assert.IsTrue(store.Current().Available);
        }

        [TestMethod]
        public void Store_LeavesAnUnreadableRowAlone()
        {
            var storage = new MemoryStorage { Record = new ModMenuLayoutRecord { Revision = 4, Json = "not json" } };
            var store = new ModMenuLayoutStore(storage);

            Assert.IsFalse(store.Current().Available);
            Assert.AreEqual(ModMenuSaveResult.Unavailable, store.Save(Change("menumod/a", At("admin", "X"), 4), "one", out _));
            Assert.AreEqual("not json", storage.Record.Json);
        }

        [TestMethod]
        public void Store_DropsUnusableEntriesFromAHandEditedRow()
        {
            var storage = new MemoryStorage
            {
                Record = new ModMenuLayoutRecord
                {
                    Revision = 1,
                    Json = "{\"pages\":{\"menumod/ok\":{\"area\":\"admin\",\"heading\":\"Fine\",\"order\":0},"
                        + "\"menumod/bad\":{\"area\":\"moon\",\"heading\":\"X\",\"order\":0},\"menumod/null\":null},"
                        + "\"playerHeadings\":null,\"adminHeadings\":[\"\",\"Fine\"]}",
                },
            };

            var (layout, _, available) = new ModMenuLayoutStore(storage).Current();

            Assert.IsTrue(available);
            CollectionAssert.AreEqual(new[] { "menumod/ok" }, layout.Pages.Keys.ToList());
            Assert.AreEqual(0, layout.PlayerHeadings.Count);
            CollectionAssert.AreEqual(new[] { "Fine" }, layout.AdminHeadings);
        }
    }
}
