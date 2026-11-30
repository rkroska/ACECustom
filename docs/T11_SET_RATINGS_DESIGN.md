# T11+ Armour Set Ratings - Design Draft

Status: design agreed by owner 2026-11-30 (all decisions below). Nothing built.
Board item: `t11-set-ratings`.

## Problem

Loot armour still rolls the retail sets (Defender's, Dexterous, Lightningproof, ...). Their bonuses are
flat dat spells: +N to a skill, +N armour, or a fixed cut to one element. At T11+ skills, augs and
gear ratings are so high that these bonuses do nothing, so the set name on an item means nothing.

## Constraint

No dat changes. The dat only says which spells a set casts at each piece count, plus the set's name and
icons. Everything else is server-side, so we keep the set ID and add a server-side bonus on top.

## Idea in one line

A T11+ set piece still carries its retail set. Wearing 2-5 pieces of the same set gives a **rating bonus**
on the same scale as the T11+ gear lines, growing with the tier of the pieces worn.

Retail set spells keep working as they do now (tiny, harmless, and they keep the client's set display).
Sets below T11 are unchanged.

## Sizing

Base unit: the max roll of the matching T11+ gear line (`ZoneModifiers.Catalog`), scaled by the existing
`ZoneModifiers.TierScale(tier)` (1.0 at T11 -> 2.0 at T25).

```
bonus = lineMax x TierScale(setTier) x fullSetWorth x countFactor(piecesWorn)
```

| Setting | Proposed | Meaning |
|---|---|---|
| `fullSetWorth` | 2.0 | a full set is worth 2 extra pieces of that line at max roll |
| `countFactor` | 2 pc 0.25, 3 pc 0.50, 4 pc 0.75, 5+ pc 1.00 | partial sets give part of it |
| `proofMult` | 2.0 | elemental sets give double, because they only work against one element |

**setTier** = the lowest `ZcTier` among the counted pieces (highest-tier 5 if more are worn). Mixing in one
old piece drags the set down, so upgrading the set is a real goal. Pieces without `ZcTier` (pre-T11) don't count.

What a full set comes to (Defender's, Damage Resist line max 69):

| Tier | Full set DR | Effect vs a typical worn DR total |
|---|---|---|
| T11 | +138 | ~9% less damage taken (worn ~1240) |
| T15 | +177 | ~9-10% |
| T20 | +227 | ~9-10% |
| T25 | +276 | ~9.6% less damage taken (worn 2500 cap) |

So a full set is worth about **10%** in its stat at every tier, and a 2-piece set about 2.5%. That's worth
chasing, but it never beats a piece with good lines.

## Which set gives what

| Set | T11+ bonus | Line it copies (max) | Notes |
|---|---|---|---|
| Defender's | Damage Resist rating | 50 (69) | all damage |
| Soldier's | Damage rating, **melee attacks only** | 28 (69) | style set |
| Archer's | Damage rating, **missile attacks only** | 28 (69) | style set |
| Adept's | Damage rating, **spell damage only** | 28 (69) | style set |
| Dexterous | Crit Damage rating | 29 (69) | all styles; **half size** (full set worth 1.0), see numbers |
| Swift | Crit rating (crit chance) | 33 (3) | **half size**: full set +3 at T11, +6 at T25 |
| Hearty | Max Health pct | 47 (3) | full set +6% at T11, +12% at T25 |
| Wise | Healing Boost rating | 31 (69) | heals and life spells |
| Hardened | Crit Damage Resist rating | 51 (42) | |
| Reinforced | Crit Resist rating | 52 (42) | |
| Interlocking | Nether Resist rating | 53 (42) | |
| Flameproof / Acidproof / Coldproof / Lightningproof | Damage Resist rating vs **that element only** | 50 (69) x proofMult | Pick by zone: element-heavy zones make these the best choice |
| Tinker's / Crafter's | none (retail bonus only) | - | see decision 3 |

The three style sets copy the retail idea (Soldier = melee, Archer = missile, Adept = magic), so every
build has one damage set of its own plus the shared ones.

## Rules

- Only one bonus per set, but different sets stack (e.g. 3 Defender's + 2 Dexterous gives both).
- A piece belongs to one set (that's already the case: one `EquipmentSetId` per item).
- The bonus is worked out again on every equip or unequip of a set piece (`EquipItemFromSet` /
  `DequipItemFromSet`) and cached on the player. Damage maths reads the cache and never walks the gear.
- On by default only through a setting; everything off = today's behaviour.

## Where it hooks in

| Piece | Where |
|---|---|
| Work out and cache the bonuses | new `WorldObjects/Player_SetRatings.cs`, called from `Player_Spells.cs` `EquipItemFromSet` / `DequipItemFromSet` and on login |
| Damage / DR / crit / crit dmg / heal boost / crit resist / nether resist | add a `setRating` term in each getter in `Creature_Rating.cs` (players only) |
| Style-only damage (Soldier / Archer / Adept) | at the point in the damage calculation where the attack type is known (melee/missile in `DamageEvent`, spells in the spell damage path), not in `GetDamageRating()` itself, which has no attack type |
| Elemental DR (proof sets) | where the incoming damage type is known (same two paths); needs finding at build time |
| Max Health pct | same path as ZC gear line 47 (`ZoneModifiers`), and send it to the client through `ZcGearDisplay` so the character panel shows the right max health |
| Settings | `PropertyManager.cs`, live `zc_set_*` values (below) |
| Item text | appraisal block on each T11+ set piece (plain ASCII, `"\n"` line ends) |

## Settings (all live, `@modifybool` / `@modifydouble` / `@modifystring`)

| Name | Default | |
|---|---|---|
| `zc_set_ratings_enabled` | false | master switch |
| `zc_set_full_worth` | 2.0 | fullSetWorth |
| `zc_set_full_worth_overrides` | `Dexterous=1.0,Swift=1.0` | per-set fullSetWorth (owner 2026-11-30: halve Dexterous and Swift) |
| `zc_set_count_factors` | `0.25,0.5,0.75,1.0` | 2 / 3 / 4 / 5+ pieces |
| `zc_set_proof_mult` | 2.0 | elemental sets |
| `zc_set_counts_toward_gear_cap` | false | see decision 1 |

## What the player sees

On a T11+ set piece, below the usual lines:

```
Defender's Set (T14): 3 of 5 worn
  Now: +84 Damage Resist Rating
  Full set: +168 Damage Resist Rating
```

(Numbers are worked out live for the wearer; an item not worn shows "Full set" only.)

## Decisions for the owner

**All four decided 2026-11-30: the recommended option for each** (gear cap: no; size: ~10% full set;
Tinker's / Crafter's: out of the T11+ set roll; mixed tiers: lowest piece tier). Plus Dexterous and Swift at half size.

1. **Gear cap.** Does the set bonus count toward `gear_cap_dr` / `gear_cap_line` (2500)? Recommend **no**: as
   its own term it still matters to capped players; counted, it does nothing for them at T25.
2. **Size.** Is "full set = about 10% in its stat" right? Recommend start there; it's one setting.
3. **Tinker's / Crafter's.** Recommend taking them out of the T11+ set roll so they don't take drops away
   from combat sets. Other option: leave them in with their retail bonus only.
4. **Mixed tiers.** Lowest piece tier sets the bonus (recommended), or the average.

## Before it goes live

- Unit test the formula (tier scale, count factors, mixed tiers, >5 pieces).
- In game on Schneenanigans with a test character: equip/unequip 1-5 pieces, mixed sets, relog,
  check appraisal text and that the character panel max health matches.
- Balance bench against the kills/hr targets: this raises kill rates (Soldier/Archer/Adept and
  Dexterous ~10% damage on a full set), so targets need re-checking with sets on.

## Numbers from real players (2026-11-30)

Source: local DB (prod copy, newest login 2026-11-30 04:37 UTC). 69 characters logged in within 30 days
and wearing 5+ T11+ pieces (`ZcTier`): 51 at T11-T12, 13 at T13-T14, 5 at T15-T17, none at T18+.
Each character's own worn gear ratings + augs + lum augs + Enlightenment, gear sums capped at 2500. Buffs and
cantrip enchantments are not in the DB, so real ratings are a bit higher and real gains a bit lower.

Median character, gain from the proposed bonus:

| Set | Band | 2 pc | 3 pc | 4 pc | 5 pc |
|---|---|---|---|---|---|
| Soldier / Archer / Adept (damage) | T11-T12 | +3.6% | +7.3% | +10.9% | +14.6% |
| | T13-T14 | +2.6% | +5.3% | +7.9% | +10.5% |
| | T15-T17 | +2.7% | +5.4% | +8.1% | +10.8% |
| Defender's (damage taken) | T11-T12 | -3.4% | -6.6% | -9.6% | -12.4% |
| | T13-T17 | -2.9% | -5.6% | -8.2% | -10.6% |
| Proof sets (that element) | T11-T12 | -6.6% | -12.4% | -17.5% | -22.0% |
| | T13-T17 | -5.6% | -10.6% | -15.1% | -19.1% |
| Hearty (max health) | T11-T12 | +1.5% | +3.0% | +4.5% | +6.0% |
| | T15-T17 | +1.9% | +3.9% | +5.8% | +7.7% |
| Dexterous (avg damage) | T11-T12 | +5.1% | +10.3% | +15.4% | +20.6% |
| | T15-T17 | +7.4% | +14.8% | +22.3% | +29.7% |
| Swift (avg damage) | T11-T12 | +4.7% | +9.5% | +14.2% | +19.0% |
| | T15-T17 | +5.9% | +11.9% | +17.8% | +23.8% |

Dexterous and Swift assume 10% base crit, crit hit x2.5 a normal hit. With Biting Strike + Deeds (35%
crit) Dexterous goes to +24-29% and Swift drops to +11-13%.

Findings:
- Damage, Defender's, proof and Hearty land on the ~10% target. The weakest-geared T11 characters gain the
  most (up to +52% damage), because their ratings are low.
- **Dexterous and Swift come out about 2x too strong.** Crit damage rating is much lower than damage rating
  (~400-500 against ~850-1550), so the same points are worth twice as much. Swift's +6 crit chance is a
  big share of a 10-20% crit rate. **Decided (owner 2026-11-30): half size** (`fullSetWorth` 1.0 each).
  Halved, a full set gives:

  | Set | Band | 2 pc | 3 pc | 4 pc | 5 pc |
  |---|---|---|---|---|---|
  | Dexterous | T11-T12 | +2.6% | +5.1% | +7.7% | +10.3% |
  | | T13-T14 | +2.7% | +5.3% | +8.0% | +10.6% |
  | | T15-T17 | +3.7% | +7.4% | +11.1% | +14.8% |
  | Swift | T11-T12 | +2.4% | +4.7% | +7.1% | +9.5% |
  | | T13-T14 | +2.9% | +5.7% | +8.6% | +11.4% |
  | | T15-T17 | +3.0% | +5.9% | +8.9% | +11.9% |
- Day one is small: 18 of 69 would get a 2-piece bonus (about +3%) from what they already wear, and none
  more. 191 of the 241 worn retail-set pieces are already T11+, so sets do drop; the gain comes as players
  start hunting matching pieces.

Scripts: `setpull.py`, `setmodel.py`, `setextra.py` in the session scratchpad (not kept).

## Not checked yet

- How many pieces each set's dat table goes up to (assumed 5; read `SpellSetTiers` at build time and
  use its top count).
- That T11+ pieces roll from the same 17-set list as T10 (`EquipmentSetChanceT10`) and how often.
- The exact place the elemental damage type is applied for players in melee/missile and spell damage.
