using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using ACE.Server.Controllers;
using ACE.Server.Managers.ZoneControl;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// The portal dashboard: a player only ever sees their own account's characters, finished hours only, and none of the
    /// staff report's judgements. Pure rules: no server state.
    /// </summary>
    [TestClass]
    public class AccountDashboardTests
    {
        private const uint Mine = 100, AlsoMine = 101, Theirs = 200;

        /// <summary>12:30 UTC on some day.</summary>
        private const long Now = 20_000L * 86400 + 12 * 3600 + 1800;

        private static readonly long NowHour = Now / 3600;

        private static readonly Dictionary<uint, string> Own = new() { [Mine] = "Mine", [AlsoMine] = "Also Mine" };

        private static KillRateStore.HourRecord Hour(uint guid, long hour, int kills, long run = 1, KillStyle style = KillStyle.Melee)
        {
            var tiers = new int[KillRateStore.TierCount];
            tiers[1] = kills;
            var styles = new int[KillRateStore.StyleCount];
            styles[(int)style] = kills;
            return new KillRateStore.HourRecord { Guid = guid, Name = "saved name", Hour = hour, RunId = run, Kills = tiers, Styles = styles };
        }

        private static AccountKillRates.Report Build(IEnumerable<KillRateStore.HourRecord> memory, params KillRateStore.HourRecord[] saved)
            => AccountKillRates.Build(Own, h => memory.Where(r => r.Hour == h), (_, _, _) => saved.ToList(), (_, _, _) => new(), Now);

        [TestMethod]
        public void OtherAccountsCharactersNeverAppear_FromMemoryOrDatabase()
        {
            var report = Build(new[] { Hour(Theirs, NowHour - 1, 500), Hour(Mine, NowHour - 1, 5) },
                Hour(Theirs, NowHour - 2, 900), Hour(AlsoMine, NowHour - 2, 7));

            CollectionAssert.AreEquivalent(new[] { Mine, AlsoMine }, report.Characters.Select(c => c.Guid).ToArray());
            Assert.AreEqual(12, report.Characters.Sum(c => c.Week));
        }

        [TestMethod]
        public void DatabaseIsAskedForTheAccountsCharactersOnly()
        {
            IReadOnlyCollection<uint> asked = null;
            long from = 0, to = 0;
            AccountKillRates.Build(Own, _ => Array.Empty<KillRateStore.HourRecord>(), (f, t, ids) =>
            {
                (from, to, asked) = (f, t, ids);
                return new List<KillRateStore.HourRecord>();
            }, (_, _, _) => new(), Now);

            CollectionAssert.AreEquivalent(new[] { Mine, AlsoMine }, asked.ToArray());
            Assert.AreEqual(NowHour - 1, to, "the running hour is not asked for");
            Assert.AreEqual(NowHour - AccountKillRates.WindowHours, from);
        }

        [TestMethod]
        public void AccountWithoutCharactersReadsNothing()
        {
            var report = AccountKillRates.Build(new Dictionary<uint, string>(),
                _ => throw new AssertFailedException("memory read"), (_, _, _) => throw new AssertFailedException("database read"),
                (_, _, _) => throw new AssertFailedException("luminance read"), Now);

            Assert.AreEqual(0, report.Characters.Count);
            Assert.AreEqual(0, KillRateHistory.LoadFor(0, 1, Array.Empty<uint>()).Count);
        }

        [TestMethod]
        public void RunningHourIsLeftOut()
        {
            var report = Build(new[] { Hour(Mine, NowHour, 50), Hour(Mine, NowHour - 1, 3) }, Hour(AlsoMine, NowHour, 40));

            Assert.AreEqual(1, report.Characters.Count);
            Assert.AreEqual(3, report.Characters[0].Week);
            Assert.AreEqual(AccountKillRates.RecentHours, report.Characters[0].Recent.Count);
            Assert.AreEqual((NowHour - 1) * 3600, report.Characters[0].Recent[^1].Start);
        }

        [TestMethod]
        public void TodayAverageStylesAndRestartedHours()
        {
            var yesterday = NowHour / 24 * 24 - 1;
            // the same hour from two server runs adds up; the copy of run 2 still in memory counts once
            var report = Build(new[] { Hour(Mine, NowHour - 1, 60, run: 2, style: KillStyle.War) },
                Hour(Mine, NowHour - 1, 40, run: 1), Hour(Mine, NowHour - 1, 60, run: 2, style: KillStyle.War), Hour(Mine, yesterday, 50));
            var c = report.Characters.Single();

            Assert.AreEqual("Mine", c.Name, "the character's current name, not the one saved with the row");
            Assert.AreEqual(100, c.Today);
            Assert.AreEqual(150, c.Week);
            Assert.AreEqual(75, c.AveragePerHour);
            Assert.AreEqual(90, c.Styles["Melee"]);
            Assert.AreEqual(60, c.Styles["War"]);
        }

        [TestMethod]
        public void UnreadableHistoryStillShowsMemory()
        {
            var report = AccountKillRates.Build(Own, h => h == NowHour - 1 ? new[] { Hour(Mine, h, 4) } : Array.Empty<KillRateStore.HourRecord>(),
                (_, _, _) => throw new InvalidOperationException("down"), (_, _, _) => new(), Now);

            Assert.IsTrue(report.HistoryUnavailable);
            Assert.AreEqual(4, report.Characters.Single().Week);
        }

        private static AccountKillRates.Report WithLuminance(IEnumerable<KillRateStore.HourRecord> kills,
            params (long Hour, uint Guid, long Amount)[] rows)
            => AccountKillRates.Build(Own, h => kills.Where(r => r.Hour == h), (_, _, _) => new(), (_, _, _) => rows.ToList(), Now);

        private static (long Hour, uint Guid, long Amount) Covered(long hour) => (hour, LumRateStore.CoverageId, 0);

        [TestMethod]
        public void LuminanceHours_NotRecordedIsNotZero()
        {
            var c = WithLuminance(new[] { Hour(Mine, NowHour - 1, 5), Hour(Mine, NowHour - 3, 5) },
                Covered(NowHour - 1), Covered(NowHour - 2), (NowHour - 1, Mine, 700)).Characters.Single();

            Assert.AreEqual(700L, c.Recent[^1].Luminance);
            Assert.AreEqual(0L, c.Recent[^2].Luminance, "recorded and nothing earned");
            Assert.IsNull(c.Recent[^3].Luminance, "kills from before recording");
            Assert.AreEqual(700L, c.TodayLuminance);
        }

        [TestMethod]
        public void LuminanceFromFellowsAloneStillListsTheCharacter_OnlyForThisAccount()
        {
            var report = WithLuminance(Array.Empty<KillRateStore.HourRecord>(),
                Covered(NowHour - 1), (NowHour - 1, AlsoMine, 40), (NowHour - 1, Theirs, 900), (NowHour, Mine, 5));

            var c = report.Characters.Single();
            Assert.AreEqual(AlsoMine, c.Guid);
            Assert.AreEqual(0, c.Week);
            Assert.AreEqual(0, c.AveragePerHour);
            Assert.AreEqual(40L, c.Recent[^1].Luminance);
        }

        [TestMethod]
        public void UnreadableLuminanceStillShowsKills()
        {
            var report = AccountKillRates.Build(Own, h => h == NowHour - 1 ? new[] { Hour(Mine, h, 4) } : Array.Empty<KillRateStore.HourRecord>(),
                (_, _, _) => new(), (_, _, _) => throw new InvalidOperationException("down"), Now);

            Assert.IsTrue(report.HistoryUnavailable);
            Assert.AreEqual(4, report.Characters.Single().Week);
            Assert.IsNull(report.Characters.Single().TodayLuminance);
        }

        private sealed class MemoryLum : ILumRateStorage
        {
            public readonly Dictionary<(long Hour, uint Guid), long> Rows = new();
            public bool Down;
            /// <summary>The next write is saved but reports that its commit failed.</summary>
            public bool LoseReply;
            /// <summary>The next write is not saved and reports that its commit failed.</summary>
            public bool LoseWrite;

            public readonly HashSet<Guid> Batches = new();
            public int Writes;

            public bool Add(Guid batchId, IReadOnlyCollection<(long Hour, uint Guid, long Amount)> amounts, IReadOnlyCollection<long> covered)
            {
                Writes++;
                if (Down)
                    throw new InvalidOperationException("down");
                if (LoseWrite)
                {
                    LoseWrite = false;
                    throw new LumCommitUnknownException(new InvalidOperationException("connection lost"));
                }
                if (!Batches.Add(batchId))
                    return false;
                foreach (var (hour, guid, amount) in amounts)
                    Rows[(hour, guid)] = Rows.GetValueOrDefault((hour, guid)) + amount;
                foreach (var hour in covered)
                    Rows.TryAdd((hour, LumRateStore.CoverageId), 0);
                if (LoseReply)
                {
                    LoseReply = false;
                    throw new LumCommitUnknownException(new InvalidOperationException("connection lost"));
                }
                return true;
            }

            public List<(long Hour, uint Guid, long Amount)> Load(long fromHour, long toHour, IReadOnlyCollection<uint> characterIds)
                => Rows.Where(r => characterIds.Contains(r.Key.Guid) && r.Key.Hour >= fromHour && r.Key.Hour <= toHour)
                    .Select(r => (r.Key.Hour, r.Key.Guid, r.Value)).ToList();
        }

        [TestMethod]
        public void LuminanceLoad_ReturnsCoverageEvenForNoCharacters()
        {
            var storage = new MemoryLum();
            var store = new LumRateStore(storage);
            var hour = NowHour * 3600;
            store.Start(hour - 1);
            store.Record(Mine, 10, hour + 10);
            store.Flush(hour + 3601);

            CollectionAssert.AreEqual(new[] { (NowHour, LumRateStore.CoverageId, 0L) }, store.Load(NowHour, NowHour, Array.Empty<uint>()));
            CollectionAssert.AreEqual(new[] { (NowHour, LumRateStore.CoverageId, 0L) }, store.Load(NowHour, NowHour, null));
            Assert.AreEqual(2, store.Load(NowHour, NowHour, new[] { Mine, LumRateStore.CoverageId }).Count, "coverage once");
        }

        [TestMethod]
        public void LuminanceRecorder_AddsUpPerHourAndKeepsAmountsWhileTheDatabaseIsDown()
        {
            var storage = new MemoryLum { Down = true };
            var store = new LumRateStore(storage);
            var hour = NowHour * 3600;
            store.Record(Mine, 10, hour);
            store.Record(Mine, 5, hour + 1);
            store.Record(Mine, -3, hour + 1);
            store.Record(Mine, 7, hour + 3600);
            store.Flush(hour + 3601);
            Assert.AreEqual(0, storage.Rows.Count);

            storage.Down = false;
            store.Record(Mine, 1, hour + 3602);
            store.Flush(hour + 3603);
            store.Flush(hour + 3604);

            Assert.AreEqual(15, storage.Rows[(NowHour, Mine)]);
            Assert.AreEqual(8, storage.Rows[(NowHour + 1, Mine)]);
        }

        [TestMethod]
        public void LuminanceRecorder_NeverRepeatsAWriteThatMayHaveBeenSaved()
        {
            var storage = new MemoryLum { LoseReply = true };
            var store = new LumRateStore(storage);
            var hour = NowHour * 3600;
            store.Record(Mine, 10, hour);
            store.Flush(hour + 1);
            store.Flush(hour + 2);

            Assert.AreEqual(2, storage.Writes, "the unsure save was sent again");
            Assert.AreEqual(10, storage.Rows[(NowHour, Mine)], "and counted once");
        }

        [TestMethod]
        public void LuminanceRecorder_CoversOnlyHoursItSawTheStartOf()
        {
            var storage = new MemoryLum { Down = true };
            var store = new LumRateStore(storage);
            var hour = NowHour * 3600;
            store.Start(hour + 600);
            store.Flush(hour + 660);
            // two hours pass without a successful write: nothing is lost
            store.Flush(hour + 3660);
            storage.Down = false;
            store.Flush(hour + 7260);
            // an hour is marked only once it has ended: NowHour + 2 is still running
            CollectionAssert.AreEqual(new[] { NowHour + 1 }, Covered(storage));
            store.Flush(hour + 10860);

            CollectionAssert.AreEqual(new[] { NowHour + 1, NowHour + 2 }, Covered(storage));
        }

        private static long[] Covered(MemoryLum storage) =>
            storage.Rows.Keys.Where(k => k.Guid == LumRateStore.CoverageId).Select(k => k.Hour).OrderBy(h => h).ToArray();

        [TestMethod]
        public void LuminanceRecorder_NeverMarksAnHourStillRunning()
        {
            var storage = new MemoryLum();
            var store = new LumRateStore(storage);
            var hour = NowHour * 3600;
            store.Start(hour - 1);
            store.Flush(hour + 1800);
            Assert.AreEqual(0, Covered(storage).Length);
            store.Flush(hour + 3601);
            CollectionAssert.AreEqual(new[] { NowHour }, Covered(storage));
        }

        [TestMethod]
        public void LuminanceRecorder_SendsALostSaveAgain_AndStillMarksItsHour()
        {
            var storage = new MemoryLum();
            var store = new LumRateStore(storage);
            var hour = NowHour * 3600;
            store.Start(hour - 1);
            store.Record(Mine, 10, hour + 10);
            storage.LoseWrite = true;
            store.Flush(hour + 60);
            store.Record(Mine, 4, hour + 3610);
            store.Flush(hour + 3660);
            store.Flush(hour + 7260);

            CollectionAssert.AreEqual(new[] { NowHour, NowHour + 1 }, Covered(storage));
            Assert.AreEqual(10, storage.Rows[(NowHour, Mine)]);
            Assert.AreEqual(4, storage.Rows[(NowHour + 1, Mine)]);
        }

        [TestMethod]
        public void LuminanceRecorder_WritesNothingNewerUntilALostSaveIsSettled_ThenGivesUpOnIt()
        {
            var storage = new MemoryLum();
            var store = new LumRateStore(storage);
            var hour = NowHour * 3600;
            store.Start(hour - 1);
            store.Record(Mine, 10, hour + 10);
            storage.LoseWrite = true;
            store.Flush(hour + 60);
            storage.Down = true;
            store.Record(Mine, 4, hour + 3610);
            store.Flush(hour + 3660);
            storage.Down = false;
            storage.LoseWrite = true;   // the resend's reply is lost too: still unsettled
            store.Flush(hour + 3720);
            Assert.AreEqual(0, storage.Rows.Count, "nothing gets ahead of the unsettled save");

            // never settled within RetryHours: dropped, and the 4 waiting behind it is written
            storage.Down = true;
            store.Flush(hour + 3780);
            storage.Down = false;
            store.Flush(hour + (LumRateStore.RetryHours + 1) * 3600L + 60);

            Assert.IsFalse(storage.Rows.ContainsKey((NowHour, Mine)));
            Assert.AreEqual(4, storage.Rows[(NowHour + 1, Mine)]);
            Assert.IsFalse(Covered(storage).Contains(NowHour), "an hour that may lack amounts is never marked");
        }

        [TestMethod]
        public void CharacterFilterNamesOneParameterPerCharacter()
            => Assert.AreEqual(" AND character_id IN (@c0, @c1, @c2)", KillRateHistory.CharacterFilter(3));

        [TestMethod]
        public void ReportCarriesNoStaffJudgements()
        {
            var names = new[] { typeof(AccountKillRates.Report), typeof(AccountKillRates.Character), typeof(AccountKillRates.Hour) }
                .SelectMany(t => t.GetProperties()).Select(p => p.Name).ToList();

            foreach (var word in new[] { "Clean", "Part", "Steady", "First", "Last", "Threshold", "Share", "Rank" })
                Assert.IsFalse(names.Any(n => n.Contains(word, StringComparison.OrdinalIgnoreCase)), word);
        }

        [TestMethod]
        public void DashboardRequestsTakeNoInput()
        {
            var actions = typeof(DashboardController).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);

            Assert.AreEqual(2, actions.Length);
            Assert.IsTrue(actions.All(a => a.GetParameters().Length == 0), "a player must not be able to name a character");
        }

        [TestMethod]
        public void CacheIsPerAccountAndExpires()
        {
            var time = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var cache = new AccountCache<string>(TimeSpan.FromSeconds(60), () => time);

            Assert.AreEqual("one", cache.Get(1, () => "one"));
            Assert.AreEqual("two", cache.Get(2, () => "two"));
            Assert.AreEqual("one", cache.Get(1, () => "again"));
            time = time.AddSeconds(61);
            Assert.AreEqual("again", cache.Get(1, () => "again"));
        }

        [TestMethod]
        public void CacheDoesNotKeepAFailure()
        {
            var cache = new AccountCache<string>(TimeSpan.FromSeconds(60));

            Assert.ThrowsExactly<InvalidOperationException>(() => cache.Get(1, () => throw new InvalidOperationException()));
            Assert.AreEqual("ok", cache.Get(1, () => "ok"));
        }
    }
}
