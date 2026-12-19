-- 2026-12-18: the academy Mule Boost Crystal (wcid 98762000) and one at each of the four Training Academies.
-- A look-alike of the Marketplace crystal (260005) with no emotes: the server does all of it (MuleAcademyCrystal.cs).
-- Placed in the arrival room of each academy. Safe to run again (deletes first).

DELETE FROM `landblock_instance` WHERE `guid` IN (0x77202F10, 0x77F03F10, 0x78602F10, 0x78C04F10);
DELETE FROM `weenie` WHERE `class_Id` = 98762000;

INSERT INTO `weenie` (`class_Id`, `class_Name`, `type`, `last_Modified`)
VALUES (98762000, 'ace98762000-academymulecrystal', 10, '2026-12-18 00:00:00');

INSERT INTO `weenie_properties_int` (`object_Id`, `type`, `value`)
VALUES (98762000,   1,         16) /* ItemType - Creature */
     , (98762000,   2,         47) /* CreatureType */
     , (98762000,   3,          8) /* PaletteTemplate */
     , (98762000,   6,        255) /* ItemsCapacity */
     , (98762000,   7,        255) /* ContainersCapacity */
     , (98762000,  16,         32) /* ItemUseable - Remote */
     , (98762000,  25,        200) /* Level */
     , (98762000,  93,    6292504) /* PhysicsState */
     , (98762000,  95,          8) /* RadarBlipColor */
     , (98762000, 113,          2) /* Gender */
     , (98762000, 133,          4) /* ShowableOnRadar */
     , (98762000, 134,         16) /* PlayerKillerStatus - RubberGlue */
     , (98762000, 188,          1) /* HeritageGroup */;

INSERT INTO `weenie_properties_bool` (`object_Id`, `type`, `value`)
VALUES (98762000,   1, True ) /* Stuck */
     , (98762000,  19, False) /* Attackable */;

INSERT INTO `weenie_properties_float` (`object_Id`, `type`, `value`)
VALUES (98762000,  39,     0.4) /* DefaultScale */
     , (98762000,  54,       3) /* UseRadius */;

INSERT INTO `weenie_properties_string` (`object_Id`, `type`, `value`)
VALUES (98762000,   1, 'Mule Boost Crystal') /* Name */;

INSERT INTO `weenie_properties_d_i_d` (`object_Id`, `type`, `value`)
VALUES (98762000,   1,   33558690) /* Setup */
     , (98762000,   2,  150995290) /* MotionTable */
     , (98762000,   6,   67113876) /* PaletteBase */
     , (98762000,   7,  268436443) /* ClothingBase */
     , (98762000,   8,  100676420) /* Icon */
     , (98762000,  22,  872415389) /* PhysicsEffectTable */;

INSERT INTO `weenie_properties_attribute` (`object_Id`, `type`, `init_Level`, `level_From_C_P`, `c_P_Spent`)
VALUES (98762000,   1, 110, 0, 0) /* Strength */
     , (98762000,   2, 120, 0, 0) /* Endurance */
     , (98762000,   3, 120, 0, 0) /* Quickness */
     , (98762000,   4, 120, 0, 0) /* Coordination */
     , (98762000,   5, 100, 0, 0) /* Focus */
     , (98762000,   6, 100, 0, 0) /* Self */;

INSERT INTO `weenie_properties_attribute_2nd` (`object_Id`, `type`, `init_Level`, `level_From_C_P`, `c_P_Spent`, `current_Level`)
VALUES (98762000,   1,  65, 0, 0, 0) /* MaxHealth */
     , (98762000,   3, 110, 0, 0, 0) /* MaxStamina */
     , (98762000,   5,   5, 0, 0, 0) /* MaxMana */;

INSERT INTO `weenie_properties_create_list` (`object_Id`, `destination_Type`, `weenie_Class_Id`, `stack_Size`, `palette`, `shade`, `try_To_Bond`)
VALUES (98762000, 2, 6061, 0, 6, 0.5882, False) /* Wield */;

-- one crystal per Training Academy, in the room new characters arrive in (cell 01AD, arrival point [12.3 -28.5]),
-- beside the Academy Greeter, off the walking path, turned to face the arrival point
INSERT INTO `landblock_instance` (`guid`, `weenie_Class_Id`, `obj_Cell_Id`, `origin_X`, `origin_Y`, `origin_Z`, `angles_W`, `angles_X`, `angles_Y`, `angles_Z`, `is_Link_Child`, `last_Modified`, `variation_Id`)
VALUES (0x77202F10, 98762000, 0x720201AD, 13.8, -31.2, 0.005, 0.968, 0, 0, 0.25, False, '2026-12-18 00:00:00', NULL)
     , (0x77F03F10, 98762000, 0x7F0301AD, 13.8, -31.2, 0.005, 0.968, 0, 0, 0.25, False, '2026-12-18 00:00:00', NULL)
     , (0x78602F10, 98762000, 0x860201AD, 13.8, -31.2, 0.005, 0.968, 0, 0, 0.25, False, '2026-12-18 00:00:00', NULL)
     , (0x78C04F10, 98762000, 0x8C0401AD, 13.8, -31.2, 0.005, 0.968, 0, 0, 0.25, False, '2026-12-18 00:00:00', NULL);
