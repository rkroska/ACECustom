-- Bug reports and ideas players send through the web portal, with the staff status and reply.
-- The server also creates this table the first time it needs it, so running this file is optional.

USE `ace_auth`;

CREATE TABLE IF NOT EXISTS `portal_feedback_report` (
  `id` INT NOT NULL AUTO_INCREMENT,
  `account_id` INT UNSIGNED NOT NULL,
  `account_name` VARCHAR(64) NULL,
  `type` VARCHAR(8) NOT NULL,
  `title` VARCHAR(120) NOT NULL,
  `description` TEXT NOT NULL,
  `character_name` VARCHAR(64) NULL,
  `page` VARCHAR(200) NULL,
  `status` VARCHAR(8) NOT NULL,
  `reply` TEXT NULL,
  `updated_by` VARCHAR(64) NULL,
  `created_at` DATETIME NOT NULL,
  `updated_at` DATETIME NOT NULL,
  `reply_unread` TINYINT(1) NOT NULL DEFAULT 0,
  PRIMARY KEY (`id`),
  KEY `ix_portal_feedback_account` (`account_id`, `created_at`),
  KEY `ix_portal_feedback_status` (`status`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
