-- Bonus engine (weekly bonus rotation, timed events, community goal bonuses).
-- The server also creates these tables at startup if they are missing (BonusDb.CreateSql); this file is for ops.
-- bonus_change_log: every staff change (portal or @bonusadmin) and automatic start/end. bonus_paid: extra paid by bonuses
-- per event, reward and account, used for the per-account cap and the portal totals.
-- Settings live in the existing config_properties_string row 'bonus_engine' (JSON); no row = defaults: engine on, rotation off, so nothing starts until staff start it.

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
  `event_key` VARCHAR(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,   -- exact match: 'Alpha' and 'alpha' are two keys
  `account_id` INT UNSIGNED NOT NULL,
  `reward` VARCHAR(32) NOT NULL,
  `extra` BIGINT NOT NULL,
  `updated_at` DATETIME NOT NULL,
  PRIMARY KEY (`event_key`, `account_id`, `reward`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
