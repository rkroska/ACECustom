# Activity counters

A small shared facility (`Source/ACE.Server/Managers/ActivityCounters.cs`) that counts how often players finish
an activity. Each key gives two counts:

- **per player**: the quest flag `ActivityCount_<key>` on the character (one stamp per count, never erased by tiered logic).
- **per world**: a server-wide total, one long in the shard config (`config_properties_long`, key `activity_counter_<key>`),
  kept in memory and written behind. It survives restarts.

A key is lowercase ASCII: a letter, then letters, digits or underscores, at most 40 characters (`tiered_colo_clears`).

## Add a counter for a new feature

1. Pick a key, e.g. `fishing_trophies`.
2. Call `ActivityCounters.Increment(player, "fishing_trophies");` once, after the activity really succeeded and its reward was given
   (never on start, refusal or failure). `amount` is an optional third argument.
3. Optional: add a world quest row so the flag earns no account quest bonus (`[NoQB]`) and never caps. Copy
   `Database/Updates/World/2026-12-22-00-Activity-Counter-Tiered-Colo.sql` with the new name `ActivityCount_<key>`.
   The counter works without the row; the row only keeps quest-bonus bookkeeping clean.

## Build a Community Goal on a counter

In the portal (`#/bonuses` -> Goals) or with `@goal create <id> quest ActivityCount_<key> <target>`, make a goal of kind
**Quest** with the flag `ActivityCount_<key>`. Every `Increment` counts toward every collecting goal on that flag, within the
goal's per-account limit. For Tiered Colosseum clears the flag is:

    ActivityCount_tiered_colo_clears

## Reading counts

`@actcount` lists every world count; `@actcount <key> [online player]` shows one key and that player's own count.
In code: `ActivityCounters.GetWorld(key)`, `ActivityCounters.GetPlayer(player, key)`.

## Notes

- Tiered dungeons tag quest names with the tier (`Name~v11`); names starting with `ActivityCount_` are exempt, so a count
  made inside a tier scope lands on the one flag. Do not rename the prefix.
- Tiered Colosseum: one paid payout counts one clear (`tiered_colo_clears`), after the reward is given and the run is settled.
  A refused payout, a payout with no reward, or leaving a run counts nothing.
- Prod needs the code (a restart). Apply the SQL file before the restart, or after it followed by `@clearquest ActivityCount_tiered_colo_clears` (or another restart): a missing quest row is cached as missing until then, so the flag would earn quest bonus.
- Follow-up, not built: show world counts on the portal.
