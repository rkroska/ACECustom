using System;
using System.Collections.Generic;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Common;
using ACE.Server.Mods;

namespace ACE.Server.Tests
{
    /// <summary>
    /// A mod whose Stop throws must be disabled once.  ACE.Shared BasicMod answers a failed Stop by calling
    /// ModManager.DisableModByPath, which used to re-enter Disable and overflow the stack (2026-12-06).
    /// </summary>
    [TestClass]
    [DoNotParallelize] // changes the static ModManager.Mods and ConfigManager.Config
    public class ModDisableReentryTests
    {
        private sealed class ThrowingMod : IHarmonyMod
        {
            public string Path;
            public int Disposes;

            public void Initialize() { }

            public void Dispose()
            {
                Disposes++;
                if (Disposes > 20)
                    Assert.Fail("Dispose re-entered");

                // What BasicMod does after catching the Stop failure
                ModManager.DisableModByPath(Path);
                throw new InvalidOperationException("Stop failed");
            }
        }

        // A mod that disables itself from inside a normal Stop (BasicMod does this too) and does not throw
        private sealed class SwallowingMod : IHarmonyMod
        {
            public string Path;
            public int Disposes;

            public void Initialize() { }

            public void Dispose()
            {
                Disposes++;
                ModManager.DisableModByPath(Path);
            }
        }

        private static MasterConfiguration _savedConfig;

        [ClassCleanup]
        public static void ClassCleanup()
        {
            // ConfigManager.Config has no public setter; Initialize accepts the original value even when it was null
            ConfigManager.Initialize(_savedConfig);
        }

        [ClassInitialize]
        public static void ClassInit(TestContext context)
        {
            _savedConfig = ConfigManager.Config;
            // ModManager reads the mods directory from the config when first used
            ConfigManager.Initialize(new MasterConfiguration
            {
                Server = new GameConfiguration { ModsDirectory = System.IO.Path.GetTempPath() }
            });
        }

        [TestMethod]
        public void DisableWhoseDisposeCallsBackIntoDisableRunsOnce()
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ReentryMod");
            var mod = new ThrowingMod { Path = path };
            var container = new ModContainer { FolderPath = path, Instance = mod, Status = ModStatus.Active };

            var saved = ModManager.Mods;
            ModManager.Mods = new List<ModContainer> { container };
            try
            {
                try { container.Disable(); }
                catch (InvalidOperationException) { /* tolerated if it ever surfaces */ }

                Assert.AreEqual(1, mod.Disposes);
                Assert.AreEqual(ModStatus.Inactive, container.Status);
                Assert.IsNull(container.Instance);

                // a failed dispose must keep the re-enable barrier up, and Enable must not recreate an instance
                Assert.IsTrue(container.DisposeFailed);
                container.Enable();
                Assert.AreNotEqual(ModStatus.Active, container.Status);
                StringAssert.Contains(container.EnableRefusal, "failed to dispose");
            }
            finally
            {
                ModManager.Mods = saved;
            }
        }

        [TestMethod]
        public void DisableFromInsideACleanStopDoesNotBlockReEnable()
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ReentrySwallowMod");
            var mod = new SwallowingMod { Path = path };
            var container = new ModContainer { FolderPath = path, Instance = mod, Status = ModStatus.Active };

            var saved = ModManager.Mods;
            ModManager.Mods = new List<ModContainer> { container };
            try
            {
                container.Disable();

                Assert.AreEqual(1, mod.Disposes);
                Assert.AreEqual(ModStatus.Inactive, container.Status);
                Assert.IsFalse(container.DisposeFailed);

                // Enable is not refused for a failed dispose (this test has no DLL, so it stops later for another reason)
                container.Enable();
                Assert.IsFalse(container.EnableRefusal?.Contains("failed to dispose") ?? false);

                // a mod that stops cleanly and never calls back does not set the barrier
                var clean = new ModContainer { FolderPath = path, Instance = new CleanMod(), Status = ModStatus.Active };
                clean.Disable();
                Assert.IsFalse(clean.DisposeFailed);
            }
            finally
            {
                ModManager.Mods = saved;
            }
        }

        private sealed class CleanMod : IHarmonyMod
        {
            public void Initialize() { }
            public void Dispose() { }
        }
    }
}
