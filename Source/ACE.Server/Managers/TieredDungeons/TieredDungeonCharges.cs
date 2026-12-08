using System;
using System.Data;
using System.Data.Common;

using Microsoft.EntityFrameworkCore;

using ACE.Database.Models.Shard;

namespace ACE.Server.Managers.TieredDungeons
{
    /// <summary>
    /// The account's Tiered Colosseum reward charges, in the shard table tiered_colosseum_charges: one row per account
    /// with the time it is full again (the math is in TieredDungeonRegistry). Deliberately NOT account_quest, where
    /// every row raises the account's quest bonus.
    ///
    /// Read and written only when a player asks the tier Arbitrator for a reward (one row by primary key, short timeout),
    /// never on a combat or tick path. The server creates the table the first time it needs it;
    /// Database/Updates/Shard/2026-12-07-00-Tiered-Colosseum-Charges.sql holds the same statement.
    /// </summary>
    public static class TieredDungeonCharges
    {
        private static readonly log4net.ILog log =
            log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly object schemaLock = new();
        private static volatile bool schemaReady;

        public readonly struct Result
        {
            /// <summary>False when there was no charge to spend (nothing was written).</summary>
            public bool Spent { get; init; }
            /// <summary>The stored time before this call (null = no row), for a refund.</summary>
            public DateTime? Before { get; init; }
            /// <summary>Charges left after this call.</summary>
            public int Left { get; init; }
            /// <summary>Time until one more charge returns.</summary>
            public TimeSpan NextIn { get; init; }
        }

        /// <summary>Spends one charge if the account has one, in one transaction. False when the database failed: the
        /// caller must give nothing.</summary>
        public static bool TrySpend(uint accountId, int maxCharges, TimeSpan refill, out Result result)
        {
            result = default;
            try
            {
                EnsureSchema();
                using var ctx = new ShardDbContext();
                var con = Open(ctx);
                using var tx = con.BeginTransaction();

                DateTime? before = null;
                using (var read = NewCommand(con, tx))
                {
                    read.CommandText = "SELECT full_at_utc FROM tiered_colosseum_charges WHERE account_id = @account FOR UPDATE";
                    AddParam(read, "@account", accountId);
                    if (read.ExecuteScalar() is DateTime stored)
                        before = DateTime.SpecifyKind(stored, DateTimeKind.Utc);
                }

                var now = DateTime.UtcNow;
                var after = before;
                var spent = TieredDungeonRegistry.AvailableCharges(before, now, maxCharges, refill) > 0;
                if (spent)
                {
                    after = TieredDungeonRegistry.SpendCharge(before, now, refill);
                    Write(con, tx, accountId, after.Value);
                }
                tx.Commit();

                result = new Result
                {
                    Spent = spent,
                    Before = before,
                    Left = TieredDungeonRegistry.AvailableCharges(after, now, maxCharges, refill),
                    NextIn = TieredDungeonRegistry.NextChargeIn(after, now, maxCharges, refill),
                };
                return true;
            }
            catch (Exception ex)
            {
                log.Error($"[TIERED] reward charge for account {accountId} could not be read or spent: {ex.GetBaseException().Message}");
                return false;
            }
        }

        /// <summary>Puts back the charge of a <see cref="TrySpend"/> whose reward could not be delivered.</summary>
        public static void Refund(uint accountId, Result spend)
        {
            try
            {
                using var ctx = new ShardDbContext();
                Write(Open(ctx), null, accountId, spend.Before ?? DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                log.Error($"[TIERED] account {accountId} LOST a reward charge: nothing was delivered and the refund failed: {ex.GetBaseException().Message}");
            }
        }

        private static void Write(DbConnection con, DbTransaction tx, uint accountId, DateTime fullAtUtc)
        {
            using var cmd = NewCommand(con, tx);
            cmd.CommandText = "INSERT INTO tiered_colosseum_charges (account_id, full_at_utc) VALUES (@account, @full) " +
                              "ON DUPLICATE KEY UPDATE full_at_utc = VALUES(full_at_utc)";
            AddParam(cmd, "@account", accountId);
            AddParam(cmd, "@full", fullAtUtc);
            cmd.ExecuteNonQuery();
        }

        /// <summary>Creates the table if it is missing (once per run). Same statement as the update file.</summary>
        private static void EnsureSchema()
        {
            if (schemaReady)
                return;
            lock (schemaLock)
            {
                if (schemaReady)
                    return;
                using var ctx = new ShardDbContext();
                using var cmd = NewCommand(Open(ctx), null);
                cmd.CommandText = CreateTableSql;
                cmd.ExecuteNonQuery();
                schemaReady = true;
            }
        }

        internal const string CreateTableSql = @"
CREATE TABLE IF NOT EXISTS `tiered_colosseum_charges` (
  `account_id` INT UNSIGNED NOT NULL,
  `full_at_utc` DATETIME(6) NOT NULL,
  PRIMARY KEY (`account_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='Tiered Colosseum reward charges per account (TieredDungeonCharges)';";

        private static DbConnection Open(ShardDbContext ctx)
        {
            var con = ctx.Database.GetDbConnection();
            if (con.State != ConnectionState.Open)
                con.Open();
            return con;
        }

        /// <summary>A command with a short timeout: this runs on a game thread.</summary>
        private static DbCommand NewCommand(DbConnection con, DbTransaction tx)
        {
            var cmd = con.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandTimeout = 5;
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
