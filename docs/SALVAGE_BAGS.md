# Salvage Bags

Consumables a player uses on a tier 11+ Zone Control item to change its properties. Created 2026-10-02 as "Gear Essences";
renamed to Salvage Bags 2026-10-04 (owner). The code keeps the original names (`GearEssences`, `EssenceKind`, the
`GearEssence*` properties); everything a player or admin sees says "bag".
Code: `Source/ACE.Server/Entity/GearEssences.cs`. Weenies: `Database/Updates/World/2026-10-02-00-Salvage-Bags.sql`.
The 2026-11-26 follow-up (Second Thoughts, Tempering, Madness) and the four new bags need database updates that are not in
this repository. As with other ILT content, the ILT admins keep the two finished SQL scripts with their own world content
and run them for the release; nobody has to write them, and a server that isn't ILT's needs neither:
- **World script** (`ace_world`, run any time, safe to re-run): adds the four new bag weenies (78780320, 78780321,
  78780322, 78780325) and sets the new Use text (PropertyString 14) on Second Thoughts (78780312), Tempering (78780313) and
  Madness (78780318). Only bags that drop after it read the new text.
- **Shard script** (`ace_shard`, run with the server stopped): sets the same Use text on those three kinds of bags that
  players already hold, since each bag keeps its own copy of the text from when it dropped. It shows a count of affected
  bags first, updates them in one transaction, and checks afterwards that no old text is left. An online player's bags
  are saved from memory, so with the server running they would write the old text back.

The world script is **required** for the four new bags: without their weenies, a drop weight set for one of them
(`bag_weight_genesis` / `_augmentation` / `_alteration` / `_reforging`, 0 by default) only logs a warning and drops no bag.
The Use text updates are wording only: skipping them (the world script's text for Second Thoughts, Tempering and Madness,
or the shard script) leaves the old description, while the behaviour and the confirm prompts are code and right either way.

The 2026-11-28 change (weapon crafting v2, below) adds one more bag, the Bag of Sundering (78780326). Its weenie is added
by the ILT admins the same way (a clone of the Bag of Memory); without it `bag_weight_sundering` only logs a warning.

**Rolling out weapon crafting v2:**
- From the moment the build runs, no common bag gives an armor rend or a Chase line any more (a Slayer never came from
  one), and no BAG gives an armor rend until the 78780326 weenie exists and `bag_weight_sundering` is above 0. Drops and
  the forge are unchanged.
- Banes are live at 1 in 3 from the first start: `bag_bane_chance` is a new setting, so it can only be changed once the
  build is running. `/zonecontrol default 11 set bag_bane_chance 0` right after the start launches without banes. Only
  the tier Default is read (the T11 Default is the anchor every tier reads); a value on a zone row does nothing. A bag
  used before the command runs can still add a bane, and setting 0 later does not take banes off: run it before players
  are let in.
- Check `weapon_imbue_chance` is 1 on the T11+ Defaults (`/zonecontrol default 11 show`): a bag puts a missing Rending
  back only on a tier whose Default has it at 1 or more. Below 1, a weapon that lost its Rending to an old Emptiness,
  Forgetfulness, Exchange or Reforging can not get one from a bag.
- The Use text (PropertyString 14) of Forgetfulness, Memory, Emptiness, Exchange, Genesis, Augmentation, Alteration and
  Reforging describes the old rules until the admins refresh it (world script for new drops, shard script for bags
  players hold, as for the 2026-11-26 release). Wording only: the confirm prompts are code and are right either way.
- Retiring Shield Cleaving (it only works against a target holding a shield, and no T11+ monster does):
  `weapon_shield_cleave_chance 0` stops drops and bags adding it; the common bags can still remove it.

| WCID | Name | What it does |
|------|------|--------------|
| 78780310 | Bag of Forgetfulness | Removes one random property a bag can change (never the last one; never a key property) |
| 78780311 | Bag of Memory | Adds one random property (on a weapon: a filler, or a bane `bag_bane_chance` of the time; never a key property) |
| 78780312 | Bag of Second Thoughts | Rerolls the item's **lowest** property within its range at the tier's normal odds (can go up or down; 2026-11-26) |
| 78780313 | Bag of Tempering | Moves a weapon's Weapon Grade **one sub-grade**: 60% up, 30% no change, 10% down (2026-11-26). Never above the configured top (`bag_tempering_max_subgrade`, A+ by default), never reaches S; an S weapon or one at the top is refused |
| 78780314 | Bag of Fortune | Rerolls one random property; if the new roll is no better the property stays as it was (the bag is still used up), and the value never goes down |
| 78780315 | Bag of Rebirth | Rerolls every property (a locked one stays) |
| 78780316 | Bag of Locking | Locks one random property; other bags skip it. One lock per item; another Bag of Locking moves it |
| 78780317 | Bag of Vengeance | Sets a weapon's Slayer to the monster type that dropped the bag (named for it, e.g. "Bag of Vengeance (Olthoi)"). An existing Slayer keeps its strength; a weapon without one gains one if under its cap. The only bag that gives a Slayer |
| 78780318 | Bag of Madness | 30% nothing; 30% one random property SET past its max (+10-25% of its range); 30% every property SHIFTED -15..+15% of its range from where it is (may pass max); 10% one random property removed. Only the Madness list, never a locked property. The item becomes Tainted every time: no bag works on it again (2026-11-26) |
| 78780319 | Bag of Transmutation | Changes a weapon's damage type to a random NEW one of the eight (Nether, Fire, Frost, Lightning, Acid, Slashing, Piercing, Bludgeoning); its rending, Cast on Strike spells, tint and a leading type word in its name follow so they keep matching |
| 78780323 | Bag of Emptiness | Removes every property a bag can change (a locked one and the key properties stay) |
| 78780324 | Bag of Exchange | Removes one random property a bag can change and adds a different one |
| 78780320 | Bag of Genesis | Adds one random property to an item with **no** properties a bag can change (Path of Exile's transmute) |
| 78780321 | Bag of Augmentation | Adds one random property to an item with **exactly one** property a bag can change |
| 78780322 | Bag of Alteration | On an item with **one or two** properties a bag can change: removes them and adds **one** new random property (a locked property, the key properties and built-ins such as Reinforced or Split Arrows stay) |
| 78780325 | Bag of Reforging | Replaces **every** property a bag can change with a new random one, keeping the count where it can (a locked property and the key properties stay; Path of Exile's chaos) |
| 78780326 | Bag of Sundering | Adds a weapon's armor rend: Armor Rend on a melee weapon or a launcher, Spell Armor Rend on a caster. The only bag that gives one (2026-11-28) |

78780327-78780329 are free. 320-322 and 325 held retired single-type bags that were never live; the crafting-step bags took
them on 2026-11-26 (their weenies are added by the admins in the world database, cloned from the Bag of Memory, like
other ILT content; not kept in the repo).

## Roles: key properties, fillers, banes (owner 2026-11-28, weapon crafting v2)

A weapon is worth using for three properties: its element Rending, a Slayer for the right species, and its armor rend. A
bag that adds "a random property" used to land the last missing one of those for certain (Memory and Exchange 100% when
it was the only card left, Reforging 50-65%), so a nearly finished drop could be completed with one common bag. Every
weapon property now has a role, and a bag only touches a property whose role allows it:

| Role | Weapon properties | What bags may do |
|---|---|---|
| **Key** | Rending, Slayer, Armor Rend, Spell Armor Rend | Only a drop or the property's own bag puts one on: Vengeance (Slayer), Sundering (the armor rends); Transmutation moves the Rending's element. No other bag adds or removes one. Two exceptions: a Bag of Madness keeps its gamble (it can still remove a Slayer or a Rending), and a weapon that has no Rending gets one from any adding bag - only on a tier where every weapon drops with one (`weapon_imbue_chance` 1 or more), so that prints nothing; never on a thrown weapon |
| **Filler** | Biting Strike, Crushing Blow, Shield Cleaving; the bag-only traits Scholar, Fortunate, Chronicler | The common bags add, remove and replace them |
| **Bane** | the traits Impoverished, Unlucky, Feeble, Vulnerable | A bag's add on a weapon lands one `bag_bane_chance` of the time (1 in 3). The common bags remove them. Never on a drop |
| **Fixed** | Cast on Strike (Arc, Ring), Cleave, Split Arrows | Never touched; they only count toward the tier's limit, also while the card is switched off in Zone Control |

- **An allowlist.** The role is a required field on the card's definition (`ZoneStatResolver.WeaponSpecial.Role`): a new
  card does not compile without one, and the bag code only sees a card through its role, so a card nobody classified is
  never touched. `GearEssencesCraftingV2Tests` pins every card's role, and that everything the property count counts is
  classified (`GearEssences.FixedWeaponProperties` for Cast on Strike, Cleave and Split Arrows).
- **Armor and jewelry.** The Chase lines (Crit Chance, Max Health Pct, Life on Hit, Cast on Strike) are that side's key
  properties: no common bag adds or removes one (before, a bag could remove one, and a weighted pick could land one at
  its tiny chance). They only drop. The value bags still reroll them, a Bag of Locking can lock them. There are no banes
  on armor: the trash lines (Spell Duration, Armor Level) already play that part.
- **The weapon traits** (`WeaponTraits`, stored as flags in `PropertyInt.ZcWeaponTraits`, never in the record) have no
  grade: a trait is on the weapon or not, and what it does is one Zone Control number. They work only while the weapon
  is wielded and its Zone power is on (the zone lock turns them off with the cards). With two weapons wielded a trait
  counts once, the larger value.

  | Trait | Role | While wielded | Stat (unset) |
  |---|---|---|---|
  | Scholar | filler | + the kill XP its wielder receives | `bag_trait_scholar_xp` (0.05) |
  | Fortunate | filler | + chance that a kill drops a Salvage Bag | `bag_trait_fortunate_bags` (0.10) |
  | Chronicler | filler | the weapon counts the kills its wielder makes; the appraisal shows "N slain" | - |
  | Impoverished | bane | - the kill XP its wielder receives | `bag_trait_impoverished_xp` (0.10) |
  | Unlucky | bane | - Salvage Bag drop chance | `bag_trait_unlucky_bags` (0.05) |
  | Feeble | bane | - health damage of what that weapon does | `bag_trait_feeble_damage` (0.03) |
  | Vulnerable | bane | + health damage its wielder takes | `bag_trait_vulnerable_damage` (0.03) |

  Exactly what each covers:
  - **Scholar / Impoverished:** per RECIPIENT, on the kill XP a player actually receives - their own kill, or their
    share of a fellowship or Zone Share kill (`Player.GrantXP`, `Fellowship.ShareXpAmong`). So one player's bane never
    taxes the fellows, and a fellow's own trait counts on shared XP. Never quest XP (no swapping a weapon in for a
    turn-in), never luminance, never a pet's bond XP. `/bonus` shows the multiplier.
  - **Fortunate / Unlucky and Chronicler:** the kill is the TOP DAMAGER's, as for every other kill credit (a pet's kill
    counts for its owner), read at the kill (`Creature.Die`): a weapon swapped in before the corpse appears changes
    nothing. The bag roll's log line then ends ` x 1.1 (weapon traits)`.
  - **Feeble / Vulnerable:** melee and missile hits (`DamageEvent`), spell projectiles - bolts, streaks, arcs, a weapon's
    Cast on Strike arc (`SpellProjectile`) - and rings, a Ring Cast on Strike included
    (`Player.ApplyRingSpellAreaDamage`). Feeble is the weapon the hit was made with; an Explosive Arrow ring carries its
    arrow's. NOT covered, on purpose: damage over time, the direct life spells (Harm, Drain: no projectile, their own
    damage paths), and stamina or mana drains. `/debugdamage` shows `WeaponTraitDealtMod` / `WeaponTraitTakenMod` on a
    melee or missile hit.

  The appraisal lists them in Property Details (`- Scholar: +5% kill XP`, `- Bane, Feeble: -3% damage dealt`). The sizes
  are read live from the weapon's tier Default (kept for up to 10 seconds), so a change re-rates weapons players already
  have. The plugin loot feed sends them as property 58905 (the flags) and 58906 (Chronicler's count).
- **A bag's add on a weapon** (`WeaponAddPool`): first the bane roll (`bag_bane_chance`, each bane the weapon does not
  have equally likely); otherwise a filler by weight - the cards by their loot chance (`weapon_bite_chance` ...), the
  bag-only traits by `bag_filler_weight_scholar` / `_fortunate` / `_chronicler` (0.18 unset, held to 0..1000). A card with
  no chance set, or switched off, is never added; the bag-only traits need no card chance. A bane is never the only
  thing a bag can give: a weapon with every filler is refused.
- **The bag-only fillers and the banes never drop,** so drop odds are unchanged.
- **Reroll bags** (Second Thoughts, Fortune, Rebirth) never pick a trait: it has no value to reroll. A Bag of Locking
  can lock a filler trait, never a bane.
- **A Bag of Madness** never touches a trait and Taints the item, so a bane on it then stays for good: its prompt says
  so when the weapon carries one.
- **The forge** is outside all of this, as before: it decides for itself which properties a forged item ends with, so it
  still moves a Slayer or an Armor Rend from one weapon to another. It never draws, moves or counts a weapon trait: the
  forged item is a copy of the main one and keeps the main's traits, the other item's are lost with it, and only the
  main's traits use up room under the tier's limit (`ForgeProperties.TraitSlots`). The count the forge draws is of the
  properties it can draw; the main's traits ride on top of it.

**The crafting steps (owner 2026-11-26).** Building an item from nothing used to take a Bag of Emptiness and then a stack of
Memory. The four steps give the cheap early moves: Emptiness, then Genesis (0 -> 1), Alteration until the line you want,
Augmentation (1 -> 2), then Memory for the third and beyond; Reforging reworks a full item in one go.
- **The counts** (2026-11-28, `StepCount`) are of the properties a bag can change, locked or not: on a weapon its fillers
  and banes, on armor and jewelry its lines other than the Chase ones. NOT the appraisal's "Properties: N of cap": that
  also counts the key cards, Cast on Strike, Cleave and Reinforced, and every weapon keeps its Rending, so by it Genesis
  could never be used on a weapon. A wiped piece that keeps Reinforced or a Chase line counts 0 and takes Genesis.
  Biting Strike and Crushing Blow under a Bandit Hilt do not count either: no bag may ever remove them. (So on a hilted
  weapon a Genesis or Augmentation whose add lands one of the two does not move the count, and the same bag works
  again. Accepted: at most two extra adds, and the tier's limit still applies.)
- Every add goes through Memory's planner: never a property the item has, never a key property, no rend next to the
  player's own imbue, the slot rules and the tier cap, each line's own loot chance.
- Alteration and Reforging remove what a bag may remove (`RemovableUnits`: the unlocked changeable properties). Reforging
  then plans the same number of adds; Alteration plans exactly one (`ReplacementCount`; an item with two loses the
  second, owner 2026-11-26). The adds are planned one at a time, each seeing the removals and the adds before it
  (`PlanReplacements`): a removed property may come back.
- **Never more adds than a bag has properties to give** (2026-11-28): the number of adds is also held to the different
  properties left to add (a weapon's fillers, an armor piece's lines), decided from the item before any roll. So
  Reforging a weapon with more changeable slots than fillers ends with fewer, and the prompt says so; with nothing to
  add the bag refuses and is kept.
- Review fixes (2026-11-26, after a lab test on DESKTOP2):
  - **No forced Chase line.** Superseded on 2026-11-28: a Chase line is never a candidate at all (see Roles), so a bag
    with only Chase lines left to add has nothing to add and refuses.
  - **Never past the cap.** Reforging on an item above its tier's cap brings it down to the cap (`ReplacementCount`).
  - **The confirm text states the result** for this item (how many go, how many it ends with), says what stays, warns
    that a weapon's new property may be a bane (with the live chance), and warns when tinkered lines are replaced.
  - **The item must be unchanged since the prompt opened** (`PromptState`, every bag), or the bag refuses. For Alteration
    and Reforging that includes how many properties go and come, so a tier-cap change under an open prompt is caught.
  - **No replace with a rend bit outside the first imbue slot,** as Transmutation already checks. Moot since
    2026-11-28: a Rending and an Armor Rend are key cards, so a replacing bag never removes one.
  - **A retail or crafted proc keeps the proc slot taken** when a Cast on Strike line is replaced. Moot since
    2026-11-28: Cast on Strike is a Chase line, so no bag replaces or adds one.

**Look:** the retail Salvage Bag icon (0x0600102C) and ground model (0x02000181), a retail material picture as the overlay
(each bag its own: Smoky Quartz, Moonstone, Opal, Steel, Gold, Fire Opal, Iron, Bloodstone, Black Opal, Pyreal, White Quartz,
Silver; the later five - White Sapphire, Emerald, Aquamarine, Ruby, and Sunstone for Sundering - come with the admins'
weenies), and a green S badge as the underlay (0x06001DAE), which shows in the bag's see-through top-left corner, so a bag
never reads as real salvage. The client receives exactly three icon layers (icon, overlay, underlay); a second overlay
(PropertyDataId 51) is never sent, so it cannot be used. No client DAT changes.

## What counts as a property

- **Armor, shields, jewelry, clothing, cloaks:** the Zone Control modifier lines (the "Modifiers:" block).
- **Weapons:** the graded cards - Biting Strike, Crushing Blow, Rending (with its Rend Power), Armor Rend,
  Shield Cleaving, Slayer and Spell Armor Rend (casters only) - and the weapon traits a bag put on (Scholar, Fortunate,
  Chronicler; the banes Impoverished, Unlucky, Feeble, Vulnerable). What a bag may do with each is its role (above).
  Cast on Strike, Cleave and Split Arrow are not touched (Transmutation does re-pick the Cast on Strike spells to the
  new type).

## Rules

- **Protected, never touched:** Damage Resist, Crit Damage Resist, Crit Resist, Nether Resist (the Always Rolled
  lines 50-53 and the legacy core four), Reinforced (49), the slot specials, and the line locked by a Bag of Locking.
- **Eligible items:** tier 11+ Zone drops, with or without rolled lines or cards (owner 2026-10-04: a T11 weapon that
  dropped with no cards takes bags, so a Bag of Memory can give it its first). Bag of Tempering works on any weapon with
  a Weapon Grade. Vengeance, Transmutation and Sundering work on weapons only.
- **The item must be in the pack,** not worn or wielded, and no bag works while the player has a trade open.
- **Tainted items** (after Madness) refuse every bag, and the blacksmith refuses to forge (as the main or the feeder) or
  hone them (`ForgeWeaponReader.RefusalReason`; dyes still work). The appraisal shows "Tainted". A
  locked armour line shows "(Locked)"; a locked weapon card shows "- Locked: <card>" in Property Details.
- **Forgetfulness** never takes an item's last property (a locked line, a key property and a built-in one such as Split
  Arrows or Reinforced each count as one: the count is the appraisal's "Properties: N"); Emptiness
  does clear everything it can, on purpose. Neither takes a key property: on a weapon with only its Rending, Slayer and
  armor rend there is nothing for them to remove. On a weapon with a Bandit Hilt, nothing removes Biting Strike or
  Crushing Blow (the hilt adds onto them).
- **Memory** (and Exchange's add) picks with each line's own loot chance (`modifier_chance_<key>`, `weapon_<card>_chance`)
  for the item's tier Default. It respects `armor_modifier_cap` / `weapon_modifier_cap`, the slot rules and the
  weapon-card on/off switches. It never adds a key property: no Slayer (Vengeance), no armor rend (Sundering), no Chase
  line on armor or jewelry. It does put a missing Rending back - only on a tier where every weapon drops with one
  (`weapon_imbue_chance` 1 or more) and never on a thrown weapon - but never next to a rend the weapon already has, and
  never on a weapon that carries a player's own imbue - Critical Strike, Crippling Blow, or an Armor Rending / rend imbue
  with no card behind it - the drop path never makes that combination.
- **The limit:** the appraisal shows "Properties: X of Y" (armour: top of Modifiers; weapons: under Weapon Grade). Y is the
  tier's `armor_modifier_cap` / `weapon_modifier_cap`; X counts what a drop's limit counts - every Modifiers line that is
  not marked "(Built-in)", Reinforced included, and on weapons every card: the graded ones plus Cast on Strike, Cleave and
  Split Arrow, which bags count but never change (a dropped Cleave card always lands above the weapon's own Cleave, so it
  is always visible to the count), plus the weapon traits. Memory, Vengeance and Sundering refuse at the limit; Exchange
  never adds to the count, so it is never refused for it.
- **Sundering** (owner 2026-11-28) adds the weapon's armor rend at a rolled grade, like a drop's. It follows the card's own
  rules, as Vengeance's new Slayer does: refused on anything but a weapon, on a weapon that already has it, at the tier's
  limit, where the card is switched off or its chance is 0 at the tier (`weapon_armor_rend_chance` /
  `weapon_spell_armor_rend_chance`), and - Armor Rend only - on a weapon that carries a player's own imbue or an Armor
  Rending bit already. A thrown weapon takes neither, as at drop.
- **Second Thoughts** (owner 2026-11-26) rerolls the lowest-graded property a bag may reroll (`GradedUnits`: a locked one
  is never picked, and a weapon trait has no grade). Grades are compared, so on a weapon the cards compete the same way. Tie: the first of the equally low
  ones in the item's record order, which is the order the armour appraisal lists them (`LowestIndex`). The confirm prompt
  names the property and its value. A T15 simulation: every property of a 4-property piece at 800 or more takes 11 bags
  (median), down from 247 with a random pick.
- **Tempering** (owner 2026-11-26) steps the Weapon Grade (`PropertyInt.WeaponAugScaleQuality`) along
  `WeaponScalingManager.SubGradeBands` (F- -> F -> F+ -> D- ... -> A+). Up and down land on the new sub-grade's midpoint
  (`QMid`), the point the weapon ladder prices each sub-grade at; "no change" leaves the quality exactly as it was. Never
  below F- (a down roll at F- changes nothing). Never above the top (`bag_tempering_max_subgrade`, default A+); S is never
  reached, so it stays a drop-only chase. An S weapon, and a weapon already at or above the top (it could only stay or go
  down), are refused before anything is used. With the defaults F to A takes 21 bags (median), 30 at the 90th percentile;
  the old full reroll took 62 / 199. The confirm prompt shows the live chances and the grade each step leads to.

  | Stat (tier Default, read on use) | Meaning | Unset |
  |---|---|---|
  | `bag_tempering_up_chance` | chance to go up one sub-grade | 0.60 |
  | `bag_tempering_down_chance` | chance to go down one (held to 1 - up; no change is the rest) | 0.10 |
  | `bag_tempering_max_subgrade` | top sub-grade: 0 = F- ... 12 = A-, 13 = A, 14 = A+ | 14 (A+) |
- **Madness** (owner 2026-11-26, a Vaal orb: the only way past a perfect drop, and a one-use last step).

  | Default | Outcome |
  |---|---|
  | 30% | nothing changes |
  | 30% | one random eligible property is SET to max + 10..25% of its range, whatever it was |
  | 30% | every eligible property SHIFTS from its current value by -15..+15% of its range (each its own roll), and may pass the max |
  | 10% | one random eligible property is removed |

  - **Eligible (the Madness list):** Max Health (19), Damage Rating (28), Crit Damage Rating (29), Healing Boost (31), All
    Attributes (43), Armor Level (25); on weapons Biting Strike, Crushing Blow, Rending (Rend Power) and Slayer. Everything
    else is left alone by every outcome: the range-2 lines (32, 33, 47, 48), Cast on Strike (54), Shield Cleaving, Armor
    Rend, Spell Armor Rend, the protected lines, slot specials and built-ins. An item with no eligible property is
    refused before anything is used.
  - **A locked property is skipped by every outcome** (lock your best property first and outcome 4 can't take it).
  - **Removal** follows `UnlockedUnits`, key cards included: Madness is the one bag that still takes a Slayer or a
    Rending (owner 2026-11-28: its gamble stays). A Bandit Hilt keeps Biting Strike and Crushing Blow, and a Rending whose
    rend bits sit outside the first imbue slot stays. If nothing eligible may be removed, outcome 4 changes nothing. A
    weapon trait is never touched by any outcome.
  - **The item is Tainted every time,** "nothing" included. There is no full wipe any more.
  - **"% of range" is in grade points:** 10% of the range = 100 grade points. An over-max result is stored as a grade
    above 1000 (1100 = max + 10%), so a later rebalance of the band moves the item with it. The ceiling is grade 1250
    (max + 25%). A shift never goes below the band's minimum.
  - **Weapon cards** keep their hard clamp (`WeaponBand.Lo/Hi`; Rend Power at T25 is already at its 5.0 clamp, so it
    cannot go further), and Biting Strike has its own over-max ceiling of 0.625 crit chance (the T25 default band's value
    at grade 1250, so it only bites under a wide authored pin; with a Bandit Hilt's +0.25 it stays under the imbue-era 0.88).
    A band whose max is already above 0.625 keeps its max: the ceiling only limits the part past max.
  - **Appraisal:** an over-max armour line reads `Damage Rating +80 (over max) [14-69]`, and an over-max weapon card
    reads the same way in Property Details, `- Olthoi Slayer: 4.38x Damage (over max) [3-4.1x]`: since 2026-12-11 every
    graded weapon card ends with the range it rolls at the weapon's tier (`ZoneStatResolver.CardDisplayBands`), with
    Crushing Blow's crit bonus between the marker and the range. The loot properties send the real grade (up to 1250)
    and value; Gear Grade counts an over-max line as 1000.
  - **What honours an over-max grade** (`ZoneStatResolver` OVER-MAX notes): the record (`Read` / `Format`, Madness keys
    only), `ValueFor` / `ValueForD` / `CardValue`, and so `Compute`: equip re-resolve (`ApplyIfStale`), ladder re-stamp,
    appraisal, loot properties and the bag chat lines. **Nothing else produces one:** drops (`RollGrade`), `AddLine`,
    `StampGraded`, the other bags and the forge's writes all clamp at 1000. A Madness item never reaches the forge anyway:
    it is Tainted, and the forge and honing refuse Tainted items. `GradeFor` (pre-grade migration) clamps at 1000 too.

  | Stat (tier Default, read on use) | Meaning | Unset |
  |---|---|---|
  | `bag_madness_nothing_chance` / `_overmax_chance` / `_shift_chance` / `_remove_chance` | outcome weights (shares of their total) | 0.30 / 0.30 / 0.30 / 0.10 |
  | `bag_madness_overmax_min` / `_max` | over-max range, share of the property's range (held to 0..0.25) | 0.10 / 0.25 |
  | `bag_madness_shift` | shift range, either way | 0.15 |

  If testing shows players still Madness junk items, the spec's fallback is a gate: every eligible property at 80% or
  more of its range.
- **Prices come from the tier Default.** A changed property is re-priced on its tier Default's band, as every bag
  always has: a piece stamped from a zone's own band override keeps that value only until a bag changes the property
  (the prompts show tier-Default values too). Live has no zone-level band overrides (checked 2026-11-26), so this only
  matters if one is authored later.
- **Rerolls** use the tier's normal grade odds (the tier Default's - a rank's `loot_grade_floor` does not apply, so a boss
  piece rerolls like any other; owner: "crafting is gambling"); the value lands inside the live band and keeps its place
  in the list.
- **Ladder no-nerf policy is respected:** after a bag the item's OTHER lines re-resolve exactly as an equip would;
  only the lines the bag changed are set to their new values.
- **Transmutation** (owner 2026-10-04) works on every weapon - melee, thrown, bows and casters - and picks at random from
  the eight types the weapon does NOT already deal, so every use is a real change (a Slash/Pierce sword picks from the other
  six; a weapon with no type of its own, like a plain bow, picks from all eight). It refuses only a weapon whose Rending is
  locked and a weapon carrying a rend outside its first imbue slot (only that slot is rewritten). It changes the damage
  type, rending (and its icon underlay), Cast on Strike spells (on cards stamped since 2026-08-27), tint, and a type word
  at the start of the name, in the weapon kind's own words (retail names):

  | Kind | Fire | Cold | Acid | Lightning | Nether | Slash / Pierce / Bludgeon |
  |---|---|---|---|---|---|---|
  | Melee, thrown | Flaming | Frost | Acid | Lightning | Corrupted | (no word) |
  | Bows | Fire | Frost | Acid | Electric | Corrupted | Slashing / Piercing / Blunt |
  | Casters | Fire | Frost | Acid | Electric | Nether | Slashing / Piercing / Blunt |

  "Frost Ono" -> "Flaming Ono" or "Ono"; "Piercing Bow" -> "Blunt Bow". A name with no type word, the model and the
  colours stay as they were. A caster's T16+ charm gate follows the new element (Nether Veil for Nether, Battlemage's
  Wrath otherwise).
- **Vengeance** is the only bag that gives a Slayer. On a weapon that is already a Slayer (card or base weapon) it
  changes only its type and keeps its strength.
  Bags of Vengeance stack to 100 like the other bags (2026-12-12), one species per stack: two bags only merge when they
  name the same monster, a split keeps the species, and the ones already in packs (saved as stacks of 1) become stacks when
  they load. Their use text comes from the code (`GearEssences.VengeanceUseText`), so the old text on bags already out
  there is replaced too.
  Game clients are shown one item number per species (2026-12-24): 78783000 plus the species number, not 78780317
  (`GearEssences.ClientWcid`). Clients and plugins such as VTank stack by item number, so with one number for every bag they
  kept trying to combine different species and were refused. Everything on the server still uses 78780317. The number is
  worked out from the species saved on the bag each time a client is sent it, and never saved, so bags from before the change
  get it too. A player's loot rule that picks the bag by item number has to go by name instead.
  On a weapon with no Slayer it adds a Slayer card - only while the tier's Slayer card is switched on with a chance above
  0, and only under the limit.
- A **confirmation popup** comes first. Any refusal leaves the bag in the pack. After use the player gets one chat
  line saying exactly what changed, and the server logs `[SALVAGE BAG] ...`. If applying ever fails after the bag was used
  up, the player gets a replacement bag if the item was left unchanged, and the server logs the item's record for review.

## Drops (zone kills only)

One roll per kill, the same gate as the slot special (Zone Control on, a zone covers the monster, tier 11+).

| Stat | Meaning | Unset |
|------|---------|-------|
| `bag_odds` | 1 in N per kill (per rank, like `special_odds`) | bags never drop |
| `bag_weight_forgetfulness` / `_memory` / `_second_thoughts` / `_tempering` | weight of each core bag on a hit | 1 each |
| `bag_weight_fortune` / `_rebirth` / `_locking` / `_vengeance` / `_madness` / `_transmutation` / `_emptiness` / `_exchange` | weight of each extra | 0 (never drops) |
| `bag_weight_genesis` / `_augmentation` / `_alteration` / `_reforging` | weight of each crafting-step bag | 0 (never drops) |
| `bag_weight_sundering` | weight of the Bag of Sundering | 0 (never drops) |
| `bag_bane_chance` | chance a bag's add on a WEAPON is a bane (tier Default of the item, read on use; `bag_bane_chance_t25` anchors T25, the tiers between follow the straight line) | 1 in 3 |
| `bag_filler_weight_scholar` / `_fortunate` / `_chronicler` | pick weight of each bag-only filler, next to the cards' loot chances | 0.18 |
| `bag_vengeance_pool_mode` | which species a Bag of Vengeance names: 0 the killed one, 1 a species from the zone Slayer pool by the zone's spawn weights (as `slayer_pool_share` picks), the killed species counted twice | 0 (always the killed species) |

A weapon the kill's top damager wields scales the 1-in-N chance: Fortunate raises it, Unlucky lowers it
(`bag_trait_fortunate_bags`, `bag_trait_unlucky_bags`; a pet's kill counts for its owner; read at the kill). The log line
then ends ` x 1.1 (weapon traits)`.

Vengeance only drops from monsters with a creature type, and remembers it - or, with `bag_vengeance_pool_mode`, a species
picked from the zone's Slayer pool, weighted by how many of each the zone can hold, the killed species counted twice (the log
line then says `(zone Slayer pool)` when that is another species). To stop a core bag dropping, set its
weight to 0; clearing the stat brings back the default of 1. Examples:

```
/zonecontrol default 11 set bag_odds 500
/zonecontrol default 11 set bag_weight_fortune 0.25
/zonecontrol default 11 set bag_weight_madness 0.05
/zonecontrol set <zone> bag_odds 100 --rank boss
```

Each drop logs `[ZONELOOT] SALVAGE BAG: <killer> killed <mob> (<wcid>) -> <bag>, odds 1 in N`.

## Testing

`/create 78780310` through `78780326` give the bags (320-322 and 325 are the crafting steps, 326 the Bag of Sundering). A created Bag of Vengeance has no monster
type; give it one with `/setproperty PropertyInt.GearEssenceHuntCreatureType <CreatureType number>` on the appraised bag,
or test it from a real drop. Use a bag on a T11 piece in your pack and check the appraisal before and after.

New properties: `PropertyInt.GearEssenceLockedKey` (51000), `PropertyInt.GearEssenceHuntCreatureType` (51001),
`PropertyBool.GearEssenceTainted` (51000), `PropertyBool.GearEssenceWorked` (51001); weapon crafting v2:
`PropertyInt.ZcWeaponTraits` (51002, the `WeaponTraitFlags` on a weapon: Scholar 1, Fortunate 2, Chronicler 4, Impoverished
256, Unlucky 512, Feeble 1024, Vulnerable 2048) and `PropertyInt.ZcWeaponKills` (51003, Chronicler's count). To test a
trait without rolling for it: `/setproperty PropertyInt.ZcWeaponTraits <sum of flags>` on the appraised weapon.
