# Pet endgame scaling by bond - design plan

Status: built 2026-11-30. The feature as built, its properties and the commands that turn it on are in
**section 8d**; section 9 lists the settings. Sections 1 to 8c are the design notes and research of
2026-11-29, kept as history: where they differ from 8d, 8d is right.

Owner ruling 2026-11-29: scale pets at tier 11+ by their **bond level**, per tier, not by a new stat and
not by one flat multiplier. (An earlier draft of this file proposed a separate "Tier Mastery" stat on the
character; that was dropped as redundant with bond.)

Numbers marked (measured) come from in-game pet tests on local Schneenanigans; (zone data) from the Zone
Control store; (prod copy) from the 2026-11-09 production copy.

## 1. The problem

A combat pet does less at each tier above 11: about 3 times less at tiers 12-13, 6 times less at 15, 44
times less at 25. One multiplier cannot fix that: a value that suits tier 15 makes tier 11 far too strong.

## 2. Why pets fall off

Pets are exempt from Zone Control, so nothing rescales them to a tier. A pet hit on a regular monster is
multiplied by: the tier's `monster_damage_taken_mult` x 100 / (100 + the rank's damage resist rating).
Tier 11's value divided by a tier's value is that tier's **gap**.

| Tier | Regular damage resist rating | Taken mult | Gap (zone data) | Measured |
|---|---|---|---|---|
| 11 | 0 | 0.275 | 1.0 | 1.0 |
| 12 | 104 | 0.194 | 2.9 | 3.7 |
| 13 | 230 | 0.346 | 2.6 | about 3.0 |
| 14 | 410 | 0.237 | 5.9 | about 7 |
| 15 | 791 | 0.416 | 5.9 | 5.9 |
| 16 | 1,176 | 0.717 | 4.9 | not measured |
| 17 | 1,680 | 0.883 | 5.5 | about 6.3 |
| 18 | 2,701 | 0.813 | 9.5 | not measured |
| 19 | 3,622 | 0.817 | 12.5 | not measured |
| 20 | 4,809 | 1.338 | 10.1 | about 11.8 |
| 21 | 7,028 | 1.229 | 16.0 | not measured |
| 22 | 9,045 | 1.348 | 18.7 | not measured |
| 23 | 11,442 | 1.296 | 24.5 | 27 |
| 24 | 14,374 | 1.953 | 20.4 | not measured |
| 25 | 19,182 | 1.202 | 44.1 | about 49 |

Leaders have twice the regular's resist at every tier, so they always take about half.

## 3. The design

Each tier has a "bond needed for full strength". A pet's bond divided by that number is the share of the
tier's gap it closes.

```text
share closed = min(1, bond level / bond needed for tier N)
pet damage on a tier-N zone monster
    = today's damage
    x pet_combat_endgame_damage_dealt_multiplier     (global value, 10)
    x gap(N) ^ share closed                          (new)
```

- Applies only to zone monsters at tier 12 and above. Tier 11 and everything below are untouched.
- The gap is computed from the Zone Control store, so retuning a tier moves the pets with it.
- No new stat, item or currency. Bond stays on the essence.

### Proposed thresholds

Tier 12 at 650 (today's typical active pet), then +61.5 bond per tier, ending at 1,450 for tier 25. The
ceiling is forced by section 5.

| Tier | Gap | Bond needed | Bond 354 (Reawakener's) | Bond 647 (typical) | Bond 1,100 (top tenth) | Bond 1,184 (highest) |
|---|---|---|---|---|---|---|
| 12 | 2.9x | 650 | 1.8x | 2.9x | 2.9x | 2.9x |
| 15 | 5.9x | 835 | 2.1x | 4.0x | 5.9x | 5.9x |
| 20 | 10.1x | 1,142 | 2.1x | 3.7x | 9.3x | 10.1x |
| 25 | 44.1x | 1,450 | 2.5x | 5.4x | 17.7x | 22.0x |

Full list: 12: 650, 13: 712, 14: 773, 15: 835, 16: 896, 17: 958, 18: 1,019, 19: 1,081, 20: 1,142,
21: 1,204, 22: 1,265, 23: 1,327, 24: 1,388, 25: 1,450.

## 4. Check 1: how fast bond grows at tier 11+ (done 2026-11-29)

Bond XP per kill = the monster's kill XP x the pet's share of the damage x 0.5
(`pet_bond_xp_multiplier`) x the owner's kill XP bonuses.

- **Kill XP is flat across endgame.** Every zone monster from tier 11 to 25 pays 500 million (leaders 1
  billion). Tier 10 monsters average about 400 million (prod copy). So a tier 15 kill is worth no more
  bond than a tier 10 kill.
- **The pet's share is what collapses.** At tier 10 a pet can do all of the damage. At tier 11 a typical
  pet does about 3 percent, at tier 15 under 1 percent (measured, at a global value of 10).
- **Result: bond grows 30 to 200 times slower at tier 11+ than at tier 10.** The earlier claim that bond
  stalls at endgame is confirmed.
- **Bond XP doubles every 49 levels.** Bond 647 is 4.6e13 XP, 835 is 14 times that, 1,142 is 1,100 times
  that, 1,450 is about 80,000 times that.
- **Owners earn bond at very different speeds.** Kill XP bonuses include enlightenment (+10 percent per
  level; pet owners' median is 150, top tenth 325) and quest count. Two owners hunting side by side can
  differ by 10 times or more.

So with today's rules the thresholds above are reachable only by farming tier 10, and the upper ones are
out of reach for almost everyone. To make bond something players farm at endgame, bond XP needs two
changes that apply to tier 11+ zone kills only (owner decision, section 7):

1. **A floor on the pet's share.** When the pet fought, it counts as at least 25 percent of the kill.
2. **A tier step.** Bond XP x 2.4 for each tier above 11. One threshold step (61.5 bond) is 2.4 times the
   XP of the one before, so with this step each tier takes about the same hunting time as the last.

## 5. Check 2: how high bond can go (done 2026-11-29)

- `pet_bond_level_cap` is 5,000 on production.
- The bond XP **total** passes the largest value its field can hold between bond 1,500 and 1,600. Above
  about 1,510 the stored total goes wrong (it is used for display and leaderboards).
- Levelling itself keeps working until about bond 1,800, where the XP for one level no longer fits.
- **Recommendation: set `pet_bond_level_cap` to 1,500** before anyone gets near it, and keep the tier 25
  threshold at or below 1,450. This is an existing problem, independent of this design.

## 6. What changing bond's earn rate does elsewhere

Bond is not tier-specific, so bond earned at endgame also counts in lower zones. Now measured in code:

- Bond gives the pet +1 damage rating per 3 levels. Bond 647 is +215 (3.15x damage), bond 1,450 is +483
  (5.83x). Going from today's typical pet to the ceiling is **1.85x pet damage everywhere**, tier 11 and
  below included.
- Bond also gives +5 health per level and physical mitigation.
- Bond gates potency: active potency is at most half of bond, so bond 1,450 unlocks 725.

The curve limits this: each doubling of lifetime bond XP adds 49 levels, about +5 percent damage.

## 7. Decisions for the owner

1. **How bond is earned at tier 11+.** Recommended: the share floor and the tier step in section 4.
   Alternative: leave bond earning alone, so endgame pet strength is bought with tier 10 farming.
2. **The thresholds.** Proposed 650 at tier 12 to 1,450 at tier 25. Lower numbers hand more of the gap to
   today's pets on day one; higher numbers leave more to earn.
3. **Cap bond at 1,500.** Recommended regardless.
4. **The global value.** At 10 the strongest pets reach about 30 percent of a player on tier 11 and on
   any tier where their bond closes the whole gap. 7 puts that at about 21 percent.
5. **Even out bond speed between owners?** Optional: bond XP at tier 11+ could ignore enlightenment and
   quest bonuses so every owner earns at the same rate.

## 8. Not known yet

- Hours per tier. They depend on the owner's kill XP bonuses, which I have not surveyed (quest counts and
  XP gear). Needed before the share floor and tier step can be given final values.
- Pet survival. The pet died in about 3 seconds, twice, when monsters targeted it. Untested with a real
  owner tanking.
- Tiers 16, 18, 19, 21, 22 and 24 were never measured; their gaps are computed only. Tier 12 measured
  3.7 against 2.9 computed.

## 8a. Second research pass (2026-11-29, prod copy of 2026-11-09)

### Who is at endgame

97 characters own a tier gem. Nobody is above tier 15.

| Highest tier gem | Characters | Of those, active pet owners | Their median bond | Their highest bond | Their median XP bonus |
|---|---|---|---|---|---|
| 11 | 59 | 27 | 744 | 1,177 | x475 |
| 12 | 9 | 8 | 960 | 1,156 | x967 |
| 13 | 9 | 8 | 949 | 1,121 | x992 |
| 14 | 9 | 3 | 1,097 | 1,184 | x1,262 |
| 15 | 11 | 4 | 1,053 | 1,118 | x1,077 |

(50 more active pet owners have no tier gem: median bond 488, median XP bonus x116.)

Finding: **owners already at tiers 12-15 sit at bond 950-1,100, whatever their tier.** Bond was earned at
tier 10, so it does not track tier. The thresholds proposed in section 3 (650 to 835 for tiers 12-15)
would hand every one of them the whole gap on day one, with nothing left to farm.

### How fast owners earn bond

Kill XP bonus = quest count x enlightenment x XP augs. Across 100 active pet owners:

| | Lowest tenth | Median | Top tenth | Highest |
|---|---|---|---|---|
| XP bonus | x31 | x367 | x1,095 | x1,434 |
| Enlightenment | 32 | 150 | 325 | 325 |
| Account quests | 1,133 | 3,928 | 6,631 | 7,584 |

A top-tenth owner earns bond 35 times faster than a bottom-tenth owner on the same kills. Among owners
already at tier 12+ the spread is narrow (about x1,000 to x1,260).

Hours of hunting where the pet does all the damage (400 kills an hour at 500 million XP), for an owner at
x1,000:

| Bond | Total hours |
|---|---|
| 960 | 39 |
| 1,100 | 280 |
| 1,184 | 920 |
| 1,450 | about 39,000 |

At tier 11+ today the pet does 1-30 percent of the damage, so multiply by 3 to 100.

### What this does to the thresholds

There are only about 400 usable bond levels between where endgame owners are (about 1,000) and where the
bond XP field breaks (about 1,500), and they have to cover 14 tiers.

- **Option A, no extra code:** tier 12 at 1,000, +34.6 per tier, tier 25 at 1,450. Today's tier 12-15
  owners get 86-100 percent of the gap at once. It rewards existing bond; the farm is for tier 11 owners
  and for tiers nobody has reached yet.
- **Option B, needs the bond XP field fixed first:** tier 12 at 1,000, +100 per tier, tier 25 at 2,300.
  A tier 15 owner at bond 1,053 would have 81 percent of that tier's gap and 247 levels to earn.

Either way bond XP at tier 11+ has to be raised, or nothing above bond 1,200 is reachable. For Option A,
making one tier's step take about 20 hours for an owner at x1,000 needs the pet credited with the whole
kill and bond XP x2.2 at tier 12, growing x1.63 per tier (about x750 at tier 24). Option B needs x4.1 per
tier.

### Still not done

The in-game pet survival test (owner fighting, monsters attacking) was not run: the local server was
stopped and held by another session for a tree switch at the time.

## 8b. Pet survival test in game (2026-11-29, local server)

Owner +Admin Test One (tier 13 dual wield "max" preset, gear worn), attackable and attacking the nearest monster. Pet:
Galvanic Knight Essence, bond 1,100, potency 150, summon augs 2,000 (the "top tenth" build). Multiplier 10. Monsters
hostile, one camp of 4-5 per run. A dead pet was summoned again as soon as the 45 s cooldown allowed.

| Tier | Run length | Pet deaths | Seconds alive before each death | Pet alive at the end for | Biggest spell on pet | Biggest melee hit on pet |
|---|---|---|---|---|---|---|
| 11 | 90 s | 1 | 29 | 14 s | about 1,200 | 2 |
| 11 | 150 s | 1 | 3 | 95 s | 4,594 | 0 |
| 13 | 120 s | 0 | - | 120 s | 2,886 | 22 |
| 15 | 43 s (owner died) | 1 | 17 | - | 8,082 | 38 |
| 15 | 150 s (owner unkillable) | 1 | 21 | 83 s | 2,308 | 84 |

What it shows:

- **Melee and missile hits do nothing to the pet** (1 to 84 per hit at tiers 11-15). Physical mitigation works.
- **Spells are the only thing that kills it.** One spell does 700 to 8,000; the same spell type did 19 to the owner at
  tier 11. `pet_combat_summon_aug_spell_mitigation_enabled` is off, and the pet has no Zone Control protection.
- **The pet usually dies once, in the first 3-30 seconds of a pull, then survives after the re-summon.** With the 45 s
  death cooldown that is roughly 50-65 pct uptime in these runs.
- In the 150 s tier 11 run the pet did 2.27M damage and the owner 5.9M (chat totals; the scripted owner attacks slower
  than a real player, so a real owner's share is higher and the pet's lower than 28 pct).

Limits: five runs, one pet build, one camp per tier; tier 12, 14 and 16+ not run. The tier 13 owner was too weak for
tier 15 (died in 43 s), so the second tier 15 run used an unkillable owner.

Consequence for the design: bond scaling raises pet damage only. If pets keep dying to one spell at higher tiers, a
farmed damage bonus is wasted while the pet is dead. Spell survival needs its own answer (turn on spell mitigation, or
scale pet spell protection with the same bond rule). That is a separate owner decision, not part of this plan yet.

## 8c. Pet damage numbers by tier, bond and summon augs (2026-11-29)

Formula for a normal (non-crit) pet hit before the monster's protection, read from code and checked against 1,372
logged hits from four builds (matches within 0.4 to 3.9 pct, always slightly low):

    hit = (roll + inherited melee augs) x attribute mod x rating mod
    roll          = between 25 pct and 100 pct of [1,300 x (1 + 0.02 x active potency) + item-aug bonus (76-105)]
    melee augs    = min(summon augs, owner melee augs), added flat
    attribute mod = 1 + (210 + 1.75 x summon augs - 55) x 0.011      (1.75 = pet_combat_summon_aug_benefit_multiplier)
    rating mod    = 1 + R/100, R = 0.9 x (essence GearDamage + 10 x damage mutations + 5 + (bond - 15)/3)

| Summon augs | 0 | 500 | 1,000 | 2,000 | 3,000 | 4,000 |
|---|---|---|---|---|---|---|
| Attribute mod | x2.7 | x12.3 | x22.0 | x41.2 | x60.5 | x79.7 |

| Bond | 650 | 950 | 1,100 | 1,300 | 1,450 |
|---|---|---|---|---|---|
| Damage rating R (gear 20, no mutations) | 212 | 302 | 347 | 408 | 453 |
| Rating mod | x3.12 | x4.02 | x4.47 | x5.08 | x5.53 |

Damage per second on a regular monster, matched weakness, multiplier 10, potency 75, today's rules. Anchored to one
measured pet (590 per second at tier 11 at multiplier 1) and the tier gaps in section 2. Summon augs 1,000 gives 0.40x
these numbers and 3,000 gives 1.83x.

| Tier | Bond 650 | Bond 950 | Bond 1,100 | Bond 1,300 | Bond 1,450 |
|---|---|---|---|---|---|
| 11 | 18,291 | 23,567 | 26,205 | 29,781 | 32,419 |
| 12 | 6,307 | 8,127 | 9,036 | 10,269 | 11,179 |
| 13 | 7,035 | 9,064 | 10,079 | 11,454 | 12,469 |
| 14 | 3,100 | 3,994 | 4,442 | 5,048 | 5,495 |
| 15 | 3,100 | 3,994 | 4,442 | 5,048 | 5,495 |
| 16 | 3,733 | 4,810 | 5,348 | 6,078 | 6,616 |
| 17 | 3,326 | 4,285 | 4,765 | 5,415 | 5,894 |
| 18 | 1,925 | 2,481 | 2,758 | 3,135 | 3,413 |
| 19 | 1,463 | 1,885 | 2,096 | 2,382 | 2,594 |
| 20 | 1,811 | 2,333 | 2,595 | 2,949 | 3,210 |
| 21 | 1,143 | 1,473 | 1,638 | 1,861 | 2,026 |
| 22 | 978 | 1,260 | 1,401 | 1,593 | 1,734 |
| 23 | 747 | 962 | 1,070 | 1,216 | 1,323 |
| 24 | 897 | 1,155 | 1,285 | 1,460 | 1,589 |
| 25 | 415 | 534 | 594 | 675 | 735 |

Same pets under bond scaling, Option A (tier 12 needs bond 1,000, +34.6 per tier), summon augs 2,000:

| Tier | Bond needed | Bond 650 | Bond 950 | Bond 1,100 | Bond 1,300 | Bond 1,450 |
|---|---|---|---|---|---|---|
| 11 | - | 18,291 | 23,567 | 26,205 | 29,781 | 32,419 |
| 12 | 1,000 | 12,601 | 22,345 | 26,205 | 29,781 | 32,419 |
| 13 | 1,035 | 12,822 | 21,796 | 26,205 | 29,781 | 32,419 |
| 14 | 1,069 | 9,120 | 19,336 | 26,205 | 29,781 | 32,419 |
| 15 | 1,104 | 8,817 | 18,403 | 26,045 | 29,781 | 32,419 |
| 16 | 1,138 | 9,250 | 18,117 | 24,837 | 29,781 | 32,419 |
| 17 | 1,173 | 8,553 | 17,043 | 23,567 | 29,781 | 32,419 |
| 18 | 1,208 | 6,468 | 14,579 | 21,442 | 29,781 | 32,419 |
| 19 | 1,242 | 5,487 | 13,010 | 19,625 | 29,781 | 32,419 |
| 20 | 1,277 | 5,878 | 13,039 | 19,025 | 29,781 | 32,419 |
| 21 | 1,311 | 4,518 | 10,977 | 16,760 | 29,072 | 32,419 |
| 22 | 1,346 | 4,023 | 9,957 | 15,344 | 26,945 | 32,419 |
| 23 | 1,381 | 3,366 | 8,690 | 13,679 | 24,708 | 32,419 |
| 24 | 1,415 | 3,582 | 8,746 | 13,387 | 23,299 | 32,419 |
| 25 | 1,450 | 2,265 | 6,389 | 10,510 | 20,139 | 32,419 |

Potency at bond 1,100, augs 2,000, tier 11: 0 -> 18,399; 75 -> 26,205; 150 -> 34,011; 300 -> 49,624; 550 -> 75,645.

For scale: a player at 400 kills an hour on a 1M-health monster does about 115,000 per second.

Limits: the per-second figures rest on one measured pet; the formula predicts the "top tenth" build at 6.1x that pet
and the typical build at 0.81x, where single in-game runs gave 4.7x and 0.64x (the strongest build matched at 7.5x).
Tier gaps for 16, 18, 19, 21, 22 and 24 are computed, not measured. Crits (lower than normal hits) are inside the
anchor, not modelled separately.

## 8d. Built 2026-11-30 (branch feature/pet-bond-tier-scaling)

Owner ruling 2026-11-30: bond scaling plus global multiplier 5. Built as Option A numbers, every number a live
property, off by default. Not built: any change to how bond is earned at tier 11+, spell survival, a potency ceiling.

    pet hit on a zone monster above tier 11 = normal hit x pet_combat_endgame_damage_dealt_multiplier
                                              x gap ^ min(1, bond / bond needed for the tier)
    gap         = how much less the pet does to this monster than to a tier 11 monster of the same rank, read live
                  from Zone Control (monster_damage_taken_mult and damage_resist_rating), refreshed every 15 s
    bond needed = pet_bond_tier_scaling_bond_first_tier + pet_bond_tier_scaling_bond_per_tier x (tier - first tier)

| Property | Default | Meaning |
|---|---|---|
| pet_bond_tier_scaling_enabled | false | master switch (also needs pet_bond_enabled) |
| pet_bond_tier_scaling_first_tier | 12 | first tier scaled |
| pet_bond_tier_scaling_bond_first_tier | 1000 | bond that closes the whole gap at the first tier |
| pet_bond_tier_scaling_bond_per_tier | 34.6 | extra bond needed per tier above it |
| pet_bond_tier_scaling_max_gap | 100 | upper limit on the multiplier |

To turn on (all read on every hit, no restart, no resummon):

    /modifydouble pet_combat_endgame_damage_dealt_multiplier 5
    /modifybool pet_bond_tier_scaling_enabled true

To turn off: `/modifybool pet_bond_tier_scaling_enabled false`. With `pet_combat_outgoing_damage_event_debug_log` on,
each pet hit logs `bondTierMult=`. Unit tests: PetBondTierScalingTests.

Tested in game 2026-11-30 (local server, test merge test/armour-petbond, multiplier 5, regular monsters):

| Pet bond | Tier | Multiplier expected | Multiplier logged |
|---|---|---|---|
| 1,100 | 11 | 1.00 | 1.00 |
| 1,100 | 12 | 2.90 | 2.90 |
| 1,100 | 13 | 2.62 | 2.62 |
| 1,100 | 15 | 5.85 | 5.86 |
| 500 | 12 | 1.70 | 1.70 |
| 500 | 15 | 2.23 | 2.23 |

At bond 1,100 a tier 12 hit keeps the same share of its damage as a tier 11 hit (0.00491 of the pre-protection hit on
the same species). A bond change counts on the next hit, without a resummon. Leaders and bosses were not measured.

## 9. Settings

The settings that exist are the five in section 8d (`pet_bond_tier_scaling_enabled`, `_first_tier`,
`_bond_first_tier` 1000, `_bond_per_tier` 34.6, `_max_gap`). Earlier drafts of this plan proposed others that were
NOT built and are not valid keys: `pet_bond_tier_scaling_bond_t12`, `pet_bond_tier_scaling_gap_overrides`,
`pet_bond_xp_endgame_min_share` and `pet_bond_xp_endgame_tier_step`. The two bond XP settings belong to the open
question of how bond is earned at tier 11+ (section 7), which is still undecided.

## 10. Order of work (as planned; steps 1-5 are done for tiers 11-15, see 8a-8d)

1. Owner answers section 7.
2. Survey owners' kill XP bonuses and set the hours per tier.
3. Measuring pass, no code: pet damage on every tier 11-25, and a real owner-plus-pet camp run.
4. Build behind the switch, with unit tests for the math.
5. In-game check on Schneenanigans at bond 354, 647 and 1,184 on tiers 12, 15, 20 and 25.
6. Release with the switch off.
