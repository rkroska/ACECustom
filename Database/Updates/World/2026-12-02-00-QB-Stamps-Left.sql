-- QB stamps left: QB Dynamo (98760369, and its unplaced tester 98760330) and QBs R Us (696900158) tell players how many of
-- their stamps the account still lacks - when clicked (category 7), and after each stamp bought (the set with the type 136).
--
-- Emote action 157 = TellQuestStampsLeft, the per-NPC switch: an NPC without it says nothing new. Each NPC has its own
-- words: message = the line with stamps left, test_String = the line once none are left. %qsl = left, %qsm = in all.
--
-- A server without action 157 skips the step, so the order of build and SQL does not matter. Steps are only added: stamp
-- lists and payment steps are not touched, so it fits the TakeItems and the TAKE: shape. Safe to run twice.
-- A standing NPC keeps its old emotes until the server restarts or its landblock reloads.

START TRANSACTION;

DELETE `weenie_properties_emote_action`
  FROM `weenie_properties_emote_action`
  JOIN `weenie_properties_emote` ON `weenie_properties_emote`.`id` = `weenie_properties_emote_action`.`emote_Id`
 WHERE `weenie_properties_emote_action`.`type` = 157 AND `weenie_properties_emote`.`object_Id` IN (98760369, 98760330) /* QB Dynamo */;

INSERT INTO `weenie_properties_emote_action` (`emote_Id`, `order`, `type`, `delay`, `extent`, `message`, `test_String`)
SELECT e.`id`, MAX(a.`order`) + 1, 157 /* TellQuestStampsLeft */, 0, 1, 'Dynamic quest bonuses still unknown to you: %qsl of %qsm.', 'You hold all %qsm of my Dynamic quest bonuses. I have no more wisdom to bestow.'
  FROM `weenie_properties_emote` e
  JOIN `weenie_properties_emote_action` a ON a.`emote_Id` = e.`id`
 WHERE e.`object_Id` IN (98760369, 98760330)
 GROUP BY e.`id`, e.`category`
HAVING e.`category` = 7 OR SUM(a.`type` = 136) > 0;

DELETE `weenie_properties_emote_action`
  FROM `weenie_properties_emote_action`
  JOIN `weenie_properties_emote` ON `weenie_properties_emote`.`id` = `weenie_properties_emote_action`.`emote_Id`
 WHERE `weenie_properties_emote_action`.`type` = 157 AND `weenie_properties_emote`.`object_Id` IN (696900158) /* QBs R Us */;

INSERT INTO `weenie_properties_emote_action` (`emote_Id`, `order`, `type`, `delay`, `extent`, `message`, `test_String`)
SELECT e.`id`, MAX(a.`order`) + 1, 157 /* TellQuestStampsLeft */, 0, 1, 'Quest bonuses of olden times I can still grant you: %qsl of %qsm.', 'You have earned all %qsm of my quest bonuses. Keep your coins, I have nothing left to grant.'
  FROM `weenie_properties_emote` e
  JOIN `weenie_properties_emote_action` a ON a.`emote_Id` = e.`id`
 WHERE e.`object_Id` IN (696900158)
 GROUP BY e.`id`, e.`category`
HAVING e.`category` = 7 OR SUM(a.`type` = 136) > 0;

COMMIT;
