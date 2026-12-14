/* Bounty Hunters Charm - WCID 78780033, ability id 37 (CharmAbilityRegistry.BountyHuntersAbilityId), 2026-12-13.
   While it is switched on, every item bounty the player starts asks for fewer kills, worked out once when the bounty
   starts (ItemBounties.Commit). The reward stays the same. It works anywhere: no tier rule, no zone cap.
   The level lives on the PLAYER as the Prestige Coins put in with Charm Infusion Gems (777700089-777700097), as the
   levelled combat charms do: PropertyInt64 51206 BountyHuntersCharmCoins, level 0 at no coins. Player flag while it is
   on: PropertyBool 51209 HasBountyHuntersCharm.
   Settings (live with /charm bountyhunters, kept in charm_settings): levels 0 to 100. 6,720 coins reach level 20 (a
   week at 40 coins an hour, around the clock), each level costing 4 pct more than the one before: 279,294 coins for
   level 100. The cut starts small and ramps up by the same 4 pct a level, so every coin buys the same cut: 0.04 pct at
   level 1, 1.2 pct at 20, 6.2 pct at 50, 33.5 pct at 90 and half the kills at 100 (a 5,000 kill bounty asks for 2,500).
   /charm curve bountyhunters shows every 5th level.
   Copy of the Universal Quiver Charm (78780032) with its own name, ability, level, price and icon. Value 100: it sells
   for 100 Prestige Coins at a vendor that deals in them (sell rate 1.0). No vendor row here: it goes on the NPC the team
   picked, which already deals in Prestige Coins. Bonded and Attuned: kept on death, never traded or dropped. ICON IS A
   PLACEHOLDER (the Artisans Charm icon): pick a real one before release.
   WCID check (2026-12-13): 78780033 is used nowhere else - not on master 4892cdd, not in the four open PRs or the 31
   nerdparade branches, not a weenie on the live server (portal item search, 10:10 ET, with 78780032 found as the
   control), and no row of the 2026-12-03 world dump refers to it (weenie, create lists, emotes, generators, landblock
   instances, every property table). The live charm block holds 78780030-78780032 only, as docs/WCID_ALLOCATION_7878.md
   says. Check again just before importing:
   SELECT class_Id, class_Name FROM weenie WHERE class_Id = 78780033;
   Collision guard: if anything else holds 78780033 when this runs, the weenie INSERT fails (duplicate key) and stops
   the import; every other row is written only for this charm (class_Id AND class_Name), so nothing is ever added to
   another weenie, even in a client that carries on after an error.
   Convention: narrow DELETE (class_Id AND class_Name), child rows go with the weenie (ON DELETE CASCADE), all text is
   7-bit ASCII. Run against ace_world. Safe to re-run.
   The gems show their new text after a restart (or a cache clear). */

START TRANSACTION;

DELETE FROM `weenie` WHERE `class_Id` = 78780033 AND `class_Name` = 'ace78780033_bountyhunterscharm';

/* Fails (duplicate key) if anything else holds 78780033, which stops the import before any row below. */
INSERT INTO `weenie` (`class_Id`, `class_Name`, `type`, `last_Modified`)
VALUES (78780033, 'ace78780033_bountyhunterscharm', 38 /* Gem: its use handler does the on / off toggle */, '2026-12-13 00:00:00');

/* Each row below is written only for this charm row (class_Id AND class_Name), never onto another weenie. */
INSERT INTO `weenie_properties_bool` (`object_Id`, `type`, `value`)
SELECT w.`class_Id`, v.`type`, v.`value`
FROM `weenie` w
CROSS JOIN (
          SELECT    11 AS `type`, 1 AS `value` /* IgnoreCollisions */
UNION ALL SELECT    13, 1 /* Ethereal */
UNION ALL SELECT    14, 1 /* GravityStatus */
UNION ALL SELECT    63, 1 /* UnlimitedUse - never consumed */
UNION ALL SELECT  9040, 1 /* IsCharm - the panel header */
UNION ALL SELECT 50000, 1 /* IsAbilityCharm - the toggle */
) v
WHERE w.`class_Id` = 78780033 AND w.`class_Name` = 'ace78780033_bountyhunterscharm';

INSERT INTO `weenie_properties_int` (`object_Id`, `type`, `value`)
SELECT w.`class_Id`, v.`type`, v.`value`
FROM `weenie` w
CROSS JOIN (
          SELECT     1 AS `type`, 2048 AS `value` /* ItemType - Gem */
UNION ALL SELECT     5, 5 /* EncumbranceVal */
UNION ALL SELECT     8, 5 /* Mass */
UNION ALL SELECT    16, 8 /* ItemUseable - Contained */
UNION ALL SELECT    19, 100 /* Value - 100 Prestige Coins at a vendor that deals in them */
UNION ALL SELECT    33, 1 /* Bonded - kept on death */
UNION ALL SELECT    83, 2 /* ActivationResponse - Use */
UNION ALL SELECT    93, 1044 /* PhysicsState */
UNION ALL SELECT   114, 1 /* Attuned - no trading, giving or dropping */
UNION ALL SELECT 50000, 37 /* CharmGrantsAbility - Bounty Hunters */
UNION ALL SELECT 50005, 0 /* CharmLevel - a mirror of the owner level, written by the server */
) v
WHERE w.`class_Id` = 78780033 AND w.`class_Name` = 'ace78780033_bountyhunterscharm';

INSERT INTO `weenie_properties_d_i_d` (`object_Id`, `type`, `value`)
SELECT w.`class_Id`, v.`type`, v.`value`
FROM `weenie` w
CROSS JOIN (
          SELECT     1 AS `type`, 33554556 AS `value` /* Setup - the model every charm uses */
UNION ALL SELECT     3, 536870932 /* SoundTable */
UNION ALL SELECT     8, 100669779 /* Icon - PLACEHOLDER, the Artisans Charm icon */
UNION ALL SELECT    48, 100676435 /* as every charm has */
) v
WHERE w.`class_Id` = 78780033 AND w.`class_Name` = 'ace78780033_bountyhunterscharm';

INSERT INTO `weenie_properties_string` (`object_Id`, `type`, `value`)
SELECT w.`class_Id`, v.`type`, v.`value`
FROM `weenie` w
CROSS JOIN (
          SELECT     1 AS `type`, 'Bounty Hunters Charm' AS `value`
UNION ALL SELECT    14, 'A charm for bounty hunters. While it is on, every item bounty you start asks for fewer kills - the higher its level, the fewer. Use Charm Infusion Gems on it to raise its level.'
) v
WHERE w.`class_Id` = 78780033 AND w.`class_Name` = 'ace78780033_bountyhunterscharm';

/* The Charm Infusion Gems (777700089-777700097) work on this charm too: their Use text names it now (the same text as
   Content/sql/weenies/777700089-777700097 Charm Infusion Gems.sql, so a re-import of that file keeps it). Only once the
   charm row above is in. */
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Hunters) to put 1 Prestige Coin into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700089 AND `type` = 14
   AND EXISTS (SELECT 1 FROM `weenie` WHERE `class_Id` = 78780033 AND `class_Name` = 'ace78780033_bountyhunterscharm');
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Hunters) to put 5 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700090 AND `type` = 14
   AND EXISTS (SELECT 1 FROM `weenie` WHERE `class_Id` = 78780033 AND `class_Name` = 'ace78780033_bountyhunterscharm');
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Hunters) to put 10 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700091 AND `type` = 14
   AND EXISTS (SELECT 1 FROM `weenie` WHERE `class_Id` = 78780033 AND `class_Name` = 'ace78780033_bountyhunterscharm');
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Hunters) to put 25 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700092 AND `type` = 14
   AND EXISTS (SELECT 1 FROM `weenie` WHERE `class_Id` = 78780033 AND `class_Name` = 'ace78780033_bountyhunterscharm');
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Hunters) to put 50 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700093 AND `type` = 14
   AND EXISTS (SELECT 1 FROM `weenie` WHERE `class_Id` = 78780033 AND `class_Name` = 'ace78780033_bountyhunterscharm');
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Hunters) to put 100 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700094 AND `type` = 14
   AND EXISTS (SELECT 1 FROM `weenie` WHERE `class_Id` = 78780033 AND `class_Name` = 'ace78780033_bountyhunterscharm');
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Hunters) to put 500 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700095 AND `type` = 14
   AND EXISTS (SELECT 1 FROM `weenie` WHERE `class_Id` = 78780033 AND `class_Name` = 'ace78780033_bountyhunterscharm');
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Hunters) to put 1,000 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700096 AND `type` = 14
   AND EXISTS (SELECT 1 FROM `weenie` WHERE `class_Id` = 78780033 AND `class_Name` = 'ace78780033_bountyhunterscharm');
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Hunters) to put 5,000 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700097 AND `type` = 14
   AND EXISTS (SELECT 1 FROM `weenie` WHERE `class_Id` = 78780033 AND `class_Name` = 'ace78780033_bountyhunterscharm');

COMMIT;
