using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Text.Json;

using ACE.Database.Models.Shard;

using Microsoft.EntityFrameworkCore;

namespace ACE.Server.Managers
{
    /// <summary>
    /// Player Reports kept in the shard table player_report (created on first use): one row per report, the whole report as JSON,
    /// with the few columns the page's list needs beside it. A daily report also carries the UTC day it is for (daily_day, unique),
    /// and player_report_daily counts the tries at each day's report, so neither a restart nor an uncertain save leads to a
    /// second daily report for the same day.
    /// </summary>
    public static class PlayerReportStore
    {
        private const string Table = "player_report";
        private const string DailyTable = "player_report_daily";
        private static readonly object SchemaLock = new();
        private static volatile bool _schemaReady;

        /// <summary>The stored JSON uses the same names as the portal API (camelCase).</summary>
        internal static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        /// <summary>Saves a new report and sets its Id. <paramref name="dailyDay"/>: the UTC day a daily report is for (null for Run
        /// now); a second report for the same day is refused by the database.</summary>
        public static long Save(PlayerReportDto report, DateTime? dailyDay)
        {
            EnsureSchema();
            var json = JsonSerializer.Serialize(report, JsonOptions);

            using var ctx = new ShardDbContext();
            var con = Open(ctx);
            using var cmd = NewCommand(con);
            // one round trip: the id comes back with the insert, not from a second query that could fail on its own
            cmd.CommandText = $@"INSERT INTO `{Table}` (created_at, window_start, window_end, trigger_kind, daily_day, requested_by,
                    item_count, critical_count, high_count, report_json)
                VALUES (@created, @start, @end, @trigger, @day, @by, @items, @critical, @high, @json);
                SELECT LAST_INSERT_ID();";
            AddParam(cmd, "@created", report.CreatedUtc);
            AddParam(cmd, "@start", report.WindowStartUtc);
            AddParam(cmd, "@end", report.WindowEndUtc);
            AddParam(cmd, "@trigger", report.Trigger ?? PlayerReportManager.TriggerManual);
            AddParam(cmd, "@day", dailyDay?.Date);
            AddParam(cmd, "@by", string.IsNullOrEmpty(report.RequestedBy) ? null : PlayerReportBuilder.Cut(report.RequestedBy, 64));
            AddParam(cmd, "@items", report.Items.Count);
            AddParam(cmd, "@critical", report.Items.Count(i => i.Severity == PlayerReportBuilder.SeverityCritical));
            AddParam(cmd, "@high", report.Items.Count(i => i.Severity == PlayerReportBuilder.SeverityHigh));
            AddParam(cmd, "@json", json);
            report.Id = Convert.ToInt64(cmd.ExecuteScalar());
            return report.Id;
        }

        /// <summary>Whether <paramref name="day"/> has its daily report, and the tries at it so far (with when the next may start).</summary>
        public static (bool Done, int Attempts, DateTime? RetryAfterUtc) DailyState(DateTime day)
        {
            EnsureSchema();
            using var ctx = new ShardDbContext();
            var con = Open(ctx);
            bool done;
            using (var cmd = NewCommand(con))
            {
                cmd.CommandText = $"SELECT COUNT(*) FROM `{Table}` WHERE daily_day = @day";
                AddParam(cmd, "@day", day.Date);
                done = Convert.ToInt64(cmd.ExecuteScalar()) > 0;
            }

            using (var cmd = NewCommand(con))
            {
                cmd.CommandText = $"SELECT attempts, retry_after FROM `{DailyTable}` WHERE daily_day = @day";
                AddParam(cmd, "@day", day.Date);
                using var r = cmd.ExecuteReader();
                if (!r.Read())
                    return (done, 0, null);

                var attempts = Convert.ToInt32(r.GetValue(0));
                DateTime? retryAfter = r.IsDBNull(1) ? null : Utc(r.GetDateTime(1));
                return (done, attempts, retryAfter);
            }
        }

        /// <summary>Counts a try at <paramref name="day"/>'s report, before it runs (a crash part way still counts).</summary>
        public static void RecordDailyAttempt(DateTime day, DateTime retryAfterUtc)
        {
            EnsureSchema();
            using var ctx = new ShardDbContext();
            var con = Open(ctx);
            using var cmd = NewCommand(con);
            cmd.CommandText = $@"INSERT INTO `{DailyTable}` (daily_day, attempts, retry_after, updated_at) VALUES (@day, 1, @retry, @now)
                ON DUPLICATE KEY UPDATE attempts = attempts + 1, retry_after = @retry, updated_at = @now";
            AddParam(cmd, "@day", day.Date);
            AddParam(cmd, "@retry", retryAfterUtc);
            AddParam(cmd, "@now", DateTime.UtcNow);
            cmd.ExecuteNonQuery();
        }

        /// <summary>Records why <paramref name="day"/>'s try failed, and when the next may start.</summary>
        public static void RecordDailyFailure(DateTime day, string error, DateTime retryAfterUtc)
        {
            EnsureSchema();
            using var ctx = new ShardDbContext();
            var con = Open(ctx);
            using var cmd = NewCommand(con);
            cmd.CommandText = $"UPDATE `{DailyTable}` SET last_error = @error, retry_after = @retry, updated_at = @now WHERE daily_day = @day";
            AddParam(cmd, "@day", day.Date);
            AddParam(cmd, "@error", PlayerReportBuilder.Cut(error ?? "", 1000));
            AddParam(cmd, "@retry", retryAfterUtc);
            AddParam(cmd, "@now", DateTime.UtcNow);
            cmd.ExecuteNonQuery();
        }

        /// <summary>The newest reports first.</summary>
        public static List<PlayerReportListItemDto> List(int max)
        {
            EnsureSchema();
            using var ctx = new ShardDbContext();
            var con = Open(ctx);
            using var cmd = NewCommand(con);
            cmd.CommandText = $@"SELECT id, created_at, window_start, window_end, trigger_kind, requested_by, item_count, critical_count, high_count
                FROM `{Table}` ORDER BY id DESC LIMIT @max";
            AddParam(cmd, "@max", Math.Max(1, max));

            var list = new List<PlayerReportListItemDto>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new PlayerReportListItemDto
                {
                    Id = Convert.ToInt64(r.GetValue(0)),
                    CreatedUtc = Utc(r.GetDateTime(1)),
                    WindowStartUtc = Utc(r.GetDateTime(2)),
                    WindowEndUtc = Utc(r.GetDateTime(3)),
                    Trigger = r.GetString(4),
                    RequestedBy = r.IsDBNull(5) ? null : r.GetString(5),
                    ItemCount = Convert.ToInt32(r.GetValue(6)),
                    CriticalCount = Convert.ToInt32(r.GetValue(7)),
                    HighCount = Convert.ToInt32(r.GetValue(8)),
                });
            }

            return list;
        }

        /// <summary>One whole report; null when there is no such report.</summary>
        public static PlayerReportDto Load(long id)
        {
            EnsureSchema();
            using var ctx = new ShardDbContext();
            var con = Open(ctx);
            using var cmd = NewCommand(con);
            cmd.CommandText = $"SELECT report_json FROM `{Table}` WHERE id = @id";
            AddParam(cmd, "@id", id);
            if (cmd.ExecuteScalar() is not string json)
                return null;

            var report = JsonSerializer.Deserialize<PlayerReportDto>(json, JsonOptions);
            if (report != null)
                report.Id = id;
            return report;
        }

        /// <summary>When the newest report of this kind was made; null when there is none.</summary>
        public static DateTime? LastCreatedUtc(string trigger)
        {
            EnsureSchema();
            using var ctx = new ShardDbContext();
            var con = Open(ctx);
            using var cmd = NewCommand(con);
            cmd.CommandText = $"SELECT MAX(created_at) FROM `{Table}` WHERE trigger_kind = @trigger";
            AddParam(cmd, "@trigger", trigger);
            return cmd.ExecuteScalar() is DateTime last ? Utc(last) : null;
        }

        /// <summary>Deletes reports older than <paramref name="keepDays"/> days (0 or less keeps them all). Returns how many.</summary>
        public static int Prune(int keepDays)
        {
            if (keepDays <= 0)
                return 0;

            EnsureSchema();
            using var ctx = new ShardDbContext();
            var con = Open(ctx);
            using (var tries = NewCommand(con))
            {
                tries.CommandText = $"DELETE FROM `{DailyTable}` WHERE daily_day < @cutoff";
                AddParam(tries, "@cutoff", DateTime.UtcNow.AddDays(-keepDays).Date);
                tries.ExecuteNonQuery();
            }

            using var cmd = NewCommand(con);
            cmd.CommandText = $"DELETE FROM `{Table}` WHERE created_at < @cutoff";
            AddParam(cmd, "@cutoff", DateTime.UtcNow.AddDays(-keepDays));
            return cmd.ExecuteNonQuery();
        }

        /// <summary>Creates player_report and player_report_daily if they are missing (once per run). Same statements as the update file.</summary>
        private static void EnsureSchema()
        {
            if (_schemaReady)
                return;

            lock (SchemaLock)
            {
                if (_schemaReady)
                    return;

                using var ctx = new ShardDbContext();
                var con = Open(ctx);
                foreach (var sql in new[] { CreateTableSql, CreateDailyTableSql })
                {
                    using var cmd = NewCommand(con);
                    cmd.CommandText = sql;
                    cmd.ExecuteNonQuery();
                }

                _schemaReady = true;
            }
        }

        /// <summary>Same statement as Database/Updates/Shard/2026-12-11-00-Player-Report.sql.</summary>
        internal const string CreateTableSql = @"
CREATE TABLE IF NOT EXISTS `player_report` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `created_at` DATETIME NOT NULL,
  `window_start` DATETIME NOT NULL,
  `window_end` DATETIME NOT NULL,
  `trigger_kind` VARCHAR(16) NOT NULL,
  `daily_day` DATE NULL,
  `requested_by` VARCHAR(64) NULL,
  `item_count` INT NOT NULL DEFAULT 0,
  `critical_count` INT NOT NULL DEFAULT 0,
  `high_count` INT NOT NULL DEFAULT 0,
  `report_json` MEDIUMTEXT NOT NULL,
  PRIMARY KEY (`id`),
  UNIQUE KEY `ux_player_report_daily_day` (`daily_day`),
  KEY `ix_player_report_created` (`created_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='Player Reports: action items from Discord ranked by Claude (PlayerReportManager)';";

        /// <summary>Same statement as Database/Updates/Shard/2026-12-11-00-Player-Report.sql.</summary>
        internal const string CreateDailyTableSql = @"
CREATE TABLE IF NOT EXISTS `player_report_daily` (
  `daily_day` DATE NOT NULL,
  `attempts` INT NOT NULL DEFAULT 0,
  `retry_after` DATETIME NULL,
  `last_error` VARCHAR(1000) NULL,
  `updated_at` DATETIME NOT NULL,
  PRIMARY KEY (`daily_day`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='Player Reports: tries at each day''s daily report (PlayerReportManager)';";

        /// <summary>A stored UTC DATETIME (read back without a kind).</summary>
        private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

        /// <summary>The shard connection of <paramref name="ctx"/>, opened if it is not yet.</summary>
        private static DbConnection Open(ShardDbContext ctx)
        {
            var con = ctx.Database.GetDbConnection();
            if (con.State != ConnectionState.Open)
                con.Open();
            return con;
        }

        private static DbCommand NewCommand(DbConnection con)
        {
            var cmd = con.CreateCommand();
            cmd.CommandTimeout = 30;
            return cmd;
        }

        /// <summary>Adds a parameter; null becomes DBNull.</summary>
        private static void AddParam(DbCommand cmd, string name, object value)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
    }
}
