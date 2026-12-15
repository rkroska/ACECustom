using ACE.Server.Managers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>Strongbox names in commands (owner 12-14: every one reads "name (#number)").</summary>
    [TestClass]
    public class VaultBoxNameTests
    {
        [DataTestMethod]
        [DataRow("3", false, 3)]
        [DataRow("p2", true, 2)]
        [DataRow("Strongbox (#3)", false, 3)]
        [DataRow("strongbox (personal #1)", true, 1)]
        [DataRow("Strongbox 3", false, 3)]
        [DataRow("Personal Strongbox 4", true, 4)]
        public void ANumberIsFound(string text, bool personal, int number)
        {
            Assert.IsTrue(VaultManager.TryBoxNumber(text, out var kind, out var n));
            Assert.AreEqual(personal ? VaultManager.PageKind.Attuned : VaultManager.PageKind.Account, kind);
            Assert.AreEqual(number, n);
        }

        [DataTestMethod]
        [DataRow("4 Food (#1)")]          // /storage rename 4 Food (#1): strongbox 4 and a new name, never strongbox 1
        [DataRow("Food (#1)")]            // a named one is found by its real name, not by the number in the text
        [DataRow("4 Strongbox (#1)")]
        [DataRow("Food")]
        public void NotANumber(string text) => Assert.IsFalse(VaultManager.TryBoxNumber(text, out _, out _));

        [DataTestMethod]
        [DataRow("Strongbox (#2)")]
        [DataRow("Food (#1)")]
        [DataRow("Food (personal #1)")]
        [DataRow("Food ( # 1 )")]
        [DataRow("3")]
        public void NotAName(string label) => Assert.IsNotNull(VaultManager.WhyNotLabel(label));

        [DataTestMethod]
        [DataRow("Food")]
        [DataRow("Strongbox")]
        [DataRow("Arrows #3")]
        public void AName(string label) => Assert.IsNull(VaultManager.WhyNotLabel(label));

        [TestMethod]
        public void PlainNames()
        {
            Assert.AreEqual("Strongbox (#3)", VaultManager.PlainName(false, 3));
            Assert.AreEqual("Strongbox (personal #1)", VaultManager.PlainName(true, 1));
        }
    }
}
