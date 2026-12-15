/* Gem of Summon Augmentation (2026-12-14): Summon joins the attack schools in the hunting drops at T11+ (AugPool, AugRoll,
   SchoolGems, AugGems), so with '/zonecontrol triune gemloot on' a Summon gain drops as an earned gem in the top damager's
   corpse, like every other hunting aug. This is that gem, 98760553, new.

   The code stamps each gem with its earner and tier, keeps one stamp per stack and uses it through Gem.ActOnUse
   (AugGems.TryUse: a Yes / No first, then +1 to the earner's Summon augmentations); this weenie needs no emotes. Until this
   file is imported, a Summon gem that cannot be made is held for its earner and given at a later login.

   The same weenie as Gem of Creature / Item / Life Augmentation (2026-12-04-01-Augmentation-Gems.sql): stacks to 1,000,
   Bonded (never dropped on death) and Attuned (no trading or giving), Value 0, Burden 1, UiEffects Lightning. Look: model,
   icon and the other data ids, the palette, shade and translucency are copied at import time from the luminance NPC's 1x
   Summon gem (2003001).

   Convention: narrow DELETE (class_Id AND class_Name), child rows go with the weenie (ON DELETE CASCADE), all text is 7-bit
   ASCII. Run against ace_world. Safe to re-run. WCID 98760553 is not used anywhere in the repository; check live first
   (98760550 was taken by an NPC once):
   SELECT class_Id, class_Name FROM weenie WHERE class_Id = 98760553;
   SELECT class_Id, class_Name FROM weenie WHERE class_Id = 2003001;
   Restart the server (or @clearcache) after importing. */

START TRANSACTION;

/* Gem of Summon Augmentation */
DELETE FROM weenie WHERE class_Id = 98760553 AND class_Name = 'ace98760553-gemofsummonaugmentation';
INSERT INTO weenie (class_Id, class_Name, type, last_Modified)
VALUES (98760553, 'ace98760553-gemofsummonaugmentation', 38 /* Gem */, '2026-12-14 00:00:00');

INSERT INTO weenie_properties_int (object_Id, type, value)
VALUES (98760553,   1, 2048) /* ItemType - Gem */
     , (98760553,   5,    1) /* EncumbranceVal */
     , (98760553,  11, 1000) /* MaxStackSize */
     , (98760553,  12,    1) /* StackSize */
     , (98760553,  13,    1) /* StackUnitEncumbrance */
     , (98760553,  15,    0) /* StackUnitValue */
     , (98760553,  16,    8) /* ItemUseable - Contained */
     , (98760553,  18,   64) /* UiEffects - Lightning */
     , (98760553,  19,    0) /* Value */
     , (98760553,  33,    1) /* Bonded - never dropped on death */
     , (98760553,  93, 1044) /* PhysicsState - Ethereal, IgnoreCollisions, Gravity */
     , (98760553, 114,    1); /* Attuned - no trading or giving */

INSERT INTO weenie_properties_d_i_d (object_Id, type, value)
SELECT 98760553, type, value FROM weenie_properties_d_i_d WHERE object_Id = 2003001;

INSERT INTO weenie_properties_int (object_Id, type, value)
SELECT 98760553, type, value FROM weenie_properties_int WHERE object_Id = 2003001 AND type = 3 /* PaletteTemplate */;

INSERT INTO weenie_properties_float (object_Id, type, value)
SELECT 98760553, type, value FROM weenie_properties_float WHERE object_Id = 2003001 AND type IN (12 /* Shade */, 76 /* Translucency */);

INSERT INTO weenie_properties_string (object_Id, type, value)
VALUES (98760553,  1, 'Gem of Summon Augmentation')
     , (98760553, 14, 'Double Click to add 1 to your Summon augmentations (Yes / No first). /usegems uses all of your gems at once.')
     , (98760553, 15, 'A gem earned in the hunt. Only the one who earned it can use it.')
     , (98760553, 20, 'Gems of Summon Augmentation');

COMMIT;
