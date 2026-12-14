using Microsoft.VisualStudio.TestTools.UnitTesting;
using ACE.Common;

namespace ACE.Server.Tests
{
    [TestClass]
    public class DatabaseSaveParallelismTests
    {
        [TestMethod]
        public void DefaultIsFour()
        {
            Assert.AreEqual(4, new ThreadConfiguration().SaveParallelOptions.MaxDegreeOfParallelism);
        }

        [TestMethod]
        public void ValuesBelowOneAreClampedToOne()
        {
            var cfg = new ThreadConfiguration { DatabaseSaveParallelism = 0 };
            Assert.AreEqual(1, cfg.SaveParallelOptions.MaxDegreeOfParallelism);
            cfg.DatabaseSaveParallelism = -5;
            Assert.AreEqual(1, cfg.SaveParallelOptions.MaxDegreeOfParallelism);
            cfg.DatabaseSaveParallelism = 6;
            Assert.AreEqual(6, cfg.SaveParallelOptions.MaxDegreeOfParallelism);
        }
    }
}
