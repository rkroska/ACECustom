using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.Managers.ZoneScaling;
using ACE.Server.WorldObjects;

namespace ACE.Server.Tests
{
    /// <summary>Weapon crafting v2 (owner 2026-11-28): the bag roles (Key / Filler / Bane / Fixed), what each bag may see,
    /// remove, reroll and add, the Bag of Sundering, the bane roll and the weapon traits. Pure helpers and in-memory items;
    /// the live ladder and the database are never needed. The item paths end to end are a lab pass.</summary>
    [TestClass]
    public class GearEssencesCraftingV2Tests
    {
        private const int Bite = ZoneStatResolver.WeaponBiteKey, ArmorRend = ZoneStatResolver.WeaponArmorRendKey,
            Rend = ZoneStatResolver.WeaponRendPowerKey, Slayer = ZoneStatResolver.WeaponSlayerKey,
            ShieldCleave = ZoneStatResolver.WeaponShieldCleaveKey, Crush = ZoneStatResolver.WeaponCrushKey,
            ProcArc = ZoneStatResolver.WeaponProcArcDamageKey, ProcRing = ZoneStatResolver.WeaponProcRingDamageKey,
            SpellArmorRend = ZoneStatResolver.WeaponSpellArmorRendKey;

        private static T Make<T>(Func<Weenie, ObjectGuid, T> ctor, WeenieType type, uint id, string record) where T : WorldObject
        {
            var weenie = new Weenie { WeenieClassId = 457600 + id, ClassName = "TestCraftV2_" + id, WeenieType = type };
            var wo = ctor(weenie, new ObjectGuid(0xF0005800 + id));
            if (record != null)
                wo.SetProperty(PropertyString.ZcModifiers, record);
            return wo;
        }

        private static MeleeWeapon Sword(string record) => Make((w, g) => new MeleeWeapon(w, g), WeenieType.MeleeWeapon, 1, record);
        private static MissileLauncher Bow(string record) => Make((w, g) => new MissileLauncher(w, g), WeenieType.MissileLauncher, 2, record);
        private static Caster Wand(string record) => Make((w, g) => new Caster(w, g), WeenieType.Caster, 3, record);
        private static Clothing Helm(string record) => Make((w, g) => new Clothing(w, g), WeenieType.Clothing, 4, record);
        private static Missile Thrown(string record) => Make((w, g) => new Missile(w, g), WeenieType.Missile, 5, record);

        private static EvaluatedProfile Profile(params (string Stat, double Value)[] stats)
            => Profile(null, stats);

        private static EvaluatedProfile Profile(Dictionary<string, bool> cardToggles, params (string Stat, double Value)[] stats)
        {
            var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var (stat, value) in stats)
                values[stat] = value;
            return new EvaluatedProfile("T15 Default", 1, ZoneVariant.Minion, values, weaponCardToggles: cardToggles);
        }

        /// <summary>The live card chances (snapshot 2026-11-26): what a tier Default carries.</summary>
        private static (string, double)[] LiveCards(params (string, double)[] more) => new[]
        {
            (ZoneStat.WeaponImbueChance, 1.0), (ZoneStat.WeaponBiteChance, 0.18), (ZoneStat.WeaponCrushChance, 0.18),
            (ZoneStat.WeaponShieldCleaveChance, 0.10), (ZoneStat.WeaponArmorRendChance, 0.10),
            (ZoneStat.WeaponSpellArmorRendChance, 0.10), (ZoneStat.WeaponSlayerChance, 0.18),
        }.Concat(more).ToArray();

        // ---- roles: the allowlist ----

        [TestMethod]
        public void Roles_EveryCardHasTheRoleTheOwnerGaveIt()
        {
            var expected = new Dictionary<int, ZoneStatResolver.BagRole>
            {
                [Bite] = ZoneStatResolver.BagRole.Filler, [Crush] = ZoneStatResolver.BagRole.Filler, [ShieldCleave] = ZoneStatResolver.BagRole.Filler,
                [Rend] = ZoneStatResolver.BagRole.Key, [Slayer] = ZoneStatResolver.BagRole.Key, [ArmorRend] = ZoneStatResolver.BagRole.Key,
                [SpellArmorRend] = ZoneStatResolver.BagRole.Key,
                [ProcArc] = ZoneStatResolver.BagRole.Fixed, [ProcRing] = ZoneStatResolver.BagRole.Fixed,
            };
            // a card added later must be put in this table too: the role is the owner's decision, not a default
            CollectionAssert.AreEquivalent(expected.Keys.ToList(), ZoneStatResolver.WeaponSpecials.Select(c => c.Key).ToList());
            foreach (var card in ZoneStatResolver.WeaponSpecials)
                Assert.AreEqual(expected[card.Key], card.Role, card.Name);
            // no graded card is a bane: banes are traits
            Assert.IsFalse(ZoneStatResolver.WeaponSpecials.Any(c => c.Role == ZoneStatResolver.BagRole.Bane));
        }

        [TestMethod]
        public void Roles_OnlyTheRendingIsPutBackByACommonBag()
        {
            foreach (var card in ZoneStatResolver.WeaponSpecials)
                Assert.AreEqual(card == ZoneStatResolver.SpecRendPower, card.BagsRestore, card.Name);
        }

        [TestMethod]
        public void Roles_TheCardsABagSeesAreExactlyTheNonFixedOnes()
        {
            var seen = GearEssences.EssenceWeaponCards.Select(c => c.Key).ToList();
            CollectionAssert.AreEquivalent(new[] { Bite, ArmorRend, Rend, Slayer, ShieldCleave, Crush, SpellArmorRend }, seen);
        }

        [TestMethod]
        public void Roles_EveryCountedPropertyIsClassified()
        {
            // "Properties: N" counts the cards a bag sees, the traits and the Fixed table: so every Fixed CARD must be in the
            // table (or it would be counted nowhere), and Cleave and Split Arrows must be there as non-cards
            var fixedCards = ZoneStatResolver.WeaponSpecials.Where(c => c.Role == ZoneStatResolver.BagRole.Fixed).Select(c => c.Key).ToList();
            var table = GearEssences.FixedWeaponProperties;
            CollectionAssert.AreEquivalent(fixedCards, table.Where(f => f.CardKey.HasValue).Select(f => f.CardKey.Value).ToList());
            CollectionAssert.AreEquivalent(new[] { "Cleave", "Split Arrows" }, table.Where(f => !f.CardKey.HasValue).Select(f => f.Name).ToList());
        }

        [TestMethod]
        public void Roles_EveryCardABagCanAddHasAChanceStat()
        {
            foreach (var card in GearEssences.EssenceWeaponCards)
                Assert.IsNotNull(GearEssences.CardChanceStat(card), card.Name);   // Fillers, the Rending, and the key bags' cards
            foreach (var card in ZoneStatResolver.WeaponSpecials.Where(c => c.Role == ZoneStatResolver.BagRole.Fixed))
                Assert.IsNull(GearEssences.CardChanceStat(card), card.Name);
        }

        // ---- what each bag may touch on a weapon ----

        private static MeleeWeapon FullSword()
        {
            // every card, Cast on Strike (Arc), and one filler trait + one bane
            var sword = Sword("-11:500;-12:500;-13:500;-14:500;-15:500;-16:500;-17:500;28:500");
            WeaponTraits.Set(sword, WeaponTraits.Scholar, true);
            WeaponTraits.Set(sword, WeaponTraits.Feeble, true);
            return sword;
        }

        [TestMethod]
        public void Weapon_BagsSeeCardsAndTraits_NeverCastOnStrikeOrOldArmourLines()
        {
            CollectionAssert.AreEqual(new[] { Bite, ArmorRend, Rend, Slayer, ShieldCleave, Crush, WeaponTraits.ScholarKey, WeaponTraits.FeebleKey },
                GearEssences.SeenKeys(FullSword()));
        }

        [TestMethod]
        public void Weapon_CommonBagsRemoveOnlyFillersAndBanes()
        {
            CollectionAssert.AreEquivalent(new[] { Bite, ShieldCleave, Crush, WeaponTraits.ScholarKey, WeaponTraits.FeebleKey },
                GearEssences.RemovableKeys(FullSword()));
            // a weapon with nothing but its keys gives a removing bag nothing to take
            Assert.AreEqual(0, GearEssences.RemovableKeys(Sword("-12:500;-13:500;-14:500")).Count);
            Assert.AreEqual(0, GearEssences.RemovableKeys(Wand("-13:500;-14:500;-19:500")).Count);
        }

        [TestMethod]
        public void Weapon_ALockedFillerIsNotRemovable_ButStillCounts()
        {
            var sword = FullSword();
            sword.SetProperty(PropertyInt.GearEssenceLockedKey, Crush);
            CollectionAssert.AreEquivalent(new[] { Bite, ShieldCleave, WeaponTraits.ScholarKey, WeaponTraits.FeebleKey }, GearEssences.RemovableKeys(sword));
            Assert.AreEqual(5, GearEssences.StepCount(sword));   // the count is by role, locked or not

            sword.SetProperty(PropertyInt.GearEssenceLockedKey, WeaponTraits.ScholarKey);   // a filler trait can be locked too
            CollectionAssert.AreEquivalent(new[] { Bite, ShieldCleave, Crush, WeaponTraits.FeebleKey }, GearEssences.RemovableKeys(sword));
            Assert.AreEqual("- Locked: Scholar", GearEssences.LockedCardAppraisalLine(sword));
        }

        [TestMethod]
        public void Weapon_StepCountIsFillersAndBanesOnly()
        {
            Assert.AreEqual(5, GearEssences.StepCount(FullSword()));
            // a wiped weapon still has its keys and Cast on Strike: by the shown count Genesis could never be used on it
            Assert.AreEqual(0, GearEssences.StepCount(Sword("-12:500;-13:500;-14:500;-17:500;-18:500")));
            Assert.AreEqual(1, GearEssences.StepCount(Sword("-13:500;-16:500")));
            var baned = Sword("-13:500");
            WeaponTraits.Set(baned, WeaponTraits.Unlucky, true);
            Assert.AreEqual(1, GearEssences.StepCount(baned));   // a bane counts: Genesis is refused until it is gone
        }

        [TestMethod]
        public void Weapon_RerollBagsNeverPickATrait()
        {
            CollectionAssert.AreEquivalent(new[] { Bite, ArmorRend, Rend, Slayer, ShieldCleave, Crush }, GearEssences.GradedKeys(FullSword()));
            // a weapon with only traits has nothing to reroll
            var traitsOnly = Sword("");
            WeaponTraits.Set(traitsOnly, WeaponTraits.Chronicler, true);
            WeaponTraits.Set(traitsOnly, WeaponTraits.Vulnerable, true);
            Assert.AreEqual(0, GearEssences.GradedKeys(traitsOnly).Count);
            Assert.IsNull(GearEssences.SecondThoughtsKey(traitsOnly));
        }

        [TestMethod]
        public void Weapon_LockingNeverPicksABane_NorTheLockedOne()
        {
            var sword = FullSword();
            CollectionAssert.AreEquivalent(new[] { Bite, ArmorRend, Rend, Slayer, ShieldCleave, Crush, WeaponTraits.ScholarKey }, GearEssences.LockableKeys(sword));
            sword.SetProperty(PropertyInt.GearEssenceLockedKey, Slayer);
            Assert.IsFalse(GearEssences.LockableKeys(sword).Contains(Slayer));
            // only a bane on it: nothing to lock
            var baned = Sword("");
            WeaponTraits.Set(baned, WeaponTraits.Feeble, true);
            Assert.AreEqual(0, GearEssences.LockableKeys(baned).Count);
        }

        [TestMethod]
        public void Weapon_MadnessKeepsItsGamble_OnKeyCards()
        {
            // the one bag that still removes a Slayer or a Rending (owner 2026-11-28); never a trait, never an armor rend
            var (eligible, removable) = GearEssences.MadnessKeys(FullSword());
            CollectionAssert.AreEquivalent(new[] { Bite, Rend, Slayer, Crush }, eligible);
            CollectionAssert.AreEquivalent(new[] { Bite, Rend, Slayer, Crush }, removable);
        }

        [TestMethod]
        public void Weapon_BanditHiltStillKeepsBiteAndCrush()
        {
            var sword = FullSword();
            sword.SetProperty(PropertyFloat.ManaStoneDestroyChance, 0.01);
            sword.SetProperty(PropertyBool.Ivoryable, true);
            sword.SetProperty(PropertyInt.WieldSkillType2, 46);
            sword.SetProperty(PropertyInt.WieldRequirements2, 8);
            Assert.IsTrue(ZoneLootMutator.HasBanditHilt(sword));
            CollectionAssert.AreEquivalent(new[] { ShieldCleave, WeaponTraits.ScholarKey, WeaponTraits.FeebleKey }, GearEssences.RemovableKeys(sword));
            // ...and they do not count for the step bags either: no bag may ever remove them, so counted they would leave a
            // hilted weapon that carries both with no step bag it could use
            Assert.AreEqual(3, GearEssences.StepCount(sword));
            var hiltOnly = Sword("-11:500;-13:500;-16:500");
            hiltOnly.SetProperty(PropertyFloat.ManaStoneDestroyChance, 0.01);
            hiltOnly.SetProperty(PropertyBool.Ivoryable, true);
            hiltOnly.SetProperty(PropertyInt.WieldSkillType2, 46);
            hiltOnly.SetProperty(PropertyInt.WieldRequirements2, 8);
            Assert.AreEqual(0, GearEssences.StepCount(hiltOnly), "Genesis works on it");
            Assert.AreEqual(2, GearEssences.StepCount(Sword("-11:500;-13:500;-16:500")), "without the hilt both count");
        }

        // ---- armour and jewelry: the Chase lines are the keys ----

        [TestMethod]
        public void Armor_CommonBagsNeverRemoveAChaseLine()
        {
            // 19 Max Health, 25 Armor Level, 28 Damage Rating; 33 Crit Chance and 47 Max Health Pct are Chase; 49 Reinforced and
            // 50 Damage Resist are protected (never seen at all)
            var helm = Helm("19:500;25:500;28:500;33:2;47:2;49:2;50:900");
            CollectionAssert.AreEqual(new[] { 19, 25, 28, 33, 47 }, GearEssences.SeenKeys(helm));
            CollectionAssert.AreEquivalent(new[] { 19, 25, 28 }, GearEssences.RemovableKeys(helm));
            Assert.AreEqual(3, GearEssences.StepCount(helm));
            // the value bags and a Bag of Locking still reach a Chase line
            CollectionAssert.AreEquivalent(new[] { 19, 25, 28, 33, 47 }, GearEssences.GradedKeys(helm));
            CollectionAssert.AreEquivalent(new[] { 19, 25, 28, 33, 47 }, GearEssences.LockableKeys(helm));
            // a piece with only a Chase line and Reinforced counts 0: Genesis works on it
            Assert.AreEqual(0, GearEssences.StepCount(Helm("33:2;49:3;50:900")));
            Assert.AreEqual(0, GearEssences.RemovableKeys(Helm("33:2;49:3;50:900")).Count);
        }

        [TestMethod]
        public void Armor_EveryChaseLineIsOneOfTheFour()
        {
            var chase = ZoneModifiers.Catalog.Values.Where(GearEssences.IsChase).Select(d => d.Key).ToList();
            CollectionAssert.AreEquivalent(new[] { 33, 47, 48, 54 }, chase);
            Assert.IsFalse(GearEssences.IsChase(null));
        }

        [TestMethod]
        public void Armor_ABagNeverAddsAChaseLine_HoweverLikely()
        {
            // every line at a 100% chance: the candidates are the ordinary lines only
            var stats = ZoneModifiers.Catalog.Keys.Select(k => (ZoneModifiers.LineChanceStat(k), 1.0)).ToArray();
            var keys = GearEssences.LineCandidateKeys(Helm(""), Profile(stats), 15);
            Assert.IsTrue(keys.Count > 0);
            foreach (var chaseKey in new[] { 33, 47, 48, 54 })
                Assert.IsFalse(keys.Contains(chaseKey), $"Chase line {chaseKey} offered");
            Assert.IsTrue(keys.Contains(28), "an ordinary line is offered");
            // jewelry is the piece that can roll Life on Hit and Cast on Strike at drop (a helm can not): the same answer
            var ring = Helm("");
            ring.SetProperty(PropertyInt.ItemType, (int)ItemType.Jewelry);
            Assert.AreEqual(ZoneModifiers.SlotMask.Jewelry, ZoneModifiers.PieceMask(ring));
            var ringKeys = GearEssences.LineCandidateKeys(ring, Profile(stats), 15);
            foreach (var chaseKey in new[] { 33, 47, 48, 54 })
                Assert.IsFalse(ringKeys.Contains(chaseKey), $"Chase line {chaseKey} offered on jewelry");
            Assert.IsTrue(ringKeys.Contains(28), "an ordinary line is offered on jewelry");
            // and with ONLY Chase lines having a chance, nothing is offered: a bag refuses instead of forcing one
            var onlyChase = new[] { 33, 47, 48, 54 }.Select(k => (ZoneModifiers.LineChanceStat(k), 1.0)).ToArray();
            Assert.AreEqual(0, GearEssences.LineCandidateKeys(Helm(""), Profile(onlyChase), 15).Count);
        }

        [TestMethod]
        public void Forgetfulness_TheLastProperty_IsCountedAsThePlayerSeesIt()
        {
            // a bow with a Cast on Strike card (Fixed: no bag sees it) and one bane shows "Properties: 2": the bane may go
            var bow = Bow("-17:500");
            WeaponTraits.Set(bow, WeaponTraits.Feeble, true);
            CollectionAssert.AreEqual(new[] { WeaponTraits.FeebleKey }, GearEssences.SeenKeys(bow));
            Assert.IsFalse(GearEssences.OnlyOnePropertyLeft(bow));
            // a weapon with only the bane keeps it: Forgetfulness never empties an item (Emptiness, Exchange, Alteration do)
            var bare = Bow("");
            WeaponTraits.Set(bare, WeaponTraits.Feeble, true);
            Assert.IsTrue(GearEssences.OnlyOnePropertyLeft(bare));
            // armour: one line is the last one, two are not
            Assert.IsTrue(GearEssences.OnlyOnePropertyLeft(Helm("28:500")));
            Assert.IsFalse(GearEssences.OnlyOnePropertyLeft(Helm("28:500;19:500")));
        }

        [TestMethod]
        public void Chronicler_TheCountGoesUpByOne_AndStopsAtTheTop()
        {
            Assert.AreEqual(1, WeaponTraits.NextKillCount(null));
            Assert.AreEqual(1, WeaponTraits.NextKillCount(0));
            Assert.AreEqual(1, WeaponTraits.NextKillCount(-5));
            Assert.AreEqual(6, WeaponTraits.NextKillCount(5));
            Assert.AreEqual(int.MaxValue, WeaponTraits.NextKillCount(int.MaxValue - 1));
            Assert.AreEqual(int.MaxValue, WeaponTraits.NextKillCount(int.MaxValue));
            // nobody, or nothing captured at the kill: nothing to count and nothing thrown
            Assert.IsNull(WeaponTraits.ChroniclerWeapons(null));
            WeaponTraits.CountKill(null, null);
        }

        // ---- the prompts' bane warning ----

        [TestMethod]
        public void BaneNote_AReplacingBagAlwaysWarns_ASingleAddOnlyWhileABaneIsLeft()
        {
            const string warning = " Each new property has a 33.3% chance to be a Jinx.";
            var sword = Sword("-13:500");
            sword.ImbuedEffect = ImbuedEffectType.SlashRending;
            Assert.AreEqual(warning, GearEssences.BaneNoteText(sword, 1.0 / 3.0, replacing: false));
            Assert.AreEqual(warning, GearEssences.BaneNoteText(sword, 1.0 / 3.0, replacing: true));

            // every bane on it: a single add has none left to give, but Reforging takes them off first and each new
            // property rolls again - the weapon a player reforges to clean it (review round 2)
            WeaponTraits.Set(sword, WeaponTraits.Impoverished, true);
            WeaponTraits.Set(sword, WeaponTraits.Unlucky, true);
            WeaponTraits.Set(sword, WeaponTraits.Feeble, true);
            Assert.AreEqual(warning, GearEssences.BaneNoteText(sword, 1.0 / 3.0, replacing: false), "one bane is left");
            WeaponTraits.Set(sword, WeaponTraits.Vulnerable, true);
            Assert.AreEqual("", GearEssences.BaneNoteText(sword, 1.0 / 3.0, replacing: false));
            Assert.AreEqual(warning, GearEssences.BaneNoteText(sword, 1.0 / 3.0, replacing: true));

            // banes off, a chance that is not a number, and armour: never a warning
            Assert.AreEqual("", GearEssences.BaneNoteText(sword, 0.0, replacing: true));
            Assert.AreEqual("", GearEssences.BaneNoteText(sword, double.NaN, replacing: true));
            Assert.AreEqual("", GearEssences.BaneNoteText(Helm("28:500"), 1.0 / 3.0, replacing: true));
            Assert.AreEqual(" Each new property has a 10% chance to be a Jinx.", GearEssences.BaneNoteText(Sword(""), 0.1, replacing: false));
        }

        [TestMethod]
        public void BaneChance_TheT25ValueNeedsTheT11Value()
        {
            // as for every anchored stat: the T25 value alone is ignored (the help says to set both)
            Assert.AreEqual(WeaponTraits.DefaultBaneChance, GearEssences.BaneChance(Profile((ZoneStat.BagBaneChanceT25, 0.05)), 25));
            Assert.AreEqual(0.05, GearEssences.BaneChance(Profile((ZoneStat.BagBaneChance, 0.25), (ZoneStat.BagBaneChanceT25, 0.05)), 25), 1e-12);
            Assert.AreEqual(0.25, GearEssences.BaneChance(Profile((ZoneStat.BagBaneChance, 0.25), (ZoneStat.BagBaneChanceT25, 0.05)), 11), 1e-12);
            Assert.AreEqual(0.15, GearEssences.BaneChance(Profile((ZoneStat.BagBaneChance, 0.25), (ZoneStat.BagBaneChanceT25, 0.05)), 18), 1e-12);
        }

        // ---- odd values and odd items (the adversarial review, 2026-11-28) ----

        [TestMethod]
        public void Hardening_AChanceThatIsNotANumberIsUnset()
        {
            // armour: a NaN chance was offered as a candidate, and the weighted pick then had nothing to pick
            Assert.AreEqual(0, GearEssences.LineCandidateKeys(Helm(""), Profile((ZoneModifiers.LineChanceStat(28), double.NaN)), 15).Count);
            var mixed = GearEssences.LineCandidateKeys(Helm(""), Profile((ZoneModifiers.LineChanceStat(28), double.NaN), (ZoneModifiers.LineChanceStat(19), 0.2)), 15);
            CollectionAssert.AreEqual(new[] { 19 }, mixed);
            // weapons: the same for a card's chance, and for the Sundering switch
            var sword = Sword("-13:500");
            sword.ImbuedEffect = ImbuedEffectType.SlashRending;
            var pool = GearEssences.WeaponAddPoolKeys(sword, Profile(LiveCards((ZoneStat.WeaponBiteChance, double.NaN), (ZoneStat.WeaponCrushChance, double.PositiveInfinity))), 15);
            Assert.IsFalse(pool.Fillers.Contains(Bite));
            Assert.IsFalse(pool.Fillers.Contains(Crush));
            Assert.IsTrue(pool.Weights.All(w => w > 0 && double.IsFinite(w)));
            StringAssert.Contains(GearEssences.SunderRefusal(sword, SunderProfile((ZoneStat.WeaponArmorRendChance, double.NaN)), 15), "can't be added");
        }

        /// <summary>A huge filler weight is clamped to <see cref="GearEssences.MaxFillerWeight"/>, so the weights' sum stays finite
        /// and two heavy fillers share the picks (checked at chosen, evenly spaced rolls).</summary>
        [TestMethod]
        public void Hardening_AFillerWeightIsHeldToASaneTop()
        {
            Assert.AreEqual(GearEssences.MaxFillerWeight, GearEssences.FillerWeight(Profile((ZoneStat.BagFillerWeightScholar, 1e308)), WeaponTraits.Scholar, 15));
            Assert.AreEqual(GearEssences.MaxFillerWeight, GearEssences.FillerWeight(Profile((ZoneStat.BagFillerWeightScholar, 1001.0)), WeaponTraits.Scholar, 15));
            Assert.AreEqual(999.0, GearEssences.FillerWeight(Profile((ZoneStat.BagFillerWeightScholar, 999.0)), WeaponTraits.Scholar, 15));
            // so the weights' sum stays finite and every filler keeps its share: at 1e308 the last one was picked every time
            var sword = Sword("-13:500");
            sword.ImbuedEffect = ImbuedEffectType.SlashRending;
            var pool = GearEssences.WeaponAddPoolKeys(sword, Profile((ZoneStat.BagFillerWeightScholar, 1e308), (ZoneStat.BagFillerWeightFortunate, 1e308)), 15);
            Assert.IsTrue(double.IsFinite(pool.Weights.Sum()));
            var weights = pool.Weights.ToList();
            var picks = new Dictionary<int, int>();
            for (var i = 0; i < 4000; i++)
            {
                // the pick the bags make, at evenly spaced chosen rolls: the same every run, so a failure replays
                var index = GearEssences.WeightedIndex(weights, (i + 0.5) / 4000.0);
                picks[pool.Fillers[index]] = picks.GetValueOrDefault(pool.Fillers[index]) + 1;
            }
            Assert.IsTrue(picks.GetValueOrDefault(WeaponTraits.ScholarKey) > 1500 && picks.GetValueOrDefault(WeaponTraits.FortunateKey) > 1500, "the two heavy fillers share the picks");
        }

        [TestMethod]
        public void Hardening_ATraitKeyInTheRecordIsNotTheTrait()
        {
            // only the flags say which traits a weapon has: a record (hand-made) with trait keys must not pass for them
            var sword = Sword("-13:500;-20:1;-24:1;-25:1;-26:1;-27:1");
            sword.ImbuedEffect = ImbuedEffectType.SlashRending;
            Assert.AreEqual(0, WeaponTraits.On(sword).Count);
            var pool = GearEssences.WeaponAddPoolKeys(sword, Profile(LiveCards()), 15);
            Assert.IsTrue(pool.Fillers.Contains(WeaponTraits.ScholarKey));
            CollectionAssert.AreEqual(new[] { WeaponTraits.ImpoverishedKey, WeaponTraits.UnluckyKey, WeaponTraits.FeebleKey, WeaponTraits.VulnerableKey }, pool.Banes);
            CollectionAssert.AreEqual(new[] { Rend }, GearEssences.SeenKeys(sword));   // and no bag sees them as properties
        }

        [TestMethod]
        public void Hardening_TraitsMeanNothingOffAWeapon()
        {
            // an armour piece with the trait property and a trait lock (neither can happen through a bag)
            var helm = Helm("28:500");
            helm.SetProperty(PropertyInt.ZcWeaponTraits, (int)(WeaponTraitFlags.Scholar | WeaponTraitFlags.Feeble));
            helm.SetProperty(PropertyInt.GearEssenceLockedKey, WeaponTraits.ScholarKey);
            CollectionAssert.AreEqual(new[] { 28 }, GearEssences.SeenKeys(helm));
            Assert.AreEqual(1, GearEssences.StepCount(helm));
            Assert.IsNull(GearEssences.LockedCardAppraisalLine(helm));
        }

        [TestMethod]
        public void Hardening_ZeroIsZero_AndCountsAreNeverNegative()
        {
            // a size of -0 printed as "+-0%"
            var s = WeaponTraits.SettingsFrom(Profile((ZoneStat.BagTraitScholarXp, -0.0), (ZoneStat.BagTraitFeebleDamage, -0.0)), 15);
            Assert.AreEqual("+0% kill XP", WeaponTraits.Effect(WeaponTraits.Scholar, s));
            Assert.AreEqual("-0% damage dealt", WeaponTraits.Effect(WeaponTraits.Feeble, s));
            Assert.AreEqual(0, GearEssences.ReplacementCount(GearEssences.EssenceKind.Alteration, -1, 0, 5, 3));
            Assert.AreEqual(0, GearEssences.ReplacementCount(GearEssences.EssenceKind.Reforging, -4, 0, 5, 3));
            // the plain bag roll never asks for more than the random source can give (max-inclusive)
            var asked = 0;
            GearEssences.BagRollHits(int.MaxValue, 1.0, (lo, hi) => { asked = hi; return 1; }, () => 0.0);
            Assert.AreEqual(int.MaxValue - 1, asked);
        }

        // ---- the count rules ----

        [TestMethod]
        public void CountRefusal_SaysTheCountIsOfChangeableProperties()
        {
            StringAssert.Contains(GearEssences.CountRefusal(GearEssences.EssenceKind.Genesis, 2, "Bow"), "no properties a bag can change");
            StringAssert.Contains(GearEssences.CountRefusal(GearEssences.EssenceKind.Augmentation, 0, "Bow"), "exactly one property a bag can change");
            StringAssert.Contains(GearEssences.CountRefusal(GearEssences.EssenceKind.Alteration, 3, "Bow"), "one or two properties a bag can change");
            foreach (GearEssences.EssenceKind kind in Enum.GetValues(typeof(GearEssences.EssenceKind)))
                if (kind != GearEssences.EssenceKind.Genesis && kind != GearEssences.EssenceKind.Augmentation && kind != GearEssences.EssenceKind.Alteration)
                    Assert.IsNull(GearEssences.CountRefusal(kind, 3, "Bow"), kind.ToString());   // Sundering included: no count rule
        }

        // ---- the weapon add pool ----

        [TestMethod]
        public void AddPool_Melee_FillersAndTraits_NeverAKeyCard()
        {
            var sword = Sword("-13:500;-14:500");
            sword.ImbuedEffect = ImbuedEffectType.SlashRending;
            var (fillers, weights, banes, baneChance) = GearEssences.WeaponAddPoolKeys(sword, Profile(LiveCards()), 15);
            CollectionAssert.AreEqual(new[] { Bite, ShieldCleave, Crush, WeaponTraits.ScholarKey, WeaponTraits.FortunateKey, WeaponTraits.ChroniclerKey }, fillers);
            CollectionAssert.AreEqual(new[] { 0.18, 0.10, 0.18, 0.18, 0.18, 0.18 }, weights);
            CollectionAssert.AreEqual(new[] { WeaponTraits.ImpoverishedKey, WeaponTraits.UnluckyKey, WeaponTraits.FeebleKey, WeaponTraits.VulnerableKey }, banes);
            Assert.AreEqual(1.0 / 3.0, baneChance, 1e-12);
        }

        [TestMethod]
        public void AddPool_Caster_HasNoShieldCleave_AndNeverSpellArmorRend()
        {
            var wand = Wand("-13:500");
            wand.ImbuedEffect = ImbuedEffectType.FireRending;
            var (fillers, _, _, _) = GearEssences.WeaponAddPoolKeys(wand, Profile(LiveCards()), 15);
            CollectionAssert.AreEqual(new[] { Bite, Crush, WeaponTraits.ScholarKey, WeaponTraits.FortunateKey, WeaponTraits.ChroniclerKey }, fillers);
        }

        [TestMethod]
        public void AddPool_WhatTheWeaponHasIsNotOfferedAgain()
        {
            var sword = Sword("-11:500;-13:500;-15:500");
            sword.ImbuedEffect = ImbuedEffectType.SlashRending;
            WeaponTraits.Set(sword, WeaponTraits.Fortunate, true);
            WeaponTraits.Set(sword, WeaponTraits.Feeble, true);
            var (fillers, _, banes, _) = GearEssences.WeaponAddPoolKeys(sword, Profile(LiveCards()), 15);
            CollectionAssert.AreEqual(new[] { Crush, WeaponTraits.ScholarKey, WeaponTraits.ChroniclerKey }, fillers);
            CollectionAssert.AreEqual(new[] { WeaponTraits.ImpoverishedKey, WeaponTraits.UnluckyKey, WeaponTraits.VulnerableKey }, banes);
        }

        [TestMethod]
        public void AddPool_AMissingRendingIsPutBack_OnlyWhereEveryWeaponDropsWithOne()
        {
            // a weapon an old Bag of Emptiness wiped: no card, no rend bit
            var sword = Sword("");
            sword.W_DamageType = DamageType.Slash;
            var (fillers, weights, _, _) = GearEssences.WeaponAddPoolKeys(sword, Profile(LiveCards()), 15);
            Assert.AreEqual(Rend, fillers[1]);            // card order: Bite, Rending, Shield Cleave, Crush, then the traits
            Assert.AreEqual(1.0, weights[1]);
            CollectionAssert.AreEqual(new[] { Bite, Rend, ShieldCleave, Crush, WeaponTraits.ScholarKey, WeaponTraits.FortunateKey, WeaponTraits.ChroniclerKey }, fillers);

            // a rend bit already on the weapon (the player's own imbue: no card behind it) - never a second one
            sword.ImbuedEffect = ImbuedEffectType.SlashRending;
            Assert.IsFalse(GearEssences.WeaponAddPoolKeys(sword, Profile(LiveCards()), 15).Fillers.Contains(Rend));

            // any imbue of the player's own blocks it too
            var imbued = Sword("");
            imbued.W_DamageType = DamageType.Slash;
            imbued.ImbuedEffect = ImbuedEffectType.CriticalStrike;
            Assert.IsFalse(GearEssences.WeaponAddPoolKeys(imbued, Profile(LiveCards()), 15).Fillers.Contains(Rend));

            // a weapon with no damage type of its own has no rend to give
            Assert.IsFalse(GearEssences.WeaponAddPoolKeys(Sword(""), Profile(LiveCards()), 15).Fillers.Contains(Rend));

            // ONLY where every weapon of the tier drops with one (chance 1 or more): below that the Rending is a key card
            // that only drops - a bag can't tell "lost" from "never had" (review 2026-11-28)
            var bare = Sword("");
            bare.W_DamageType = DamageType.Slash;
            foreach (var chance in new[] { 0.99, 0.5, 0.0 })
                Assert.IsFalse(GearEssences.WeaponAddPoolKeys(bare, Profile(LiveCards((ZoneStat.WeaponImbueChance, chance))), 15).Fillers.Contains(Rend), $"chance {chance}");
            Assert.IsTrue(GearEssences.WeaponAddPoolKeys(bare, Profile(LiveCards((ZoneStat.WeaponImbueChance, 1.0))), 15).Fillers.Contains(Rend));
            Assert.IsTrue(GearEssences.WeaponAddPoolKeys(bare, Profile(LiveCards((ZoneStat.WeaponImbueChance, 3.0))), 15).Fillers.Contains(Rend));   // held to 1
            // the card switched off: not put back either
            Assert.IsFalse(GearEssences.WeaponAddPoolKeys(bare, Profile(new Dictionary<string, bool> { [ZoneStat.WeaponImbueChance] = false }, LiveCards()), 15).Fillers.Contains(Rend));
            // never on a thrown weapon: it rolls no cards at drop
            var thrown = Thrown("");
            thrown.W_DamageType = DamageType.Pierce;
            var thrownPool = GearEssences.WeaponAddPoolKeys(thrown, Profile(LiveCards()), 15).Fillers;
            Assert.IsFalse(thrownPool.Contains(Rend));
            Assert.IsFalse(thrownPool.Contains(ShieldCleave));
            Assert.IsTrue(thrownPool.Contains(Bite));
        }

        [TestMethod]
        public void AddPool_FollowsTheCardSwitchesAndChances()
        {
            var sword = Sword("-13:500");
            sword.ImbuedEffect = ImbuedEffectType.SlashRending;

            // Shield Cleave retired in Zone Control (chance 0): no bag adds it any more
            var retired = GearEssences.WeaponAddPoolKeys(sword, Profile(LiveCards((ZoneStat.WeaponShieldCleaveChance, 0.0))), 15);
            Assert.IsFalse(retired.Fillers.Contains(ShieldCleave));

            // a card switched off (weaponcard off) is not added either
            var off = GearEssences.WeaponAddPoolKeys(sword, Profile(new Dictionary<string, bool> { [ZoneStat.WeaponCrushChance] = false }, LiveCards()), 15);
            Assert.IsFalse(off.Fillers.Contains(Crush));
            Assert.IsTrue(off.Fillers.Contains(Bite));

            // a card with no chance authored at all is never added (a tier that authors none)
            var none = GearEssences.WeaponAddPoolKeys(sword, Profile(), 15);
            CollectionAssert.AreEqual(new[] { WeaponTraits.ScholarKey, WeaponTraits.FortunateKey, WeaponTraits.ChroniclerKey }, none.Fillers);
        }

        [TestMethod]
        public void AddPool_FillerWeightsAndTheBaneChanceAreZoneControlStats()
        {
            var sword = Sword("-13:500");
            sword.ImbuedEffect = ImbuedEffectType.SlashRending;
            var pool = GearEssences.WeaponAddPoolKeys(sword, Profile(LiveCards(
                (ZoneStat.BagFillerWeightScholar, 0.0), (ZoneStat.BagFillerWeightChronicler, 0.5), (ZoneStat.BagBaneChance, 0.0))), 15);
            Assert.IsFalse(pool.Fillers.Contains(WeaponTraits.ScholarKey));                        // weight 0: never added
            Assert.AreEqual(0.5, pool.Weights[pool.Fillers.IndexOf(WeaponTraits.ChroniclerKey)]);
            Assert.AreEqual(0.18, pool.Weights[pool.Fillers.IndexOf(WeaponTraits.FortunateKey)]);  // unset: the default
            Assert.AreEqual(0, pool.Banes.Count);                                                  // bane chance 0: banes are off
            Assert.AreEqual(0.0, pool.BaneChance);
        }

        [TestMethod]
        public void BaneChance_DefaultsBoundsAndTheT25Anchor()
        {
            Assert.AreEqual(1.0 / 3.0, GearEssences.BaneChance(null, 15), 1e-12);
            Assert.AreEqual(1.0 / 3.0, GearEssences.BaneChance(Profile(), 15), 1e-12);
            Assert.AreEqual(0.25, GearEssences.BaneChance(Profile((ZoneStat.BagBaneChance, 0.25)), 15));
            Assert.AreEqual(0.0, GearEssences.BaneChance(Profile((ZoneStat.BagBaneChance, -1.0)), 15));
            Assert.AreEqual(1.0, GearEssences.BaneChance(Profile((ZoneStat.BagBaneChance, 7.0)), 15));
            Assert.AreEqual(1.0 / 3.0, GearEssences.BaneChance(Profile((ZoneStat.BagBaneChance, double.NaN)), 15), 1e-12);
            // anchored: 0.4 at T11, 0.2 at T25, the straight line between
            var anchored = Profile((ZoneStat.BagBaneChance, 0.4), (ZoneStat.BagBaneChance + "_t25", 0.2));
            Assert.AreEqual(0.4, GearEssences.BaneChance(anchored, 11), 1e-12);
            Assert.AreEqual(0.3, GearEssences.BaneChance(anchored, 18), 1e-12);
            Assert.AreEqual(0.2, GearEssences.BaneChance(anchored, 25), 1e-12);
        }

        [TestMethod]
        public void FillerWeight_DefaultsAndBounds()
        {
            Assert.AreEqual(0.18, GearEssences.FillerWeight(null, WeaponTraits.Scholar, 15));
            Assert.AreEqual(0.18, GearEssences.FillerWeight(Profile(), WeaponTraits.Scholar, 15));
            Assert.AreEqual(2.5, GearEssences.FillerWeight(Profile((ZoneStat.BagFillerWeightScholar, 2.5)), WeaponTraits.Scholar, 15));
            Assert.AreEqual(0.0, GearEssences.FillerWeight(Profile((ZoneStat.BagFillerWeightScholar, -3.0)), WeaponTraits.Scholar, 15));
            Assert.AreEqual(0.18, GearEssences.FillerWeight(Profile((ZoneStat.BagFillerWeightScholar, double.PositiveInfinity)), WeaponTraits.Scholar, 15));
            // one filler's weight is not another's
            Assert.AreEqual(0.18, GearEssences.FillerWeight(Profile((ZoneStat.BagFillerWeightScholar, 2.5)), WeaponTraits.Fortunate, 15));
        }

        [TestMethod]
        public void RollsBane_OnlyUnderTheChance_AndOnlyWhileABaneIsLeft()
        {
            Assert.IsTrue(GearEssences.RollsBane(0.0, 1.0 / 3.0, 4));
            Assert.IsTrue(GearEssences.RollsBane(0.3333, 1.0 / 3.0, 1));
            Assert.IsFalse(GearEssences.RollsBane(0.3334, 1.0 / 3.0, 4));
            Assert.IsFalse(GearEssences.RollsBane(0.0, 1.0 / 3.0, 0));   // the weapon has every bane already
            Assert.IsFalse(GearEssences.RollsBane(0.0, 0.0, 4));         // banes switched off
            Assert.IsTrue(GearEssences.RollsBane(0.999999, 1.0, 4));     // chance 1: every add
            // over many rolls the share is the chance
            var rng = new Random(11);
            var hits = 0;
            for (var i = 0; i < 60000; i++)
                if (GearEssences.RollsBane(rng.NextDouble(), 1.0 / 3.0, 4)) hits++;
            Assert.AreEqual(20000, hits, 600);
        }

        // ---- the Bag of Sundering ----

        [TestMethod]
        public void Sundering_GivesEachWeaponTypeItsOwnArmorRend()
        {
            Assert.AreSame(ZoneStatResolver.SpecArmorRend, GearEssences.SunderCard(Sword("")));
            Assert.AreSame(ZoneStatResolver.SpecArmorRend, GearEssences.SunderCard(Bow("")));
            Assert.AreSame(ZoneStatResolver.SpecSpellArmorRend, GearEssences.SunderCard(Wand("")));
            Assert.IsNull(GearEssences.SunderCard(Helm("")));
            Assert.IsNull(GearEssences.SunderCard(null));
            // both of its cards are key cards with a chance stat (its Zone Control switch)
            Assert.AreEqual(ZoneStat.WeaponArmorRendChance, GearEssences.CardChanceStat(ZoneStatResolver.SpecArmorRend));
            Assert.AreEqual(ZoneStat.WeaponSpellArmorRendChance, GearEssences.CardChanceStat(ZoneStatResolver.SpecSpellArmorRend));
        }

        private static EvaluatedProfile SunderProfile(params (string, double)[] more)
            => Profile(LiveCards(new[] { (ZoneStat.WeaponModifierCap, 5.0) }.Concat(more).ToArray()));

        [TestMethod]
        public void Sundering_AddsOnlyWhereTheCardsOwnRulesAllow()
        {
            // a sword and a wand with room and no armor rend: allowed
            Assert.IsNull(GearEssences.SunderRefusal(Sword("-13:500;-14:500"), SunderProfile(), 15));
            Assert.IsNull(GearEssences.SunderRefusal(Bow("-13:500"), SunderProfile(), 15));
            Assert.IsNull(GearEssences.SunderRefusal(Wand("-13:500;-14:500"), SunderProfile(), 15));
            // not a weapon that can take one: armour, a thrown weapon
            StringAssert.Contains(GearEssences.SunderRefusal(Helm("28:500"), SunderProfile(), 15), "can't take an armor rend");
            StringAssert.Contains(GearEssences.SunderRefusal(Thrown(""), SunderProfile(), 15), "can't take an armor rend");
            Assert.IsNull(GearEssences.SunderCard(Thrown("")));
            // already there
            StringAssert.Contains(GearEssences.SunderRefusal(Sword("-12:500;-13:500"), SunderProfile(), 15), "already has Armor Rend");
            StringAssert.Contains(GearEssences.SunderRefusal(Wand("-19:500"), SunderProfile(), 15), "already has Spell Armor Rend");
            // a caster's Armor Rend card (never made by a drop) does not stand in for its own card, and the reverse
            Assert.IsNull(GearEssences.SunderRefusal(Wand("-12:500"), SunderProfile(), 15));
            // the card switched off, or with no chance at the tier: refused, like a new Slayer from Vengeance
            StringAssert.Contains(GearEssences.SunderRefusal(Sword("-13:500"), SunderProfile((ZoneStat.WeaponArmorRendChance, 0.0)), 15), "can't be added to tier 15 weapons");
            StringAssert.Contains(GearEssences.SunderRefusal(Wand("-13:500"), SunderProfile((ZoneStat.WeaponSpellArmorRendChance, 0.0)), 15), "can't be added to tier 15 weapons");
            var off = Profile(new Dictionary<string, bool> { [ZoneStat.WeaponArmorRendChance] = false }, LiveCards((ZoneStat.WeaponModifierCap, 5.0)));
            StringAssert.Contains(GearEssences.SunderRefusal(Sword("-13:500"), off, 15), "can't be added");
            Assert.IsNull(GearEssences.SunderRefusal(Wand("-13:500"), off, 15), "the caster's card has its own switch");
            // a sword's chance does not open a wand's card, and the reverse
            Assert.IsNull(GearEssences.SunderRefusal(Sword("-13:500"), SunderProfile((ZoneStat.WeaponSpellArmorRendChance, 0.0)), 15));

            // Armor Rend never next to an imbue of the player's own - Critical Strike, or an Armor Rending bit with no card
            var crit = Sword("-13:500");
            crit.ImbuedEffect = ImbuedEffectType.SlashRending | ImbuedEffectType.CriticalStrike;
            StringAssert.Contains(GearEssences.SunderRefusal(crit, SunderProfile(), 15), "imbue of its own");
            var ownArmorRend = Sword("-13:500");
            ownArmorRend.ImbuedEffect = ImbuedEffectType.SlashRending | ImbuedEffectType.ArmorRending;
            StringAssert.Contains(GearEssences.SunderRefusal(ownArmorRend, SunderProfile(), 15), "imbue of its own");
            // the weapon's own Rending card is not such an imbue
            var rended = Sword("-13:500");
            rended.ImbuedEffect = ImbuedEffectType.SlashRending;
            Assert.IsNull(GearEssences.SunderRefusal(rended, SunderProfile(), 15));
            // Spell Armor Rend sets no imbue bit: a caster's own imbue does not block it
            var critWand = Wand("-13:500");
            critWand.ImbuedEffect = ImbuedEffectType.FireRending | ImbuedEffectType.CriticalStrike;
            Assert.IsNull(GearEssences.SunderRefusal(critWand, SunderProfile(), 15));

            // the tier's limit counts everything: cards, Cast on Strike and traits
            StringAssert.Contains(GearEssences.SunderRefusal(Sword("-11:500;-13:500;-14:500;-15:500;-16:500"), SunderProfile(), 15), "as many properties as its tier allows (5)");
            StringAssert.Contains(GearEssences.SunderRefusal(Sword("-13:500;-14:500;-16:500;-17:500;-18:500"), SunderProfile(), 15), "tier allows (5)");
            var traited = Sword("-13:500;-14:500;-16:500");
            WeaponTraits.Set(traited, WeaponTraits.Scholar, true);
            Assert.IsNull(GearEssences.SunderRefusal(traited, SunderProfile(), 15), "4 of 5");
            WeaponTraits.Set(traited, WeaponTraits.Feeble, true);
            StringAssert.Contains(GearEssences.SunderRefusal(traited, SunderProfile(), 15), "tier allows (5)");
            // no limit authored: never refused for it
            Assert.IsNull(GearEssences.SunderRefusal(Sword("-11:500;-13:500;-14:500;-15:500;-16:500"), Profile(LiveCards()), 15));
        }

        [TestMethod]
        public void AddsAProperty_IsTheSixBagsThatUseTheAddPlanner()
        {
            var adding = new[]
            {
                GearEssences.EssenceKind.Gain, GearEssences.EssenceKind.Trade, GearEssences.EssenceKind.Genesis,
                GearEssences.EssenceKind.Augmentation, GearEssences.EssenceKind.Alteration, GearEssences.EssenceKind.Reforging,
            };
            foreach (GearEssences.EssenceKind kind in Enum.GetValues(typeof(GearEssences.EssenceKind)))
                Assert.AreEqual(adding.Contains(kind), GearEssences.AddsAProperty(kind), kind.ToString());   // the key bags add one named card: no bane roll
        }

        // ---- the bag roll with Fortunate / Unlucky ----

        [TestMethod]
        public void BagRoll_PlainRollWhenTheMultiplierIsOne()
        {
            var asked = new List<(int, int)>();
            int Next(int lo, int hi) { asked.Add((lo, hi)); return 1; }
            Assert.IsTrue(GearEssences.BagRollHits(1500, 1.0, Next, () => throw new InvalidOperationException("no chance roll at x1")));
            CollectionAssert.AreEqual(new[] { (1, 1500) }, asked);
            Assert.IsFalse(GearEssences.BagRollHits(1500, 1.0, (lo, hi) => 2, () => 0.0));
            // not a real number: the plain roll
            Assert.IsTrue(GearEssences.BagRollHits(1500, double.NaN, (lo, hi) => 1, () => 0.999));
            Assert.IsFalse(GearEssences.BagRollHits(1500, double.PositiveInfinity, (lo, hi) => 7, () => 0.0));
        }

        [TestMethod]
        public void BagRoll_ScalesTheChance()
        {
            int NoInt(int lo, int hi) => throw new InvalidOperationException("no whole-number roll off x1");
            // +1%: the threshold is 1.01 / 1500
            Assert.IsTrue(GearEssences.BagRollHits(1500, 1.01, NoInt, () => 1.01 / 1500 - 1e-9));
            Assert.IsFalse(GearEssences.BagRollHits(1500, 1.01, NoInt, () => 1.01 / 1500 + 1e-9));
            // -5%
            Assert.IsTrue(GearEssences.BagRollHits(1500, 0.95, NoInt, () => 0.95 / 1500 - 1e-9));
            Assert.IsFalse(GearEssences.BagRollHits(1500, 0.95, NoInt, () => 0.95 / 1500 + 1e-9));
            // never above a certain hit, never below none
            Assert.IsTrue(GearEssences.BagRollHits(2, 50.0, NoInt, () => 0.999999));
            Assert.IsFalse(GearEssences.BagRollHits(1500, 0.0, NoInt, () => 0.0));
            Assert.IsFalse(GearEssences.BagRollHits(1500, -2.0, NoInt, () => 0.0));
            // unset odds never drop, whatever the multiplier
            Assert.IsFalse(GearEssences.BagRollHits(0, 1.0, (lo, hi) => 1, () => 0.0));
            Assert.IsFalse(GearEssences.BagRollHits(0, 5.0, NoInt, () => 0.0));
        }

        // ---- the weapon traits ----

        [TestMethod]
        public void Traits_KeysSitInTheWeaponBlock_AndClashWithNoCard()
        {
            var keys = WeaponTraits.All.Select(t => t.Key).ToList();
            Assert.AreEqual(keys.Count, keys.Distinct().Count());
            foreach (var t in WeaponTraits.All)
            {
                Assert.IsTrue(ZoneStatResolver.IsWeaponKey(t.Key), t.Name);
                Assert.IsFalse(ZoneStatResolver.TryGetWeapon(t.Key, out _), t.Name);
                Assert.IsFalse(ZoneStatResolver.CanGoOverMax(t.Key), t.Name);     // Madness never touches a trait
                Assert.IsTrue(WeaponTraits.TryGet(t.Key, out var found) && ReferenceEquals(found, t));
                Assert.IsTrue(t.Role == ZoneStatResolver.BagRole.Filler || t.Role == ZoneStatResolver.BagRole.Bane, t.Name);
                Assert.AreEqual(t.IsBane, t.WeightStat == null, t.Name);          // a filler has a weight stat, a bane none
            }
            Assert.IsFalse(WeaponTraits.TryGet(Bite, out _));
            // each flag is one bit of its own; the fillers and banes the owner picked
            Assert.AreEqual(WeaponTraits.All.Count, WeaponTraits.All.Select(t => t.Flag).Distinct().Count());
            foreach (var t in WeaponTraits.All)
                Assert.AreEqual(1, System.Numerics.BitOperations.PopCount((uint)t.Flag), t.Name);
            CollectionAssert.AreEqual(new[] { "Scholar", "Fortunate", "Chronicler" }, WeaponTraits.All.Where(t => !t.IsBane).Select(t => t.Name).ToList());
            CollectionAssert.AreEqual(new[] { "Impoverished", "Unlucky", "Feeble", "Vulnerable" }, WeaponTraits.All.Where(t => t.IsBane).Select(t => t.Name).ToList());
        }

        [TestMethod]
        public void Traits_SetAndClear_OnTheFlagsProperty()
        {
            var sword = Sword("");
            Assert.AreEqual(0, WeaponTraits.On(sword).Count);
            Assert.IsNull(sword.GetProperty(PropertyInt.ZcWeaponTraits));

            WeaponTraits.Set(sword, WeaponTraits.Feeble, true);
            WeaponTraits.Set(sword, WeaponTraits.Scholar, true);
            WeaponTraits.Set(sword, WeaponTraits.Scholar, true);   // twice is once
            Assert.IsTrue(WeaponTraits.Has(sword, WeaponTraits.Scholar));
            Assert.IsFalse(WeaponTraits.Has(sword, WeaponTraits.Unlucky));
            CollectionAssert.AreEqual(new[] { WeaponTraits.Scholar, WeaponTraits.Feeble }, WeaponTraits.On(sword));   // fillers first
            Assert.AreEqual((int)(WeaponTraitFlags.Scholar | WeaponTraitFlags.Feeble), sword.GetProperty(PropertyInt.ZcWeaponTraits));

            WeaponTraits.Set(sword, WeaponTraits.Scholar, false);
            WeaponTraits.Set(sword, WeaponTraits.Feeble, false);
            WeaponTraits.Set(sword, WeaponTraits.Feeble, false);   // clearing what is not there changes nothing
            Assert.IsNull(sword.GetProperty(PropertyInt.ZcWeaponTraits), "an empty set leaves no property behind");
        }

        [TestMethod]
        public void Traits_BitsOfANewerBuildAreKeptAndIgnored()
        {
            const int future = 0x4000;
            var sword = Sword("");
            sword.SetProperty(PropertyInt.ZcWeaponTraits, future | (int)WeaponTraitFlags.Scholar);
            CollectionAssert.AreEqual(new[] { WeaponTraits.Scholar }, WeaponTraits.On(sword));
            WeaponTraits.Set(sword, WeaponTraits.Scholar, false);
            Assert.AreEqual(future, sword.GetProperty(PropertyInt.ZcWeaponTraits));   // not wiped by this build
            Assert.AreEqual(0, WeaponTraits.On(sword).Count);
            Assert.AreEqual(WeaponTraitFlags.None, WeaponTraits.FlagsOf(sword));
            Assert.AreEqual(WeaponTraitFlags.None, WeaponTraits.FlagsOf(null));
        }

        [TestMethod]
        public void TraitSettings_DefaultsAndBounds()
        {
            Assert.AreEqual(WeaponTraits.Defaults, WeaponTraits.SettingsFrom(null, 15));
            Assert.AreEqual(new WeaponTraits.TraitSettings(0.05, 0.10, 0.10, 0.05, 0.03, 0.03), WeaponTraits.Defaults);   // the owner's numbers
            var s = WeaponTraits.SettingsFrom(Profile(
                (ZoneStat.BagTraitScholarXp, 0.2), (ZoneStat.BagTraitFortunateBags, -1.0), (ZoneStat.BagTraitImpoverishedXp, 5.0),
                (ZoneStat.BagTraitUnluckyBags, double.NaN), (ZoneStat.BagTraitFeebleDamage, 0.0)), 15);
            Assert.AreEqual(0.2, s.ScholarXp);
            Assert.AreEqual(0.0, s.FortunateBags);       // below 0 is 0
            Assert.AreEqual(1.0, s.ImpoverishedXp);      // above 1 is 1
            Assert.AreEqual(0.05, s.UnluckyBags);        // not a number: the default
            Assert.AreEqual(0.0, s.FeebleDamage);        // 0 switches the effect off
            Assert.AreEqual(0.03, s.VulnerableDamage);   // unset: the default
            Assert.AreEqual(0.2, WeaponTraits.SizeOf(WeaponTraits.Scholar, s));
            Assert.AreEqual(0.0, WeaponTraits.SizeOf(WeaponTraits.Chronicler, s));
        }

        [TestMethod]
        public void Traits_NetNeverGoesBelowNothing()
        {
            Assert.AreEqual(1.0, WeaponTraits.Net(0.0, 0.0));
            Assert.AreEqual(1.05, WeaponTraits.Net(0.05, 0.0), 1e-12);
            Assert.AreEqual(0.95, WeaponTraits.Net(0.05, 0.10), 1e-12);   // Scholar and Impoverished on two wielded weapons
            Assert.AreEqual(0.0, WeaponTraits.Net(0.0, 1.0));
            Assert.AreEqual(0.0, WeaponTraits.Net(0.0, 3.0));
        }

        [TestMethod]
        public void Traits_AppraisalLines_NameEachTraitAndMarkBanes()
        {
            var sword = Sword("");
            Assert.AreEqual(0, WeaponTraits.AppraisalLines(sword, false, WeaponTraits.Defaults).Count);
            foreach (var t in WeaponTraits.All)
                WeaponTraits.Set(sword, t, true);
            sword.SetProperty(PropertyInt.ZcWeaponKills, 48213);
            CollectionAssert.AreEqual(new[]
            {
                "- Scholar: +5% kill XP", "- Fortunate: +10% Salvage Bag drops", "- Chronicler: 48,213 slain",
                "- Jinx, Impoverished: -10% kill XP", "- Jinx, Unlucky: -5% Salvage Bag drops",
                "- Jinx, Feeble: -3% damage dealt", "- Jinx, Vulnerable: +3% damage taken",
            }, WeaponTraits.AppraisalLines(sword, false, WeaponTraits.Defaults));

            // where the weapon's Zone power is off its traits are off too; the kill count is still a fact
            var locked = WeaponTraits.AppraisalLines(sword, true, WeaponTraits.Defaults);
            Assert.AreEqual("- Scholar: +5% kill XP (off here)", locked[0]);
            Assert.AreEqual("- Chronicler: 48,213 slain", locked[2]);
            Assert.AreEqual("- Jinx, Feeble: -3% damage dealt (off here)", locked[5]);
            // the client draws only plain ASCII
            foreach (var line in locked)
                Assert.IsFalse(line.Any(c => c > 126 || c < 32), line);
            // a fractional size keeps its digits
            Assert.AreEqual("+2.5% kill XP", WeaponTraits.Effect(WeaponTraits.Scholar, WeaponTraits.Defaults with { ScholarXp = 0.025 }));
        }

        [TestMethod]
        public void Traits_DamageMods_AreOneWithoutAPlayerOrTheBane()
        {
            var sword = Sword("");
            Assert.AreEqual(1.0f, WeaponTraits.DamageDealtMod(null, null));
            Assert.AreEqual(1.0f, WeaponTraits.DamageDealtMod(sword, null));       // no bane
            WeaponTraits.Set(sword, WeaponTraits.Feeble, true);
            Assert.AreEqual(1.0f, WeaponTraits.DamageDealtMod(sword, null));       // a bane, but no player wielding it (a monster's weapon)
            Assert.AreEqual(1.0f, WeaponTraits.DamageTakenMod(null));
        }

        private static (WeaponTraitFlags, WeaponTraits.TraitSettings) Held(WeaponTraitFlags flags, WeaponTraits.TraitSettings? s = null)
            => (flags, s ?? WeaponTraits.Defaults);

        [TestMethod]
        public void Traits_KillXpAndBagMultipliers_BonusUpPenaltyDown()
        {
            var none = new List<(WeaponTraitFlags, WeaponTraits.TraitSettings)>();
            Assert.AreEqual(1.0, WeaponTraits.KillXpMultiplier(none));
            Assert.AreEqual(1.0, WeaponTraits.BagDropMultiplier(none));
            Assert.AreEqual(1.0, WeaponTraits.KillXpMultiplier((IReadOnlyList<(WeaponTraitFlags, WeaponTraits.TraitSettings)>)null));

            // Scholar +5%, Impoverished -10%: the sign of each is the point of this test
            Assert.AreEqual(1.05, WeaponTraits.KillXpMultiplier(new[] { Held(WeaponTraitFlags.Scholar) }), 1e-12);
            Assert.AreEqual(0.90, WeaponTraits.KillXpMultiplier(new[] { Held(WeaponTraitFlags.Impoverished) }), 1e-12);
            Assert.AreEqual(0.95, WeaponTraits.KillXpMultiplier(new[] { Held(WeaponTraitFlags.Scholar | WeaponTraitFlags.Impoverished) }), 1e-12);
            // Fortunate +10%, Unlucky -5%
            Assert.AreEqual(1.10, WeaponTraits.BagDropMultiplier(new[] { Held(WeaponTraitFlags.Fortunate) }), 1e-12);
            Assert.AreEqual(0.95, WeaponTraits.BagDropMultiplier(new[] { Held(WeaponTraitFlags.Unlucky) }), 1e-12);
            Assert.AreEqual(1.05, WeaponTraits.BagDropMultiplier(new[] { Held(WeaponTraitFlags.Fortunate), Held(WeaponTraitFlags.Unlucky) }), 1e-12);
            // a trait of the other pair changes nothing
            Assert.AreEqual(1.0, WeaponTraits.KillXpMultiplier(new[] { Held(WeaponTraitFlags.Fortunate | WeaponTraitFlags.Feeble | WeaponTraitFlags.Chronicler) }));
            Assert.AreEqual(1.0, WeaponTraits.BagDropMultiplier(new[] { Held(WeaponTraitFlags.Scholar | WeaponTraitFlags.Vulnerable) }));
            // a penalty of 100% or more is nothing, never negative
            Assert.AreEqual(0.0, WeaponTraits.KillXpMultiplier(new[] { Held(WeaponTraitFlags.Impoverished, WeaponTraits.Defaults with { ImpoverishedXp = 1.0 }) }));
        }

        [TestMethod]
        public void Traits_OnTwoWieldedWeapons_CountOnce_TheLargerValue()
        {
            var t15 = WeaponTraits.Defaults;                                 // +5%
            var t25 = WeaponTraits.Defaults with { ScholarXp = 0.20 };       // a tier that authors a larger Scholar
            // the same trait on both hands: once, and the larger of the two tiers' values - never 1.25
            Assert.AreEqual(1.20, WeaponTraits.KillXpMultiplier(new[] { Held(WeaponTraitFlags.Scholar, t15), Held(WeaponTraitFlags.Scholar, t25) }), 1e-12);
            Assert.AreEqual(1.05, WeaponTraits.KillXpMultiplier(new[] { Held(WeaponTraitFlags.Scholar), Held(WeaponTraitFlags.Scholar) }), 1e-12);
            Assert.AreEqual(0.20, WeaponTraits.Largest(new[] { Held(WeaponTraitFlags.Scholar, t15), Held(WeaponTraitFlags.Scholar, t25) }, WeaponTraitFlags.Scholar, s => s.ScholarXp), 1e-12);
            // different traits on the two hands both count
            Assert.AreEqual(0.95, WeaponTraits.KillXpMultiplier(new[] { Held(WeaponTraitFlags.Scholar), Held(WeaponTraitFlags.Impoverished) }), 1e-12);
            // Vulnerable on both: +3% once
            Assert.AreEqual(1.03f, WeaponTraits.VulnerableMod(new[] { Held(WeaponTraitFlags.Vulnerable), Held(WeaponTraitFlags.Vulnerable) }), 1e-6f);
        }

        [TestMethod]
        public void Traits_FeebleLowersDamageDealt_VulnerableRaisesDamageTaken()
        {
            // Feeble: -3% on the hit made with that weapon
            Assert.AreEqual(0.97f, WeaponTraits.FeebleMod(WeaponTraitFlags.Feeble, WeaponTraits.Defaults), 1e-6f);
            Assert.AreEqual(0.97f, WeaponTraits.FeebleMod(WeaponTraitFlags.Feeble | WeaponTraitFlags.Scholar, WeaponTraits.Defaults), 1e-6f);
            Assert.AreEqual(1.0f, WeaponTraits.FeebleMod(WeaponTraitFlags.Vulnerable | WeaponTraitFlags.Scholar, WeaponTraits.Defaults));   // not the bane
            Assert.AreEqual(1.0f, WeaponTraits.FeebleMod(WeaponTraitFlags.None, WeaponTraits.Defaults));
            Assert.AreEqual(1.0f, WeaponTraits.FeebleMod(WeaponTraitFlags.Feeble, WeaponTraits.Defaults with { FeebleDamage = 0.0 }));     // switched off
            Assert.AreEqual(0.0f, WeaponTraits.FeebleMod(WeaponTraitFlags.Feeble, WeaponTraits.Defaults with { FeebleDamage = 1.0 }));     // never below nothing
            // Vulnerable: +3% on what the wielder takes
            Assert.AreEqual(1.03f, WeaponTraits.VulnerableMod(new[] { Held(WeaponTraitFlags.Vulnerable) }), 1e-6f);
            Assert.AreEqual(1.0f, WeaponTraits.VulnerableMod(new[] { Held(WeaponTraitFlags.Feeble | WeaponTraitFlags.Impoverished) }));
            Assert.AreEqual(1.0f, WeaponTraits.VulnerableMod(new List<(WeaponTraitFlags, WeaponTraits.TraitSettings)>()));
            Assert.AreEqual(1.0f, WeaponTraits.VulnerableMod(null));
        }

        [TestMethod]
        public void Traits_ScaleAmount_RoundsAndSaturates()
        {
            Assert.AreEqual(1_050_000L, WeaponTraits.ScaleAmount(1_000_000L, 1.05));
            Assert.AreEqual(900_000L, WeaponTraits.ScaleAmount(1_000_000L, 0.90));
            Assert.AreEqual(1_000_000L, WeaponTraits.ScaleAmount(1_000_000L, 1.0));
            Assert.AreEqual(1_000_000L, WeaponTraits.ScaleAmount(1_000_000L, double.NaN));               // not a number: unchanged
            Assert.AreEqual(1_000_000L, WeaponTraits.ScaleAmount(1_000_000L, double.PositiveInfinity));
            Assert.AreEqual(0L, WeaponTraits.ScaleAmount(1_000_000L, 0.0));
            Assert.AreEqual(0L, WeaponTraits.ScaleAmount(1_000_000L, -3.0));                             // never negative XP
            Assert.AreEqual(10L, WeaponTraits.ScaleAmount(10L, 1.05));                                   // 10.5 rounds to even, as the XP math around it does
            Assert.AreEqual(12L, WeaponTraits.ScaleAmount(11L, 1.05));                                   // 11.55
            Assert.AreEqual(long.MaxValue, WeaponTraits.ScaleAmount(long.MaxValue, 2.0));                // no overflow
            Assert.AreEqual(long.MaxValue, WeaponTraits.ScaleAmount(long.MaxValue - 5, 1.05));
            // nothing to scale, nobody to read
            Assert.AreEqual(0L, WeaponTraits.ScaleKillXp(0L, null));
            Assert.AreEqual(-5L, WeaponTraits.ScaleKillXp(-5L, null));
            Assert.AreEqual(1234L, WeaponTraits.ScaleKillXp(1234L, null));
        }

        // ---- the new stats ----

        /// <summary>The crafting v2 stats sit in <see cref="ZoneStat.All"/> as one block right after the Crushing Blow pair, each
        /// listed once and in the Salvage bags group; stats appended after the block do not fail it.</summary>
        [TestMethod]
        public void NewStats_AreOneAppendOnlyBlockOfAll_InTheBagGroup()
        {
            // pinned by where the block STARTS (right after the Crushing Blow pair), not by being the last entries of All:
            // the next stat appended after it must not fail this test
            var block = new[]
            {
                ZoneStat.BagWeightSundering, ZoneStat.BagBaneChance,
                ZoneStat.BagFillerWeightScholar, ZoneStat.BagFillerWeightFortunate, ZoneStat.BagFillerWeightChronicler,
                ZoneStat.BagTraitScholarXp, ZoneStat.BagTraitFortunateBags, ZoneStat.BagTraitImpoverishedXp, ZoneStat.BagTraitUnluckyBags,
                ZoneStat.BagTraitFeebleDamage, ZoneStat.BagTraitVulnerableDamage,
                ZoneStat.BagBaneChanceT25,
            };
            var start = Array.IndexOf(ZoneStat.All, block[0]);
            Assert.IsTrue(start > 0, "the block is in All");
            CollectionAssert.AreEqual(block, ZoneStat.All.Skip(start).Take(block.Length).ToArray());
            // the T25 anchor the help promises can be authored: a name that is not in All is refused as an unknown stat
            StringAssert.EndsWith(ZoneStat.BagBaneChanceT25, ZoneStatHelp.AnchorSuffix);
            Assert.AreEqual(ZoneStat.BagBaneChance, ZoneStat.BagBaneChanceT25.Substring(0, ZoneStat.BagBaneChanceT25.Length - ZoneStatHelp.AnchorSuffix.Length));
            Assert.IsNotNull(ZoneStatEditor.NormalizeStat(ZoneStat.BagBaneChanceT25));
            Assert.AreEqual("weapon_crush_crit_bonus_t25", ZoneStat.All[start - 1], "appended after the previous block (the Crushing Blow crit bonus pair)");
            foreach (var s in block)
            {
                Assert.AreEqual(1, ZoneStat.All.Count(x => string.Equals(x, s, StringComparison.OrdinalIgnoreCase)), s);
                Assert.AreEqual("Salvage bags", ZoneStatCatalog.GroupOf(s), s);
                Assert.IsNotNull(ZoneStatHelp.For(s), s);
                // none of them is shaped like a weapon card's drop chance: /zonecontrol weaponcard must never list one
                Assert.IsFalse(ZoneStat.WeaponCardChances.Contains(s), s);
            }
            // the bag's weight is listed with the other bag weights
            Assert.IsTrue(ZoneStat.BagWeightSundering.StartsWith("bag_weight_"));
        }
    }
}
