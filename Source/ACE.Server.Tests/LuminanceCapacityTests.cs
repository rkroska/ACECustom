using ACE.Entity.Enum;
using ACE.Server.WorldObjects;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Who is luminance flagged (Player.LuminanceCapacity): the quest's MaximumLuminance, or a mule by rule. 0 = not flagged.
    /// Pure rule; no DB, no player.
    /// </summary>
    [TestClass]
    public class LuminanceCapacityTests
    {
        [TestMethod]
        public void Quest_flag_keeps_its_own_capacity_mule_or_not()
        {
            Assert.AreEqual(1_500_000, Player.LuminanceCapacity(1_500_000, false, HeritageGroup.Aluvian));
            Assert.AreEqual(1_500_000, Player.LuminanceCapacity(1_500_000, true, HeritageGroup.Aluvian));
            Assert.AreEqual(25_000_000, Player.LuminanceCapacity(25_000_000, false, HeritageGroup.Sho));
        }

        [TestMethod]
        public void Unflagged_mule_counts_as_flagged()
        {
            Assert.AreEqual(Player.MuleMaximumLuminance, Player.LuminanceCapacity(null, true, HeritageGroup.Aluvian));
            Assert.AreEqual(Player.MuleMaximumLuminance, Player.LuminanceCapacity(0, true, HeritageGroup.Gharundim));
        }

        [TestMethod]
        public void Unflagged_character_stays_unflagged()
        {
            Assert.AreEqual(0, Player.LuminanceCapacity(null, false, HeritageGroup.Aluvian));
            Assert.AreEqual(0, Player.LuminanceCapacity(0, false, HeritageGroup.Aluvian));
        }

        [TestMethod]
        public void Olthoi_player_is_not_a_mule_here()
        {
            Assert.AreEqual(0, Player.LuminanceCapacity(null, true, HeritageGroup.Olthoi));
            Assert.AreEqual(0, Player.LuminanceCapacity(null, true, HeritageGroup.OlthoiAcid));
        }
    }
}
