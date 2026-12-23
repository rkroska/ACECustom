using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Managers;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    /// <summary>
    /// The weekly quest and invasion rows of the portal's "Live now" card. Pure rules, no server state; the names are the
    /// live world's own (2026-12-03).
    /// </summary>
    [TestClass]
    public class WeeklyRotationsTests
    {
        private static DateTime Utc(int year, int month, int day, int hour = 0, int minute = 0) => new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

        private static ILookup<string, string> Lookup(params (int Week, string Name)[] names) => names.ToLookup(n => $"Week{n.Week}", n => n.Name);

        // the live rotation around the year's end, and weeks 7 and 31 (whose portal controller is placed twice)
        private static readonly WeeklyRotations.Names Names = new(
            Lookup((7, "Quest Explorer Portal Week7 - Hieromancer's Armor"), (31, "Quest Explorer Portal Week31"), (31, "Quest Explorer Portal Week31"),
                (51, "Portal to Pet Shop Quest Area"), (52, "Portal to Burun History Quest Area")),
            Lookup((7, "Invading Shreth"), (51, "Invading Elemental"), (52, "Invading A'nekshay"), (53, "Invading Sleech")));

        private static List<WeeklyRotations.Rotation> Build(DateTime now, params int[] on)
            => WeeklyRotations.Build(now, weekEvent => on.Any(week => weekEvent == $"Week{week}"), Names);

        [TestMethod]
        public void ThisWeeksQuestAndInvasion_UntilTheWeekEnds()
        {
            CollectionAssert.AreEqual(new[]
            {
                new WeeklyRotations.Rotation("Weekly quest in Town Network", "Pet Shop", Utc(2026, 12, 20)),
                new WeeklyRotations.Rotation("Weekly invasion outside Yaraq", "Elemental", Utc(2026, 12, 20)),
            }, Build(Utc(2026, 12, 18, 23), 51));
        }

        private static WeeklyRotations.Rotation Invasion(DateTime now, params int[] on)
            => WeeklyRotations.Invasion(now, Status(on), YearEnd);

        private static Func<string, GameEventState> Status(params int[] on)
            => weekEvent => on.Any(week => weekEvent == $"Week{week}") ? GameEventState.On : GameEventState.Off;

        private static readonly WeeklyRotations.Names YearEnd = new(Lookup(),
            Lookup((1, "Invading Sleech"), (2, "Invading Tundra Terror"), (7, "Invading Shreth"), (51, "Invading Elemental"), (52, "Invading A'nekshay"), (53, "Invading Sleech")));

        [TestMethod]
        public void Invasion_IsThisCalendarWeeksOnly()
        {
            Assert.AreEqual("A'nekshay", Invasion(Utc(2026, 12, 20), 52).Name);
            Assert.AreEqual("A'nekshay", Invasion(Utc(2026, 12, 20), 7, 52).Name, "a week started by hand is not a change of the weekly one");
            Assert.IsNull(Invasion(Utc(2026, 12, 20, 0, 20), 51), "the hourly check has not turned the week yet");
            Assert.IsNull(Invasion(Utc(2026, 12, 20)), "no week is on");
        }

        [TestMethod]
        public void Invasion_LastsUntilOthersTakeOver()
        {
            Assert.AreEqual(Utc(2026, 12, 27), Invasion(Utc(2026, 12, 20), 52).EndUtc);
            Assert.AreEqual(new WeeklyRotations.Rotation("Weekly invasion outside Yaraq", "Sleech", Utc(2027, 1, 3)), Invasion(Utc(2026, 12, 27), 53));
            Assert.AreEqual(Invasion(Utc(2026, 12, 27), 53), Invasion(Utc(2027, 1, 1), 1), "the same invasion goes on over the new year");

            foreach (var state in new[] { GameEventState.Undef, GameEventState.Disabled })
                Assert.AreEqual(Utc(2027, 1, 1), WeeklyRotations.Invasion(Utc(2026, 12, 27), e => e == "Week1" ? state : Status(53)(e), YearEnd).EndUtc, "Week1 cannot start");

            var always = new WeeklyRotations.Names(Lookup(), Enumerable.Range(1, 53).ToLookup(w => $"Week{w}", _ => "Invading Mite"));
            Assert.AreEqual("Mite", WeeklyRotations.Invasion(Utc(2026, 12, 20), _ => GameEventState.On, always).Name, "one invasion all year still ends the search");
        }

        [TestMethod]
        public void Invasion_NameDoesNotDependOnRowOrder()
        {
            string Name(params string[] rows) => WeeklyRotations.Invasion(Utc(2026, 12, 20), Status(52), new(Lookup(), rows.ToLookup(_ => "Week52"))).Name;
            Assert.AreEqual("Golem, Mite", Name("Invading Mite", "Invading Golem"));
            Assert.AreEqual("Golem, Mite", Name("Invading Golem", "Invading Mite"));
        }

        [TestMethod]
        public void InvasionPost_SaysWhoAndUntilWhen()
            => Assert.AreEqual("**The invasion outside Yaraq has changed!** Now invading: **A'nekshay**, scheduled until <t:1798329600:F> (<t:1798329600:R>).",
                InvasionAnnouncer.Message(Invasion(Utc(2026, 12, 20), 52)));

        [TestMethod]
        public void NoRowForARotationWithNothingOn()
        {
            // Dec 27 to 31: the invasion has a Week53 controller, Town Network does not
            Assert.AreEqual("Weekly invasion outside Yaraq", Build(Utc(2026, 12, 28), 53).Single().Label);

            Assert.AreEqual(0, Build(Utc(2026, 12, 28)).Count, "no week is on, as after a reload of the events");
        }

        [TestMethod]
        public void AWeekOutsideItsOwnDates_HasNoEnd()
        {
            // Sunday 00:20 UTC: the hourly check has not turned Week51 to Week52 yet
            Assert.IsTrue(Build(Utc(2026, 12, 20, 0, 20), 51).All(r => r.EndUtc == null));

            // staff started Week7 by hand: both weeks' portals are open
            CollectionAssert.AreEqual(new DateTime?[] { null, null, Utc(2026, 12, 20), Utc(2026, 12, 20) },
                Build(Utc(2026, 12, 18), 7, 51).Select(r => r.EndUtc).ToArray());
        }

        [TestMethod]
        public void SeveralNames_ShareOneRow_AndRepeatsAreDropped()
        {
            Assert.AreEqual("Week 31", Build(Utc(2026, 8, 1), 31).Single().Name);

            var mixed = new WeeklyRotations.Names(Lookup(), Lookup((2, "Invading Golem"), (2, "Invading Mite")));
            Assert.AreEqual("Golem, Mite", WeeklyRotations.Build(Utc(2026, 1, 5), weekEvent => weekEvent == "Week2", mixed).Single().Name);
        }

        [TestMethod]
        [DataRow("Quest Explorer Portal Week7 - Hieromancer's Armor", "Hieromancer's Armor")]
        [DataRow("Quest Explorer Portal Week21 - The Floating City", "The Floating City")]
        [DataRow("Portal to Burun History Quest Area", "Burun History")]
        [DataRow("Defense of Zaikhal portal", "Defense of Zaikhal")]
        [DataRow("Focus Stone Shortcut", "Focus Stone Shortcut")]
        [DataRow("Quest Explorer Portal Week20", "Week 20")]
        public void QuestName_IsWhatThePortalIsNamedAfter(string portal, string quest)
            => Assert.AreEqual(quest, WeeklyRotations.QuestName(portal, 20));

        [TestMethod]
        [DataRow("Invading A'nekshay", "A'nekshay")]
        [DataRow("Invading Moonscarred Rynthid", "Moonscarred Rynthid")]
        public void InvaderName_DropsInvading(string creature, string invader)
            => Assert.AreEqual(invader, WeeklyRotations.InvaderName(creature));

        [TestMethod]
        public void WeekEnd_IsWhenTheWeekEventTurns()
        {
            Assert.AreEqual(Utc(2026, 12, 20), WeeklyRotations.WeekEnd(Utc(2026, 12, 13)), "a Sunday's week runs to the next Sunday");
            Assert.AreEqual(Utc(2026, 12, 20), WeeklyRotations.WeekEnd(Utc(2026, 12, 19, 23, 59)));
            Assert.AreEqual(Utc(2027, 1, 1), WeeklyRotations.WeekEnd(Utc(2026, 12, 28)), "Week53 ends with the year");
            Assert.AreEqual(Utc(2027, 1, 3), WeeklyRotations.WeekEnd(Utc(2027, 1, 1)), "Week1 ends on the first Sunday");
            Assert.AreEqual(Utc(2029, 1, 1), WeeklyRotations.WeekEnd(Utc(2028, 12, 28)), "2028 has a 54th week, which stays Week53");
            Assert.AreEqual(DateTimeKind.Utc, WeeklyRotations.WeekEnd(Utc(2026, 12, 28)).Kind);
        }

        [TestMethod]
        public void CalendarWeek_MatchesTheLiveRotation()
        {
            Assert.AreEqual(49, EventManager.CalendarWeek(Utc(2026, 11, 29)), "the week the invasion rotation went live");
            Assert.AreEqual(51, EventManager.CalendarWeek(Utc(2026, 12, 19, 23, 59)));
            Assert.AreEqual(52, EventManager.CalendarWeek(Utc(2026, 12, 20)));
            Assert.AreEqual(53, EventManager.CalendarWeek(Utc(2028, 12, 31)), "a 54th week is capped");
        }
    }
}
