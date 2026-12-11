-- Player Reports: the daily action items Claude ranks from what players wrote on Discord, for the portal's Player Reports page.
-- player_report: one row per report; report_json holds the whole report, including quotes of the Discord messages it is based
-- on. daily_day is the UTC day a daily report is for (unique: one daily report per day).
-- player_report_daily: the tries at each day's daily report, so a restart never retries a day that used up its tries.
-- The server also creates these tables the first time it needs them, so running this file is optional.

USE `ace_shard`;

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
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='Player Reports: action items from Discord ranked by Claude (PlayerReportManager)';

CREATE TABLE IF NOT EXISTS `player_report_daily` (
  `daily_day` DATE NOT NULL,
  `attempts` INT NOT NULL DEFAULT 0,
  `retry_after` DATETIME NULL,
  `last_error` VARCHAR(1000) NULL,
  `updated_at` DATETIME NOT NULL,
  PRIMARY KEY (`daily_day`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='Player Reports: tries at each day''s daily report (PlayerReportManager)';
