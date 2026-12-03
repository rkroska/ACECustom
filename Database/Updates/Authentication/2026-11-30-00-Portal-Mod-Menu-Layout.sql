-- The web portal's Menu Layout page: where an admin placed the menu entries that server mods add (one row of JSON).
-- The server also creates this table the first time it needs it, so running this file is optional.

USE `ace_auth`;

CREATE TABLE IF NOT EXISTS `portal_mod_menu_layout` (
  `id` TINYINT UNSIGNED NOT NULL,
  `revision` INT NOT NULL,
  `layout_json` MEDIUMTEXT NOT NULL,
  `updated_by` VARCHAR(64) NULL,
  `updated_at` DATETIME NOT NULL,
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
