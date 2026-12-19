-- 2026-12-18: the academy Mule Boost Crystal (wcid 777711000), for the four Training Academies, and the Linvak Extas Recall
-- Gem (wcid 777711001) it gives every new mule (near its drop spot is a mule place: Player.MuleCampDrop).
-- A look-alike of the Marketplace crystal (260005) with no emotes: the server does all of it (MuleAcademyCrystal.cs).
-- One crystal in each academy's arrival room (spots placed in game on TEST). Safe to run again (deletes first). Each crystal
-- takes the lowest free instance id inside its own landblock's range (0x7LLLL000-0x7LLLLFFF), so it never collides with what
-- that database holds. One transaction: if a landblock had no free id, its insert fails on a duplicate key, the script stops
-- before the COMMIT and nothing is changed (the old crystals stay) - run it so that it stops at the first error (the mysql
-- client does; never --force, never "continue" in a GUI client). Hex values used as numbers carry "+ 0" (a bare 0x.. in a
-- derived table or COALESCE is read as a string).

START TRANSACTION;

DELETE FROM `landblock_instance` WHERE `weenie_Class_Id` = 777711000;
DELETE FROM `weenie` WHERE `class_Id` IN (777711000, 777711001);

INSERT INTO `weenie` (`class_Id`, `class_Name`, `type`, `last_Modified`)
VALUES (777711000, 'ace777711000-academymulecrystal', 10, '2026-12-18 00:00:00');

INSERT INTO `weenie_properties_int` (`object_Id`, `type`, `value`)
VALUES (777711000,   1,         16) /* ItemType - Creature */
     , (777711000,   2,         47) /* CreatureType */
     , (777711000,   3,          8) /* PaletteTemplate */
     , (777711000,   6,        255) /* ItemsCapacity */
     , (777711000,   7,        255) /* ContainersCapacity */
     , (777711000,  16,         32) /* ItemUseable - Remote */
     , (777711000,  25,        200) /* Level */
     , (777711000,  93,    6292504) /* PhysicsState */
     , (777711000,  95,          8) /* RadarBlipColor */
     , (777711000, 113,          2) /* Gender */
     , (777711000, 133,          4) /* ShowableOnRadar */
     , (777711000, 134,         16) /* PlayerKillerStatus - RubberGlue */
     , (777711000, 188,          1) /* HeritageGroup */;

INSERT INTO `weenie_properties_bool` (`object_Id`, `type`, `value`)
VALUES (777711000,   1, True ) /* Stuck */
     , (777711000,  19, False) /* Attackable */;

INSERT INTO `weenie_properties_float` (`object_Id`, `type`, `value`)
VALUES (777711000,  39,     0.4) /* DefaultScale */
     , (777711000,  54,       3) /* UseRadius */;

INSERT INTO `weenie_properties_string` (`object_Id`, `type`, `value`)
VALUES (777711000,   1, 'Mule Boost Crystal') /* Name */;

INSERT INTO `weenie_properties_d_i_d` (`object_Id`, `type`, `value`)
VALUES (777711000,   1,   33558690) /* Setup */
     , (777711000,   2,  150995290) /* MotionTable */
     , (777711000,   6,   67113876) /* PaletteBase */
     , (777711000,   7,  268436443) /* ClothingBase */
     , (777711000,   8,  100676420) /* Icon */
     , (777711000,  22,  872415389) /* PhysicsEffectTable */;

INSERT INTO `weenie_properties_attribute` (`object_Id`, `type`, `init_Level`, `level_From_C_P`, `c_P_Spent`)
VALUES (777711000,   1, 110, 0, 0) /* Strength */
     , (777711000,   2, 120, 0, 0) /* Endurance */
     , (777711000,   3, 120, 0, 0) /* Quickness */
     , (777711000,   4, 120, 0, 0) /* Coordination */
     , (777711000,   5, 100, 0, 0) /* Focus */
     , (777711000,   6, 100, 0, 0) /* Self */;

INSERT INTO `weenie_properties_attribute_2nd` (`object_Id`, `type`, `init_Level`, `level_From_C_P`, `c_P_Spent`, `current_Level`)
VALUES (777711000,   1,  65, 0, 0, 0) /* MaxHealth */
     , (777711000,   3, 110, 0, 0, 0) /* MaxStamina */
     , (777711000,   5,   5, 0, 0, 0) /* MaxMana */;

INSERT INTO `weenie_properties_create_list` (`object_Id`, `destination_Type`, `weenie_Class_Id`, `stack_Size`, `palette`, `shade`, `try_To_Bond`)
VALUES (777711000, 2, 6061, 0, 6, 0.5882, False) /* Wield */;

-- the Linvak Extas Recall Gem: built like the Vaulted Dungeons Recall Gem (777704032) - use it to go there, never used up,
-- not sellable, can be traded
INSERT INTO `weenie` (`class_Id`, `class_Name`, `type`, `last_Modified`)
VALUES (777711001, 'ace777711001-linvakextasrecallgem', 38, '2026-12-18 00:00:00');

INSERT INTO `weenie_properties_int` (`object_Id`, `type`, `value`)
VALUES (777711001,   1,       2048) /* ItemType - Gem */
     , (777711001,   5,          5) /* EncumbranceVal */
     , (777711001,  11,          1) /* MaxStackSize */
     , (777711001,  12,          1) /* StackSize */
     , (777711001,  13,          5) /* StackUnitEncumbrance */
     , (777711001,  15,        100) /* StackUnitValue */
     , (777711001,  16,          8) /* ItemUseable - Contained */
     , (777711001,  18,          1) /* UiEffects - Magical */
     , (777711001,  19,        100) /* Value */
     , (777711001,  33,          0) /* Bonded - Normal */
     , (777711001,  93,       3092) /* PhysicsState */
     , (777711001,  94,         16) /* TargetType - Creature */
     , (777711001, 114,          0) /* Attuned - Normal */
     , (777711001, 151,          2) /* HookType - Wall */;

INSERT INTO `weenie_properties_bool` (`object_Id`, `type`, `value`)
VALUES (777711001,  63, True ) /* UnlimitedUse */
     , (777711001,  69, False) /* IsSellable */;

INSERT INTO `weenie_properties_float` (`object_Id`, `type`, `value`)
VALUES (777711001,  76,     0.5) /* Translucency */;

INSERT INTO `weenie_properties_string` (`object_Id`, `type`, `value`)
VALUES (777711001,   1, 'Linvak Extas Recall Gem') /* Name */
     , (777711001,  14, 'Double Click on this recall gem to transport yourself to Linvak Extas.') /* Use */
     , (777711001,  15, 'A glowing green gem.') /* ShortDesc */;

INSERT INTO `weenie_properties_d_i_d` (`object_Id`, `type`, `value`)
VALUES (777711001,   1,   33556769) /* Setup */
     , (777711001,   3,  536870932) /* SoundTable */
     , (777711001,   6,   67111919) /* PaletteBase */
     , (777711001,   8,  100693361) /* Icon */
     , (777711001,  22,  872415275) /* PhysicsEffectTable */;

INSERT INTO `weenie_properties_emote` (`object_Id`, `category`, `probability`, `weenie_Class_Id`, `style`, `substyle`, `quest`, `vendor_Type`, `min_Health`, `max_Health`)
VALUES (777711001, 7 /* Use */, 1, NULL, NULL, NULL, NULL, NULL, NULL, NULL);

INSERT INTO `weenie_properties_emote_action` (`emote_Id`, `order`, `type`, `delay`, `extent`, `obj_Cell_Id`, `origin_X`, `origin_Y`, `origin_Z`, `angles_W`, `angles_X`, `angles_Y`, `angles_Z`)
VALUES (LAST_INSERT_ID(), 0, 99 /* TeleportTarget */, 0, 1, 0x2399000B, 35.130829, 61.864521, 130.561005, 0.887860, 0, 0, 0.460113);

INSERT INTO `landblock_instance` (`guid`, `weenie_Class_Id`, `obj_Cell_Id`, `origin_X`, `origin_Y`, `origin_Z`, `angles_W`, `angles_X`, `angles_Y`, `angles_Z`, `is_Link_Child`, `last_Modified`, `variation_Id`)
SELECT COALESCE(MIN(c.g), 0x77202000 + 0), 777711000, 0x720201AD, 12.6704, -33.803, -0.00133717, 0.666893, 0, 0, -0.745154, False, '2026-12-18 00:00:00', NULL
FROM (SELECT 0x77202000 + 0 AS g UNION ALL SELECT `guid` + 1 FROM `landblock_instance` WHERE `guid` BETWEEN 0x77202000 AND 0x77202FFE) c
WHERE NOT EXISTS (SELECT 1 FROM `landblock_instance` x WHERE x.`guid` = c.g);

INSERT INTO `landblock_instance` (`guid`, `weenie_Class_Id`, `obj_Cell_Id`, `origin_X`, `origin_Y`, `origin_Z`, `angles_W`, `angles_X`, `angles_Y`, `angles_Z`, `is_Link_Child`, `last_Modified`, `variation_Id`)
SELECT COALESCE(MIN(c.g), 0x77F03000 + 0), 777711000, 0x7F0301AD, 12.59, -33.5392, -0.00133717, 0.702741, 0, 0, -0.711446, False, '2026-12-18 00:00:00', NULL
FROM (SELECT 0x77F03000 + 0 AS g UNION ALL SELECT `guid` + 1 FROM `landblock_instance` WHERE `guid` BETWEEN 0x77F03000 AND 0x77F03FFE) c
WHERE NOT EXISTS (SELECT 1 FROM `landblock_instance` x WHERE x.`guid` = c.g);

INSERT INTO `landblock_instance` (`guid`, `weenie_Class_Id`, `obj_Cell_Id`, `origin_X`, `origin_Y`, `origin_Z`, `angles_W`, `angles_X`, `angles_Y`, `angles_Z`, `is_Link_Child`, `last_Modified`, `variation_Id`)
SELECT COALESCE(MIN(c.g), 0x78602000 + 0), 777711000, 0x860201AD, 12.5015, -33.8091, -0.0013372, 0.702725, 0, 0, -0.711461, False, '2026-12-18 00:00:00', NULL
FROM (SELECT 0x78602000 + 0 AS g UNION ALL SELECT `guid` + 1 FROM `landblock_instance` WHERE `guid` BETWEEN 0x78602000 AND 0x78602FFE) c
WHERE NOT EXISTS (SELECT 1 FROM `landblock_instance` x WHERE x.`guid` = c.g);

INSERT INTO `landblock_instance` (`guid`, `weenie_Class_Id`, `obj_Cell_Id`, `origin_X`, `origin_Y`, `origin_Z`, `angles_W`, `angles_X`, `angles_Y`, `angles_Z`, `is_Link_Child`, `last_Modified`, `variation_Id`)
SELECT COALESCE(MIN(c.g), 0x78C04000 + 0), 777711000, 0x8C0401AD, 12.6028, -33.7987, -0.0013372, 0.703037, 0, 0, -0.711153, False, '2026-12-18 00:00:00', NULL
FROM (SELECT 0x78C04000 + 0 AS g UNION ALL SELECT `guid` + 1 FROM `landblock_instance` WHERE `guid` BETWEEN 0x78C04000 AND 0x78C04FFE) c
WHERE NOT EXISTS (SELECT 1 FROM `landblock_instance` x WHERE x.`guid` = c.g);

COMMIT;
