-- ------------------------------------------------------------------------------------
-- Tamsin (Market Stash) (NPC) - wcid 78781900, the player market's item desk
-- Body, clothes and stats copied from the Paragon Collector 98760421 (itself from the forge smith 78780400); only the
-- name, title, emotes and the broker flag differ.
--
-- PropertyBool 56400 MarketBroker makes her a broker (Player_Inventory GiveObjectToNPC -> MarketService.Stash). A whole
-- item or whole stack handed to her goes into the giver's ACCOUNT market stash (market_listing state 'stashed'); packs
-- and part stacks are refused with a reason. Listing, re-pricing and unlisting then happen with /market or on the
-- website and never move the item again; /market claim <#> takes a stash item back.
--
-- Placed by the landblock_instance at the end (Marketplace). Every string here is plain ASCII: the client cannot draw
-- anything else.
-- ------------------------------------------------------------------------------------
-- Narrow on purpose: removes only this weenie (id AND class_Name). If the id has been taken by
-- something else, that weenie is left alone and the INSERT below fails on the primary key instead
-- of silently replacing it. Child rows follow the parent (ON DELETE CASCADE).
DELETE FROM `weenie` WHERE `class_Id` = 78781900 AND `class_Name` = 'npc-market-broker';

INSERT INTO `weenie` (`class_Id`, `class_Name`, `type`, `last_Modified`)
VALUES (78781900, 'npc-market-broker', 12, '2026-12-10 12:00:00') /* Vendor: her window shows each player's own items */;

INSERT INTO `weenie_properties_int` (`object_Id`, `type`, `value`)
VALUES (78781900, 1, 16)
     , (78781900, 2, 31)
     , (78781900, 6, -1)
     , (78781900, 7, -1)
     , (78781900, 8, 120)
     , (78781900, 16, 32)
     , (78781900, 25, 7)
     , (78781900, 27, 0)
     , (78781900, 93, 2098200)
     , (78781900, 133, 4)
     , (78781900, 134, 16)
     , (78781900, 146, 133)
     , (78781900, 74, 2130706431) /* MerchandiseItemTypes: every type but gameboards, so the client lets anything onto her sell tab; the server decides (BrokerTakeRefusal) */
     , (78781900, 75, 0) /* MerchandiseMinValue */
     , (78781900, 76, 2147483647) /* MerchandiseMaxValue: no ceiling */;

INSERT INTO `weenie_properties_bool` (`object_Id`, `type`, `value`)
VALUES (78781900, 1, True)
     , (78781900, 12, True)
     , (78781900, 13, False)
     , (78781900, 19, False)
     , (78781900, 41, True)
     , (78781900, 56400, True) /* MarketBroker */
     , (78781900, 39, False) /* DealMagicalItems */;

INSERT INTO `weenie_properties_float` (`object_Id`, `type`, `value`)
VALUES (78781900, 1, 5)
     , (78781900, 2, 0)
     , (78781900, 3, 0.16)
     , (78781900, 4, 5)
     , (78781900, 5, 1)
     , (78781900, 11, 300)
     , (78781900, 13, 0.9)
     , (78781900, 14, 1)
     , (78781900, 15, 1.1)
     , (78781900, 16, 0.4)
     , (78781900, 17, 0.4)
     , (78781900, 18, 1)
     , (78781900, 19, 0.6)
     , (78781900, 54, 6)
     , (78781900, 64, 1)
     , (78781900, 65, 1)
     , (78781900, 66, 1)
     , (78781900, 67, 1)
     , (78781900, 68, 1)
     , (78781900, 69, 1)
     , (78781900, 70, 1)
     , (78781900, 71, 1)
     , (78781900, 72, 1)
     , (78781900, 73, 1)
     , (78781900, 74, 1)
     , (78781900, 75, 1)
     , (78781900, 104, 10)
     , (78781900, 125, 1)
     , (78781900, 37, 0) /* BuyPrice */
     , (78781900, 38, 1) /* SellPrice */;

INSERT INTO `weenie_properties_string` (`object_Id`, `type`, `value`)
VALUES (78781900, 1, 'Tamsin (Market Stash)')
     , (78781900, 3, 'Male')
     , (78781900, 4, 'Aluvian')
     , (78781900, 5, 'Market Broker');

INSERT INTO `weenie_properties_d_i_d` (`object_Id`, `type`, `value`)
VALUES (78781900, 1, 0x02000001)
     , (78781900, 2, 0x09000001)
     , (78781900, 3, 0x20000001)
     , (78781900, 4, 0x30000000)
     , (78781900, 8, 0x06001036);

INSERT INTO `weenie_properties_attribute` (`object_Id`, `type`, `init_Level`, `level_From_C_P`, `c_P_Spent`)
VALUES (78781900, 1, 80, 0, 0)
     , (78781900, 2, 70, 0, 0)
     , (78781900, 3, 50, 0, 0)
     , (78781900, 4, 70, 0, 0)
     , (78781900, 5, 30, 0, 0)
     , (78781900, 6, 30, 0, 0);

INSERT INTO `weenie_properties_attribute_2nd` (`object_Id`, `type`, `init_Level`, `level_From_C_P`, `c_P_Spent`, `current_Level`)
VALUES (78781900, 1, 60, 0, 0, 95)
     , (78781900, 3, 75, 0, 0, 145)
     , (78781900, 5, 40, 0, 0, 70);

INSERT INTO `weenie_properties_body_part` (`object_Id`, `key`, `d_Type`, `d_Val`, `d_Var`, `base_Armor`, `armor_Vs_Slash`, `armor_Vs_Pierce`, `armor_Vs_Bludgeon`, `armor_Vs_Cold`, `armor_Vs_Fire`, `armor_Vs_Acid`, `armor_Vs_Electric`, `armor_Vs_Nether`, `b_h`, `h_l_f`, `m_l_f`, `l_l_f`, `h_r_f`, `m_r_f`, `l_r_f`, `h_l_b`, `m_l_b`, `l_l_b`, `h_r_b`, `m_r_b`, `l_r_b`)
VALUES (78781900, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0.33, 0, 0, 0.33, 0, 0, 0.33, 0, 0, 0.33, 0, 0)
     , (78781900, 1, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0.44, 0.17, 0, 0.44, 0.17, 0, 0.44, 0.17, 0, 0.44, 0.17, 0)
     , (78781900, 2, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0.17, 0, 0, 0.17, 0, 0, 0.17, 0, 0, 0.17, 0)
     , (78781900, 3, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0.23, 0.03, 0, 0.23, 0.03, 0, 0.23, 0.03, 0, 0.23, 0.03, 0)
     , (78781900, 4, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0.3, 0, 0, 0.3, 0, 0, 0.3, 0, 0, 0.3, 0)
     , (78781900, 5, 4, 2, 0.75, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0.2, 0, 0, 0.2, 0, 0, 0.2, 0, 0, 0.2, 0)
     , (78781900, 6, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0.13, 0.18, 0, 0.13, 0.18, 0, 0.13, 0.18, 0, 0.13, 0.18)
     , (78781900, 7, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0.6, 0, 0, 0.6, 0, 0, 0.6, 0, 0, 0.6)
     , (78781900, 8, 4, 2, 0.75, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0.22, 0, 0, 0.22, 0, 0, 0.22, 0, 0, 0.22);

INSERT INTO `weenie_properties_create_list` (`object_Id`, `destination_Type`, `weenie_Class_Id`, `stack_Size`, `palette`, `shade`, `try_To_Bond`)
VALUES (78781900, 2, 303, 0, 0, 0, False)
     , (78781900, 2, 124, 0, 8, 0.67, False)
     , (78781900, 2, 117, 0, 8, 0.67, False)
     , (78781900, 2, 132, 0, 7, 0.33, False)
     , (78781900, 2, 10696, 0, 4, 0.5, False);


INSERT INTO `weenie_properties_emote` (`object_Id`, `category`, `probability`, `weenie_Class_Id`, `style`, `substyle`, `quest`, `vendor_Type`, `min_Health`, `max_Health`)
VALUES (78781900, 7 /* Use */, 1, NULL, NULL, NULL, NULL, NULL, NULL, NULL);

SET @parent_id = LAST_INSERT_ID();

INSERT INTO `weenie_properties_emote_action` (`emote_Id`, `order`, `type`, `delay`, `extent`, `motion`, `message`, `test_String`, `min`, `max`, `min_64`, `max_64`, `min_Dbl`, `max_Dbl`, `stat`, `display`, `amount`, `amount_64`, `hero_X_P_64`, `percent`, `spell_Id`, `wealth_Rating`, `treasure_Class`, `treasure_Type`, `p_Script`, `sound`, `destination_Type`, `weenie_Class_Id`, `stack_Size`, `palette`, `shade`, `try_To_Bond`, `obj_Cell_Id`, `origin_X`, `origin_Y`, `origin_Z`, `angles_W`, `angles_X`, `angles_Y`, `angles_Z`)
VALUES 
(@parent_id, 0, 12 /* TurnToTarget */, 0, 1, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL)     , (@parent_id, 1, 10 /* Tell */, 0, 1, NULL, 'Sell me anything you want to put on the market - a whole item or a whole stack. I pay nothing now: I keep it in your market stash until you price it and a buyer pays.', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL)     , (@parent_id, 2, 10 /* Tell */, 1, 1, NULL, 'Name your price with /market list <#> <price> <py|lum|ec>, or on the website''s Market page. /market stash shows what I hold for you.', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL)     , (@parent_id, 3, 10 /* Tell */, 1, 1, NULL, 'My window shows everything I hold for you, including what you bought. Buy an item there to take it back - it costs nothing. When something sells, the money goes to your market wallet (/market wallet).', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL);

-- Placement: Marketplace (landblock 0x016C), in the entry room beside the Infinite Leaftide Buffer (0x7016C000), same
-- facing. Instance guid 0x7016C0B0 was free in the local ILT copy on 2026-12-10. Narrow delete: this guid only.
DELETE FROM `landblock_instance` WHERE `guid` = 0x7016C0B0 AND `weenie_Class_Id` = 78781900;

INSERT INTO `landblock_instance` (`guid`, `weenie_Class_Id`, `obj_Cell_Id`, `origin_X`, `origin_Y`, `origin_Z`, `angles_W`, `angles_X`, `angles_Y`, `angles_Z`, `is_Link_Child`, `last_Modified`)
VALUES (0x7016C0B0, 78781900, 0x016C01C3, 59.5, -36.5, 0.0075, -0.707107, 0, 0, -0.707107, False, '2026-12-10 12:00:00') /* Tamsin (Market Stash) */;
