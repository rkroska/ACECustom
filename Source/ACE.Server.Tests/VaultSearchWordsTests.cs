using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Server.Managers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>Search keywords (owner 12-14: "allow the Search to find items with those keywords tho. Such as Rend, Slayer, etc").</summary>
    [TestClass]
    public class VaultSearchWordsTests
    {
        [DataTestMethod]
        [DataRow("fire rend bow", "Fire Rend", "bow")]
        [DataRow("rend", "Rend", "")]
        [DataRow("olthoi slayer", "Olthoi Slayer", "")]
        [DataRow("olthoi larvae slayer", "Olthoi Larvae Slayer", "")]
        [DataRow("lightning rend", "Lightning Rend", "")]
        [DataRow("electric rend", "Lightning Rend", "")]
        [DataRow("void rend", "Void Rend", "")]
        [DataRow("nether rend", "Void Rend", "")]
        [DataRow("crit damage rating", "Crit Damage", "")]
        [DataRow("crit damage resist rating", "Crit Damage Resist", "")]
        [DataRow("healing boost rating", "Heal Boost", "")]
        [DataRow("unknown slayer", "Slayer", "unknown")]
        [DataRow("crit damage resist", "Crit Damage Resist", "")]
        [DataRow("crit damage", "Crit Damage", "")]
        [DataRow("crit", "Crit", "")]
        [DataRow("adepts set ring", "Adepts set", "ring")]
        [DataRow("t16", "T16", "")]
        [DataRow("t11-t15 bow", "T11-T15", "bow")]
        [DataRow("no tier", "No tier", "")]
        [DataRow("DR", "Damage Rating", "")]
        public void Reads(string query, string keyword, string name)
        {
            var s = VaultManager.SearchWords.Read(query);
            CollectionAssert.AreEqual(new[] { keyword }, s.Keywords.ToArray());
            Assert.AreEqual(name, s.NameText);
        }

        [DataTestMethod]
        [DataRow("great axe")]
        [DataRow("t5 sword")]        // below the first stamped tier: a name word
        [DataRow("fire")]            // a damage word alone is a name word
        [DataRow("mukkir")]
        public void NameOnly(string query)
        {
            var s = VaultManager.SearchWords.Read(query);
            Assert.IsFalse(s.HasKeywords);
            Assert.AreEqual(query, s.NameText);
        }

        private static System.Func<PropertyInt, int> Item(params (PropertyInt, int)[] props)
        {
            var d = props.ToDictionary(p => p.Item1, p => p.Item2);
            return p => d.GetValueOrDefault(p);
        }

        [TestMethod]
        public void Fits()
        {
            var fireBow = Item((PropertyInt.ImbuedEffect3, (int)ImbuedEffectType.FireRending), (PropertyInt.ZcTier, 16));
            Assert.IsTrue(VaultManager.SearchWords.Read("rend").KeywordsFit(fireBow));          // any imbue slot
            Assert.IsTrue(VaultManager.SearchWords.Read("fire rend t16").Fits("Yumi", fireBow));
            Assert.IsFalse(VaultManager.SearchWords.Read("acid rend").KeywordsFit(fireBow));
            Assert.IsFalse(VaultManager.SearchWords.Read("rend sword").Fits("Yumi", fireBow));
            Assert.IsFalse(VaultManager.SearchWords.Read("no tier").KeywordsFit(fireBow));
            Assert.IsTrue(VaultManager.SearchWords.Read("no tier").KeywordsFit(Item((PropertyInt.ZcTier, 8))));

            var slayer = Item((PropertyInt.SlayerCreatureType, (int)CreatureType.Olthoi));
            Assert.IsTrue(VaultManager.SearchWords.Read("slayer").KeywordsFit(slayer));
            Assert.IsTrue(VaultManager.SearchWords.Read("olthoi slayer").KeywordsFit(slayer));
            Assert.IsFalse(VaultManager.SearchWords.Read("undead slayer").KeywordsFit(slayer));

            var ring = Item((PropertyInt.GearCritDamage, 2), (PropertyInt.EquipmentSetId, (int)EquipmentSet.Adepts), (PropertyInt.WeaponAugScaleTier, 20));
            Assert.IsTrue(VaultManager.SearchWords.Read("cd adepts set t16+").KeywordsFit(ring));
            Assert.IsFalse(VaultManager.SearchWords.Read("cdr").KeywordsFit(ring));
            Assert.IsFalse(VaultManager.SearchWords.Read("rare").KeywordsFit(ring));
            Assert.IsTrue(VaultManager.SearchWords.Read("rare").KeywordsFit(Item((PropertyInt.RareId, 3))));
            Assert.IsTrue(VaultManager.SearchWords.Read("bonded").KeywordsFit(Item((PropertyInt.Bonded, 1))));
            Assert.IsFalse(VaultManager.SearchWords.Read("bonded").KeywordsFit(Item((PropertyInt.Bonded, 2))));   // Sticky
        }

        [DataTestMethod]   // review 12-14: a real name that holds a keyword is still found by it
        [DataRow("slayer essence", "Slayer Essence")]
        [DataRow("rare coin", "Rare Coin")]
        [DataRow("max health", "Stamp of Max Health")]
        [DataRow("adepts set imbue", "Adepts Set Imbue")]
        [DataRow("armor rend", "Vial of Armor Rend")]
        [DataRow("slayer", "Hollow Golem Slayer Gem")]
        [DataRow("set", "Adepts Set Imbue")]
        [DataRow("rare", "Rare Coin")]
        [DataRow("set", "Tassets Set")]
        [DataRow("slayer", "Golem Slayer")]
        [DataRow("slayer", "Slayer's Gem")]
        public void WholeNameStillFound(string query, string name)
        {
            var s = VaultManager.SearchWords.Read(query);
            Assert.IsTrue(s.HasKeywords);
            Assert.IsTrue(s.Fits(name, Item()));
            Assert.IsFalse(s.Fits("Yumi", Item()));
        }

        [DataTestMethod]   // one word: only as a whole word in the name
        [DataRow("set", "Studded Leather Tassets")]
        [DataRow("set", "Corset")]
        [DataRow("cr", "Scroll of Blades")]
        [DataRow("cr", "Crystal")]
        [DataRow("t16", "T160 Bow")]
        [DataRow("rend", "Rending Vial")]
        public void OneWordNotInsideAWord(string query, string name)
        {
            Assert.IsFalse(VaultManager.SearchWords.Read(query).Fits(name, Item()));
        }

        [TestMethod]
        public void QuotesRepeatsAndLimits()
        {
            var quoted = VaultManager.SearchWords.Read("\"set\" rend");
            CollectionAssert.AreEqual(new[] { "Rend" }, quoted.Keywords.ToArray());
            Assert.AreEqual("set", quoted.NameText);
            CollectionAssert.AreEqual(new[] { "No tier" }, VaultManager.SearchWords.Read("notier no tier notier").Keywords.ToArray());
            Assert.IsTrue(VaultManager.SearchWords.Read("rend cs cb dr drr cd cdr").TooMany);
            Assert.IsFalse(VaultManager.SearchWords.Read("rend cs cb dr drr cd").TooMany);
            CollectionAssert.AreEqual(new[] { "Slayer" }, VaultManager.SearchWords.Read("+5 slayer").Keywords.ToArray());   // "+5" is no creature
            CollectionAssert.AreEqual(new[] { "T11" }, VaultManager.SearchWords.Read("t5-t11").Keywords.ToArray());
            CollectionAssert.AreEqual(new[] { "Cold Rend" }, VaultManager.SearchWords.Read("frost rend cold rend").Keywords.ToArray());
            var alone = VaultManager.SearchWords.Read("\"set\"");   // a quoted word alone is a name search
            Assert.IsFalse(alone.HasKeywords);
            Assert.AreEqual("set", alone.WholeText);
            Assert.IsFalse(VaultManager.SearchWords.Read("cr").Fits("Scroll of Blades", Item()));   // one word: only the keyword, not every name with "cr"
            Assert.IsTrue(VaultManager.SearchWords.Read("cr").Fits("Scroll of Blades", Item((PropertyInt.GearCritResist, 1))));
        }

        [TestMethod]
        public void SlayerNames()
        {
            Assert.AreEqual("Olthoi Slayer", VaultManager.SlayerName((uint)CreatureType.Olthoi, false));
            Assert.AreEqual("Olthoi Larvae Slayer", VaultManager.SlayerName((uint)CreatureType.OlthoiLarvae, false));
            Assert.AreEqual("All Creatures Slayer", VaultManager.SlayerName(0, true));
            Assert.IsNull(VaultManager.SlayerName(0, false));
            Assert.IsNull(VaultManager.SlayerName((uint)CreatureType.Unknown, false));
            Assert.IsNull(VaultManager.SlayerName((uint)CreatureType.Player, false));
            Assert.IsNull(VaultManager.SlayerName(999999, false));
        }
    }
}
