using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;

using log4net;
using Microsoft.EntityFrameworkCore;

using ACE.Database.Models.Shard;

namespace ACE.Server.Market
{
    /// <summary>Listing states. Stored as text: never rename.</summary>
    public static class ListingState
    {
        /// <summary>Row written, item not yet confirmed in escrow.</summary>
        public const string PendingEscrow = "pending_escrow";
        /// <summary>Item saved in escrow; buyable.</summary>
        public const string Active = "active";
        /// <summary>Paid for; item waits in escrow for the buyer.</summary>
        public const string Sold = "sold";
        /// <summary>Buyer's claim in flight.</summary>
        public const string Claiming = "claiming";
        /// <summary>Buyer has the item.</summary>
        public const string Claimed = "claimed";
        /// <summary>In the seller's market stash (given to the Market Broker, unlisted, or ran out): not for sale; can be
        /// listed again or taken home with a claim.</summary>
        public const string Stashed = "stashed";
        /// <summary>Old rows only (before the stash): ran out unsold; treated like Stashed.</summary>
        public const string Expired = "expired";
        /// <summary>Seller took it down; item waits in escrow for the seller.</summary>
        public const string Cancelled = "cancelled";
        /// <summary>Seller's return in flight.</summary>
        public const string Returning = "returning";
        /// <summary>Seller has the item back.</summary>
        public const string Returned = "returned";
        /// <summary>The item never reached escrow (crash or refused move); nothing to return.</summary>
        public const string Failed = "failed";
        /// <summary>Staff froze it; nothing moves until staff release it.</summary>
        public const string Frozen = "frozen";

        /// <summary>States in which the listing still owns the item (or may: pending). One open listing per item.</summary>
        public static readonly string[] Open = { PendingEscrow, Stashed, Active, Sold, Claiming, Expired, Cancelled, Returning, Frozen };

        /// <summary>States where the item still counts against the seller's stash (sold items belong to the buyer).</summary>
        public static readonly string[] SellerOwned = { PendingEscrow, Stashed, Active, Expired, Cancelled, Returning, Frozen };

        /// <summary>States where the seller gets the item back with a claim.</summary>
        public static bool ReturnsToSeller(string s) => s == Stashed || s == Expired || s == Cancelled;

        /// <summary>States from which the seller can put the item up for sale.</summary>
        public static bool Listable(string s) => ReturnsToSeller(s);
    }

    public sealed class MarketListing
    {
        public long Id;
        public uint ItemGuid;
        public uint Wcid;
        public int StackSize;
        public string Name;
        public int ItemType;
        public int? Tier;
        public int? WieldReq;
        public int? SetId;
        public string Spells;
        public uint SellerAccount;
        public uint SellerChar;
        public string SellerName;
        public MarketCurrency Currency;
        public long Price;
        public long? Tax;
        public string State;
        public DateTime CreatedAt;
        public DateTime? ActiveAt;
        public DateTime EndsAt;
        public uint? BuyerAccount;
        public uint? BuyerChar;
        public string BuyerName;
        public DateTime? SoldAt;
        public DateTime? ClosedAt;
        public string Note;
        public string SnapshotJson;
    }

    public sealed class MarketOp
    {
        public long Id;
        public uint AccountId;
        public uint CharId;
        public MarketCurrency Currency;
        public string Kind;
        public long Amount;
        public string State;
        public DateTime CreatedAt;
    }

    public enum BuyResult
    {
        Ok,
        NotFound,
        NotActive,
        TooSoon,
        OwnListing,
        NotEnoughMoney,
        Ended,
        Failed,
        /// <summary>The buyer and seller share an IP address (Caleb, 2026-12-11: blocked, and logged for review).</summary>
        SameIp,
        /// <summary>The listing's price or currency is not what the buyer confirmed (relisted at a new price meanwhile).</summary>
        PriceChanged,
    }

    /// <summary>One row of the market's review log (market_flag).</summary>
    public sealed class MarketFlag
    {
        public long Id;
        public DateTime At;
        public string Kind;
        public long? ListingId;
        public uint SellerAccount;
        public uint BuyerAccount;
        public string BuyerName;
        public long Price;
        public MarketCurrency Currency;
        public string Detail;
    }

    /// <summary>
    /// The market's own tables in the shard database. Every wallet change is one MySQL transaction that also writes a
    /// journal row; nothing here writes a character or item row (items reach escrow through MarketService.Stash).
    /// Uses its own connections (MySQL provider taken from the shard context) so tests can point it at a scratch schema.
    /// </summary>
    public static class MarketDb
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(MarketDb));
        private static readonly object schemaLock = new();
        private static volatile bool schemaReady;

        /// <summary>Connection string; null = build from Config.js shard settings. Tests set this to a scratch schema.</summary>
        public static string ConnectionStringOverride { get; set; }

        public const string OpDeposit = "deposit";
        public const string OpWithdraw = "withdraw";
        public const string OpPending = "pending";
        public const string OpDone = "done";
        public const string OpCancelled = "cancelled";

        public const string CreateSql = @"
CREATE TABLE IF NOT EXISTS `market_config` (
  `k` VARCHAR(64) NOT NULL,
  `v` VARCHAR(256) NOT NULL,
  PRIMARY KEY (`k`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS `market_wallet` (
  `account_id` INT UNSIGNED NOT NULL,
  `currency` TINYINT UNSIGNED NOT NULL,
  `free` BIGINT NOT NULL DEFAULT 0,
  `held` BIGINT NOT NULL DEFAULT 0,
  `unpaid` BIGINT NOT NULL DEFAULT 0,
  PRIMARY KEY (`account_id`, `currency`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS `market_wallet_op` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `account_id` INT UNSIGNED NOT NULL,
  `char_id` INT UNSIGNED NOT NULL,
  `currency` TINYINT UNSIGNED NOT NULL,
  `kind` VARCHAR(16) NOT NULL,
  `amount` BIGINT NOT NULL,
  `state` VARCHAR(16) NOT NULL,
  `created_at` DATETIME NOT NULL,
  `finished_at` DATETIME NULL,
  `note` VARCHAR(256) NULL,
  `unpaid_taken` BIGINT NOT NULL DEFAULT 0,
  PRIMARY KEY (`id`),
  KEY `ix_state` (`state`),
  KEY `ix_char` (`char_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS `market_listing` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `item_guid` INT UNSIGNED NOT NULL,
  `wcid` INT UNSIGNED NOT NULL,
  `stack_size` INT NOT NULL DEFAULT 1,
  `name` VARCHAR(128) NOT NULL,
  `item_type` INT NOT NULL DEFAULT 0,
  `tier` INT NULL,
  `wield_req` INT NULL,
  `set_id` INT NULL,
  `spells` VARCHAR(1024) NULL,
  `seller_account` INT UNSIGNED NOT NULL,
  `seller_char` INT UNSIGNED NOT NULL,
  `seller_name` VARCHAR(64) NOT NULL,
  `currency` TINYINT UNSIGNED NOT NULL,
  `price` BIGINT NOT NULL,
  `tax` BIGINT NULL,
  `state` VARCHAR(16) NOT NULL,
  `created_at` DATETIME NOT NULL,
  `active_at` DATETIME NULL,
  `ends_at` DATETIME NOT NULL,
  `buyer_account` INT UNSIGNED NULL,
  `buyer_char` INT UNSIGNED NULL,
  `buyer_name` VARCHAR(64) NULL,
  `sold_at` DATETIME NULL,
  `closed_at` DATETIME NULL,
  `note` VARCHAR(200) NULL,
  `snapshot_json` MEDIUMTEXT NULL,
  `same_ip` TINYINT NOT NULL DEFAULT 0,
  `open_item_guid` INT UNSIGNED AS (IF(`state` IN ('pending_escrow','stashed','active','sold','claiming','expired','cancelled','returning','frozen'), `item_guid`, NULL)) STORED,
  PRIMARY KEY (`id`),
  UNIQUE KEY `ux_open_item` (`open_item_guid`),
  KEY `ix_state_ends` (`state`, `ends_at`),
  KEY `ix_seller` (`seller_account`, `state`),
  KEY `ix_buyer` (`buyer_account`, `state`),
  KEY `ix_wcid_sold` (`wcid`, `sold_at`),
  KEY `ix_type_sold` (`item_type`, `sold_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS `market_journal` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `at` DATETIME NOT NULL,
  `account_id` INT UNSIGNED NOT NULL,
  `currency` TINYINT UNSIGNED NOT NULL,
  `delta_free` BIGINT NOT NULL,
  `delta_held` BIGINT NOT NULL DEFAULT 0,
  `reason` VARCHAR(32) NOT NULL,
  `ref_id` BIGINT NULL,
  PRIMARY KEY (`id`),
  KEY `ix_account` (`account_id`, `at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS `market_flag` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `at` DATETIME NOT NULL,
  `kind` VARCHAR(24) NOT NULL,
  `listing_id` BIGINT NULL,
  `seller_account` INT UNSIGNED NOT NULL DEFAULT 0,
  `buyer_account` INT UNSIGNED NOT NULL DEFAULT 0,
  `buyer_name` VARCHAR(64) NULL,
  `price` BIGINT NOT NULL DEFAULT 0,
  `currency` TINYINT UNSIGNED NOT NULL DEFAULT 0,
  `detail` VARCHAR(400) NULL,
  PRIMARY KEY (`id`),
  KEY `ix_at` (`at`),
  KEY `ix_kind` (`kind`, `at`),
  KEY `ix_listing` (`listing_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
CREATE TABLE IF NOT EXISTS `market_tax` (
  `currency` TINYINT UNSIGNED NOT NULL,
  `total` BIGINT NOT NULL DEFAULT 0,
  PRIMARY KEY (`currency`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;";

        // ---------------------------------------------------------------------------------------------------------
        // connections

        private static string ConnectionString()
        {
            if (!string.IsNullOrEmpty(ConnectionStringOverride))
                return ConnectionStringOverride;
            var c = Common.ConfigManager.Config.MySql.Shard;
            return BuildConnectionString(c.Host, c.Port, c.Username, c.Password, c.Database);
        }

        /// <summary>A builder quotes values, so a password with ';' or '=' stays one field.</summary>
        public static string BuildConnectionString(string host, uint port, string user, string password, string database)
        {
            var b = Factory().CreateConnectionStringBuilder();
            b["server"] = host;
            b["port"] = port;
            b["user"] = user;
            b["password"] = password;
            b["database"] = database;
            b["TreatTinyAsBoolean"] = false;
            b["SslMode"] = "Disabled";
            b["AllowPublicKeyRetrieval"] = true;
            b["ApplicationName"] = "ACEmulator-Market";
            b["MaximumPoolSize"] = 20;
            return b.ConnectionString;
        }

        private static DbConnection Open()
        {
            EnsureSchema();
            return OpenRaw();
        }

        private static DbProviderFactory factory;

        /// <summary>The MySQL provider, taken from the shard context once (ACE.Server has no direct reference to the driver).</summary>
        private static DbProviderFactory Factory()
        {
            if (factory != null) return factory;
            using var ctx = new ShardDbContext();
            factory = DbProviderFactories.GetFactory(ctx.Database.GetDbConnection());
            return factory;
        }

        private static DbConnection OpenRaw()
        {
            var con = Factory().CreateConnection();
            con.ConnectionString = ConnectionString();
            con.Open();
            return con;
        }

        /// <summary>MySQL error 1062 (duplicate key), read without a compile-time reference to the driver.</summary>
        private static bool IsDuplicateKey(Exception ex)
            => ex is DbException && ex.GetType().GetProperty("Number")?.GetValue(ex) is int n && n == 1062;

        public static void EnsureSchema()
        {
            if (schemaReady) return;
            lock (schemaLock)
            {
                if (schemaReady) return;
                using var con = OpenRaw();
                foreach (var stmt in CreateSql.Split(";", StringSplitOptions.RemoveEmptyEntries))
                {
                    if (string.IsNullOrWhiteSpace(stmt)) continue;
                    using var cmd = Cmd(con, null, stmt);
                    cmd.ExecuteNonQuery();
                }
                // added after the first test builds: older market_listing tables get the column here
                using (var chk = Cmd(con, null, "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='market_listing' AND COLUMN_NAME='same_ip'"))
                    if (Convert.ToInt64(chk.ExecuteScalar()) == 0)
                        using (var alter = Cmd(con, null, "ALTER TABLE market_listing ADD COLUMN `same_ip` TINYINT NOT NULL DEFAULT 0"))
                            alter.ExecuteNonQuery();
                // sale money not yet paid into a bank (Caleb, 2026-12-13: payouts go to the bank by themselves)
                using (var chk = Cmd(con, null, "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='market_wallet' AND COLUMN_NAME='unpaid'"))
                    if (Convert.ToInt64(chk.ExecuteScalar()) == 0)
                        using (var alter = Cmd(con, null, "ALTER TABLE market_wallet ADD COLUMN `unpaid` BIGINT NOT NULL DEFAULT 0 AFTER `held`"))
                            alter.ExecuteNonQuery();
                // how much owed sale money a withdrawal took, so a cancel owes exactly that again
                using (var chk = Cmd(con, null, "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='market_wallet_op' AND COLUMN_NAME='unpaid_taken'"))
                    if (Convert.ToInt64(chk.ExecuteScalar()) == 0)
                        using (var alter = Cmd(con, null, "ALTER TABLE market_wallet_op ADD COLUMN `unpaid_taken` BIGINT NOT NULL DEFAULT 0 AFTER `note`"))
                            alter.ExecuteNonQuery();
                // the stash state (broker redesign): the one-open-row-per-item key must cover stashed rows too
                using (var chk = Cmd(con, null, "SELECT GENERATION_EXPRESSION FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='market_listing' AND COLUMN_NAME='open_item_guid'"))
                    if (!(chk.ExecuteScalar()?.ToString() ?? "").Contains("stashed"))
                        using (var alter = Cmd(con, null, "ALTER TABLE market_listing MODIFY COLUMN `open_item_guid` INT UNSIGNED AS (IF(`state` IN " + OpenStatesSql + ", `item_guid`, NULL)) STORED"))
                            alter.ExecuteNonQuery();
                schemaReady = true;
            }
        }

        private const string OpenStatesSql = "('pending_escrow','stashed','active','sold','claiming','expired','cancelled','returning','frozen')";

        /// <summary>Tests only: runs one statement on the market connection (scratch schema), without creating tables first.</summary>
        public static int RunRawForTests(string sql)
        {
            if (string.IsNullOrEmpty(ConnectionStringOverride))
                throw new InvalidOperationException("RunRawForTests needs ConnectionStringOverride (a scratch schema).");
            using var con = OpenRaw();
            return Exec(con, null, sql);
        }

        /// <summary>Tests only: forget that the schema exists (after dropping it).</summary>
        public static void ResetSchemaFlag() => schemaReady = false;

        private static DbCommand Cmd(DbConnection con, DbTransaction tx, string sql, params (string, object)[] args)
        {
            var cmd = con.CreateCommand();
            cmd.CommandText = sql;
            cmd.Transaction = tx;
            cmd.CommandTimeout = 15;
            foreach (var (n, v) in args)
            {
                var p = cmd.CreateParameter();
                p.ParameterName = n;
                p.Value = v ?? DBNull.Value;
                cmd.Parameters.Add(p);
            }
            return cmd;
        }

        private static int Exec(DbConnection con, DbTransaction tx, string sql, params (string, object)[] args)
        {
            using var cmd = Cmd(con, tx, sql, args);
            return cmd.ExecuteNonQuery();
        }

        private static object Scalar(DbConnection con, DbTransaction tx, string sql, params (string, object)[] args)
        {
            using var cmd = Cmd(con, tx, sql, args);
            var r = cmd.ExecuteScalar();
            return r == DBNull.Value ? null : r;
        }

        /// <summary>UTC now in whole seconds: DATETIME columns round fractions, which could put a stored time in the future.</summary>
        private static DateTime Now { get { var n = DateTime.UtcNow; return n.AddTicks(-(n.Ticks % TimeSpan.TicksPerSecond)); } }

        // ---------------------------------------------------------------------------------------------------------
        // config

        public static string GetConfig(string key)
        {
            using var con = Open();
            return Scalar(con, null, "SELECT v FROM market_config WHERE k=@k", ("@k", key)) as string;
        }

        /// <summary>Sets a config value only if it is not set yet. Returns the value now stored.</summary>
        public static string SetConfigIfAbsent(string key, string value)
        {
            using var con = Open();
            Exec(con, null, "INSERT IGNORE INTO market_config (k, v) VALUES (@k, @v)", ("@k", key), ("@v", value));
            return Scalar(con, null, "SELECT v FROM market_config WHERE k=@k", ("@k", key)) as string;
        }

        public static void SetConfig(string key, string value)
        {
            using var con = Open();
            Exec(con, null, "INSERT INTO market_config (k, v) VALUES (@k, @v) ON DUPLICATE KEY UPDATE v=@v", ("@k", key), ("@v", value));
        }

        // ---------------------------------------------------------------------------------------------------------
        // wallet

        public static Dictionary<MarketCurrency, (long Free, long Held)> GetWallet(uint accountId)
        {
            var result = MarketCurrencies.All.ToDictionary(c => c, c => (0L, 0L));
            using var con = Open();
            using var cmd = Cmd(con, null, "SELECT currency, free, held FROM market_wallet WHERE account_id=@a", ("@a", accountId));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var c = (int)r.GetByte(0);
                if (MarketCurrencies.IsDefined(c))
                    result[(MarketCurrency)c] = (r.GetInt64(1), r.GetInt64(2));
            }
            return result;
        }

        private static void Journal(DbConnection con, DbTransaction tx, uint account, MarketCurrency c, long dFree, long dHeld, string reason, long? refId)
        {
            Exec(con, tx, "INSERT INTO market_journal (at, account_id, currency, delta_free, delta_held, reason, ref_id) VALUES (@at, @a, @c, @df, @dh, @r, @ref)",
                ("@at", Now), ("@a", account), ("@c", (byte)c), ("@df", dFree), ("@dh", dHeld), ("@r", reason), ("@ref", refId));
        }

        /// <summary>Adds to free. <paramref name="proceeds"/>: sale money, which is also owed to a bank (unpaid) and paid out by
        /// itself once a character of the account is online. Money deposited for website buys is never paid out by itself.
        /// <paramref name="owed"/>, when set, is the part of the amount owed again (a cancelled withdrawal's unpaid_taken).</summary>
        private static void Credit(DbConnection con, DbTransaction tx, uint account, MarketCurrency c, long amount, string reason, long? refId, bool proceeds = false, long? owed = null)
        {
            var u = owed ?? (proceeds ? amount : 0L);
            Exec(con, tx, "INSERT INTO market_wallet (account_id, currency, free, held, unpaid) VALUES (@a, @c, @n, 0, @u) ON DUPLICATE KEY UPDATE free = free + @n, unpaid = unpaid + @u",
                ("@a", account), ("@c", (byte)c), ("@n", amount), ("@u", Math.Clamp(u, 0L, amount)));
            Journal(con, tx, account, c, amount, 0, reason, refId);
        }

        /// <summary>Takes <paramref name="amount"/> from free only if that much is free. False (and nothing changed) otherwise.
        /// Unpaid never exceeds free: spending lowers it to what is left. A <paramref name="payout"/> pays it down by the amount.
        /// (unpaid is set first, so it reads free before the change.)</summary>
        private static bool Debit(DbConnection con, DbTransaction tx, uint account, MarketCurrency c, long amount, string reason, long? refId, bool payout = false)
        {
            // a payout takes only money still owed: a stale request (the sale money was spent meanwhile) is refused, so
            // deposited money is never paid out and a cancel never turns it into owed money
            var unpaid = payout ? "LEAST(unpaid, free) - @n" : "LEAST(unpaid, free - @n)";
            var owed = payout ? " AND LEAST(unpaid, free) >= @n" : "";
            var n = Exec(con, tx, $"UPDATE market_wallet SET unpaid = {unpaid}, free = free - @n WHERE account_id=@a AND currency=@c AND free >= @n{owed}",
                ("@a", account), ("@c", (byte)c), ("@n", amount));
            if (n != 1) return false;
            Journal(con, tx, account, c, -amount, 0, reason, refId);
            return true;
        }

        // ---------------------------------------------------------------------------------------------------------
        // deposit / withdraw intents

        /// <summary>Writes a pending deposit. The wallet is credited only by <see cref="FinishDeposit"/>, after the character's
        /// bank debit has been saved.</summary>
        public static long CreateDepositOp(uint accountId, uint charId, MarketCurrency c, long amount)
        {
            if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
            using var con = Open();
            Exec(con, null, "INSERT INTO market_wallet_op (account_id, char_id, currency, kind, amount, state, created_at) VALUES (@a, @ch, @c, @k, @n, @s, @at)",
                ("@a", accountId), ("@ch", charId), ("@c", (byte)c), ("@k", OpDeposit), ("@n", amount), ("@s", OpPending), ("@at", Now));
            return Convert.ToInt64(Scalar(con, null, "SELECT LAST_INSERT_ID()"));
        }

        public const string PayoutNote = "payout";

        /// <summary>Debits the wallet and writes a pending withdrawal in one transaction. Null when not enough is free.
        /// <paramref name="payout"/>: sale money paid to the bank by itself; it pays down unpaid, and a cancel owes it again.</summary>
        public static long? CreateWithdrawOp(uint accountId, uint charId, MarketCurrency c, long amount, bool payout = false)
        {
            if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
            using var con = Open();
            using var tx = con.BeginTransaction();
            Exec(con, tx, "INSERT INTO market_wallet_op (account_id, char_id, currency, kind, amount, state, created_at, note) VALUES (@a, @ch, @c, @k, @n, @s, @at, @note)",
                ("@a", accountId), ("@ch", charId), ("@c", (byte)c), ("@k", OpWithdraw), ("@n", amount), ("@s", OpPending), ("@at", Now), ("@note", payout ? PayoutNote : null));
            var id = Convert.ToInt64(Scalar(con, tx, "SELECT LAST_INSERT_ID()"));
            // owed sale money before the debit (row locked), so the op can record how much of it this withdrawal took
            var before = Convert.ToInt64(Scalar(con, tx, "SELECT COALESCE((SELECT LEAST(unpaid, free) FROM market_wallet WHERE account_id=@a AND currency=@c FOR UPDATE), 0)",
                ("@a", accountId), ("@c", (byte)c)));
            if (!Debit(con, tx, accountId, c, amount, payout ? "payout" : "withdraw", id, payout))
            {
                tx.Rollback();
                return null;
            }
            var after = Convert.ToInt64(Scalar(con, tx, "SELECT LEAST(unpaid, free) FROM market_wallet WHERE account_id=@a AND currency=@c", ("@a", accountId), ("@c", (byte)c)));
            Exec(con, tx, "UPDATE market_wallet_op SET unpaid_taken=@u WHERE id=@id", ("@u", Math.Max(0L, before - after)), ("@id", id));
            tx.Commit();
            return id;
        }

        /// <summary>Sale money owed to this account's bank, per currency: unpaid, never more than free.</summary>
        /// <summary>Every account's wallet (free + held) per currency, for the Economy supply snapshot.</summary>
        public static List<(uint Account, MarketCurrency Currency, long Amount)> WalletBalances()
        {
            var list = new List<(uint, MarketCurrency, long)>();
            using var con = Open();
            using var cmd = Cmd(con, null, "SELECT account_id, currency, free + held FROM market_wallet WHERE free + held > 0");
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add((U32(r, 0), (MarketCurrency)r.GetByte(1), r.GetInt64(2)));
            return list;
        }

        /// <summary>Where the deposits and withdrawals stand: the newest op, how many have finished or been cancelled, and the
        /// ones still pending. Two equal reads mean no op started, finished or was cancelled in between.</summary>
        public sealed class TransferState
        {
            public long MaxId;
            public long Settled;
            public List<(long Id, uint CharId, MarketCurrency Currency, bool Deposit, long Amount)> Pending = new();

            public bool SameAs(TransferState o) =>
                o != null && MaxId == o.MaxId && Settled == o.Settled && Pending.Select(x => x.Id).SequenceEqual(o.Pending.Select(x => x.Id));
        }

        public static TransferState ReadTransferState()
        {
            var s = new TransferState();
            using var con = Open();
            // the counters and the pending list read one snapshot, so an op settling between them can't show in neither
            using var tx = con.BeginTransaction(IsolationLevel.RepeatableRead);
            using (var cmd = Cmd(con, tx, $"SELECT COALESCE(MAX(id), 0), COALESCE(SUM(state<>'{OpPending}'), 0) FROM market_wallet_op"))
            using (var r = cmd.ExecuteReader())
                if (r.Read()) { s.MaxId = Convert.ToInt64(r.GetValue(0)); s.Settled = Convert.ToInt64(r.GetValue(1)); }
            using (var cmd = Cmd(con, tx, $"SELECT id, char_id, currency, kind, amount FROM market_wallet_op WHERE state='{OpPending}' ORDER BY id"))
            using (var r = cmd.ExecuteReader())
                while (r.Read()) s.Pending.Add((r.GetInt64(0), U32(r, 1), (MarketCurrency)r.GetByte(2), r.GetString(3) == OpDeposit, r.GetInt64(4)));
            tx.Commit();
            return s;
        }

        public static Dictionary<MarketCurrency, long> PayoutDue(uint accountId)
        {
            using var con = Open();
            var due = new Dictionary<MarketCurrency, long>();
            using var cmd = Cmd(con, null, "SELECT currency, LEAST(unpaid, free) FROM market_wallet WHERE account_id=@a AND unpaid > 0 AND free > 0", ("@a", accountId));
            using var r = cmd.ExecuteReader();
            while (r.Read()) due[(MarketCurrency)r.GetByte(0)] = r.GetInt64(1);
            return due;
        }

        /// <summary>Accounts with sale money owed to a bank.</summary>
        public static HashSet<uint> AccountsOwedPayout()
        {
            using var con = Open();
            var set = new HashSet<uint>();
            using var cmd = Cmd(con, null, "SELECT DISTINCT account_id FROM market_wallet WHERE unpaid > 0 AND free > 0");
            using var r = cmd.ExecuteReader();
            while (r.Read()) set.Add(U32(r, 0));
            return set;
        }

        public static MarketOp GetOp(long id)
        {
            using var con = Open();
            return ReadOps(con, "SELECT id, account_id, char_id, currency, kind, amount, state, created_at FROM market_wallet_op WHERE id=@id", ("@id", id)).FirstOrDefault();
        }

        public static List<MarketOp> PendingOps(DateTime createdBefore)
        {
            using var con = Open();
            return ReadOps(con, "SELECT id, account_id, char_id, currency, kind, amount, state, created_at FROM market_wallet_op WHERE state=@s AND created_at < @t ORDER BY id",
                ("@s", OpPending), ("@t", createdBefore));
        }

        public static bool HasPendingOp(uint charId)
        {
            using var con = Open();
            return Convert.ToInt64(Scalar(con, null, "SELECT COUNT(*) FROM market_wallet_op WHERE char_id=@ch AND state=@s", ("@ch", charId), ("@s", OpPending))) > 0;
        }

        private static List<MarketOp> ReadOps(DbConnection con, string sql, params (string, object)[] args)
        {
            var list = new List<MarketOp>();
            using var cmd = Cmd(con, null, sql, args);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new MarketOp
                {
                    Id = r.GetInt64(0), AccountId = U32(r, 1), CharId = U32(r, 2), Currency = (MarketCurrency)r.GetByte(3),
                    Kind = r.GetString(4), Amount = r.GetInt64(5), State = r.GetString(6), CreatedAt = r.GetDateTime(7),
                });
            return list;
        }

        /// <summary>The bank debit for a deposit is saved: credit the wallet. True only for the call that finished it.</summary>
        public static bool FinishDeposit(long opId)
        {
            using var con = Open();
            using var tx = con.BeginTransaction();
            var op = LockOp(con, tx, opId);
            if (op == null || op.Kind != OpDeposit || op.State != OpPending) { tx.Rollback(); return false; }
            Exec(con, tx, "UPDATE market_wallet_op SET state=@s, finished_at=@at WHERE id=@id", ("@s", OpDone), ("@at", Now), ("@id", opId));
            Credit(con, tx, op.AccountId, op.Currency, op.Amount, "deposit", opId);
            tx.Commit();
            return true;
        }

        /// <summary>The bank credit for a withdrawal is saved: close the op (the wallet was debited when it was made).</summary>
        public static bool FinishWithdraw(long opId)
        {
            using var con = Open();
            return Exec(con, null, "UPDATE market_wallet_op SET state=@s, finished_at=@at WHERE id=@id AND kind=@k AND state=@p",
                ("@s", OpDone), ("@at", Now), ("@id", opId), ("@k", OpWithdraw), ("@p", OpPending)) == 1;
        }

        /// <summary>The character's bank never saved the change: cancel. A withdrawal's money goes back into the wallet.</summary>
        public static bool CancelOp(long opId, string note)
        {
            using var con = Open();
            using var tx = con.BeginTransaction();
            var op = LockOp(con, tx, opId);
            if (op == null || op.State != OpPending) { tx.Rollback(); return false; }
            // a payout's money is owed to a bank again (read before the note is replaced with the reason)
            var wasPayout = Convert.ToString(Scalar(con, tx, "SELECT note FROM market_wallet_op WHERE id=@id", ("@id", opId))) == PayoutNote;
            var taken = Convert.ToInt64(Scalar(con, tx, "SELECT unpaid_taken FROM market_wallet_op WHERE id=@id", ("@id", opId)));
            Exec(con, tx, "UPDATE market_wallet_op SET state=@s, finished_at=@at, note=@n WHERE id=@id", ("@s", OpCancelled), ("@at", Now),
                ("@n", Trim((wasPayout ? PayoutNote + ": " : "") + note, 256)), ("@id", opId));
            if (op.Kind == OpWithdraw)
                // owe again exactly the sale money the withdrawal took (rows from before unpaid_taken existed: a payout took all of it)
                Credit(con, tx, op.AccountId, op.Currency, op.Amount, "withdraw_refund", opId, owed: taken > 0 ? taken : (wasPayout ? op.Amount : 0L));
            tx.Commit();
            return true;
        }

        private static MarketOp LockOp(DbConnection con, DbTransaction tx, long opId)
        {
            using var cmd = Cmd(con, tx, "SELECT id, account_id, char_id, currency, kind, amount, state, created_at FROM market_wallet_op WHERE id=@id FOR UPDATE", ("@id", opId));
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new MarketOp
            {
                Id = r.GetInt64(0), AccountId = U32(r, 1), CharId = U32(r, 2), Currency = (MarketCurrency)r.GetByte(3),
                Kind = r.GetString(4), Amount = r.GetInt64(5), State = r.GetString(6), CreatedAt = r.GetDateTime(7),
            };
        }

        /// <summary>The market op id saved on the character row (PropertyInt64.MarketLastOpId), straight from the database.</summary>
        public static long? ReadSavedStamp(uint charId)
        {
            using var con = Open();
            var v = Scalar(con, null, "SELECT value FROM biota_properties_int64 WHERE object_Id=@c AND type=@t", ("@c", charId), ("@t", (ushort)ACE.Entity.Enum.Properties.PropertyInt64.MarketLastOpId));
            return v == null ? null : Convert.ToInt64(v);
        }

        // ---------------------------------------------------------------------------------------------------------
        // listings

        private const string ListingCols = "id, item_guid, wcid, stack_size, name, item_type, tier, wield_req, set_id, spells, seller_account, seller_char, seller_name, currency, price, tax, state, created_at, active_at, ends_at, buyer_account, buyer_char, buyer_name, sold_at, closed_at, note, snapshot_json";

        /// <summary>Writes a listing in pending_escrow. Null when the item already has an open listing or the account is at its cap.</summary>
        public static long? InsertListing(MarketListing l, int maxOpenPerAccount)
        {
            using var con = Open();
            using var tx = con.BeginTransaction();
            // serialise per seller so two posts can't both slip under the cap: make sure a row exists (an empty
            // pyreal wallet changes no balance), then lock it; a range lock on no rows would not block a second post
            // ON DUPLICATE KEY UPDATE locks an existing row exclusively at once (INSERT IGNORE would take a shared lock first,
            // and two posts upgrading shared locks deadlock)
            Exec(con, tx, "INSERT INTO market_wallet (account_id, currency) VALUES (@a, @c) ON DUPLICATE KEY UPDATE free = free", ("@a", l.SellerAccount), ("@c", (byte)MarketCurrency.Pyreals));
            Scalar(con, tx, "SELECT free FROM market_wallet WHERE account_id=@a AND currency=@c FOR UPDATE", ("@a", l.SellerAccount), ("@c", (byte)MarketCurrency.Pyreals));
            var open = Convert.ToInt64(Scalar(con, tx, $"SELECT COUNT(*) FROM market_listing WHERE seller_account=@a AND state IN ({StateList(ListingState.SellerOwned)})", ("@a", l.SellerAccount)));
            if (maxOpenPerAccount > 0 && open >= maxOpenPerAccount) { tx.Rollback(); return null; }
            try
            {
                Exec(con, tx, @"INSERT INTO market_listing (item_guid, wcid, stack_size, name, item_type, tier, wield_req, set_id, spells, seller_account, seller_char, seller_name, currency, price, state, created_at, ends_at, note, snapshot_json)
VALUES (@g, @w, @st, @n, @it, @t, @wr, @set, @sp, @sa, @sc, @sn, @c, @p, @s, @at, @ends, @note, @snap)",
                    ("@g", l.ItemGuid), ("@w", l.Wcid), ("@st", l.StackSize), ("@n", Trim(l.Name, 128)), ("@it", l.ItemType), ("@t", l.Tier), ("@wr", l.WieldReq), ("@set", l.SetId),
                    ("@sp", Trim(l.Spells, 1024)), ("@sa", l.SellerAccount), ("@sc", l.SellerChar), ("@sn", Trim(l.SellerName, 64)), ("@c", (byte)l.Currency), ("@p", l.Price),
                    ("@s", ListingState.PendingEscrow), ("@at", Now), ("@ends", l.EndsAt), ("@note", Trim(l.Note, 200)), ("@snap", l.SnapshotJson));
            }
            catch (Exception ex) when (IsDuplicateKey(ex))
            {
                tx.Rollback();
                return null;
            }
            var id = Convert.ToInt64(Scalar(con, tx, "SELECT LAST_INSERT_ID()"));
            tx.Commit();
            return id;
        }

        private static string OpenList() => StateList(ListingState.Open);
        private static string StateList(IEnumerable<string> states) => string.Join(",", states.Select(s => $"'{s}'"));

        public enum ListResult { Ok, NotFound, NotYours, NotInStash, TooMany }

        /// <summary>
        /// Puts a stashed item up for sale: only the row changes (the item is already in escrow). The seller's wallet row is
        /// locked first so two posts can't both slip under the cap of <paramref name="maxActive"/> active listings.
        /// </summary>
        public static ListResult ListFromStash(long id, uint sellerAccount, MarketCurrency currency, long price, DateTime endsAt, string note, int maxActive)
        {
            using var con = Open();
            using var tx = con.BeginTransaction();
            // listing row first, then the seller's wallet row (which serialises the for-sale count per account): the same
            // order Buy takes them in, so a relist racing a purchase waits instead of deadlocking
            var l = ReadListings(con, tx, $"SELECT {ListingCols} FROM market_listing WHERE id=@id FOR UPDATE", ("@id", id)).FirstOrDefault();
            if (l == null) { tx.Rollback(); return ListResult.NotFound; }
            if (l.SellerAccount != sellerAccount) { tx.Rollback(); return ListResult.NotYours; }
            if (!ListingState.Listable(l.State)) { tx.Rollback(); return ListResult.NotInStash; }
            Exec(con, tx, "INSERT INTO market_wallet (account_id, currency) VALUES (@a, @c) ON DUPLICATE KEY UPDATE free = free", ("@a", sellerAccount), ("@c", (byte)MarketCurrency.Pyreals));
            var active = Convert.ToInt64(Scalar(con, tx, "SELECT COUNT(*) FROM market_listing WHERE seller_account=@a AND state=@s AND ends_at > @now", ("@a", sellerAccount), ("@s", ListingState.Active), ("@now", Now)));
            if (maxActive > 0 && active >= maxActive) { tx.Rollback(); return ListResult.TooMany; }
            var n = Exec(con, tx, "UPDATE market_listing SET state=@to, currency=@c, price=@p, active_at=@at, ends_at=@ends, note=@note WHERE id=@id AND state=@from",
                ("@to", ListingState.Active), ("@c", (byte)currency), ("@p", price), ("@at", Now), ("@ends", endsAt), ("@note", Trim(note, 200)), ("@id", id), ("@from", l.State));
            if (n != 1) { tx.Rollback(); return ListResult.NotInStash; }
            tx.Commit();
            return ListResult.Ok;
        }

        /// <summary>Moves a listing from one state to another only if it is still in <paramref name="from"/>.</summary>
        public static bool SetState(long id, string from, string to)
        {
            using var con = Open();
            var extra = to switch
            {
                ListingState.Active => ", active_at=@at",
                ListingState.Claimed or ListingState.Returned or ListingState.Failed => ", closed_at=@at",
                _ => "",
            };
            return Exec(con, null, $"UPDATE market_listing SET state=@to{extra} WHERE id=@id AND state=@from", ("@to", to), ("@at", Now), ("@id", id), ("@from", from)) == 1;
        }

        /// <summary>Seller takes an active listing down (no buyer yet).</summary>
        public static bool CancelBySeller(long id, uint sellerAccount)
        {
            using var con = Open();
            return Exec(con, null, "UPDATE market_listing SET state=@to WHERE id=@id AND seller_account=@a AND state=@from",
                ("@to", ListingState.Stashed), ("@id", id), ("@a", sellerAccount), ("@from", ListingState.Active)) == 1;
        }

        /// <summary>Active listings past their end time become expired (item waits for the seller). Returns how many.</summary>
        public static int ExpireDue()
        {
            using var con = Open();
            return Exec(con, null, "UPDATE market_listing SET state=@to WHERE state=@from AND ends_at <= @now",
                ("@to", ListingState.Stashed), ("@from", ListingState.Active), ("@now", Now));
        }

        public static MarketListing GetListing(long id)
        {
            using var con = Open();
            return ReadListings(con, null, $"SELECT {ListingCols} FROM market_listing WHERE id=@id", ("@id", id)).FirstOrDefault();
        }

        public static List<MarketListing> ListingsInState(string state, int pageSize = 1000)
        {
            // every row, a page at a time past the last id seen: a sweep that skips rows (a claim still live) must still
            // reach the rows after them, however many it skips
            pageSize = Math.Max(1, pageSize);
            var all = new List<MarketListing>();
            using var con = Open();
            long after = 0;
            while (true)
            {
                var page = ReadListings(con, null, $"SELECT {ListingCols} FROM market_listing WHERE state=@s AND id > @after ORDER BY id LIMIT {pageSize}",
                    ("@s", state), ("@after", after));
                all.AddRange(page);
                if (page.Count < pageSize) return all;
                after = page[^1].Id;
            }
        }

        /// <summary>
        /// Failed listings whose item row is in escrow anyway (an escrow save that committed after the sweep gave up, with a
        /// restart before its callback ran), and only when no later listing names the same item.
        /// </summary>
        public static List<MarketListing> FailedButInEscrow(uint escrowGuid)
        {
            using var con = Open();
            return ReadListings(con, null, $@"SELECT {ListingCols} FROM market_listing l WHERE l.state=@s
                AND EXISTS (SELECT 1 FROM biota_properties_i_i_d b WHERE b.object_Id=l.item_guid AND b.type=@t AND b.value=@esc)
                AND NOT EXISTS (SELECT 1 FROM market_listing n WHERE n.item_guid=l.item_guid AND n.id>l.id)
                ORDER BY l.id",
                ("@s", ListingState.Failed), ("@t", (ushort)ACE.Entity.Enum.Properties.PropertyInstanceId.Container), ("@esc", escrowGuid));
        }

        // ---------------------------------------------------------------------------------------------------------
        // review log (market_flag): blocked same-IP buys, suspicious prices, repeat trades between two accounts

        public static void AddFlag(string kind, MarketListing l, uint buyerAccount, string buyerName, string detail)
        {
            using var con = Open();
            Exec(con, null, "INSERT INTO market_flag (at, kind, listing_id, seller_account, buyer_account, buyer_name, price, currency, detail) VALUES (@at, @k, @l, @s, @b, @bn, @p, @c, @d)",
                ("@at", Now), ("@k", Trim(kind, 24)), ("@l", l?.Id), ("@s", l?.SellerAccount ?? 0u), ("@b", buyerAccount), ("@bn", Trim(buyerName, 64)),
                ("@p", l?.Price ?? 0), ("@c", (byte)(l?.Currency ?? MarketCurrency.Pyreals)), ("@d", Trim(detail, 400)));
        }

        /// <summary>Newest first; <paramref name="kind"/> null for every kind.</summary>
        public static List<MarketFlag> RecentFlags(int limit, string kind = null)
        {
            using var con = Open();
            using var cmd = Cmd(con, null, "SELECT id, at, kind, listing_id, seller_account, buyer_account, buyer_name, price, currency, detail FROM market_flag" +
                (kind == null ? "" : " WHERE kind=@k") + $" ORDER BY id DESC LIMIT {Math.Clamp(limit, 1, 500)}", ("@k", kind));
            using var r = cmd.ExecuteReader();
            var list = new List<MarketFlag>();
            while (r.Read())
                list.Add(new MarketFlag
                {
                    Id = r.GetInt64(0), At = r.GetDateTime(1), Kind = r.GetString(2), ListingId = r.IsDBNull(3) ? null : r.GetInt64(3),
                    SellerAccount = Convert.ToUInt32(r.GetValue(4)), BuyerAccount = Convert.ToUInt32(r.GetValue(5)), BuyerName = r.IsDBNull(6) ? null : r.GetString(6),
                    Price = r.GetInt64(7), Currency = (MarketCurrency)Convert.ToByte(r.GetValue(8)), Detail = r.IsDBNull(9) ? null : r.GetString(9),
                });
            return list;
        }

        /// <summary>Sales from one account to another in the last <paramref name="days"/> days (either direction).</summary>
        public static int SalesBetween(uint a, uint b, int days)
        {
            using var con = Open();
            using var cmd = Cmd(con, null, "SELECT COUNT(*) FROM market_listing WHERE sold_at > @since AND ((seller_account=@a AND buyer_account=@b) OR (seller_account=@b AND buyer_account=@a))",
                ("@since", DateTime.UtcNow.AddDays(-days)), ("@a", a), ("@b", b));
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        /// <summary>The newest sales of this account's items (any state after the sale), for /market wallet.</summary>
        public static List<MarketListing> RecentSales(uint sellerAccount, int days, int limit)
        {
            using var con = Open();
            return ReadListings(con, null,
                $"SELECT {ListingCols} FROM market_listing WHERE seller_account=@a AND sold_at IS NOT NULL AND sold_at > @since ORDER BY sold_at DESC, id DESC LIMIT {Math.Max(1, limit)}",
                ("@a", sellerAccount), ("@since", DateTime.UtcNow.AddDays(-days)));
        }

        /// <summary>Everything the account sells or bought that is not finished, newest first. Rows the seller still owns,
        /// the seller's sold rows and bought rows are read separately, so neither unclaimed sales nor unclaimed purchases push
        /// stashed items out (the Sell picker reads this); rows the seller owns are already bounded by the stash cap.</summary>
        public static List<MarketListing> ListingsForAccount(uint accountId, int limit = 200)
        {
            using var con = Open();
            var sold = new[] { ListingState.Sold, ListingState.Claiming };
            var owned = ReadListings(con, null,
                $"SELECT {ListingCols} FROM market_listing WHERE seller_account=@a AND state IN ({StateList(ListingState.SellerOwned)}) ORDER BY id DESC",
                ("@a", accountId));
            var ownSold = ReadListings(con, null,
                $"SELECT {ListingCols} FROM market_listing WHERE seller_account=@a AND state IN ({StateList(sold)}) ORDER BY id DESC LIMIT {Math.Max(1, limit)}",
                ("@a", accountId));
            var own = owned.Concat(ownSold);
            var bought = ReadListings(con, null,
                $"SELECT {ListingCols} FROM market_listing WHERE buyer_account=@a AND state IN ('sold','claiming') ORDER BY id DESC LIMIT {Math.Max(1, limit)}",
                ("@a", accountId));
            return own.Concat(bought).GroupBy(l => l.Id).Select(g => g.First()).OrderByDescending(l => l.Id).ToList();
        }

        /// <summary>For the login line: the account's items sold since <paramref name="since"/>, and bought items not yet
        /// collected.</summary>
        public static (int Sold, int Waiting) LoginCounts(uint accountId, DateTime since)
        {
            using var con = Open();
            var sold = Convert.ToInt32(Scalar(con, null, "SELECT COUNT(*) FROM market_listing WHERE seller_account=@a AND sold_at >= @since", ("@a", accountId), ("@since", since)));
            var waiting = Convert.ToInt32(Scalar(con, null, "SELECT COUNT(*) FROM market_listing WHERE buyer_account=@a AND state=@s", ("@a", accountId), ("@s", ListingState.Sold)));
            return (sold, waiting);
        }

        /// <summary>Items waiting for this account: bought (sold), or its own stash items (stashed, expired, cancelled).</summary>
        public static List<MarketListing> Claimable(uint accountId)
        {
            using var con = Open();
            return ReadListings(con, null,
                $"SELECT {ListingCols} FROM market_listing WHERE (buyer_account=@a AND state=@sold) OR (seller_account=@a AND state IN (@st, @exp, @can)) ORDER BY id",
                ("@a", accountId), ("@sold", ListingState.Sold), ("@st", ListingState.Stashed), ("@exp", ListingState.Expired), ("@can", ListingState.Cancelled));
        }

        public sealed class SearchFilter
        {
            public string Text;
            public int? ItemType;
            public int? Tier;
            public MarketCurrency? Currency;
            public long? MaxPrice;
            public int? MaxWieldReq;
            // item filters, read from the listing's snapshot (Caleb, 2026-12-22: "add in filters so players can search easier")
            public int? Slayer;       // CreatureType
            public uint? Imbue;       // ImbuedEffectType bits: any of them
            public uint? DamageType;  // DamageType bits: any of them
            public int? WeaponSkill;  // Skill
            public int? SetId;        // EquipmentSet
            public int? MinWorkmanship;
            public string Spell;      // part of a spell name
            public string Sort; // "new", "price", "price_desc", "ending"
            public int Offset;
            public int Limit = 50;
        }

        public static List<MarketListing> SearchActive(SearchFilter f, out int total)
        {
            // one cutoff for the count and the page: a listing past its end that the sweep hasn't expired yet is not for sale
            var where = new List<string> { "state='active'", "ends_at > @now" };
            var args = new List<(string, object)> { ("@now", Now) };
            if (!string.IsNullOrWhiteSpace(f.Text))
            {
                where.Add("(name LIKE @q OR seller_name LIKE @q)");
                args.Add(("@q", "%" + f.Text.Trim().Replace("%", "").Replace("_", "") + "%"));
            }
            if (f.ItemType.HasValue) { where.Add("(item_type & @it) <> 0"); args.Add(("@it", f.ItemType.Value)); }
            if (f.Tier.HasValue) { where.Add("tier=@t"); args.Add(("@t", f.Tier.Value)); }
            if (f.Currency.HasValue) { where.Add("currency=@c"); args.Add(("@c", (byte)f.Currency.Value)); }
            // prices in different currencies can't be compared: a price ceiling needs a currency
            if (f.MaxPrice.HasValue && f.Currency.HasValue) { where.Add("price<=@mp"); args.Add(("@mp", f.MaxPrice.Value)); }
            if (f.MaxWieldReq.HasValue) { where.Add("(wield_req IS NULL OR wield_req<=@wr)"); args.Add(("@wr", f.MaxWieldReq.Value)); }
            if (f.Slayer.HasValue) { where.Add($"{SnapInt("SlayerCreatureType")}=@sl"); args.Add(("@sl", f.Slayer.Value)); }
            if (f.Imbue.HasValue) { where.Add($"({SnapInt("ImbuedEffect")} & @imb)<>0"); args.Add(("@imb", (long)f.Imbue.Value)); }
            if (f.DamageType.HasValue) { where.Add($"({SnapInt("DamageType")} & @dt)<>0"); args.Add(("@dt", (long)f.DamageType.Value)); }
            if (f.WeaponSkill.HasValue) { where.Add($"{SnapInt("WeaponSkill")}=@ws"); args.Add(("@ws", f.WeaponSkill.Value)); }
            if (f.SetId.HasValue) { where.Add("set_id=@set"); args.Add(("@set", f.SetId.Value)); }
            if (f.MinWorkmanship.HasValue) { where.Add($"{SnapInt("ItemWorkmanship")}>=@wk"); args.Add(("@wk", f.MinWorkmanship.Value)); }
            if (!string.IsNullOrWhiteSpace(f.Spell))
            {
                // JSON text compares case-sensitively, so lower both sides: "blood" finds "Blood Drinker"
                where.Add("LOWER(CAST(JSON_EXTRACT(snapshot_json, '$.Spells[*].Name') AS CHAR)) LIKE @sp");
                args.Add(("@sp", "%" + f.Spell.Trim().Replace("%", "").Replace("_", "").ToLowerInvariant() + "%"));
            }
            var order = f.Sort switch
            {
                // without a currency filter, price sorts group by currency first; id breaks ties so pages never overlap
                "price" => "currency ASC, price ASC, id ASC",
                "price_desc" => "currency ASC, price DESC, id DESC",
                "ending" => "ends_at ASC, id ASC",
                _ => "id DESC",
            };
            var w = string.Join(" AND ", where);
            using var con = Open();
            // the count and the page read one snapshot, so a sale between them can't show "1 listing" over an empty page
            using var tx = con.BeginTransaction(IsolationLevel.RepeatableRead);
            total = Convert.ToInt32(Scalar(con, tx, $"SELECT COUNT(*) FROM market_listing WHERE {w}", args.ToArray()));
            var limit = Math.Clamp(f.Limit, 1, 200);
            var offset = Math.Max(0, f.Offset);
            var page = ReadListings(con, tx, $"SELECT {ListingCols} FROM market_listing WHERE {w} ORDER BY {order} LIMIT {limit} OFFSET {offset}", args.ToArray());
            tx.Commit();
            return page;
        }

        /// <summary>A whole-number property from the listing's snapshot (0 when absent), for search filters.</summary>
        private static string SnapInt(string prop) => $"CAST(COALESCE(JSON_EXTRACT(snapshot_json, '$.Ints.{prop}'), 0) AS SIGNED)";

        /// <summary>Which slayers, weapon skills and sets the listings for sale carry, so the portal offers only filters
        /// that find something.</summary>
        public static (List<int> Slayers, List<int> Skills, List<int> Sets) FilterValues()
        {
            using var con = Open();
            List<int> Distinct(string expr)
            {
                var list = new List<int>();
                using var cmd = Cmd(con, null, $"SELECT DISTINCT {expr} FROM market_listing WHERE state='active' AND ends_at > @now", ("@now", Now));
                using var r = cmd.ExecuteReader();
                while (r.Read()) if (!r.IsDBNull(0) && Convert.ToInt32(r.GetValue(0)) is int v && v > 0) list.Add(v);
                list.Sort();
                return list;
            }
            return (Distinct(SnapInt("SlayerCreatureType")), Distinct(SnapInt("WeaponSkill")), Distinct("set_id"));
        }

        /// <summary>Recent sales for the sold-history page and price suggestions.</summary>
        public static List<MarketListing> RecentSales(DateTime since, uint? wcid = null, int? itemType = null, MarketCurrency? currency = null, int limit = 200, int? tier = null, bool forPricing = false, long? excludeId = null)
        {
            var where = new List<string> { "sold_at IS NOT NULL", "sold_at >= @since" };
            if (forPricing) where.Add("same_ip=0"); // sales between accounts on one IP don't set prices
            var args = new List<(string, object)> { ("@since", since) };
            if (wcid.HasValue) { where.Add("wcid=@w"); args.Add(("@w", wcid.Value)); }
            if (itemType.HasValue) { where.Add("item_type=@it"); args.Add(("@it", itemType.Value)); }
            if (currency.HasValue) { where.Add("currency=@c"); args.Add(("@c", (byte)currency.Value)); }
            if (tier.HasValue) { where.Add("tier=@tier"); args.Add(("@tier", tier.Value)); }
            if (excludeId.HasValue) { where.Add("id<>@ex"); args.Add(("@ex", excludeId.Value)); }
            using var con = Open();
            return ReadListings(con, null, $"SELECT {ListingCols} FROM market_listing WHERE {string.Join(" AND ", where)} ORDER BY sold_at DESC LIMIT {Math.Clamp(limit, 1, 1000)}", args.ToArray());
        }

        private static List<MarketListing> ReadListings(DbConnection con, DbTransaction tx, string sql, params (string, object)[] args)
        {
            var list = new List<MarketListing>();
            using var cmd = Cmd(con, tx, sql, args);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                int i = 0;
                var l = new MarketListing
                {
                    Id = r.GetInt64(i++),
                    ItemGuid = U32(r, i++),
                    Wcid = U32(r, i++),
                    StackSize = r.GetInt32(i++),
                    Name = r.GetString(i++),
                    ItemType = r.GetInt32(i++),
                };
                l.Tier = r.IsDBNull(i) ? null : r.GetInt32(i); i++;
                l.WieldReq = r.IsDBNull(i) ? null : r.GetInt32(i); i++;
                l.SetId = r.IsDBNull(i) ? null : r.GetInt32(i); i++;
                l.Spells = r.IsDBNull(i) ? null : r.GetString(i); i++;
                l.SellerAccount = U32(r, i++);
                l.SellerChar = U32(r, i++);
                l.SellerName = r.GetString(i++);
                l.Currency = (MarketCurrency)r.GetByte(i++);
                l.Price = r.GetInt64(i++);
                l.Tax = r.IsDBNull(i) ? null : r.GetInt64(i); i++;
                l.State = r.GetString(i++);
                l.CreatedAt = r.GetDateTime(i++);
                l.ActiveAt = r.IsDBNull(i) ? null : r.GetDateTime(i); i++;
                l.EndsAt = r.GetDateTime(i++);
                l.BuyerAccount = r.IsDBNull(i) ? null : U32(r, i); i++;
                l.BuyerChar = r.IsDBNull(i) ? null : U32(r, i); i++;
                l.BuyerName = r.IsDBNull(i) ? null : r.GetString(i); i++;
                l.SoldAt = r.IsDBNull(i) ? null : r.GetDateTime(i); i++;
                l.ClosedAt = r.IsDBNull(i) ? null : r.GetDateTime(i); i++;
                l.Note = r.IsDBNull(i) ? null : r.GetString(i); i++;
                l.SnapshotJson = r.IsDBNull(i) ? null : r.GetString(i); i++;
                list.Add(l);
            }
            return list;
        }

        // ---------------------------------------------------------------------------------------------------------
        // buying

        /// <summary>
        /// The whole purchase in one transaction: the listing (locked), the buyer's wallet, the seller's wallet, the tax pool
        /// and the journal. No character or item row is touched; the item stays in escrow until the buyer claims it.
        /// </summary>
        public static BuyResult Buy(long listingId, uint buyerAccount, uint buyerChar, string buyerName, double taxRate, TimeSpan newListingDelay, long? expectedPrice, out MarketListing listing, bool sameIp = false, MarketCurrency? expectedCurrency = null)
        {
            listing = null;
            using var con = Open();
            using var tx = con.BeginTransaction();
            listing = ReadListings(con, tx, $"SELECT {ListingCols} FROM market_listing WHERE id=@id FOR UPDATE", ("@id", listingId)).FirstOrDefault();
            if (listing == null) { tx.Rollback(); return BuyResult.NotFound; }
            if (listing.State != ListingState.Active) { tx.Rollback(); return BuyResult.NotActive; }
            if (listing.EndsAt <= Now) { tx.Rollback(); return BuyResult.Ended; }
            if (listing.SellerAccount == buyerAccount) { tx.Rollback(); return BuyResult.OwnListing; }
            if (listing.ActiveAt.HasValue)
            {
                // the wait never takes more than half a listing's run, so a long delay (or one raised later) can't make it unbuyable
                var half = TimeSpan.FromTicks(Math.Max(0, (listing.EndsAt - listing.ActiveAt.Value).Ticks / 2));
                if (Now - listing.ActiveAt.Value < (newListingDelay < half ? newListingDelay : half)) { tx.Rollback(); return BuyResult.TooSoon; }
            }
            if (expectedPrice.HasValue && expectedPrice.Value != listing.Price) { tx.Rollback(); return BuyResult.PriceChanged; }
            if (expectedCurrency.HasValue && expectedCurrency.Value != listing.Currency) { tx.Rollback(); return BuyResult.PriceChanged; }

            // Lock both wallet rows in account order first, so two crossing purchases (A buys from B while B buys from A)
            // queue on the same row instead of deadlocking.
            foreach (var acct in new[] { buyerAccount, listing.SellerAccount }.OrderBy(a => a))
            {
                // ON DUPLICATE KEY UPDATE takes the exclusive lock straight away (INSERT IGNORE would take a shared one first)
                Exec(con, tx, "INSERT INTO market_wallet (account_id, currency) VALUES (@a, @c) ON DUPLICATE KEY UPDATE free = free", ("@a", acct), ("@c", (byte)listing.Currency));
            }
            if (listing.EndsAt <= Now) { tx.Rollback(); return BuyResult.Ended; }

            var tax = MarketRules.Tax(listing.Price, taxRate);
            if (!Debit(con, tx, buyerAccount, listing.Currency, listing.Price, "buy", listingId)) { tx.Rollback(); return BuyResult.NotEnoughMoney; }
            Credit(con, tx, listing.SellerAccount, listing.Currency, listing.Price - tax, "sale", listingId, proceeds: true);
            if (tax > 0)
                Exec(con, tx, "INSERT INTO market_tax (currency, total) VALUES (@c, @t) ON DUPLICATE KEY UPDATE total = total + @t", ("@c", (byte)listing.Currency), ("@t", tax));
            var soldAt = Now;
            var n = Exec(con, tx, "UPDATE market_listing SET state=@s, buyer_account=@ba, buyer_char=@bc, buyer_name=@bn, sold_at=@at, tax=@tax, same_ip=@sip WHERE id=@id AND state=@active",
                ("@s", ListingState.Sold), ("@ba", buyerAccount), ("@bc", buyerChar), ("@bn", Trim(buyerName, 64)), ("@at", soldAt), ("@tax", tax), ("@sip", sameIp ? 1 : 0), ("@id", listingId), ("@active", ListingState.Active));
            if (n != 1) { tx.Rollback(); return BuyResult.Failed; }
            tx.Commit();
            listing.State = ListingState.Sold;
            listing.SoldAt = soldAt;
            listing.Tax = tax;
            listing.BuyerAccount = buyerAccount;
            listing.BuyerChar = buyerChar;
            listing.BuyerName = buyerName;
            return BuyResult.Ok;
        }

        // ---------------------------------------------------------------------------------------------------------
        // item rows (read only)

        /// <summary>The item's Container straight from the database (null when the row or property is missing).</summary>
        public static uint? ReadItemContainer(uint itemGuid)
        {
            using var con = Open();
            var v = Scalar(con, null, "SELECT value FROM biota_properties_i_i_d WHERE object_Id=@g AND type=@t",
                ("@g", itemGuid), ("@t", (ushort)ACE.Entity.Enum.Properties.PropertyInstanceId.Container));
            return v == null ? null : Convert.ToUInt32(v);
        }

        /// <summary>True when the item still has a biota row.</summary>
        public static bool ItemRowExists(uint itemGuid)
        {
            using var con = Open();
            return Scalar(con, null, "SELECT 1 FROM biota WHERE id=@g", ("@g", itemGuid)) != null;
        }

        // ---------------------------------------------------------------------------------------------------------
        // books

        public sealed class BookLine
        {
            public MarketCurrency Currency;
            public long Wallets;
            public long Journal;
            public long Tax;
            public long DepositsDone;
            public long WithdrawsNotCancelled;
            /// <summary>Money that came in minus money that left, minus what wallets and the tax pool hold. Must be 0.</summary>
            public long Gap => DepositsDone - WithdrawsNotCancelled - Wallets - Tax;
            /// <summary>Wallet total minus the journal's running total. Must be 0.</summary>
            public long JournalGap => Wallets - Journal;
            /// <summary>Wallet rows whose free or held amount differs from that account's own journal. Must be 0.</summary>
            public long AccountsOff;
            public bool Balanced => Gap == 0 && JournalGap == 0 && AccountsOff == 0;
        }

        /// <summary>
        /// The invariant: per currency, deposits in minus withdrawals out equals what wallets and the tax pool hold, and every
        /// wallet change has a journal row. Run under one consistent read.
        /// </summary>
        public static List<BookLine> CheckBooks()
        {
            var lines = MarketCurrencies.All.ToDictionary(c => c, c => new BookLine { Currency = c });
            using var con = Open();
            using var tx = con.BeginTransaction(IsolationLevel.RepeatableRead);
            void Sum(string sql, Action<BookLine, long> set)
            {
                using var cmd = Cmd(con, tx, sql);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var c = (int)r.GetByte(0);
                    if (MarketCurrencies.IsDefined(c))
                        set(lines[(MarketCurrency)c], r.IsDBNull(1) ? 0 : Convert.ToInt64(r.GetValue(1)));
                }
            }
            Sum("SELECT currency, SUM(free + held) FROM market_wallet GROUP BY currency", (l, v) => l.Wallets = v);
            Sum("SELECT currency, SUM(delta_free + delta_held) FROM market_journal GROUP BY currency", (l, v) => l.Journal = v);
            Sum("SELECT currency, SUM(total) FROM market_tax GROUP BY currency", (l, v) => l.Tax = v);
            // per account too: money moved from one account's wallet to another's without journal rows nets out above
            Sum(@"SELECT k.currency, COUNT(*) FROM (
                    SELECT account_id, currency FROM market_wallet UNION SELECT account_id, currency FROM market_journal) k
                  LEFT JOIN market_wallet w ON w.account_id = k.account_id AND w.currency = k.currency
                  LEFT JOIN (SELECT account_id, currency, SUM(delta_free) f, SUM(delta_held) h FROM market_journal GROUP BY account_id, currency) j
                    ON j.account_id = k.account_id AND j.currency = k.currency
                  WHERE COALESCE(w.free, 0) <> COALESCE(j.f, 0) OR COALESCE(w.held, 0) <> COALESCE(j.h, 0)
                  GROUP BY k.currency", (l, v) => l.AccountsOff = v);
            Sum($"SELECT currency, SUM(amount) FROM market_wallet_op WHERE kind='{OpDeposit}' AND state='{OpDone}' GROUP BY currency", (l, v) => l.DepositsDone = v);
            Sum($"SELECT currency, SUM(amount) FROM market_wallet_op WHERE kind='{OpWithdraw}' AND state<>'{OpCancelled}' GROUP BY currency", (l, v) => l.WithdrawsNotCancelled = v);
            tx.Commit();
            return lines.Values.ToList();
        }

        private static uint U32(DbDataReader r, int i) => Convert.ToUInt32(r.GetValue(i));

        private static string Trim(string s, int max) => s == null ? null : (s.Length > max ? s.Substring(0, max) : s);
    }
}
