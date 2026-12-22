-- Activity counter "tiered_colo_clears" (ActivityCounters, docs/ACTIVITY_COUNTERS.md): paid Tiered Colosseum clears.
-- Optional: the counter works without this row (the quest flag is created on first stamp). The row makes it
-- unlimited (max_Solves -1, min_Delta 0) and marks it [NoQB] so it earns no account quest bonus. Safe to apply before
-- or after the code; run it once, re-running is harmless. If the server is already running, follow it with
-- @clearquest ActivityCount_tiered_colo_clears (a missing row is cached as missing until then).
DELETE FROM `quest` WHERE `name` = 'ActivityCount_tiered_colo_clears';
INSERT INTO `quest` (`name`, `min_Delta`, `max_Solves`, `message`, `last_Modified`, `is_ip_restricted`, `ip_loot_limit`)
VALUES ('ActivityCount_tiered_colo_clears', 0, -1, '[NoQB] Activity counter: paid Tiered Colosseum clears', NOW(), 0, 2);
