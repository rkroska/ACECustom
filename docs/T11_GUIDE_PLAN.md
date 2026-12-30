# T11+ Guide: fact sheet and page plan

Checked 2026-12-06 against the local world DB (a prod copy of 2026-11-09 plus the 2026-10-24 gate SQL) and the code on
feature/t11-guide. Anything not confirmed is marked **unconfirmed**. Numbers that change are read live by the page
(`/api/t11-guide`), never typed into it.

## a) How a player enters T11+ today

- **Envoys.** NPC "Watch Envoy Sen Arau" (title "Tou Tou Watch"), one weenie per tier, same name for all:
  T11 730002020, T12 730002021, T13 730002022, T14 730002023, T15 730002024, T16 730002025, T17 730002026.
  (T18+ envoys: none found. The gems for T18-T25 exist, see b; how a player gets them is **unconfirmed**.)
- **Where.** Landblock 0xF559 ("Tou Tou", the beach island), cell F559003C, x 170.1 y 81.8 z 20.0.
  The T11 envoy stands in the normal world (no variation). The T12 envoy stands in variation 11 (inside the T11
  zone), T13 in variation 12, T14 in 13, T15 in 14, T16 in 15, T17 in 16. So you meet each next envoy inside the
  tier below.
- **Finding it.** Tou-Tou is the beach town on the east coast. Computed from landblock F559 local (170.1, 81.8): about
  30.5 S, 94.7 E. 15 m from the town Fountain and Pool; the Leather Crafter (30 m), Royal Guards (35-45 m) and a
  "Portal to Town Network" (32 m) are nearby. How a new player first reaches Tou-Tou: **unconfirmed**, the page gives no route.
- `/aug` prints three lines: "Creature: N", "Item: N", "Life: N" (PlayerCommands.cs). The chat line for a coin payout: **unconfirmed**.
- **What the envoy checks.** Creature / Item / Life aug counts (T11 4,000 / 2,000 / 2,000, T12 4,500 / 2,500 /
  2,500, ...). From T13 also Enlightenment (T13 200, T14 250, T15 300, T16 325, the same numbers as
  `TierHitGate.MinEnlightenment`). T11 and T12 ask no Enlightenment. No level requirement and no fee were found on the
  envoy or the gem. If you are short, it says which aug.
- **What it gives.** If you pass it gives you the tier's portal gem (below). If you already carry one it says so and
  gives no second.
- **Gem fee.** The only fee in the climb is the Enlightenment 150 / 300 gate fee (`enlightenmentGates`), unrelated to
  the envoys.
- Because the envoy lines say the numbers in text, the page reads the requirements from the live tier table, not from
  the NPC text. Both match today (**the NPC text is typed into the weenie and can drift**).

## b) Gems

| Gem | Wcid | What it is | Source |
| --- | --- | --- | --- |
| Tou Tou Endgame Portal Gem v11 | 777700029 | T11 portal gem | the T11 envoy, one per character |
| ... v12 to v25 | 777705120 to 777705133 | portal gems T12 to T25 | the tier's envoy for T12-T17; T18-T25 **unconfirmed** |
| Gem of Creature / Item / Life Augmentation | 98760550 / 51 / 52 | aug gems (+1 to that aug for their earner) | drop in the top damager's corpse while `triune gemloot` is on (live: `augs.gemsAsLoot`) |
| Gem of War / Void / Melee / Missile Augmentation | 777700052 / 57 / 62 / 67 | school aug gems | same |
| Gem of the Nth Tier Paragon for Armor | 64454101+ | old Paragon armour gems | not part of the T11+ climb (**unconfirmed** whether T11+ players use them) |

- **Portal gem use:** checks the same aug numbers again, then teleports to cell F5590034 (152.6, 80.8, 20.0) in
  **variation = the gem's tier** (v11 gem sends you to variation 11, v12 to variation 12, and so on, read from the
  emote's variation stat). It is attuned to its owner. Whether it is consumed on use: **unconfirmed** (props say
  stackable 1, bonded; consumption not checked).
- **Aug gems:** stamped with earner and drop tier, work only for the earner, +1 while the aug is below the end of the
  gem's tier, `/usegems` uses them all and shows what luminance and Enlightened Coins they saved. Drop rate = the
  hunting aug pace (kill roll, pool, weekly bands) already on the page.
- Portal gems never drop from monsters.

## c) What a T11+ zone is

- A tier's zone is the **same map copied into a variation**: variation N = tier N (T11 = variation 11, up to T25). You
  arrive in it by the portal gem; the normal world is variation 0.
- Zone Control rewrites the monsters there per tier and per rank (regular, leader, boss): health, damage, rewards.
- **Hit rule:** to hit a tier's monsters you need all of its Creature / Item / Life numbers (live: `features.hitGate`);
  otherwise every attack misses and the game says which aug is short.
- **Pay tier:** the highest tier where you also meet its Enlightenment. Coins, kill tasks, bounties, hunting augs, rares. The pay tier is also limited to the highest enabled zone (a T15 player with only T14 zones open is paid as T14, so a T14 kill gets full credit).
- **Loot:** per-tier bags, charms, essences and rares (the gear section of the page).
- Monster names and layout inside the zones: **unconfirmed** (not read for this sheet).

## d) Luminance, coins, tier dip

- Luminance per kill: the zone's `lum_award` by rank, read live as `tiers[].killLum` (null = no positive tier-default number; a zone or monster override, or the monster's own value, can still pay luminance). Not read from
  the local DB here (the local server runs an older tree), so no values are quoted in this sheet.
  Kill luminance can be off per zone: by default in every zone above `zc_lum_bank_max_tier` (T15), or by the zone's own switch
  (`/zonecontrol luminance`, portal Zone Control page). There, players with the augs and Enlightenment for it bank none from kills
  (see `LumBankRule`). The guide page does not say so yet: **not shown**.
- Coins: `coinsPerKill` by tier, with the coin-hour slowdown (`prestigeCoins.falloff`).
- Tier dip: `tierDip.step` per tier below your own, floor `tierDip.floor`; Thaelaryn Island (T10) cut `t10Dip`.

## Page plan (Idea A, one scroll)

Optional "you are here" tier strip at the top, then: 1 Get in, 2 Your first gem, 3 What a kill pays, 4 Moving up,
5 Where next. Reference (old questions, gear guide) stays below.
