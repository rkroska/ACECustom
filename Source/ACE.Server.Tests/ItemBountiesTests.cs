using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Managers;
using ACE.Server.Managers.ZoneControl;
using ACE.Server.WorldObjects;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using BiotaConverter = ACE.Database.Adapter.BiotaConverter;
using BiotaRows = ACE.Database.Models.Shard.BiotaExtensions;
using DbBiota = ACE.Database.Models.Shard.Biota;
using PossessedBiotas = ACE.Database.Entity.PossessedBiotas;
using StackFold = ACE.Database.Entity.StackFold;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Item bounties (owner 2026-11-10; Bounty Ledger rework 2026-11-12): the pure rules in ItemBounties - slot names (and the
    /// R1 / R2 / B1 / B2 names from before the rework), which slot a new bounty takes under the cap, the slot string on the
    /// character, which kills count, the tracker's wire format - the terms read off a bounty ITEM (a DB-free GenericObject),
    /// and the shipped defaults of its settings. No DB, no world.
    /// </summary>
    [TestClass]
    public class ItemBountiesTests
    {
        private static uint nextGuid = 0xF0005700;

        /// <summary>A Sweep (any kill) slot: 1,000 kills in T15 for a Bag of Rebirth.</summary>
        private static ItemBounties.Slot Sweep(string key, int tier = 15, int kills = 1000, double progress = 0)
            => new() { Key = key, Tier = tier, Kind = ItemBounties.KindSweep, Kills = kills, Progress = progress, RewardWcid = 78780315, RewardAmount = 1, AppliedUnix = 1794340000, Name = "Tier 15 Bounty: 1,000 Kills" };

        /// <summary>A Species slot: 300 kills of one creature type in T15.</summary>
        private static ItemBounties.Slot Species(string key, uint creatureType, int tier = 15, int kills = 300)
            => new() { Key = key, Tier = tier, Kind = ItemBounties.KindSpecies, Target = creatureType, Kills = kills, RewardWcid = 78780312, RewardAmount = 2, AppliedUnix = 1794340100, Name = "Tier 15 Bounty: 300 Banderlings", TargetName = "Banderlings" };

        /// <summary>A Valley of Death slot whose reward is a mystery (rolled from the table "secret_box" when done).</summary>
        private static ItemBounties.Slot VodMystery(string key, int kills = 1500, double progress = 12.5)
        {
            var s = Sweep(key, tier: 0, kills: kills, progress: progress);
            s.Region = "vod";
            s.RewardWcid = 0;
            s.RewardTableName = "secret_box";
            s.Mystery = ItemBounties.MysteryReward;
            return s;
        }

        /// <summary>A bounty weenie with the given int properties, the name "Test Bounty" and nothing else.</summary>
        private static Weenie BountyWeenie(uint wcid, params (PropertyInt Prop, int Value)[] ints)
        {
            var w = new Weenie
            {
                WeenieClassId = wcid, ClassName = "testbounty" + wcid, WeenieType = WeenieType.Generic,
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesString = new Dictionary<PropertyString, string> { [PropertyString.Name] = "Test Bounty" },
            };
            foreach (var (p, v) in ints) w.PropertiesInt[p] = v;
            return w;
        }

        /// <summary>The weenie made into an item the way EndgameVariationTests does it: a GenericObject, no DB.</summary>
        private static GenericObject MakeItem(Weenie w) => new(w, new ObjectGuid(nextGuid++));

        /// <summary>
        /// Runs <paramref name="body"/> in the culture <paramref name="name"/>: {:N0} groups digits by the current culture, so
        /// a test of a visible count pins it (as CharmCoinLedgerTests does) and passes on any machine. Shared with
        /// ItemBountyPlacesTests.
        /// </summary>
        internal static void InCulture(string name, Action body)
        {
            var culture = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);
            try
            {
                body();
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
            }
        }

        /// <summary>Runs <paramref name="body"/> in en-US, so "1,000" matches whatever the machine's culture is.</summary>
        private static void InEnUs(Action body) => InCulture("en-US", body);

        // -- defaults --

        /// <summary>The settings ship on, with four bounties at once, a one-minute confirmation, the Bounty Ledger 98760483, the
        /// ledger growing at the owner's steps (2026-12-04), and the bounties a player carries folded into stacks at login.</summary>
        [TestMethod]
        public void Defaults()
        {
            Assert.IsTrue(ServerConfig.item_bounty_enabled.Default);
            Assert.AreEqual(4L, ServerConfig.item_bounty_max_active.Default);
            Assert.AreEqual(60L, ServerConfig.item_bounty_confirm_seconds.Default);
            Assert.AreEqual(98760483L, ServerConfig.item_bounty_ledger_wcid.Default);
            Assert.AreEqual("100,500,1500,4000,10000,25000", ServerConfig.item_bounty_ledger_growth.Default);
            Assert.AreEqual(98760485L, ServerConfig.item_bounty_silas_wcid.Default, "the Projection of Silas, 2026-12-04-00-Projection-Of-Silas.sql");
            Assert.IsTrue(ServerConfig.item_bounty_restack_at_login.Default, "the bounties carried from before they stacked fold at the first login");
        }

        // -- slot names --

        /// <summary>Every way a player may type a slot reaches the same key - the number, #n, "slot n" - and anything else is refused.</summary>
        [TestMethod]
        public void ParseSlotKey_AcceptsNumbersAndWords()
        {
            Assert.AreEqual("1", ItemBounties.ParseSlotKey("1"));
            Assert.AreEqual("2", ItemBounties.ParseSlotKey("#2"));
            Assert.AreEqual("3", ItemBounties.ParseSlotKey("slot 3"));
            Assert.AreEqual("3", ItemBounties.ParseSlotKey("Slot #3"));
            Assert.AreEqual("4", ItemBounties.ParseSlotKey("bounty4"));
            Assert.AreEqual("8", ItemBounties.ParseSlotKey(" 8 "));
            Assert.AreEqual("9", ItemBounties.ParseSlotKey("9"), "the ledger grows to 10 slots (2026-12-04)");
            Assert.AreEqual("10", ItemBounties.ParseSlotKey("#10"));
            Assert.AreEqual("10", ItemBounties.ParseSlotKey("slot 10"));

            Assert.IsNull(ItemBounties.ParseSlotKey("0"));
            Assert.IsNull(ItemBounties.ParseSlotKey("11"), "above MaxSlots");
            Assert.IsNull(ItemBounties.ParseSlotKey("12"));
            Assert.IsNull(ItemBounties.ParseSlotKey("#"));
            Assert.IsNull(ItemBounties.ParseSlotKey("r3"));
            Assert.IsNull(ItemBounties.ParseSlotKey("left ring"));
            Assert.IsNull(ItemBounties.ParseSlotKey("necklace"));
            Assert.IsNull(ItemBounties.ParseSlotKey(""));
            Assert.IsNull(ItemBounties.ParseSlotKey(null));
        }

        /// <summary>
        /// The slot names from before the Bounty Ledger rework still work - typed or stored - as #1-#4: R1, R2 (the rings),
        /// then B1, B2 (the bracelets).
        /// </summary>
        [TestMethod]
        public void ParseSlotKey_LegacyNamesReadAsNumbers()
        {
            Assert.AreEqual("1", ItemBounties.ParseSlotKey("r1"));
            Assert.AreEqual("1", ItemBounties.ParseSlotKey("R1"));
            Assert.AreEqual("1", ItemBounties.ParseSlotKey("ring 1"));
            Assert.AreEqual("2", ItemBounties.ParseSlotKey("ring2"));
            Assert.AreEqual("2", ItemBounties.ParseSlotKey("Ring 2"));
            Assert.AreEqual("3", ItemBounties.ParseSlotKey("b1"));
            Assert.AreEqual("3", ItemBounties.ParseSlotKey("bracelet 1"));
            Assert.AreEqual("4", ItemBounties.ParseSlotKey("B2"));
            Assert.AreEqual("4", ItemBounties.ParseSlotKey("bracelet2"));
        }

        // -- which slot a bounty takes --

        /// <summary>The lowest free slot under the cap; #1 again once #1 is free, while #2 keeps its number through a save.</summary>
        [TestMethod]
        public void LowestFree_FillsLowestAndNeverShifts()
        {
            var slots = new Dictionary<string, ItemBounties.Slot>();
            Assert.AreEqual("1", ItemBounties.LowestFree(slots, 4));

            slots["1"] = Sweep("1");
            Assert.AreEqual("2", ItemBounties.LowestFree(slots, 4));

            slots["2"] = Sweep("2", kills: 2000);
            slots["3"] = Sweep("3");
            slots["4"] = Sweep("4");
            Assert.IsNull(ItemBounties.LowestFree(slots, 4), "all four going: refused, never overwritten");

            slots.Remove("1");   // #1 completed; #2 stays #2
            Assert.AreEqual("1", ItemBounties.LowestFree(slots, 4));

            var saved = ItemBounties.ParseSlots(ItemBounties.FormatSlots(slots));
            Assert.AreEqual(3, saved.Count);
            Assert.IsFalse(saved.ContainsKey("1"), "#2 does not move up into the free #1 when saved");
            Assert.AreEqual("2", saved["2"].Key);
            Assert.AreEqual(2000, saved["2"].Kills);
        }

        /// <summary>
        /// The cap counts every bounty going, even one in a slot above it (the cap was lowered after it started): a new one
        /// starts only while under the cap, and always in a slot within it.
        /// </summary>
        [TestMethod]
        public void LowestFree_RespectsTheCap()
        {
            var slots = new Dictionary<string, ItemBounties.Slot> { ["4"] = Sweep("4") };
            Assert.AreEqual("1", ItemBounties.LowestFree(slots, 2), "one going (above a cap of 2): #1 is free");

            slots["1"] = Sweep("1");
            Assert.IsNull(ItemBounties.LowestFree(slots, 2), "two going: at the cap of 2, though #2 is empty");
            Assert.AreEqual("2", ItemBounties.LowestFree(slots, 4));

            Assert.AreEqual("1", ItemBounties.LowestFree(new Dictionary<string, ItemBounties.Slot>(), 0), "a cap below 1 is held to 1");
            Assert.IsNull(ItemBounties.LowestFree(new Dictionary<string, ItemBounties.Slot> { ["1"] = Sweep("1") }, -5));

            var full = ItemBounties.SlotKeys.ToDictionary(k => k, k => Sweep(k));
            Assert.IsNull(ItemBounties.LowestFree(full, 99), "a cap above MaxSlots is held to it");
        }

        /// <summary>item_bounty_max_active is held to 1..MaxSlots, and ships at 4.</summary>
        [TestMethod]
        public void MaxActive_HeldToRange()
        {
            Assert.AreEqual(4, ItemBounties.MaxActive(4));
            Assert.AreEqual(1, ItemBounties.MaxActive(0));
            Assert.AreEqual(1, ItemBounties.MaxActive(-3));
            Assert.AreEqual(ItemBounties.MaxSlots, ItemBounties.MaxActive(100));
            Assert.AreEqual(4, ItemBounties.MaxActiveNow, "the shipped cap");
            Assert.AreEqual(ItemBounties.MaxSlots, ItemBounties.SlotKeys.Count);
        }

        // -- the ledger grows (owner 2026-12-04) --

        /// <summary>
        /// The owner's steps (2026-12-04): 100 completed bounties, then 500 more, then three in between weighted for the slots a
        /// player holds while earning each (every kill counts in each bounty going) and rounded up, then 25,000 more for the
        /// 10th slot.
        /// </summary>
        private static readonly int[] OwnerSteps = { 100, 500, 1500, 4000, 10000, 25000 };

        /// <summary>item_bounty_ledger_growth ships as the owner's steps and reads as them, live too.</summary>
        [TestMethod]
        public void Growth_ShippedSteps()
        {
            CollectionAssert.AreEqual(OwnerSteps, ItemBounties.ParseGrowth(ServerConfig.item_bounty_ledger_growth.Default, out var valid).ToArray());
            Assert.IsTrue(valid);
            CollectionAssert.AreEqual(OwnerSteps, ItemBounties.GrowthSteps.ToArray(), "the live steps, the setting at its default");
            Assert.AreEqual(10, ItemBounties.MaxSlots);
            Assert.AreEqual(ItemBounties.MaxSlots, ItemBounties.MaxActive(4, OwnerSteps.Length), "4 slots plus a slot per step: 10");
        }

        /// <summary>
        /// Spaces are fine and empty is no steps; anything else that isn't a whole number above 0 makes the whole setting
        /// unreadable (no steps, never a guessed one). Past MaxGrowthSteps, read but not used.
        /// </summary>
        [TestMethod]
        public void Growth_ParseIsStrict()
        {
            int[] Read(string text, bool expectValid)
            {
                var steps = ItemBounties.ParseGrowth(text, out var valid);
                Assert.AreEqual(expectValid, valid, $"\"{text}\"");
                return steps.ToArray();
            }

            CollectionAssert.AreEqual(new[] { 750, 3500 }, Read(" 750 , 3500 ", true));
            CollectionAssert.AreEqual(Array.Empty<int>(), Read("", true), "empty: the ledger doesn't grow");
            CollectionAssert.AreEqual(Array.Empty<int>(), Read("   ", true));
            CollectionAssert.AreEqual(Array.Empty<int>(), Read(null, true));
            foreach (var bad in new[] { "750,0", "750,-5", "750,abc", "750,,3500", "750,", "750.5", "+750", "750,3500x", "99999999999", "1,2,3,4,5,6,7,8,9,x" })
                CollectionAssert.AreEqual(Array.Empty<int>(), Read(bad, false), bad);
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }, Read("1,2,3,4,5,6,7,8,9,10,11", true), "past MaxGrowthSteps (9), ignored");
            Assert.AreEqual(ItemBounties.MaxSlots - 1, ItemBounties.MaxGrowthSteps);
        }

        /// <summary>
        /// The owner's rule (2026-12-04), each step a quest from the Projection of Silas: the first completed bounty brings him
        /// with the quest; using him starts it at 0; 100 completed bounties bring him back with slot #5, and using him grows it
        /// and starts the next quest at 0 - 500 MORE for #6, then 1,500, 4,000, 10,000 and 25,000 more for #7 to #10 (41,100
        /// in all) - and then he never comes again.
        /// </summary>
        [TestMethod]
        public void LedgerQuest_EachStepIsAQuestFromSilas()
        {
            const ItemBounties.LedgerQuest None = ItemBounties.LedgerQuest.None, Offer = ItemBounties.LedgerQuest.Offer,
                Hunting = ItemBounties.LedgerQuest.Hunting, Reward = ItemBounties.LedgerQuest.Reward, Done = ItemBounties.LedgerQuest.Done;

            Assert.AreEqual((Offer, 0, true), ItemBounties.QuestCompleted(None, 0, 0, 1, OwnerSteps, 4), "the next completed bounty brings him");
            Assert.AreEqual((Offer, 0, true), ItemBounties.QuestCompleted(None, 0, 0, 3, OwnerSteps, 4), "three at once: still only he comes");
            Assert.AreEqual((Hunting, 0, 0, ItemBounties.SilasNews.FirstQuest), ItemBounties.QuestUsed(Offer, 0, 0, OwnerSteps, 4), "used: the quest starts at 0");

            // every step: count to it, he comes, used: the slot, the next quest at 0
            int extra = 0, completedInAll = 0;
            foreach (var step in OwnerSteps)
            {
                Assert.AreEqual((Hunting, step - 1, false), ItemBounties.QuestCompleted(Hunting, extra, 0, step - 1, OwnerSteps, 4), $"one short of {step}");
                Assert.AreEqual((Reward, step, true), ItemBounties.QuestCompleted(Hunting, extra, step - 1, 1, OwnerSteps, 4), $"the {step}th brings him with the slot");
                completedInAll += step;

                var (quest, grown, count, news) = ItemBounties.QuestUsed(Reward, extra, step, OwnerSteps, 4);
                Assert.AreEqual(extra + 1, grown, "used: the ledger grows the slot");
                Assert.AreEqual(0, count, "the next quest counts from 0: not cumulative");
                var last = grown == OwnerSteps.Length;
                Assert.AreEqual(last ? Done : Hunting, quest);
                Assert.AreEqual(last ? ItemBounties.SilasNews.GrewLast : ItemBounties.SilasNews.Grew, news);
                extra = grown;
            }
            Assert.AreEqual(41100, completedInAll, "41,100 in all");
            Assert.AreEqual(ItemBounties.MaxSlots, ItemBounties.MaxActive(4, extra), "the 10th slot");
            Assert.AreEqual((Done, 0, false), ItemBounties.QuestCompleted(Done, extra, 0, 1000, OwnerSteps, 4), "every step grown: he never comes again");
        }

        /// <summary>
        /// While Silas is on his way - with the quest or with the slot - nothing counts ("the count begins once the ledger
        /// upgrades"); a second bounty done on the same kill as the last one isn't carried over; and only Offer and Reward
        /// have anything for him to do when he is used.
        /// </summary>
        [TestMethod]
        public void LedgerQuest_NothingCountsWhileHeWaits()
        {
            const ItemBounties.LedgerQuest None = ItemBounties.LedgerQuest.None, Offer = ItemBounties.LedgerQuest.Offer,
                Hunting = ItemBounties.LedgerQuest.Hunting, Reward = ItemBounties.LedgerQuest.Reward, Done = ItemBounties.LedgerQuest.Done;

            Assert.AreEqual((Offer, 0, false), ItemBounties.QuestCompleted(Offer, 0, 0, 5, OwnerSteps, 4), "the quest not taken yet: not counted");
            Assert.AreEqual((Reward, 100, false), ItemBounties.QuestCompleted(Reward, 0, 100, 7, OwnerSteps, 4), "the slot not taken yet: not counted toward #6");
            Assert.AreEqual((Reward, 100, true), ItemBounties.QuestCompleted(Hunting, 0, 99, 2, OwnerSteps, 4), "two on the kill that makes 100: the second is not carried over");

            foreach (var quest in new[] { None, Hunting, Done })
                Assert.AreEqual((quest, 1, 40, ItemBounties.SilasNews.Leave), ItemBounties.QuestUsed(quest, 1, 40, OwnerSteps, 4), $"{quest}: he had nothing, nothing changes");
        }

        /// <summary>
        /// A step lowered below a count is done at the next completion; with no steps, or no room under MaxSlots, nothing is
        /// counted and the count is kept, and he doesn't come; a step added after the last brings him again; if the ledger
        /// can't grow by the time he is used, he says so and what he brought waits - the slot with its count - to be granted
        /// once it can (CodeRabbit, PR 661); bad stored values read as 0.
        /// </summary>
        [TestMethod]
        public void LedgerQuest_Edges()
        {
            const ItemBounties.LedgerQuest None = ItemBounties.LedgerQuest.None, Offer = ItemBounties.LedgerQuest.Offer,
                Hunting = ItemBounties.LedgerQuest.Hunting, Reward = ItemBounties.LedgerQuest.Reward, Done = ItemBounties.LedgerQuest.Done;
            var lowered = new[] { 100, 300, 1500, 4000, 10000, 25000 };

            Assert.AreEqual((Reward, 300, true), ItemBounties.QuestCompleted(Hunting, 1, 400, 1, lowered, 4), "lowered below the count: done at the next one");
            Assert.AreEqual((Hunting, 200, false), ItemBounties.QuestCompleted(Hunting, 1, 200, 5, Array.Empty<int>(), 4), "no steps (empty or unreadable): not counted, and kept");
            Assert.AreEqual((None, 10, false), ItemBounties.QuestCompleted(None, 0, 10, 5, OwnerSteps, 10), "item_bounty_max_active already 10: no room, he doesn't come");
            Assert.AreEqual((Hunting, 0, false), ItemBounties.QuestCompleted(Hunting, 2, 0, 5, OwnerSteps, 8), "8 + 2 = 10: full");
            Assert.AreEqual((Reward, 500, true), ItemBounties.QuestCompleted(Hunting, 1, 499, 1, OwnerSteps, 8), "8 + 1 = 9 still has the 10th to earn");
            Assert.AreEqual((Offer, 0, true), ItemBounties.QuestCompleted(Done, 2, 0, 1, OwnerSteps, 4), "done, then the server added a step: he comes again");
            Assert.AreEqual((Hunting, 2, 0, ItemBounties.SilasNews.Quest), ItemBounties.QuestUsed(Offer, 2, 0, OwnerSteps, 4), "a quest for someone he has met");
            Assert.AreEqual((Reward, 1, 500, ItemBounties.SilasNews.NoRoom), ItemBounties.QuestUsed(Reward, 1, 500, Array.Empty<int>(), 4),
                "the steps unreadable when used: nothing grows, and the slot waits with its count");
            Assert.AreEqual((Reward, 500, false), ItemBounties.QuestCompleted(Reward, 1, 500, 3, Array.Empty<int>(), 4), "...nothing counts meanwhile...");
            Assert.AreEqual((Hunting, 2, 0, ItemBounties.SilasNews.Grew), ItemBounties.QuestUsed(Reward, 1, 500, OwnerSteps, 4),
                "...and once the steps are back, the same slot grows and the next quest starts at 0");
            Assert.AreEqual((Offer, 0, 0, ItemBounties.SilasNews.NoRoom), ItemBounties.QuestUsed(Offer, 0, 0, Array.Empty<int>(), 4), "a quest waits the same way");
            Assert.AreEqual((Reward, 6, 30, ItemBounties.SilasNews.NoRoom), ItemBounties.QuestUsed(Reward, 6, 30, OwnerSteps, 4), "no step left (steps cut since): it waits");
            Assert.AreEqual((Offer, 0, true), ItemBounties.QuestCompleted(None, -3, -7, 5, OwnerSteps, 4), "bad stored values read as 0");
            Assert.AreEqual((Hunting, 0, false), ItemBounties.QuestCompleted(Hunting, 0, -7, 0, OwnerSteps, 4), "nothing completed: nothing changes");
            Assert.AreEqual((Hunting, 7, 0, ItemBounties.SilasNews.Grew), ItemBounties.QuestUsed(Reward, 6, 0, Enumerable.Repeat(10, 9).ToArray(), 1),
                "a cap of 1 and nine steps: the 8th slot grown, the 9th still to come");

            Assert.AreEqual(ItemBounties.MaxSlots, ItemBounties.MaxActive(4, 99), "never past MaxSlots");
            Assert.AreEqual(4, ItemBounties.MaxActive(4, -2), "a bad stored value adds nothing");
            Assert.AreEqual(5, ItemBounties.MaxActive(0, 4), "item_bounty_max_active is held to 1 first");
            Assert.AreEqual(ItemBounties.MaxSlots, ItemBounties.MaxActive(long.MaxValue, 4), "no overflow");
        }

        /// <summary>
        /// What the ledger and /bounty say about the next slot in each state, with the Projection of Silas and without him;
        /// what Silas says when used (a dark, stealthy bounty hunter); the chat lines without him. Plain ASCII, no "\r".
        /// </summary>
        [TestMethod]
        public void LedgerQuest_Texts()
        {
            InEnUs(() =>
            {
                Assert.AreEqual("Next slot (#5): complete a bounty and the Projection of Silas will find you with its quest",
                    ItemBounties.QuestLine(ItemBounties.LedgerQuest.None, 0, 0, OwnerSteps, 4, true));
                Assert.AreEqual("Next slot (#5): the Projection of Silas has its quest for you - double-click him",
                    ItemBounties.QuestLine(ItemBounties.LedgerQuest.Offer, 0, 0, OwnerSteps, 4, true));
                Assert.AreEqual("Next slot (#6): 120 of 500 bounties completed", ItemBounties.QuestLine(ItemBounties.LedgerQuest.Hunting, 1, 120, OwnerSteps, 4, true));
                Assert.AreEqual("Next slot (#6): done - double-click the Projection of Silas to grow your ledger",
                    ItemBounties.QuestLine(ItemBounties.LedgerQuest.Reward, 1, 500, OwnerSteps, 4, true));
                Assert.AreEqual("Next slot (#5): its quest starts at your next completed bounty", ItemBounties.QuestLine(ItemBounties.LedgerQuest.None, 0, 0, OwnerSteps, 4, false),
                    "no projection: worded without him");
                Assert.IsNull(ItemBounties.QuestLine(ItemBounties.LedgerQuest.Done, 6, 0, OwnerSteps, 4, true), "every step grown: nothing to say");
                Assert.IsNull(ItemBounties.QuestLine(ItemBounties.LedgerQuest.Hunting, 0, 0, Array.Empty<int>(), 4, true), "no steps");

                var first = ItemBounties.SilasLines(ItemBounties.SilasNews.FirstQuest, 0, 0, OwnerSteps, 4);
                Assert.AreEqual(3, first.Length);
                StringAssert.Contains(first[0], "The name is Silas");
                StringAssert.Contains(first[0], "no eyes but yours can see me");
                StringAssert.Contains(first[1], "held to 4 bounties at a time");
                Assert.AreEqual("Complete 100 bounties and I will find you again, and open a fifth slot in your ledger. The count starts now.", first[2]);

                var grew = ItemBounties.SilasLines(ItemBounties.SilasNews.Grew, 1, 100, OwnerSteps, 4);
                Assert.AreEqual("100 bounties, as promised. Hold out your ledger.", grew[0]);
                Assert.AreEqual("There. It holds 5 bounties at once now.", grew[1]);
                Assert.AreEqual("And it can grow further. Complete 500 more bounties and I will come back to open slot #6. Good hunting.", grew[2]);

                StringAssert.StartsWith(ItemBounties.SilasLines(ItemBounties.SilasNews.Grew, 1, 100, new[] { 150, 500 }, 4)[0], "100 bounties,",
                    "the count recorded when the quest was done, not a step changed since (CodeRabbit, PR 661)");

                var last = ItemBounties.SilasLines(ItemBounties.SilasNews.GrewLast, 6, 25000, OwnerSteps, 4);
                StringAssert.StartsWith(last[0], "25,000 bounties.");
                StringAssert.Contains(last[1], "10 bounties at once - as many as any ledger can hold");
                var shortLadder = ItemBounties.SilasLines(ItemBounties.SilasNews.GrewLast, 1, 100, new[] { 100 }, 4);
                Assert.AreEqual("There. It holds 5 bounties at once now.", shortLadder[1], "the last step below MaxSlots is not the most a ledger can hold");
                StringAssert.Contains(shortLadder[2], "the last of my quests");
                Assert.AreEqual(0, ItemBounties.SilasLines(ItemBounties.SilasNews.Leave, 1, 0, OwnerSteps, 4).Length, "nothing to say: he just goes");

                Assert.AreEqual("Your Bounty Ledger can grow: complete 100 bounties, counted from now, to open slot #5.",
                    ItemBounties.ChatLines(ItemBounties.SilasNews.FirstQuest, 0, OwnerSteps, 4).Single());
                Assert.AreEqual(ItemBounties.GrewText(1, OwnerSteps, 4), ItemBounties.ChatLines(ItemBounties.SilasNews.Grew, 1, OwnerSteps, 4).Single());
                Assert.AreEqual(0, ItemBounties.ChatLines(ItemBounties.SilasNews.NoRoom, 6, OwnerSteps, 4).Length);

                Assert.AreEqual("fifth", ItemBounties.Ordinal(5));
                Assert.AreEqual("tenth", ItemBounties.Ordinal(10));
                Assert.AreEqual("#11", ItemBounties.Ordinal(11));

                var all = new List<string>();
                foreach (ItemBounties.SilasNews news in Enum.GetValues(typeof(ItemBounties.SilasNews)))
                    for (var extra = 0; extra <= OwnerSteps.Length; extra++)
                    {
                        all.AddRange(ItemBounties.SilasLines(news, extra, 1500, OwnerSteps, 4));
                        all.AddRange(ItemBounties.ChatLines(news, extra, OwnerSteps, 4));
                    }
                foreach (ItemBounties.LedgerQuest quest in Enum.GetValues(typeof(ItemBounties.LedgerQuest)))
                    foreach (var silas in new[] { true, false })
                        all.Add(ItemBounties.QuestLine(quest, 2, 300, OwnerSteps, 4, silas) ?? "");
                foreach (var t in all)
                {
                    Assert.IsFalse(t.Contains('\r'), "no carriage return: the client draws it as a music note");
                    Assert.IsTrue(t.All(c => c >= 32 && c < 127), $"not plain ASCII: {t}");
                }
            });
        }

        /// <summary>A world object private to one player (the Projection of Silas, WorldObject_Private.cs).</summary>
        private sealed class PrivateItem : GenericObject
        {
            public uint OwnerGuid;
            public PrivateItem(Weenie weenie, ObjectGuid guid) : base(weenie, guid) { }
            public override uint PrivateToPlayer => OwnerGuid;
        }

        /// <summary>
        /// A private object is linked with its own player and nothing else - not another player, not any other object -
        /// while two ordinary objects always may be; an object and itself always; a missing side is never the player.
        /// </summary>
        [TestMethod]
        public void PrivateObjects_OnlyTheirOwnPlayer()
        {
            var owner = MakeItem(BountyWeenie(1));
            var other = MakeItem(BountyWeenie(2));
            var silas = new PrivateItem(BountyWeenie(3), new ObjectGuid(nextGuid++)) { OwnerGuid = owner.Guid.Full };
            var someoneElses = new PrivateItem(BountyWeenie(4), new ObjectGuid(nextGuid++)) { OwnerGuid = other.Guid.Full };

            Assert.IsTrue(WorldObject.PrivateAllows(owner, other), "two ordinary objects");
            Assert.IsTrue(WorldObject.PrivateAllows(owner, silas), "his own player");
            Assert.IsTrue(WorldObject.PrivateAllows(silas, owner), "either way round");
            Assert.IsFalse(WorldObject.PrivateAllows(other, silas), "another player");
            Assert.IsFalse(WorldObject.PrivateAllows(silas, other));
            Assert.IsFalse(WorldObject.PrivateAllows(silas, someoneElses), "two private objects of different players");
            Assert.IsTrue(WorldObject.PrivateAllows(silas, silas), "itself");
            Assert.IsFalse(WorldObject.PrivateAllows(silas, null), "no world object behind the other side");
            Assert.IsTrue(WorldObject.PrivateAllows(owner, null), "an ordinary object and a missing side");
            Assert.AreEqual(0u, owner.PrivateToPlayer, "nothing is private unless its class says so");
        }

        /// <summary>
        /// Later steps weigh more (owner 2026-12-04, "since players naturally gain more slots"): measured as completions per
        /// slot held while earning it, every step takes at least twice the one before.
        /// </summary>
        [TestMethod]
        public void Growth_LaterStepsWeighMore()
        {
            var hunting = OwnerSteps.Select((step, i) => step / (double)(4 + i)).ToArray();   // 4 slots held while earning #5, ...
            for (var i = 1; i < hunting.Length; i++)
            {
                var ratio = hunting[i] / hunting[i - 1];
                Assert.IsTrue(ratio >= 2.0, $"slot #{5 + i}: {ratio:0.00}x the step before");
            }
        }

        /// <summary>
        /// What the ledger, /bounty and the growth message say: the next slot's number and count (en-US grouping), nothing
        /// once the ledger can't grow, and a grown slot on the ledger's page. Plain ASCII, "\n" only.
        /// </summary>
        [TestMethod]
        public void Growth_Texts()
        {
            InEnUs(() =>
            {
                Assert.AreEqual("Next slot (#5): 12 of 100 bounties completed", ItemBounties.GrowthLine(0, 12, OwnerSteps, 4));
                Assert.AreEqual("Next slot (#6): 0 of 500 bounties completed", ItemBounties.GrowthLine(1, 0, OwnerSteps, 4));
                Assert.AreEqual("Next slot (#10): 24,999 of 25,000 bounties completed", ItemBounties.GrowthLine(5, 24999, OwnerSteps, 4));
                Assert.IsNull(ItemBounties.GrowthLine(6, 0, OwnerSteps, 4), "every step grown");
                Assert.IsNull(ItemBounties.GrowthLine(0, 0, Array.Empty<int>(), 4), "no steps");
                Assert.AreEqual("Next slot (#6): 300 of 300 bounties completed", ItemBounties.GrowthLine(1, 400, new[] { 100, 300 }, 4),
                    "a count past a lowered step shows as the step");

                Assert.AreEqual("Your Bounty Ledger grew slot #5! You can now have 5 bounties going at once. Complete 500 more bounties to grow slot #6.",
                    ItemBounties.GrewText(1, OwnerSteps, 4));
                Assert.AreEqual("Your Bounty Ledger grew slot #10! You can now have 10 bounties going at once - it can't grow any further.",
                    ItemBounties.GrewText(6, OwnerSteps, 4));

                var growth = ItemBounties.GrowthLine(2, 1234, OwnerSteps, 4);
                var page = ItemBounties.SummaryPage(TwoGoing(), 6, true, growth).Split('\n');
                Assert.AreEqual("Bounties going: 2 of 6", page[0]);
                CollectionAssert.Contains(page, "#6  empty", "a grown slot is on the page");
                CollectionAssert.Contains(page, "Next slot (#7): 1,234 of 1,500 bounties completed");
                CollectionAssert.Contains(ItemBounties.LedgerDescription(TwoGoing(), 6, true, growth).Split('\n'), "Next slot (#7): 1,234 of 1,500 bounties completed.");
                StringAssert.EndsWith(ItemBounties.LedgerChatLine(TwoGoing(), 6, growth), "64%. Next slot (#7): 1,234 of 1,500 bounties completed.");
                StringAssert.EndsWith(ItemBounties.LedgerChatLine(new Dictionary<string, ItemBounties.Slot>(), 6, growth),
                    "then click the ledger. Next slot (#7): 1,234 of 1,500 bounties completed.");
                Assert.IsFalse(ItemBounties.SummaryPage(TwoGoing(), 10, true).Contains("Next slot"), "a ledger that can't grow says nothing about it");
                CollectionAssert.Contains(ItemBounties.SummaryPage(TwoGoing(), 10, true).Split('\n'), "#10  empty", "two-digit slot");

                StringAssert.Contains(ItemBounties.Describe(VodMystery("1"), 6), "You can have up to 6 bounties going at once", "the examiner's own cap");
                StringAssert.Contains(ItemBounties.Describe(VodMystery("1")), "You can have up to 4 bounties going at once", "no examiner: item_bounty_max_active");

                foreach (var t in new[] { growth, ItemBounties.GrewText(1, OwnerSteps, 4), ItemBounties.GrewText(6, OwnerSteps, 4), string.Join("\n", page) })
                {
                    Assert.IsFalse(t.Contains('\r'), "no carriage return: the client draws it as a music note");
                    Assert.IsTrue(t.All(c => c < 128), $"non-ASCII in: {t}");
                }
            });
        }

        /// <summary>The slots shown: #1 up to the cap, then any slot above it still holding a bounty; cap 0 = only the filled ones.</summary>
        [TestMethod]
        public void ShownKeys_CapThenStragglers()
        {
            var slots = new Dictionary<string, ItemBounties.Slot> { ["2"] = Sweep("2"), ["6"] = Sweep("6") };
            CollectionAssert.AreEqual(new[] { "1", "2", "3", "4", "6" }, ItemBounties.ShownKeys(slots, 4));
            CollectionAssert.AreEqual(new[] { "1", "2", "6" }, ItemBounties.ShownKeys(slots, 2));
            CollectionAssert.AreEqual(new[] { "2", "6" }, ItemBounties.ShownKeys(slots, 0));
            CollectionAssert.AreEqual(new[] { "1", "2", "3", "4" }, ItemBounties.ShownKeys(new Dictionary<string, ItemBounties.Slot>(), 4));
        }

        // -- the slot string on the character --

        /// <summary>Everything a slot holds survives a save and a load, decimals included.</summary>
        [TestMethod]
        public void Slots_RoundTrip()
        {
            var slots = new Dictionary<string, ItemBounties.Slot>
            {
                ["1"] = Sweep("1", progress: 640.25),
                ["4"] = Species("4", 2),
            };

            var back = ItemBounties.ParseSlots(ItemBounties.FormatSlots(slots));

            Assert.AreEqual(2, back.Count);
            Assert.AreEqual(640.25, back["1"].Progress, 1e-9);
            Assert.AreEqual(1000, back["1"].Kills);
            Assert.AreEqual(78780315u, back["1"].RewardWcid);
            Assert.AreEqual("Tier 15 Bounty: 1,000 Kills", back["1"].Name);
            Assert.AreEqual(ItemBounties.KindSpecies, back["4"].Kind);
            Assert.AreEqual(2u, back["4"].Target);
            Assert.AreEqual(2, back["4"].RewardAmount);
            Assert.AreEqual("Banderlings", back["4"].TargetName);
            Assert.AreEqual(slots["4"].Identity, back["4"].Identity);
            Assert.IsFalse(back["1"].IsRegion);
        }

        /// <summary>
        /// A character saved before the Bounty Ledger rework: R1, R2, B1, B2 read as #1-#4 with everything they held, and the
        /// next save writes only the new keys - the same bounties, the same progress.
        /// </summary>
        [TestMethod]
        public void Slots_LegacyKeysMigrate()
        {
            const string stored = "R1|15|1|0|1000|640.25|78780315|1|1794340000|a|;R2|16|2|2|300|12|78780312|2|1794340100|b|Banderlings;"
                + "B1|0|1|0|500|5|78780315|1|1794340200|c||vod;B2|15|1|0|750|0|0|1|1794340300|d|||mystery|3";
            var slots = ItemBounties.ParseSlots(stored);
            CollectionAssert.AreEquivalent(new[] { "1", "2", "3", "4" }, slots.Keys.ToList());
            Assert.AreEqual("1", slots["1"].Key);
            Assert.AreEqual(640.25, slots["1"].Progress, 1e-9, "R1's progress, now #1's");
            Assert.AreEqual(16, slots["2"].Tier);
            Assert.AreEqual("Banderlings", slots["2"].TargetName);
            Assert.AreEqual("vod", slots["3"].Region, "B1 is #3");
            Assert.IsTrue(slots["4"].IsMysteryReward, "B2 is #4");

            var saved = ItemBounties.FormatSlots(slots);
            StringAssert.StartsWith(saved, "1|15|1|0|1000|640.25|");
            StringAssert.DoesNotMatch(saved, new Regex(@"(^|;)[RB][12]\|"), "no old key is written back");
            Assert.AreEqual(4, saved.Split(';').Length);

            var again = ItemBounties.ParseSlots(saved);
            foreach (var key in new[] { "1", "2", "3", "4" })
                Assert.AreEqual(slots[key].Identity, again[key].Identity, $"#{key} is the same bounty after the save");
        }

        /// <summary>A region bounty's region survives a save and a load; an entry saved before regions existed has none.</summary>
        [TestMethod]
        public void Slots_RoundTrip_Region()
        {
            var vod = Sweep("2", tier: 0, kills: 500, progress: 12);
            vod.Region = "vod";
            var back = ItemBounties.ParseSlots(ItemBounties.FormatSlots(new Dictionary<string, ItemBounties.Slot> { ["2"] = vod }));
            Assert.AreEqual("vod", back["2"].Region);
            Assert.IsTrue(back["2"].IsRegion);
            Assert.AreEqual(12, back["2"].Progress, 1e-9);

            var old = ItemBounties.ParseSlots("R1|15|1|0|100|5|78780315|1|0|x|");   // 11 fields: before 2026-11-10's regions (and R1: before the rework)
            Assert.AreEqual(1, old.Count);
            Assert.AreEqual("", old["1"].Region);
            Assert.AreEqual(15, old["1"].Tier);
        }

        /// <summary>The separators can't sneak in through a name, and bad entries are skipped rather than thrown.</summary>
        [TestMethod]
        public void Slots_SurviveBadInput()
        {
            var s = Sweep("1");
            s.Name = "Evil|Name;With separators";
            var back = ItemBounties.ParseSlots(ItemBounties.FormatSlots(new Dictionary<string, ItemBounties.Slot> { ["1"] = s }));
            Assert.AreEqual(1, back.Count);
            Assert.AreEqual("Evil Name With separators", back["1"].Name);

            Assert.AreEqual(0, ItemBounties.ParseSlots(null).Count);
            Assert.AreEqual(0, ItemBounties.ParseSlots("garbage").Count);
            Assert.AreEqual(0, ItemBounties.ParseSlots("R9|15|1|0|100|0|1|1|0|x|").Count, "unknown slot");
            Assert.AreEqual(0, ItemBounties.ParseSlots("11|15|1|0|100|0|1|1|0|x|").Count, "above MaxSlots");
            Assert.AreEqual(1, ItemBounties.ParseSlots("10|15|1|0|100|0|1|1|0|x|").Count, "#10 is a slot");
            Assert.AreEqual(0, ItemBounties.ParseSlots("1|15|1|0|0|0|1|1|0|x|").Count, "zero kills");

            var clamped = ItemBounties.ParseSlots("1|15|1|0|100|250|78780315|1|0|x|");
            Assert.AreEqual(100, clamped["1"].Progress, 1e-9, "progress never beyond the kills");
        }

        /// <summary>
        /// A stored key in lower case, as a word or by its old name still reads as its slot; a slot named twice - also once
        /// by its old name and once by its new one - keeps its FIRST entry.
        /// </summary>
        [TestMethod]
        public void Slots_KeysAndDuplicates()
        {
            var dup = ItemBounties.ParseSlots("R1|15|1|0|100|0|78780315|1|0|first|;r1|15|1|0|200|0|78780315|1|0|second|");
            Assert.AreEqual(1, dup.Count);
            Assert.AreEqual("first", dup["1"].Name, "the first entry for a slot wins");
            Assert.AreEqual(100, dup["1"].Kills);

            var mixed = ItemBounties.ParseSlots("1|15|1|0|100|0|78780315|1|0|new|;R1|15|1|0|200|0|78780315|1|0|old|");
            Assert.AreEqual(1, mixed.Count);
            Assert.AreEqual("new", mixed["1"].Name, "R1 is #1: named twice, the first entry wins");

            var typed = ItemBounties.ParseSlots("r2|15|1|0|100|0|78780315|1|0|x|;ring 1|15|1|0|100|0|78780315|1|0|y|;#3|15|1|0|100|0|78780315|1|0|z|");
            CollectionAssert.AreEquivalent(new[] { "1", "2", "3" }, typed.Keys.ToList());
            Assert.AreEqual("2", typed["2"].Key);
            Assert.AreEqual("y", typed["1"].Name);
            Assert.AreEqual("z", typed["3"].Name);
        }

        /// <summary>An unreadable, infinite or negative progress reads 0, and a reward amount of 0 or less reads 1; the entry is kept.</summary>
        [TestMethod]
        public void Slots_BadNumbersFallBack()
        {
            foreach (var progress in new[] { "NaN", "-5", "Infinity", "abc", "" })
            {
                var s = ItemBounties.ParseSlots($"R1|15|1|0|100|{progress}|78780315|1|0|x|");
                Assert.AreEqual(1, s.Count, $"progress '{progress}' keeps the entry");
                Assert.AreEqual(0, s["1"].Progress, 1e-9, $"progress '{progress}'");
            }
            foreach (var amount in new[] { "0", "-3", "abc" })
            {
                var s = ItemBounties.ParseSlots($"1|15|1|0|100|0|78780315|{amount}|0|x|");
                Assert.AreEqual(1, s.Count, $"amount '{amount}' keeps the entry");
                Assert.AreEqual(1, s["1"].RewardAmount, $"amount '{amount}'");
            }
        }

        // -- which kills count --

        /// <summary>The bounty's tier or any higher one (owner 2026-12-07); a Species bounty only its creature type; a Sweep any creature.</summary>
        [TestMethod]
        public void Matches_TierOrHigherAndSpecies()
        {
            var sweep = Sweep("1", tier: 15);
            Assert.IsTrue(ItemBounties.Matches(sweep, 15, null, 2));
            Assert.IsTrue(ItemBounties.Matches(sweep, 15, null, null));
            Assert.IsFalse(ItemBounties.Matches(sweep, 14, null, 2), "a lower tier never counts");
            Assert.IsTrue(ItemBounties.Matches(sweep, 16, null, 2), "a higher tier counts: a T15 bounty still finishes after moving up");
            Assert.IsTrue(ItemBounties.Matches(sweep, 25, null, 2), "every higher tier");
            Assert.IsFalse(ItemBounties.Matches(sweep, 0, "vod", 2), "a region kill never counts for a tier bounty");

            var bander = Species("2", 2, tier: 15);
            Assert.IsTrue(ItemBounties.Matches(bander, 15, null, 2));
            Assert.IsTrue(ItemBounties.Matches(bander, 18, null, 2), "its creature type in a higher tier");
            Assert.IsFalse(ItemBounties.Matches(bander, 18, null, 3), "another creature type, even in a higher tier");
            Assert.IsFalse(ItemBounties.Matches(bander, 15, null, 3), "another creature type");
            Assert.IsFalse(ItemBounties.Matches(bander, 15, null, null));
            Assert.IsFalse(ItemBounties.Matches(bander, 14, null, 2));
        }

        /// <summary>A region bounty: only kills in its region (any case), never a tier kill or another region's.</summary>
        [TestMethod]
        public void Matches_Region()
        {
            var vod = Sweep("3", tier: 0);
            vod.Region = "vod";
            Assert.IsTrue(ItemBounties.Matches(vod, 0, "vod", 7));
            Assert.IsTrue(ItemBounties.Matches(vod, 0, "VOD", null));
            Assert.IsFalse(ItemBounties.Matches(vod, 0, "t10", 7), "another region");
            Assert.IsFalse(ItemBounties.Matches(vod, 0, null, 7), "not in a region");
            Assert.IsFalse(ItemBounties.Matches(vod, 15, null, 7), "a T11+ kill");

            var t10Species = Species("1", 2, tier: 0);
            t10Species.Region = "t10";
            Assert.IsTrue(ItemBounties.Matches(t10Species, 0, "t10", 2));
            Assert.IsFalse(ItemBounties.Matches(t10Species, 0, "t10", 3), "another creature type");
        }

        /// <summary>
        /// A broken slot never counts: a tier-0 slot with no region (a corrupted entry) never matches a region kill, which
        /// arrives with killTier 0; an unknown kind never matches; nor does no slot at all.
        /// </summary>
        [TestMethod]
        public void Matches_BrokenSlotsNeverCount()
        {
            var tier0 = new ItemBounties.Slot { Key = "1", Tier = 0, Kind = ItemBounties.KindSweep, Kills = 100, RewardWcid = 5 };
            Assert.IsFalse(tier0.IsRegion);
            Assert.IsFalse(ItemBounties.Matches(tier0, 0, "vod", 2), "a Valley of Death kill must not count for a tier-0 slot");
            Assert.IsFalse(ItemBounties.Matches(tier0, 0, null, 2), "nor a kill outside every zone");
            Assert.IsFalse(ItemBounties.Matches(tier0, 15, null, 2), "nor a T11+ kill: 'tier or higher' must not make tier 0 match every tier");

            var kind3 = Sweep("1", tier: 15);
            kind3.Kind = 3;
            Assert.IsFalse(ItemBounties.Matches(kind3, 15, null, 2), "kind 3 is neither Sweep nor Species");
            Assert.IsFalse(ItemBounties.Matches(kind3, 15, null, null));

            Assert.IsFalse(ItemBounties.Matches(null, 15, null, 2));
        }

        /// <summary>Where a bounty counts, as /bounty and the tracker say it.</summary>
        [TestMethod]
        public void Place_Labels()
        {
            var tier = Sweep("1", tier: 15);
            Assert.AreEqual("T15", ItemBounties.PlaceShort(tier));
            Assert.AreEqual("Tier 15", ItemBounties.PlaceName(tier));

            var vod = Sweep("1", tier: 0);
            vod.Region = "vod";
            Assert.AreEqual("VoD", ItemBounties.PlaceShort(vod));
            Assert.AreEqual("Valley of Death", ItemBounties.PlaceName(vod));

            var t10 = Sweep("1", tier: 0);
            t10.Region = "t10";
            Assert.AreEqual("T10", ItemBounties.PlaceShort(t10));
            Assert.AreEqual("Thaelaryn Island", ItemBounties.PlaceName(t10));

            // where kills count (owner 2026-12-07: the bounty's tier or higher)
            Assert.AreEqual("Tier 15 or higher", ItemBounties.CountsIn(tier));
            Assert.AreEqual("Tier 25", ItemBounties.CountsIn(Sweep("1", tier: 25)), "nothing above the top tier");
            Assert.AreEqual("Valley of Death", ItemBounties.CountsIn(vod), "a region counts only there");
            Assert.AreEqual("Tier 0", ItemBounties.CountsIn(Sweep("1", tier: 0)), "a broken tier-0 slot counts nowhere: no 'or higher'");
            Assert.AreEqual("Kill 300 Banderlings in Tier 25.", ItemBounties.CatalogTask(ItemBounties.KindSpecies, "Banderlings", 0, 300, 0, false, null, 25));
        }

        // -- the rolled kill count --

        /// <summary>The roll spans the whole range, lands on round numbers, never leaves the range, and is exact for a given roll.</summary>
        [TestMethod]
        public void RollKills_StaysInRange_OnRoundNumbers()
        {
            Assert.AreEqual(1500, ItemBounties.RollKills(1500, 3000, 0.0));
            Assert.AreEqual(2250, ItemBounties.RollKills(1500, 3000, 0.5));
            Assert.AreEqual(3000, ItemBounties.RollKills(1500, 3000, 0.9999999));
            for (var i = 0; i < 1000; i++)
            {
                var k = ItemBounties.RollKills(1500, 3000, i / 1000.0);
                Assert.IsTrue(k >= 1500 && k <= 3000, $"{k} outside 1,500-3,000");
                Assert.AreEqual(0, k % 50, $"{k} is not a round 50");
            }

            Assert.AreEqual(300, ItemBounties.RollKills(200, 400, 0.5), "the middle of 200-400, to the 10");

            Assert.AreEqual(5, ItemBounties.RollKills(5, 15, 0.0));
            Assert.AreEqual(15, ItemBounties.RollKills(5, 15, 0.9999999));
        }

        /// <summary>Every round number from the bottom of the range to the top can come up: nothing in the range is unreachable.</summary>
        [TestMethod]
        public void RollKills_EveryStepComesUp()
        {
            const int n = 10_000;
            var seen = new HashSet<int>();
            for (var i = 0; i < n; i++)
                seen.Add(ItemBounties.RollKills(1500, 3000, i / (double)n));
            for (var k = 1500; k <= 3000; k += 50)
                Assert.IsTrue(seen.Contains(k), $"{k} never comes up");
            Assert.AreEqual(31, seen.Count, "nothing but the 31 round numbers");

            seen.Clear();
            for (var i = 0; i < n; i++)
                seen.Add(ItemBounties.RollKills(5, 15, i / (double)n));
            CollectionAssert.AreEquivalent(Enumerable.Range(5, 11).ToList(), seen.ToList(), "below 100 every count can come up");
        }

        /// <summary>A backwards, a fixed or a silly range still gives a usable count; a backwards range rolls as the forward one.</summary>
        [TestMethod]
        public void RollKills_OddRanges()
        {
            Assert.AreEqual(1000, ItemBounties.RollKills(1000, 1000, 0.7), "min = max is a fixed count");
            Assert.AreEqual(ItemBounties.RollKills(1500, 3000, 0.5), ItemBounties.RollKills(3000, 1500, 0.5), "a backwards range is swapped");
            Assert.AreEqual(2250, ItemBounties.RollKills(3000, 1500, 0.5));
            Assert.AreEqual(1500, ItemBounties.RollKills(3000, 1500, 0.0), "swapped, a roll of 0 is the low end");
            Assert.AreEqual(1, ItemBounties.RollKills(0, 0, 0.5), "never zero kills");
            Assert.AreEqual(BountyManager.MaxKills, ItemBounties.RollKills(int.MaxValue, int.MaxValue, 0.5), "never past the cap");
        }

        /// <summary>A range whose ends are not on the rounding step (or narrower than one step) still never leaves the range.</summary>
        [TestMethod]
        public void RollKills_MisalignedRanges_StayInRange()
        {
            foreach (var (min, max) in new[] { (1234, 3000), (1010, 1040), (999, 1001), (105, 115), (95, 105) })
                for (var i = 0; i < 1000; i++)
                {
                    var k = ItemBounties.RollKills(min, max, i / 1000.0);
                    Assert.IsTrue(k >= min && k <= max, $"{k} outside {min}-{max} at u={i / 1000.0}");
                }
        }

        // -- monster drops --

        /// <summary>Each weight gets its own slice of the roll; zero and negative weights never come up; nothing to pick = -1.</summary>
        [TestMethod]
        public void WeightedPick_SlicesByWeight()
        {
            var w = new[] { 50, 10, 1 };   // the coin box, Rebirth, Vengeance
            Assert.AreEqual(0, ItemBounties.WeightedPick(w, 0.0));
            Assert.AreEqual(0, ItemBounties.WeightedPick(w, 49.9 / 61));
            Assert.AreEqual(1, ItemBounties.WeightedPick(w, 50.1 / 61));
            Assert.AreEqual(2, ItemBounties.WeightedPick(w, 60.5 / 61));
            Assert.AreEqual(2, ItemBounties.WeightedPick(w, 0.9999999999));

            Assert.AreEqual(1, ItemBounties.WeightedPick(new[] { 0, 5, 0 }, 0.99), "zero weights never come up");
            Assert.AreEqual(1, ItemBounties.WeightedPick(new[] { -5, 5 }, 0.0), "a negative weight counts as 0, not as a slice");
            Assert.AreEqual(1, ItemBounties.WeightedPick(new[] { -5, 5 }, 0.9999999999));
            Assert.AreEqual(-1, ItemBounties.WeightedPick(new[] { -5, -5 }, 0.5));
            Assert.AreEqual(-1, ItemBounties.WeightedPick(new[] { 0, 0 }, 0.5));
            Assert.AreEqual(-1, ItemBounties.WeightedPick(Array.Empty<int>(), 0.5));
        }

        /// <summary>Only bounties whose tier band holds the kill's tier, with a weight, can drop there.</summary>
        [TestMethod]
        public void Eligible_ByTierBand()
        {
            var table = new List<ItemBounties.DropEntry>
            {
                new(1, 50, 11, 25, false, "coins"),
                new(2, 10, 11, 15, false, "rebirth"),
                new(3, 1, 15, 15, true, "vengeance T15"),
                new(4, 0, 11, 25, false, "quest only"),
            };
            CollectionAssert.AreEqual(new uint[] { 1, 2 }, ItemBounties.Eligible(table, 11).ConvertAll(e => e.Wcid));
            CollectionAssert.AreEqual(new uint[] { 1, 2, 3 }, ItemBounties.Eligible(table, 15).ConvertAll(e => e.Wcid));
            CollectionAssert.AreEqual(new uint[] { 1 }, ItemBounties.Eligible(table, 20).ConvertAll(e => e.Wcid));
        }

        /// <summary>Region bounties drop only in their region, and never in a tier; tier bounties never in a region.</summary>
        [TestMethod]
        public void Eligible_RegionsApart()
        {
            var table = new List<ItemBounties.DropEntry>
            {
                new(1, 50, 11, 25, false, "tier coins"),
                new(5, 10, 0, 0, true, "vod coins", "vod"),
                new(6, 10, 0, 0, true, "t10 coins", "t10"),
                new(7, 0, 0, 0, true, "vod quest only", "vod"),
            };
            CollectionAssert.AreEqual(new uint[] { 5 }, ItemBounties.EligibleInRegion(table, "vod").ConvertAll(e => e.Wcid));
            CollectionAssert.AreEqual(new uint[] { 6 }, ItemBounties.EligibleInRegion(table, "T10").ConvertAll(e => e.Wcid));
            Assert.AreEqual(0, ItemBounties.EligibleInRegion(table, null).Count);
            CollectionAssert.AreEqual(new uint[] { 1 }, ItemBounties.Eligible(table, 11).ConvertAll(e => e.Wcid), "a region bounty never drops in a tier");
        }

        /// <summary>A weenie's drop entry: a fixed tier pins the band; no tier = the band (default 11-25); no weight = none.</summary>
        [TestMethod]
        public void EntryFor_ReadsTheWeenie()
        {
            var weight = (PropertyInt.ItemBountyDropWeight, 10);
            var reward = (PropertyInt.ItemBountyRewardWcid, 78780315);
            var range = (PropertyInt.ItemBountyKillsMin, 1000);

            var any = ItemBounties.EntryFor(BountyWeenie(99985001, weight, reward, range));
            Assert.IsTrue(any.HasValue);
            Assert.AreEqual((11, 25, false), (any.Value.MinTier, any.Value.MaxTier, any.Value.FixedTier));

            var band = ItemBounties.EntryFor(BountyWeenie(99985001, weight, reward, range,
                (PropertyInt.ItemBountyDropTierMin, 13), (PropertyInt.ItemBountyDropTierMax, 16)));
            Assert.AreEqual((13, 16), (band.Value.MinTier, band.Value.MaxTier));

            var fixedTier = ItemBounties.EntryFor(BountyWeenie(99985001, weight, reward, range,
                (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyDropTierMin, 11)));
            Assert.AreEqual((15, 15, true), (fixedTier.Value.MinTier, fixedTier.Value.MaxTier, fixedTier.Value.FixedTier));

            Assert.IsNull(ItemBounties.EntryFor(BountyWeenie(99985001, reward, range)), "no weight: quest / NPC only");
            Assert.IsNull(ItemBounties.EntryFor(BountyWeenie(99985001, weight, range)), "no reward");
            Assert.IsNull(ItemBounties.EntryFor(BountyWeenie(99985001, weight, reward)), "no kill count");

            // the terms a made item needs (TermsOf), so a bounty nobody could apply never drops
            var species = (PropertyInt.ItemBountyKind, ItemBounties.KindSpecies);
            Assert.IsTrue(ItemBounties.EntryFor(BountyWeenie(99985001, weight, reward, range, species, (PropertyInt.ItemBountyTarget, 2))).HasValue);
            Assert.IsNull(ItemBounties.EntryFor(BountyWeenie(99985001, weight, reward, range, species)), "a Species bounty with no target");
            Assert.IsNull(ItemBounties.EntryFor(BountyWeenie(99985001, weight, reward, range, (PropertyInt.ItemBountyKind, 3))), "an unknown kind");
            Assert.IsNull(ItemBounties.EntryFor(BountyWeenie(99985001, weight, reward, (PropertyInt.ItemBountyKills, BountyManager.MaxKills + 1))),
                "a fixed count above MaxKills");

            // a region bounty: the region wins over any tier fields; an unknown region can't drop anywhere
            var vod = BountyWeenie(99985001, weight, reward, range, (PropertyInt.ItemBountyTier, 15));
            vod.PropertiesString[PropertyString.ItemBountyRegion] = " VoD ";
            var vodEntry = ItemBounties.EntryFor(vod);
            Assert.IsTrue(vodEntry.HasValue);
            Assert.AreEqual("vod", vodEntry.Value.Region);
            Assert.AreEqual(0, ItemBounties.Eligible(new[] { vodEntry.Value }, 15).Count, "never in its old tier");

            var nowhere = BountyWeenie(99985001, weight, reward, range);
            nowhere.PropertiesString[PropertyString.ItemBountyRegion] = "atlantis";
            Assert.IsNull(ItemBounties.EntryFor(nowhere), "unknown region");
        }

        /// <summary>When a bounty can't drop, EntryFor says why (the portal's health check shows it); a good one has no reason.</summary>
        [TestMethod]
        public void EntryFor_SaysWhy()
        {
            var weight = (PropertyInt.ItemBountyDropWeight, 10);
            var reward = (PropertyInt.ItemBountyRewardWcid, 78780315);
            var range = (PropertyInt.ItemBountyKillsMin, 1000);
            string Why(ACE.Entity.Models.Weenie w, bool overridden = false)
            {
                ItemBounties.EntryFor(w, overridden, out var problem);
                return problem;
            }

            Assert.IsNull(Why(BountyWeenie(99985001, weight, reward, range)));
            StringAssert.Contains(Why(BountyWeenie(99985001, reward, range)), "no drop weight");
            Assert.IsNull(Why(BountyWeenie(99985001, reward, range), overridden: true), "terms complete; only the weight is missing");
            StringAssert.Contains(Why(BountyWeenie(99985001, weight, range)), "ItemBountyRewardWcid");
            StringAssert.Contains(Why(BountyWeenie(99985001, weight, reward)), "kill count");
            StringAssert.Contains(Why(BountyWeenie(99985001, weight, reward, range, (PropertyInt.ItemBountyKind, 3))), "unknown kind 3");
            StringAssert.Contains(Why(BountyWeenie(99985001, weight, reward, range, (PropertyInt.ItemBountyKind, ItemBounties.KindSpecies))), "ItemBountyTarget");
            StringAssert.Contains(Why(BountyWeenie(99985001, weight, reward, (PropertyInt.ItemBountyKills, BountyManager.MaxKills + 1))), "over the most");

            var mystery = BountyWeenie(99985001, weight, range, (PropertyInt.ItemBountyMystery, 2));
            StringAssert.Contains(Why(mystery), "names no reward list");
            mystery.PropertiesString[PropertyString.ItemBountyRewardTable] = "Not A Name!";
            StringAssert.Contains(Why(mystery), "isn't a valid name");

            var nowhere = BountyWeenie(99985001, weight, reward, range);
            nowhere.PropertiesString[PropertyString.ItemBountyRegion] = "atlantis";
            StringAssert.Contains(Why(nowhere), "isn't a bounty region");
            Assert.AreEqual("not in the world database", Why(null));

            foreach (var w in new[] { BountyWeenie(99985001, weight, range), nowhere, mystery })
                Assert.IsTrue(Why(w).All(c => c < 128), "plain ASCII");
        }

        /// <summary>A range above the most a bounty can ask shows the count players really get (RollKills holds it to the cap).</summary>
        [TestMethod]
        public void CatalogTask_HoldsTheRangeToTheKillCap()
        {
            var max = BountyManager.MaxKills;
            var text = ItemBounties.CatalogTask(ItemBounties.KindSweep, null, 0, max + 1000, max + 5000, false, null, 15);
            StringAssert.Contains(text, max.ToString("N0", System.Globalization.CultureInfo.InvariantCulture));
            Assert.IsFalse(text.Contains((max + 1000).ToString("N0", System.Globalization.CultureInfo.InvariantCulture)), text);
        }

        /// <summary>AttackAll and AttackNonSelf are targeting values no creature has: never a species a bounty can hunt.</summary>
        [TestMethod]
        public void HuntableSpecies_LeavesOutTheTargetingValues()
        {
            Assert.IsTrue(ItemBounties.IsHuntableSpecies((int)CreatureType.Banderling));
            Assert.IsFalse(ItemBounties.IsHuntableSpecies((int)CreatureType.AttackAll));
            Assert.IsFalse(ItemBounties.IsHuntableSpecies((int)CreatureType.AttackNonSelf));
            Assert.IsFalse(ItemBounties.IsHuntableSpecies(0));
        }

        /// <summary>The catalog's task sentence for a weenie: fixed count, rolled range, hidden count, species, region, fixed tier.</summary>
        [TestMethod]
        public void CatalogTask_Words()
        {
            const int sweep = ItemBounties.KindSweep, species = ItemBounties.KindSpecies;
            Assert.AreEqual("Kill 1,000 creatures in the tier it dropped in or higher.", ItemBounties.CatalogTask(sweep, null, 1000, 0, 0, false, null, 0));
            Assert.AreEqual("Kill 500-1,500 creatures in the tier it dropped in or higher (each new item rolls its own count).",
                ItemBounties.CatalogTask(sweep, null, 0, 1500, 500, false, "", 0), "a backwards range is swapped");
            Assert.AreEqual("Kill 300 Banderlings in Tier 15 or higher.", ItemBounties.CatalogTask(species, "Banderlings", 0, 300, 0, false, null, 15));
            Assert.AreEqual("Kill a hidden number of creatures in Valley of Death (200-400, revealed when the bounty is started).",
                ItemBounties.CatalogTask(sweep, null, 0, 200, 400, true, " VoD ", 15), "a region beats the tier");
            Assert.AreEqual("Kill creatures of one type in the tier it dropped in or higher (no kill count set).",
                ItemBounties.CatalogTask(species, " ", 0, 0, 0, false, null, 30), "a tier outside 11-25 is not a fixed tier");
            foreach (var text in new[] { ItemBounties.CatalogTask(sweep, null, 5, 0, 0, true, "t10", 0), ItemBounties.CatalogTask(species, "Gear Knight", 1_000_000, 0, 0, false, null, 25) })
                Assert.IsTrue(text.All(c => c < 128), "plain ASCII: " + text);
        }

        /// <summary>The progress words: kills for a Sweep, the target's name for a Species bounty (en-US digit grouping).</summary>
        [TestMethod]
        public void ProgressText_Words()
        {
            InEnUs(() =>
            {
                Assert.AreEqual("640 of 1,000 kills", ItemBounties.ProgressText(Sweep("1", progress: 640)));
                Assert.AreEqual("0 of 300 Banderlings", ItemBounties.ProgressText(Species("3", 2)));
                Assert.AreEqual("12.5 of 1,500 kills", ItemBounties.ProgressText(Sweep("1", kills: 1500, progress: 12.5)));
            });
        }

        // -- MYSTERY bounties and Zone Control reward tables (owner 2026-11-10) --

        /// <summary>The pick follows the weights; an empty list picks nothing.</summary>
        [TestMethod]
        public void PickReward_ByWeight()
        {
            var t = new List<ItemBounties.RewardOption> { new(987014, 1, 70), new(43133, 50, 25), new(78780315, 1, 5) };
            Assert.AreEqual(987014u, ItemBounties.PickReward(t, 0.0).Value.Wcid);
            Assert.AreEqual(987014u, ItemBounties.PickReward(t, 0.69).Value.Wcid);
            Assert.AreEqual(43133u, ItemBounties.PickReward(t, 0.71).Value.Wcid);
            Assert.AreEqual(50, ItemBounties.PickReward(t, 0.71).Value.Amount);
            Assert.AreEqual(78780315u, ItemBounties.PickReward(t, 0.97).Value.Wcid);
            Assert.IsNull(ItemBounties.PickReward(new List<ItemBounties.RewardOption>(), 0.5));
        }

        /// <summary>
        /// A reward table from the store is made safe: bad rows can't be chosen, amounts and weights are held, IDs unique - in
        /// the COPY only: the table it was cloned from (the live store's) is left exactly as it was.
        /// </summary>
        [TestMethod]
        public void RewardTable_Sanitize()
        {
            var t = new BountyRewardTable
            {
                NextId = 1,
                Entries = new List<BountyRewardEntry>
                {
                    new() { Id = 1, Wcid = 987014, Amount = 0, Weight = 60 },
                    new() { Id = 1, Wcid = 43133, Amount = 999999999, Weight = 30 },   // a duplicate ID
                    new() { Id = 7, Wcid = 0, Amount = 1, Weight = 10 },              // no item: kept, never chosen
                    null,
                    new() { Id = 8, Wcid = 78780315, Amount = 1, Weight = int.MaxValue },
                    new() { Id = -4, Wcid = 5, Weight = -7 },                          // no valid ID, a negative weight
                },
            };
            var c = t.Clone();
            Assert.AreEqual(5, c.Entries.Count, "the null row is dropped");
            Assert.AreEqual(1, c.Entries[0].Amount, "amount 0 -> 1");
            Assert.AreEqual(BountyManager.MaxAmount, c.Entries[1].Amount, "a huge amount -> MaxAmount");
            Assert.AreEqual(BountyRewardTable.MaxWeight, c.Entries[3].Weight);
            Assert.AreEqual(0, c.Entries[4].Weight, "a negative weight -> 0");
            Assert.IsTrue(c.Entries[4].Id > 0, "a row with no valid ID gets a fresh one");
            Assert.AreEqual(5, c.Entries.Select(e => e.Id).Distinct().Count(), "every ID unique");
            Assert.IsTrue(c.NextId > c.Entries.Max(e => e.Id));
            Assert.AreEqual(3, c.Valid.Count(), "the row with no item and the row with weight 0 can't be chosen");
            Assert.IsFalse(c.Valid.Any(e => e.Wcid == 5));

            // the source is untouched: Clone is a deep copy, so sanitizing it never rewrites the store's live table
            Assert.AreEqual(6, t.Entries.Count, "the null row is still in the source");
            Assert.IsNull(t.Entries[3]);
            Assert.AreEqual(0, t.Entries[0].Amount);
            Assert.AreEqual(999999999, t.Entries[1].Amount);
            Assert.AreEqual(1, t.Entries[1].Id, "the duplicate ID is only moved in the copy");
            Assert.AreEqual(int.MaxValue, t.Entries[4].Weight);
            Assert.AreEqual((-4, -7), (t.Entries[5].Id, t.Entries[5].Weight));
            Assert.AreEqual(1, t.NextId);
            Assert.AreNotSame(t.Entries[0], c.Entries[0], "the copy's rows are its own");

            var big = new BountyRewardTable();
            for (var i = 1; i <= BountyRewardTable.MaxEntries + 5; i++)
                big.Entries.Add(new() { Id = i, Wcid = (uint)i, Amount = 1, Weight = 1 });
            Assert.AreEqual(BountyRewardTable.MaxEntries, big.Clone().Entries.Count);
            Assert.AreEqual(BountyRewardTable.MaxEntries + 5, big.Entries.Count, "the source keeps every row");
        }

        /// <summary>
        /// Table names: lower-case words, optionally ".place" for a place a bounty can count in (t11-t25 or a region); nothing
        /// that could break a slot string or a command, and no place no bounty ever reads.
        /// </summary>
        [TestMethod]
        public void RewardTable_Names()
        {
            foreach (var ok in new[] { "mystery", "mystery.t15", "mystery.t11", "mystery.t25", "mystery.vod", "mystery.t10", "big_box-2", "a",
                                       new string('a', 32) })
                Assert.IsTrue(ZoneControlManager.IsValidRewardTableName(ok), ok);
            foreach (var bad in new[] { "", null, "Mystery", "my table", "a|b", "a;b", "a.b.c", "x.", ".t15", new string('a', 33),
                                        "mystery\n", "mystery.t15\n", "mystery.abcdefghi",
                                        "mystery.t51", "mystery.t26", "mystery.t09", "mystery.atlantis", "mystery.T15" })
                Assert.IsFalse(ZoneControlManager.IsValidRewardTableName(bad), bad == null ? "null" : bad.Replace("\n", "\\n"));
        }

        /// <summary>
        /// The place's own table wins ("mystery.t15", "mystery.vod"), else the base one; a table with rows but nothing that
        /// can be chosen (weight 0, no item) doesn't count.
        /// </summary>
        [TestMethod]
        public void RewardTable_ResolvesByPlace()
        {
            static BountyRewardTable T(params uint[] wcids)
            {
                var t = new BountyRewardTable();
                foreach (var w in wcids) t.Entries.Add(new() { Id = t.NextId++, Wcid = w, Amount = 1, Weight = 1 });
                return t;
            }
            var tables = new Dictionary<string, BountyRewardTable>
            {
                ["mystery"] = T(1, 2),
                ["mystery.t15"] = T(3),
                ["mystery.vod"] = T(),   // empty: falls through to "mystery"
            };
            Assert.AreEqual("mystery.t15", ZoneControlManager.ResolveRewardTable(tables, "mystery", "t15")?.Name);
            Assert.AreEqual("mystery", ZoneControlManager.ResolveRewardTable(tables, "mystery", "t11")?.Name);
            Assert.AreEqual("mystery", ZoneControlManager.ResolveRewardTable(tables, "mystery", "vod")?.Name);
            Assert.IsNull(ZoneControlManager.ResolveRewardTable(tables, "nothing", "t15"));
            Assert.AreEqual("t15", ItemBounties.PlaceKey(Sweep("1", tier: 15)));

            // a REGION bounty looks for its region's own table: PlaceKey is the region key, never "t0"
            var vod = VodMystery("1");
            var t10 = Sweep("1", tier: 0);
            t10.Region = "t10";
            Assert.AreEqual("vod", ItemBounties.PlaceKey(vod));
            Assert.AreEqual("t10", ItemBounties.PlaceKey(t10));
            var withVod = new Dictionary<string, BountyRewardTable> { ["mystery"] = T(1, 2), ["mystery.vod"] = T(9) };
            var resolved = ZoneControlManager.ResolveRewardTable(withVod, "mystery", ItemBounties.PlaceKey(vod));
            Assert.AreEqual("mystery.vod", resolved?.Name);
            Assert.AreEqual(9u, resolved.Value.Table.Valid.Single().Wcid);
            Assert.AreEqual("mystery", ZoneControlManager.ResolveRewardTable(withVod, "mystery", ItemBounties.PlaceKey(t10))?.Name);

            // rows, but none that can be chosen: the place's table doesn't count, and a base table like it resolves to nothing
            BountyRewardTable Unchoosable() => new()
            {
                NextId = 3,
                Entries = { new() { Id = 1, Wcid = 3, Amount = 1, Weight = 0 }, new() { Id = 2, Wcid = 0, Amount = 1, Weight = 5 } },
            };
            var pulled = new Dictionary<string, BountyRewardTable> { ["mystery"] = T(1), ["mystery.t15"] = Unchoosable() };
            Assert.AreEqual("mystery", ZoneControlManager.ResolveRewardTable(pulled, "mystery", "t15")?.Name);
            Assert.IsNull(ZoneControlManager.ResolveRewardTable(new Dictionary<string, BountyRewardTable> { ["mystery"] = Unchoosable() }, "mystery", "t15"));
        }

        /// <summary>
        /// With a payable test (an item that can be made), a place table whose rows are all unpayable doesn't hide a good base
        /// table, and a base table like it resolves to nothing.
        /// </summary>
        [TestMethod]
        public void RewardTable_ResolvesPastUnpayableRows()
        {
            static BountyRewardTable T(params uint[] wcids)
            {
                var t = new BountyRewardTable();
                foreach (var w in wcids) t.Entries.Add(new() { Id = t.NextId++, Wcid = w, Amount = 1, Weight = 1 });
                return t;
            }
            static bool Payable(BountyRewardEntry e) => e.Wcid != 666;   // 666 stands for a reward that can't be made
            var tables = new Dictionary<string, BountyRewardTable> { ["mystery"] = T(1, 2), ["mystery.t15"] = T(666), ["mystery.vod"] = T(666, 9) };

            Assert.AreEqual("mystery.t15", ZoneControlManager.ResolveRewardTable(tables, "mystery", "t15")?.Name, "without the test every valid row counts");
            Assert.AreEqual("mystery", ZoneControlManager.ResolveRewardTable(tables, "mystery", "t15", Payable)?.Name, "nothing payable at t15: the base table");
            Assert.AreEqual("mystery.vod", ZoneControlManager.ResolveRewardTable(tables, "mystery", "vod", Payable)?.Name, "one payable row is enough");
            Assert.IsNull(ZoneControlManager.ResolveRewardTable(new Dictionary<string, BountyRewardTable> { ["mystery"] = T(666) }, "mystery", "t15", Payable));
        }

        /// <summary>A mystery reward's table name and the flags survive a save and a load; a slot that could never pay is dropped.</summary>
        [TestMethod]
        public void Slots_RoundTrip_Mystery()
        {
            var m = Sweep("3", tier: 15, kills: 750);
            m.RewardWcid = 0;
            m.RewardTableName = "mystery";
            m.Mystery = ItemBounties.MysteryKills | ItemBounties.MysteryReward;
            var back = ItemBounties.ParseSlots(ItemBounties.FormatSlots(new Dictionary<string, ItemBounties.Slot> { ["3"] = m }));
            Assert.IsTrue(back["3"].IsMysteryReward);
            Assert.AreEqual("mystery", back["3"].RewardTableName);
            Assert.AreEqual(3, back["3"].Mystery);
            Assert.AreEqual(750, back["3"].Kills);
            Assert.AreEqual(ItemBounties.MysteryRewardText, ItemBounties.RewardText(back["3"]));

            Assert.AreEqual(0, ItemBounties.ParseSlots("R1|15|1|0|100|0|0|1|0|x||||0").Count, "no reward wcid and not a mystery: nothing could pay");
            Assert.AreEqual(0, ItemBounties.ParseSlots("R1|15|1|0|100|0|0|1|0|x|||Bad Name|2").Count, "a mystery without a valid table name");
            Assert.AreEqual(1, ItemBounties.ParseSlots("R1|15|1|0|100|0|0|1|0|x|||mystery|2").Count);
        }

        /// <summary>
        /// A mystery bounty's description hides the count and the reward, never the place: neither end of the kill range nor
        /// the reward table's name may appear in it.
        /// </summary>
        [TestMethod]
        public void Describe_Mystery()
        {
            var t = Sweep("1", tier: 15, kills: 0);
            t.RewardWcid = 0;
            t.Mystery = ItemBounties.MysteryKills | ItemBounties.MysteryReward;
            t.RewardTableName = "secret_box";
            t.KillsMin = 300;
            t.KillsMax = 1500;
            Assert.IsTrue(ItemBounties.KillsHidden(t));

            var vod = VodMystery("1", kills: 0);
            vod.Mystery |= ItemBounties.MysteryKills;
            vod.KillsMin = 300;
            vod.KillsMax = 1500;

            InEnUs(() =>
            {
                var text = ItemBounties.Describe(t);
                StringAssert.Contains(text, "Kill a mystery number of creatures in Tier 15 or higher");
                StringAssert.Contains(text, "only in Tier 15 or higher");
                StringAssert.Contains(text, "Reward: a mystery");
                StringAssert.Contains(text, "To start it, double-click it and then click your Bounty Ledger", "how to start it");
                StringAssert.Contains(text, "click yourself instead and one is added to your pack", "and how to get a ledger");
                StringAssert.Contains(text, "You can have up to 4 bounties going at once", "the cap");
                StringAssert.DoesNotMatch(text, new Regex(@"\b(ring|bracelet)s?\b", RegexOptions.IgnoreCase), "no jewelry since the Bounty Ledger rework");
                StringAssert.DoesNotMatch(text, new Regex("300|1,?500|secret_box"), "appraisal must not reveal the range or the table");

                var region = ItemBounties.Describe(vod);
                StringAssert.Contains(region, "Kill a mystery number of creatures in Valley of Death", "the place is never hidden");
                StringAssert.DoesNotMatch(region, new Regex("300|1,?500|secret_box"));
            });
        }

        /// <summary>A visible count is stated exactly (en-US grouping), even when only the reward is a mystery.</summary>
        [TestMethod]
        public void Describe_VisibleCount()
        {
            var sweep = Sweep("1", tier: 15, kills: 1000);
            sweep.RewardWcid = 0;
            sweep.Mystery = ItemBounties.MysteryReward;
            sweep.RewardTableName = "secret_box";

            var bander = Species("2", 2, kills: 1500);
            bander.RewardWcid = 0;
            bander.Mystery = ItemBounties.MysteryReward;
            bander.RewardTableName = "secret_box";

            Assert.IsFalse(ItemBounties.KillsHidden(sweep));
            InEnUs(() =>
            {
                StringAssert.StartsWith(ItemBounties.Describe(sweep), "Kill 1,000 creatures in Tier 15 or higher.");
                StringAssert.StartsWith(ItemBounties.Describe(bander), "Kill 1,500 Banderlings in Tier 15 or higher.");
                StringAssert.DoesNotMatch(ItemBounties.Describe(sweep), new Regex("secret_box"));
            });
        }

        /// <summary>
        /// The kill count is hidden while there is none yet, AND whenever the item carries the mystery-count flag - even if
        /// its weenie also carries a fixed ItemBountyKills, which appraisal would otherwise show.
        /// </summary>
        [TestMethod]
        public void KillsHidden_FollowsTheMysteryFlag()
        {
            Assert.IsTrue(ItemBounties.KillsHidden(new ItemBounties.Slot { Kills = 0 }), "no count yet");
            Assert.IsFalse(ItemBounties.KillsHidden(new ItemBounties.Slot { Kills = 500 }), "a plain count is shown");
            Assert.IsFalse(ItemBounties.KillsHidden(new ItemBounties.Slot { Kills = 500, Mystery = ItemBounties.MysteryReward }), "a mystery reward hides only the reward");
            Assert.IsTrue(ItemBounties.KillsHidden(new ItemBounties.Slot { Kills = 500, Mystery = ItemBounties.MysteryKills }),
                "the mystery-count flag hides a count the item carries too");
        }

        /// <summary>A bounty with no weight of its own can drop once Zone Control gives it one (bountyweight); its entry keeps weight 0 until then.</summary>
        [TestMethod]
        public void EntryFor_ZoneControlWeight()
        {
            var w = BountyWeenie(99985021, (PropertyInt.ItemBountyRewardWcid, 987014), (PropertyInt.ItemBountyKillsMin, 300));
            Assert.IsNull(ItemBounties.EntryFor(w), "no weight of its own and no override: quest / NPC only");
            var e = ItemBounties.EntryFor(w, overridden: true);
            Assert.IsTrue(e.HasValue);
            Assert.AreEqual(0, e.Value.Weight, "the entry keeps the weenie's own weight; the override is applied at each roll");
            Assert.AreEqual(0, ItemBounties.Eligible(new[] { e.Value }, 15).Count, "weight 0 never drops");
            Assert.AreEqual(1, ItemBounties.Eligible(new[] { e.Value with { Weight = 25 } }, 15).Count);
        }

        /// <summary>A mystery bounty naming a table can drop; one naming nothing usable can't.</summary>
        [TestMethod]
        public void EntryFor_MysteryTable()
        {
            var w = BountyWeenie(99985020, (PropertyInt.ItemBountyDropWeight, 10), (PropertyInt.ItemBountyKillsMin, 300),
                (PropertyInt.ItemBountyKillsMax, 1500), (PropertyInt.ItemBountyMystery, 3));
            w.PropertiesString[PropertyString.ItemBountyRewardTable] = "mystery";
            Assert.IsTrue(ItemBounties.EntryFor(w).HasValue);

            w.PropertiesString[PropertyString.ItemBountyRewardTable] = "Not A Name";
            Assert.IsNull(ItemBounties.EntryFor(w), "a mystery reward needs a valid table name");
        }

        // -- the Bounty Tracker's wire format (ItemBountyDisplay / BOUNTYDATA, parsed by position) --

        /// <summary>
        /// The fields in one slot entry for each wire version (DataVersion). The tracker parses by position, so a field added
        /// or moved needs a new version - and a new row here; a field added without a bump fails the 16-field check below.
        /// v3 (the Bounty Ledger rework) kept the 16 fields and changed the slot keys: R1, R2, B1, B2 became 1-4.
        /// </summary>
        private static readonly Dictionary<string, int> TrackerFieldsByVersion = new() { ["v2"] = 16, ["v3"] = 16 };

        /// <summary>The format version is one the tracker knows, and an empty slot on the wire.</summary>
        [TestMethod]
        public void TrackerWire_VersionAndEmptySlot()
        {
            Assert.IsTrue(TrackerFieldsByVersion.ContainsKey(ItemBounties.DataVersion), $"unknown wire version {ItemBounties.DataVersion}: add its field count");
            Assert.AreEqual("v3", ItemBounties.DataVersion, "the slot keys changed with the rework: the tracker must see a new version");
            Assert.AreEqual("4|empty", ItemBounties.DisplayEntry("4", null));
            Assert.AreEqual("1|empty", ItemBounties.DisplayEntry("1", null));
        }

        /// <summary>
        /// A region mystery slot on the wire: exactly 16 fields in their fixed order, culture-invariant numbers, '|' ';' and a
        /// newline in the name made harmless, and no reward item looked up or reward table named.
        /// </summary>
        [TestMethod]
        public void TrackerWire_MysteryRegionSlot()
        {
            var s = VodMystery("2");
            s.Name = "A|B;C\nD";

            InCulture("de-DE", () =>   // a decimal comma here must not reach the wire
            {
                var entry = ItemBounties.DisplayEntry("2", s);
                Assert.IsFalse(entry.Contains(';'), "';' separates the slots");
                Assert.IsFalse(entry.Contains('\n'), "one line");
                StringAssert.DoesNotMatch(entry, new Regex("secret_box"), "the mystery table is never on the wire");

                var f = entry.Split('|');
                Assert.AreEqual(TrackerFieldsByVersion[ItemBounties.DataVersion], f.Length, entry);
                Assert.AreEqual(16, f.Length, "the v2 / v3 layout below");
                Assert.AreEqual("2", f[0], "key");
                Assert.AreEqual("0", f[1], "tier: 0 for a region bounty");
                Assert.AreEqual("1", f[2], "kind");
                Assert.AreEqual("12.5", f[3], "progress, invariant");
                Assert.AreEqual("1500", f[4], "kills, no grouping");
                Assert.AreEqual("", f[5], "target name: none for a Sweep");
                Assert.AreEqual("0", f[6], "reward wcid: none yet");
                Assert.AreEqual("1", f[7], "amount");
                Assert.AreEqual("0", f[8], "icon: the tracker draws its own mark");
                Assert.AreEqual("0", f[9], "overlay");
                Assert.AreEqual("0", f[10], "underlay");
                Assert.AreEqual("A/B,C D", f[11], "bounty name, cleaned");
                Assert.AreEqual(ItemBounties.MysteryRewardText, f[12], "reward name");
                Assert.IsFalse(string.IsNullOrEmpty(f[13]), "reward use text");
                Assert.AreEqual("VoD", f[14], "place short");
                Assert.AreEqual("Valley of Death", f[15], "place name");
            });
        }

        /// <summary>The whole display value: the version and the slots that exist, then one entry per slot, ';' only between them.</summary>
        [TestMethod]
        public void TrackerWire_BuildDisplay()
        {
            // item_bounty_max_active at its default (4), a ledger that hasn't grown: slots #1-#4 exist
            var v = ItemBounties.DataVersion;
            var cap = ItemBounties.MaxActiveNow;
            Assert.AreEqual($"{v}|1,2,3,4;1|empty;2|empty;3|empty;4|empty",
                ItemBounties.BuildDisplay(new Dictionary<string, ItemBounties.Slot>(), cap));

            // a ledger grown one slot (item_bounty_ledger_growth): #5 exists too - the same v3, readers take the slots from the header
            Assert.AreEqual($"{v}|1,2,3,4,5;1|empty;2|empty;3|empty;4|empty;5|empty",
                ItemBounties.BuildDisplay(new Dictionary<string, ItemBounties.Slot>(), ItemBounties.MaxActive(4, 1)));
            var ten = ItemBounties.BuildDisplay(new Dictionary<string, ItemBounties.Slot> { ["10"] = VodMystery("10") }, ItemBounties.MaxSlots).Split(';');
            Assert.AreEqual($"{v}|1,2,3,4,5,6,7,8,9,10", ten[0], "fully grown: #1-#10, in number order");
            Assert.AreEqual(11, ten.Length);
            StringAssert.StartsWith(ten[10], "10|0|");

            var s = VodMystery("3");
            s.Name = "x;y|z";
            var parts = ItemBounties.BuildDisplay(new Dictionary<string, ItemBounties.Slot> { ["3"] = s }, cap).Split(';');
            Assert.AreEqual(5, parts.Length, "the header and four slots, whatever the name holds");
            Assert.AreEqual($"{v}|1,2,3,4", parts[0]);
            Assert.AreEqual("1|empty", parts[1]);
            Assert.AreEqual("2|empty", parts[2]);
            Assert.AreEqual(16, parts[3].Split('|').Length);
            StringAssert.StartsWith(parts[3], "3|0|");
            Assert.AreEqual("4|empty", parts[4]);

            // a bounty in a slot above the cap (the cap was lowered after it started) is still on the wire, after #1-#4
            var high = ItemBounties.BuildDisplay(new Dictionary<string, ItemBounties.Slot> { ["6"] = VodMystery("6") }, cap).Split(';');
            Assert.AreEqual($"{v}|1,2,3,4,6", high[0]);
            Assert.AreEqual(6, high.Length);
            StringAssert.StartsWith(high[5], "6|0|");
        }

        /// <summary>The /bounty line for an empty slot and for a mystery slot: the count (en-US grouping), the place, never the table.</summary>
        [TestMethod]
        public void SlotLine_EmptyAndMystery()
        {
            Assert.AreEqual("#2: empty", ItemBounties.SlotLine("2", null));
            InEnUs(() => Assert.AreEqual("#1: 12.5 of 1,500 kills in VoD -> Mystery reward", ItemBounties.SlotLine("1", VodMystery("1"))));
        }

        /// <summary>The task a first double-click shows: the count and the place, or that the count stays a mystery until it starts.</summary>
        [TestMethod]
        public void TaskText_Words()
        {
            InEnUs(() =>
            {
                Assert.AreEqual("kill 1,000 creatures in Tier 15 or higher", ItemBounties.TaskText(Sweep("1")));
                Assert.AreEqual("kill 300 Banderlings in Tier 15 or higher", ItemBounties.TaskText(Species("2", 2)));

                var hidden = VodMystery("3");
                hidden.Mystery |= ItemBounties.MysteryKills;
                Assert.AreEqual("kill a mystery number of creatures in Valley of Death (revealed when it starts)", ItemBounties.TaskText(hidden));
            });
        }

        // -- the bounty ITEM: its terms, and what happens when one is made (a DB-free GenericObject) --

        /// <summary>A tier bounty's terms come off the item as authored: tier, kind (Sweep when unset), count, reward and amount.</summary>
        [TestMethod]
        public void TermsOf_ReadsATierBounty()
        {
            var item = MakeItem(BountyWeenie(99985101, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, 1000),
                (PropertyInt.ItemBountyRewardWcid, 78780315), (PropertyInt.ItemBountyRewardAmount, 3)));
            var t = ItemBounties.TermsOf(item);
            Assert.IsNotNull(t);
            Assert.AreEqual(15, t.Tier);
            Assert.AreEqual(ItemBounties.KindSweep, t.Kind, "no kind = Sweep");
            Assert.AreEqual(1000, t.Kills);
            Assert.AreEqual(78780315u, t.RewardWcid);
            Assert.AreEqual(3, t.RewardAmount);
            Assert.AreEqual("Test Bounty", t.Name);
            Assert.AreEqual(99985101u, t.BountyWcid);
            Assert.IsFalse(t.IsRegion);
            Assert.IsFalse(t.IsMysteryReward);

            item.SetProperty(PropertyInt.ItemBountyRewardAmount, 0);
            Assert.AreEqual(1, ItemBounties.TermsOf(item).RewardAmount, "amount 0 -> 1");
            item.SetProperty(PropertyInt.ItemBountyRewardAmount, int.MaxValue);
            Assert.AreEqual(BountyManager.MaxAmount, ItemBounties.TermsOf(item).RewardAmount, "never past MaxAmount");

            Assert.IsNull(ItemBounties.TermsOf(null));
        }

        /// <summary>The place: a tier 11-25, or a known region - which overrides any tier - else the item isn't a valid bounty.</summary>
        [TestMethod]
        public void TermsOf_TierOrKnownRegion()
        {
            GenericObject At(params (PropertyInt Prop, int Value)[] place)
                => MakeItem(BountyWeenie(99985102, place.Concat(new[] { (PropertyInt.ItemBountyKills, 500), (PropertyInt.ItemBountyRewardWcid, 78780315) }).ToArray()));

            Assert.IsNotNull(ItemBounties.TermsOf(At((PropertyInt.ItemBountyTier, 11))));
            Assert.IsNotNull(ItemBounties.TermsOf(At((PropertyInt.ItemBountyTier, 25))));
            Assert.IsNull(ItemBounties.TermsOf(At((PropertyInt.ItemBountyTier, 10))), "below T11 a bounty needs a region");
            Assert.IsNull(ItemBounties.TermsOf(At((PropertyInt.ItemBountyTier, 26))));
            Assert.IsNull(ItemBounties.TermsOf(At()), "no tier and no region");

            var vod = At((PropertyInt.ItemBountyTier, 15));
            vod.SetProperty(PropertyString.ItemBountyRegion, " VoD ");
            var t = ItemBounties.TermsOf(vod);
            Assert.IsNotNull(t);
            Assert.AreEqual("vod", t.Region, "trimmed and lower case");
            Assert.AreEqual(0, t.Tier, "the region overrides the tier");
            Assert.IsTrue(t.IsRegion);

            var t10 = At();
            t10.SetProperty(PropertyString.ItemBountyRegion, "T10");
            Assert.AreEqual("t10", ItemBounties.TermsOf(t10)?.Region, "a region needs no tier");

            var nowhere = At((PropertyInt.ItemBountyTier, 15));
            nowhere.SetProperty(PropertyString.ItemBountyRegion, "atlantis");
            Assert.IsNull(ItemBounties.TermsOf(nowhere), "an unknown region is broken terms, never its tier instead");
        }

        /// <summary>The count: at most MaxKills; none at all is not a bounty; a mystery count may be just a range, still unrolled.</summary>
        [TestMethod]
        public void TermsOf_KillCount()
        {
            GenericObject With(params (PropertyInt Prop, int Value)[] kills)
                => MakeItem(BountyWeenie(99985103, kills.Concat(new[] { (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyRewardWcid, 78780315) }).ToArray()));

            Assert.AreEqual(BountyManager.MaxKills, ItemBounties.TermsOf(With((PropertyInt.ItemBountyKills, BountyManager.MaxKills)))?.Kills);
            Assert.IsNull(ItemBounties.TermsOf(With((PropertyInt.ItemBountyKills, BountyManager.MaxKills + 1))), "above MaxKills is refused");
            Assert.IsNull(ItemBounties.TermsOf(With()), "no count");
            Assert.IsNull(ItemBounties.TermsOf(With((PropertyInt.ItemBountyKills, 0))), "a count of 0");

            var mystery = ItemBounties.TermsOf(With((PropertyInt.ItemBountyMystery, ItemBounties.MysteryKills),
                (PropertyInt.ItemBountyKillsMin, 300), (PropertyInt.ItemBountyKillsMax, 1500)));
            Assert.IsNotNull(mystery, "a mystery count is rolled at apply: the range is enough");
            Assert.AreEqual(0, mystery.Kills);
            Assert.AreEqual((300, 1500), (mystery.KillsMin, mystery.KillsMax));
            Assert.IsTrue(ItemBounties.KillsHidden(mystery));
        }

        /// <summary>A mystery reward: the fixed WCID is ignored (0), the named table is read trimmed and lower case, and it must be valid.</summary>
        [TestMethod]
        public void TermsOf_MysteryReward()
        {
            GenericObject Mystery(string table)
            {
                var item = MakeItem(BountyWeenie(99985104, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, 500),
                    (PropertyInt.ItemBountyRewardWcid, 78780315), (PropertyInt.ItemBountyMystery, ItemBounties.MysteryReward)));
                if (table != null) item.SetProperty(PropertyString.ItemBountyRewardTable, table);
                return item;
            }

            var t = ItemBounties.TermsOf(Mystery(" Mystery "));
            Assert.IsNotNull(t);
            Assert.IsTrue(t.IsMysteryReward);
            Assert.AreEqual(0u, t.RewardWcid, "a mystery never pays the weenie's fixed reward");
            Assert.AreEqual("mystery", t.RewardTableName);
            Assert.AreEqual(ItemBounties.MysteryRewardText, ItemBounties.RewardText(t));

            Assert.IsNull(ItemBounties.TermsOf(Mystery(null)), "a mystery reward must name its table");
            Assert.IsNull(ItemBounties.TermsOf(Mystery("a|b")), "a name that would break the slot string");
            Assert.IsNull(ItemBounties.TermsOf(MakeItem(BountyWeenie(99985104, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, 500)))),
                "no reward at all");
        }

        /// <summary>A Species bounty needs its creature type; its name is the authored one, else made from the type; other kinds are refused.</summary>
        [TestMethod]
        public void TermsOf_SpeciesRules()
        {
            GenericObject Kind(int kind, int target)
                => MakeItem(BountyWeenie(99985105, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, 300),
                    (PropertyInt.ItemBountyRewardWcid, 78780315), (PropertyInt.ItemBountyKind, kind), (PropertyInt.ItemBountyTarget, target)));

            var named = Kind(ItemBounties.KindSpecies, (int)CreatureType.Banderling);
            named.SetProperty(PropertyString.ItemBountyTargetName, "Banderling Raiders");
            var t = ItemBounties.TermsOf(named);
            Assert.AreEqual(ItemBounties.KindSpecies, t.Kind);
            Assert.AreEqual((uint)CreatureType.Banderling, t.Target);
            Assert.AreEqual("Banderling Raiders", t.TargetName);

            var unnamed = ItemBounties.TermsOf(Kind(ItemBounties.KindSpecies, (int)CreatureType.Banderling));
            StringAssert.StartsWith(unnamed.TargetName, "Banderling", "no authored name: one made from the creature type");

            Assert.IsNull(ItemBounties.TermsOf(Kind(ItemBounties.KindSpecies, 0)), "a Species bounty with no target");
            Assert.IsNull(ItemBounties.TermsOf(Kind(3, 2)), "an unknown kind");
            Assert.IsNull(ItemBounties.TermsOf(Kind(0, 0)), "kind 0");
            Assert.AreEqual("", ItemBounties.TermsOf(Kind(ItemBounties.KindSweep, 0)).TargetName, "a Sweep names no target");
        }

        /// <summary>An item is routed to the bounty hook only when it carries a count or a range above 0.</summary>
        [TestMethod]
        public void IsBountyItem_NeedsACountOrRange()
        {
            Assert.IsFalse(ItemBounties.IsBountyItem(null));
            Assert.IsFalse(ItemBounties.IsBountyItem(MakeItem(BountyWeenie(99985106))), "an ordinary item");
            Assert.IsTrue(ItemBounties.IsBountyItem(MakeItem(BountyWeenie(99985106, (PropertyInt.ItemBountyKills, 500)))));
            Assert.IsTrue(ItemBounties.IsBountyItem(MakeItem(BountyWeenie(99985106, (PropertyInt.ItemBountyKillsMin, 300)))), "a mystery range still to roll");
            Assert.IsTrue(ItemBounties.IsBountyItem(MakeItem(BountyWeenie(99985106, (PropertyInt.ItemBountyKillsMax, 1500)))));
            Assert.IsFalse(ItemBounties.IsBountyItem(MakeItem(BountyWeenie(99985106, (PropertyInt.ItemBountyKills, 0), (PropertyInt.ItemBountyKillsMin, 0)))),
                "0 is unset");
        }

        /// <summary>
        /// MYSTERY rule: a mystery count is never stamped on the item when it is made (appraisal and trade would show it); the
        /// description says it is a mystery and names neither end of the range nor the reward table.
        /// </summary>
        [TestMethod]
        public void OnNewItem_MysteryCountIsNeverStamped()
        {
            var w = BountyWeenie(99985107, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKillsMin, 300),
                (PropertyInt.ItemBountyKillsMax, 1500), (PropertyInt.ItemBountyMystery, ItemBounties.MysteryKills | ItemBounties.MysteryReward));
            w.PropertiesString[PropertyString.ItemBountyRewardTable] = "secret_box";

            InEnUs(() =>
            {
                for (var i = 0; i < 20; i++)
                {
                    var item = MakeItem(w);
                    ItemBounties.OnNewItem(item);
                    Assert.IsNull(item.GetProperty(PropertyInt.ItemBountyKills), "the count is rolled when the bounty starts, never at creation");
                    Assert.IsTrue(ItemBounties.IsBountyItem(item), "still routed to the bounty hook by its range");
                    var desc = item.GetProperty(PropertyString.LongDesc);
                    Assert.IsNotNull(desc, "a valid mystery bounty still gets its description");
                    StringAssert.Contains(desc, "mystery number");
                    StringAssert.Contains(desc, "Tier 15");
                    StringAssert.DoesNotMatch(desc, new Regex("300|1,?500|secret_box"));
                }
            });
        }

        /// <summary>A bounty made from a range gets its count rolled once at creation - in the range, a round number - and its description states it.</summary>
        [TestMethod]
        public void OnNewItem_RollsACountInTheRange()
        {
            // the reward is a mystery so the description needs no reward name (no DB)
            var w = BountyWeenie(99985108, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKillsMin, 1000),
                (PropertyInt.ItemBountyKillsMax, 2000), (PropertyInt.ItemBountyMystery, ItemBounties.MysteryReward));
            w.PropertiesString[PropertyString.ItemBountyRewardTable] = "secret_box";

            InEnUs(() =>
            {
                for (var i = 0; i < 30; i++)
                {
                    var item = MakeItem(w);
                    ItemBounties.OnNewItem(item);
                    var kills = item.GetProperty(PropertyInt.ItemBountyKills);
                    Assert.IsTrue(kills.HasValue, "rolled at creation");
                    Assert.IsTrue(kills >= 1000 && kills <= 2000, $"{kills} outside 1,000-2,000");
                    Assert.AreEqual(0, kills.Value % 50, $"{kills} is not a round 50");
                    var desc = item.GetProperty(PropertyString.LongDesc);
                    StringAssert.StartsWith(desc, $"Kill {kills.Value.ToString("N0", CultureInfo.GetCultureInfo("en-US"))} creatures in Tier 15 or higher.");
                    StringAssert.DoesNotMatch(desc, new Regex("secret_box"));
                }
            });

            var plain = MakeItem(BountyWeenie(99985109));
            ItemBounties.OnNewItem(plain);
            Assert.IsNull(plain.GetProperty(PropertyString.LongDesc), "an item that isn't a bounty is left alone");
            Assert.IsNull(plain.GetProperty(PropertyInt.ItemBountyKills));
            Assert.IsNull(plain.ItemUseable, "nor given a bounty's use");
        }

        /// <summary>
        /// Bounty Ledger rework: whatever the weenie carries - the old use-on-a-ring targeted jewelry only - a new bounty is
        /// used ON something (the source in the pack; the target the player or an item in the pack), and may target the
        /// ledger (a book), the player (who gets a ledger if they have none) and jewelry (the old habit). A mystery count
        /// still rolls only when it starts.
        /// </summary>
        [TestMethod]
        public void OnNewItem_MakesItUsableOnTheLedger()
        {
            var w = BountyWeenie(99985111, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, 500),
                (PropertyInt.ItemUseable, (int)Usable.SourceContainedTargetContained), (PropertyInt.TargetType, (int)ItemType.Jewelry),
                (PropertyInt.ItemBountyMystery, ItemBounties.MysteryReward));
            w.PropertiesString[PropertyString.ItemBountyRewardTable] = "secret_box";
            var item = MakeItem(w);
            Assert.AreEqual(ItemType.Jewelry, item.TargetType, "as authored for the rings");
            ItemBounties.OnNewItem(item, w);
            Assert.AreEqual(Usable.SourceContainedTargetSelfOrContained, item.ItemUseable);
            Assert.AreEqual(ItemType.Writable | ItemType.Creature | ItemType.Jewelry, item.TargetType);
            Assert.AreEqual(500, item.GetProperty(PropertyInt.ItemBountyKills), "the terms are untouched");
            Assert.IsFalse(ItemBounties.MakeUsable(item), "already right: nothing to change (login reports only real changes)");

            var mystery = BountyWeenie(99985115, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKillsMin, 300), (PropertyInt.ItemBountyKillsMax, 900),
                (PropertyInt.ItemBountyMystery, ItemBounties.MysteryKills | ItemBounties.MysteryReward));
            mystery.PropertiesString[PropertyString.ItemBountyRewardTable] = "secret_box";
            var hidden = MakeItem(mystery);
            ItemBounties.OnNewItem(hidden, mystery);
            Assert.AreEqual(Usable.SourceContainedTargetSelfOrContained, hidden.ItemUseable, "a mystery count bounty too");
            Assert.IsNull(hidden.GetProperty(PropertyInt.ItemBountyKills), "its count still rolls only when it starts");
        }

        /// <summary>
        /// Appraisal shows a bounty's description from its terms as they are now - so a bounty made before the rework, whose
        /// stored text says to use it on a ring or bracelet, reads how to start it now - without writing the item; anything
        /// else (and a bounty whose terms aren't complete yet) keeps its own text.
        /// </summary>
        [TestMethod]
        public void DescribeItem_CurrentWordsForOldItems()
        {
            var w = BountyWeenie(99985112, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, 1000), (PropertyInt.ItemBountyMystery, ItemBounties.MysteryReward));
            w.PropertiesString[PropertyString.ItemBountyRewardTable] = "secret_box";
            var old = MakeItem(w);
            const string oldText = "Kill 1,000 creatures in Tier 15. Use it on a ring or bracelet you have to start it; /bounty shows your slots.";
            old.SetProperty(PropertyString.LongDesc, oldText);

            InEnUs(() =>
            {
                var text = ItemBounties.DescribeItem(old);
                StringAssert.StartsWith(text, "Kill 1,000 creatures in Tier 15 or higher.");
                StringAssert.Contains(text, "double-click it and then click your Bounty Ledger");
                Assert.AreEqual(text, ItemBounties.AppraisalText(old, null), "appraisal shows a bounty's own terms, for anyone");
                StringAssert.DoesNotMatch(text, new Regex(@"\b(ring|bracelet)s?\b", RegexOptions.IgnoreCase));
            });
            Assert.AreEqual(oldText, old.GetProperty(PropertyString.LongDesc), "display only: the item is never written");

            Assert.IsNull(ItemBounties.DescribeItem(null));
            Assert.IsNull(ItemBounties.DescribeItem(MakeItem(BountyWeenie(99985113))), "not a bounty");
            var untiered = MakeItem(BountyWeenie(99985114, (PropertyInt.ItemBountyKills, 500), (PropertyInt.ItemBountyRewardWcid, 78780315)));
            Assert.IsNull(ItemBounties.DescribeItem(untiered), "takes its tier from the kill it drops from: no complete terms yet");
        }

        /// <summary>A KillsMin / Max row left at 0 counts as unset, as everywhere else: it never rolls a fixed count down to 1 or widens it.</summary>
        [TestMethod]
        public void OnNewItem_ZeroRangeEndIsUnset()
        {
            GenericObject Made(params (PropertyInt Prop, int Value)[] kills)
            {
                var w = BountyWeenie(99985110, kills.Concat(new[] { (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyMystery, ItemBounties.MysteryReward) }).ToArray());
                w.PropertiesString[PropertyString.ItemBountyRewardTable] = "secret_box";
                var item = MakeItem(w);
                ItemBounties.OnNewItem(item);
                return item;
            }

            for (var i = 0; i < 20; i++)
            {
                Assert.AreEqual(500, Made((PropertyInt.ItemBountyKills, 500), (PropertyInt.ItemBountyKillsMin, 0), (PropertyInt.ItemBountyKillsMax, 0))
                    .GetProperty(PropertyInt.ItemBountyKills), "a fixed count with empty range rows stays as authored");
                Assert.AreEqual(500, Made((PropertyInt.ItemBountyKillsMin, 500), (PropertyInt.ItemBountyKillsMax, 0))
                    .GetProperty(PropertyInt.ItemBountyKills), "a missing top end takes the bottom one: never 1-500");
            }
        }

        // -- stacks of 1,000 (owner 2026-12-04) --

        /// <summary>The weenie made into an item the way the server makes one (WorldObjectFactory.CreateWorldObject), no DB.</summary>
        private static WorldObject Factory(Weenie w) => ACE.Server.Factories.WorldObjectFactory.CreateWorldObject(w, new ObjectGuid(nextGuid++));

        /// <summary>A complete tier bounty made by the factory: <paramref name="kills"/> kills in <paramref name="tier"/>.</summary>
        private static WorldObject StackBounty(uint wcid, int kills = 500, int tier = 15)
            => Factory(BountyWeenie(wcid, (PropertyInt.ItemBountyTier, tier), (PropertyInt.ItemBountyKills, kills), (PropertyInt.ItemBountyRewardWcid, 78780315)));

        /// <summary>
        /// Every bounty is made as a stack of 1,000: a Generic bounty weenie, which ACE can't split or merge, as a Stackable; a
        /// CraftTool one - every bounty weenie on live (2026-12-05) - or a Gem one as its own class; and one loaded from the
        /// database the same way, its saved limit of 1 raised, so the bounties already out there stack too. A kill range still
        /// to roll is a bounty as well. A weenie that allows more keeps it; a bounty with a Unique carry limit keeps its weenie's
        /// stack size; anything else is made as before.
        /// </summary>
        [TestMethod]
        public void Stacks_EveryBountyIsAStackOf1000()
        {
            Assert.AreEqual(1000, ItemBounties.MaxStack);

            var bounty = StackBounty(99985120);
            Assert.IsInstanceOfType<Stackable>(bounty);
            Assert.AreEqual((ushort)ItemBounties.MaxStack, bounty.MaxStackSize);
            Assert.AreEqual(1, bounty.StackSize);

            var ranged = Factory(BountyWeenie(99985121, (PropertyInt.ItemBountyKillsMin, 300), (PropertyInt.ItemBountyKillsMax, 900)));
            Assert.IsInstanceOfType<Stackable>(ranged);
            Assert.AreEqual((ushort)ItemBounties.MaxStack, ranged.MaxStackSize, "a kill range still to roll");

            var plain = Factory(BountyWeenie(99985122));
            Assert.IsInstanceOfType<GenericObject>(plain);   // not a bounty: made as before
            Assert.IsNull(plain.MaxStackSize);
            Assert.IsFalse(ItemBounties.StacksAsBounty(BountyWeenie(99985122)));

            // saved as a plain Generic item before 2026-12-04: loads from the database as a stack too
            var saved = ACE.Entity.Adapter.WeenieConverter.ConvertToBiota(
                BountyWeenie(99985123, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, 500)), nextGuid++);
            Assert.AreEqual(WeenieType.Generic, saved.WeenieType);
            var loaded = ACE.Server.Factories.WorldObjectFactory.CreateWorldObject(saved);
            Assert.IsInstanceOfType<Stackable>(loaded);
            Assert.AreEqual((ushort)ItemBounties.MaxStack, loaded.MaxStackSize);
            Assert.AreEqual(500, loaded.GetProperty(PropertyInt.ItemBountyKills), "its terms as saved");

            // a bounty of another weenie type keeps its class
            var book = BountyWeenie(99985124, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, 500));
            book.WeenieType = WeenieType.Book;
            Assert.IsTrue(ItemBounties.IsBountyWeenie(book));
            Assert.IsFalse(ItemBounties.StacksAsBounty(book));
            Assert.IsFalse(ItemBounties.IsBountyWeenie(null));
            Assert.IsFalse(ItemBounties.IsBountyWeenie(BountyWeenie(99985124, (PropertyInt.ItemBountyKills, 0), (PropertyInt.ItemBountyKillsMin, 0))),
                "a count or range of 0 is unset, as for an item");

            // a weenie type whose class already is a Stackable keeps its class: every bounty weenie on live is a CraftTool
            // (2026-12-05), and they all stayed stacks of 1 while only Generic ones were made as stacks
            var craft = BountyWeenie(99985138, (PropertyInt.ItemBountyKillsMin, 2000), (PropertyInt.ItemBountyKillsMax, 2000));
            craft.WeenieType = WeenieType.CraftTool;
            Assert.IsTrue(ItemBounties.StacksAsBounty(craft));
            Assert.IsTrue(ItemBounties.StacksToMax(craft));
            var crafted = Factory(craft);
            Assert.IsInstanceOfType<CraftTool>(crafted);
            Assert.AreEqual((ushort)ItemBounties.MaxStack, crafted.MaxStackSize);
            Assert.AreEqual(1, crafted.StackSize);

            var gem = BountyWeenie(99985139, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, 500));
            gem.WeenieType = WeenieType.Gem;
            Assert.IsTrue(ItemBounties.StacksAsBounty(gem));
            var gemStack = Factory(gem);
            Assert.IsInstanceOfType<Gem>(gemStack);
            Assert.AreEqual((ushort)ItemBounties.MaxStack, gemStack.MaxStackSize);

            // a CraftTool bounty saved before this, its limit of 1 saved with it, loads as a stack of 1,000
            var oldCraft = BountyWeenie(99985140, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, 2000),
                (PropertyInt.StackSize, 1), (PropertyInt.MaxStackSize, 1));
            oldCraft.WeenieType = WeenieType.CraftTool;
            var savedCraft = ACE.Entity.Adapter.WeenieConverter.ConvertToBiota(oldCraft, nextGuid++);
            Assert.AreEqual(WeenieType.CraftTool, savedCraft.WeenieType);
            var loadedCraft = ACE.Server.Factories.WorldObjectFactory.CreateWorldObject(savedCraft);
            Assert.IsInstanceOfType<CraftTool>(loadedCraft);
            Assert.AreEqual((ushort)ItemBounties.MaxStack, loadedCraft.MaxStackSize, "raised from the 1 it was saved with");
            Assert.AreEqual(2000, loadedCraft.GetProperty(PropertyInt.ItemBountyKills), "its terms as saved");

            // a CraftTool that isn't a bounty is made as before
            var tool = BountyWeenie(99985141);
            tool.WeenieType = WeenieType.CraftTool;
            Assert.IsFalse(ItemBounties.StacksAsBounty(tool));
            var plainTool = Factory(tool);
            Assert.IsInstanceOfType<CraftTool>(plainTool);
            Assert.AreEqual((ushort)1, plainTool.MaxStackSize, "not a bounty: its own limit");

            // at least 1,000: a Stackable bounty weenie that allows less is raised, one that allows more keeps it - so all its
            // stacks share one limit, and a split off a big stack is never above its own limit (it can still be used one at a
            // time); a Stackable that isn't a bounty keeps its own
            var small = BountyWeenie(99985136, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, 500), (PropertyInt.MaxStackSize, 50));
            small.WeenieType = WeenieType.Stackable;
            Assert.AreEqual((ushort)ItemBounties.MaxStack, Factory(small).MaxStackSize, "raised to 1,000");

            var big = BountyWeenie(99985132, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, 500), (PropertyInt.MaxStackSize, 5000));
            big.WeenieType = WeenieType.Stackable;
            var bigStack = Factory(big);
            Assert.IsInstanceOfType<Stackable>(bigStack);
            Assert.AreEqual((ushort)5000, bigStack.MaxStackSize, "a weenie that allows more keeps it");
            bigStack.SetStackSize(2000);
            var bigSplit = Factory(big);
            ItemBounties.CopyTerms(bigStack, bigSplit);
            bigSplit.SetStackSize(1500);
            Assert.AreEqual((ushort)5000, bigSplit.MaxStackSize);
            Assert.IsTrue(bigSplit.StackSize <= bigSplit.MaxStackSize, "1,500 split off 2,000: within its own limit");

            // a Unique carry limit: the weenie's stack size, so every pickup meets the carry-limit check a merge would skip
            var unique = BountyWeenie(99985137, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, 500), (PropertyInt.Unique, 1));
            Assert.IsTrue(ItemBounties.StacksAsBounty(unique));
            Assert.IsFalse(ItemBounties.StacksToMax(unique));
            Assert.AreEqual((ushort)1, Factory(unique).MaxStackSize);
            Assert.IsTrue(ItemBounties.StacksToMax(BountyWeenie(99985120, (PropertyInt.ItemBountyKills, 500))));
            Assert.IsFalse(ItemBounties.StacksToMax(book), "another weenie type");

            var arrows = BountyWeenie(99985133, (PropertyInt.MaxStackSize, 50));
            arrows.WeenieType = WeenieType.Stackable;
            var notBounty = Factory(arrows);
            Assert.IsInstanceOfType<Stackable>(notBounty);
            Assert.AreEqual((ushort)50, notBounty.MaxStackSize);
            ItemBounties.MakeStackable(notBounty);
            Assert.AreEqual((ushort)50, notBounty.MaxStackSize, "not a bounty: left as it is");
        }

        /// <summary>
        /// Bounties share a stack only with the very same terms: a merge keeps the target's, so another kill count, tier, place,
        /// reward or name never joins - a hard bounty merged into an easy stack would become easy. The description doesn't
        /// count (appraisal writes it from the terms), and anything that isn't a bounty is not this rule's business.
        /// </summary>
        [TestMethod]
        public void Stacks_OnlyTheSameTerms()
        {
            Assert.IsTrue(ItemBounties.StacksMatch(StackBounty(99985125), StackBounty(99985125)));
            Assert.IsFalse(ItemBounties.StacksMatch(StackBounty(99985125), StackBounty(99985125, kills: 450)), "another kill count");
            Assert.IsFalse(ItemBounties.StacksMatch(StackBounty(99985125), StackBounty(99985125, tier: 16)), "another tier");
            Assert.IsFalse(ItemBounties.StacksMatch(StackBounty(99985125), StackBounty(99985126)), "another bounty weenie");

            var amount = StackBounty(99985125);
            amount.SetProperty(PropertyInt.ItemBountyRewardAmount, 2);
            Assert.IsFalse(ItemBounties.StacksMatch(StackBounty(99985125), amount), "another reward amount");

            var vod = StackBounty(99985125);
            vod.SetProperty(PropertyString.ItemBountyRegion, "vod");
            Assert.IsFalse(ItemBounties.StacksMatch(StackBounty(99985125), vod), "another place");

            var renamed = StackBounty(99985125);
            renamed.Name = "Old Bounty";
            Assert.IsFalse(ItemBounties.StacksMatch(StackBounty(99985125), renamed), "a stack shows one name");

            var described = StackBounty(99985125);
            described.SetProperty(PropertyString.LongDesc, "Use it on a ring or bracelet.");
            Assert.IsTrue(ItemBounties.StacksMatch(StackBounty(99985125), described), "the description is written from the terms");

            WorldObject Mystery(int min, int max) => Factory(BountyWeenie(99985127, (PropertyInt.ItemBountyTier, 15),
                (PropertyInt.ItemBountyKillsMin, min), (PropertyInt.ItemBountyKillsMax, max), (PropertyInt.ItemBountyMystery, ItemBounties.MysteryKills),
                (PropertyInt.ItemBountyRewardWcid, 78780315)));
            Assert.IsTrue(ItemBounties.StacksMatch(Mystery(300, 900), Mystery(300, 900)), "mystery counts not rolled yet: all alike");
            Assert.IsFalse(ItemBounties.StacksMatch(Mystery(300, 900), Mystery(300, 1200)), "a range carried from before the admins changed it");

            var notBounty = MakeItem(BountyWeenie(99985125));
            Assert.IsFalse(ItemBounties.StacksMatch(StackBounty(99985125), notBounty), "a bounty never joins anything else");
            Assert.IsFalse(ItemBounties.StacksMatch(notBounty, StackBounty(99985125)));
            Assert.IsTrue(ItemBounties.StacksMatch(MakeItem(BountyWeenie(99985128)), MakeItem(BountyWeenie(99985128))), "not a bounty: not this rule's business");
            Assert.IsFalse(ItemBounties.StacksMatch(null, StackBounty(99985125)), "nothing joins a missing stack");
            Assert.IsFalse(ItemBounties.StacksMatch(StackBounty(99985125), null));
        }

        /// <summary>
        /// A pickup that the stack it was aimed at can't take goes to the first carried stack with the same terms and room for
        /// all of it: never the bounty itself, a full stack, other terms, a plain item or a stack offered in a trade.
        /// </summary>
        [TestMethod]
        public void Stacks_PickStackFor()
        {
            var looted = StackBounty(99985134);
            var otherCount = StackBounty(99985134, kills: 450);
            var full = StackBounty(99985134);
            full.SetStackSize(ItemBounties.MaxStack);
            var offered = StackBounty(99985134);
            var plain = MakeItem(BountyWeenie(99985134));
            var nearlyFull = StackBounty(99985134);
            nearlyFull.SetStackSize(ItemBounties.MaxStack - 5);
            var single = StackBounty(99985134);
            var carried = new List<WorldObject> { looted, otherCount, full, offered, plain, nearlyFull, single };
            bool InTrade(WorldObject stack) => ReferenceEquals(stack, offered);

            Assert.AreSame(nearlyFull, ItemBounties.PickStackFor(carried, looted, 5, InTrade), "room for exactly 5");
            Assert.AreSame(single, ItemBounties.PickStackFor(carried, looted, 6, InTrade), "no room for 6 in the nearly full one");
            Assert.AreSame(offered, ItemBounties.PickStackFor(carried, looted, 5, null), "no trade going");
            Assert.IsNull(ItemBounties.PickStackFor(carried, looted, ItemBounties.MaxStack, InTrade), "room for that many nowhere");
            Assert.IsNull(ItemBounties.PickStackFor(carried, looted, 0, InTrade), "an amount below 1");
            Assert.IsNull(ItemBounties.PickStackFor(carried, otherCount, 1, InTrade), "its own terms are carried nowhere else");
            Assert.IsNull(ItemBounties.PickStackFor(carried, plain, 1, InTrade), "not a bounty");
            Assert.IsNull(ItemBounties.PickStackFor(null, looted, 1, InTrade));

            var limited = StackBounty(99985134);
            limited.Unique = 1;
            Assert.IsNull(ItemBounties.PickStackFor(carried, limited, 1, InTrade), "a carry limit: the pickup that checks it, never a merge");
        }

        /// <summary>
        /// A split makes the new stack from the weenie, which rolls its own kill count (OnNewItem) and knows no tier: CopyTerms
        /// gives it the stack's, so splitting never re-rolls a bounty. A term the stack doesn't carry is taken off the new one.
        /// </summary>
        [TestMethod]
        public void Stacks_SplitKeepsTheTerms()
        {
            // a mystery REWARD, so the description needs no reward name (no DB); the count is rolled from the range
            var w = BountyWeenie(99985129, (PropertyInt.ItemBountyKillsMin, 300), (PropertyInt.ItemBountyKillsMax, 3000),
                (PropertyInt.ItemBountyMystery, ItemBounties.MysteryReward));
            w.PropertiesString[PropertyString.ItemBountyRewardTable] = "secret_box";
            WorldObject Made()
            {
                var made = Factory(w);
                ItemBounties.OnNewItem(made, w);   // its own roll, as the split's CreateNewWorldObject gives it
                return made;
            }

            var stack = Made();
            ItemBounties.StampTier(stack, 17);   // dropped from a T17 kill
            for (var i = 0; i < 20; i++)
            {
                var split = Made();
                ItemBounties.CopyTerms(stack, split);
                Assert.IsTrue(ItemBounties.StacksMatch(stack, split), "the same terms: it can go back on the stack");
                Assert.AreEqual(stack.GetProperty(PropertyInt.ItemBountyKills), split.GetProperty(PropertyInt.ItemBountyKills));
                Assert.AreEqual(17, split.GetProperty(PropertyInt.ItemBountyTier));
                Assert.AreEqual(stack.GetProperty(PropertyString.LongDesc), split.GetProperty(PropertyString.LongDesc));
                Assert.AreEqual((ushort)ItemBounties.MaxStack, split.MaxStackSize);
            }

            // a term the stack doesn't carry is taken off: a mystery count stays unrolled
            var mysteryWeenie = BountyWeenie(99985130, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKillsMin, 300),
                (PropertyInt.ItemBountyKillsMax, 900), (PropertyInt.ItemBountyMystery, ItemBounties.MysteryKills), (PropertyInt.ItemBountyRewardWcid, 78780315));
            var mystery = Factory(mysteryWeenie);
            var rolled = Factory(mysteryWeenie);
            rolled.SetProperty(PropertyInt.ItemBountyKills, 600);
            rolled.SetProperty(PropertyString.LongDesc, "Kill 600 creatures in Tier 15.");
            ItemBounties.CopyTerms(mystery, rolled);
            Assert.IsNull(rolled.GetProperty(PropertyInt.ItemBountyKills), "a mystery count stays unrolled");
            Assert.IsNull(rolled.GetProperty(PropertyString.LongDesc), "no description of a roll it doesn't have");
            Assert.IsTrue(ItemBounties.StacksMatch(mystery, rolled));

            // nothing between two weenies, or from anything that isn't a bounty
            var other = StackBounty(99985131, kills: 700);
            ItemBounties.CopyTerms(stack, other);
            Assert.AreEqual(700, other.GetProperty(PropertyInt.ItemBountyKills), "another weenie: left alone");
            var plain = MakeItem(BountyWeenie(99985129));
            var target = Made();
            var kills = target.GetProperty(PropertyInt.ItemBountyKills);
            ItemBounties.CopyTerms(plain, target);
            Assert.AreEqual(kills, target.GetProperty(PropertyInt.ItemBountyKills), "not a bounty: nothing to copy");
        }

        /// <summary>A bounty as live's are: a CraftTool weighing 5, <paramref name="kills"/> kills in T15.</summary>
        private static WorldObject CraftBounty(uint wcid, int kills = 2000)
        {
            var w = BountyWeenie(wcid, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, kills),
                (PropertyInt.ItemBountyRewardWcid, 78780323), (PropertyInt.EncumbranceVal, 5));
            w.WeenieType = WeenieType.CraftTool;
            return Factory(w);
        }

        /// <summary>An item's database row, converted from it as a save converts it (no DB).</summary>
        private static DbBiota Saved(WorldObject item) => BiotaConverter.ConvertFromEntityBiota(item.Biota);

        /// <summary>
        /// A carried item's row as a login reads it: in <paramref name="container"/> at <paramref name="slot"/>.
        /// <paramref name="legacy"/>: saved before bounties stacked, with a stack limit of 1.
        /// </summary>
        private static DbBiota Row(WorldObject item, uint container, int slot, bool legacy = true)
        {
            if (legacy)
                item.MaxStackSize = 1;
            var row = Saved(item);
            BiotaRows.SetProperty(row, PropertyInstanceId.Container, container);
            BiotaRows.SetProperty(row, PropertyInt.PlacementPosition, slot);
            return row;
        }

        /// <summary>A side pack's row: a Container in <paramref name="owner"/>'s side slot <paramref name="slot"/>.</summary>
        private static DbBiota PackRow(uint id, uint owner, int slot)
        {
            var row = new DbBiota { Id = id, WeenieClassId = 136, WeenieType = (int)WeenieType.Container };
            BiotaRows.SetProperty(row, PropertyInstanceId.Container, owner);
            BiotaRows.SetProperty(row, PropertyInt.PlacementPosition, slot);
            return row;
        }

        /// <summary>The login fold's plan for <paramref name="owner"/> carrying <paramref name="rows"/>.</summary>
        private static List<StackFold> Plan(uint owner, params DbBiota[] rows)
            => ItemBounties.PlanFold(ItemBounties.HeldStacks(owner, rows));

        /// <summary>
        /// The login fold reads bounties off their database rows (FoldAtLoad): two bounties have the same terms key exactly when
        /// StacksMatch matches the items they load as, and FoldsAsBounty takes exactly what the factory makes a bounty stack
        /// from (StacksAsBounty) that a merge may join - no Unique carry limit, no Lifespan, no ItemExpirationTimestamp.
        /// </summary>
        [TestMethod]
        public void Stacks_FoldAtLogin_ReadsTheRowsAsTheItems()
        {
            WorldObject Named(WorldObject wo, string name)
            {
                wo.SetProperty(PropertyString.Name, name);
                return wo;
            }
            WorldObject Region(WorldObject wo, string region)
            {
                wo.SetProperty(PropertyString.ItemBountyRegion, region);
                return wo;
            }
            WorldObject Mystery() => Factory(BountyWeenie(99985158, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKillsMin, 300),
                (PropertyInt.ItemBountyKillsMax, 900), (PropertyInt.ItemBountyMystery, ItemBounties.MysteryKills), (PropertyInt.ItemBountyRewardWcid, 78780315)));

            var bounties = new List<WorldObject>
            {
                CraftBounty(99985159), CraftBounty(99985159), CraftBounty(99985159, kills: 450), CraftBounty(99985160),
                StackBounty(99985161), StackBounty(99985161, tier: 16), Named(CraftBounty(99985159), "Bounty of Something"),
                Region(CraftBounty(99985159), "vod"), Region(CraftBounty(99985159), "vod"), Mystery(), Mystery(),
            };
            var keys = bounties.Select(b => ItemBounties.TermsKey(Saved(b))).ToList();
            for (var i = 0; i < bounties.Count; i++)
                for (var j = 0; j < bounties.Count; j++)
                    Assert.AreEqual(ItemBounties.StacksMatch(bounties[i], bounties[j]), keys[i] == keys[j], $"bounties {i} and {j}");
            Assert.AreEqual(keys[0], keys[1], "the same terms");
            Assert.AreEqual(keys[7], keys[8], "the same region");
            Assert.AreEqual(keys[9], keys[10], "mystery counts not rolled yet are the same terms");

            var limited = CraftBounty(99985162);
            limited.Unique = 1;
            var expiring = CraftBounty(99985162);
            expiring.Lifespan = 3600;
            var expiresAt = CraftBounty(99985162);
            expiresAt.ItemExpirationTimestamp = 1900000000;
            var gem = BountyWeenie(99985163, (PropertyInt.ItemBountyTier, 15), (PropertyInt.ItemBountyKills, 500));
            gem.WeenieType = WeenieType.Gem;
            var plainCraft = BountyWeenie(99985164);
            plainCraft.WeenieType = WeenieType.CraftTool;
            var kinds = new List<WorldObject>
            {
                CraftBounty(99985162), StackBounty(99985165), Factory(gem), Mystery(), Factory(plainCraft), MakeItem(BountyWeenie(99985166)),
                limited, expiring, expiresAt,
            };
            foreach (var wo in kinds)
                Assert.AreEqual(ItemBounties.StacksAsBounty(wo.Biota) && wo.Unique == null && wo.Lifespan == null && wo.ItemExpirationTimestamp == null,
                    ItemBounties.FoldsAsBounty(Saved(wo)), $"{wo.WeenieType} {wo.Guid}");
            Assert.IsTrue(ItemBounties.FoldsAsBounty(Saved(kinds[0])), "a CraftTool bounty, as live's are");
            Assert.IsFalse(ItemBounties.FoldsAsBounty(Saved(limited)), "a merge would skip the carry-limit check");
            Assert.IsFalse(ItemBounties.FoldsAsBounty(Saved(expiring)), "a merge would put them on one clock");
            Assert.IsFalse(ItemBounties.FoldsAsBounty(Saved(expiresAt)), "an absolute expiry: the same");
            Assert.IsFalse(ItemBounties.FoldsAsBounty(Saved(kinds[4])), "not a bounty");
            var asPack = Saved(CraftBounty(99985162));
            asPack.WeenieType = (int)WeenieType.Container;
            Assert.IsFalse(ItemBounties.FoldsAsBounty(asPack), "a bounty of another weenie type keeps its class and doesn't stack");
            Assert.IsFalse(ItemBounties.FoldsAsBounty(null));
        }

        /// <summary>
        /// The login fold's plan, from the rows a login reads (HeldStacks, PlanFold): in the order the client shows the pack -
        /// the main pack by slot, then each side pack by slot, the packs in the order they sit - a bounty joins the first stack
        /// before it with the very same terms and room for all of it. A stack saved with a limit of 1 counts at the bounty
        /// limit, and the grown stack weighs and is worth that many bounties. Other terms, a stack that doesn't fit whole, a
        /// carry limit, a lifespan, a broken stack of 0, what isn't a bounty stack and anything outside the character's own
        /// packs stay as they are.
        /// </summary>
        [TestMethod]
        public void Stacks_FoldAtLogin_Plan()
        {
            const uint me = 0x50000F01, pack1 = 0xF0057F01, pack2 = 0xF0057F02, chest = 0xF0057F03;
            var a1 = Row(CraftBounty(99985167), me, 1);
            var a2 = Row(CraftBounty(99985167), me, 3);
            var a3 = Row(CraftBounty(99985167), pack1, 0);
            var b1 = Row(CraftBounty(99985167, kills: 450), pack1, 1);
            var a4 = Row(CraftBounty(99985167), pack2, 0);
            var away = Row(CraftBounty(99985167), chest, 0);
            var rows = new List<DbBiota> { PackRow(pack2, me, 1), a4, a2, b1, away, a3, PackRow(pack1, me, 0), a1 };

            var held = ItemBounties.HeldStacks(me, rows);
            CollectionAssert.AreEqual(new[] { a1.Id, a2.Id, a3.Id, b1.Id, a4.Id }, held.Select(h => h.Id).ToArray(),
                "the main pack, then the side packs as they sit, each by slot - nothing in a chest");
            Assert.IsTrue(held.All(h => h.Limit == ItemBounties.MaxStack), "saved with a limit of 1, counted at the bounty limit");
            Assert.AreEqual(5, held[0].UnitBurden);

            var plan = ItemBounties.PlanFold(held);
            Assert.AreEqual(1, plan.Count, "b1's terms are its own");
            var fold = plan[0];
            Assert.AreEqual(a1.Id, fold.TargetId, "the first stack the client shows");
            Assert.AreEqual(me, fold.TargetContainer);
            Assert.AreEqual(1, fold.TargetSize);
            Assert.AreEqual(4, fold.NewSize);
            Assert.AreEqual(20, fold.NewBurden, "four bounties of 5");
            CollectionAssert.AreEqual(new[] { a2.Id, a3.Id, a4.Id }, fold.Sources.Select(s => s.Id).ToArray());
            CollectionAssert.AreEqual(new[] { me, pack1, pack2 }, fold.Sources.Select(s => s.Container).ToArray(), "each where it was read");
            Assert.AreEqual(fold.NewSize, fold.TargetSize + fold.Sources.Sum(s => s.Size), "nothing gained or lost");
            Assert.AreEqual(0, ItemBounties.PlanFold(held.Where(h => h.Id == a1.Id || h.Id == b1.Id)).Count, "nothing left to fold");

            // the burden and value of one bounty: the stack's own, else what Stackable works out as it loads - over its size
            var priced = Row(CraftBounty(99985168), me, 0);
            BiotaRows.SetProperty(priced, PropertyInt.StackSize, 4);
            BiotaRows.SetProperty(priced, PropertyInt.EncumbranceVal, 28);
            BiotaRows.SetProperty(priced, PropertyInt.Value, 100);
            BiotaRows.TryRemoveProperty(priced, PropertyInt.StackUnitEncumbrance, out _);
            BiotaRows.TryRemoveProperty(priced, PropertyInt.StackUnitValue, out _);
            plan = Plan(me, priced, Row(CraftBounty(99985168), me, 1));
            Assert.AreEqual(1, plan.Count);
            Assert.AreEqual(5, plan[0].NewSize);
            Assert.AreEqual(35, plan[0].NewBurden, "7 a bounty");
            Assert.AreEqual(125, plan[0].NewValue, "25 a bounty");

            // a stack joins whole or not at all: the first one with room for all of it, else it stays and later ones may join it
            var nearlyFull = Row(CraftBounty(99985169), me, 0);
            BiotaRows.SetProperty(nearlyFull, PropertyInt.StackSize, ItemBounties.MaxStack - 1);
            var one = Row(CraftBounty(99985169), me, 1);
            var two = Row(CraftBounty(99985169), me, 2);
            var five = Row(CraftBounty(99985169), me, 3);
            BiotaRows.SetProperty(five, PropertyInt.StackSize, 5);
            plan = Plan(me, nearlyFull, one, two, five);
            Assert.AreEqual(2, plan.Count);
            Assert.AreEqual(nearlyFull.Id, plan[0].TargetId);
            Assert.AreEqual(ItemBounties.MaxStack, plan[0].NewSize, "filled to 1,000");
            CollectionAssert.AreEqual(new[] { one.Id }, plan[0].Sources.Select(s => s.Id).ToArray());
            Assert.AreEqual(two.Id, plan[1].TargetId, "no room left in the full one");
            Assert.AreEqual(6, plan[1].NewSize);

            // a stack whose weenie allows more than the bounty limit keeps its own
            var big = Row(CraftBounty(99985170), me, 0, legacy: false);
            BiotaRows.SetProperty(big, PropertyInt.MaxStackSize, 5000);
            Assert.AreEqual(5000, ItemBounties.HeldStacks(me, new[] { big })[0].Limit);

            // left alone: a carry limit, a lifespan or an expiry date, a broken stack of 0, a plain item, the same row twice, nothing
            var limited = CraftBounty(99985171);
            limited.Unique = 1;
            var limitedToo = CraftBounty(99985171);
            limitedToo.Unique = 1;
            Assert.AreEqual(0, Plan(me, Row(limited, me, 0), Row(limitedToo, me, 1)).Count, "a merge would skip the carry-limit check");
            var expiring = CraftBounty(99985172);
            expiring.Lifespan = 3600;
            var expiringToo = CraftBounty(99985172);
            expiringToo.Lifespan = 3600;
            Assert.AreEqual(0, Plan(me, Row(expiring, me, 0), Row(expiringToo, me, 1)).Count, "a merge would put them on one clock");
            var dated = CraftBounty(99985177);
            dated.ItemExpirationTimestamp = 1900000000;
            Assert.AreEqual(0, Plan(me, Row(CraftBounty(99985177), me, 0), Row(dated, me, 1)).Count,
                "an absolute expiry: a permanent bounty never takes it on, nor loses its own to one");
            var broken = Row(CraftBounty(99985173), me, 1);
            BiotaRows.SetProperty(broken, PropertyInt.StackSize, 0);
            Assert.AreEqual(0, Plan(me, Row(CraftBounty(99985173), me, 0), broken).Count, "a broken stack of 0 is left to the merge rules");
            Assert.AreEqual(0, Plan(me, Row(MakeItem(BountyWeenie(99985174)), me, 0), Row(MakeItem(BountyWeenie(99985174)), me, 1)).Count, "not a bounty");
            var lone = Row(CraftBounty(99985175), me, 0);
            Assert.AreEqual(0, Plan(me, lone, lone, null).Count, "not with itself");
            Assert.AreEqual(0, ItemBounties.PlanFold(null).Count);
            Assert.AreEqual(0, ItemBounties.HeldStacks(me, null).Count);
        }

        /// <summary>
        /// FoldAtLoad's way through a login, its database calls faked: each login ends once and only once - the character made
        /// from what was read when nothing is due or there is nothing to fold, from a fresh read after a fold whether or not it
        /// committed, and never from what was read before a fold that committed: that one is read again up to FoldRereads
        /// times, then the login fails. What a fold did is for the login attempt that did it, and that character, alone.
        /// </summary>
        [TestMethod]
        public void Stacks_FoldAtLogin_Flow()
        {
            const uint me = 0x50000F02;
            PossessedBiotas Carrying(params DbBiota[] rows) => new PossessedBiotas(rows.ToList(), new List<DbBiota>());
            var read = Carrying(Row(CraftBounty(99985176), me, 0), Row(CraftBounty(99985176), me, 1), Row(CraftBounty(99985176), me, 2));
            var fresh = Carrying(Row(CraftBounty(99985176), me, 0));
            var attempt = new object();   // the session that asked to enter
            var made = new List<PossessedBiotas>();
            var queued = new List<IReadOnlyList<StackFold>>();
            var failed = 0;
            var rereads = 0;

            void Login(bool due, PossessedBiotas possessed, bool? commits, bool queueFails = false, bool callbackTwice = false,
                int nullReads = 0, bool rereadThrows = false)
            {
                made.Clear();
                queued.Clear();
                failed = 0;
                rereads = 0;
                ItemBounties.FoldAtLoad(due, me, "Tester", attempt, possessed,
                    (folds, done) =>
                    {
                        if (queueFails)
                            throw new InvalidOperationException("the save queue is gone");
                        queued.Add(folds);
                        if (commits.HasValue)
                        {
                            done(commits.Value);
                            if (callbackTwice)
                                done(commits.Value);
                        }
                    },
                    reread =>
                    {
                        rereads++;
                        if (rereadThrows)
                            throw new InvalidOperationException("the read queue is gone");
                        reread(rereads <= nullReads ? null : fresh);
                    },
                    made.Add, () => failed++);
            }

            // not due (off, or folded before): made from what was read, nothing queued, nothing for OnLogin
            Login(false, read, commits: true);
            Assert.AreEqual(0, queued.Count);
            CollectionAssert.AreEqual(new[] { read }, made);
            Assert.IsFalse(ItemBounties.TakeLoginFold(attempt, me, out _));

            // nothing to fold: made from what was read, and OnLogin marks the character done
            var single = Carrying(Row(CraftBounty(99985176), me, 0), Row(CraftBounty(99985176, kills: 450), me, 1));
            Login(true, single, commits: true);
            Assert.AreEqual(0, queued.Count);
            CollectionAssert.AreEqual(new[] { single }, made);
            Assert.IsTrue(ItemBounties.TakeLoginFold(attempt, me, out var note));
            Assert.AreEqual(new ItemBounties.LoginFold(0, 0), note);

            // a fold that commits: made once, from the fresh read, and OnLogin tells what was folded
            Login(true, read, commits: true, callbackTwice: true);
            Assert.AreEqual(1, queued.Count);
            Assert.AreEqual(1, queued[0].Count);
            Assert.AreEqual(3, queued[0][0].NewSize);
            CollectionAssert.AreEqual(new[] { fresh }, made, "made once, though called back twice");
            Assert.AreEqual(0, failed);
            Assert.IsTrue(ItemBounties.TakeLoginFold(attempt, me, out note));
            Assert.AreEqual(new ItemBounties.LoginFold(3, 1), note);
            Assert.IsFalse(ItemBounties.TakeLoginFold(attempt, me, out _), "taken once");

            // what a fold did is that login attempt's alone, and that character's
            Login(true, read, commits: true);
            Assert.IsFalse(ItemBounties.TakeLoginFold(new object(), me, out _), "another login attempt");
            Assert.IsFalse(ItemBounties.TakeLoginFold(attempt, me + 1u, out _), "another character");
            Assert.IsFalse(ItemBounties.TakeLoginFold(attempt, me, out _), "dropped once looked at for another character");

            // a fold that doesn't commit: made from a fresh read too, and nothing for OnLogin - it runs again at the next login
            Login(true, read, commits: false);
            CollectionAssert.AreEqual(new[] { fresh }, made);
            Assert.IsFalse(ItemBounties.TakeLoginFold(attempt, me, out _));

            // a fold that couldn't be queued changed nothing: made from what was read
            Login(true, read, commits: null, queueFails: true);
            CollectionAssert.AreEqual(new[] { read }, made);
            Assert.AreEqual(0, failed);
            Assert.IsFalse(ItemBounties.TakeLoginFold(attempt, me, out _));

            // the fresh read fails after a fold that didn't commit: made from what was read
            Login(true, read, commits: false, nullReads: 1);
            CollectionAssert.AreEqual(new[] { read }, made);
            Assert.AreEqual(0, failed);

            // after a fold that committed: read again, up to FoldRereads times, and never made from what was read before it
            Login(true, read, commits: true, nullReads: ItemBounties.FoldRereads - 1);
            CollectionAssert.AreEqual(new[] { fresh }, made, "the last try came back");
            Assert.AreEqual(ItemBounties.FoldRereads, rereads);
            Assert.AreEqual(0, failed);
            Login(true, read, commits: true, nullReads: ItemBounties.FoldRereads);
            Assert.AreEqual(0, made.Count, "never from stacks that are gone");
            Assert.AreEqual(1, failed, "the login fails, once: the next one reads the folded stacks");
            Assert.AreEqual(ItemBounties.FoldRereads, rereads);
            Login(true, read, commits: true, rereadThrows: true);
            Assert.AreEqual(0, made.Count);
            Assert.AreEqual(1, failed);
            Assert.AreEqual(ItemBounties.FoldRereads, rereads);

            // what a login that never got in left behind is gone when that attempt tries again
            Login(false, read, commits: null);
            Assert.IsFalse(ItemBounties.TakeLoginFold(attempt, me, out _));
        }

        // -- the Bounty Ledger (2026-11-12) --

        /// <summary>A slot whose reward is a mystery, so its text needs no reward name (no DB).</summary>
        private static ItemBounties.Slot NoDb(ItemBounties.Slot s)
        {
            s.RewardWcid = 0;
            s.RewardTableName = "secret_box";
            s.Mystery |= ItemBounties.MysteryReward;
            return s;
        }

        /// <summary>Two bounties going: #1 a T16 Banderling bounty at 12 of 300, #2 a T15 sweep at 640 of 1,000.</summary>
        private static Dictionary<string, ItemBounties.Slot> TwoGoing()
        {
            var bander = NoDb(Species("1", 2, tier: 16, kills: 300));
            bander.Progress = 12;
            return new Dictionary<string, ItemBounties.Slot>
            {
                ["1"] = bander,
                ["2"] = NoDb(Sweep("2", tier: 15, kills: 1000, progress: 640)),
            };
        }

        /// <summary>A ledger is any item made from item_bounty_ledger_wcid (98760483 shipped); nothing else is.</summary>
        [TestMethod]
        public void Ledger_IsLedgerByWcid()
        {
            Assert.IsTrue(ItemBounties.LedgersOn);
            Assert.AreEqual(98760483u, ItemBounties.LedgerWcid);
            Assert.IsTrue(ItemBounties.IsLedger(MakeItem(BountyWeenie(98760483))));
            Assert.IsFalse(ItemBounties.IsLedger(MakeItem(BountyWeenie(98760484))));
            Assert.IsFalse(ItemBounties.IsLedger(null));
            Assert.AreEqual(Usable.SourceContainedTargetSelfOrContained, ItemBounties.BountyUseable, "ledgers on: bounties are used ON something");
        }

        /// <summary>
        /// The first page: how many are going out of the cap, a line per slot with the place, the percent and the count, and
        /// how to add one; empty slots show as empty.
        /// </summary>
        [TestMethod]
        public void Ledger_SummaryPage()
        {
            InEnUs(() =>
            {
                var text = ItemBounties.SummaryPage(TwoGoing(), 4, true);
                var lines = text.Split('\n');
                Assert.AreEqual("Bounties going: 2 of 4", lines[0]);
                CollectionAssert.Contains(lines, "#1  T16  4%  12/300");
                CollectionAssert.Contains(lines, "#2  T15  64%  640/1,000");
                CollectionAssert.Contains(lines, "#3  empty");
                CollectionAssert.Contains(lines, "#4  empty");
                StringAssert.Contains(text, "Turn the page for each bounty.");
                StringAssert.EndsWith(text, "To add a bounty: double-click it, then click this ledger.");
                Assert.IsFalse(text.Contains("Paused"), "not paused");

                var none = ItemBounties.SummaryPage(new Dictionary<string, ItemBounties.Slot>(), 4, true);
                StringAssert.StartsWith(none, "Bounties going: 0 of 4\n");
                Assert.IsFalse(none.Contains("Turn the page"), "no bounty pages to turn to");

                StringAssert.Contains(ItemBounties.SummaryPage(TwoGoing(), 4, false), "Paused by the admins");
            });
        }

        /// <summary>
        /// A bounty's page: its name, what and where to kill, the progress with a 20-cell bar, the reward, the day it started
        /// (UTC), the counting rule for a tier or a region, and how to abandon it - with its own slot number.
        /// </summary>
        [TestMethod]
        public void Ledger_BountyPage()
        {
            InEnUs(() =>
            {
                var tier = ItemBounties.BountyPage("2", TwoGoing()["2"]);
                var lines = tier.Split('\n');
                Assert.AreEqual("Tier 15 Bounty: 1,000 Kills", lines[0]);
                CollectionAssert.Contains(lines, "Kill: any creature");
                CollectionAssert.Contains(lines, "Where: Tier 15 or higher");
                CollectionAssert.Contains(lines, "Progress: 640 of 1,000 kills");
                CollectionAssert.Contains(lines, "[############--------] 64%");
                CollectionAssert.Contains(lines, "Reward: a mystery, revealed when it is done");
                CollectionAssert.Contains(lines, "Started: 2026-11-10");
                StringAssert.Contains(tier, "Only your own kills in Tier 15 or higher count (the tier dip applies).");
                StringAssert.EndsWith(tier, "/bounty abandon 2");

                var bander = ItemBounties.BountyPage("1", TwoGoing()["1"]);
                StringAssert.Contains(bander, "Kill: Banderlings\n");
                StringAssert.Contains(bander, "Where: Tier 16 or higher\n");
                StringAssert.EndsWith(bander, "/bounty abandon 1");

                var vod = ItemBounties.BountyPage("3", VodMystery("3"));
                StringAssert.Contains(vod, "Where: Valley of Death\n");
                StringAssert.Contains(vod, "count, each one in full.");

                var done = VodMystery("4", kills: 500, progress: 500);   // done, its mystery reward still waiting for the table
                var page = ItemBounties.BountyPage("4", done);
                StringAssert.Contains(page, "[####################] 100%");
                StringAssert.Contains(page, "Done! Its mystery reward is paid as soon as the admins set it up.");

                var undated = TwoGoing()["2"];
                undated.AppliedUnix = 0;
                Assert.IsFalse(ItemBounties.BountyPage("2", undated).Contains("Started:"), "no date when none was stored");
            });
        }

        /// <summary>The whole ledger: the summary first, then one page per bounty going, in slot order, titled by slot.</summary>
        [TestMethod]
        public void Ledger_BuildLedger_PagesInSlotOrder()
        {
            InEnUs(() =>
            {
                var empty = ItemBounties.BuildLedger(new Dictionary<string, ItemBounties.Slot>(), 4, true);
                Assert.AreEqual(1, empty.Count, "the summary alone: never a blank book");
                Assert.AreEqual("Bounty Ledger", empty[0].Title);

                var slots = TwoGoing();
                slots["4"] = NoDb(Sweep("4", tier: 17, kills: 200));
                var pages = ItemBounties.BuildLedger(slots, 4, true);
                CollectionAssert.AreEqual(new[] { "Bounty Ledger", "Bounty #1", "Bounty #2", "Bounty #4" }, pages.Select(p => p.Title).ToArray());
                StringAssert.EndsWith(pages[3].Text, "/bounty abandon 4");
            });
        }

        /// <summary>Percent rounds down and reads 100 only when done; the bar has one cell per 5%.</summary>
        [TestMethod]
        public void Ledger_PercentAndBar()
        {
            ItemBounties.Slot At(double progress, int kills = 100) => new() { Key = "1", Kind = ItemBounties.KindSweep, Kills = kills, Progress = progress };
            Assert.AreEqual(0, ItemBounties.Percent(At(0)));
            Assert.AreEqual(50, ItemBounties.Percent(At(50)));
            Assert.AreEqual(99, ItemBounties.Percent(At(99.99)), "never 100 before it is done");
            Assert.AreEqual(100, ItemBounties.Percent(At(100)));
            Assert.AreEqual(4, ItemBounties.Percent(At(12, 300)));
            Assert.AreEqual(0, ItemBounties.Percent(At(5, 0)), "a broken count reads 0, never a division by zero");
            Assert.AreEqual(0, ItemBounties.Percent(null));

            Assert.AreEqual("[--------------------]", ItemBounties.ProgressBar(At(0)));
            Assert.AreEqual("[############--------]", ItemBounties.ProgressBar(At(64)));
            Assert.AreEqual("[###################-]", ItemBounties.ProgressBar(At(99.99)));
            Assert.AreEqual("[####################]", ItemBounties.ProgressBar(At(100)));
        }

        /// <summary>The chat line opening the ledger prints: every bounty's place and percent, or how to add one.</summary>
        [TestMethod]
        public void Ledger_ChatLine()
        {
            Assert.AreEqual("Bounty Ledger: 2 of 4 going - #1 T16 4%, #2 T15 64%.", ItemBounties.LedgerChatLine(TwoGoing(), 4));
            StringAssert.StartsWith(ItemBounties.LedgerChatLine(new Dictionary<string, ItemBounties.Slot>(), 4),
                "Bounty Ledger: none going (you can have up to 4).");
        }

        /// <summary>The ledger's description for its holder: a line per slot with the progress and the reward, then how to use it.</summary>
        [TestMethod]
        public void Ledger_Description()
        {
            InEnUs(() =>
            {
                var text = ItemBounties.LedgerDescription(TwoGoing(), 4, true);
                var lines = text.Split('\n');
                Assert.AreEqual("Your bounties: 2 of 4 going.", lines[0]);
                CollectionAssert.Contains(lines, "#1 T16: 12 of 300 Banderlings (4%) -> Mystery reward");
                CollectionAssert.Contains(lines, "#2 T15: 640 of 1,000 kills (64%) -> Mystery reward");
                CollectionAssert.Contains(lines, "#3 empty");
                StringAssert.Contains(text, "To add a bounty, double-click it and then click this ledger.");
                StringAssert.Contains(ItemBounties.LedgerDescription(TwoGoing(), 4, false), "Paused by the admins");
            });
        }

        /// <summary>Appraisal shows a ledger's summary only to the player carrying it; with no examiner, the stored text stays.</summary>
        [TestMethod]
        public void Ledger_AppraisalNeedsItsHolder()
        {
            Assert.IsNull(ItemBounties.AppraisalText(MakeItem(BountyWeenie(98760483)), null), "no examiner: the stored description");
            Assert.IsNull(ItemBounties.AppraisalText(MakeItem(BountyWeenie(99985116)), null), "neither a ledger nor a bounty");
        }

        /// <summary>Everything the ledger shows reaches the client: plain 7-bit ASCII, "\n" line breaks only (CLAUDE.md).</summary>
        [TestMethod]
        public void Ledger_TextIsClientSafe()
        {
            InEnUs(() =>
            {
                var slots = TwoGoing();
                slots["3"] = VodMystery("3");
                var texts = ItemBounties.BuildLedger(slots, 4, false).SelectMany(p => new[] { p.Title, p.Text })
                    .Append(ItemBounties.LedgerChatLine(slots, 4))
                    .Append(ItemBounties.LedgerDescription(slots, 4, false))
                    .ToList();
                foreach (var t in texts)
                {
                    Assert.IsFalse(t.Contains('\r'), "no carriage return: the client draws it as a music note");
                    Assert.IsTrue(t.All(c => c < 128), $"non-ASCII in: {t}");
                }
            });
        }

        /// <summary>
        /// A second use (the two-use start, and the ledger in another tier or region): an arm is for one player and one
        /// bounty, lasts item_bounty_confirm_seconds, starts at most one bounty, and a newer arm replaces an older one.
        /// </summary>
        [TestMethod]
        public void Armed_StartsOnceAndOnlyTheSameBounty()
        {
            const uint player = 0xF0057A01, otherPlayer = 0xF0057A02, bounty = 0xF0057B01, otherBounty = 0xF0057B02;
            Assert.IsFalse(ItemBounties.TakeArmed(player, bounty), "nothing armed yet");

            Assert.AreEqual(60, ItemBounties.Arm(player, bounty), "armed for item_bounty_confirm_seconds (60 shipped)");
            Assert.IsFalse(ItemBounties.TakeArmed(player, otherBounty), "another bounty doesn't take it");
            Assert.IsFalse(ItemBounties.TakeArmed(otherPlayer, bounty), "another player doesn't take it");
            Assert.IsTrue(ItemBounties.TakeArmed(player, bounty), "the same bounty does");
            Assert.IsFalse(ItemBounties.TakeArmed(player, bounty), "once: an arm starts at most one bounty");

            ItemBounties.Arm(player, bounty);
            ItemBounties.Arm(player, otherBounty);
            Assert.IsFalse(ItemBounties.TakeArmed(player, bounty), "a newer arm replaces the older one");
            Assert.IsTrue(ItemBounties.TakeArmed(player, otherBounty));
        }

        /// <summary>An arm lasts item_bounty_confirm_seconds: taken up to the last second, refused after it.</summary>
        [TestMethod]
        public void Armed_ExpiresAfterTheConfirmWindow()
        {
            const uint player = 0xF0057A03, bounty = 0xF0057B03;
            const double t0 = 1_800_000_000;

            var seconds = ItemBounties.Arm(player, bounty, t0);
            Assert.IsFalse(ItemBounties.TakeArmed(player, bounty, t0 + seconds + 1), "lapsed: a late second use starts nothing");
            Assert.IsTrue(ItemBounties.TakeArmed(player, bounty, t0 + seconds), "still armed on the last second");
        }
    }
}
