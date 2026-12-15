using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.WorldObjects;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Earned augmentation gems (owner 2026-12-04, '/zonecontrol triune gemloot on'): the eight gems, what one gem and
    /// /usegems save (the luminance NPC's own price, gem by gem, and the Ancient Statue's coins - "the checks need to be
    /// absolutely perfect"), how far carried gems reach, what /usegems does with every stack, and the stacks of 1,000.
    /// Pure rules.
    /// </summary>
    [TestClass]
    public class AugGemsTests
    {
        // ---- the eight gems --------------------------------------------------------------------------------------------

        [TestMethod]
        public void The_Eight_Gems_Line_Up_With_The_Augs_The_School_Gems_And_The_Npc_Gems()
        {
            CollectionAssert.AreEqual(new[] { "Creature", "Item", "Life", "War", "Void", "Melee", "Missile", "Summon" }, AugGems.Kinds.Select(k => k.Name).ToArray());
            for (var i = 0; i < AugGems.Kinds.Length; i++)
            {
                Assert.AreEqual(i, AugGems.Kinds[i].Counter, "Kinds and AugPool.Counters share one order");
                Assert.AreEqual(AugGems.Kinds[i].Name, AugGems.Kinds[i].Aug.Name);
                Assert.AreEqual(AugGems.Kinds[i].IsSchool, AugGems.Kinds[i].Aug.IsSchool);
            }

            // the attack schools keep their gems
            foreach (var s in SchoolGems.Schools)
            {
                var k = AugGems.ForGem(s.GemWcid);
                Assert.IsNotNull(k, s.Name);
                Assert.AreEqual(s.Name, k.Name);
                Assert.AreEqual(s.GemName, k.GemName);
                Assert.AreEqual(AugGems.CounterOf(s.AugCount), k.Counter);
            }

            CollectionAssert.AreEqual(new uint[] { 98760550, 98760551, 98760552 }, AugGems.Kinds.Take(3).Select(k => k.GemWcid).ToArray());
            // Summon (2026-12-14): an attack school with a gem of its own (2026-12-14-00-Summon-Augmentation-Gem.sql)
            Assert.AreEqual(98760553u, AugGems.Kinds.Single(k => k.Name == "Summon").GemWcid);
            Assert.IsTrue(AugGems.Kinds.Single(k => k.Name == "Summon").IsSchool);
            Assert.AreEqual(8, AugGems.Kinds.Select(k => k.GemWcid).Distinct().Count());
            // the luminance NPC's 1x gems (EmoteManager, PromptAddAugment: the gem a 1x purchase uses up)
            CollectionAssert.AreEqual(new uint[] { 300005, 300006, 300007, 300008, 300009, 2003002, 2003003, 2003001 }, AugGems.Kinds.Select(k => k.PurchaseGemWcid).ToArray());
            // the Aug Planner's GEM_COINS (the Ancient Statue's price): only a stand-in when the weenies cannot be read
            CollectionAssert.AreEqual(new long[] { 3, 18, 12, 5, 5, 5, 5, 36 }, AugGems.Kinds.Select(k => k.FallbackCoins).ToArray());

            Assert.IsNull(AugGems.ForGem(777700053), "the old +10 school gem is not an earned gem");
            Assert.AreEqual(-1, AugGems.IndexOfGem(300005), "the luminance NPC's gem is not an earned gem");
        }

        // ---- luminance saved: the luminance NPC's own charge, gem by gem -------------------------------------------------

        /// <summary>The NPC's steps, copied from its PromptAddAugment cases (EmoteManager): X4, X8, X16, X24.</summary>
        private static readonly Dictionary<string, long[]> NpcSteps = new()
        {
            ["Creature"] = new long[] { 2750, 4000, 4750, 5250 },
            ["Item"] = new long[] { 1250, 2000, 3000, 3500 },
            ["Life"] = new long[] { 1000, 2000, 3000, 3750 },
            ["War"] = new long[] { 1750, 2500, 3000, 3750 },
            ["Void"] = new long[] { 1750, 2500, 3000, 3750 },
            ["Melee"] = new long[] { 1750, 2500, 3000, 3750 },
            ["Missile"] = new long[] { 1750, 2500, 3000, 3750 },
            ["Summon"] = new long[] { 1250, 2000, 3000, 3500 },   // Item's steps
        };

        /// <summary>The NPC's numbers today (its gems' emotes; AugPool keeps the same copy), percent as an exact decimal.</summary>
        private static readonly Dictionary<string, (double Base, double Pct, decimal PctExact)> NpcNumbers = new()
        {
            ["Creature"] = (750_000, 0.3, 0.3m),
            ["Item"] = (1_000_000, 0.65, 0.65m),
            ["Life"] = (975_000, 0.95, 0.95m),
            ["War"] = (750_000, 0.4, 0.4m),
            ["Void"] = (800_000, 0.6, 0.6m),
            ["Melee"] = (750_000, 0.4, 0.4m),
            ["Missile"] = (750_000, 0.4, 0.4m),
            ["Summon"] = (1_000_000, 0.65, 0.65m),   // the Summon gem 2003001
        };

        /// <summary>One 1x purchase at the luminance NPC, line for line as its PromptAddAugment case does it (augCount 1).</summary>
        private static long NpcOneGem(double baseCost, double percentIncrease, long priceFrom, long[] steps)
        {
            double totalCost = 0;
            for (int i = 0; i < 1; i++)
            {
                long currentAugCount = priceFrom + i;
                double augCost = baseCost + (currentAugCount * (baseCost * (1 + percentIncrease)));
                double multiplier = 1.0;
                if (currentAugCount >= steps[3])
                    multiplier = 24;
                else if (currentAugCount >= steps[2])
                    multiplier = 16;
                else if (currentAugCount >= steps[1])
                    multiplier = 8;
                else if (currentAugCount >= steps[0])
                    multiplier = 4;
                totalCost += augCost * multiplier;
            }
            return (long)totalCost;   // SpendLuminance((long)totalCost)
        }

        /// <summary>The same price in exact decimal arithmetic: no rounding anywhere.</summary>
        private static decimal Exact(double baseCost, decimal pct, long n, long[] steps)
        {
            var mult = n >= steps[3] ? 24m : n >= steps[2] ? 16m : n >= steps[1] ? 8m : n >= steps[0] ? 4m : 1m;
            var b = (decimal)baseCost;
            return (b + n * (b * (1m + pct))) * mult;
        }

        [TestMethod]
        public void The_Price_Steps_Are_The_Npcs()
        {
            foreach (var k in AugGems.Kinds)
            {
                var s = NpcSteps[k.Name];
                CollectionAssert.AreEqual(s, new[] { k.Aug.X4, k.Aug.X8, k.Aug.X16, k.Aug.X24 }, k.Name);
                Assert.AreEqual(NpcNumbers[k.Name].Base, k.Aug.Base, k.Name);
                Assert.AreEqual(NpcNumbers[k.Name].Pct, k.Aug.Pct, k.Name);
            }
        }

        [TestMethod]
        public void One_Gem_Saves_Exactly_What_The_Npc_Charges_For_That_Aug()
        {
            // every count from 0 to 12,000 (past every step and every tier end to T25), every aug
            foreach (var k in AugGems.Kinds)
            {
                var (b, p, pExact) = NpcNumbers[k.Name];
                var steps = NpcSteps[k.Name];
                for (long n = 0; n <= 12_000; n++)
                {
                    var saved = AugGems.Luminance(b, p, k.Aug, n, 1);
                    Assert.AreEqual(NpcOneGem(b, p, n, steps), saved, $"{k.Name} at {n}: the NPC's own charge");
                    Assert.AreEqual(Exact(b, pExact, n, steps), (decimal)saved, $"{k.Name} at {n}: no rounding anywhere");
                }
            }
        }

        [TestMethod]
        public void Many_Gems_Save_The_Sum_Of_The_Npcs_Charges()
        {
            foreach (var k in AugGems.Kinds)
            {
                var (b, p, _) = NpcNumbers[k.Name];
                var steps = NpcSteps[k.Name];
                foreach (var (from, count) in new (long From, long Count)[] { (0, 1), (0, 4000), (1240, 25), (2490, 20), (3740, 20), (3990, 20), (4000, 1000), (5240, 30), (6000, 1000) })
                {
                    long sum = 0;
                    for (var n = from; n < from + count; n++)
                        sum += NpcOneGem(b, p, n, steps);
                    Assert.AreEqual(sum, AugGems.Luminance(b, p, k.Aug, from, count), $"{k.Name} {from} + {count}");
                }
            }

            // worked out by hand (and in a separate exact-fraction check)
            var c = AugGems.Kinds[0];
            Assert.AreEqual(750_000L, AugGems.Luminance(750_000, 0.3, c.Aug, 0, 1), "Creature 0: the base");
            Assert.AreEqual(1_725_000L, AugGems.Luminance(750_000, 0.3, c.Aug, 1, 1), "750,000 + 1 x 975,000");
            Assert.AreEqual(51_375_000L, AugGems.Luminance(750_000, 0.3, c.Aug, 0, 10), "10 x 750,000 + 45 x 975,000");
            Assert.AreEqual(10_728_000_000L, AugGems.Luminance(750_000, 0.3, c.Aug, 2750, 1), "(750,000 + 2,750 x 975,000) x 4");
            Assert.AreEqual(152_106_300_000_000L, AugGems.Luminance(750_000, 0.3, c.Aug, 6000, 1000), "Creature 6,000 -> 7,000 (T16), x24");
            Assert.AreEqual(10_315_850_000L, AugGems.Luminance(1_000_000, 0.65, AugGems.Kinds[1].Aug, 1249, 2), "Item 1,249 (x1) + 1,250 (x4)");
            Assert.AreEqual(178_204_200_000_000L, AugGems.Luminance(1_000_000, 0.65, AugGems.Kinds[1].Aug, 4000, 1000), "Item 4,000 -> 5,000");
            Assert.AreEqual(205_335_585_000_000L, AugGems.Luminance(975_000, 0.95, AugGems.Kinds[2].Aug, 4000, 1000), "Life 4,000 -> 5,000");
            Assert.AreEqual(113_405_400_000_000L, AugGems.Luminance(750_000, 0.4, AugGems.Kinds[3].Aug, 4000, 1000), "War 4,000 -> 5,000");
            Assert.AreEqual(138_243_840_000_000L, AugGems.Luminance(800_000, 0.6, AugGems.Kinds[4].Aug, 4000, 1000), "Void 4,000 -> 5,000");
            Assert.AreEqual(0L, AugGems.Luminance(750_000, 0.3, c.Aug, 6000, 0), "no gems, nothing saved");
        }

        // ---- coins saved: the Ancient Statue's price of the 1x gems -------------------------------------------------------

        [TestMethod]
        public void Coins_Saved_Are_The_Statues_Price_Of_The_Same_1x_Gems()
        {
            // the statue: SellPrice 1.0, Enlightened Coins; a 1x gem's Value is its price (Vendor.SellCostFor)
            Assert.AreEqual(360L, AugGems.Coins(120, 1.0, 3, ItemType.Gem), "120 Creature gems x 3");
            Assert.AreEqual(18L, AugGems.Coins(1, null, 18, ItemType.Gem), "no SellPrice = the vendor's 1.0");
            Assert.AreEqual(12_000L, AugGems.Coins(1000, 1.0, 12, ItemType.Gem), "1,000 Life gems x 12");
            Assert.AreEqual(0L, AugGems.Coins(0, 1.0, 5, ItemType.Gem));
            foreach (var value in new[] { 1, 3, 5, 12, 18, 36, 50, 100 })
                foreach (var sell in new double?[] { null, 1.0, 1.1, 1.5, 2.0 })
                    Assert.AreEqual(7 * Vendor.SellCostFor(sell, value, ItemType.Gem), AugGems.Coins(7, sell, value, ItemType.Gem), $"value {value}, sell {sell}");

            Assert.AreEqual(360L, new AugGems.Price(750_000, 0.3, 1.0, 3, ItemType.Gem, 99).CoinsFor(120), "read from the weenies");
            Assert.AreEqual(35L, new AugGems.Price(750_000, 0.4, null, null, null, 5).CoinsFor(7), "the stand-in only without weenies");
        }

        // ---- the NPC's price row ------------------------------------------------------------------------------------------

        private static PropertiesEmoteAction Row(string message, int? amount, double? percent, EmoteType type = EmoteType.PromptAddAugment)
            => new PropertiesEmoteAction { Type = (uint)type, Delay = 0, Extent = 0, Message = message, TestString = "", Amount = amount, Percent = percent };

        private static PropertiesEmote Set(EmoteCategory category, params PropertiesEmoteAction[] rows)
            => new PropertiesEmote { Category = category, Probability = 1, Quest = "", PropertiesEmoteAction = rows.ToList() };

        [TestMethod]
        public void The_Price_Row_Is_The_One_The_Npc_Picks()
        {
            var gem = new Weenie
            {
                WeenieClassId = 300005,
                ClassName = "test-creature-gem",
                WeenieType = WeenieType.Gem,
                PropertiesEmote = new List<PropertiesEmote>
                {
                    Set(EmoteCategory.Use, Row("Creature", 500_000, 0.25)),                    // an old duplicate set
                    Set(EmoteCategory.Use, Row(" creature ", 750_000, 0.3)),                    // trimmed, any case
                    Set(EmoteCategory.Refuse, Row("Creature", 9_000_000, 9)),                  // not a Use set
                    Set(EmoteCategory.Use, Row("Item", 8_000_000, 8)),                         // another aug
                    Set(EmoteCategory.Use, Row("Creature", 7_000_000, 7, EmoteType.Act)),      // not the price emote
                },
            };
            var row = AugGems.PriceRow(gem, "Creature");
            Assert.AreEqual(750_000, row.Amount, "the highest Amount among the matching rows");
            Assert.AreEqual(0.3, row.Percent);

            gem.PropertiesEmote.Add(Set(EmoteCategory.Use, Row("Creature", 750_000, 0.35)));
            Assert.AreEqual(0.35, AugGems.PriceRow(gem, "Creature").Percent, "a tie on Amount: the higher Percent");

            Assert.IsNull(AugGems.PriceRow(gem, "Life"));
            Assert.IsNull(AugGems.PriceRow(null, "Creature"));
        }

        // ---- carried gems -------------------------------------------------------------------------------------------------

        [TestMethod]
        public void Carried_Gems_Reach_Lowest_End_First_Each_Up_To_Its_Own_End()
        {
            Assert.AreEqual(4499L, AugGems.Reach(4490, new[] { (4500L, 9L) }));
            Assert.AreEqual(4500L, AugGems.Reach(4490, new[] { (4500L, 10L) }), "490 + 10: the end");
            Assert.AreEqual(4500L, AugGems.Reach(4490, new[] { (4500L, 25L) }), "a pile never passes its own end");
            Assert.AreEqual(4505L, AugGems.Reach(4505, new (long, long)[0]), "no gems: the count");
            Assert.AreEqual(4990L, AugGems.Reach(4990, new[] { (4500L, 20L) }), "spent lower-tier gems add nothing");
            Assert.AreEqual(4999L, AugGems.Reach(4990, new[] { (4500L, 20L), (5000L, 9L) }));
            Assert.AreEqual(4950L, AugGems.Reach(4450, new[] { (5000L, 450L), (4500L, 100L) }), "order in = any; used lowest end first");
            Assert.AreEqual(5000L, AugGems.Reach(4000, new[] { (5000L, 300L), (4500L, 600L), (5000L, 400L) }), "4,500, then 5,000");
            Assert.AreEqual(4000L, AugGems.Reach(4000, new[] { (5000L, 0L) }), "an empty pile");
        }

        // ---- /usegems -------------------------------------------------------------------------------------------------------

        private const uint Me = 0x50000001, Them = 0x50000002;

        private static long[] Power(long creature = 6000, long item = 4000, long life = 4000, long war = 4000, long voidc = 4000, long melee = 4000, long missile = 4000, long summon = 4000)
            => new[] { creature, item, life, war, voidc, melee, missile, summon };

        [TestMethod]
        public void UseGems_Uses_Every_Gem_With_Room_And_Crumbles_What_Can_Never_Add()
        {
            var stacks = new List<AugGems.GemStack>
            {
                new(0, 1, 120, Me, 16, 7000),     // Creature: room for all
                new(3, 2, 1000, Me, 16, 5000),    // War: 4,000 -> 5,000 exactly
                new(3, 3, 5, Me, 16, 5000),       // War: no room left - crumbles
                new(1, 4, 800, Me, 16, 5000),     // Item: 4,900 + 800 > 5,000 -> 100 used, 700 crumble
                new(2, 5, 10, Them, 16, 5000),    // someone else's: crumbles
                new(4, 6, 50, 0, 0, 0),           // an old unstamped gem: left alone
            };
            var takes = AugGems.Decide(Me, Power(item: 4900), stacks);
            Assert.AreEqual(new AugGems.GemTake(120, 0, false), takes[0]);
            Assert.AreEqual(new AugGems.GemTake(1000, 0, false), takes[1]);
            Assert.AreEqual(new AugGems.GemTake(0, 5, false), takes[2]);
            Assert.AreEqual(new AugGems.GemTake(100, 700, false), takes[3]);
            Assert.AreEqual(new AugGems.GemTake(0, 10, true), takes[4]);
            Assert.AreEqual(new AugGems.GemTake(0, 0, false), takes[5]);
        }

        [TestMethod]
        public void UseGems_Uses_The_Lowest_End_First()
        {
            // T15 Creature gems end at 6,500, T16 ones at 7,000: from 6,450 the T15 stack goes first and only 50 of it fit
            var stacks = new List<AugGems.GemStack>
            {
                new(0, 10, 600, Me, 16, 7000),
                new(0, 11, 200, Me, 15, 6500),
            };
            var takes = AugGems.Decide(Me, Power(creature: 6450), stacks);
            Assert.AreEqual(new AugGems.GemTake(50, 150, false), takes[1], "T15: 50 to 6,500, the rest can never add");
            Assert.AreEqual(new AugGems.GemTake(500, 100, false), takes[0], "T16: 6,500 -> 7,000");

            // already past an end: that whole stack crumbles, the next one still works
            takes = AugGems.Decide(Me, Power(creature: 6600), stacks);
            Assert.AreEqual(new AugGems.GemTake(0, 200, false), takes[1]);
            Assert.AreEqual(new AugGems.GemTake(400, 200, false), takes[0]);
        }

        [TestMethod]
        public void UseGems_Keeps_Each_Aug_To_Its_Own_Count()
        {
            var stacks = new List<AugGems.GemStack>
            {
                new(3, 20, 10, Me, 16, 5000),
                new(4, 21, 10, Me, 16, 5000),
                new(5, 22, 10, Me, 16, 5000),
            };
            var takes = AugGems.Decide(Me, Power(war: 4995, voidc: 4000, melee: 5000), stacks);
            Assert.AreEqual(new AugGems.GemTake(5, 5, false), takes[0]);
            Assert.AreEqual(new AugGems.GemTake(10, 0, false), takes[1]);
            Assert.AreEqual(new AugGems.GemTake(0, 10, false), takes[2]);
            Assert.AreEqual(0, AugGems.Decide(Me, Power(), new List<AugGems.GemStack>()).Length);
        }

        // ---- stacks of 1,000 ----------------------------------------------------------------------------------------------

        [TestMethod]
        public void Gems_Only_Share_A_Stack_With_The_Same_Earner_And_Tier()
        {
            Assert.IsTrue(AugGems.StampsMatch((Me, 16), (Me, 16)));
            Assert.IsFalse(AugGems.StampsMatch((Me, 16), (Me, 15)), "another tier has another end");
            Assert.IsFalse(AugGems.StampsMatch((Me, 16), (Them, 16)), "another earner");
            Assert.IsFalse(AugGems.StampsMatch((Me, 16), null), "earned and retired never mix");
            Assert.IsTrue(AugGems.StampsMatch(null, null), "retired gems stack with each other");
        }

        [TestMethod]
        public void A_Drop_Is_Made_In_Stacks_Of_At_Most_1000()
        {
            CollectionAssert.AreEqual(new[] { 1000, 1000, 345 }, AugGems.StackSizes(2345, AugGems.MaxStack));
            CollectionAssert.AreEqual(new[] { 1000 }, AugGems.StackSizes(1000, 1000));
            CollectionAssert.AreEqual(new[] { 1 }, AugGems.StackSizes(1, 1000));
            CollectionAssert.AreEqual(new int[0], AugGems.StackSizes(0, 1000));
            CollectionAssert.AreEqual(new[] { 1, 1, 1 }, AugGems.StackSizes(3, 1), "a gem that does not stack: one at a time");
            Assert.AreEqual(1000, AugGems.MaxStack);
        }

        [TestMethod]
        public void A_Kills_Drop_Counts_Gems_Per_Aug()
        {
            var drop = new AugGems.Drop(16);
            Assert.IsFalse(drop.Any);
            drop.Add(0);
            drop.Add(3, 2);
            drop.Add(3);
            drop.Add(9);       // no such aug: ignored
            drop.Add(1, 0);    // nothing
            Assert.IsTrue(drop.Any);
            CollectionAssert.AreEqual(new long[] { 1, 0, 0, 3, 0, 0, 0, 0 }, drop.Gems);
            Assert.AreEqual(16, drop.Tier);
        }

        // ---- where a gem ends -------------------------------------------------------------------------------------------

        [TestMethod]
        public void A_Gem_Works_Up_To_The_End_Of_The_Tier_It_Dropped_At()
        {
            var cfg = TriuneEarning.Defaults();
            long End(int tier, int kind) => AugGems.Ceiling(cfg, tier, AugGems.Kinds[kind]);
            Assert.AreEqual(7000L, End(16, 0), "Creature at T16");
            Assert.AreEqual(5000L, End(16, 1), "Item at T16");
            Assert.AreEqual(5000L, End(16, 2), "Life at T16");
            Assert.AreEqual(5000L, End(16, 3), "War at T16");
            Assert.AreEqual(6500L, End(15, 0));
            Assert.AreEqual(4500L, End(15, 6), "Missile at T15");
            Assert.AreEqual(4500L, End(15, 7), "Summon at T15, as the other attack schools");
            Assert.AreEqual(3000L, End(12, 4), "Void at T12 (the Item / Life ladder)");
            Assert.AreEqual(3000L, End(12, 7), "Summon at T12 (the Item / Life ladder)");
            Assert.AreEqual(4500L, End(11, 0), "Creature at T11");
            // the T15+ attack-skill gains stop at GemCeiling, the kill roll at the tier's end: the same number by default
            for (var t = 15; t <= 25; t++)
                Assert.AreEqual(TriuneEarning.GemCeiling(cfg, t), End(t, 3), $"T{t}");
        }

        // ---- the words ----------------------------------------------------------------------------------------------------

        private static void AssertAscii(string s)
        {
            Assert.IsTrue(s.All(ch => ch < 128), s);
            Assert.IsFalse(s.Contains('\r'), "no carriage returns: the client draws them");
        }

        [TestMethod]
        public void The_Yes_No_Says_What_The_Gems_Save_And_Names_UseGems()
        {
            var one = AugGems.OneGemText(AugGems.Kinds[0], 152_106_300_000_000, 3);
            Assert.AreEqual("You are about to use 1 Gem of Creature Augmentation. This will save you 152,106,300,000,000 luminance and 3 Enlightened Coins."
                + "\n\nYou can use all of your augmentation gems at once with /usegems.", one);
            AssertAscii(one);

            var all = AugGems.AllGemsText(1234, 51_375_000, 3702, 5, 2);
            Assert.AreEqual("You are about to use 1,234 gems. This will save you 51,375,000 luminance and 3,702 Enlightened Coins."
                + "\n5 gems can add nothing more and will crumble.\n2 gems earned by someone else will crumble.", all);
            AssertAscii(all);

            Assert.AreEqual("You are about to use 1 gem. This will save you 750,000 luminance and 3 Enlightened Coins.", AugGems.AllGemsText(1, 750_000, 3, 0, 0));
            Assert.AreEqual("None of your gems can add anything more.\n1 gem can add nothing more and will crumble.", AugGems.AllGemsText(0, 0, 0, 1, 0));
            AssertAscii(AugGems.RetiredGemLine);
        }

        [TestMethod]
        public void A_Gem_Names_Its_Earner_In_Plain_Ascii()
        {
            // the appraisal panel shows "Earned by <name>." - a name the client cannot draw is made ASCII (CodeRabbit #662)
            Assert.AreEqual("Nerd Parade", AugGems.AsciiOnly("Nerd Parade"));
            Assert.AreEqual("Ren?e", AugGems.AsciiOnly("Ren\u00e9e"), "one character the client cannot draw: one '?'");
            Assert.AreEqual("x??", AugGems.AsciiOnly("x\U0001F600"), "an emoji is two UTF-16 units");
            Assert.AreEqual("a?b?c", AugGems.AsciiOnly("a\rb\nc"), "no control characters either");
            Assert.AreEqual(" ~", AugGems.AsciiOnly(" ~"), "the printable ends stay");
            Assert.IsNull(AugGems.AsciiOnly(null));
            AssertAscii(AugGems.AsciiOnly("Gr\u00fcn \u2014 \u00d7 \u2026"));
        }

        // ---- gems the server holds ------------------------------------------------------------------------------------------

        [TestMethod]
        public void Held_Gems_Read_And_Write_As_Gem_Tier_Count_Entries()
        {
            var owed = AugGems.ParseOwed("98760550:16:3;777700052:15:2", out var bad);
            Assert.AreEqual(0, bad);
            CollectionAssert.AreEqual(new[] { new AugGems.OwedGems(98760550, 16, 3), new AugGems.OwedGems(777700052, 15, 2) }, owed);
            Assert.AreEqual("98760550:16:3;777700052:15:2", AugGems.OwedText(owed), "written back the same");
            Assert.AreEqual(0, AugGems.ParseOwed(null, out bad).Count);
            Assert.AreEqual(0, AugGems.ParseOwed("  ", out bad).Count);
            Assert.AreEqual(0, bad);
        }

        [TestMethod]
        public void Held_Gems_Add_Up_Per_Gem_And_Tier_In_A_Fixed_Order()
        {
            var text = AugGems.OwedText(new[]
            {
                new AugGems.OwedGems(777700052, 16, 2),
                new AugGems.OwedGems(98760550, 16, 3),
                new AugGems.OwedGems(98760550, 15, 1),
                new AugGems.OwedGems(98760550, 16, 4),
                new AugGems.OwedGems(98760551, 16, 0),   // nothing: left out
            });
            Assert.AreEqual("98760550:15:1;98760550:16:7;777700052:16:2", text);
            Assert.IsNull(AugGems.OwedText(new AugGems.OwedGems[0]), "nothing held: no text, so the property is removed");
            Assert.IsNull(AugGems.OwedText(null));
            Assert.AreEqual(long.MaxValue, AugGems.SumCounts(new[] { new AugGems.OwedGems(1, 1, long.MaxValue), new AugGems.OwedGems(1, 1, 5) }), "never overflows");
            Assert.AreEqual(5L, AugGems.SumCounts(new[] { new AugGems.OwedGems(1, 1, 5), new AugGems.OwedGems(1, 1, -3) }), "a pile below 1 adds nothing");
            Assert.AreEqual(100_000L, AugGems.MaxOwedPile);
        }

        [TestMethod]
        public void Unreadable_Held_Entries_Are_Counted_Not_Guessed()
        {
            // empty entries are skipped; a word, two parts, a sign, a 0 count and spaces inside a number are not read
            var owed = AugGems.ParseOwed("98760550:16:3; ;x:16:1;98760551:16;98760552:16:-2;98760552:16:0;777700057:-1:4;98760552: 17 :2;98760551:16:2", out var bad);
            CollectionAssert.AreEqual(new[] { new AugGems.OwedGems(98760550, 16, 3), new AugGems.OwedGems(98760551, 16, 2) }, owed);
            Assert.AreEqual(6, bad);
        }

        [TestMethod]
        public void A_Login_Pays_Each_Pile_Up_To_The_Cap_And_Keeps_The_Rest()
        {
            var (pay, keep) = AugGems.SplitPayout(new[]
            {
                new AugGems.OwedGems(98760550, 16, 3),                            // paid whole
                new AugGems.OwedGems(777700052, 15, AugGems.MaxOwedPile + 250),   // paid to the cap, 250 kept for the next login
                new AugGems.OwedGems(12345, 16, 4),                               // not an augmentation gem: kept whole
                new AugGems.OwedGems(98760551, 16, 0),                            // nothing
            });
            CollectionAssert.AreEqual(new[] { new AugGems.OwedGems(98760550, 16, 3), new AugGems.OwedGems(777700052, 15, AugGems.MaxOwedPile) }, pay);
            CollectionAssert.AreEqual(new[] { new AugGems.OwedGems(777700052, 15, 250), new AugGems.OwedGems(12345, 16, 4) }, keep);
            Assert.AreEqual(0, AugGems.SplitPayout(null).Pay.Count);
        }

        [TestMethod]
        public void Held_Gems_Live_On_A_Server_Only_Property_Free_In_Every_Enum()
        {
            Assert.AreEqual(59500, (int)PropertyString.AugGemsOwed);
            Assert.IsFalse(SendOnLoginProperties.PropertiesString.Contains(PropertyString.AugGemsOwed), "never sent to the client");
            // every Property enum is a ushort: IsDefined needs the value as one
            const ushort id = 59500;
            Assert.IsFalse(System.Enum.IsDefined(typeof(PropertyInt), id));
            Assert.IsFalse(System.Enum.IsDefined(typeof(PropertyInt64), id));
            Assert.IsFalse(System.Enum.IsDefined(typeof(PropertyBool), id));
            Assert.IsFalse(System.Enum.IsDefined(typeof(PropertyFloat), id));
            Assert.IsFalse(System.Enum.IsDefined(typeof(PropertyDataId), id));
            Assert.IsFalse(System.Enum.IsDefined(typeof(PropertyInstanceId), id));
        }

        [TestMethod]
        public void Held_Gem_Lines_Say_What_Happened()
        {
            Assert.AreEqual("3 augmentation gems could not reach you (your pack had no room for them). The server is holding them for you; held gems are given a few seconds after you log in.",
                AugGems.OwedHeldLine(3, "your pack had no room for them"));
            Assert.AreEqual("1 augmentation gem could not reach you (the gem could not be made). The server is holding it for you; held gems are given a few seconds after you log in.",
                AugGems.OwedHeldLine(1, "the gem could not be made"));
            Assert.AreEqual("The server gave you the 1,250 augmentation gems it held for you.", AugGems.OwedPaidLine(1250));
            Assert.AreEqual("The server gave you the 1 augmentation gem it held for you.", AugGems.OwedPaidLine(1));
            // /aug: no promise of a later login - a payout may still be on its way for this one
            Assert.AreEqual("The server is holding 2 augmentation gems for you. Held gems are given a few seconds after you log in.", AugGems.OwedTotalLine(2));
            Assert.AreEqual("The server is holding 1 augmentation gem for you. Held gems are given a few seconds after you log in.", AugGems.OwedTotalLine(1));
            AssertAscii(AugGems.OwedHeldLine(2, "x"));
            AssertAscii(AugGems.OwedPaidLine(2));
            AssertAscii(AugGems.OwedTotalLine(1_000));
            AssertAscii(AugGems.KillGemsLine);
        }

        [TestMethod]
        public void Aug_Shows_Applied_Counts_And_Carried_Gems_Apart()
        {
            ItemBountiesTests.InCulture("en-US", () =>
            {
                // CodeRabbit #662's case: Creature at 6,499 of T15's 6,500 with one usable gem carried - full, but not applied yet
                Assert.AreEqual("Creature 6,499 of 6,500 (+1 in your gems: full)", TriuneEarning.SoFarWithGems("Creature", 6_499, 6_500, 6_500));
                Assert.AreEqual("Item 4,000 of 4,500 (+12 in your gems)", TriuneEarning.SoFarWithGems("Item", 4_000, 4_012, 4_500));
                Assert.AreEqual("Life 4,000 of 4,500", TriuneEarning.SoFarWithGems("Life", 4_000, 4_000, 4_500), "no gems: as before");
                Assert.AreEqual("War 5,000 (full)", TriuneEarning.SoFarWithGems("War", 5_000, 5_003, 5_000), "full by applied count: as before");
                Assert.AreEqual(TriuneEarning.SoFar("Void", 3_100, 4_500), TriuneEarning.SoFarWithGems("Void", 3_100, 3_100, 4_500));
                AssertAscii(TriuneEarning.SoFarWithGems("Creature", 6_499, 6_500, 6_500));
            });
            // the numbers never take the server's culture: a German server still sends "6,499" (the client draws only ASCII)
            ItemBountiesTests.InCulture("de-DE", () =>
            {
                Assert.AreEqual("Creature 6,499 of 6,500 (+1 in your gems: full)", TriuneEarning.SoFarWithGems("Creature", 6_499, 6_500, 6_500));
                Assert.AreEqual("Item 4,500 (full)", TriuneEarning.SoFar("Item", 4_500, 4_500));
            });
        }

        // ---- held gems count as used: pay and luminance buys (owner 2026-12-05) ------------------------------------------------

        [TestMethod]
        public void Held_Gems_Read_Off_The_Players_Thread_Never_Claim_More_Than_They_Can_Give()
        {
            var piles = new[] { (5000L, 250L) };   // 250 T12 Creature gems: they end at 5,000

            // read just now on the player's thread: from the count now
            Assert.AreEqual(4750L, AugGems.HeldReach(4500, 4500, piles, exact: true));
            Assert.AreEqual(4850L, AugGems.HeldReach(4600, 4500, piles, exact: true));

            // as last read (4,500 then): never above what the gems can really reach now
            Assert.AreEqual(4750L, AugGems.HeldReach(4500, 4500, piles, exact: false), "nothing changed since");
            Assert.AreEqual(4750L, AugGems.HeldReach(4600, 4500, piles, exact: false), "100 bought since: the gems now reach 4,850 - 4,750 is never more");
            Assert.AreEqual(4750L, AugGems.HeldReach(4750, 4500, piles, exact: false), "all 250 used since: they are in the count, not counted twice");
            Assert.AreEqual(4900L, AugGems.HeldReach(4900, 4500, piles, exact: false), "the count alone is higher");
            Assert.AreEqual(5000L, AugGems.HeldReach(4995, 4990, new[] { (5000L, 20L) }, exact: false), "never past the gems' own end");
            Assert.AreEqual(4600L, AugGems.HeldReach(4600, 4600, new (long, long)[0], exact: false), "no gems: the count");
        }

        [TestMethod]
        public void Gems_The_Server_Holds_Reach_From_The_Count_Now_Off_The_Players_Thread()
        {
            // CodeRabbit #665: the packs were last read at Creature 6,300, a luminance buy took it to 6,499 since, and the server
            // holds 50 T15 Creature gems (they end at 6,500). Read off the player's thread, the held gems still reach 6,500 - T16
            var none = new (long, long)[0];
            var held = new[] { (6500L, 50L) };
            Assert.AreEqual(6500L, AugGems.HeldReach(6499, 6300, none, held, exact: false));
            Assert.AreEqual(6350L, AugGems.HeldReach(6300, 6300, none, held, exact: false), "nothing bought since: as before");

            // never more than they give: carried gems only add to the held ones
            Assert.AreEqual(6500L, AugGems.HeldReach(6499, 6300, new[] { (6500L, 10L) }, held, exact: false));
            Assert.AreEqual(6500L, AugGems.HeldReach(6499, 6499, new[] { (6500L, 10L) }, held, exact: true));

            // the four-argument form is the one with nothing held
            var carried = new[] { (5000L, 250L) };
            Assert.AreEqual(AugGems.HeldReach(4600, 4500, carried, exact: false), AugGems.HeldReach(4600, 4500, carried, none, exact: false));
            Assert.AreEqual(4750L, AugGems.HeldReach(4600, 4500, carried, none, exact: false));
        }

        [TestMethod]
        public void A_Luminance_Buy_Under_Carried_Gems_Says_Use_Them_First()
        {
            ItemBountiesTests.InCulture("de-DE", () =>
            {
                Assert.AreEqual("You carry 1,250 Gems of Creature Augmentation that can still raise your Creature augmentations. Use them first (/usegems), then buy more with luminance.",
                    AugGems.GemsFirstLine(AugGems.Kinds[0], 1250));
                Assert.AreEqual("You carry 1 Gem of War Augmentation that can still raise your War augmentations. Use it first (/usegems), then buy more with luminance.",
                    AugGems.GemsFirstLine(AugGems.Kinds[3], 1));
            });
            foreach (var k in AugGems.Kinds)
            {
                AssertAscii(AugGems.GemsFirstLine(k, 1));
                AssertAscii(AugGems.GemsFirstLine(k, 250));
            }
        }

        [TestMethod]
        public void The_Pay_Tier_Line_Shows_Only_When_Held_Gems_Lift_The_Tier()
        {
            Assert.AreEqual("Your augmentation gems make you T16 for coins, kill tasks, bounties and rare odds. Use them (/usegems) to fight T16 monsters.",
                AugGems.PayTierLine(15, 16));
            Assert.IsNull(AugGems.PayTierLine(15, 15), "no lift: nothing to say");
            Assert.IsNull(AugGems.PayTierLine(0, 0));
            AssertAscii(AugGems.PayTierLine(11, 12));
        }

        // ---- bound to the earner (owner 2026-12-05: sticky attuned, bonded, never sold, trashed, given or destroyed) -----------

        private static uint nextGuid = 0xF0006600;

        private const uint Earner = 0x50000001;

        /// <summary>A gem as the factory makes it from its weenie (no DB): attuned and bonded as the gem SQL authors them unless
        /// told otherwise, and stamped as MakeGems stamps it when <paramref name="earner"/> is given.</summary>
        private static WorldObject MakeGem(uint wcid, uint earner = 0, int tier = 15, int? attuned = 1, int? bonded = 1)
        {
            var w = new Weenie
            {
                WeenieClassId = wcid, ClassName = "testgem" + wcid, WeenieType = WeenieType.Gem,
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesString = new Dictionary<PropertyString, string> { [PropertyString.Name] = "Test Gem" },
            };
            if (attuned.HasValue)
                w.PropertiesInt[PropertyInt.Attuned] = attuned.Value;
            if (bonded.HasValue)
                w.PropertiesInt[PropertyInt.Bonded] = bonded.Value;
            var gem = ACE.Server.Factories.WorldObjectFactory.CreateWorldObject(w, new ACE.Entity.ObjectGuid(nextGuid++));
            if (earner != 0)
            {
                gem.AllowedActivator = earner;
                gem.SetProperty(PropertyInt.EarnedGemTier, tier);
                gem.SetProperty(PropertyString.LongDesc, "Earned by Aerin Vale.");
            }
            return gem;
        }

        private static Container MakePack()
        {
            var w = new Weenie
            {
                WeenieClassId = 136, ClassName = "testpack", WeenieType = WeenieType.Container,
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesString = new Dictionary<PropertyString, string> { [PropertyString.Name] = "Pack" },
            };
            return new Container(w, new ACE.Entity.ObjectGuid(nextGuid++));
        }

        [TestMethod]
        public void An_Earned_Gem_Is_Bound_To_Its_Earner_And_A_Retired_One_Is_Not()
        {
            var gem = MakeGem(AugGems.CreatureGemWcid, Earner);
            Assert.IsInstanceOfType<Gem>(gem);
            Assert.IsTrue(AugGems.IsEarnedGem(gem));
            Assert.IsTrue(AugGems.Protect(gem));
            Assert.AreEqual(AttunedStatus.Sticky, gem.Attuned);
            Assert.AreEqual(BondedStatus.Bonded, gem.Bonded);
            Assert.IsFalse(gem.IsSellable);
            Assert.IsTrue(gem.IsAttunedOrContainsAttuned, "no drop, ground split, give, trade, chest or house storage");
            Assert.IsTrue(gem.IsStickyAttunedOrContainsStickyAttuned, "no Town Crier or other accept-everything NPC");
            Assert.IsFalse(AugGems.Protect(gem), "a second pass changes nothing");

            // every bond that could lose it on death is raised; a Sticky bond is kept
            var slippery = MakeGem(777700052, Earner, 16, attuned: null, bonded: -1);
            Assert.IsTrue(AugGems.Protect(slippery));
            Assert.AreEqual(AttunedStatus.Sticky, slippery.Attuned);
            Assert.AreEqual(BondedStatus.Bonded, slippery.Bonded);
            var stickyBond = MakeGem(777700057, Earner, 16, attuned: 2, bonded: 2);
            Assert.IsTrue(AugGems.Protect(stickyBond), "only not-sellable was missing");
            Assert.AreEqual(BondedStatus.Sticky, stickyBond.Bonded);
            Assert.IsFalse(stickyBond.IsSellable);

            // a retired (unstamped) gem keeps its weenie's rules, so it can still be cleared out
            var retired = MakeGem(AugGems.CreatureGemWcid);
            Assert.IsFalse(AugGems.IsEarnedGem(retired));
            Assert.IsFalse(AugGems.Protect(retired));
            Assert.AreEqual(AttunedStatus.Attuned, retired.Attuned);
            Assert.IsTrue(retired.IsSellable);

            // the luminance NPC's 1x gem is not an earned gem, whatever it carries
            var npcGem = MakeGem(300005, Earner);
            Assert.IsFalse(AugGems.IsEarnedGem(npcGem));
            Assert.IsFalse(AugGems.Protect(npcGem));
            Assert.IsTrue(npcGem.IsSellable);
        }

        [TestMethod]
        public void Every_Gem_The_Server_Makes_Or_Meets_Is_Bound()
        {
            // met: the login pass, a merge, a stack found for a pickup (MakeStackable)
            var met = MakeGem(AugGems.LifeGemWcid, Earner, attuned: 0, bonded: 0);
            AugGems.MakeStackable(met);
            Assert.AreEqual((ushort)AugGems.MaxStack, met.MaxStackSize);
            Assert.AreEqual(AttunedStatus.Sticky, met.Attuned);
            Assert.AreEqual(BondedStatus.Bonded, met.Bonded);
            Assert.IsFalse(met.IsSellable);

            // a split: the new stack comes from the weenie and is stamped only after MakeStackable ran - bound all the same
            var split = MakeGem(AugGems.LifeGemWcid, attuned: 0, bonded: 0);
            AugGems.CopyStamp(met, split);
            Assert.AreEqual(AugGems.Stamp(met), AugGems.Stamp(split));
            Assert.AreEqual("Earned by Aerin Vale.", split.GetProperty(PropertyString.LongDesc));
            Assert.AreEqual(AttunedStatus.Sticky, split.Attuned);
            Assert.AreEqual(BondedStatus.Bonded, split.Bonded);
            Assert.IsFalse(split.IsSellable);

            // a retired gem splits into one just like it: not bound
            var retired = MakeGem(AugGems.LifeGemWcid, attuned: 0, bonded: 0);
            var retiredSplit = MakeGem(AugGems.LifeGemWcid, attuned: 0, bonded: 0);
            AugGems.CopyStamp(retired, retiredSplit);
            Assert.IsNull(AugGems.Stamp(retiredSplit));
            Assert.AreEqual(AttunedStatus.Normal, retiredSplit.Attuned);
            Assert.IsTrue(retiredSplit.IsSellable);
        }

        [TestMethod]
        public void No_Npc_Or_Vendor_Takes_An_Earned_Gem_Or_A_Pack_Holding_One()
        {
            var gem = MakeGem(AugGems.ItemGemWcid, Earner);
            Assert.IsTrue(AugGems.HoldsEarnedGem(gem));
            Assert.IsFalse(AugGems.HoldsEarnedGem(MakeGem(AugGems.ItemGemWcid)), "a retired gem");
            Assert.IsFalse(AugGems.HoldsEarnedGem(null));

            var pack = MakePack();
            Assert.IsFalse(AugGems.HoldsEarnedGem(pack), "an empty pack");
            var retired = MakeGem(AugGems.ItemGemWcid);
            pack.Inventory.Add(retired.Guid, retired);
            Assert.IsFalse(AugGems.HoldsEarnedGem(pack), "only a retired gem inside");
            pack.Inventory.Add(gem.Guid, gem);
            Assert.IsTrue(AugGems.HoldsEarnedGem(pack), "the pack's contents would go with it");

            Assert.AreEqual("Augmentation gems are bound to the one who earned them. Use them with /usegems.", AugGems.NoGiveLine(null));
            Assert.AreEqual("Take the augmentation gems out of the Pack first - they are bound to you.", AugGems.NoGiveLine("Pack"));
            AssertAscii(AugGems.NoGiveLine(null));
            AssertAscii(AugGems.NoGiveLine("Pack\u2014of\u00e9"));
        }

        [TestMethod]
        public void Someone_Elses_Gem_Taken_Off_A_Corpse_Goes_To_Its_Earner_And_Says_So()
        {
            Assert.AreEqual("Aerin Vale", AugGems.EarnerNameFrom("Earned by Aerin Vale."));
            Assert.AreEqual("Brannoc", AugGems.EarnerNameFrom("Earned by Brannoc"));
            Assert.IsNull(AugGems.EarnerNameFrom(null));
            Assert.IsNull(AugGems.EarnerNameFrom("Killed by a drudge."));
            Assert.IsNull(AugGems.EarnerNameFrom("Earned by ."));

            ItemBountiesTests.InCulture("de-DE", () =>
            {
                Assert.AreEqual("That augmentation gem was earned by Brannoc, so it went to them.", AugGems.SentHomeLine(1, "Brannoc"));
                Assert.AreEqual("Those 1,250 augmentation gems were earned by Brannoc, so they went to them.", AugGems.SentHomeLine(1250, "Brannoc"));
                Assert.AreEqual("Those 2 augmentation gems were earned by someone else, so they went to them.", AugGems.SentHomeLine(2, null));
            });
            AssertAscii(AugGems.SentHomeLine(1, "Br\u00e4nnoc\r"));

            // what the earner is told when such gems, or gems nobody looted before the corpse went, reach them
            AssertAscii(AugGems.TakenForYouLine);
            AssertAscii(AugGems.LeftInCorpseLine);
            Assert.AreNotEqual(AugGems.KillGemsLine, AugGems.LeftInCorpseLine);
        }
    }
}
