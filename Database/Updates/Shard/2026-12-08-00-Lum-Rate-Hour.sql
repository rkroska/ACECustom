-- Luminance each character banked from kills and fellowship shares per UTC hour, for the portal dashboard.
-- The server also creates this table the first time it needs it, so running this file is optional.

USE `ace_shard`;

CREATE TABLE IF NOT EXISTS `lum_rate_hour` (
  `character_id` INT UNSIGNED NOT NULL,
  `hour_utc` DATETIME NOT NULL,
  `luminance` BIGINT NOT NULL DEFAULT 0,
  PRIMARY KEY (`character_id`, `hour_utc`),
  KEY `ix_lum_rate_hour_hour` (`hour_utc`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='Luminance banked from kills per character per UTC hour (LumRateTracker); character_id 0 marks a recorded hour';
