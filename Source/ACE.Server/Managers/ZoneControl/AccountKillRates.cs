using System;
using System.Collections.Generic;
using System.Linq;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>
    /// A player's own kills and luminance per hour for the portal dashboard: finished clock hours only, from the same counters as the staff
    /// Kill Rates page but without its judgements. Nothing here says whether an hour was "clean" or "steady", when the first or
    /// last kill was, or how anyone else did, so none of it can be used to work out what the staff reports look for.
    /// </summary>
    public static class AccountKillRates
    {
        /// <summary>Clock hours the average and the style split cover (7 days).</summary>
        public const int WindowHours = 7 * 24;

        /// <summary>Finished hours listed one by one.</summary>
        public const int RecentHours = 12;

        /// <summary>One finished clock hour. Luminance is null when that hour was not recorded.</summary>
        public sealed record Hour(long Start, int Kills, long? Luminance);

        /// <summary>
        /// One character of the account with kills or luminance in the window. TodayLuminance covers today's recorded hours
        /// and is null when none of today's finished hours were recorded.
        /// </summary>
        public sealed record Character(uint Guid, string Name, IReadOnlyList<Hour> Recent, int Today, int Week, int AveragePerHour,
            long? TodayLuminance, IReadOnlyDictionary<string, int> Styles);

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
        /// <param name="loadLuminance">Reads luminance rows and coverage marks (see <see cref="LumRateStore"/>); may throw.</param>
        public static Report Build(IReadOnlyDictionary<uint, string> own, Func<long, IEnumerable<KillRateStore.HourRecord>> memory,
            Func<long, long, IReadOnlyCollection<uint>, List<KillRateStore.HourRecord>> loadHistory,
            Func<long, long, IReadOnlyCollection<uint>, List<(long Hour, uint Guid, long Amount)>> loadLuminance, long now)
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

            var covered = new HashSet<long>();
            var earned = new Dictionary<(uint Guid, long Hour), long>();
            try
            {
                foreach (var (hour, guid, amount) in loadLuminance(firstHour, lastHour, own.Keys.ToList()))
                {
                    if (hour < firstHour || hour > lastHour)
                        continue;
                    if (guid == LumRateStore.CoverageId)
                        covered.Add(hour);
                    else if (own.ContainsKey(guid) && amount > 0)
                        earned[(guid, hour)] = earned.GetValueOrDefault((guid, hour)) + amount;
                }
            }
            catch (Exception)
            {
                historyUnavailable = true;
            }

            var mine = records.Where(r => own.ContainsKey(r.Guid) && r.Hour >= firstHour && r.Hour <= lastHour && r.Total > 0);
            var kills = KillRateStore.MergeRuns(mine).ToLookup(r => r.Guid);
            var characters = kills.Select(g => g.Key)
                // a fellow can earn luminance without landing a single kill
                .Union(earned.Keys.Select(k => k.Guid))
                .Select(guid =>
                {
                    var byHour = kills[guid].ToDictionary(r => r.Hour, r => r.Total);
                    var week = byHour.Values.Sum();

                    var styles = new Dictionary<string, int>();
                    for (var s = 0; s < KillRateStore.StyleCount; s++)
                    {
                        var n = kills[guid].Sum(r => r.Styles[s]);
                        if (n > 0)
                            styles[((KillStyle)s).ToString()] = n;
                    }

                    // a saved amount is shown even in an hour with no coverage mark: it was recorded
                    long? Luminance(long h) =>
                        earned.TryGetValue((guid, h), out var amount) ? amount : covered.Contains(h) ? 0 : null;

                    var recent = Enumerable.Range(0, RecentHours)
                        .Select(i => lastHour - RecentHours + 1 + i)
                        .Select(h => new Hour(h * KillRateStore.HourSeconds, byHour.TryGetValue(h, out var n) ? n : 0, Luminance(h)))
                        .ToList();

                    var today = new List<long>();
                    for (var h = todayFirstHour; h <= lastHour; h++)
                        if (Luminance(h) is long amount)
                            today.Add(amount);

                    return new Character(guid, own[guid], recent,
                        byHour.Where(kv => kv.Key >= todayFirstHour).Sum(kv => kv.Value),
                        week,
                        // per hour with kills: hours not played would only say how long the player slept
                        byHour.Count == 0 ? 0 : (int)Math.Round((double)week / byHour.Count),
                        today.Count == 0 ? null : today.Sum(),
                        styles);
                })
                .OrderByDescending(c => c.Week)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new Report(characters, historyUnavailable);
        }
    }
}
