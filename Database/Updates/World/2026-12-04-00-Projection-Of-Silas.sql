/* Projection of Silas - wcid 98760485 (ServerConfig item_bounty_silas_wcid), a Creature.
 *
 * Silas brings each Bounty Ledger growth step as a quest (ItemBounties.Silas.cs, SilasProjection.cs): at the next
 * bounty a character completes he appears beside them with the quest for their next slot, follows them until they double-click
 * him, then leaves; when the quest is done he comes back with the slot. Only that one player can see him or use him.
 *
 * Never placed by hand and never saved: the server brings him to the player and takes him away. To look at him, use
 * /bounty silas set 1 as a Developer (he comes to you with the first quest), or @create 98760485 for a plain copy that
 * anyone can see (no quest, no follow; @delete it after).
 *
 * The look (owner 2026-12-04): Aluvian, all in black with a bandit bandana, a dark and stealthy bounty hunter, at least
 * half transparent. Translucency 0.6 below, and the code never lets it drop under 0.5. Face from the retail Aluvian
 * Assassin (11498); the outfit is retail clothing in the black dyes retail NPCs wore it in, so every piece is known to
 * draw: Bandana 28612 DyeSpringBlack (as the Underminer 32512), Shirt 130 Black (as retail NPCs), Leather Jerkin 25639,
 * Long Leather Gauntlets 25646, Leather Leggings 25645 and Leather Boots 25661, all DyeSpringBlack.
 *
 * WCID: in the owner range 98760423 and up, next to the Bounty Ledger (98760483); 98760485 is free in the repo and the
 * project docs. Check the live database before importing:
 *   SELECT class_Id, class_Name FROM weenie WHERE class_Id = 98760485;    -- no row, or this one
 *   SELECT class_Id FROM weenie WHERE class_Id IN (28612, 130, 25639, 25646, 25645, 25661);    -- all six
 * If the id must move, change item_bounty_silas_wcid to match. With item_bounty_silas_wcid 0 (or this weenie missing),
 * the quests still run, told by chat.
 *
 * Every string is plain ASCII: the client draws nothing else.
 */
START TRANSACTION;

-- Narrow on purpose: removes only this weenie (id AND class_Name). If the id has been taken by something else, that
-- weenie is left alone and the INSERT below fails on the primary key instead of silently replacing it. Child rows follow
-- the parent (ON DELETE CASCADE).
DELETE FROM `weenie` WHERE `class_Id` = 98760485 AND `class_Name` = 'ace98760485-projectionofsilas';

INSERT INTO `weenie` (`class_Id`, `class_Name`, `type`, `last_Modified`)
VALUES (98760485, 'ace98760485-projectionofsilas', 10, '2026-12-04 12:00:00') /* Creature */;

INSERT INTO `weenie_properties_int` (`object_Id`, `type`, `value`)
VALUES (98760485,   1,      16) /* ItemType - Creature */
     , (98760485,   2,      31) /* CreatureType - Human */
     , (98760485,   6,      -1) /* ItemsCapacity */
     , (98760485,   7,      -1) /* ContainersCapacity */
     , (98760485,   8,     120) /* Mass */
     , (98760485,  16,      32) /* ItemUseable - Remote */
     , (98760485,  27,       0) /* ArmorType - None */
     , (98760485,  93, 2098188) /* PhysicsState - Ethereal, ReportCollisions, Gravity, ReportCollisionsAsEnvironment */
     , (98760485,  95,       8) /* RadarBlipColor - Yellow */
     , (98760485, 113,       1) /* Gender - Male */
     , (98760485, 133,       4) /* ShowableOnRadar - ShowAlways */
     , (98760485, 134,      16) /* PlayerKillerStatus - RubberGlue */
     , (98760485, 188,       1) /* HeritageGroup - Aluvian */;

INSERT INTO `weenie_properties_bool` (`object_Id`, `type`, `value`)
VALUES (98760485,  1, True ) /* Stuck */
     , (98760485, 11, False) /* IgnoreCollisions */
     , (98760485, 12, True ) /* ReportCollisions */
     , (98760485, 13, True ) /* Ethereal */
     , (98760485, 14, True ) /* GravityStatus */
     , (98760485, 19, False) /* Attackable */
     , (98760485, 41, True ) /* ReportCollisionsAsEnvironment */
     , (98760485, 98, True ) /* Invincible */;

INSERT INTO `weenie_properties_float` (`object_Id`, `type`, `value`)
VALUES (98760485,  1,   5) /* HeartbeatInterval */
     , (98760485,  2,   0) /* HeartbeatTimestamp */
     , (98760485, 54,   5) /* UseRadius */
     , (98760485, 76, 0.6) /* Translucency - 60 percent see-through */;

INSERT INTO `weenie_properties_string` (`object_Id`, `type`, `value`)
VALUES (98760485,  1, 'Projection of Silas') /* Name */
     , (98760485,  3, 'Male') /* Sex */
     , (98760485,  4, 'Aluvian') /* HeritageGroup */
     , (98760485,  5, 'Bounty Hunter') /* Template */
     , (98760485, 16, 'A shadowy projection of Silas, the bounty hunter. He comes only to the one he has business with, and no one else can see him.') /* LongDesc */;

INSERT INTO `weenie_properties_d_i_d` (`object_Id`, `type`, `value`)
VALUES (98760485,  1, 0x02000001) /* Setup */
     , (98760485,  2, 0x09000001) /* MotionTable */
     , (98760485,  3, 0x20000001) /* SoundTable */
     , (98760485,  4, 0x30000000) /* CombatTable */
     , (98760485,  8, 0x06001036) /* Icon */
     , (98760485,  9, 0x05001153) /* EyesTexture - as the Assassin 11498 */
     , (98760485, 10, 0x0500117E) /* NoseTexture */
     , (98760485, 11, 0x0500118A) /* MouthTexture */
     , (98760485, 15, 0x04001FB5) /* HairPalette */
     , (98760485, 16, 0x040002BC) /* EyesPalette */
     , (98760485, 17, 0x040002B8) /* SkinPalette */
     , (98760485, 22, 0x34000004) /* PhysicsEffectTable */;

INSERT INTO `weenie_properties_attribute` (`object_Id`, `type`, `init_Level`, `level_From_C_P`, `c_P_Spent`)
VALUES (98760485, 1, 80, 0, 0) /* Strength */
     , (98760485, 2, 70, 0, 0) /* Endurance */
     , (98760485, 3, 50, 0, 0) /* Quickness */
     , (98760485, 4, 70, 0, 0) /* Coordination */
     , (98760485, 5, 30, 0, 0) /* Focus */
     , (98760485, 6, 30, 0, 0) /* Self */;

INSERT INTO `weenie_properties_attribute_2nd` (`object_Id`, `type`, `init_Level`, `level_From_C_P`, `c_P_Spent`, `current_Level`)
VALUES (98760485, 1, 60, 0, 0,  95) /* MaxHealth */
     , (98760485, 3, 75, 0, 0, 145) /* MaxStamina */
     , (98760485, 5, 40, 0, 0,  70) /* MaxMana */;

/* Run at the cap, so he keeps up with a player on the move (a pet catches up the same way) */
INSERT INTO `weenie_properties_skill` (`object_Id`, `type`, `level_From_P_P`, `s_a_c`, `p_p`, `init_Level`, `resistance_At_Last_Check`, `last_Used_Time`)
VALUES (98760485, 24, 0, 3, 0, 800, 0, 0) /* Run - Specialized */;

INSERT INTO `weenie_properties_body_part` (`object_Id`, `key`, `d_Type`, `d_Val`, `d_Var`, `base_Armor`, `armor_Vs_Slash`, `armor_Vs_Pierce`, `armor_Vs_Bludgeon`, `armor_Vs_Cold`, `armor_Vs_Fire`, `armor_Vs_Acid`, `armor_Vs_Electric`, `armor_Vs_Nether`, `b_h`, `h_l_f`, `m_l_f`, `l_l_f`, `h_r_f`, `m_r_f`, `l_r_f`, `h_l_b`, `m_l_b`, `l_l_b`, `h_r_b`, `m_r_b`, `l_r_b`)
VALUES (98760485, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0.33, 0, 0, 0.33, 0, 0, 0.33, 0, 0, 0.33, 0, 0) /* Head */
     , (98760485, 1, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0.44, 0.17, 0, 0.44, 0.17, 0, 0.44, 0.17, 0, 0.44, 0.17, 0) /* Chest */
     , (98760485, 2, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0.17, 0, 0, 0.17, 0, 0, 0.17, 0, 0, 0.17, 0) /* Abdomen */
     , (98760485, 3, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0.23, 0.03, 0, 0.23, 0.03, 0, 0.23, 0.03, 0, 0.23, 0.03, 0) /* UpperArm */
     , (98760485, 4, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0.3, 0, 0, 0.3, 0, 0, 0.3, 0, 0, 0.3, 0) /* LowerArm */
     , (98760485, 5, 4, 2, 0.75, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0.2, 0, 0, 0.2, 0, 0, 0.2, 0, 0, 0.2, 0) /* Hand */
     , (98760485, 6, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0.13, 0.18, 0, 0.13, 0.18, 0, 0.13, 0.18, 0, 0.13, 0.18) /* UpperLeg */
     , (98760485, 7, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0.6, 0, 0, 0.6, 0, 0, 0.6, 0, 0, 0.6) /* LowerLeg */
     , (98760485, 8, 4, 2, 0.75, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0.22, 0, 0, 0.22, 0, 0, 0.22, 0, 0, 0.22) /* Foot */;

/* the outfit, worn (destination 2 = Wield): palette 93 = DyeSpringBlack, 39 = Black, shade 0 = the darkest */
INSERT INTO `weenie_properties_create_list` (`object_Id`, `destination_Type`, `weenie_Class_Id`, `stack_Size`, `palette`, `shade`, `try_To_Bond`)
VALUES (98760485, 2, 28612, 0, 93, 0, False) /* Bandana */
     , (98760485, 2,   130, 0, 39, 0, False) /* Shirt */
     , (98760485, 2, 25639, 0, 93, 0, False) /* Leather Jerkin */
     , (98760485, 2, 25646, 0, 93, 0, False) /* Long Leather Gauntlets */
     , (98760485, 2, 25645, 0, 93, 0, False) /* Leather Leggings */
     , (98760485, 2, 25661, 0, 93, 0, False) /* Leather Boots */;

COMMIT;
