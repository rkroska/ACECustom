using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Factories;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.WorldObjects;

using Variant = ACE.Server.Factories.LootGenerationFactory.ZoneSetWeaponVariant;
using Slot = ACE.Server.Managers.ZoneControl.ZoneRareExchange.CommissionSlot;

namespace ACE.Server.Tests
{
    /// <summary>The T11+ rare exchange (2026-12-11): bags on rares, breakdown amounts, the hammer and commissions.</summary>
    [TestClass]
    public class ZoneRareExchangeTests
    {
        // -- bags on rares -------------------------------------------------------------------------------

        [TestMethod]
        public void BagRule_OnlySwapBags_UpToTheCap_WithTheFee()
        {
            Assert.IsNull(ZoneRareExchange.BagRule(2, 0, true, 250, 250, "Sword", "Pristine"));
            Assert.IsNull(ZoneRareExchange.BagRule(2, 1, true, 250, 1000, "Sword", "Pristine"));
            StringAssert.Contains(ZoneRareExchange.BagRule(2, 0, false, 250, 1000, "Sword", "Pristine"), "Bag of Exchange");
            StringAssert.Contains(ZoneRareExchange.BagRule(2, 2, true, 250, 1000, "Sword", "Ascendant"), "all 2 bags");
            StringAssert.Contains(ZoneRareExchange.BagRule(2, 0, true, 250, 249, "Sword", "Pristine"), "costs 250 pyreals");
            Assert.IsNull(ZoneRareExchange.BagRule(2, 0, true, 0, 0, "Sword", "Pristine"), "no fee: funds don't matter");
        }

        [TestMethod]
        public void BagRule_CapZero_LeavesTheOldRefusalToTheCaller()
            => Assert.IsNull(ZoneRareExchange.BagRule(0, 0, true, 250, 1000, "Sword", "Pristine"));

        [TestMethod]
        public void OnlyExchangeAlterationAndReforging_AreRareBags()
        {
            var allowed = new[] { GearEssences.EssenceKind.Trade, GearEssences.EssenceKind.Alteration, GearEssences.EssenceKind.Reforging };
            foreach (GearEssences.EssenceKind kind in System.Enum.GetValues(typeof(GearEssences.EssenceKind)))
                Assert.AreEqual(allowed.Contains(kind), ZoneRareExchange.IsRareBagKind(kind), kind.ToString());
        }

        [TestMethod]
        public void BagConfirmText_SaysWhichUseAndTheFee()
        {
            var saved = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("en-US");
            try
            {
                var text = ZoneRareExchange.BagConfirmText("Pristine", 1, 2, 250000000);
                StringAssert.Contains(text, "bag 2 of the 2");
                StringAssert.Contains(text, "250,000,000 pyreals");
                Assert.IsTrue(text.All(c => c < 128), "client text must be ASCII");
                Assert.IsFalse(ZoneRareExchange.BagConfirmText("Pristine", 0, 2, 0).Contains("pyreals"));
            }
            finally { System.Globalization.CultureInfo.CurrentCulture = saved; }
        }

        [TestMethod]
        public void BagsNeverAddAJinxToARare()
        {
            Assert.AreEqual(0.0, GearEssences.RareBaneChance(true, 1.0 / 3));
            Assert.AreEqual(1.0 / 3, GearEssences.RareBaneChance(false, 1.0 / 3));
            Assert.IsFalse(GearEssences.RollsBane(0.0, GearEssences.RareBaneChance(true, 1.0), 4), "a rare never rolls a Jinx");
        }

        // -- amounts -------------------------------------------------------------------------------------

        private static uint nextGuid = 0xF7100000;

        private static GenericObject Item(uint wcid, params (PropertyInt Prop, int Value)[] ints)
        {
            var w = new Weenie
            {
                WeenieClassId = wcid, ClassName = "test" + wcid, WeenieType = WeenieType.Generic,
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesString = new Dictionary<PropertyString, string> { [PropertyString.Name] = "Test Item" },
            };
            foreach (var (p, v) in ints) w.PropertiesInt[p] = v;
            return new GenericObject(w, new ObjectGuid(nextGuid++));
        }

        [TestMethod]
        public void OnlyTheLugianAetheriaHammer_OnARare_IsTheHammerPath()
        {
            var hammer = Item(ZoneRareExchange.HammerWcid);
            var otherTool = Item(12345);
            var pristine = Item(2000, (PropertyInt.ZcRare, (int)ZoneRareTier.Pristine));
            var ascendant = Item(2001, (PropertyInt.ZcRare, (int)ZoneRareTier.Ascendant));
            var ordinary = Item(2002);

            Assert.AreEqual(310148u, ZoneRareExchange.HammerWcid);
            Assert.IsTrue(ZoneRareExchange.IsHammerOnRare(hammer, pristine));
            Assert.IsTrue(ZoneRareExchange.IsHammerOnRare(hammer, ascendant));
            Assert.IsFalse(ZoneRareExchange.IsHammerOnRare(hammer, ordinary), "Aetheria and Corrupted weapons keep their recipes");
            Assert.IsFalse(ZoneRareExchange.IsHammerOnRare(otherTool, pristine));
            Assert.IsFalse(ZoneRareExchange.IsHammerOnRare(null, null));
        }

        [TestMethod]
        public void OnlyItemsWithASlot_AreCommissions()
        {
            Assert.IsTrue(ZoneRareExchange.IsCommission(Item(78782010, (PropertyInt.ZcRareCommissionSlot, 1), (PropertyInt.ZcRareCommissionTier, 1))));
            Assert.IsFalse(ZoneRareExchange.IsCommission(Item(78782000)), "Filings are not a commission");
            Assert.IsFalse(ZoneRareExchange.IsCommission(Item(2003, (PropertyInt.ZcRareCommissionSlot, 0))));
            Assert.IsFalse(ZoneRareExchange.IsCommission(null));
        }

        [TestMethod]
        public void FilingsFor_PristineOne_AscendantThree()
        {
            Assert.AreEqual(1, ZoneRareExchange.FilingsFor(ZoneRareTier.Pristine, 1, 3));
            Assert.AreEqual(3, ZoneRareExchange.FilingsFor(ZoneRareTier.Ascendant, 1, 3));
            Assert.AreEqual(0, ZoneRareExchange.FilingsFor(ZoneRareTier.None, 1, 3));
            Assert.AreEqual(0, ZoneRareExchange.FilingsFor(ZoneRareTier.Pristine, -5, 3), "a negative setting gives nothing");
        }

        // -- commission slots ----------------------------------------------------------------------------

        [TestMethod]
        public void EverySlot_HasAName_AndMakesOnePiece()
        {
            Assert.IsNull(ZoneRareExchange.CountsFor(Slot.None));
            foreach (Slot slot in System.Enum.GetValues(typeof(Slot)))
            {
                if (slot == Slot.None)
                    continue;
                var name = ZoneRareExchange.SlotName(slot);
                Assert.IsFalse(string.IsNullOrEmpty(name), slot.ToString());
                Assert.IsTrue(name.All(c => c < 128), slot.ToString());

                var one = ZoneRareExchange.CountsFor(slot);
                Assert.IsNotNull(one, slot.ToString());
                var pieces = (one.WeaponPicks?.Count ?? 0) + one.Helm + one.Chest + one.Shoulder + one.Bracer + one.Glove + one.Girth
                    + one.UpperLeg + one.LowerLeg + one.Boot + one.Shield + one.Amulet + one.Ring + one.Bracelet + one.Cloak
                    + one.Clothing + one.Trinket;
                Assert.AreEqual(1, pieces, slot.ToString());
                Assert.AreEqual(ZoneRareExchange.IsWeaponSlot(slot), one.WeaponPicks?.Count == 1, slot.ToString());
            }
        }

        [TestMethod]
        public void WeaponSlots_PickTheirSkill()
        {
            var expect = new Dictionary<Slot, Variant>
            {
                [Slot.HeavyWeapon] = Variant.Heavy, [Slot.LightWeapon] = Variant.Light, [Slot.FinesseWeapon] = Variant.Finesse,
                [Slot.TwoHandedWeapon] = Variant.TwoHanded, [Slot.Bow] = Variant.Bow, [Slot.Crossbow] = Variant.Crossbow,
                [Slot.ThrownWeapon] = Variant.Thrown, [Slot.WarCaster] = Variant.War, [Slot.VoidCaster] = Variant.Void,
            };
            foreach (var (slot, variant) in expect)
                Assert.AreEqual(variant, ZoneRareExchange.CountsFor(slot).WeaponPicks[0].Variant, slot.ToString());
        }

        [TestMethod]
        public void MeleeSkill_FollowsTheVariant()
        {
            for (var i = 0; i < 50; i++)
            {
                Assert.AreEqual(1, LootGenerationFactory.RollZoneSetMeleeSkill(Variant.Heavy, true));
                Assert.AreEqual(2, LootGenerationFactory.RollZoneSetMeleeSkill(Variant.Light, true));
                Assert.AreEqual(3, LootGenerationFactory.RollZoneSetMeleeSkill(Variant.Finesse, true));
                Assert.AreEqual(4, LootGenerationFactory.RollZoneSetMeleeSkill(Variant.TwoHanded, true));
                var oneHanded = LootGenerationFactory.RollZoneSetMeleeSkill(Variant.OneHanded, true);
                Assert.IsTrue(oneHanded >= 1 && oneHanded <= 3);
            }
        }

        [TestMethod]
        public void MissileKind_FollowsTheVariant()
        {
            Assert.AreEqual(0, LootGenerationFactory.MissileKindFor(Variant.Bow));
            Assert.AreEqual(1, LootGenerationFactory.MissileKindFor(Variant.Crossbow));
            Assert.AreEqual(2, LootGenerationFactory.MissileKindFor(Variant.Thrown));
            for (var i = 0; i < 50; i++)
            {
                var any = LootGenerationFactory.MissileKindFor(Variant.Any);
                Assert.IsTrue(any >= 0 && any <= 2);
            }
        }

        // -- the Slayer for a commissioned weapon --------------------------------------------------------

        private static KeyValuePair<string, ConcurrentDictionary<CreatureType, long>> Zone(string key, params (CreatureType, long)[] counts)
            => new(key, new ConcurrentDictionary<CreatureType, long>(counts.ToDictionary(c => c.Item1, c => c.Item2)));

        [TestMethod]
        public void PickFrom_UsesTheTiersZones()
        {
            var zones = new[] { Zone("A|11", (CreatureType.Ursuin, 5)), Zone("B|12", (CreatureType.Olthoi, 5)) };
            for (var r = 0.0; r <= 1.0; r += 0.1)
                Assert.AreEqual(CreatureType.Olthoi, ZoneSlayerPool.PickFrom(zones, 12, r));
        }

        [TestMethod]
        public void PickFrom_NoZoneOfTheTier_UsesEveryZone_EmptyIsNull()
        {
            var zones = new[] { Zone("A|11", (CreatureType.Ursuin, 1)), Zone("B|12", (CreatureType.Olthoi, 1)) };
            var seen = Enumerable.Range(0, 10).Select(i => ZoneSlayerPool.PickFrom(zones, 20, i / 10.0)).ToHashSet();
            CollectionAssert.AreEquivalent(new CreatureType?[] { CreatureType.Ursuin, CreatureType.Olthoi }, seen.ToArray());
            Assert.IsNull(ZoneSlayerPool.PickFrom(System.Array.Empty<KeyValuePair<string, ConcurrentDictionary<CreatureType, long>>>(), 11, 0.5));
        }

        [TestMethod]
        public void PickFrom_TierSuffixIsExact()
        {
            // "|1" must not match a "|11" zone
            var zones = new[] { Zone("A|11", (CreatureType.Ursuin, 1)), Zone("B|1", (CreatureType.Olthoi, 1)) };
            Assert.AreEqual(CreatureType.Olthoi, ZoneSlayerPool.PickFrom(zones, 1, 0.99));
        }
    }
}
