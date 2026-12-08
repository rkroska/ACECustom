-- Tiered Colosseum reward charges: one row per account with the time its charges are full again (TieredDungeonCharges).
-- The server also creates this table the first time it needs it.

CREATE TABLE IF NOT EXISTS `tiered_colosseum_charges` (
  `account_id` INT UNSIGNED NOT NULL,
  `full_at_utc` DATETIME(6) NOT NULL,
  PRIMARY KEY (`account_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='Tiered Colosseum reward charges per account (TieredDungeonCharges)';
