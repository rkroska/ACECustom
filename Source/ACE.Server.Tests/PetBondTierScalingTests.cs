using ACE.Server.Entity;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    [TestClass]
    public class PetBondTierScalingTests
    {
        [TestMethod]
        [DataRow(12, 1000.0)]
        [DataRow(15, 1103.8)]
        [DataRow(25, 1449.8)]
        public void BondNeeded_StepsPerTier(int tier, double expected)
        {
            Assert.AreEqual(expected, PetBondTierScaling.BondNeeded(tier, 1000.0, 34.6), 0.001);
        }

        [TestMethod]
        public void BondNeeded_BadSettings_ScaleNoPet()
        {
            Assert.IsTrue(double.IsPositiveInfinity(PetBondTierScaling.BondNeeded(12, 0.0, 0.0)));
            Assert.IsTrue(double.IsPositiveInfinity(PetBondTierScaling.BondNeeded(25, -500.0, 1.0)));
            Assert.IsTrue(double.IsPositiveInfinity(PetBondTierScaling.BondNeeded(12, double.NaN, 34.6)));
            Assert.IsTrue(double.IsPositiveInfinity(PetBondTierScaling.BondNeeded(15, 1000.0, -346.0)));
            Assert.AreEqual(1.0, PetBondTierScaling.Multiplier(5.9, 1450, PetBondTierScaling.BondNeeded(15, 1000.0, -346.0), 100));
        }

        [TestMethod]
        public void Gap_MatchesTheMeasuredTiers()
        {
            // regular monsters, live zone numbers of 2026-11-29: tier 11 takes x0.275 with rating 0
            Assert.AreEqual(2.90, PetBondTierScaling.Gap(0.275, 0, 0.1935, 104), 0.01);   // tier 12
            Assert.AreEqual(5.89, PetBondTierScaling.Gap(0.275, 0, 0.416, 791), 0.01);    // tier 15
            Assert.AreEqual(44.1, PetBondTierScaling.Gap(0.275, 0, 1.202, 19182), 0.1);   // tier 25
        }

        [TestMethod]
        public void Gap_NeverBelowOne_AndOneOnBadInput()
        {
            Assert.AreEqual(1.0, PetBondTierScaling.Gap(0.275, 0, 0.275, 0));
            Assert.AreEqual(1.0, PetBondTierScaling.Gap(0.275, 0, 2.0, 0));       // softer than the reference: no penalty
            Assert.AreEqual(1.0, PetBondTierScaling.Gap(0, 0, 0.2, 100));
            Assert.AreEqual(1.0, PetBondTierScaling.Gap(0.275, 0, 0, 100));
            Assert.AreEqual(1.0, PetBondTierScaling.Gap(double.NaN, 0, 0.2, 100));
            Assert.AreEqual(2.0, PetBondTierScaling.Gap(1.0, -50, 0.5, -50), 1e-9); // negative ratings read as 0
        }

        [TestMethod]
        public void Multiplier_ClosesTheGapInStepWithBond()
        {
            Assert.AreEqual(1.0, PetBondTierScaling.Multiplier(5.9, 0, 1104, 100));
            Assert.AreEqual(System.Math.Sqrt(5.9), PetBondTierScaling.Multiplier(5.9, 552, 1104, 100), 1e-9);
            Assert.AreEqual(5.9, PetBondTierScaling.Multiplier(5.9, 1104, 1104, 100), 1e-9);
            Assert.AreEqual(5.9, PetBondTierScaling.Multiplier(5.9, 5000, 1104, 100), 1e-9); // never more than the gap
        }

        [TestMethod]
        public void Multiplier_RespectsMaxGap_AndBadInput()
        {
            Assert.AreEqual(10.0, PetBondTierScaling.Multiplier(44.1, 1450, 1450, 10), 1e-9);
            Assert.AreEqual(1.0, PetBondTierScaling.Multiplier(1.0, 1450, 1450, 100));
            Assert.AreEqual(1.0, PetBondTierScaling.Multiplier(0.5, 1450, 1450, 100));
            Assert.AreEqual(1.0, PetBondTierScaling.Multiplier(double.NaN, 1450, 1450, 100));
            Assert.AreEqual(1.0, PetBondTierScaling.Multiplier(5.0, 10, 0, 100));            // unusable threshold: no bonus
            Assert.AreEqual(1.0, PetBondTierScaling.Multiplier(44.1, 1450, 1450, 0));       // max gap 0 means off, not unlimited
            Assert.AreEqual(1.0, PetBondTierScaling.Multiplier(44.1, 1450, 1450, double.NaN));
        }
    }
}
