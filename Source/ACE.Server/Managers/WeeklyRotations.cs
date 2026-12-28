using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

using ACE.Database.Models.World;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;

using log4net;

namespace ACE.Server.Managers
{
    /// <summary>
    /// The weekly rotations that are on right now, for the portal's "Live now" card: the quest whose portal is open in Town
    /// Network and the invasion outside Yaraq. Both are world data, one controller generator per WeekN event, so the names are
    /// read from there: change a rotation in SQL and the card follows.
    /// </summary>
    public static class WeeklyRotations
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(WeeklyRotations));

        /// <summary>Where the Master Quest Explorer stands, with a controller per week that spawns that week's quest portal.</summary>
        private const int TownNetworkLandblock = 0x0007;

        /// <summary>The Weekly Invasion Generator: spawns a controller per week, which spawns that week's invasion generator.</summary>
        private const uint InvasionMaster = 98760700;

        /// <summary>Yaraq and the landblocks around it: the invasion is placed just outside the town.</summary>
        private static readonly int[] YaraqLandblocks = { 0x7C63, 0x7C64, 0x7C65, 0x7D63, 0x7D64, 0x7D65, 0x7E63, 0x7E64, 0x7E65 };

        /// <param name="EndUtc">When the week ends. Null for a week that is on outside its own dates.</param>
        public sealed record Rotation(string Label, string Name, DateTime? EndUtc);

        /// <summary>In-game names by WeekN event: the quest portals and the invading creatures.</summary>
        internal sealed record Names(ILookup<string, string> Portals, ILookup<string, string> Invaders);

        // Every open dashboard asks once a minute, inside the game server's process, so a slow world database must not hold
        // requests up: the names change only when content is imported, and are re-read in the background.
        private static readonly TimeSpan NamesKept = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan FirstReadWait = TimeSpan.FromSeconds(3);
        private static readonly object _lock = new();
        private static DateTime _nextReadUtc = DateTime.MinValue;
        private static Task _read = Task.CompletedTask;
        private static bool _waited;
        private static volatile Names _names;

        /// <summary>The rows for the weeks the server has on now. Empty until the names have been read once.</summary>
        public static List<Rotation> Live(DateTime nowUtc)
            => CurrentNames(nowUtc) is { } names ? Build(nowUtc, IsOn, names) : new List<Rotation>();

        /// <summary>This calendar week's invasion, when it is on. Null otherwise, and until the names have been read once.</summary>
        public static Rotation LiveInvasion(DateTime nowUtc)
            => CurrentNames(nowUtc) is { } names ? Invasion(nowUtc, EventManager.GetEventStatus, names) : null;

        private static bool IsOn(string weekEvent) => EventManager.GetEventStatus(weekEvent) == GameEventState.On;

        private static Names CurrentNames(DateTime nowUtc)
        {
            lock (_lock)
            {
                if (nowUtc >= _nextReadUtc && _read.IsCompleted)   // one at a time, so a slow read cannot finish after a newer one
                {
                    _nextReadUtc = nowUtc + NamesKept;
                    _read = Task.Run(ReadNames);
                    if (!_waited)
                    {
                        _waited = true;
                        _read.Wait(FirstReadWait);   // so the first card after a restart has its rows
                    }
                }
            }
            return _names;
        }

        /// <summary>One row per rotation that has something on. <paramref name="isOn"/> takes a WeekN event.</summary>
        internal static List<Rotation> Build(DateTime nowUtc, Func<string, bool> isOn, Names names)
        {
            var rows = new List<Rotation>();
            for (var week = 1; week <= EventManager.MaxCalendarWeek; week++)
            {
                var weekEvent = $"Week{week}";
                if (!isOn(weekEvent))
                    continue;

                // A week can be on outside its own dates: until the hourly calendar check turns it, or when staff start it by hand.
                DateTime? end = week == EventManager.CalendarWeek(nowUtc) ? WeekEnd(nowUtc) : null;

                var quest = string.Join(", ", names.Portals[weekEvent].Select(portal => QuestName(portal, week)).Distinct());
                if (quest.Length > 0)
                    rows.Add(new Rotation("Weekly quest in Town Network", quest, end));

                var invaders = InvadersOf(week, names);
                if (invaders.Length > 0)
                    rows.Add(new Rotation(InvasionLabel, invaders, end));
            }
            return rows;
        }

        private const string InvasionLabel = "Weekly invasion outside Yaraq";

        private static string InvadersOf(int week, Names names) => string.Join(", ", names.Invaders[$"Week{week}"].Select(InvaderName).Distinct().Order(StringComparer.Ordinal));

        /// <summary>
        /// Ends when other invaders are due to take over: Week53 and Week1 share theirs, so the turn of the year changes nothing.
        /// A coming week counts unless its event is missing or disabled, since the calendar cannot start it then.
        /// </summary>
        internal static Rotation Invasion(DateTime nowUtc, Func<string, GameEventState> status, Names names)
        {
            var week = EventManager.CalendarWeek(nowUtc);
            var invaders = InvadersOf(week, names);
            if (invaders.Length == 0 || status($"Week{week}") != GameEventState.On)
                return null;

            var end = WeekEnd(nowUtc);
            for (var i = 0; i < EventManager.MaxCalendarWeek; i++)
            {
                var next = EventManager.CalendarWeek(end);
                if (InvadersOf(next, names) != invaders || status($"Week{next}") is GameEventState.Undef or GameEventState.Disabled)
                    break;
                end = WeekEnd(end);
            }
            return new Rotation(InvasionLabel, invaders, end);
        }

        /// <summary>The first midnight UTC that falls in another calendar week.</summary>
        internal static DateTime WeekEnd(DateTime nowUtc)
        {
            var end = nowUtc.Date.AddDays(1);
            while (EventManager.CalendarWeek(end) == EventManager.CalendarWeek(nowUtc))
                end = end.AddDays(1);
            return end;
        }

        private static readonly Regex AroundQuestName = new(@"^Quest Explorer Portal Week\d+( - )?|^Portal to | Quest Area$| portal$", RegexOptions.IgnoreCase);

        /// <summary>
        /// The quest a portal is named after: "Quest Explorer Portal Week7 - Hieromancer's Armor", "Portal to Pet Shop Quest Area".
        /// A plain "Quest Explorer Portal Week20" names none, so it is shown as "Week 20".
        /// </summary>
        internal static string QuestName(string portal, int week)
        {
            var quest = AroundQuestName.Replace(portal, "");
            return quest.Length > 0 ? quest : $"Week {week}";
        }

        /// <summary>"Invading Elemental" -> "Elemental".</summary>
        internal static string InvaderName(string creature) => Regex.Replace(creature, "^Invading ", "");

        private static void ReadNames()
        {
            try
            {
                using var world = new WorldDbContext();
                _names = new Names(ReadPortals(world), ReadInvaders(world));
            }
            catch (Exception ex)
            {
                log.Error("[WeeklyRotations] could not read the weekly quest and invasion names; keeping the last ones", ex);
            }
        }

        /// <summary>Placed week controller -> portal.</summary>
        internal static ILookup<string, string> ReadPortals(WorldDbContext world)
            => (from placed in world.LandblockInstance
                join gate in world.WeeniePropertiesString on placed.WeenieClassId equals gate.ObjectId
                join spawn in world.WeeniePropertiesGenerator on placed.WeenieClassId equals spawn.ObjectId
                join portal in world.Weenie on spawn.WeenieClassId equals portal.ClassId
                join name in world.WeeniePropertiesString on portal.ClassId equals name.ObjectId
                where placed.Landblock == TownNetworkLandblock
                    && gate.Type == (ushort)PropertyString.GeneratorEvent
                    && portal.Type == (int)WeenieType.Portal
                    && name.Type == (ushort)PropertyString.Name
                select new { Event = gate.Value, Name = name.Value })
                .Distinct().ToLookup(r => EventManager.GetEventName(r.Event), r => r.Name, StringComparer.OrdinalIgnoreCase);

        /// <summary>Placed master -> week controller -> invasion generator -> creature.</summary>
        internal static ILookup<string, string> ReadInvaders(WorldDbContext world)
            => (from placed in world.LandblockInstance
                join controller in world.WeeniePropertiesGenerator on placed.WeenieClassId equals controller.ObjectId
                join gate in world.WeeniePropertiesString on controller.WeenieClassId equals gate.ObjectId
                join invasion in world.WeeniePropertiesGenerator on controller.WeenieClassId equals invasion.ObjectId
                join creature in world.WeeniePropertiesGenerator on invasion.WeenieClassId equals creature.ObjectId
                join name in world.WeeniePropertiesString on creature.WeenieClassId equals name.ObjectId
                where placed.WeenieClassId == InvasionMaster && YaraqLandblocks.Contains(placed.Landblock.Value)
                    && gate.Type == (ushort)PropertyString.GeneratorEvent
                    && name.Type == (ushort)PropertyString.Name
                select new { Event = gate.Value, Name = name.Value })
                .Distinct().ToLookup(r => EventManager.GetEventName(r.Event), r => r.Name, StringComparer.OrdinalIgnoreCase);
    }
}
