using System;
using System.IO;
using System.Linq;
using System.Security.Claims;

using ACE.Entity.Enum;
using ACE.Server.Controllers;
using ACE.Server.Web;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    [TestClass]
    public class ModWebTests
    {
        private string root;

        [TestInitialize]
        public void Setup()
        {
            root = Path.Combine(Path.GetTempPath(), "modweb-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "sub"));
            File.WriteAllText(Path.Combine(root, "index.html"), "<p>hi</p>");
            File.WriteAllText(Path.Combine(root, "data.json"), "{}");
            File.WriteAllText(Path.Combine(root, "sub", "index.html"), "<p>sub</p>");
        }

        [TestCleanup]
        public void Cleanup()
        {
            foreach (var m in new[] { "testmod", "othermod" })
                ModWeb.Unregister(m);
            try { Directory.Delete(root, true); } catch { }
        }

        [TestMethod]
        public void ResolveInside_FindsFilesAndFolderIndexes()
        {
            Assert.AreEqual(Path.Combine(root, "data.json"), ModWeb.ResolveInside(root, "data.json"));
            Assert.AreEqual(Path.Combine(root, "index.html"), ModWeb.ResolveInside(root, ""));
            Assert.AreEqual(Path.Combine(root, "index.html"), ModWeb.ResolveInside(root, null));
            Assert.AreEqual(Path.Combine(root, "sub", "index.html"), ModWeb.ResolveInside(root, "sub/"));
            Assert.IsNull(ModWeb.ResolveInside(root, "missing.txt"));
        }

        [TestMethod]
        public void ResolveInside_NeverLeavesTheFolder()
        {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(root) + "-secret.txt"), "x");
            Assert.IsNull(ModWeb.ResolveInside(root, "../" + Path.GetFileName(root) + "-secret.txt"));
            Assert.IsNull(ModWeb.ResolveInside(root, "..\\..\\Windows\\win.ini"));
            Assert.IsNull(ModWeb.ResolveInside(root, "sub/../../x"));
            Assert.IsNull(ModWeb.ResolveInside(root, "C:/Windows/win.ini"));
            Assert.IsNull(ModWeb.ResolveInside(root, "/etc/passwd"));
        }

        [TestMethod]
        public void Allowed_GuestsOnlyGetPublicThings()
        {
            Assert.IsTrue(ModWeb.Allowed(null, null));
            Assert.IsTrue(ModWeb.Allowed(null, AccessLevel.Player));
            Assert.IsFalse(ModWeb.Allowed(AccessLevel.Player, null));
            Assert.IsTrue(ModWeb.Allowed(AccessLevel.Player, AccessLevel.Player));
            Assert.IsFalse(ModWeb.Allowed(AccessLevel.Sentinel, AccessLevel.Player));
            Assert.IsTrue(ModWeb.Allowed(AccessLevel.Sentinel, AccessLevel.Admin));
        }

        [TestMethod]
        public void Pages_AreFilteredByLoginAndOrdered()
        {
            ModWeb.RegisterPage("testmod", "public", "Zeta Public", order: 1);
            ModWeb.RegisterPage("testmod", "first", "Alpha First", order: 0);
            ModWeb.RegisterPage("testmod", "staff", "Staff Only", minAccess: AccessLevel.Sentinel);

            var guest = ModWeb.PagesFor(null).Where(p => p.Mod == "testmod").Select(p => p.Key).ToList();
            CollectionAssert.AreEqual(new[] { "first", "public" }, guest);

            var admin = ModWeb.PagesFor(AccessLevel.Admin).Where(p => p.Mod == "testmod").Select(p => p.Key).ToList();
            CollectionAssert.AreEquivalent(new[] { "first", "public", "staff" }, admin);
        }

        [TestMethod]
        public void RegisterPage_FitsTheSectionToAHeadingTheMenuLayoutAccepts()
        {
            ModWeb.RegisterPage("testmod", "long", "Long", section: " Line" + (char)10 + "one " + new string('x', 60));
            ModWeb.RegisterPage("testmod", "blank", "Blank", section: " " + (char)9 + " ");

            var pages = ModWeb.PagesFor(AccessLevel.Admin).Where(p => p.Mod == "testmod").ToDictionary(p => p.Key);

            Assert.AreEqual("Line one " + new string('x', 31), pages["long"].Section);
            Assert.IsNull(pages["blank"].Section);

            var change = new ModMenuLayoutChange
            {
                Pages = new System.Collections.Generic.Dictionary<string, ModMenuPlacement>
                {
                    ["testmod/long"] = new ModMenuPlacement { Heading = pages["long"].Section },
                },
            };
            Assert.IsNotNull(new ModMenuLayout().With(change, out var error), error);
        }

        [TestMethod]
        public void Unregister_RemovesOnlyThatMod()
        {
            ModWeb.RegisterFiles("testmod", root);
            ModWeb.RegisterPage("testmod", "page", "Page");
            ModWeb.RegisterApi("testmod", "status", _ => ModWebResponse.Text("ok"));
            ModWeb.RegisterPage("othermod", "page", "Other");

            ModWeb.Unregister("testmod");

            Assert.IsNull(ModWeb.FindFiles("testmod"));
            Assert.IsNull(ModWeb.FindApi("testmod", "status"));
            Assert.IsFalse(ModWeb.PagesFor(AccessLevel.Admin).Any(p => p.Mod == "testmod"));
            Assert.IsTrue(ModWeb.PagesFor(AccessLevel.Admin).Any(p => p.Mod == "othermod"));
        }

        [TestMethod]
        public void Unregister_AcceptsTheNameAsItWasRegistered()
        {
            ModWeb.RegisterFiles(" TestMod ", root);
            ModWeb.RegisterPage(" TestMod ", "page", "Page");
            ModWeb.RegisterApi(" TestMod ", "status", _ => ModWebResponse.Text("ok"));

            ModWeb.Unregister(" TestMod ");

            Assert.IsNull(ModWeb.FindFiles("testmod"));
            Assert.IsNull(ModWeb.FindApi("testmod", "status"));
            Assert.IsFalse(ModWeb.PagesFor(AccessLevel.Admin).Any(p => p.Mod == "testmod"));
        }

        [TestMethod]
        public void Api_RoutesAreCaseAndSlashInsensitive()
        {
            ModWeb.RegisterApi("testmod", "/Signups/List/", _ => ModWebResponse.Json(new { n = 1 }), AccessLevel.Player, "get", "post");
            var api = ModWeb.FindApi("testmod", "signups/list");
            Assert.IsNotNull(api);
            Assert.IsTrue(api.Methods.Contains("POST"));
            Assert.AreEqual(AccessLevel.Player, api.MinAccess);
            Assert.IsNotNull(ModWeb.FindApi("TESTMOD", "/SIGNUPS/LIST"));
        }

        [TestMethod]
        public void ServeFile_RedirectsOnlyWithoutTheSlash()
        {
            ModWeb.RegisterFiles("testmod", root);

            var redirect = Serve("/mods/testmod") as RedirectResult;
            Assert.IsNotNull(redirect);
            Assert.AreEqual("/mods/testmod/", redirect.Url);

            var withQuery = Serve("/mods/testmod", query: "?day=2") as RedirectResult;
            Assert.IsNotNull(withQuery);
            Assert.AreEqual("/mods/testmod/?day=2", withQuery.Url);

            // Routing sends the slash form to the same action: it must serve the index, not redirect to itself.
            var index = Serve("/mods/testmod/") as PhysicalFileResult;
            Assert.IsNotNull(index);
            Assert.AreEqual(Path.Combine(root, "index.html"), index.FileName);
        }

        [TestMethod]
        public void ServeFile_RedirectsASubfolderToItsSlash()
        {
            ModWeb.RegisterFiles("testmod", root);

            var redirect = Serve("/mods/testmod/sub", "sub", "?day=2") as RedirectResult;
            Assert.IsNotNull(redirect);
            Assert.AreEqual("/mods/testmod/sub/?day=2", redirect.Url);

            var index = Serve("/mods/testmod/sub/", "sub/") as PhysicalFileResult;
            Assert.IsNotNull(index);
            Assert.AreEqual(Path.Combine(root, "sub", "index.html"), index.FileName);

            // A file is served as asked, index.html included.
            Assert.IsInstanceOfType<PhysicalFileResult>(Serve("/mods/testmod/data.json", "data.json"));
            Assert.IsInstanceOfType<PhysicalFileResult>(Serve("/mods/testmod/sub/index.html", "sub/index.html"));
        }

        [TestMethod]
        public void ServeFile_TellsTheBrowserNotToGuessTypesOrShareLoginFiles()
        {
            ModWeb.RegisterFiles("testmod", root);
            var open = new DefaultHttpContext();
            Assert.IsInstanceOfType<PhysicalFileResult>(Serve("/mods/testmod/data.json", "data.json", http: open));
            Assert.AreEqual("nosniff", open.Response.Headers.XContentTypeOptions.ToString());
            Assert.AreEqual("no-cache", open.Response.Headers.CacheControl.ToString());

            ModWeb.RegisterFiles("testmod", root, AccessLevel.Player);
            var signedIn = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, "Player") }, "test")),
            };
            Assert.IsInstanceOfType<PhysicalFileResult>(Serve("/mods/testmod/data.json", "data.json", http: signedIn));
            Assert.AreEqual("nosniff", signedIn.Response.Headers.XContentTypeOptions.ToString());
            Assert.AreEqual("private, no-cache", signedIn.Response.Headers.CacheControl.ToString());
        }

        [TestMethod]
        public void ServeFile_DoesNotShowGuestsWhichRestrictedFilesExist()
        {
            ModWeb.RegisterFiles("testmod", root, AccessLevel.Player);

            foreach (var path in new[] { "data.json", "missing.json", "sub", "sub/" })
                Assert.IsInstanceOfType<UnauthorizedResult>(Serve("/mods/testmod/" + path, path), path);
        }

        private static IActionResult Serve(string requestPath, string path = null, string query = null,
            DefaultHttpContext http = null)
        {
            http ??= new DefaultHttpContext();
            http.Request.Path = requestPath;
            if (query != null)
                http.Request.QueryString = new QueryString(query);
            var controller = new ModWebController { ControllerContext = new ControllerContext { HttpContext = http } };
            return controller.ServeFile("testmod", path);
        }

        [TestMethod]
        public void Api_AcceptsEveryMethodAModCanRegister()
        {
            var verbs = typeof(ModWebController).GetMethod(nameof(ModWebController.Api))
                .GetCustomAttributes(typeof(AcceptVerbsAttribute), false)
                .Cast<AcceptVerbsAttribute>().Single().HttpMethods.ToList();
            CollectionAssert.IsSubsetOf(new[] { "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS" }, verbs);
        }

        [TestMethod]
        public void BadNamesAndPathsAreRefused()
        {
            Assert.ThrowsExactly<ArgumentException>(() => ModWeb.RegisterFiles("Bad Name", root));
            Assert.ThrowsExactly<ArgumentException>(() => ModWeb.RegisterFiles("pages", root));
            Assert.ThrowsExactly<ArgumentException>(() => ModWeb.RegisterPage("testmod", "x", "X", path: "../secret.html"));
            Assert.ThrowsExactly<ArgumentException>(() => ModWeb.RegisterPage("testmod", "x", "  "));
        }

        [TestMethod]
        public void Request_BodyAs_ParsesCamelCaseJson()
        {
            var req = new ModWebRequest { Body = "{\"name\":\"Bob\",\"count\":3}" };
            var parsed = req.BodyAs<Sample>();
            Assert.AreEqual("Bob", parsed.Name);
            Assert.AreEqual(3, parsed.Count);
            Assert.IsNull(new ModWebRequest { Body = "not json" }.BodyAs<Sample>());
        }

        private sealed class Sample
        {
            public string Name { get; set; }
            public int Count { get; set; }
        }
    }
}
