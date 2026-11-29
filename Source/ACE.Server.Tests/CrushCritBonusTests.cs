using System.Collections.Generic;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.Managers.ZoneScaling;
using ACE.Server.WorldObjects;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Crushing Blow as a crit-damage bonus (owner 2026-11-26, CrushCritBonus): the cap and its anchors, the bonus per tier and roll,
    /// the card leaving the endgame crit race, the retail path left alone, the zone lock, and the spell path. Bands come from the
    /// built-in ladder (statsFetched with null stats), so no zone store or database is needed.
    /// </summary>
    [TestClass]
    public class CrushCritBonusTests
    {
        private const double Eps = 1e-9;

        private static MeleeWeapon Sword(int tier, int? crushGrade, double? stored)
        {
            var weenie = new Weenie { WeenieClassId = 424261, ClassName = "TestCrushSword", WeenieType = WeenieType.MeleeWeapon };
            var w = new MeleeWeapon(weenie, new ObjectGuid(0xF0004261));
            Stamp(w, tier, crushGrade, stored);
            return w;
        }

        private static Caster Wand(int tier, int? crushGrade, double? stored)
        {
            var weenie = new Weenie { WeenieClassId = 424262, ClassName = "TestCrushWand", WeenieType = WeenieType.Caster };
            var w = new Caster(weenie, new ObjectGuid(0xF0004262));
            Stamp(w, tier, crushGrade, stored);
            return w;
        }

        private static MissileLauncher Bow(int tier, int? crushGrade, double? stored)
        {
            var weenie = new Weenie { WeenieClassId = 424263, ClassName = "TestCrushBow", WeenieType = WeenieType.MissileLauncher };
            var w = new MissileLauncher(weenie, new ObjectGuid(0xF0004263));
            Stamp(w, tier, crushGrade, stored);
            return w;
        }

        private static void Stamp(WorldObject w, int tier, int? crushGrade, double? stored)
        {
            w.SetProperty(PropertyInt.ZcTier, tier);
            if (crushGrade.HasValue)
                w.SetProperty(PropertyString.ZcModifiers, $"{ZoneStatResolver.WeaponCrushKey}:{crushGrade.Value}");
            if (stored.HasValue)
                w.SetProperty(PropertyFloat.CriticalMultiplier, stored.Value);
        }

        private static double Bonus(int tier, int grade) => CrushCritBonus.ForGrade(tier, grade, null, statsFetched: true);

        // ---- the cap: the knob, its anchors and a per-tier override ----

        [TestMethod]
        public void Cap_Unset_IsTheBuiltInLine()
        {
            Assert.AreEqual(0.10, CrushCritBonus.CapAt(null, null, 11), Eps);
            Assert.AreEqual(0.10 + 0.15 * 4 / 14.0, CrushCritBonus.CapAt(null, null, 15), Eps);
            Assert.AreEqual(0.175, CrushCritBonus.CapAt(null, null, 18), Eps);
            Assert.AreEqual(0.25, CrushCritBonus.CapAt(null, null, 25), Eps);
            // clamped outside T11..T25, as GetT
            Assert.AreEqual(0.10, CrushCritBonus.CapAt(null, null, 5), Eps);
            Assert.AreEqual(0.25, CrushCritBonus.CapAt(null, null, 30), Eps);
            Assert.AreEqual(0.10 + 0.15 * 4 / 14.0, CrushCritBonus.CapFor(15, null), Eps);
            Assert.AreEqual(0.10 + 0.15 * 4 / 14.0, CrushCritBonus.CapFor(15, new Dictionary<string, StatCurve>()), Eps);
        }

        [TestMethod]
        public void Cap_FollowsTheGetTConvention()
        {
            // both anchors: the line between them
            Assert.AreEqual(0.12 + (0.30 - 0.12) * 0.5, CrushCritBonus.CapAt(0.12, 0.30, 18), Eps);
            // base without its twin: flat at every tier
            Assert.AreEqual(0.12, CrushCritBonus.CapAt(0.12, null, 11), Eps);
            Assert.AreEqual(0.12, CrushCritBonus.CapAt(0.12, null, 25), Eps);
            // a twin without the base is ignored (the base turns the knob on)
            Assert.AreEqual(0.25, CrushCritBonus.CapAt(null, 0.50, 25), Eps);
            // never below 0; a non-finite value counts as unset
            Assert.AreEqual(0.0, CrushCritBonus.CapAt(-0.2, null, 15), Eps);
            Assert.AreEqual(0.10, CrushCritBonus.CapAt(double.NaN, null, 11), Eps);

            // the same reads off a tier Default's Stats, under the real stat names
            var stats = new Dictionary<string, StatCurve>(System.StringComparer.OrdinalIgnoreCase)
            {
                [ZoneStat.WeaponCrushCritBonus] = new StatCurve { Base = 0.12 },
                [ZoneStat.WeaponCrushCritBonus + "_t25"] = new StatCurve { Base = 0.30 },
            };
            Assert.AreEqual(0.21, CrushCritBonus.CapFor(18, stats), Eps);
            var ev = new EvaluatedProfile("t", 1, ZoneVariant.Minion, new Dictionary<string, double>(System.StringComparer.OrdinalIgnoreCase)
            {
                [ZoneStat.WeaponCrushCritBonus] = 0.12,
                [ZoneStat.WeaponCrushCritBonus + "_t25"] = 0.30,
            });
            for (var tier = 11; tier <= 25; tier++)
                Assert.AreEqual(ev.GetT(ZoneStat.WeaponCrushCritBonus, -1, tier), CrushCritBonus.CapFor(tier, stats), Eps, $"T{tier} matches GetT");
        }

        [TestMethod]
        public void Cap_OneTierOverridden_ThroughTheDefaultMerge()
        {
            // the v11 anchor row authors the line; T17's own Default authors a flat 0.30 - the shadow rule drops the twin
            var anchor = new ZoneVariantProfile();
            anchor.Stats[ZoneStat.WeaponCrushCritBonus] = new StatCurve { Base = 0.10 };
            anchor.Stats[ZoneStat.WeaponCrushCritBonus + "_t25"] = new StatCurve { Base = 0.25 };
            var own = new ZoneVariantProfile();
            own.Stats[ZoneStat.WeaponCrushCritBonus] = new StatCurve { Base = 0.30 };

            var t17 = ZoneVariantProfile.Merge(anchor, own);
            Assert.AreEqual(0.30, CrushCritBonus.CapFor(17, t17.Stats), Eps, "the overridden tier");
            Assert.AreEqual(0.10 + 0.15 * 6 / 14.0, CrushCritBonus.CapFor(17, anchor.Stats), Eps, "a tier without its own row stays on the line");
        }

        [TestMethod]
        public void StatName_StaysWhereItWasAppended_AndHasHelp()
        {
            var all = ZoneStat.All;
            Assert.AreEqual("weapon_crush_crit_bonus", ZoneStat.WeaponCrushCritBonus);
            // append-only: the pair stays where it was added, directly after the Bag of Madness block; later stats follow it
            var at = System.Array.IndexOf(all, ZoneStat.WeaponCrushCritBonus);
            Assert.AreEqual(ZoneStat.BagMadnessShift, all[at - 1], "appended after the previous tail");
            Assert.AreEqual("weapon_crush_crit_bonus_t25", all[at + 1]);
            Assert.IsFalse(ZoneStat.IsWeaponCardChance(ZoneStat.WeaponCrushCritBonus), "not a card chance: the weaponcard verb must not list it");
            Assert.IsNotNull(ZoneStatHelp.For(ZoneStat.WeaponCrushCritBonus));
            Assert.IsNotNull(ZoneStatHelp.For("weapon_crush_crit_bonus_t25"));
            Assert.AreEqual("Weapon cards", ZoneStatCatalog.GroupOf(ZoneStat.WeaponCrushCritBonus));
        }

        // ---- the bonus: cap x card / band max ----

        [TestMethod]
        public void Bonus_BestAndWorstRoll_PerTier()
        {
            // the owner's table (2026-11-26): best / worst roll
            Assert.AreEqual(0.100, Bonus(11, 1000), 5e-4);
            Assert.AreEqual(0.081, Bonus(11, 0), 5e-4);
            Assert.AreEqual(0.143, Bonus(15, 1000), 5e-4);
            Assert.AreEqual(0.116, Bonus(15, 0), 5e-4);
            Assert.AreEqual(0.196, Bonus(20, 1000), 5e-4);
            Assert.AreEqual(0.159, Bonus(20, 0), 5e-4);
            Assert.AreEqual(0.250, Bonus(25, 1000), 5e-4);
            Assert.AreEqual(0.202, Bonus(25, 0), 5e-4);

            // exact: best = the cap; worst = cap x band min / band max
            Assert.AreEqual(0.10, Bonus(11, 1000), Eps);
            Assert.AreEqual(0.10 * 3.25 / 4.00, Bonus(11, 0), Eps);
            Assert.AreEqual(0.25 * 5.50 / 6.80, Bonus(25, 0), Eps);
            Assert.AreEqual(CrushCritBonus.CapAt(null, null, 15), Bonus(15, 1000), Eps);

            // linear in the grade
            Assert.AreEqual((Bonus(15, 0) + Bonus(15, 1000)) / 2, Bonus(15, 500), 1e-6);

            // what the appraisal / bag line shows
            Assert.AreEqual(" (crits +14.3%)", CrushCritBonus.Suffix(Bonus(15, 1000)));
            Assert.AreEqual(" (crits +11.6%)", CrushCritBonus.Suffix(Bonus(15, 0)));
            Assert.AreEqual(" (crits +10.0%)", CrushCritBonus.Suffix(Bonus(11, 1000)));
            Assert.AreEqual("", CrushCritBonus.Suffix(0));
        }

        [TestMethod]
        public void Bonus_OverMaxCard_GoesPastTheCap()
        {
            var cap = CrushCritBonus.CapAt(null, null, 15);
            var over = Bonus(15, ZoneStatResolver.GradeOverMaxCeiling);   // a Bag of Madness card at the 1250 ceiling
            Assert.IsTrue(over > cap + 1e-6, $"{over} > {cap}");
            // T15 band 3.893-4.800: grade 1250 = 4.800 + 0.25 x 0.907 = 5.027 -> cap x 5.027 / 4.800
            var lo = 3.25 + 2.25 * 4 / 14.0;
            var hi = 4.00 + 2.80 * 4 / 14.0;
            Assert.AreEqual(cap * (hi + 0.25 * (hi - lo)) / hi, over, 1e-9);
        }

        [TestMethod]
        public void Bonus_Degenerate_IsZero()
        {
            Assert.AreEqual(0.0, CrushCritBonus.Bonus(0, 4.8, 4.8));
            Assert.AreEqual(0.0, CrushCritBonus.Bonus(0.14, 0, 4.8));
            Assert.AreEqual(0.0, CrushCritBonus.Bonus(0.14, 4.8, 0));
            Assert.AreEqual(0.0, CrushCritBonus.Bonus(double.NaN, 4.8, 4.8));
            Assert.AreEqual(1.0f, CrushCritBonus.FinalMult(null, true));
        }

        [TestMethod]
        public void ForItem_ReadsTheRecordedGrade_NotTheStoredValue_NorTheHilt()
        {
            // the stored value is ignored: the record's grade on today's band is the truth
            var w = Sword(15, 1000, stored: 9.0);
            Assert.AreEqual(Bonus(15, 1000), CrushCritBonus.ForItem(w, null, statsFetched: true), Eps);
            Assert.IsTrue(CrushCritBonus.TryCardGrade(w, out var g) && g == 1000);
            // no card recorded = no bonus, whatever CriticalMultiplier holds (a crafted Abyssal Gem is not a card)
            var crafted = Sword(15, null, stored: 2.25);
            Assert.IsFalse(CrushCritBonus.TryCardGrade(crafted, out _));
            Assert.AreEqual(0.0, CrushCritBonus.ForItem(crafted, null, statsFetched: true));
        }

        // ---- the race: the card leaves it on the endgame path ----

        [TestMethod]
        public void EndgameRace_IgnoresTheCard()
        {
            const double card = 3.80;   // a 4.8x card, stored space
            // low augs: the floor 0.6 loses to the old card but now only races the default 1.0
            Assert.AreEqual(1.0f, CrushCritBonus.ComposeCritMod(card, true, false, false, 0f, crushAsBonus: true, null, 0.6f), 1e-6);
            // endgame augs: the floor wins either way
            Assert.AreEqual(6.4f, CrushCritBonus.ComposeCritMod(card, true, false, false, 0f, crushAsBonus: true, null, 6.4f), 1e-6);
            Assert.AreEqual(6.4f, CrushCritBonus.ComposeCritMod(card, true, false, false, 0f, crushAsBonus: false, null, 6.4f), 1e-6);
            // the card and no card now give the same multiplier
            Assert.AreEqual(CrushCritBonus.ComposeCritMod(null, false, false, false, 0f, true, null, 2.4f),
                CrushCritBonus.ComposeCritMod(card, true, false, false, 0f, true, null, 2.4f), 1e-6);
            // a Bandit Hilt's share is the weapon's own and stays in the race
            Assert.AreEqual(1.175f, CrushCritBonus.ComposeCritMod(card + 0.175, true, true, false, 0f, true, null, 0.6f), 1e-6);
            // a weapon with no recorded card keeps a crafted multiplier in the race
            Assert.AreEqual(2.25f, CrushCritBonus.ComposeCritMod(2.25, false, false, false, 0f, true, null, 0.6f), 1e-6);
            // Crippling Blow still races
            Assert.AreEqual(6.0f, CrushCritBonus.ComposeCritMod(card, true, false, false, 0f, true, 6.0f, 0.6f), 1e-6);
        }

        [TestMethod]
        public void RetailPath_KeepsTheCardInTheRace()
        {
            // off the endgame path the card IS the multiplier, exactly as before
            Assert.AreEqual(3.8f, CrushCritBonus.ComposeCritMod(3.8, true, false, false, 0f, crushAsBonus: false, null, 0f), 1e-6);
            Assert.AreEqual(3.8f, CrushCritBonus.ComposeCritMod(3.8, true, false, false, 0f, crushAsBonus: false, null, 0.6f), 1e-6);
            Assert.AreEqual(1.0f, CrushCritBonus.ComposeCritMod(null, false, false, false, 0f, crushAsBonus: false, null, 0f), 1e-6);

            // the real method: a non-player wielder (a monster swing, a test dummy) never takes the endgame rule
            var sword = Sword(15, 1000, stored: 3.8);
            Assert.AreEqual(3.8f, WorldObject.GetWeaponCritDamageMod(sword, null, null, null), 1e-6);
            Assert.IsFalse(WorldObject.CrushCritIsBonus(sword, null, spellCrushAsBonus: null));   // null = a swing
            Assert.IsFalse(CrushCritBonus.MeleeApplies(sword, null, locked: false));
            Assert.AreEqual(1.0f, WorldObject.CrushCritFinalMult(sword, null, spellCrushAsBonus: null));
            // a retail weapon with no stamp: unchanged
            var retail = Sword(0, null, stored: 2.25);
            retail.RemoveProperty(PropertyInt.ZcTier);
            Assert.AreEqual(2.25f, WorldObject.GetWeaponCritDamageMod(retail, null, null, null), 1e-6);
        }

        [TestMethod]
        public void ZoneLock_KeepsItsCappedCard_AndGivesNoBonus()
        {
            // locked: the capped T10 card races, no aug floor, no card removal - exactly as before
            Assert.AreEqual(2.25f, CrushCritBonus.ComposeCritMod(3.8, true, false, locked: true, lockedValue: 2.25f, crushAsBonus: false, null, 6.4f), 1e-6);
            // the gate: never while locked
            Assert.IsTrue(CrushCritBonus.Applies(true, true, locked: false));
            Assert.IsFalse(CrushCritBonus.Applies(true, true, locked: true));
            Assert.IsFalse(CrushCritBonus.Applies(true, endgameGear: false, locked: false));
            Assert.IsFalse(CrushCritBonus.Applies(isPlayer: false, true, false));
            Assert.IsFalse(CrushCritBonus.MeleeApplies(Sword(15, 1000, 3.8), null, locked: true));
            Assert.AreEqual(1.0f, CrushCritBonus.FinalMult(Sword(15, 1000, 3.8), applies: false));
        }

        // ---- spells: the wand's card follows the caller's mirror flag ----

        [TestMethod]
        public void SpellPath_WandCardLeavesTheRaceOnlyOnTheMirror()
        {
            var wand = Wand(15, 1000, stored: 3.8);
            // the mirror path (a Zone Control hand cast at a Zone Control monster): the card leaves the race
            Assert.AreEqual(1.0f, WorldObject.GetWeaponCritDamageMod(wand, null, null, null, spellCrushAsBonus: true), 1e-6);
            Assert.IsTrue(WorldObject.CrushCritIsBonus(wand, null, spellCrushAsBonus: true));
            // ...and its bonus is the card's, at the wand's tier
            Assert.AreEqual(Bonus(15, 1000), CrushCritBonus.ForItem(wand, null, statsFetched: true), Eps);
            // off the mirror (PvP, a proc, a base-world monster): the card is the multiplier, no bonus
            Assert.AreEqual(3.8f, WorldObject.GetWeaponCritDamageMod(wand, null, null, null, spellCrushAsBonus: false), 1e-6);
            Assert.AreEqual(3.8f, WorldObject.GetWeaponCritDamageMod(wand, null, null, null), 1e-6);
            Assert.IsFalse(WorldObject.CrushCritIsBonus(wand, null, spellCrushAsBonus: false));
            Assert.AreEqual(1.0f, WorldObject.CrushCritFinalMult(wand, null, spellCrushAsBonus: false));
            // a melee weapon on a spell path (its Cast on Strike) keeps the card whatever the flag says: only its SWING takes
            // the bonus (the next test)
            Assert.AreEqual(3.8f, WorldObject.GetWeaponCritDamageMod(Sword(15, 1000, 3.8), null, null, null, spellCrushAsBonus: true), 1e-6);
        }

        /// <summary>CodeRabbit #632 (second review): a Cast on Strike proc keeps the card as its crit multiplier and gets no
        /// bonus, from ANY weapon. A player's unlocked T11+ sword used to send its proc down the swing's gate.</summary>
        [TestMethod]
        public void Procs_KeepTheCardInTheRace_FromAnyWeapon()
        {
            // the rule, pure. spellMirror: null = a swing, a value = a spell (the caller's Zone Control crit mirror)
            const bool swingWouldApply = true;   // a player, Zone Control gear, not locked
            // a melee launcher: its swing takes the bonus...
            Assert.IsTrue(CrushCritBonus.IsBonus(locked: false, isCaster: false, spellMirror: null, swingApplies: swingWouldApply));
            // ...its Cast on Strike never does (a proc is never on the mirror; even a true flag changes nothing for a non-caster)
            Assert.IsFalse(CrushCritBonus.IsBonus(locked: false, isCaster: false, spellMirror: false, swingApplies: swingWouldApply));
            Assert.IsFalse(CrushCritBonus.IsBonus(locked: false, isCaster: false, spellMirror: true, swingApplies: swingWouldApply));
            // a wand: its hand cast on the mirror takes it, its proc and every off-mirror cast do not
            Assert.IsTrue(CrushCritBonus.IsBonus(locked: false, isCaster: true, spellMirror: true, swingApplies: false));
            Assert.IsFalse(CrushCritBonus.IsBonus(locked: false, isCaster: true, spellMirror: false, swingApplies: false));
            // a caster never takes the swing gate, and the zone lock switches every case off
            Assert.IsFalse(CrushCritBonus.IsBonus(locked: false, isCaster: true, spellMirror: null, swingApplies: false));
            Assert.IsFalse(CrushCritBonus.IsBonus(locked: true, isCaster: false, spellMirror: null, swingApplies: swingWouldApply));
            Assert.IsFalse(CrushCritBonus.IsBonus(locked: true, isCaster: true, spellMirror: true, swingApplies: false));

            // the real methods, a sword's and a bow's proc (spell callers pass the mirror, false for a proc): the card is the
            // multiplier and nothing multiplies the final crit
            foreach (var weapon in new WorldObject[] { Sword(15, 1000, 3.8), Bow(15, 1000, 3.8) })
            {
                Assert.IsFalse(WorldObject.CrushCritIsBonus(weapon, null, spellCrushAsBonus: false));
                Assert.AreEqual(3.8f, WorldObject.GetWeaponCritDamageMod(weapon, null, null, null, spellCrushAsBonus: false), 1e-6);
                Assert.AreEqual(1.0f, WorldObject.CrushCritFinalMult(weapon, null, spellCrushAsBonus: false));
            }
        }

        /// <summary>The spell paths whose crit mirror does not know the real proc status (the void DoT snapshot, a retail proc
        /// ring) pass the mirror only for a hand cast: a proc never takes the bonus, and a wand's card stays in its race.</summary>
        [TestMethod]
        public void SpellFlag_AProcNeverTakesTheBonus_EvenWhereTheMirrorIsOn()
        {
            Assert.IsTrue(CrushCritBonus.SpellFlag(mirror: true, realProc: false));    // a hand cast on the mirror
            Assert.IsFalse(CrushCritBonus.SpellFlag(mirror: true, realProc: true));    // a proc the mirror read as a hand cast
            Assert.IsFalse(CrushCritBonus.SpellFlag(mirror: false, realProc: false));  // off the mirror (retail, PvP)
            Assert.IsFalse(CrushCritBonus.SpellFlag(mirror: false, realProc: true));

            var wand = Wand(15, 1000, 3.8);
            // its hand cast on the mirror: the card leaves the race and is the bonus
            var hand = CrushCritBonus.SpellFlag(mirror: true, realProc: false);
            Assert.IsTrue(WorldObject.CrushCritIsBonus(wand, null, spellCrushAsBonus: hand));
            Assert.AreEqual(1.0f, WorldObject.GetWeaponCritDamageMod(wand, null, null, null, spellCrushAsBonus: hand), 1e-6);
            // its proc on the same mirror: the card is the multiplier and nothing multiplies the final crit
            var proc = CrushCritBonus.SpellFlag(mirror: true, realProc: true);
            Assert.IsFalse(WorldObject.CrushCritIsBonus(wand, null, spellCrushAsBonus: proc));
            Assert.AreEqual(3.8f, WorldObject.GetWeaponCritDamageMod(wand, null, null, null, spellCrushAsBonus: proc), 1e-6);
            Assert.AreEqual(1.0f, WorldObject.CrushCritFinalMult(wand, null, spellCrushAsBonus: proc));
        }

        // ---- CodeRabbit #632 ----

        /// <summary>/wsforge crush= records a grade only for a value inside the tier's band: an out-of-band value clamped to a
        /// grade would be rewritten to the band's edge by a later re-resolve (crush=2 on 3.25..4.00 became 3.25x).</summary>
        [TestMethod]
        public void ForgeGrade_OnlyInsideTheBand()
        {
            Assert.AreEqual(0, CrushCritBonus.ForgeGrade(3.25, 3.25, 4.00));
            Assert.AreEqual(1000, CrushCritBonus.ForgeGrade(4.00, 3.25, 4.00));
            Assert.AreEqual(500, CrushCritBonus.ForgeGrade(3.625, 3.25, 4.00));
            Assert.AreEqual(333, CrushCritBonus.ForgeGrade(3.50, 3.25, 4.00));   // (3.50 - 3.25) / 0.75 = 0.3333
            // outside: no grade, the forged multiplier stays as typed
            Assert.IsNull(CrushCritBonus.ForgeGrade(2.0, 3.25, 4.00));
            Assert.IsNull(CrushCritBonus.ForgeGrade(3.2499, 3.25, 4.00));
            Assert.IsNull(CrushCritBonus.ForgeGrade(4.0001, 3.25, 4.00));
            Assert.IsNull(CrushCritBonus.ForgeGrade(7.5, 3.25, 4.00));
            // a value typed as the edge is in the band, whatever the float noise
            Assert.AreEqual(1000, CrushCritBonus.ForgeGrade(4.00 + 1e-12, 3.25, 4.00));
            Assert.AreEqual(0, CrushCritBonus.ForgeGrade(3.25 - 1e-12, 3.25, 4.00));
            // a flat band: only its one value, at the top grade
            Assert.AreEqual(1000, CrushCritBonus.ForgeGrade(2.0, 2.0, 2.0));
            Assert.IsNull(CrushCritBonus.ForgeGrade(2.5, 2.0, 2.0));
            // a band given upside down reads the same
            Assert.AreEqual(500, CrushCritBonus.ForgeGrade(3.625, 4.00, 3.25));
            // not a real number: no grade
            Assert.IsNull(CrushCritBonus.ForgeGrade(double.NaN, 3.25, 4.00));
            Assert.IsNull(CrushCritBonus.ForgeGrade(3.5, double.NaN, 4.00));
            Assert.IsNull(CrushCritBonus.ForgeGrade(double.PositiveInfinity, 3.25, 4.00));
            // the live default bands: every in-band value round-trips to a value inside the band
            foreach (var tier in new[] { 11, 15, 25 })
            {
                var (lo, hi) = ZoneStatResolver.WeaponResolveBand(ZoneStatResolver.SpecCrush, tier, null, statsFetched: true);
                for (var i = 0; i <= 20; i++)
                {
                    var value = lo + (hi - lo) * i / 20.0;
                    var grade = CrushCritBonus.ForgeGrade(value, lo, hi);
                    Assert.IsNotNull(grade, $"T{tier} {value}");
                    Assert.AreEqual(value, ZoneStatResolver.CardValue(ZoneStatResolver.SpecCrush, lo, hi, grade.Value), (hi - lo) / 1000.0 + 1e-9, $"T{tier} {value}");
                }
            }
        }

        /// <summary>The appraisal shows the Crushing Blow line above a plain 2x crit, and for a recorded card whose bonus is
        /// live even when its band is a flat 2x (stored 1.0). A cardless 2x weapon stays hidden.</summary>
        [TestMethod]
        public void ShowsLine_AboveTwoTimes_OrWithALiveBonus()
        {
            Assert.IsTrue(CrushCritBonus.ShowsLine(2.8, 0.0));      // a crafted or locked multiplier, no bonus
            Assert.IsTrue(CrushCritBonus.ShowsLine(2.8, 0.14));
            Assert.IsTrue(CrushCritBonus.ShowsLine(1.0, 0.14));     // a card on a flat 2x band: the bonus is real
            Assert.IsTrue(CrushCritBonus.ShowsLine(null, 0.14));
            Assert.IsFalse(CrushCritBonus.ShowsLine(1.0, 0.0));     // an ordinary 2x crit
            Assert.IsFalse(CrushCritBonus.ShowsLine(null, 0.0));
            Assert.IsFalse(CrushCritBonus.ShowsLine(0.5, 0.0));
            // a card recorded on a flat 2x band does pay the bonus (so the line must show)
            var flat = Sword(15, 1000, stored: 1.0);
            Assert.IsTrue(CrushCritBonus.ForItem(flat, null, statsFetched: true) > 0.0);
            Assert.IsTrue(CrushCritBonus.ShowsLine(1.0, CrushCritBonus.ForItem(flat, null, statsFetched: true)));
        }
    }
}
