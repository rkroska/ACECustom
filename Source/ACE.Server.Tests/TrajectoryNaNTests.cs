using System;
using System.Numerics;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Server.Factories;
using ACE.Server.Physics;

namespace ACE.Server.Tests
{
    [TestClass]
    public class TrajectoryNaNTests
    {
        private const float Gravity = 9.8f;

        /// <summary>
        /// 2026-11-23: with fewer than four real quartic roots (fast targets) the solver read SolveQuartic's NaN slots,
        /// which Array.Sort puts first, and returned a NaN velocity - 441 of these 20,000 shots before the fix.
        /// Every solution must now be a real velocity that actually meets the moving target.
        /// </summary>
        [TestMethod]
        public void FastMovingTargets_GiveRealSolutions_ThatIntercept()
        {
            var rng = new Random(2);
            int solved = 0;

            for (int i = 0; i < 20000; i++)
            {
                var origin = new Vector3(0, 0, 1.2f);
                var dist = (float)(5 + rng.NextDouble() * 55);
                var ang = rng.NextDouble() * Math.PI * 2;
                var target = origin + new Vector3((float)(Math.Cos(ang) * dist), (float)(Math.Sin(ang) * dist), (float)((rng.NextDouble() * 2 - 1) * 4));
                var vel = new Vector3((float)((rng.NextDouble() * 2 - 1) * 60), (float)((rng.NextDouble() * 2 - 1) * 60), (float)((rng.NextDouble() * 2 - 1) * 12));

                var n = Trajectory.solve_ballistic_arc(origin, 30f, target, vel, Gravity, out var s0, out _, out var t);
                if (n == 0)
                    continue;   // no solution: the caller treats Vector3.Zero as out of range

                solved++;
                Assert.IsFalse(float.IsNaN(s0.X) || float.IsNaN(s0.Y) || float.IsNaN(s0.Z), $"shot {i}: NaN velocity {s0}");
                Assert.IsTrue(t > 0, $"shot {i}: time {t}");

                // the arrow's position at time t must equal the target's
                var arrow = origin + s0 * t + new Vector3(0, 0, -0.5f * Gravity * t * t);
                var meet = target + vel * t;
                Assert.IsTrue(Vector3.Distance(arrow, meet) < 0.05f * Math.Max(1f, Vector3.Distance(origin, meet)), $"shot {i}: misses by {Vector3.Distance(arrow, meet)}");

                // Any positive t "intercepts" by construction ((H+P*t)/t), so the intercept check alone cannot catch a wrong
                // root. A real impact time also gives a launch speed equal to the projectile speed.
                Assert.AreEqual(30f, s0.Length(), 1.5f, $"shot {i}: launch speed {s0.Length()} is not the projectile speed (t {t})");
            }

            Assert.IsTrue(solved > 1000, $"only {solved} shots had a solution; the probe needs real cases");
        }

        [TestMethod]
        public void NormalTargets_StillSolveAndIntercept()
        {
            var origin = new Vector3(0, 0, 1.2f);
            var target = new Vector3(30, 10, 0);
            var vel = new Vector3(2, -1, 0);

            var n = Trajectory.solve_ballistic_arc(origin, 30f, target, vel, Gravity, out var s0, out _, out var t);

            Assert.IsTrue(n > 0);
            var arrow = origin + s0 * t + new Vector3(0, 0, -0.5f * Gravity * t * t);
            Assert.IsTrue(Vector3.Distance(arrow, target + vel * t) < 0.05f);
            // (the launch speed comes out within ~1-2% of 30 - the quartic's own precision, unchanged by this fix)
            Assert.AreEqual(30f, s0.Length(), 1f, "launch speed is about the projectile speed");
        }

        /// <summary>
        /// The quartic's gravity terms had the opposite sign to the velocity rebuilt from its roots, so a target moving
        /// vertically, or well above or below, got an arc launched at the wrong speed (about 32.6 for 30).
        /// </summary>
        [TestMethod]
        public void VerticallyMovingTarget_LaunchesAtProjectileSpeed()
        {
            var origin = new Vector3(0, 0, 1.2f);
            var target = new Vector3(25, 5, -8);
            var vel = new Vector3(3, 0, 6);

            var n = Trajectory.solve_ballistic_arc(origin, 30f, target, vel, Gravity, out var s0, out _, out var t);

            Assert.IsTrue(n > 0);
            var arrow = origin + s0 * t + new Vector3(0, 0, -0.5f * Gravity * t * t);
            Assert.IsTrue(Vector3.Distance(arrow, target + vel * t) < 0.05f);
            Assert.AreEqual(30f, s0.Length(), 0.3f, "launch speed is the projectile speed");
        }

        [TestMethod]
        public void IsFinite_RejectsNaNAndInfinity()
        {
            Assert.IsTrue(ACE.Server.Physics.Extensions.Vector3Extensions.IsFinite(new Vector3(1, -2, 3)));
            Assert.IsFalse(ACE.Server.Physics.Extensions.Vector3Extensions.IsFinite(new Vector3(float.NaN, 0, 0)));
            Assert.IsFalse(ACE.Server.Physics.Extensions.Vector3Extensions.IsFinite(new Vector3(0, float.PositiveInfinity, 0)));
            Assert.IsFalse(ACE.Server.Physics.Extensions.Vector3Extensions.IsFinite(new Vector3(0, 0, float.NegativeInfinity)));
        }
    }

    [TestClass]
    public class ZoneSetRejectSampleTests
    {
        /// <summary>
        /// A shield is ~4.6% of a stock armor roll (2026-11-23). With 50 tries, 9.6% of shield slots dropped nothing.
        /// The try count must make a miss practically impossible.
        /// </summary>
        [TestMethod]
        public void ShieldSlot_MissChance_IsNegligible()
        {
            var miss = Math.Pow(1 - 0.046, LootGenerationFactory.ZoneSetRejectSampleAttempts);
            Assert.IsTrue(miss < 1e-9, $"a shield slot would still come up empty {miss:P6} of the time");
            Assert.IsTrue(Math.Pow(1 - 0.046, 50) > 0.09, "sanity: the old count missed ~9.6%");
        }
    }
}
