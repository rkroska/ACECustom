using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Managers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    // changes the shared discord_roles_admin_characters setting
    [TestClass]
    [DoNotParallelize]
    public class DiscordRolesAccessTests
    {
        private string _saved;

        [TestInitialize]
        public void Setup()
        {
            _saved = ServerConfig.discord_roles_admin_characters.Value;
            DiscordRolesAccess.ResetCache();
            DiscordRolesAccess.AccountOfCharacterForTests = name => name switch
            {
                "Genji Glove" => (uint?)7,
                "Bananator" => (uint?)9,
                _ => null,
            };
        }

        [TestCleanup]
        public void Cleanup()
        {
            ServerConfig.SetValue(nameof(ServerConfig.discord_roles_admin_characters), _saved ?? "", markModified: false);
            DiscordRolesAccess.AccountOfCharacterForTests = null;
            DiscordRolesAccess.ResetCache();
        }

        private static void SetList(string names)
        {
            ServerConfig.SetValue(nameof(ServerConfig.discord_roles_admin_characters), names, markModified: false);
            DiscordRolesAccess.ResetCache();
        }

        [TestMethod]
        public void OnlyAdminAccountsOwningAListedCharacterGetIn()
        {
            SetList("+Bananator,+Genji Glove,+Nobody");

            Assert.IsTrue(DiscordRolesAccess.IsAllowed(7, AccessLevel.Admin));
            Assert.IsTrue(DiscordRolesAccess.IsAllowed(9, AccessLevel.Admin));
            Assert.IsFalse(DiscordRolesAccess.IsAllowed(8, AccessLevel.Admin), "an admin account that isn't listed");
            Assert.IsFalse(DiscordRolesAccess.IsAllowed(7, AccessLevel.Developer), "listed, but not an Admin account");
            Assert.IsFalse(DiscordRolesAccess.IsAllowed(null, AccessLevel.Admin), "not signed in");
        }

        [TestMethod]
        public void AStarMeansEveryAdminAccount()
        {
            SetList(" * ");

            Assert.IsTrue(DiscordRolesAccess.EveryAdminAccount);
            Assert.AreEqual(0, DiscordRolesAccess.AllowedCharacters.Count);
            Assert.IsTrue(DiscordRolesAccess.IsAllowed(8, AccessLevel.Admin));
            Assert.IsFalse(DiscordRolesAccess.IsAllowed(8, AccessLevel.Envoy), "still Admin accounts only");
        }

        [TestMethod]
        public void AnEmptyListLetsNobodyIn()
        {
            SetList("");

            Assert.IsFalse(DiscordRolesAccess.EveryAdminAccount);
            Assert.IsFalse(DiscordRolesAccess.IsAllowed(7, AccessLevel.Admin), "a cleared setting closes the page");
            Assert.IsFalse(DiscordRolesAccess.IsAllowed(8, AccessLevel.Admin));
        }

        [TestMethod]
        public void ALookupThatFailsLetsNobodyIn()
        {
            SetList("+Genji Glove");
            DiscordRolesAccess.AccountOfCharacterForTests = _ => throw new System.InvalidOperationException("database down");

            Assert.IsFalse(DiscordRolesAccess.IsAllowed(7, AccessLevel.Admin));
        }

        [TestMethod]
        public void TheDefaultListIsTheFourIltAdmins()
        {
            var names = DiscordRolePlanner.ParseNameList(ServerConfig.discord_roles_admin_characters.Default);

            CollectionAssert.AreEqual(new[] { "Bananator", "Genji Glove", "Get Off My Lawn", "Faultless" }, names.ToArray());
        }

        [TestMethod]
        public void PortalSecurityCantOpenThePageBelowAdmin()
        {
            Assert.AreEqual((int)AccessLevel.Admin, PortalAccessManager.GetMinLevel(PortalPages.DiscordRoles));
            Assert.IsFalse(PortalAccessManager.UpdateLevels(
                new System.Collections.Generic.Dictionary<string, int> { [PortalPages.DiscordRoles] = (int)AccessLevel.Developer },
                out var error));
            StringAssert.Contains(error, "can't be opened below");
        }
    }
}
