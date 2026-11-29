using System;
using System.IO;
using System.Linq;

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
        public void Unregister_RemovesOnlyThatMod()
        {
            ModWeb.RegisterFiles("testmod", root);
            ModWeb.RegisterPage("testmod", "page", "Page");
            ModWeb.RegisterApi("testmod", "status", _ => ModWebResponse.Text("ok"));
            ModWeb.RegisterPage("othermod", "page", "Other");

            ModWeb.Unregister("testmod");

            Assert.IsNull(ModWeb.ResolveFile("testmod", "", out _));
            Assert.IsNull(ModWeb.FindApi("testmod", "status"));
            Assert.IsFalse(ModWeb.PagesFor(AccessLevel.Admin).Any(p => p.Mod == "testmod"));
            Assert.IsTrue(ModWeb.PagesFor(AccessLevel.Admin).Any(p => p.Mod == "othermod"));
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

            // Routing sends the slash form to the same action: it must serve the index, not redirect to itself.
            var index = Serve("/mods/testmod/") as PhysicalFileResult;
            Assert.IsNotNull(index);
            Assert.AreEqual(Path.Combine(root, "index.html"), index.FileName);
        }

        private static IActionResult Serve(string requestPath)
        {
            var http = new DefaultHttpContext();
            http.Request.Path = requestPath;
            var controller = new ModWebController { ControllerContext = new ControllerContext { HttpContext = http } };
            return controller.ServeFile("testmod", null);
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
