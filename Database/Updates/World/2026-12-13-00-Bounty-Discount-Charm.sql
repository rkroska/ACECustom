/* Bounty Discount Charm - WCID 78780033, ability id 37 (CharmAbilityRegistry.BountyDiscountAbilityId), 2026-12-13.
   While it is switched on, every item bounty the player starts asks for fewer kills, worked out once when the bounty
   starts (ItemBounties.Commit). The reward stays the same. It works anywhere: no tier rule, no zone cap.
   The level lives on the PLAYER as the Prestige Coins put in with Charm Infusion Gems (777700089-777700097), as the
   levelled combat charms do: PropertyInt64 51206 BountyDiscountCharmCoins, level 0 at no coins. Player flag while it is
   on: PropertyBool 51209 HasBountyDiscountCharm.
   Settings (live with /charm bountydiscount, kept in charm_settings): levels 0 to 100. 6,720 coins reach level 20 (a
   week at 40 coins an hour, around the clock), each level costing 4 pct more than the one before: 279,294 coins for
   level 100. The cut starts small and ramps up by the same 4 pct a level, so every coin buys the same cut: 0.04 pct at
   level 1, 1.2 pct at 20, 6.2 pct at 50, 33.5 pct at 90 and half the kills at 100 (a 5,000 kill bounty asks for 2,500).
   /charm curve bountydiscount shows every 5th level.
   Copy of the Universal Quiver Charm (78780032) with its own name, ability, level and icon. Sold by Enephior (19860002,
   Prestige Palace) for 1 Prestige Coin, as the levelled charms are (Value 1). Bonded and Attuned: kept on death, never
   traded or dropped. ICON IS A PLACEHOLDER (the Artisans Charm icon): pick a real one before release.
   Convention: narrow DELETE (class_Id AND class_Name), child rows go with the weenie (ON DELETE CASCADE), all text is
   7-bit ASCII. Run against ace_world. Safe to re-run. Check live first that 78780033 is free:
   SELECT class_Id, class_Name FROM weenie WHERE class_Id = 78780033;
   Enephior sells it, and the gems show their new text, after a restart (or a cache clear and a reload of the Prestige
   Palace landblock). */

START TRANSACTION;

DELETE FROM `weenie` WHERE `class_Id` = 78780033 AND `class_Name` = 'ace78780033_bountydiscountcharm';
INSERT INTO `weenie` (`class_Id`, `class_Name`, `type`, `last_Modified`)
VALUES (78780033, 'ace78780033_bountydiscountcharm', 38 /* Gem: its use handler does the on / off toggle */, '2026-12-13 00:00:00');

INSERT INTO `weenie_properties_bool` (`object_Id`, `type`, `value`)
VALUES (78780033,    11, 1) /* IgnoreCollisions */
     , (78780033,    13, 1) /* Ethereal */
     , (78780033,    14, 1) /* GravityStatus */
     , (78780033,    63, 1) /* UnlimitedUse - never consumed */
     , (78780033,  9040, 1) /* IsCharm - the panel header */
     , (78780033, 50000, 1) /* IsAbilityCharm - the toggle */;

INSERT INTO `weenie_properties_int` (`object_Id`, `type`, `value`)
VALUES (78780033,     1, 2048) /* ItemType - Gem */
     , (78780033,     5,    5) /* EncumbranceVal */
     , (78780033,     8,    5) /* Mass */
     , (78780033,    16,    8) /* ItemUseable - Contained */
     , (78780033,    19,    1) /* Value - 1 Prestige Coin at Enephior */
     , (78780033,    33,    1) /* Bonded - kept on death */
     , (78780033,    83,    2) /* ActivationResponse - Use */
     , (78780033,    93, 1044) /* PhysicsState */
     , (78780033,   114,    1) /* Attuned - no trading, giving or dropping */
     , (78780033, 50000,   37) /* CharmGrantsAbility - Bounty Discount */
     , (78780033, 50005,    0) /* CharmLevel - a mirror of the owner level, written by the server */;

INSERT INTO `weenie_properties_d_i_d` (`object_Id`, `type`, `value`)
VALUES (78780033,  1,  33554556) /* Setup - the model every charm uses */
     , (78780033,  3, 536870932) /* SoundTable */
     , (78780033,  8, 100669779) /* Icon - PLACEHOLDER, the Artisans Charm icon */
     , (78780033, 48, 100676435) /* as every charm has */;

INSERT INTO `weenie_properties_string` (`object_Id`, `type`, `value`)
VALUES (78780033,  1, 'Bounty Discount Charm')
     , (78780033, 14, 'A charm for bounty hunters. While it is on, every item bounty you start asks for fewer kills - the higher its level, the fewer. Use Charm Infusion Gems on it to raise its level.');

/* Enephior sells it next to the levelled charms */
DELETE FROM `weenie_properties_create_list` WHERE `object_Id` = 19860002 AND `destination_Type` = 4 AND `weenie_Class_Id` = 78780033;
INSERT INTO `weenie_properties_create_list` (`object_Id`, `destination_Type`, `weenie_Class_Id`, `stack_Size`, `palette`, `shade`, `try_To_Bond`)
VALUES (19860002, 4 /* Shop */, 78780033, -1, 0, 0, 0);

/* The Charm Infusion Gems (777700089-777700097) work on this charm too: their Use text names it now (the same text as
   Content/sql/weenies/777700089-777700097 Charm Infusion Gems.sql, so a re-import of that file keeps it). */
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Discount) to put 1 Prestige Coin into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700089 AND `type` = 14;
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Discount) to put 5 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700090 AND `type` = 14;
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Discount) to put 10 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700091 AND `type` = 14;
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Discount) to put 25 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700092 AND `type` = 14;
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Discount) to put 50 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700093 AND `type` = 14;
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Discount) to put 100 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700094 AND `type` = 14;
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Discount) to put 500 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700095 AND `type` = 14;
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Discount) to put 1,000 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700096 AND `type` = 14;
UPDATE `weenie_properties_string` SET `value` = 'Use this gem on a levelled charm in your pack (Split Arrow, Chain, Pandemic, Improved Cleave, Armor Breaker, Shield Arc or Bounty Discount) to put 5,000 Prestige Coins into it. You are asked first. A charm cannot take a gem that would carry it past its highest level.' WHERE `object_Id` = 777700097 AND `type` = 14;

COMMIT;
