-- One row per luminance save written by LumRateTracker, so a save whose commit reply was lost can be sent again
-- without counting its amounts twice. Rows are pruned with lum_rate_hour.
-- The server also creates this table the first time it needs it, so running this file is optional.

USE `ace_shard`;

CREATE TABLE IF NOT EXISTS `lum_rate_batch` (
  `batch_id` CHAR(36) NOT NULL,
  `saved_at` DATETIME NOT NULL,
  PRIMARY KEY (`batch_id`),
  KEY `ix_lum_rate_batch_saved` (`saved_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='Luminance saves already written (LumRateTracker), so a retried save is applied once';
