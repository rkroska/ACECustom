-- The web portal's Player Tools page: tools an admin added (with their HTML page, if any) and an admin's changes to the
-- built-in and mod tools, one row per tool.
-- The server also creates this table the first time it needs it, so running this file is optional.

USE `ace_auth`;

CREATE TABLE IF NOT EXISTS `portal_player_tool` (
  `tool_id` VARCHAR(100) NOT NULL,
  `revision` INT NOT NULL,
  `settings_json` TEXT NOT NULL,
  `file_name` VARCHAR(255) NULL,
  `html` MEDIUMTEXT NULL,
  `html_size` INT NOT NULL DEFAULT 0,
  `updated_by` VARCHAR(64) NULL,
  `updated_at` DATETIME NOT NULL,
  PRIMARY KEY (`tool_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
