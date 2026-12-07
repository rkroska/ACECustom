# T9+ Armour Set Bonuses - Design

Owner decisions 2026-11-30. The file keeps its old name; the first version was T11+ only and sized in tier-scaled ratings.
That version was built, tested in game, then reworked the same day to flat percents from T9 up.
Board item: `t11-set-ratings`.

## Problem

Retail loot armour sets (Soldier's, Defender's, Hearty, Lightningproof...) only cast their retail set spells. With ILT's
endless progression those spells are worth nothing by T9-T10 and less than nothing at T11+, so sets are vendor trash.

## Constraint

No dat changes. The set spells, their names and their client text stay as they are.

## Idea in one line

Wearing 2+ T9+ pieces of one set gives a flat percent in that set's stat, the same at every tier, on top of the retail
set spells.

## Why percent (owner, 2026-11-30)

The first version gave a rating bonus that grew with tier (1x at T11 to 2x at T25), because ratings are worth less the more
a player has: +69 damage rating is +35% at 100 rating and +17% at 300. A percent does that by itself. "10% less damage taken"
is 10% for a T9 player and for a T25 player, so there is no tier curve, no sizing against gear lines, and no separate table
for T9/T10.

The percent is turned into the rating that gives exactly that change on top of what the player already has (see "How it
works"), so it still shows in the rating numbers on the character panel and the portal.

## What a set gives

Full set (5 pieces). 2 / 3 / 4 pieces give 25 / 50 / 75% of it.

| Set | Full set | Rating it rides |
|---|---|---|
| Soldier's | +10% melee damage | Damage Rating, melee attacks only |
| Archer's | +10% missile damage | Damage Rating, missile attacks only |
| Adept's | +10% spell damage | Damage Rating, spells only (projectiles, DoTs, direct casts) |
| Defender's | 10% less damage taken | Damage Resist Rating |
| Flameproof / Acidproof / Coldproof / Lightningproof | 20% less damage of that element | Damage Resist Rating vs that element only |
| Hearty | +10% max health | Pct Max Health points |
| Dexterous | +12% critical damage | none: multiplies the crit's final damage, after crit compression |
| Swift | +5% critical hit chance | Crit Rating (points) |
| Wise | +10% healing received | Healing Boost Rating |
| Hardened | 10% less critical damage taken | Crit Damage Resist Rating |
| Reinforced | 10% fewer critical hits taken | Crit Resist Rating |
| Interlocking | 10% less nether damage taken | Nether Resist Rating |
| Tinker's / Crafter's | nothing (no combat stat) | - |

Dexterous and Swift (owner 2026-12-02, after the crit model was redone with real weapons): Dexterous multiplies a crit's
FINAL damage, after the Zone Control crit compression, the same hook Crushing Blow's T11+ bonus uses - as a rating it was
worth only +1-2% at T11+. Swift stays flat crit chance points (a multiplier would race to the 100% cap) at +5. Expected
damage gain (median): Dexterous +9% T9, +11% T10, +7% T11-T12, +4% T13+; Swift +8% T9/T10, +3% T11+. Swift is the weakest
set at T11+ because crits there are under 2x a normal hit.

## Which pieces count

A piece counts when its loot tier is 9 or more:

- T11+: the item's ZcTier (PropertyInt 50109).
- T9/T10: the items carry no tier, so it is read from what the loot code stamps on them. Checked against all 211,000 set
  pieces in the 2026-11-09 DB copy, it splits cleanly:

| What the piece carries | Class | Set pieces |
|---|---|---|
| ZcTier 11+ | T11+ | 1,118 |
| Level 750 or raw skill 600+ wield requirement, or a gear rating of 6+ | T10 | 12,838 |
| Level 500/550 wield requirement, or a gear rating of 3+ | T9 | 28,806 |
| Level 150/180 | T7-T8 (no) | 167,143 |
| No requirement and no rating, or low levels | no | about 2,400 |

Gear ratings: T8 armour rolls 1-2, T9 2-4, T10 6-10. The rule is SetRatings.PieceTier.

## Rules

- Only T9+ pieces count; under 2 pieces gives nothing; counting stops at 5.
- Mixed tiers do not matter: the percent ignores tier.
- Outside the gear caps.
- Armor zone lock: T11+ pieces stop counting while the lock holds the wearer's gear (like every other T11+ line). T9/T10
  pieces are not Zone Control gear and count everywhere.
- Players only.
- Percents of different sets multiply with everything else: Defender's 10% and a proof set's 20% give 0.9 x 0.8 = 28% less
  damage of that element.
- The retail set spells are untouched.
- Loot: Tinker's and Crafter's no longer roll on T11+ armour (EquipmentSetChance). T9/T10 rolls are unchanged.
- Loot: how often T11+ armour gets a set is the live setting `zc_set_piece_chance` (0-1, default 0.34 = the old
  fixed rate). Only that roll changes; item counts, lines, the set list and T10-and-below loot do not.

## How it works

Each rating getter computes its normal total R, then adds the set's rating on top:

- "More" lines (damage, crit damage, healing boost) use (100 + R) / 100, so +p% needs p x (100 + R) more rating.
- "Less" lines (damage resist, crit resist, crit damage resist, nether resist, the proof sets) use 100 / (100 + R), so
  p% less needs (100 + R) x p / (1 - p) more. Reductions are held under 90% so this stays finite.
- Crit chance (Swift) is already percentage points.
- Hearty: max health uses 1 + (Fortify + Pct Max Health) / 100, so +p% needs p x (100 + Fortify + Pct) more points.

Exactness: the damage and resist mods then pass through AdditiveCombine with other mods (recklessness, sneak attack, crit
damage resist), so the final hit changes by close to, not exactly, the percent. Hardened is the loosest: crit damage resist is
combined additively with damage resist in DamageEvent, and the Zone Control crit compression runs after it.

## Where it hooks in

- Entity/SetRatings.cs: the pure math (percents, count factors, PieceTier, ToRating, totals, panel text).
- WorldObjects/Creature_SetRatings.cs: the per-player cache (two totals: every piece, and T9/T10 pieces only for the zone
  lock), rebuilt after an equip/unequip of a set piece or a settings change; the ID panel block.
- Creature_Rating.cs: GetDamageRating(CombatType), GetDamageResistRating, GetDamageResistRatingMod (proof sets, by
  DamageType), GetCritRating, GetCritDamageRating, GetCritResistRating, GetCritDamageResistRating, GetHealingBoostRating,
  GetNetherResistRating.
- Creature_Equipment.cs: GetZoneModifierBonus(PctMaxHealthPct) adds Hearty, so max health and the ZC panel both see it.
- Call sites passing the attack type / damage type: DamageEvent, SpellProjectile, Creature_DotHit, Player_Magic,
  WorldObject_Magic.
- Dexterous: Creature.GetSetCritDamageMult, applied next to CrushCritFinalMult on every player crit path (DamageEvent,
  SpellProjectile, Player_Magic ring casts, Creature_DotHit). /debugdamage shows SetCritDamageMod.
- AppraiseInfo.cs: the ID panel block, above the provenance text.

## Settings (all live)

| Setting | Default | Meaning |
|---|---|---|
| set_ratings_enabled | false | master switch |
| set_ratings_count_factors | 0.25,0.5,0.75,1.0 | share of the full set for 2, 3, 4, 5 pieces |
| set_ratings_pct_overrides | (empty) | per-set full-set percent, e.g. Hearty=8,Swift=4 |

## What the player sees

On a set piece's ID panel (plain ASCII):

```
Defender's Set: 3 of 5 worn
  Now: 5% less damage taken
  Full set: 10% less damage taken
```

In a zone-locked area: "Now: none here (zone locked)", or "Now: ... (T11+ pieces locked here)" when T9/T10 pieces of the
set still count. The rating numbers on the character panel include the bonus.

## Numbers from real players (2026-11-30, DB copy of 2026-11-09)

273 active characters (logged in within 30 days of the copy) wearing 5+ T9+ armour pieces: 141 T9, 63 T10, 69 T11+ (band =
median worn piece tier).

These sets need no model (close to exact; AdditiveCombine with recklessness / sneak attack moves the final hit slightly, see
Exactness above): +10% damage is +10% damage of that type; 10% less damage taken is +11% effective health; 20% less
from an element is +25% effective health against it; Hearty +10% max health is +10% (Fortify included).

The crit sets depend on each player's weapon and crit stats. First model (10% base crit, crits 2.5x a normal hit) was
wrong; redone 2026-12-02 with each player's wielded weapon (Biting Strike card, Critical Strike / Crippling Blow imbue,
Crushing Blow card), crit rating, crit damage rating, Deeds T14, and at T11+ the Zone Control crit compression (a crit lands
at raw^p times a normal hit; p = 0.233 from the T11 Crit Damage Resist row, BiS = 3x). 267 of the 273 chars wield a weapon.

| Band | Chars | Crit chance | Crit vs normal hit | Damage from crits | Dexterous +15% as a rating (first build) | Swift +3 (first build) |
|---|---|---|---|---|---|---|
| T9 | 138 | 40% | 4.9x | 76% | +11.5% | +4.8% |
| T10 | 63 | 49% | 7.8x | 88% | +13.2% | +4.8% |
| T11-T12 | 49 | 42% | 1.9x | 58% | +1.9% | +1.9% |
| T13+ | 17 | 23% | 1.8x | 34% | +1.1% | +2.0% |

Findings:
- Most players craft Biting Strike (median card 0.33) and Crushing Blow (median 2.15), so T9/T10 crits are 5-8x a normal hit
  and most damage comes from crits. Dexterous is the strongest set there.
- At T11+ crit compression shrinks any crit damage rating gain to the power 0.233: +15% crit damage rating is about +3.3% on
  the crit, so Dexterous as built is worth +1-2%. Players at the 1.5x floor get nothing.
- Swift +3 is worth +5% at T9/T10 and +2% at T11+ (crits are only ~1.9x a normal hit there). 4 of 267 chars are at 97%+ crit
  chance, where Swift only adds the points left to the 100% cap (nothing at 100%).
- Multiplicative crit chance would reach the 100% cap sooner than flat points (x1.15 at 60% = +9 points).

Options looked at (owner picked final crit +12% and Swift +5 on 2026-12-02):

| Band | Dexterous on the final crit +12% | Dexterous on the final crit +15% | Swift +4 | Swift +5 |
|---|---|---|---|---|
| T9 | +9.2% | +11.5% | +6.4% | +8.0% |
| T10 | +10.6% | +13.2% | +6.4% | +8.1% |
| T11-T12 | +7.0% | +8.8% | +2.5% | +3.2% |
| T13+ | +4.1% | +5.1% | +2.7% | +3.3% |

"On the final crit" = multiply the crit's damage after compression, the same hook Crushing Blow's bonus uses
(CrushCritBonus.FinalMult call sites). Below T11 it equals the rating route.

Model limits: casters are modelled like melee (magic crits have their own rules); normal-hit variance taken as max = 1.3x
average; T11+ uses the T11 row's p for every tier (the store only has a T11 default row); Crushing Blow's T11+ final bonus
(+10-25%) left out. Scripts: scratchpad critpull.py / critmodel.py.

Who gets a bonus on day one (useful sets only, Tinker's/Crafter's left out):

| Band | 2+ pieces of one set | 4+ pieces | Full set |
|---|---|---|---|
| T9 | 140 of 141 | 128 | 47 (43 of them Dexterous) |
| T10 | 31 of 63 | 2 | 2 |
| T11+ | 25 of 69 | 1 | 1 |

Until 2026-12-05 T9 armour got a set on almost every piece (T9 loot profiles have quality 0.75-0.85, which skipped the
retail 34% roll) and T10 on about 46%, so almost every T9 player already wears a set. The EquipmentSetChanceT9/T10 tables
(75% / 85%) never ran. Set drops are now live settings: zc_set_piece_chance_t9 (0.50), zc_set_piece_chance_t10 (0.40) and
zc_set_piece_chance (T11+, 0.34), with no quality skip. The 43 full Dexterous suits at
T9 look like a shared starter suit; Dexterous is worth about +9% at T9, so those players get a real day-one jump.

## Not checked yet

- In game after the percent rework: Hearty, Defender's 1-5 pieces, zone lock, T10 pieces under the lock and the panel all passed 2026-11-30 10:44.
- In game: Dexterous on the final crit and Swift +5 (unit tests only).
- Proof sets and the style damage sets in game (unit tests only).
- Where the 43 T9 Dexterous suits come from.
