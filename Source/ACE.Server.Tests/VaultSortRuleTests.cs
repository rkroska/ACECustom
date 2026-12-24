using System.Linq;

using ACE.Server.Managers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>Strongbox sort rules (owner 12-14: "Lets keep it simple" - kinds like Pets, Essence, Bow, Melee, at most 3, and tiers).</summary>
    [TestClass]
    public class VaultSortRuleTests
    {
        [DataTestMethod]
        [DataRow("pets", "Pets")]
        [DataRow("essences", "Essences")]
        [DataRow("essence", "Essences")]
        [DataRow("auggems", "Aug Gems")]
        [DataRow("xbow", "Crossbows")]
        public void NewKinds(string text, string kind)
        {
            var rule = VaultManager.ParseRule(text, out var why);
            Assert.IsNotNull(rule, why);
            CollectionAssert.AreEqual(new[] { kind }, rule.Kinds.ToArray());
        }

        [DataTestMethod]
        [DataRow("melee bows pets")]          // a word for several is one
        [DataRow("weapons armor jewelry t16")]
        [DataRow("bow bows xbow pets t11-t25 high")]   // the same thing twice is one: 4 words, 3 things
        [DataRow("fire acid weapons")]        // a rule saved before 12-14 (damage words) still works
        [DataRow("swords rings")]
        [DataRow("rings ring bows pets")]     // one slot by two words is one (CodeRabbit #699)
        [DataRow("helm head helms boots feet rings")]
        [DataRow("components")]
        public void Taken(string text) => Assert.IsNotNull(VaultManager.ParseRule(text, out var why), why);

        [DataTestMethod]
        [DataRow("melee bows pets essences")]
        [DataRow("swords axes maces spears")]
        [DataRow("helms boots rings necklaces")]
        public void AtMostThreeKinds(string text)
        {
            Assert.IsNull(VaultManager.ParseRule(text, out var why));
            StringAssert.Contains(why, "at most 3");
        }

        [TestMethod]
        public void NoTier()
        {
            var rule = VaultManager.ParseRule("notier bows", out var why);
            Assert.IsNotNull(rule, why);
            CollectionAssert.AreEqual(new[] { (0, 0) }, rule.Tiers.ToArray());
            Assert.AreEqual("notier bows", rule.Text);
            Assert.IsNotNull(VaultManager.ParseRule("notier gems", out why), why);    // gems never have a tier: "no tier" is every one
            Assert.IsNull(VaultManager.ParseRule("t16 gems", out _));
            Assert.IsNull(VaultManager.ParseRule("t10 bows", out why));
            StringAssert.Contains(why, "notier");
        }

        [TestMethod]
        public void TiersToT25() => Assert.AreEqual((25, 25), VaultManager.ParseRule("t25 bows", out _).Tiers.Single());
    }
}
