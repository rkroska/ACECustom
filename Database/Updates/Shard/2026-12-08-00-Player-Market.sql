-- Player market tables (feature/player-market). The server also creates these on start-up (MarketDb.EnsureSchema),
-- so running this by hand is optional. Safe to re-run: every statement is CREATE TABLE IF NOT EXISTS.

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
-- review log: blocked same-IP buys, suspicious prices, repeat trades (@marketadmin flags)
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
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
