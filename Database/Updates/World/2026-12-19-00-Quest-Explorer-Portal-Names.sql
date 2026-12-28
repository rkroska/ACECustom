/* Quest Explorer portals: say which quest each week is (2026-12-19).
   The Master Quest Explorer in Town Network opens one portal a week, but 46 of the 52 are only called "Quest Explorer
   Portal WeekN" and the Week 49 one "Questing Event Portal". This adds the quest, as the Week 7 portal already has it.
   The "Live now" card on the web portal shows the part after the dash.
   Names are from the guide book in the room each portal leads to, the quest text and contracts of its NPC, or the
   dungeon that holds the Quest Explorer Token of that week (2026-12-03 world).
   Only a portal that still has its old name is changed, so it is safe to run twice and leaves later edits alone.
   In game the new names show after a restart (or a weenie cache clear and the next time the portal spawns). */

START TRANSACTION;

UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week2 - Raising Grael''s Island' WHERE `object_Id` = 694200514 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week2';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week3 - Exploration Society Letters' WHERE `object_Id` = 694200517 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week3';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week4 - Asheron''s Trail' WHERE `object_Id` = 694200520 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week4';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week5 - Spear of the Given Heart' WHERE `object_Id` = 694200523 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week5';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week6 - Gelidite Library' WHERE `object_Id` = 694200526 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week6';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week8 - Carlo di Cenza''s Journal' WHERE `object_Id` = 694200532 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week8';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week9 - Nuhmudira''s Boon' WHERE `object_Id` = 694200535 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week9';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week10 - Noble Weapons' WHERE `object_Id` = 694200538 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week10';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week11 - Water of Mount Lethe' WHERE `object_Id` = 694200541 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week11';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week12 - Floeshark Kill Task' WHERE `object_Id` = 694200544 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week12';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week13 - Frore' WHERE `object_Id` = 694200547 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week13';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week14 - Guruk Fiend Kill Task' WHERE `object_Id` = 694200550 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week14';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week15 - Aerbax''s Prodigal Drudge' WHERE `object_Id` = 694200553 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week15';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week16 - Rift Kill Tasks' WHERE `object_Id` = 694200556 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week16';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week17 - Rynthid Genesis' WHERE `object_Id` = 694200559 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week17';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week18 - Deewain''s Dark Cavern' WHERE `object_Id` = 694200562 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week18';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week19 - Virindi Habitat' WHERE `object_Id` = 694200565 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week19';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week20 - Great Cave Penguin Egg' WHERE `object_Id` = 694200568 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week20';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week21 - The Floating City' WHERE `object_Id` = 694200571 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week21';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week22 - White Rabbit Lair' WHERE `object_Id` = 694200574 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week22';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week23 - Golem Sanctum' WHERE `object_Id` = 694200577 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week23';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week24 - Olthoi Brood Caverns' WHERE `object_Id` = 694200580 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week24';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week25 - Black Spear Ice Totem' WHERE `object_Id` = 694200583 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week25';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week26 - Desert Temple' WHERE `object_Id` = 694200586 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week26';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week27 - Nuhmudira''s Boon' WHERE `object_Id` = 694200589 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week27';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week28 - Carlo di Cenza''s Journal' WHERE `object_Id` = 694200592 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week28';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week29 - Tunnel of Love' WHERE `object_Id` = 694200595 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week29';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week30 - Raising Grael''s Island' WHERE `object_Id` = 694200598 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week30';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week31 - Three Eyed Snowman Kill Task' WHERE `object_Id` = 694200601 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week31';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week32 - Exploration Society Letters' WHERE `object_Id` = 694200604 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week32';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week33 - Viridian Deru' WHERE `object_Id` = 694200607 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week33';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week34 - Elysa''s Favor' WHERE `object_Id` = 694200610 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week34';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week35 - Pet Shop' WHERE `object_Id` = 694200613 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week35';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week36 - Asheron''s Trail' WHERE `object_Id` = 694200616 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week36';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week37 - Spear of the Given Heart' WHERE `object_Id` = 694200619 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week37';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week38 - Asheron''s Trail' WHERE `object_Id` = 694200622 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week38';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week39 - Spear of the Given Heart' WHERE `object_Id` = 694200625 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week39';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week40 - Gelidite Library' WHERE `object_Id` = 694200628 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week40';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week41 - Nuhmudira''s Boon' WHERE `object_Id` = 694200631 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week41';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week42 - Noble Weapons' WHERE `object_Id` = 694200634 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week42';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week43 - Hieromancer''s Armor' WHERE `object_Id` = 694200637 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week43';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week44 - Aerbax''s Prodigal Drudge' WHERE `object_Id` = 694200640 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week44';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week45 - Frore' WHERE `object_Id` = 694200643 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week45';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week46 - Water of Mount Lethe' WHERE `object_Id` = 694200646 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week46';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week47 - Deewain''s Dark Cavern' WHERE `object_Id` = 694200649 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week47';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week48 - Rynthid Genesis' WHERE `object_Id` = 694200652 AND `type` = 1 AND `value` = 'Quest Explorer Portal Week48';
UPDATE `weenie_properties_string` SET `value` = 'Quest Explorer Portal Week49 - Elysa''s Favor' WHERE `object_Id` = 694200382 AND `type` = 1 AND `value` = 'Questing Event Portal';

COMMIT;
