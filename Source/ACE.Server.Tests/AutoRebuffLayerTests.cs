using System.Collections.Generic;
using ACE.Entity.Models;
using ACE.Server.WorldObjects.Managers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Auto-Rebuff Charm: NeedsRebuff must judge a buff by its longest-lasting layer, the player's own layers first. Reading the first layer meant an old layer
    /// under 60 minutes made the charm recast every 5 seconds even though a newer layer had hours left.
    /// </summary>
    [TestClass]
    public class AutoRebuffLayerTests
    {
        private static PropertiesEnchantmentRegistry Layer(ushort id, double duration, double startTime) => new PropertiesEnchantmentRegistry
        {
            SpellId = 1, LayerId = id, Duration = duration, StartTime = startTime,
        };

        [TestMethod]
        public void NewerLayerWithTimeLeft_BeatsOldLayerNearExpiry()
        {
            var old = Layer(1, 5400, -5000);     // 400 s left
            var fresh = Layer(2, 5400, -100);    // 5300 s left
            Assert.AreSame(fresh, EnchantmentManager.PickLongestLasting(new[] { old, fresh }));
            Assert.AreSame(fresh, EnchantmentManager.PickLongestLasting(new[] { fresh, old }));
        }

        [TestMethod]
        public void OldLayerCanBeTheLongestLasting()
        {
            // a zone bonus can make an older layer outlast a newer one
            var old = Layer(1, 24300, -1000);    // 23300 s left
            var fresh = Layer(2, 5400, -100);    // 5300 s left
            Assert.AreSame(old, EnchantmentManager.PickLongestLasting(new[] { old, fresh }));
        }

        [TestMethod]
        public void PermanentLayer_CountsAsLongest()
        {
            var timed = Layer(1, 5400, -100);
            var permanent = Layer(2, -1.0, 0);
            Assert.AreSame(permanent, EnchantmentManager.PickLongestLasting(new[] { timed, permanent }));
        }

        [TestMethod]
        public void OwnLayerExpiring_IsNotHiddenByAnotherCastersPermanentLayer()
        {
            var own = Layer(1, 5400, -5000);     // 400 s left, cast by the player (7)
            own.CasterObjectId = 7;
            var item = Layer(2, -1.0, 0);        // permanent, cast by an equipped item (9)
            item.CasterObjectId = 9;
            Assert.AreSame(own, EnchantmentManager.PickLongestLasting(new[] { own, item }, 7));
            Assert.AreSame(item, EnchantmentManager.PickLongestLasting(new[] { own, item }));
        }

        [TestMethod]
        public void NoOwnLayer_FallsBackToTheLongestOfAll()
        {
            var a = Layer(1, 5400, -5000);
            a.CasterObjectId = 9;
            var b = Layer(2, 5400, -100);
            b.CasterObjectId = 11;
            Assert.AreSame(b, EnchantmentManager.PickLongestLasting(new[] { a, b }, 7));
        }

        [TestMethod]
        public void NoLayers_ReturnsNull()
        {
            Assert.IsNull(EnchantmentManager.PickLongestLasting(new List<PropertiesEnchantmentRegistry>()));
            Assert.IsNull(EnchantmentManager.PickLongestLasting(null));
        }
    }
}
