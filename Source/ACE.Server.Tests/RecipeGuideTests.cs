using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Server.Controllers;

namespace ACE.Server.Tests
{
    [TestClass]
    public class RecipeGuideTests
    {
        private static EmoteRow Set(uint id, float probability) => new EmoteRow { Id = id, ObjectId = 1, Category = 1, Probability = probability };

        private static Dictionary<uint, List<ActionRow>> Actions(params (uint Set, EmoteTypeId Type, uint Wcid, int Stack)[] rows) =>
            rows.GroupBy(r => r.Set).ToDictionary(g => g.Key, g => g.Select((r, i) => new ActionRow
            {
                EmoteId = r.Set, Order = (uint)i, Type = (uint)r.Type, WeenieClassId = r.Wcid, StackSize = r.Stack,
            }).ToList());

        // GiveItem / TakeItems numeric ids come from the shared enum.
        private enum EmoteTypeId : uint { Give = (uint)ACE.Entity.Enum.EmoteType.Give, Take = (uint)ACE.Entity.Enum.EmoteType.TakeItems }

        [TestMethod]
        public void Pick_OneCertainSet_HandsOutItsGive()
        {
            var walker = new ScriptWalker(null, Actions((10, EmoteTypeId.Give, 500, 3)));
            var ways = walker.Pick(new List<EmoteRow> { Set(10, 1f) });
            Assert.AreEqual(1, ways.Count);
            Assert.AreEqual(500u, ways[0].Gives.Single().Wcid);
            Assert.AreEqual(3, ways[0].Gives.Single().Amount);
        }

        [TestMethod]
        public void Pick_ProbabilityBelowOne_LeavesAChanceOfNothing()
        {
            var walker = new ScriptWalker(null, Actions((10, EmoteTypeId.Give, 500, 1)));
            var ways = walker.Pick(new List<EmoteRow> { Set(10, 0.5f) });
            // draws that cost and stamp the same merge into one way, whose reward is no longer certain
            Assert.AreEqual(1, ways.Count);
            Assert.IsTrue(ways[0].Gives.Single().Chance, "the reward must be marked as a chance");
        }

        [TestMethod]
        public void Outcome_TakesAdd_AndTakeAllStays()
        {
            var o = new Outcome();
            o.Take(7, 2);
            o.Take(7, 3);
            Assert.AreEqual(5, o.Taken(7));
            o.Take(7, -1);
            Assert.AreEqual(-1, o.Takes.Single().Amount);
        }

        [TestMethod]
        public void Outcome_OwnsKeepTheLargerCount_AndLacksContradict()
        {
            var o = new Outcome();
            o.Own(7, 2);
            o.Own(7, 5);
            Assert.AreEqual(5, o.Owns.Single().Amount);
            o.Fewer(7, 4);
            Assert.IsTrue(o.Contradicts(), "owning 5 cannot also be 'fewer than 4'");
        }

        [TestMethod]
        public void Reachable_FollowsGivesAndCraftsOnlyWhenBothIngredientsAreReached()
        {
            var leads = new[] { (From: 1u, To: 2u) }.ToLookup(x => x.From, x => x.To);
            var crafts = new List<(uint Source, uint Target, uint Success, uint Fail)> { (2u, 3u, 4u, 0u) };

            var one = RecipeGuideController.RecipeIndex.Reachable(new uint[] { 1 }, leads, crafts);
            CollectionAssert.AreEquivalent(new uint[] { 1, 2 }, one.ToList());

            var both = RecipeGuideController.RecipeIndex.Reachable(new uint[] { 1, 3 }, leads, crafts);
            Assert.IsTrue(both.Contains(4u), "a recipe makes its result once both ingredients are obtainable");
        }

        [TestMethod]
        public void Reachable_ZeroSlotCountsAsSatisfied()
        {
            var crafts = new List<(uint Source, uint Target, uint Success, uint Fail)> { (2u, 0u, 4u, 0u) };
            var reached = RecipeGuideController.RecipeIndex.Reachable(new uint[] { 2 }, new[] { (From: 9u, To: 9u) }.ToLookup(x => x.From, x => x.To), crafts);
            Assert.IsTrue(reached.Contains(4u));
        }

        [TestMethod]
        public void CostKey_DiffersByLacks()
        {
            var a = new Outcome(); a.Fewer(7, 1);
            var b = new Outcome(); b.Fewer(7, 2);
            Assert.AreNotEqual(a.CostKey(), b.CostKey());
        }
    }
}
