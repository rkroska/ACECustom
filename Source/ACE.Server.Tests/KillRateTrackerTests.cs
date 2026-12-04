using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using ACE.Entity.Enum;
using ACE.Server.Command.Handlers;
using ACE.Server.Managers.ZoneControl;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// Staff kill rates (owner 2026-11-26): KillRateStore's in-memory per-character, per-clock-hour T10+ kill counts and the
    /// rules that turn them into the /killrate and portal numbers - hour rollover, the 48-hour ring, per-tier counts, part
    /// hours, and the own-tier average over clean hours. No DB, no world.
    /// </summary>
    [TestClass]
    public class KillRateTrackerTests
    {
        private const uint Og = 0x50000001;
        private const uint Nerd = 0x50000002;

        /// <summary>2026-11-26 06:00:00 UTC.</summary>
        private static readonly long H6 = new DateTimeOffset(2026, 11, 26, 6, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        private static long Hour => KillRateStore.HourOf(H6);

        private static long At(int hoursAfter6, int minutes, int seconds = 0) => H6 + hoursAfter6 * 3600L + minutes * 60L + seconds;

        /// <summary><paramref name="count"/> kills at <paramref name="tier"/> spread evenly over a whole hour (first at :00, last at :59:59).</summary>
        private static void FullHour(KillRateStore store, uint guid, string name, int tier, int count, int hoursAfter6)
        {
            for (var i = 0; i < count; i++)
                store.Record(guid, name, tier, At(hoursAfter6, 0) + (count == 1 ? 0 : i * 3599L / (count - 1)));
        }

        // ---- counting and rollover ---------------------------------------------------------------------------------

        [TestMethod]
        public void Counts_Per_Tier_And_Ignores_Tiers_Outside_T10_T25()
        {
            var store = new KillRateStore();
            store.Record(Og, "Og", 15, At(0, 1));
            store.Record(Og, "Og", 15, At(0, 2));
            store.Record(Og, "Og", 14, At(0, 3));
            store.Record(Og, "Og", 10, At(0, 4));
            Assert.IsNull(store.Record(Og, "Og", 9, At(0, 5)), "below T10 is not counted");
            Assert.IsNull(store.Record(Og, "Og", 0, At(0, 5)), "tier 0 (not a counted kill) is not counted");
            Assert.IsNull(store.Record(Og, "Og", 26, At(0, 5)), "past T25 is not counted");

            var hour = store.Report(At(0, 30), 1).Single().Hours.Single();
            Assert.AreEqual(4, hour.Total);
            CollectionAssert.AreEqual(new[] { 10, 14, 15 }, hour.ByTier.Keys.ToArray());
            Assert.AreEqual(2, hour.ByTier[15]);
            Assert.AreEqual(1, hour.ByTier[14]);
            Assert.AreEqual(1, hour.ByTier[10]);
            Assert.AreEqual(At(0, 1), hour.First);
            Assert.AreEqual(At(0, 4), hour.Last);
        }

        [TestMethod]
        public void Only_T11_Zone_Kills_And_Thaelaryn_Kills_Are_Tracked()
        {
            Assert.AreEqual(15, KillRateStore.TrackedTier(15, null), "a T11+ zone kill keeps its tier");
            Assert.AreEqual(10, KillRateStore.TrackedTier(0, "t10"), "Thaelaryn Island counts as T10");
            Assert.AreEqual(0, KillRateStore.TrackedTier(0, "vod"), "the Valley of Death is not counted");
            Assert.AreEqual(0, KillRateStore.TrackedTier(0, null), "anywhere else is not counted");
        }

        [TestMethod]
        public void Region_Rule_Holds_Below_T11_Only()
        {
            var thaelaryn = ACE.Server.Entity.LandblockCollections.ThaelarynIslandLandblocks.First();
            var vod = ACE.Server.Entity.LandblockCollections.ValleyOfDeathLandblocks.First();
            Assert.AreEqual("t10", ZoneControlManager.RegionKey(thaelaryn, 0));
            Assert.AreEqual("t10", ZoneControlManager.RegionKey(thaelaryn, 10), "the last variation below T11");
            Assert.IsNull(ZoneControlManager.RegionKey(thaelaryn, 11), "at T11 the landblock belongs to a tier");
            Assert.AreEqual("vod", ZoneControlManager.RegionKey(vod, 0));
            Assert.IsNull(ZoneControlManager.RegionKey(vod, 11));
            Assert.IsNull(ZoneControlManager.RegionKey(0x0001, 0), "outside every region");

            // what the kill path then counts: Thaelaryn below T11 as T10, the Valley of Death nothing
            Assert.AreEqual(10, KillRateStore.TrackedTier(0, ZoneControlManager.RegionKey(thaelaryn, 0)));
            Assert.AreEqual(0, KillRateStore.TrackedTier(0, ZoneControlManager.RegionKey(vod, 0)));
        }

        [TestMethod]
        public void A_Character_Below_T11_Has_Own_Tier_T10_And_A_T10_Average()
        {
            Assert.AreEqual(15, KillRateStore.ReportOwnTier(15));
            Assert.AreEqual(10, KillRateStore.ReportOwnTier(0), "no T11+ own tier: own tier T10");

            // a T10 hunter: own tier T10, so their full T10 hours are clean and averaged
            var store = new KillRateStore();
            store.SetOwnTier(Nerd, store.Record(Nerd, "Nerd", 10, At(0, 0)), KillRateStore.ReportOwnTier(0));
            FullHour(store, Nerd, "Nerd", 10, 499, 0);
            var r = store.Report(At(1, 0), 2).Single();
            Assert.AreEqual(10, r.OwnTier);
            Assert.AreEqual(500, r.OwnKills);
            Assert.AreEqual(1, r.CleanHours);
            Assert.AreEqual(500.0, r.AvgOwnPerHour);

            // a T15 character's T10 kills are off-tier: in the total, not the own-tier count
            store.SetOwnTier(Og, store.Record(Og, "Og", 15, At(0, 0)), KillRateStore.ReportOwnTier(15));
            FullHour(store, Og, "Og", 10, 50, 0);
            var og = store.Report(At(1, 0), 2).Single(c => c.Name == "Og");
            Assert.AreEqual(1, og.OwnKills);
            Assert.AreEqual(51, og.TotalKills);
        }

        [TestMethod]
        public void A_New_Clock_Hour_Opens_A_New_Bucket_Once()
        {
            var store = new KillRateStore();
            Assert.IsNotNull(store.Record(Og, "Og", 15, At(0, 59, 59)), "first kill of the hour opens a bucket");
            Assert.IsNull(store.Record(Og, "Og", 15, At(0, 59, 59)), "later kills that hour do not");

            var opened = store.Record(Og, "Og", 15, At(1, 0, 0));
            Assert.IsNotNull(opened, "06:59:59 and 07:00:00 are different hours");
            Assert.AreEqual(Hour + 1, opened.Hour);

            var hours = store.Report(At(1, 5), 2).Single().Hours;
            Assert.AreEqual(2, hours.Count);
            Assert.AreEqual(2, hours[0].Total);
            Assert.AreEqual(1, hours[1].Total);
        }

        [TestMethod]
        public void Advance_Reports_Each_Finished_Hour_Once()
        {
            var store = new KillRateStore();
            Assert.AreEqual(0, store.Advance(Hour).Count, "nothing to finish at start");
            Assert.AreEqual(0, store.Advance(Hour).Count, "same hour");
            CollectionAssert.AreEqual(new[] { Hour }, store.Advance(Hour + 1).ToArray());
            Assert.AreEqual(0, store.Advance(Hour + 1).Count, "already reported");
            Assert.AreEqual(0, store.Advance(Hour).Count, "an older hour never moves it back");
            CollectionAssert.AreEqual(new[] { Hour + 1, Hour + 2, Hour + 3 }, store.Advance(Hour + 4).ToArray(), "quiet hours in between");
            Assert.AreEqual(KillRateStore.HoursKept, store.Advance(Hour + 500).Count, "a long gap is capped at the hours kept");
        }

        [TestMethod]
        public void Concurrent_Kills_Are_All_Counted_And_The_Hour_Opens_Once()
        {
            var store = new KillRateStore();
            var opened = 0;
            Parallel.For(0, 20_000, i =>
            {
                if (store.Record(Og, "Og", 11 + i % 15, At(0, 10) + i % 600) != null)
                    System.Threading.Interlocked.Increment(ref opened);
            });

            var hour = store.Report(At(0, 30), 1).Single().Hours.Single();
            Assert.AreEqual(20_000, hour.Total);
            Assert.AreEqual(1, opened);
            Assert.AreEqual(At(0, 10), hour.First);
            Assert.AreEqual(At(0, 10) + 599, hour.Last);
        }

        [TestMethod]
        public void A_Kill_Stamped_Before_The_Hour_Its_Slot_Holds_Is_Dropped()
        {
            var store = new KillRateStore();
            store.Record(Og, "Og", 15, At(KillRateStore.HoursKept, 0));   // the slot now holds hour + 48
            store.Record(Og, "Og", 15, At(0, 0));                         // same slot, 48 hours older

            var hours = store.Report(At(KillRateStore.HoursKept, 1), KillRateStore.HoursKept).Single().Hours;
            Assert.AreEqual(1, hours.Count);
            Assert.AreEqual(1, hours[0].Total);
        }

        // ---- the 48-hour window --------------------------------------------------------------------------------------

        [TestMethod]
        public void Buckets_Older_Than_48_Hours_Are_Replaced_And_Not_Reported()
        {
            var store = new KillRateStore();
            store.Record(Og, "Og", 15, At(0, 10));
            store.Record(Og, "Og", 15, At(0, 20));
            store.Record(Og, "Og", 15, At(1, 10));

            // 48 hours on, 06:00's slot is reused: its 2 kills are gone, not added to
            store.Record(Og, "Og", 15, At(KillRateStore.HoursKept, 5));
            var hours = store.Report(At(KillRateStore.HoursKept, 30), KillRateStore.HoursKept).Single().Hours;
            CollectionAssert.AreEqual(new[] { Hour + 1, Hour + KillRateStore.HoursKept }, hours.Select(h => h.Hour).ToArray());
            Assert.AreEqual(1, hours[1].Total);

            // the window asked for limits it too
            Assert.AreEqual(1, store.Report(At(KillRateStore.HoursKept, 30), 1).Single().Hours.Count);
        }

        [TestMethod]
        public void Prune_Drops_Characters_With_No_Kill_In_The_Hours_Kept()
        {
            var store = new KillRateStore();
            store.Record(Og, "Og", 15, At(0, 10));
            store.Record(Nerd, "Nerd", 15, At(40, 10));

            store.Prune(Hour + 47);
            Assert.AreEqual(2, store.Report(At(47, 0), KillRateStore.HoursKept).Count, "06:00 is still inside 48 hours");

            store.Prune(Hour + KillRateStore.HoursKept);
            var left = store.Report(At(KillRateStore.HoursKept, 0), KillRateStore.HoursKept);
            CollectionAssert.AreEqual(new[] { "Nerd" }, left.Select(r => r.Name).ToArray());
        }

        // ---- part hours ----------------------------------------------------------------------------------------------

        [TestMethod]
        public void Part_Hour_Rules()
        {
            var h = Hour;
            Assert.IsFalse(KillRateStore.IsPartHour(h, At(0, 0), At(0, 59, 59), false), "whole hour");
            Assert.IsFalse(KillRateStore.IsPartHour(h, At(0, 5), At(0, 55), false), "exactly 5 minutes of slack each end");
            Assert.IsTrue(KillRateStore.IsPartHour(h, At(0, 5, 1), At(0, 59), false), "started late");
            Assert.IsTrue(KillRateStore.IsPartHour(h, At(0, 0), At(0, 54, 59), false), "stopped early");
            Assert.IsTrue(KillRateStore.IsPartHour(h, At(0, 40), At(0, 59), false), "played 20 minutes");
            Assert.IsTrue(KillRateStore.IsPartHour(h, At(0, 0), At(0, 59, 59), true), "the running hour is never full");
        }

        // ---- own tier and the average --------------------------------------------------------------------------------

        [TestMethod]
        public void Clean_Hour_Rules()
        {
            Assert.IsTrue(KillRateStore.IsCleanHour(700, 700, false));
            Assert.IsTrue(KillRateStore.IsCleanHour(95, 100, false), "95 pct own tier is clean");
            Assert.IsFalse(KillRateStore.IsCleanHour(94, 100, false), "under 95 pct is not");
            Assert.IsFalse(KillRateStore.IsCleanHour(700, 700, true), "a part hour is not");
            Assert.IsFalse(KillRateStore.IsCleanHour(0, 0, false), "no kills is not");
            Assert.IsFalse(KillRateStore.IsCleanHour(700, 700, false, ownTierKnown: false), "unknown own tier is not");

            // the hand-built table's rule (off-tier above 5 and above 5 pct), on clean or part hours
            Assert.IsFalse(KillRateStore.ShowsTotal(583, 588, part: false, clean: true), "5 off-tier kills are not worth showing");
            Assert.IsTrue(KillRateStore.ShowsTotal(188, 389, part: false, clean: false));
            Assert.IsFalse(KillRateStore.ShowsTotal(950, 1000, part: false, clean: true), "50 of 1000 is 5 pct: not shown");
            Assert.IsTrue(KillRateStore.ShowsTotal(940, 1000, part: true, clean: false));
            Assert.IsFalse(KillRateStore.ShowsTotal(3, 5, part: true, clean: false), "a part hour with 2 off-tier kills: not shown");

            // a full hour left out of the average always shows why
            Assert.IsTrue(KillRateStore.ShowsTotal(47, 50, part: false, clean: false), "94 pct own tier: \"47 (50)\"");
            Assert.IsTrue(KillRateStore.ShowsTotal(0, 3, part: false, clean: false), "no own-tier kill at all: \"0 (3)\"");
            Assert.IsFalse(KillRateStore.ShowsTotal(50, 50, part: false, clean: false), "nothing off-tier: nothing to add");
        }

        [TestMethod]
        public void Report_Row_Carries_The_Same_Shows_Total_Rule()
        {
            var store = new KillRateStore();
            store.SetOwnTier(Og, store.Record(Og, "Og", 15, At(0, 0)), 15);
            FullHour(store, Og, "Og", 15, 46, 0);                  // 47 own-tier over the full hour
            for (var i = 0; i < 3; i++) store.Record(Og, "Og", 14, At(0, 30));   // 3 off-tier: 94 pct, under the clean bar

            var h = store.Report(At(1, 0), 2).Single().Hours.Single();
            Assert.IsFalse(h.Part);
            Assert.IsFalse(h.Clean);
            Assert.IsTrue(h.ShowsTotal, "the row shows 47 (50), not a bare 47");
        }

        [TestMethod]
        public void Average_Uses_Only_Full_Own_Tier_Hours()
        {
            var store = new KillRateStore();
            void OwnTier(int hoursAfter6, int tier)
            {
                var b = store.Record(Og, "Og", 15, At(hoursAfter6, 0));   // opens the hour
                store.SetOwnTier(Og, b, tier);
            }

            // 06:00 clean 600 (1 opener + 599), 07:00 clean 700, 08:00 part hour (stopped at :30), 09:00 half off-tier, 10:00 running
            OwnTier(0, 15); FullHour(store, Og, "Og", 15, 599, 0);
            OwnTier(1, 15); FullHour(store, Og, "Og", 15, 699, 1);
            OwnTier(2, 15); for (var i = 0; i < 300; i++) store.Record(Og, "Og", 15, At(2, 0) + i * 6);
            OwnTier(3, 15); FullHour(store, Og, "Og", 15, 199, 3); FullHour(store, Og, "Og", 14, 200, 3);
            OwnTier(4, 15); store.Record(Og, "Og", 15, At(4, 1));

            var r = store.Report(At(4, 2), 6).Single();
            Assert.AreEqual(15, r.OwnTier);
            Assert.AreEqual(5, r.Hours.Count);
            Assert.AreEqual(2, r.CleanHours);
            Assert.AreEqual(650.0, r.AvgOwnPerHour.Value, 1e-9, "(600 + 700) / 2");

            var off = r.Hours[3];
            Assert.AreEqual(200, off.Own);
            Assert.AreEqual(400, off.Total);
            Assert.IsFalse(off.Clean);
            Assert.IsFalse(off.Part);
            Assert.IsTrue(r.Hours[2].Part);
            Assert.IsTrue(r.Hours[4].Current);
            Assert.IsTrue(r.Hours[4].Part);
            Assert.AreEqual(600 + 700 + 301 + 200 + 2, r.OwnKills);
            Assert.AreEqual(r.OwnKills + 200, r.TotalKills);
        }

        [TestMethod]
        public void Own_Tier_Is_Per_Hour_And_Falls_Back_To_The_Latest_Known()
        {
            var store = new KillRateStore();

            // 06:00 as T14, 07:00 as T15 (gained a tier), 08:00's lookup has not landed yet
            store.SetOwnTier(Og, store.Record(Og, "Og", 14, At(0, 0)), 14);
            FullHour(store, Og, "Og", 14, 300, 0);
            store.SetOwnTier(Og, store.Record(Og, "Og", 15, At(1, 0)), 15);
            FullHour(store, Og, "Og", 15, 500, 1);
            store.Record(Og, "Og", 15, At(2, 0));
            FullHour(store, Og, "Og", 15, 400, 2);

            var r = store.Report(At(3, 0), 4).Single();
            CollectionAssert.AreEqual(new[] { 14, 15, 15 }, r.Hours.Select(h => h.OwnTier).ToArray());
            CollectionAssert.AreEqual(new[] { 301, 501, 401 }, r.Hours.Select(h => h.Own).ToArray());
            Assert.AreEqual(15, r.OwnTier);
            Assert.AreEqual(3, r.CleanHours);

            // no lookup ever landed: own tier unknown, nothing is clean, total still shown
            var fresh = new KillRateStore();
            FullHour(fresh, Nerd, "Nerd", 15, 600, 0);
            var n = fresh.Report(At(1, 0), 2).Single();
            Assert.AreEqual(0, n.OwnTier);
            Assert.AreEqual(600, n.TotalKills);
            Assert.AreEqual(0, n.CleanHours);
            Assert.IsNull(n.AvgOwnPerHour);
        }

        [TestMethod]
        public void Report_Sorts_By_Own_Tier_Then_Average()
        {
            var store = new KillRateStore();
            void Hunter(uint guid, string name, int tier, int kills)
            {
                store.SetOwnTier(guid, store.Record(guid, name, tier, At(0, 0)), tier);
                FullHour(store, guid, name, tier, kills - 1, 0);
            }
            Hunter(1, "Meribia", 14, 371);
            Hunter(2, "Grumpy", 15, 583);
            Hunter(3, "Og", 15, 714);

            CollectionAssert.AreEqual(new[] { "Og", "Grumpy", "Meribia" }, store.Report(At(1, 0), 2).Select(r => r.Name).ToArray());
        }

        [TestMethod]
        public void A_Short_Average_Ranks_After_The_Steady_Ones_In_Its_Tier()
        {
            var store = new KillRateStore();
            // Grumpy: 3 clean hours at 500 (steady); Flash: 1 clean hour at 900 (short)
            for (var h = 0; h < 3; h++)
            {
                store.SetOwnTier(2, store.Record(2, "Grumpy", 15, At(h, 0)), 15);
                FullHour(store, 2, "Grumpy", 15, 499, h);
            }
            store.SetOwnTier(3, store.Record(3, "Flash", 15, At(2, 0)), 15);
            FullHour(store, 3, "Flash", 15, 899, 2);

            var rows = store.Report(At(3, 0), 4);
            CollectionAssert.AreEqual(new[] { "Grumpy", "Flash" }, rows.Select(r => r.Name).ToArray(), "3 hours at 500 before 1 hour at 900");
            Assert.IsTrue(rows[0].Steady);
            Assert.IsFalse(rows[1].Steady);
            Assert.AreEqual(KillRateStore.MinSteadyHours, rows[0].CleanHours);
        }

        [TestMethod]
        public void Prune_Never_Drops_A_Character_Whose_Hour_Just_Opened()
        {
            // SMOKE TEST: a brand-new character's first kill (empty ring) racing a prune at the top of the hour must survive. The
            // real window (between Prune's scan and its remove) is too narrow to force from here, so this passes without the
            // lock too; the guarantee itself is pruneLock (Prune scans and removes under it, Record opens an hour under it).
            for (var round = 0; round < 200; round++)
            {
                var store = new KillRateStore();
                var guid = (uint)(0x50010000 + round);
                Parallel.Invoke(
                    () => store.Record(guid, "New", 15, At(1, 0)),
                    () => store.Prune(Hour + 1));
                Assert.AreEqual(1, store.Report(At(1, 1), 1).Single().TotalKills, $"round {round}");
            }
        }

        // ---- log line and name lookup ---------------------------------------------------------------------------------

        [TestMethod]
        public void Log_Line_For_A_Finished_Hour()
        {
            var store = new KillRateStore();
            store.SetOwnTier(Og, store.Record(Og, "Masta Mage Og", 15, At(0, 0, 4)), 15);
            for (var i = 0; i < 729; i++) store.Record(Og, "Masta Mage Og", 15, At(0, 30));
            store.Record(Og, "Masta Mage Og", 14, At(0, 59, 58));
            store.Record(Og, "Masta Mage Og", 14, At(0, 59, 58));
            store.Record(Nerd, "Nerd Parade", 15, At(1, 0));   // another hour: not in 06:00's lines

            var lines = store.LogLines(Hour);
            Assert.AreEqual(1, lines.Count);
            // no style given: the kills count as Other
            Assert.AreEqual("[KILLRATE] 2026-11-26T06:00Z \"Masta Mage Og\" own T15 | T15:730 T14:2 | total 732 | Other:732 | first 06:00:04 last 06:59:58", lines[0]);
        }

        // ---- kill styles ---------------------------------------------------------------------------------------------

        [TestMethod]
        public void Style_Comes_From_Pet_Then_Stance_Then_Last_Cast_School()
        {
            Assert.AreEqual(KillStyle.Pet, KillRateTracker.StyleOf(true, CombatMode.Missile, MagicSchool.WarMagic), "a pet's kill is Pet whatever the owner does");
            Assert.AreEqual(KillStyle.Melee, KillRateTracker.StyleOf(false, CombatMode.Melee, MagicSchool.VoidMagic));
            Assert.AreEqual(KillStyle.Missile, KillRateTracker.StyleOf(false, CombatMode.Missile, MagicSchool.None));
            Assert.AreEqual(KillStyle.War, KillRateTracker.StyleOf(false, CombatMode.Magic, MagicSchool.WarMagic));
            Assert.AreEqual(KillStyle.Void, KillRateTracker.StyleOf(false, CombatMode.Magic, MagicSchool.VoidMagic));
            Assert.AreEqual(KillStyle.Other, KillRateTracker.StyleOf(false, CombatMode.Magic, MagicSchool.LifeMagic), "a life spell is not war or void");
            Assert.AreEqual(KillStyle.Other, KillRateTracker.StyleOf(false, CombatMode.Magic, MagicSchool.None));
            Assert.AreEqual(KillStyle.Other, KillRateTracker.StyleOf(false, CombatMode.NonCombat, MagicSchool.VoidMagic), "out of stance: a DoT or a smite");
            Assert.AreEqual(KillStyle.Other, KillRateTracker.StyleOf(false, CombatMode.Undef, MagicSchool.None));
        }

        [TestMethod]
        public void Styles_Are_Counted_Per_Hour_And_Summed_Over_The_Window()
        {
            var store = new KillRateStore();
            for (var i = 0; i < 90; i++) store.Record(Og, "Og", 15, At(0, 10), KillStyle.Missile);
            for (var i = 0; i < 10; i++) store.Record(Og, "Og", 15, At(0, 20), KillStyle.War);
            for (var i = 0; i < 30; i++) store.Record(Og, "Og", 14, At(1, 10), KillStyle.Void);   // styles count at every tier
            Assert.IsNull(store.Record(Og, "Og", 9, At(1, 11), KillStyle.Melee), "a kill below T10 counts no style either");

            var og = store.Report(At(1, 30), 2).Single();
            Assert.AreEqual(90, og.Hours[0].ByStyle["Missile"]);
            Assert.AreEqual(10, og.Hours[0].ByStyle["War"]);
            Assert.IsFalse(og.Hours[0].ByStyle.ContainsKey("Void"), "only styles with kills are listed");
            Assert.AreEqual(30, og.Hours[1].ByStyle["Void"]);
            Assert.IsFalse(og.Hours[1].ByStyle.ContainsKey("Melee"));

            CollectionAssert.AreEqual(new[] { "Missile", "War", "Void" }, og.ByStyle.Keys.ToArray(), "window totals in KillStyle order");
            Assert.AreEqual(og.TotalKills, og.ByStyle.Values.Sum(), "every counted kill has exactly one style");
            Assert.AreEqual(130, og.TotalKills);
            Assert.AreEqual("Missile", og.MainStyle);
        }

        [TestMethod]
        public void Main_Style_Tie_Goes_To_The_Earlier_Style_And_None_Without_Kills()
        {
            var store = new KillRateStore();
            for (var i = 0; i < 5; i++) store.Record(Og, "Og", 15, At(0, 10), KillStyle.Void);
            for (var i = 0; i < 5; i++) store.Record(Og, "Og", 15, At(0, 11), KillStyle.Melee);
            Assert.AreEqual("Melee", store.Report(At(0, 30), 1).Single().MainStyle, "Melee comes before Void in KillStyle");

            var empty = KillRateStore.Summarize(Nerd, "Nerd", 15, new List<KillRateStore.HourRow>());
            Assert.IsNull(empty.MainStyle);
            Assert.AreEqual(0, empty.ByStyle.Count);
        }

        [TestMethod]
        public void Log_Line_Lists_Styles_In_Order()
        {
            var store = new KillRateStore();
            store.SetOwnTier(Og, store.Record(Og, "Og", 15, At(0, 0), KillStyle.War), 15);
            for (var i = 0; i < 3; i++) store.Record(Og, "Og", 15, At(0, 59), KillStyle.Missile);
            store.Record(Og, "Og", 15, At(0, 59), KillStyle.Pet);

            Assert.AreEqual("[KILLRATE] 2026-11-26T06:00Z \"Og\" own T15 | T15:5 | total 5 | Missile:3 War:1 Pet:1 | first 06:00:00 last 06:59:00", store.LogLines(Hour).Single());
        }

        [TestMethod]
        public void Character_Lookup_Exact_Then_Unique_Prefix()
        {
            var rows = new List<KillRateStore.CharacterReport>
            {
                new() { Name = "+Masta Claude Og", Hours = new() },
                new() { Name = "Masta Mage Og", Hours = new() },
                new() { Name = "Nerd Parade", Hours = new() },
            };

            Assert.AreEqual("Masta Mage Og", KillRateCommands.FindCharacter(rows, "masta mage og", out _).Name);
            Assert.AreEqual("+Masta Claude Og", KillRateCommands.FindCharacter(rows, "Masta Claude Og", out _).Name, "the + is optional");
            Assert.AreEqual("Nerd Parade", KillRateCommands.FindCharacter(rows, "nerd", out _).Name);
            Assert.IsNull(KillRateCommands.FindCharacter(rows, "Masta", out var both));
            Assert.AreEqual(2, both.Count);
            Assert.IsNull(KillRateCommands.FindCharacter(rows, "Avicii", out var none));
            Assert.AreEqual(0, none.Count);

            // a staff "+Og" and a player "Og" both with kills: each is found by its exact name
            var twins = new List<KillRateStore.CharacterReport> { new() { Name = "+Og", Hours = new() }, new() { Name = "Og", Hours = new() } };
            Assert.AreEqual("Og", KillRateCommands.FindCharacter(twins, "og", out _).Name);
            Assert.AreEqual("+Og", KillRateCommands.FindCharacter(twins, "+og", out _).Name);
        }

        [TestMethod]
        public void A_Kill_Before_Its_First_And_Last_Times_Are_Set_Is_Never_Visible()
        {
            // a kill counted in a bucket always has its time: Total > 0 implies First/Last are real times
            var store = new KillRateStore();
            Parallel.For(0, 2_000, i =>
            {
                store.Record(Og, "Og", 15, At(0, i % 60));
                foreach (var h in store.Report(At(0, 59), 1).SelectMany(r => r.Hours))
                    Assert.IsTrue(h.First != long.MaxValue && h.Last != long.MinValue);
            });
        }

        // ---- history (kill_rate_hour): snapshot, merge of server runs, day report -----------------------------------------

        /// <summary>A saved hour record: <paramref name="own"/> kills at T15 (own tier 15) plus <paramref name="off"/> at T14,
        /// styles all Missile, played from :00 to :59 unless <paramref name="part"/>.</summary>
        private static KillRateStore.HourRecord Rec(uint guid, string name, long hour, long run, int own, int off = 0, bool part = false, int ownTier = 15)
        {
            var kills = new int[KillRateStore.TierCount];
            kills[15 - KillRateStore.MinTier] = own;
            kills[14 - KillRateStore.MinTier] = off;
            var styles = new int[KillRateStore.StyleCount];
            styles[(int)KillStyle.Missile] = own + off;
            var start = hour * 3600;
            return new KillRateStore.HourRecord
            {
                Guid = guid, Name = name, Hour = hour, RunId = run, OwnTier = ownTier, Kills = kills, Styles = styles,
                First = start + (part ? 1200 : 10), Last = start + 3590,
            };
        }

        [TestMethod]
        public void Snapshot_Freezes_One_Hour_With_Own_Tier_And_Styles()
        {
            var store = new KillRateStore();
            store.SetOwnTier(Og, store.Record(Og, "Og", 15, At(0, 0), KillStyle.War), 15);
            for (var i = 0; i < 9; i++) store.Record(Og, "Og", 15, At(0, 30), KillStyle.Missile);
            store.Record(Og, "Og", 14, At(0, 59), KillStyle.Missile);
            store.Record(Nerd, "Nerd", 15, At(1, 0));   // another hour: not in this snapshot

            var s = store.Snapshot(Hour, runId: 77, partial: false).Single();
            Assert.AreEqual(Og, s.Guid);
            Assert.AreEqual(77, s.RunId);
            Assert.AreEqual(15, s.OwnTier);
            Assert.AreEqual(10, s.Own);
            Assert.AreEqual(11, s.Total);
            Assert.AreEqual(10, s.Styles[(int)KillStyle.Missile], "9 at T15 + the one at T14");
            Assert.AreEqual(1, s.Styles[(int)KillStyle.War]);
            Assert.AreEqual(At(0, 0), s.First);
            Assert.AreEqual(At(0, 59), s.Last);
            Assert.IsFalse(s.Partial);
        }

        [TestMethod]
        public void Merge_Adds_Split_Runs_And_Counts_A_Run_Once()
        {
            // a restart at 06:20: run 1 counted 06:00-06:19 (partial), run 2 the rest; run 2's row is also still in memory
            var r1 = Rec(Og, "Og", Hour, run: 1, own: 100);
            r1 = new KillRateStore.HourRecord { Guid = r1.Guid, Name = "Og", Hour = r1.Hour, RunId = 1, OwnTier = 15, Kills = r1.Kills, Styles = r1.Styles, First = At(0, 0, 5), Last = At(0, 19), Partial = true };
            var r2 = Rec(Og, "Og Renamed", Hour, run: 2, own: 300, part: true);
            var merged = KillRateStore.MergeRuns(new[] { r1, r2, r2 }).Single();

            Assert.AreEqual(400, merged.Own, "100 + 300; run 2 counted once");
            Assert.AreEqual(At(0, 0, 5), merged.First, "earliest first kill");
            Assert.AreEqual(r2.Last, merged.Last, "latest last kill");
            Assert.AreEqual("Og Renamed", merged.Name, "the newest run's name");
            Assert.IsFalse(merged.Partial, "not every run was partial");
            Assert.AreEqual(400, merged.Styles[(int)KillStyle.Missile]);
        }

        [TestMethod]
        public void Merge_Prefers_The_Fuller_Copy_Of_The_Same_Run()
        {
            // the timer saved the hour with 100 kills; one more kill reached the bucket after (stamped in the hour's last
            // instant): the saved row is read first, the memory copy second, and the memory copy wins
            var saved = Rec(Og, "Og", Hour, run: 1, own: 100);
            var memory = Rec(Og, "Og", Hour, run: 1, own: 101);
            Assert.AreEqual(101, KillRateStore.MergeRuns(new[] { saved, memory }).Single().Own);
            Assert.AreEqual(101, KillRateStore.MergeRuns(new[] { memory, saved }).Single().Own, "order does not matter");

            // equal counts: the copy that knows the own tier, in either order
            var noTier = Rec(Og, "Og", Hour, run: 1, own: 100, ownTier: 0);
            Assert.AreEqual(15, KillRateStore.MergeRuns(new[] { noTier, saved }).Single().OwnTier);
            Assert.AreEqual(15, KillRateStore.MergeRuns(new[] { saved, noTier }).Single().OwnTier);

            // equal counts, both with an own tier (saved with the fallback 14, looked up as 15 later): the first given wins,
            // and DayReport passes the memory copy first
            var fallback = Rec(Og, "Og", Hour, run: 1, own: 100, ownTier: 14);
            Assert.AreEqual(15, KillRateStore.MergeRuns(new[] { saved, fallback }).Single().OwnTier);
            Assert.AreEqual(14, KillRateStore.MergeRuns(new[] { fallback, saved }).Single().OwnTier);
        }

        [TestMethod]
        public void The_Timer_Seals_An_Hour_Only_After_The_Grace()
        {
            // the hour Hour ends at At(1, 0): the timer still treats it as running for SealGraceSeconds, then seals it
            Assert.AreEqual(Hour, KillRateTracker.SealHour(At(0, 59, 59)));
            Assert.AreEqual(Hour, KillRateTracker.SealHour(At(1, 0) + KillRateTracker.SealGraceSeconds - 1), "inside the grace");
            Assert.AreEqual(Hour + 1, KillRateTracker.SealHour(At(1, 0) + KillRateTracker.SealGraceSeconds), "grace over");

            // a kill stamped in the hour's last second that reaches the bucket inside the grace is in the sealed snapshot
            var store = new KillRateStore();
            store.Advance(Hour);
            store.Record(Og, "Og", 15, At(0, 59, 59));
            Assert.AreEqual(0, store.Advance(KillRateTracker.SealHour(At(1, 0) + 5)).Count, "not sealed yet");
            store.Record(Og, "Og", 15, At(0, 59, 59));   // the late arrival
            var sealedHours = store.Advance(KillRateTracker.SealHour(At(1, 0, 10)));
            CollectionAssert.AreEqual(new[] { Hour }, sealedHours.ToArray());
            Assert.AreEqual(2, store.Snapshot(Hour, runId: 1, partial: false).Single().Total);
        }

        // ---- the hourly report over memory + saved history (a restart doesn't blank the hours before it) ------------------

        /// <summary>Every hour <paramref name="store"/> holds in the window, as the tracker passes them (memory copies).</summary>
        private static List<KillRateStore.HourRecord> MemoryRecords(KillRateStore store, long now, int hours, long runId)
        {
            var nowHour = KillRateStore.HourOf(now);
            var list = new List<KillRateStore.HourRecord>();
            for (var h = nowHour - hours + 1; h <= nowHour; h++)
                list.AddRange(store.Snapshot(h, runId, partial: h == nowHour));
            return list;
        }

        [TestMethod]
        public void This_Runs_Own_Saved_Hours_Change_Nothing()
        {
            var store = new KillRateStore();
            store.SetOwnTier(Og, store.Record(Og, "Og", 15, At(0, 0)), 15);
            FullHour(store, Og, "Og", 15, 300, 0);
            FullHour(store, Og, "Og", 15, 280, 1);
            FullHour(store, Og, "Og", 14, 50, 2);          // an off-tier hour
            store.Record(Og, "Og", 15, At(3, 20));          // the running hour
            store.SetOwnTier(Nerd, store.Record(Nerd, "Nerd", 13, At(1, 30)), 13);   // a part hour

            // no restart: the live report reads memory AND this run's own saved copy of every finished hour (the timer saved
            // them); the duplicates must count once, so the report equals memory alone, field by field
            var now = At(3, 30);
            var nowHour = KillRateStore.HourOf(now);
            var saved = new List<KillRateStore.HourRecord>();
            for (var h = nowHour - 5; h < nowHour; h++)
                saved.AddRange(store.Snapshot(h, runId: 1, partial: false));
            Assert.IsTrue(saved.Count >= 4, "the finished hours were saved");

            var expected = KillRateStore.HourReport(MemoryRecords(store, now, 6, runId: 1), now, 6);
            var actual = KillRateStore.HourReport(MemoryRecords(store, now, 6, runId: 1).Concat(saved), now, 6);

            static string Map(Dictionary<string, int> d) => string.Join(",", d.Select(kv => $"{kv.Key}:{kv.Value}"));
            static string Tiers(SortedDictionary<int, int> d) => string.Join(",", d.Select(kv => $"{kv.Key}:{kv.Value}"));
            Assert.AreEqual(2, expected.Count);
            Assert.AreEqual(expected.Count, actual.Count);
            for (var i = 0; i < expected.Count; i++)
            {
                Assert.AreEqual(expected[i].Name, actual[i].Name);
                Assert.AreEqual(expected[i].OwnTier, actual[i].OwnTier);
                Assert.AreEqual(expected[i].AvgOwnPerHour, actual[i].AvgOwnPerHour);
                Assert.AreEqual(expected[i].CleanHours, actual[i].CleanHours);
                Assert.AreEqual(expected[i].OwnKills, actual[i].OwnKills);
                Assert.AreEqual(expected[i].TotalKills, actual[i].TotalKills);
                Assert.AreEqual(expected[i].MainStyle, actual[i].MainStyle);
                Assert.AreEqual(Map(expected[i].ByStyle), Map(actual[i].ByStyle));
                CollectionAssert.AreEqual(
                    expected[i].Hours.Select(h => (h.Hour, h.OwnTier, h.Own, h.Total, h.Part, h.Clean, h.Current, h.ShowsTotal, Tiers(h.ByTier), Map(h.ByStyle))).ToList(),
                    actual[i].Hours.Select(h => (h.Hour, h.OwnTier, h.Own, h.Total, h.Part, h.Clean, h.Current, h.ShowsTotal, Tiers(h.ByTier), Map(h.ByStyle))).ToList());
            }
        }

        [TestMethod]
        public void A_Failed_History_Read_Falls_Back_To_Memory_And_Skips_The_Database_A_While()
        {
            KillRateTracker.ResetHistorySkip();
            try
            {
                var calls = 0;
                List<KillRateStore.HourRecord> Down(long from, long to)
                {
                    calls++;
                    throw new InvalidOperationException("database down");
                }
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

                KillRateTracker.Report(now, 6, out var unavailable, Down);
                Assert.IsTrue(unavailable, "the failed read is reported, not thrown");
                Assert.AreEqual(1, calls);

                KillRateTracker.Report(now, 6, out unavailable, Down);
                Assert.IsTrue(unavailable, "still flagged during the skip");
                Assert.AreEqual(1, calls, "the next report within a minute doesn't wait on the database again");

                KillRateTracker.ResetHistorySkip();
                var seen = (from: 0L, to: 0L);
                KillRateTracker.Report(now, 6, out unavailable, (from, to) => { seen = (from, to); return new List<KillRateStore.HourRecord>(); });
                Assert.IsFalse(unavailable, "a working read clears the flag");
                var nowHour = KillRateStore.HourOf(now);
                Assert.AreEqual((nowHour - 5, nowHour), seen, "it reads exactly the window's hours");
            }
            finally
            {
                KillRateTracker.ResetHistorySkip();
            }
        }

        [TestMethod]
        public void A_Saved_Hour_From_Before_The_Restart_Shows_In_The_Live_Report()
        {
            KillRateTracker.ResetHistorySkip();
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var nowHour = KillRateStore.HourOf(now);
            const uint ghost = 0x5FFFFFF1;   // a character only in the saved history, never in this run's memory
            var saved = Rec(ghost, "Ghost", nowHour - 2, run: 1, own: 250);

            var report = KillRateTracker.Report(now, 6, out var unavailable, (from, to) => new List<KillRateStore.HourRecord> { saved });
            Assert.IsFalse(unavailable);
            var r = report.Single(c => c.Guid == ghost);
            Assert.AreEqual(nowHour - 2, r.Hours.Single().Hour);
            Assert.AreEqual(250, r.Hours.Single().Own);
            Assert.IsTrue(r.Hours.Single().Clean);
        }

        [TestMethod]
        public void Hour_Report_Shows_The_Hours_Saved_Before_A_Restart()
        {
            // run 1 saved 06:00-08:59 and stopped; run 2 (memory) counts the running 09:00 hour
            var saved = new[] { Rec(Og, "Og", Hour, run: 1, own: 300), Rec(Og, "Og", Hour + 1, run: 1, own: 320), Rec(Og, "Og", Hour + 2, run: 1, own: 310) };
            var store = new KillRateStore();
            store.SetOwnTier(Og, store.Record(Og, "Og", 15, At(3, 5)), 15);
            var now = At(3, 30);

            var r = KillRateStore.HourReport(MemoryRecords(store, now, 24, runId: 2).Concat(saved), now, 24).Single();
            CollectionAssert.AreEqual(new[] { Hour, Hour + 1, Hour + 2, Hour + 3 }, r.Hours.Select(h => h.Hour).ToArray());
            Assert.IsTrue(r.Hours[^1].Current, "the running hour from memory");
            Assert.AreEqual(3, r.CleanHours, "the three saved full hours count toward the average");
            Assert.AreEqual(310.0, r.AvgOwnPerHour.Value, 1e-9);
            Assert.IsTrue(r.Steady);
        }

        [TestMethod]
        public void Hour_Report_Keeps_Only_The_Window_And_Joins_A_Split_Hour()
        {
            // 06:00-06:19 saved by run 1 at shutdown, 06:25-06:58 in run 2's memory: one full clean hour of 500
            var first = Rec(Og, "Og", Hour, run: 1, own: 200);
            first = new KillRateStore.HourRecord { Guid = Og, Name = "Og", Hour = Hour, RunId = 1, OwnTier = 15, Kills = first.Kills, Styles = first.Styles, First = At(0, 1), Last = At(0, 19), Partial = true };
            var store = new KillRateStore();
            store.SetOwnTier(Og, store.Record(Og, "Og", 15, At(0, 25)), 15);
            for (var i = 0; i < 299; i++) store.Record(Og, "Og", 15, At(0, 58));
            var tooOld = Rec(Og, "Og", Hour - 5, run: 1, own: 999);   // outside a 2-hour window

            var now = At(1, 10);
            var r = KillRateStore.HourReport(MemoryRecords(store, now, 2, runId: 2).Concat(new[] { first, tooOld }), now, 2).Single();
            Assert.AreEqual(1, r.Hours.Count, "the hour 5 hours back is outside the window");
            Assert.AreEqual(500, r.Hours[0].Own);
            Assert.IsTrue(r.Hours[0].Clean, "two halves of a restarted hour are one full hour");
        }

        [TestMethod]
        public void A_Restart_Mid_Hour_Still_Gives_A_Full_Clean_Hour()
        {
            // the two halves of a restarted hour are partial on their own, full together: the day report counts it as clean
            var a = Rec(Og, "Og", Hour, run: 1, own: 200);
            var first = new KillRateStore.HourRecord { Guid = Og, Name = "Og", Hour = Hour, RunId = 1, OwnTier = 15, Kills = a.Kills, Styles = a.Styles, First = At(0, 1), Last = At(0, 20), Partial = true };
            var b = Rec(Og, "Og", Hour, run: 2, own: 300);
            var second = new KillRateStore.HourRecord { Guid = Og, Name = "Og", Hour = Hour, RunId = 2, OwnTier = 15, Kills = b.Kills, Styles = b.Styles, First = At(0, 25), Last = At(0, 58) };

            var r = KillRateStore.DayReport(new[] { first, second }, At(2, 0), days: 1).Single();
            Assert.AreEqual(1, r.CleanHours);
            Assert.AreEqual(500.0, r.AvgOwnPerHour.Value, 1e-9);
        }

        [TestMethod]
        public void Day_Report_Has_One_Row_Per_UTC_Day_And_A_Window_Summary()
        {
            // H6 is 2026-11-26 06:00 UTC. Day 25: two clean hours (400, 600). Day 26: one clean hour (500), one part hour (90),
            // one off-tier hour (100 own + 100 T14). Nerd: one clean hour on day 26.
            var day25 = Hour - 24;
            var recs = new List<KillRateStore.HourRecord>
            {
                Rec(Og, "Og", day25, 1, 400), Rec(Og, "Og", day25 + 1, 1, 600),
                Rec(Og, "Og", Hour, 1, 500), Rec(Og, "Og", Hour + 1, 1, 90, part: true), Rec(Og, "Og", Hour + 2, 1, 100, off: 100),
                Rec(Nerd, "Nerd", Hour, 1, 300),
                Rec(Og, "Og", Hour - 24 * 8, 1, 999),   // 8 days ago: outside a 7-day window
            };

            var rows = KillRateStore.DayReport(recs, At(3, 0), days: 7);
            Assert.AreEqual(2, rows.Count);
            var og = rows.Single(r => r.Name == "Og");

            Assert.AreEqual(3, og.CleanHours, "400, 600, 500 over the window");
            Assert.AreEqual(500.0, og.AvgOwnPerHour.Value, 1e-9);
            Assert.AreEqual(2, og.Hours.Count, "one row per UTC day with kills");

            var d25 = og.Hours[0];
            Assert.AreEqual(day25 / 24 * 24 * 3600, d25.HourStart, "a day row starts at 00:00 UTC");
            Assert.AreEqual(2, d25.CleanHours);
            Assert.AreEqual(500.0, d25.AvgOwnPerHour.Value, 1e-9);
            Assert.IsFalse(d25.Current);

            var d26 = og.Hours[1];
            Assert.AreEqual(1, d26.CleanHours);
            Assert.AreEqual(500.0, d26.AvgOwnPerHour.Value, 1e-9, "only the clean hour is averaged");
            Assert.AreEqual(500 + 90 + 100, d26.Own);
            Assert.AreEqual(500 + 90 + 200, d26.Total);
            Assert.IsTrue(d26.Current, "today");
            Assert.IsTrue(d26.ShowsTotal, "100 off-tier kills of 790 is above 5 and 5 pct");
            Assert.AreEqual(790, d26.ByStyle["Missile"]);
        }

        [TestMethod]
        public void Tier_Json_Round_Trips_And_Ignores_Junk()
        {
            var kills = new int[KillRateStore.TierCount];
            kills[15 - KillRateStore.MinTier] = 730;
            kills[14 - KillRateStore.MinTier] = 2;
            var json = KillRateHistory.TiersJson(kills);
            Assert.AreEqual("{\"14\":2,\"15\":730}", json);
            CollectionAssert.AreEqual(kills, KillRateHistory.ParseTiers(json));

            var junk = KillRateHistory.ParseTiers("{\"9\":5,\"26\":5,\"x\":5,\"13\":-1,\"12\":7,\"10\":3}");
            Assert.AreEqual(7, junk[12 - KillRateStore.MinTier]);
            Assert.AreEqual(3, junk[10 - KillRateStore.MinTier], "T10 is kept");
            Assert.AreEqual(10, junk.Sum(), "T9, T26, a bad key and a negative count are dropped");

            var t10 = new int[KillRateStore.TierCount];
            t10[10 - KillRateStore.MinTier] = 480;
            Assert.AreEqual("{\"10\":480}", KillRateHistory.TiersJson(t10));
            CollectionAssert.AreEqual(t10, KillRateHistory.ParseTiers("{\"10\":480}"));
            Assert.AreEqual(0, KillRateHistory.ParseTiers("").Sum());
        }

        [TestMethod]
        public void Update_File_Matches_The_Table_The_Server_Creates()
        {
            // the server creates kill_rate_hour itself; the optional update file must stay the same statement. Found by walking
            // up from the test output folder (bin\x64\Release\net10.0, bin\Debug\net10.0, ...), so it never silently skips.
            string path = null;
            for (var dir = new System.IO.DirectoryInfo(Environment.CurrentDirectory); dir != null && path == null; dir = dir.Parent)
            {
                var candidate = System.IO.Path.Combine(dir.FullName, "Database", "Updates", "Shard", "2026-11-26-00-Kill-Rate-Hour.sql");
                if (System.IO.File.Exists(candidate))
                    path = candidate;
            }
            Assert.IsNotNull(path, $"update file not found above {Environment.CurrentDirectory}");
            static string Norm(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
            var file = System.IO.File.ReadAllText(path);
            var create = file[file.IndexOf("CREATE TABLE", StringComparison.Ordinal)..];
            Assert.AreEqual(Norm(KillRateHistory.CreateTableSql), Norm(create));
        }
    }
}
