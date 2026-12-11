-- Player Reports: the daily action items Claude ranks from what players wrote on Discord, for the portal's Player Reports page.
-- One row per report; report_json holds the whole report, including quotes of the Discord messages it is based on.
-- The server also creates this table the first time it needs it, so running this file is optional.

USE `ace_shard`;

CREATE TABLE IF NOT EXISTS `player_report` (
  `id` BIGINT NOT NULL AUTO_INCREMENT,
  `created_at` DATETIME NOT NULL,
  `window_start` DATETIME NOT NULL,
  `window_end` DATETIME NOT NULL,
  `trigger_kind` VARCHAR(16) NOT NULL,
  `requested_by` VARCHAR(64) NULL,
  `item_count` INT NOT NULL DEFAULT 0,
  `critical_count` INT NOT NULL DEFAULT 0,
  `high_count` INT NOT NULL DEFAULT 0,
  `report_json` MEDIUMTEXT NOT NULL,
  PRIMARY KEY (`id`),
  KEY `ix_player_report_created` (`created_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='Player Reports: action items from Discord ranked by Claude (PlayerReportManager)';
