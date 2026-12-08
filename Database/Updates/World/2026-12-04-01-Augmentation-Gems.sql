/* Earned augmentation gems (2026-12-04): with '/zonecontrol triune gemloot on' every hunting aug gain drops as a gem in the
   top damager's corpse instead of adding +1 straight onto the aug (AugGems.cs). Two parts:

   1. Gem of Creature / Item / Life Augmentation (98760550-98760552), new. The attack schools keep their gems: Gem of War /
      Void / Melee / Missile Augmentation (777700052, 777700057, 777700062, 777700067).
   2. Every one of the seven stacks to 1,000 (MaxStackSize, PropertyInt 11).

   The code stamps each gem with its earner and tier and keeps one stamp per stack (AugGems.StacksMatch / CopyStamp); it also
   raises MaxStackSize on every gem it makes or meets, so gems stack the same before this is imported. A gem is used through
   Gem.ActOnUse (AugGems.TryUse: a Yes / No first, then +1 to the earner's aug); these weenies need no emotes.

   Look: model, icon and the other data ids, the palette, shade and translucency are copied at import time from the luminance
   NPC's 1x gem of the same aug (300005 Creature, 300006 Item, 300007 Life); UiEffects Lightning gives them a border of their
   own. Bonded (never dropped on
   death) and Attuned (no trading or giving), as the attack-school gems. Value 0: nothing to sell. Burden 1 each.

   Convention: narrow DELETE (class_Id AND class_Name), child rows go with the weenie (ON DELETE CASCADE), all text is 7-bit
   ASCII. Run against ace_world. Safe to re-run. WCIDs 98760550-98760552 are not used anywhere in the repository; check live
   first:
   SELECT class_Id, class_Name FROM weenie WHERE class_Id BETWEEN 98760550 AND 98760552;
   Restart the server (or @clearcache) after importing. */

START TRANSACTION;

/* Gem of Creature Augmentation */
DELETE FROM weenie WHERE class_Id = 98760550 AND class_Name = 'ace98760550-gemofcreatureaugmentation';
INSERT INTO weenie (class_Id, class_Name, type, last_Modified)
VALUES (98760550, 'ace98760550-gemofcreatureaugmentation', 38 /* Gem */, '2026-12-04 00:00:00');

INSERT INTO weenie_properties_int (object_Id, type, value)
VALUES (98760550,   1, 2048) /* ItemType - Gem */
     , (98760550,   5,    1) /* EncumbranceVal */
     , (98760550,  11, 1000) /* MaxStackSize */
     , (98760550,  12,    1) /* StackSize */
     , (98760550,  13,    1) /* StackUnitEncumbrance */
     , (98760550,  15,    0) /* StackUnitValue */
     , (98760550,  16,    8) /* ItemUseable - Contained */
     , (98760550,  18,   64) /* UiEffects - Lightning */
     , (98760550,  19,    0) /* Value */
     , (98760550,  33,    1) /* Bonded - never dropped on death */
     , (98760550,  93, 1044) /* PhysicsState - Ethereal, IgnoreCollisions, Gravity */
     , (98760550, 114,    1); /* Attuned - no trading or giving */

INSERT INTO weenie_properties_d_i_d (object_Id, type, value)
SELECT 98760550, type, value FROM weenie_properties_d_i_d WHERE object_Id = 300005;

INSERT INTO weenie_properties_int (object_Id, type, value)
SELECT 98760550, type, value FROM weenie_properties_int WHERE object_Id = 300005 AND type = 3 /* PaletteTemplate */;

INSERT INTO weenie_properties_float (object_Id, type, value)
SELECT 98760550, type, value FROM weenie_properties_float WHERE object_Id = 300005 AND type IN (12 /* Shade */, 76 /* Translucency */);

INSERT INTO weenie_properties_string (object_Id, type, value)
VALUES (98760550,  1, 'Gem of Creature Augmentation')
     , (98760550, 14, 'Double Click to add 1 to your Creature augmentations (Yes / No first). /usegems uses all of your gems at once.')
     , (98760550, 15, 'A gem earned in the hunt. Only the one who earned it can use it.')
     , (98760550, 20, 'Gems of Creature Augmentation');

/* Gem of Item Augmentation */
DELETE FROM weenie WHERE class_Id = 98760551 AND class_Name = 'ace98760551-gemofitemaugmentation';
INSERT INTO weenie (class_Id, class_Name, type, last_Modified)
VALUES (98760551, 'ace98760551-gemofitemaugmentation', 38 /* Gem */, '2026-12-04 00:00:00');

INSERT INTO weenie_properties_int (object_Id, type, value)
VALUES (98760551,   1, 2048) /* ItemType - Gem */
     , (98760551,   5,    1) /* EncumbranceVal */
     , (98760551,  11, 1000) /* MaxStackSize */
     , (98760551,  12,    1) /* StackSize */
     , (98760551,  13,    1) /* StackUnitEncumbrance */
     , (98760551,  15,    0) /* StackUnitValue */
     , (98760551,  16,    8) /* ItemUseable - Contained */
     , (98760551,  18,   64) /* UiEffects - Lightning */
     , (98760551,  19,    0) /* Value */
     , (98760551,  33,    1) /* Bonded - never dropped on death */
     , (98760551,  93, 1044) /* PhysicsState - Ethereal, IgnoreCollisions, Gravity */
     , (98760551, 114,    1); /* Attuned - no trading or giving */

INSERT INTO weenie_properties_d_i_d (object_Id, type, value)
SELECT 98760551, type, value FROM weenie_properties_d_i_d WHERE object_Id = 300006;

INSERT INTO weenie_properties_int (object_Id, type, value)
SELECT 98760551, type, value FROM weenie_properties_int WHERE object_Id = 300006 AND type = 3 /* PaletteTemplate */;

INSERT INTO weenie_properties_float (object_Id, type, value)
SELECT 98760551, type, value FROM weenie_properties_float WHERE object_Id = 300006 AND type IN (12 /* Shade */, 76 /* Translucency */);

INSERT INTO weenie_properties_string (object_Id, type, value)
VALUES (98760551,  1, 'Gem of Item Augmentation')
     , (98760551, 14, 'Double Click to add 1 to your Item augmentations (Yes / No first). /usegems uses all of your gems at once.')
     , (98760551, 15, 'A gem earned in the hunt. Only the one who earned it can use it.')
     , (98760551, 20, 'Gems of Item Augmentation');

/* Gem of Life Augmentation */
DELETE FROM weenie WHERE class_Id = 98760552 AND class_Name = 'ace98760552-gemoflifeaugmentation';
INSERT INTO weenie (class_Id, class_Name, type, last_Modified)
VALUES (98760552, 'ace98760552-gemoflifeaugmentation', 38 /* Gem */, '2026-12-04 00:00:00');

INSERT INTO weenie_properties_int (object_Id, type, value)
VALUES (98760552,   1, 2048) /* ItemType - Gem */
     , (98760552,   5,    1) /* EncumbranceVal */
     , (98760552,  11, 1000) /* MaxStackSize */
     , (98760552,  12,    1) /* StackSize */
     , (98760552,  13,    1) /* StackUnitEncumbrance */
     , (98760552,  15,    0) /* StackUnitValue */
     , (98760552,  16,    8) /* ItemUseable - Contained */
     , (98760552,  18,   64) /* UiEffects - Lightning */
     , (98760552,  19,    0) /* Value */
     , (98760552,  33,    1) /* Bonded - never dropped on death */
     , (98760552,  93, 1044) /* PhysicsState - Ethereal, IgnoreCollisions, Gravity */
     , (98760552, 114,    1); /* Attuned - no trading or giving */

INSERT INTO weenie_properties_d_i_d (object_Id, type, value)
SELECT 98760552, type, value FROM weenie_properties_d_i_d WHERE object_Id = 300007;

INSERT INTO weenie_properties_int (object_Id, type, value)
SELECT 98760552, type, value FROM weenie_properties_int WHERE object_Id = 300007 AND type = 3 /* PaletteTemplate */;

INSERT INTO weenie_properties_float (object_Id, type, value)
SELECT 98760552, type, value FROM weenie_properties_float WHERE object_Id = 300007 AND type IN (12 /* Shade */, 76 /* Translucency */);

INSERT INTO weenie_properties_string (object_Id, type, value)
VALUES (98760552,  1, 'Gem of Life Augmentation')
     , (98760552, 14, 'Double Click to add 1 to your Life augmentations (Yes / No first). /usegems uses all of your gems at once.')
     , (98760552, 15, 'A gem earned in the hunt. Only the one who earned it can use it.')
     , (98760552, 20, 'Gems of Life Augmentation');

/* The attack-school gems stack to 1,000 too. Only Gem weenies (type 38) can stack, so the SELECT skips any of the four that
   is not one. Check first:
   SELECT class_Id, class_Name, type FROM weenie WHERE class_Id IN (777700052, 777700057, 777700062, 777700067); */
INSERT INTO weenie_properties_int (object_Id, type, value)
SELECT class_Id, 11 /* MaxStackSize */, 1000
FROM weenie
WHERE class_Id IN (777700052, 777700057, 777700062, 777700067)
  AND type = 38 /* Gem */
ON DUPLICATE KEY UPDATE value = VALUES(value);

COMMIT;
