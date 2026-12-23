# T11+ Rares: Exchange NPC and Bags on Rares - Plan

Status: built and merged (rkroska#697); reworked 2026-12-17 on `feature/rare-hammer`. Coord board item `rare-hammer`.
Rulings so far: see memory `rare-exchange-and-bags-rulings`. Open questions are marked **[Q]**.

**2026-12-17 rework (owner):** Sunforger Vael and the Sunforged Ingot never reached production and are dropped.
There is no NPC that takes items and no smelting. Sections 2-9 below are the original plan; where they name
Vael, the Ingot or smelting, this section wins.

## 1. What the player sees

1. **Break down** a rare with the stock Lugian Aetheria Hammer (310148, 30 pyreals at Infinite Leaftide
   Customs): use the hammer on the rare in the pack; a yes/no popup names the item and "this destroys it".
   A Pristine gives 1 Filings, an Ascendant gives 3. Free. The hammer is kept.
2. **Commission** a new rare. The Sunforge Steward, a vendor in the prestige hub, sells commissions for
   Filings: a Pristine commission costs 3 Filings, an Ascendant commission 9. The player double-clicks the
   commission in the pack, a popup shows the pyreal fee, and on Yes gets the rare: the slot from the
   commission, the tier from the player's own tier, lines random at max.
3. **Bags on rares**: up to 2 swap-type bag uses per rare. The new line lands at max, and the
   appraisal shows "Bag uses left: N of 2".

## 2. Names and theme

Recommended: **a smith theme**. It fits the existing forge and honing, and each step says what it does.

| Thing | Name (recommended) | Alternatives |
|---|---|---|
| NPC | Sunforger Vael *(any name)* | the Sunwright; Master of Perfect Works |
| Powder | Sunforged Filings | Sunmote Dust; Motes of Perfection |
| Token | Sunforged Ingot | Sunmote Sigil; Seal of Perfection |
| Pristine commission | Pristine Commission: Helm (etc.) | Sunforged Order: Helm |
| Ascendant commission | Ascendant Commission: Helm (etc.) | |

- "Sun" ties to the green and gold sunburst icon backgrounds the rares already use.
- Avoid these: "Artificer" (Hiro, Arcanum Artificer and Virindi Artificer exist), "Flawless"
  (an existing NPC), "Writ" (retail armour writs), "Essence" (the bags are essences in code).
  "Pristine" is also on Pristine Siphon Lens (78780002), so the powder should not be called
  "Pristine Dust".
- All names plain ASCII.
- NPC location: the prestige hub (Caleb, 2026-12-11). Names and fees accepted as starting values; he tunes them live.

## 3. Breaking rares down: options

| Option | How | For | Against |
|---|---|---|---|
| **A. Hand it to the NPC (recommended)** | Give the rare, confirm a popup | One place for everything; easy to explain; fee taken at the same time | Must travel to the NPC |
| B. A tool item (chisel) used on the rare | Like using a bag | Works anywhere | Another item to buy; easier to destroy something by misclick |
| C. Salvage it like normal loot | Ust | Familiar | Ust is for materials; would need special cases; no fee step |

Safety for A: refuse equipped items and items in a container being traded. Log every breakdown
(item GUID, name, rare tier, player). The popup says plainly that the item is destroyed.

## 4. Choosing the new rare

- The vendor sells one commission per slot. Groups that fit the loot generator: 1H melee, 2H
  melee, missile, war caster, void caster, each armour slot, shield, necklace, bracelet, ring,
  cloak, shirt, pants. About 20 to 25 commissions per rare tier, so 40 to 50 vendor entries.
- Tier = the redeeming player's own tier (TierHitGate.PlayerTier, capped to tiers with a zone).
- No tier menu (Caleb, 2026-12-11): the rare is always made at the redeemer's tier. To gift to
  a lower tier, trade the commission and let them redeem it.
- Ascendant from a commission: rolls at own tier + `zc_rare_ascendant_tier_bonus`, wield
  requirements at own tier (same as a drop).
- Weapons (Caleb, 2026-12-11): the player picks the skill (Heavy / Light / Finesse / 2H / Bow /
  Crossbow / Thrown / War / Void); the weapon type within it is random.

## 5. Pyreal sinks

Fees use the forge path (banked pyreals first, then pack coins) and are tagged in PyrealLedger
as `Fee` with a reason, so the economy dashboard shows them. Every fee is a live setting, 0 = free.
The numbers below are starting points to discuss, scaled against today's fees (forge 250k,
rename 12.5M, unbind 25M, Dressing Room 100M-250M, ENL gates 20B / 50B).

| Step | Setting | Suggested start |
|---|---|---|
| Break down a Pristine / Ascendant (Lugian Aetheria Hammer) | `rare_breakdown_fee_pristine` / `_ascendant` | free / free |
| Redeem a Pristine / Ascendant commission | `rare_commission_fee_pristine` / `_ascendant` | 500M / 2B |
| Each bag use on a rare (on top of the bag) | `rare_bag_fee` | 250M |

More sink ideas. Each changes how rares flow, so these are options only, not part of the ruling:
- **Reveal before redeem**: pay to see which lines a commission would roll, then accept or
  pay again to reroll before it is made. Big repeatable sink, but it moves rares toward
  "pick your lines", which we said no to.
- **Name plate**: a paid custom name on a rare (uses the existing @item-name approval flow).
- **Broadcast**: pay to announce a commissioned Ascendant server-wide, for vanity.

## 6. What needs database changes

**World DB (one new SQL file, IDs 78782000-78782099, free in every worktree and in the local DB):**
- Sunforged Filings weenie: stackable, tradeable, value 0 (no vendor faucet).
- Sunforged Ingot weenie: stackable, tradeable, value 0.
- Commission weenies, one per slot per rare tier (about 40-50). Each carries an int naming its
  slot and rare tier. Value 0.
- The NPC weenie: vendor with AlternateCurrency = the Ingot, create list of the commissions,
  greeting and help emotes.
- A landblock_instance row placing the NPC (pick a GUID free on local and prod).
- Icons: reuse existing icons with the sunburst underlays 0x06006E9A / 0x06006E9D.

**Shard DB: no schema change.**
- New PropertyInt on the item: bag uses spent on a rare (next to ZcRare 51100 / ZcRareGateTier
  51101, e.g. 51102). Lives in biota_properties_int like any property.
- Optional PropertyInt: "made by commission" (51103), for audit and history.
- New config settings are stored in the config tables only when changed with @modify*.

**Prod:** the world SQL file and the NPC placement go to prod at release, with the usual review.
Nothing writes to prod without an explicit yes.

## 7. Code needed (for sizing)

- NPC give handler: breakdown, smelt, redeem; confirmation popups; fees; audit log.
- Generate one rare of a chosen slot at a chosen tier: extend the /zcrare path (it already
  makes a rare of a coarse kind at a tier) down to slot level.
- Bag gate: allow Alteration, Reforging and Change on rares, at most 2 uses, new line at max,
  key cards and Reinforced locked; Gain, Edge, Madness, Locking and add-line bags still refused.
- Appraisal line for bag uses left. PyrealLedger reason tags. Settings in PropertyManager.
- Tests: breakdown counts, the 2-use cap, the max-roll clamp, the fee path, and refusals.

## 8. Risks

- **Dupes multiply**: a duped rare turns into currency. Breakdown logs every GUID; a repeated
  GUID is a red flag.
- **Rarity drift**: once Ingots stockpile, commissioned rares add to the 5 + 2 per month from
  drops. That's intended (3:1 and 9:1 losses), but watch the totals with the ledger and audit log.
- **Destroyed by mistake**: the popup names the item; nothing happens without a yes.
