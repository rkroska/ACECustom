using System;
using System.Collections.Generic;
using System.Linq;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>
    /// A player's own kills per hour for the portal dashboard: finished clock hours only, from the same counters as the staff
    /// Kill Rates page but without its judgements. Nothing here says whether an hour was "clean" or "steady", when the first or
    /// last kill was, or how anyone else did, so none of it can be used to work out what the staff reports look for.
    /// </summary>
    public static class AccountKillRates
    {
        /// <summary>Clock hours the average and the style split cover (7 days).</summary>
        public const int WindowHours = 7 * 24;

        /// <summary>Finished hours listed one by one.</summary>
        public const int RecentHours = 12;

        /// <summary>One finished clock hour.</summary>
        public sealed record Hour(long Start, int Kills);

        /// <summary>One character of the account that landed kills in the window.</summary>
        public sealed record Character(uint Guid, string Name, IReadOnlyList<Hour> Recent, int Today, int Week, int AveragePerHour,
            IReadOnlyDictionary<string, int> Styles);

        /// <summary>The answer for one account. HistoryUnavailable: the saved hours could not be read.</summary>
        public sealed record Report(IReadOnlyList<Character> Characters, bool HistoryUnavailable);

        /// <summary>
        /// The report for the characters in <paramref name="own"/> (id to name). Rows of any other character are dropped,
        /// wherever they came from, and the running hour is left out.
        /// </summary>
        /// <param name="own">The signed-in account's characters.</param>
        /// <param name="memory">This server run's hour records (any characters).</param>
        /// <param name="loadHistory">Reads saved rows from one UTC hour number to another for those ids; may throw.</param>
        /// <param name="now">Unix seconds now.</param>
        public static Report Build(IReadOnlyDictionary<uint, string> own, Func<long, IEnumerable<KillRateStore.HourRecord>> memory,
            Func<long, long, IReadOnlyCollection<uint>, List<KillRateStore.HourRecord>> loadHistory, long now)
        {
            if (own == null || own.Count == 0)
                return new Report(Array.Empty<Character>(), false);

            var nowHour = KillRateStore.HourOf(now);
            var lastHour = nowHour - 1;
            var firstHour = lastHour - WindowHours + 1;
            var todayFirstHour = nowHour / 24 * 24;

            // memory first: of equal copies of a run's hour MergeRuns keeps the first, and memory is the newer
            var records = new List<KillRateStore.HourRecord>();
            for (var h = Math.Max(firstHour, nowHour - KillRateStore.HoursKept + 1); h <= lastHour; h++)
                records.AddRange(memory(h));

            var historyUnavailable = false;
            try
            {
                records.AddRange(loadHistory(firstHour, lastHour, own.Keys.ToList()));
            }
            catch (Exception)
            {
                historyUnavailable = true;
            }

            var mine = records.Where(r => own.ContainsKey(r.Guid) && r.Hour >= firstHour && r.Hour <= lastHour && r.Total > 0);
            var characters = KillRateStore.MergeRuns(mine)
                .GroupBy(r => r.Guid)
                .Select(g =>
                {
                    var byHour = g.ToDictionary(r => r.Hour, r => r.Total);
                    var week = byHour.Values.Sum();

                    var styles = new Dictionary<string, int>();
                    for (var s = 0; s < KillRateStore.StyleCount; s++)
                    {
                        var kills = g.Sum(r => r.Styles[s]);
                        if (kills > 0)
                            styles[((KillStyle)s).ToString()] = kills;
                    }

                    var recent = Enumerable.Range(0, RecentHours)
                        .Select(i => lastHour - RecentHours + 1 + i)
                        .Select(h => new Hour(h * KillRateStore.HourSeconds, byHour.TryGetValue(h, out var kills) ? kills : 0))
                        .ToList();

                    return new Character(g.Key, own[g.Key], recent,
                        byHour.Where(kv => kv.Key >= todayFirstHour).Sum(kv => kv.Value),
                        week,
                        // per hour with kills: hours not played would only say how long the player slept
                        (int)Math.Round((double)week / byHour.Count),
                        styles);
                })
                .OrderByDescending(c => c.Week)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new Report(characters, historyUnavailable);
        }
    }
}
