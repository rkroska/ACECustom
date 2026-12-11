using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading;

using log4net;
using Microsoft.EntityFrameworkCore;

using ACE.Database.Models.Shard;

namespace ACE.Server.Managers.ZoneControl
{
    /// <summary>Where the luminance hours are kept. The server uses the shard database; tests use memory.</summary>
    public interface ILumRateStorage
    {
        /// <summary>
        /// Adds each amount to its character's hour and notes the covered hours, all or nothing. Throws
        /// <see cref="LumCommitUnknownException"/> when the write may have happened; any other exception means it did not.
        /// </summary>
        void Add(IReadOnlyCollection<(long Hour, uint Guid, long Amount)> amounts, IReadOnlyCollection<long> covered);
        /// <summary>
        /// The rows from one UTC hour number to another for those characters, and for <see cref="LumRateStore.CoverageId"/>.
        /// </summary>
        List<(long Hour, uint Guid, long Amount)> Load(long fromHour, long toHour, IReadOnlyCollection<uint> characterIds);
    }

    /// <summary>The commit failed in a way that does not say whether the amounts were saved.</summary>
    public sealed class LumCommitUnknownException : Exception
    {
        public LumCommitUnknownException(Exception inner) : base(inner.Message, inner) { }
    }

    /// <summary>
    /// Luminance each character banked from kills and fellowship shares, per UTC clock hour, for the player's own dashboard.
    /// Only what was actually banked counts, so spending it, holding it or being over the bank cap never changes an hour.
    /// Amounts wait in memory and are written once a minute. An hour is "covered" when the recorder ran from its start to its
    /// end (it is marked once it has ended); an hour that is not covered shows as not recorded rather than as nothing earned.
    /// </summary>
    public sealed class LumRateStore
    {
        /// <summary>The character id of the row that marks an hour as covered.</summary>
        public const uint CoverageId = 0;

        /// <summary>Hours of amounts held while the database cannot be written.</summary>
        public const int RetryHours = 48;

        private static readonly ILog log = LogManager.GetLogger(typeof(LumRateStore));

        private readonly ILumRateStorage storage;
        private readonly object gate = new();
        private readonly object writeLock = new();
        private Dictionary<(long Hour, uint Guid), long> pending = new();
        /// <summary>The next hour to mark as covered; 0 until started.</summary>
        private long nextCovered;
        private bool failing;
        /// <summary>Hours whose amounts may have been lost in a save that may not have finished: never marked covered.</summary>
        private readonly HashSet<long> uncertain = new();

        public LumRateStore(ILumRateStorage storage) => this.storage = storage;

        /// <summary>Starts coverage at the first hour that begins from <paramref name="now"/> on.</summary>
        public void Start(long now)
        {
            lock (writeLock)
                nextCovered = KillRateStore.HourOf(now + KillRateStore.HourSeconds - 1);
        }

        /// <summary>Called on the reward path: memory only.</summary>
        public void Record(uint guid, long amount, long now)
        {
            if (amount <= 0 || guid == CoverageId)
                return;
            var key = (KillRateStore.HourOf(now), guid);
            lock (gate)
                pending[key] = pending.GetValueOrDefault(key) + amount;
        }

        public void Flush(long now)
        {
            lock (writeLock)
            {
                var hour = KillRateStore.HourOf(now);
                Dictionary<(long Hour, uint Guid), long> batch;
                lock (gate)
                {
                    batch = pending;
                    pending = new();
                }

                uncertain.RemoveWhere(h => h < hour - RetryHours);
                var covered = new List<long>();
                if (nextCovered > 0)
                    for (var h = Math.Max(nextCovered, hour - RetryHours); h < hour; h++)   // finished hours only: a crash mid-hour leaves it unmarked
                        if (!uncertain.Contains(h))
                            covered.Add(h);

                if (batch.Count == 0 && covered.Count == 0)
                    return;

                try
                {
                    storage.Add(batch.Select(kv => (kv.Key.Hour, kv.Key.Guid, kv.Value)).ToList(), covered);
                    if (nextCovered > 0 && nextCovered < hour)
                        nextCovered = hour;   // every finished hour was marked or is uncertain
                    if (failing)
                        log.Info("[LumRate] saving works again");
                    failing = false;
                }
                catch (LumCommitUnknownException ex)
                {
                    // Adding them again could count them twice, so this minute may be lost instead. Its hours are never
                    // marked covered, so they show as not recorded rather than as complete. Covered marks in this batch
                    // were written with the same amounts, so they are either both saved or both missing.
                    foreach (var key in batch.Keys)
                        uncertain.Add(key.Hour);
                    log.Warn($"[LumRate] a save may not have finished, not repeating it: {ex.GetBaseException().Message}");
                }
                catch (Exception ex)
                {
                    lock (gate)
                        foreach (var kv in batch.Where(kv => kv.Key.Hour >= hour - RetryHours))
                            pending[kv.Key] = pending.GetValueOrDefault(kv.Key) + kv.Value;
                    if (!failing)
                        log.Error($"[LumRate] saving failed, retrying each minute: {ex.GetBaseException().Message}");
                    failing = true;
                }
            }
        }

        /// <summary>The saved rows for those characters plus the coverage marks. Amounts still waiting are not included.</summary>
        public List<(long Hour, uint Guid, long Amount)> Load(long fromHour, long toHour, IReadOnlyCollection<uint> characterIds) =>
            storage.Load(fromHour, toHour, characterIds);
    }

    /// <summary>The server's <see cref="LumRateStore"/>, on the shard table lum_rate_hour, with its once-a-minute write.</summary>
    public static class LumRateTracker
    {
        /// <summary>Days of hours kept: the dashboard shows 7.</summary>
        private const int KeptDays = 31;

        private static readonly DatabaseStorage database = new();
        public static readonly LumRateStore Store = new(database);
        private static Timer timer;
        private static long prunedDay;
        private static int ticking;

        private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        /// <summary>Called once as the server starts.</summary>
        public static void Start()
        {
            Store.Start(Now);
            timer ??= new Timer(_ => Tick(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        }

        public static void Record(uint guid, long amount) => Store.Record(guid, amount, Now);

        public static void Flush() => Store.Flush(Now);

        private static void Tick()
        {
            // A slow database must not stack up waiting threads.
            if (Interlocked.Exchange(ref ticking, 1) != 0)
                return;
            try
            {
                Flush();
                var day = Now / 86400;
                if (day != prunedDay)
                {
                    database.Prune(KillRateStore.HourOf(Now) - KeptDays * 24);
                    prunedDay = day;
                }
            }
            catch (Exception ex)
            {
                LogManager.GetLogger(typeof(LumRateTracker)).Error($"[LumRate] {ex.GetBaseException().Message}");
            }
            finally
            {
                Interlocked.Exchange(ref ticking, 0);
            }
        }

        private sealed class DatabaseStorage : ILumRateStorage
        {
            /// <summary>Same SQL as Database/Updates/Shard/2026-12-08-00-Lum-Rate-Hour.sql.</summary>
            private const string CreateTableSql = @"
CREATE TABLE IF NOT EXISTS `lum_rate_hour` (
  `character_id` INT UNSIGNED NOT NULL,
  `hour_utc` DATETIME NOT NULL,
  `luminance` BIGINT NOT NULL DEFAULT 0,
  PRIMARY KEY (`character_id`, `hour_utc`),
  KEY `ix_lum_rate_hour_hour` (`hour_utc`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='Luminance banked from kills per character per UTC hour (LumRateTracker); character_id 0 marks a recorded hour';";

            private volatile bool schemaReady;
            private bool createWarned;

            public void Add(IReadOnlyCollection<(long Hour, uint Guid, long Amount)> amounts, IReadOnlyCollection<long> covered)
            {
                var committing = false;
                try
                {
                    using var ctx = new ShardDbContext();
                    var con = Open(ctx);
                    using var tx = con.BeginTransaction();
                    foreach (var (hour, guid, amount) in amounts.Concat(covered.Select(h => (h, LumRateStore.CoverageId, 0L))))
                    {
                        using var cmd = Command(con, @"INSERT INTO `lum_rate_hour` (character_id, hour_utc, luminance) VALUES (@cid, @hour, @lum)
                            ON DUPLICATE KEY UPDATE luminance = luminance + VALUES(luminance)");
                        cmd.Transaction = tx;
                        AddParam(cmd, "@cid", guid);
                        AddParam(cmd, "@hour", KillRateStore.HourStartUtc(hour));
                        AddParam(cmd, "@lum", amount);
                        cmd.ExecuteNonQuery();
                    }
                    committing = true;
                    tx.Commit();
                }
                // around the usings, so an error while closing a broken connection is covered too
                catch (Exception ex) when (committing)
                {
                    throw new LumCommitUnknownException(ex);
                }
            }

            public List<(long Hour, uint Guid, long Amount)> Load(long fromHour, long toHour, IReadOnlyCollection<uint> characterIds)
            {
                var list = new List<(long, uint, long)>();
                using var ctx = new ShardDbContext();
                var con = Open(ctx);
                var ids = (characterIds ?? Array.Empty<uint>()).Append(LumRateStore.CoverageId).ToList();
                using var cmd = Command(con, "SELECT character_id, hour_utc, luminance FROM `lum_rate_hour` WHERE hour_utc BETWEEN @from AND @to"
                    + KillRateHistory.CharacterFilter(ids.Count));
                AddParam(cmd, "@from", KillRateStore.HourStartUtc(fromHour));
                AddParam(cmd, "@to", KillRateStore.HourStartUtc(toHour));
                for (var i = 0; i < ids.Count; i++)
                    AddParam(cmd, $"@c{i}", ids[i]);

                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var start = DateTime.SpecifyKind(r.GetDateTime(1), DateTimeKind.Utc);
                    list.Add((KillRateStore.HourOf(new DateTimeOffset(start).ToUnixTimeSeconds()), Convert.ToUInt32(r.GetValue(0)), r.GetInt64(2)));
                }
                return list;
            }

            public void Prune(long beforeHour)
            {
                using var ctx = new ShardDbContext();
                var con = Open(ctx);
                using var cmd = Command(con, "DELETE FROM `lum_rate_hour` WHERE hour_utc < @cutoff");
                AddParam(cmd, "@cutoff", KillRateStore.HourStartUtc(beforeHour));
                cmd.ExecuteNonQuery();
            }

            private DbConnection Open(ShardDbContext ctx)
            {
                var con = ctx.Database.GetDbConnection();
                if (con.State != ConnectionState.Open)
                    con.Open();
                // Looked up first: a login without CREATE (SQL file run by hand) is then never asked for it.
                if (!schemaReady)
                    using (var find = Command(con, "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'lum_rate_hour'"))
                        schemaReady = Convert.ToInt64(find.ExecuteScalar()) > 0;
                if (!schemaReady)
                {
                    try
                    {
                        using var cmd = Command(con, CreateTableSql);
                        cmd.ExecuteNonQuery();
                        schemaReady = true;
                    }
                    catch (Exception ex)
                    {
                        // The query that follows fails while the table is missing.
                        if (!createWarned)
                            LogManager.GetLogger(typeof(LumRateTracker)).Warn($"[LumRate] could not create the table: {ex.Message}");
                        createWarned = true;
                    }
                }
                return con;
            }

            private static DbCommand Command(DbConnection con, string sql)
            {
                var cmd = con.CreateCommand();
                cmd.CommandTimeout = 10;
                cmd.CommandText = sql;
                return cmd;
            }

            private static void AddParam(DbCommand cmd, string name, object value)
            {
                var p = cmd.CreateParameter();
                p.ParameterName = name;
                p.Value = value;
                cmd.Parameters.Add(p);
            }
        }
    }
}
