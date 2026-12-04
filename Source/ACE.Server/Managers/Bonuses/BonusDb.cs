using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;

using log4net;
using Microsoft.EntityFrameworkCore;

using ACE.Database.Models.Shard;

namespace ACE.Server.Managers.Bonuses
{
    /// <summary>
    /// Two shard tables, created on first use (same statements as Database/Updates/Shard/2026-12-02-00-Bonus-Engine.sql):
    /// bonus_change_log (who changed what on the Bonuses page / commands, old -> new) and bonus_paid (bonus extra paid per
    /// event, account and reward: the per-account cap and the exploit alarm). A failed write never undoes an edit or a reward.
    /// </summary>
    public static class BonusDb
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(BonusDb));
        private static readonly object _schemaLock = new();
        private static volatile bool _schemaReady;

        public const string CreateSql = @"
CREATE TABLE IF NOT EXISTS `bonus_change_log` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `changed_at` DATETIME NOT NULL,
  `actor` VARCHAR(64) NOT NULL,
  `action` VARCHAR(64) NOT NULL,
  `detail` VARCHAR(512) NULL,
  `old_json` MEDIUMTEXT NULL,
  `new_json` MEDIUMTEXT NULL,
  PRIMARY KEY (`id`),
  KEY `ix_changed_at` (`changed_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS `bonus_paid` (
  `event_key` VARCHAR(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
  `account_id` INT UNSIGNED NOT NULL,
  `reward` VARCHAR(32) NOT NULL,
  `extra` BIGINT NOT NULL,
  `updated_at` DATETIME NOT NULL,
  PRIMARY KEY (`event_key`, `account_id`, `reward`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;";

        public sealed class Change
        {
            public long Id { get; set; }
            public DateTime ChangedAtUtc { get; set; }
            public string Actor { get; set; }
            public string Action { get; set; }
            public string Detail { get; set; }
            public string OldJson { get; set; }
            public string NewJson { get; set; }
        }

        public static void LogChange(string actor, string action, string detail, string oldJson, string newJson)
        {
            try
            {
                EnsureSchema();
                using var ctx = new ShardDbContext();
                var con = Open(ctx);
                using var cmd = NewCommand(con);
                cmd.CommandText = "INSERT INTO bonus_change_log (changed_at, actor, action, detail, old_json, new_json) VALUES (@at, @actor, @action, @detail, @old, @new)";
                AddParam(cmd, "@at", DateTime.UtcNow);
                AddParam(cmd, "@actor", Trim(actor, 64) ?? "server");
                AddParam(cmd, "@action", Trim(action, 64) ?? "?");
                AddParam(cmd, "@detail", Trim(detail, 512));
                AddParam(cmd, "@old", oldJson);
                AddParam(cmd, "@new", newJson);
                cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                log.Error($"[Bonus] change log write failed ({actor} {action}): {ex.GetBaseException().Message}");
            }
        }

        public static List<Change> ListChanges(int limit)
        {
            var list = new List<Change>();
            EnsureSchema();
            using var ctx = new ShardDbContext();
            var con = Open(ctx);
            using var cmd = NewCommand(con);
            cmd.CommandText = "SELECT id, changed_at, actor, action, detail, old_json, new_json FROM bonus_change_log ORDER BY id DESC LIMIT @limit";
            AddParam(cmd, "@limit", Math.Clamp(limit, 1, 500));
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new Change
                {
                    Id = r.GetInt64(0),
                    ChangedAtUtc = DateTime.SpecifyKind(r.GetDateTime(1), DateTimeKind.Utc),
                    Actor = r.GetString(2),
                    Action = r.GetString(3),
                    Detail = r.IsDBNull(4) ? null : r.GetString(4),
                    OldJson = r.IsDBNull(5) ? null : r.GetString(5),
                    NewJson = r.IsDBNull(6) ? null : r.GetString(6),
                });
            return list;
        }

        /// <summary>Upserts the changed extra counters in one transaction. False = nothing written (caller retries next tick).</summary>
        public static bool SavePaid(IReadOnlyList<(BonusEngine.PaidKey key, long extra)> rows)
        {
            if (rows == null || rows.Count == 0)
                return true;
            try
            {
                EnsureSchema();
                using var ctx = new ShardDbContext();
                var con = Open(ctx);
                using var tx = con.BeginTransaction();
                foreach (var (k, extra) in rows)
                {
                    using var cmd = NewCommand(con);
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT INTO bonus_paid (event_key, account_id, reward, extra, updated_at) VALUES (@e, @a, @r, @x, @at) " +
                                      "ON DUPLICATE KEY UPDATE extra = GREATEST(extra, VALUES(extra)), updated_at = VALUES(updated_at)";
                    AddParam(cmd, "@e", Trim(k.EventKey, 64));
                    AddParam(cmd, "@a", k.AccountId);
                    AddParam(cmd, "@r", k.Reward.ToString());
                    AddParam(cmd, "@x", extra);
                    AddParam(cmd, "@at", DateTime.UtcNow);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
                return true;
            }
            catch (Exception ex)
            {
                log.Error($"[Bonus] bonus_paid write failed ({rows.Count} row(s)): {ex.GetBaseException().Message}");
                return false;
            }
        }

        public static List<(BonusEngine.PaidKey key, long extra)> LoadPaid(IEnumerable<string> eventKeys)
        {
            var list = new List<(BonusEngine.PaidKey, long)>();
            var keys = new List<string>(eventKeys);
            if (keys.Count == 0)
                return list;
            EnsureSchema();
            using var ctx = new ShardDbContext();
            var con = Open(ctx);
            using var cmd = NewCommand(con);
            var names = new List<string>();
            for (var i = 0; i < keys.Count; i++)
            {
                names.Add("@k" + i);
                AddParam(cmd, "@k" + i, keys[i]);
            }
            cmd.CommandText = $"SELECT event_key, account_id, reward, extra FROM bonus_paid WHERE event_key IN ({string.Join(",", names)})";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (!BonusRewards.TryParse(r.GetString(2), out var reward))
                    continue;
                list.Add((new BonusEngine.PaidKey(r.GetString(0), Convert.ToUInt32(r.GetValue(1)), reward), r.GetInt64(3)));
            }
            return list;
        }

        private static void EnsureSchema()
        {
            if (_schemaReady) return;
            lock (_schemaLock)
            {
                if (_schemaReady) return;
                using var ctx = new ShardDbContext();
                var con = Open(ctx);
                foreach (var stmt in CreateSql.Split(";", StringSplitOptions.RemoveEmptyEntries))
                {
                    if (string.IsNullOrWhiteSpace(stmt))
                        continue;
                    using var cmd = NewCommand(con);
                    cmd.CommandText = stmt;
                    cmd.ExecuteNonQuery();
                }
                _schemaReady = true;
            }
        }

        private static string Trim(string s, int max) => s == null ? null : (s.Length > max ? s.Substring(0, max) : s);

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
            cmd.CommandTimeout = 10;
            return cmd;
        }

        private static void AddParam(DbCommand cmd, string name, object value)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
    }
}
