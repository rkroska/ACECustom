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
            => AccountKillRates.Build(Own, h => memory.Where(r => r.Hour == h), (_, _, _) => saved.ToList(), Now);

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
            }, Now);

            CollectionAssert.AreEquivalent(new[] { Mine, AlsoMine }, asked.ToArray());
            Assert.AreEqual(NowHour - 1, to, "the running hour is not asked for");
            Assert.AreEqual(NowHour - AccountKillRates.WindowHours, from);
        }

        [TestMethod]
        public void AccountWithoutCharactersReadsNothing()
        {
            var report = AccountKillRates.Build(new Dictionary<uint, string>(),
                _ => throw new AssertFailedException("memory read"), (_, _, _) => throw new AssertFailedException("database read"), Now);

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
                (_, _, _) => throw new InvalidOperationException("down"), Now);

            Assert.IsTrue(report.HistoryUnavailable);
            Assert.AreEqual(4, report.Characters.Single().Week);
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
