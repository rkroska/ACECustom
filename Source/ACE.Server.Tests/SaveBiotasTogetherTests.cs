using System;
using System.Collections.Generic;
using System.Threading;

using ACE.Database;
using ACE.Entity.Models;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>The queued save of two characters together (a bank transfer to an offline character): retries, one callback.</summary>
    [TestClass]
    public class SaveBiotasTogetherTests
    {
        /// <summary>No database: fails the first <c>failures</c> saves, by returning false or by throwing.</summary>
        private class FailingDatabase(int failures, bool throws) : ShardDatabase
        {
            public readonly List<uint[]> Saves = new();

            public override bool SaveBiotasTogether(IReadOnlyList<(Biota biota, ReaderWriterLockSlim rwLock)> biotas)
            {
                Saves.Add([biotas[0].biota.Id, biotas[1].biota.Id]);
                if (Saves.Count > failures)
                    return true;
                if (throws)
                    throw new InvalidOperationException("forced");
                return false;
            }
        }

        private static Biota NewBiota(uint id) => new() { Id = id, WeenieClassId = 1, WeenieType = ACE.Entity.Enum.WeenieType.Creature };

        private static (FailingDatabase Database, List<bool> Results) Run(int failures, bool throws)
        {
            var database = new FailingDatabase(failures, throws);
            var queue = new SerializedShardDatabase(database);
            var results = new List<bool>();

            queue.SaveBiotasTogether([(NewBiota(1), new ReaderWriterLockSlim()), (NewBiota(2), new ReaderWriterLockSlim())], results.Add);
            queue.Start();
            queue.Stop();   // runs what is queued first

            foreach (var save in database.Saves)
                CollectionAssert.AreEqual(new uint[] { 1, 2 }, save, "every attempt saves both");
            return (database, results);
        }

        [TestMethod]
        [DataRow(0, false, 1)]
        [DataRow(1, false, 2)]
        [DataRow(2, false, 3)]
        [DataRow(2, true, 3)]
        public void AFailedSave_IsRetriedForBoth(int failures, bool throws, int expectedSaves)
        {
            var (database, results) = Run(failures, throws);

            Assert.AreEqual(expectedSaves, database.Saves.Count);
            CollectionAssert.AreEqual(new[] { true }, results);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void SaveThatKeepsFailing_ReportsFailureOnce(bool throws)
        {
            var (database, results) = Run(int.MaxValue, throws);

            Assert.AreEqual(SerializedShardDatabase.SaveTogetherAttempts, database.Saves.Count);
            CollectionAssert.AreEqual(new[] { false }, results);
        }
    }
}
