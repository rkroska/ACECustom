using System.Collections.Generic;
using ACE.Server.Managers.WeaponScaling;
using ACE.Server.Managers.ZoneControl;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Kill luminance per zone (LumBankRule, owner 2026-12-06 and 2026-12-28): which augs bank no luminance from kills in a zone.
    /// Pure rule plus the reward-tier ladder it reads; no DB, no player.
    /// </summary>
    [TestClass]
    public class LumBankRuleTests
    {
        private static bool Blocks(int augs, int zone, bool? zoneSwitch, long maxTier)
            => LumBankRule.Blocks(augs, LumBankRule.BlockTier(zone, zoneSwitch, maxTier));

        [TestMethod]
        public void Without_a_switch_only_zones_above_T15_are_off_and_only_for_T16_augs()
        {
            for (var augs = 0; augs <= 25; augs++)
                for (var zone = 0; zone <= 25; zone++)
                    Assert.AreEqual(augs >= 16 && zone >= 16, Blocks(augs, zone, null, 15), $"T{augs} augs, T{zone} zone");
        }

        [TestMethod]
        public void A_zone_switched_on_pays_everyone_whatever_the_setting()
        {
            foreach (var max in new long[] { -1, 0, 10, 15, 25 })
                for (var zone = 0; zone <= 25; zone++)
                    Assert.AreEqual(0, LumBankRule.BlockTier(zone, true, max), $"T{zone} zone, setting {max}");
        }

        [TestMethod]
        public void A_zone_switched_off_stops_players_with_its_own_augs()
        {
            Assert.IsTrue(Blocks(14, 14, false, 15));
            Assert.IsTrue(Blocks(16, 14, false, 15));
            Assert.IsFalse(Blocks(13, 14, false, 15), "T13 augs still bank in a T14 zone that is off");
            Assert.IsTrue(Blocks(14, 14, false, 0), "the switch works while the setting is 0");
            Assert.IsTrue(Blocks(16, 16, false, 0));
            Assert.IsFalse(Blocks(15, 16, false, 0));
        }

        [TestMethod]
        public void Switching_off_a_zone_that_is_already_off_by_its_tier_changes_nothing()
        {
            for (var zone = 16; zone <= 25; zone++)
                Assert.AreEqual(LumBankRule.BlockTier(zone, null, 15), LumBankRule.BlockTier(zone, false, 15), $"T{zone} zone");
        }

        [TestMethod]
        public void Zero_or_negative_setting_leaves_every_zone_on()
        {
            Assert.IsFalse(Blocks(25, 25, null, 0));
            Assert.IsFalse(Blocks(25, 25, null, -1));
        }

        [TestMethod]
        public void The_setting_moves_the_line()
        {
            Assert.IsFalse(Blocks(20, 20, null, 20));
            Assert.IsFalse(Blocks(21, 20, null, 20), "T21 augs still bank T20 kills");
            Assert.IsTrue(Blocks(21, 21, null, 20));
            Assert.IsTrue(Blocks(11, 11, null, 10), "a setting of 10 stops T11+ augs in T11+ zones");
        }

        [TestMethod]
        public void The_text_says_what_the_rule_does()
        {
            StringAssert.StartsWith(LumBankRule.Describe(16, null, true, 15), "OFF: players with the augs and Enlightenment for T16 bank none");
            StringAssert.Contains(LumBankRule.Describe(16, null, true, 15), "by tier: zones above T15 are off");
            Assert.AreEqual("ON: everyone banks it (set for this zone).", LumBankRule.Describe(16, true, true, 15));
            Assert.AreEqual("ON: everyone banks it (by tier: no zone is off).", LumBankRule.Describe(16, null, true, 0));
            StringAssert.Contains(LumBankRule.Describe(14, false, false, 15), "for T14 bank none");
            StringAssert.EndsWith(LumBankRule.Describe(14, false, false, 15), "right now everyone banks there.");
            Assert.AreEqual("auto,on,off", string.Join(",", LumBankRule.SwitchText(null), LumBankRule.SwitchText(true), LumBankRule.SwitchText(false)));
        }

        [TestMethod]
        public void The_text_names_the_zones_the_switch_is_for()
        {
            foreach (var tier in new[] { 7, 10, 26 })
                Assert.AreEqual("ON: everyone banks it (the switch is for T11-T25 zones).", LumBankRule.Describe(tier, null, true, 15));
            var plain = new ControlledArea { Name = "z", Variation = 16, Enabled = true };
            StringAssert.StartsWith(LumBankRule.Describe(plain, 15), "OFF: ", "a zone without landblocks is no Colosseum zone");
        }

        [TestMethod]
        public void A_Colosseum_zone_is_never_on()
        {
            foreach (var zoneSwitch in new bool?[] { null, true, false })
                Assert.IsFalse(LumBankRule.IsOn(16, zoneSwitch, true, 15), $"switch {LumBankRule.SwitchText(zoneSwitch)}");
            Assert.IsFalse(LumBankRule.IsOn(12, true, true, 15));

            Assert.IsTrue(LumBankRule.IsOn(16, true, false, 15));
            Assert.IsFalse(LumBankRule.IsOn(16, null, false, 15));
            Assert.IsTrue(LumBankRule.IsOn(15, null, false, 15));
            Assert.IsTrue(LumBankRule.IsOn(new ControlledArea { Name = "z", Variation = 16, KillLuminance = true }, 15), "a zone without landblocks is no Colosseum zone");

            // the real Colosseum landblocks: only a zone of nothing else counts as one
            var colosseum = new ControlledArea { Name = "z", Variation = 16, KillLuminance = true, Landblocks = new HashSet<ushort> { 0x00AF, 0x00B0 } };
            Assert.IsTrue(LumBankRule.IsColosseum(colosseum));
            Assert.IsFalse(LumBankRule.IsOn(colosseum, 15));
            StringAssert.StartsWith(LumBankRule.Describe(colosseum, 15), "none: ");
            colosseum.Landblocks.Add(0xF65B);
            Assert.IsFalse(LumBankRule.IsColosseum(colosseum));
            Assert.IsTrue(LumBankRule.IsOn(colosseum, 15));
        }

        /// <summary>One warning on entering, none while staying or when coming right back (owner 2026-12-29).</summary>
        [TestMethod]
        public void The_warning_comes_once_per_visit()
        {
            Assert.IsTrue(LumBankRule.ShouldWarn(1000, 0, 16, 0), "first time since login");
            Assert.IsFalse(LumBankRule.ShouldWarn(1002, 1000, 16, 16), "still standing there");
            Assert.IsFalse(LumBankRule.ShouldWarn(1000 + LumBankRule.WarnAgainSeconds - 1, 1000, 16, 16), "back after a short trip");
            Assert.IsTrue(LumBankRule.ShouldWarn(1000 + LumBankRule.WarnAgainSeconds, 1000, 16, 16), "a new visit");
            Assert.IsTrue(LumBankRule.ShouldWarn(1002, 1000, 15, 16), "a zone that starts at another tier");
        }

        /// <summary>History's Revert asks for Admin exactly when the change moves the switch.</summary>
        [TestMethod]
        public void A_change_of_the_switch_is_seen_in_the_change_log()
        {
            static bool Touches(string before, string after, string section = "zone:x") => ACE.Server.Web.Controllers.ZoneControlController.TouchesLuminance(
                new ZoneControlChange { Kind = ZoneControlChangeLog.KindSection, Section = section, OldJson = before, NewJson = after });
            const string on = "{\"KillLuminance\":true}", off = "{\"KillLuminance\":false}", unset = "{\"KillLuminance\":null}", old = "{\"Name\":\"x\"}";
            Assert.IsTrue(Touches(on, off));
            Assert.IsTrue(Touches(unset, on));
            Assert.IsTrue(Touches(old, off));
            Assert.IsTrue(Touches(on, null), "a removed zone that had a switch");
            Assert.IsFalse(Touches(old, unset), "a store from before the switch means the same as not set");
            Assert.IsFalse(Touches(null, old));
            Assert.IsFalse(Touches(on, on));
            Assert.IsFalse(Touches(on, off, "bounty:x"));
        }

        [TestMethod]
        public void No_zone_below_T11_can_be_off()
        {
            foreach (var zoneSwitch in new bool?[] { null, true, false })
            {
                Assert.IsFalse(Blocks(25, 0, zoneSwitch, 5), "retail");
                Assert.IsFalse(Blocks(25, TierRewardScale.BelowZoneTier, zoneSwitch, 5), "T10, even under a setting below 10");
            }
        }

        /// <summary>
        /// The folded ladder (WeaponScalingManager defaults, the same numbers the live server loads): T16 asks Creature 6,500
        /// and Item / Life 4,500 plus Enlightenment 325. T15 augs with ENL 325 stay T15 and bank T16 kills; T16 augs bank
        /// T16 kills only with less than ENL 325. Matches the 2026-12-06 in-game test (+Admin Test One at 6000/4000/4000 = T15, 6500/4500/4500 = T16).
        /// </summary>
        [TestMethod]
        public void T16_needs_its_own_augs_and_Enlightenment_325()
        {
            var rows = WeaponScalingManager.BuildDefaults().Tiers;

            var t15AugsEnl325 = TierHitGate.HighestTier(6000, 4000, 4000, rows, 325);
            var t16AugsEnl325 = TierHitGate.HighestTier(6500, 4500, 4500, rows, 325);
            var t16AugsEnl300 = TierHitGate.HighestTier(6500, 4500, 4500, rows, 300);

            Assert.AreEqual(15, t15AugsEnl325);
            Assert.AreEqual(16, t16AugsEnl325);
            Assert.AreEqual(15, t16AugsEnl300);
            Assert.IsFalse(Blocks(t15AugsEnl325, 16, null, 15), "T15 augs, ENL 325: banks");
            Assert.IsTrue(Blocks(t16AugsEnl325, 16, null, 15), "T16 augs, ENL 325: does not bank");
            Assert.IsFalse(Blocks(t16AugsEnl300, 16, null, 15), "T16 augs short of ENL 325: still T15, banks");
        }

        /// <summary>The augs of an offline character (staff dashboard, tier guide) are read from the stored properties.</summary>
        [TestMethod]
        public void Offline_record_gives_the_stored_augs()
        {
            var t16 = new System.Collections.Generic.Dictionary<ACE.Entity.Enum.Properties.PropertyInt64, long>
            {
                [ACE.Entity.Enum.Properties.PropertyInt64.LumAugCreatureCount] = 6500,
                [ACE.Entity.Enum.Properties.PropertyInt64.LumAugItemCount] = 4500,
                [ACE.Entity.Enum.Properties.PropertyInt64.LumAugLifeCount] = 4400,
            };
            Assert.AreEqual((6500L, 4500L, 4400L), ACE.Server.WorldObjects.Creature.EffectiveCilCounts(p => t16.TryGetValue(p, out var v) ? v : null));
            Assert.AreEqual((0L, 0L, 0L), ACE.Server.WorldObjects.Creature.EffectiveCilCounts(_ => null));
        }
    }
}
