using System.Collections.Generic;
using System.Numerics;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Server.Physics;

namespace ACE.Server.Tests
{
    /// <summary>
    /// PartArray.CenterOffsetCollisionSphere: a creature's single collision sphere lying further from the origin than its
    /// own radius (Sour Grapes on the Grapes model) is moved back under the origin, keeping its height and radius. Spheres
    /// that cover the origin, several spheres and cylinders are left as the model has them.
    /// </summary>
    [TestClass]
    public class OffsetCollisionSphereTests
    {
        private static PartArray WithSpheres(List<Sphere> spheres, int cylinders = 0)
        {
            var setup = new Setup();
            setup.Sphere = spheres;
            setup.NumSphere = spheres.Count;
            setup.CylSphere = new List<CylSphere>();
            for (var i = 0; i < cylinders; i++)
                setup.CylSphere.Add(new CylSphere());
            setup.NumCylsphere = cylinders;
            return new PartArray { Setup = setup };
        }

        [TestMethod]
        public void GrapesSphereIsMovedUnderTheOrigin()
        {
            // the Grapes setup 0x020000F3, read from the DAT: r 0.1 at (0, -0.13, 0.0985)
            var parts = WithSpheres(new List<Sphere> { new Sphere(new Vector3(0, -0.13f, 0.0985f), 0.1f) });

            Assert.IsTrue(parts.CenterOffsetCollisionSphere());

            var sphere = parts.Setup.Sphere[0];
            Assert.AreEqual(Vector3.Zero.X, sphere.Center.X);
            Assert.AreEqual(Vector3.Zero.Y, sphere.Center.Y);
            Assert.AreEqual(0.0985f, sphere.Center.Z, 1e-6f);
            Assert.AreEqual(0.1f, sphere.Radius, 1e-6f);
        }

        [TestMethod]
        public void SphereThatCoversTheOriginIsLeftAlone()
        {
            // Rotten Egg 0x02000607 (centred) and 0x02000710 (off by 0.393 with radius 0.71)
            foreach (var center in new[] { new Vector3(-0.005f, 0.0025f, 0.1465f), new Vector3(0, -0.393f, 0.715f) })
            {
                var parts = WithSpheres(new List<Sphere> { new Sphere(center, center.Z > 0.5f ? 0.71f : 0.149f) });

                Assert.IsFalse(parts.CenterOffsetCollisionSphere());
                Assert.AreEqual(center, parts.Setup.Sphere[0].Center);
            }
        }

        [TestMethod]
        public void SeveralSpheresOrCylindersAreLeftAlone()
        {
            var offset = new Vector3(0, -0.5f, 0.2f);

            var twoSpheres = WithSpheres(new List<Sphere> { new Sphere(offset, 0.1f), new Sphere(Vector3.Zero, 0.1f) });
            Assert.IsFalse(twoSpheres.CenterOffsetCollisionSphere());
            Assert.AreEqual(offset, twoSpheres.Setup.Sphere[0].Center);

            var withCylinder = WithSpheres(new List<Sphere> { new Sphere(offset, 0.1f) }, cylinders: 1);
            Assert.IsFalse(withCylinder.CenterOffsetCollisionSphere());
            Assert.AreEqual(offset, withCylinder.Setup.Sphere[0].Center);
        }

        [TestMethod]
        public void NoSetupIsLeftAlone()
        {
            Assert.IsFalse(new PartArray().CenterOffsetCollisionSphere());
        }
    }
}
