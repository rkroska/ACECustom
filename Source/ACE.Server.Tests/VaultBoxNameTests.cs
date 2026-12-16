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

        // /storage rename: which words are the strongbox (CodeRabbit #699: the selection is tested without the database or world queue)
        private static readonly VaultManager.PageRow[] Boxes =
        {
            new(1, 1, false, "Food"),
            new(2, 2, false, "Bow Stash"),
            new(3, 3, false, "Bow Stash Long"),
            new(4, 4, false, null),
            new(5, 2, true, "Quest Items"),
            new(6, 5, false, "Food"),
        };

        private static string Label(VaultManager.PageRow p) => p.Label;

        [DataTestMethod]
        [DataRow(new[] { "Bow Stash", "Long", "Axes" }, 1)]           // quoted: that strongbox, also with a "Bow Stash Long"
        [DataRow(new[] { "Bow", "Stash", "Long", "Axes" }, 3)]        // unquoted: the longest name that leaves a new name
        [DataRow(new[] { "3", "Food" }, 1)]
        [DataRow(new[] { "Strongbox", "3", "Food" }, 2)]
        [DataRow(new[] { "Strongbox (#3)", "Food" }, 1)]
        [DataRow(new[] { "Strongbox", "(#3)", "Food" }, 2)]
        [DataRow(new[] { "4", "Food", "(#1)" }, 1)]                   // strongbox 4, never strongbox 1
        [DataRow(new[] { "Food", "(#1)", "Meat" }, 2)]                // a whole name
        [DataRow(new[] { "p2", "Bows" }, 1)]
        [DataRow(new[] { "Quest", "Items", "(personal", "#2)", "X" }, 4)]
        [DataRow(new[] { "Bow Stash" }, 1)]                           // one word only: the name is cleared
        [DataRow(new[] { "Bow", "Stash" }, 2)]                        // the whole text is a name: cleared
        [DataRow(new[] { "Nothing", "Like", "It" }, 1)]               // no name: the first word, then "no strongbox named"
        public void RenameFindsTheBox(string[] words, int boxWords) =>
            Assert.AreEqual(boxWords, VaultManager.RenameBoxWords(words, Boxes, Label));

        [DataTestMethod]
        [DataRow("Bow Stash", 1)]                  // a name wins over the start of a longer one
        [DataRow("bow stash long", 1)]
        [DataRow("Bow", 2)]                        // only a start: both, the player picks by number
        [DataRow("Food", 2)]                       // two with one name
        [DataRow("Food (#5)", 1)]                  // the whole name tells them apart
        [DataRow("Quest Items (personal #2)", 1)]
        [DataRow("Strongbox", 0)]                  // an unnamed one is never found by a name
        [DataRow("Nothing", 0)]
        public void ANameFitsBoxes(string text, int count) =>
            Assert.AreEqual(count, VaultManager.BoxesFitting(Boxes, text, Label).Count);

        [TestMethod]
        public void ANameNotSavedYetCounts()
        {
            // the copy in memory is renamed already, the database row not: the new name finds it, the old one no longer does
            string InMemory(VaultManager.PageRow p) => p.Id == 1 ? "Meat" : p.Label;
            Assert.AreEqual(1, VaultManager.BoxesFitting(Boxes, "Meat", InMemory).Count);
            Assert.AreEqual(1, VaultManager.BoxesFitting(Boxes, "Food", InMemory).Count);
            Assert.AreEqual(1, VaultManager.RenameBoxWords(new[] { "Meat", "Fish" }, Boxes, InMemory));
        }
    }
}
