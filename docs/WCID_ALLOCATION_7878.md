# 7878 WCID allocation (ACECustom / ILT)

**Admin / deploy / mastery behavior:** [ADMIN_PET_SUMMON_CHARMS.md](ADMIN_PET_SUMMON_CHARMS.md)

Prefix: `CAST(class_Id AS CHAR) LIKE '7878%'` (8- and 9-digit IDs).

Do **not** use bare `7878` (legacy stub).

## Reserved blocks

| Range | Purpose | Notes |
|-------|---------|--------|
| `78780001`–`78780006` | Siphon / capture core | Lenses tier 1–3, siphoned essence, monster dex, hollow essence |
| `78780007`–`78780009` | **Spare (utility)** | Small gap; OK for one-off gems, avoid for charm series |
| `78780010`–`78780012` | Siphon lenses (extended) | Resonance, Shimmering Echo, Asheron's lens |
| `78780013` | **Savage Echo** | Pet potency currency; internal doc alias: Essence Residue |
| `78780014` | **Essence Resonator** | Salvage tool: converts spare captured essences → Savage Echo |
| `78780015`–`78780019` | **Spare** | Reserved |
| `78780020`–`78780029` | World / NPC / generators | Echo Weaver (20), Lens Collector (22), Crystal Gen (23), Schneebly NPC (24, foot-tapping; `Database/Updates/World/2026-09-23-00-Schneebly-NPC.sql`), Flawless NPC (25, shivering Tumerok; `Database/Updates/World/2026-09-23-01-Flawless-NPC.sql`). Next free: 26 (21 is an unexplained gap - check prod before using it) |
| **`78780030`–`78780089`** | **Ability charms (ILT)** | **Allocate new toggle charms here only** |
| `78780090`–`78780098` | **Spare buffer** | Emergency items; stay below debug. **Overlaps QuestBuilder** (see below) |
| `78780099` | Debug siphon lens | Keep fixed. **Inside the QuestBuilder auto-allocation range** (see below) |
| `78780090`–`78780199` | **QuestBuilder auto-allocation** | `QuestBuilderCompiler.FindNextWcid` (`Source/ACE.Server/Managers/QuestBuilder/QuestBuilderCompiler.cs` ~739) and `QuestBuilderController.GetNextWcid` (`Source/ACE.Server/Controllers/QuestBuilderController.cs` ~35) hand out the first WCID in this range with no `weenie` row. It skips ids that already exist, so it will not clobber the spare buffer / debug lens / loot items once they are in the DB, but it **overlaps** all three. Documented here so the overlap is visible; nothing is renumbered. `78780092` is also the QuestBuilder template WCID (`QuestBuilderTemplates.cs`) |
| `78780101`–`78780103` | Loot: Flawed / Pristine / Perfect essence drops | Created in code by `LootGenerationFactory` (~261-289). Inside the QuestBuilder range above |
| `78780200`–`78780249` | **Ruggan's Annex** (pet breeding area) | NPCs and props. See `PET_BREEDING_ANNEX_DESIGN.md`; SQL in `Database/Updates/World/2026-09-09-00-Ruggans-Annex-NPCs.sql` (NPCs 200-204, 210-214, 220-224) |
| `78780250`–`78780260` | **Pet Breeding Consumables & Sinks** | Courtship Incense (250-252), Nurturing Draught (253), Chromatic Catalyst (254), Offering of Subjugation (255), Mutagenic Serum (257, colour-only re-roll; `PetMutationService.MutagenicSerumWcid`), Pet Neutering Kit (258), Pet Tailoring Kit (259), Pet Tailoring Kit (Filled) (260); kit constants in `Source/ACE.Server/Entity/PetTailoring.cs`. `78780256` Ancestral Gene Re-roller is **reserved / unbuilt**: no weenie, no handler; `Player_Use.cs` accepts 250-255 and 257 only. SQL in `Database/Updates/World/2026-09-12-00-Pet-Breeding-Sinks.sql` and `2026-09-19-00-Pet-Mutagenic-Serum.sql`. Next free: 261 |
| `78780261` | Ruggan's Annex exit portal | Portal to Prof. Ruggan, placed in the annex. SQL in `Database/Updates/World/2026-09-22-05-Annex-Exit-Portal.sql`. |
| `78780262`-`78780263` | Solidifying and Fading Tinctures | Sold by Ivo; step a combat pet's translucency down / up by 10%. SQL in `Database/Updates/World/2026-09-22-06-Pet-Translucency-Tinctures.sql`. |
| `78780264` | Annex prismatic generator | Copy of retail 31015111 (10 Nasty Brass Monkeys) with SpawnColourMutationChance 0.5 and OnlyCombatPetsCanDamage. Placed in the annex. SQL in `Database/Updates/World/2026-09-22-08-Annex-Prismatic-Generator.sql`. |
| `78780265`-`78780266` | Enlarging and Shrinking Stones | Sold by Ivo; step how big a held item (weapon, shield, wand, orb) is drawn up / down by 10%, between 70% and 140%. The level is PropertyFloat 54000 ItemSizeLevel on the item; its DefaultScale is never changed. Code `Source/ACE.Server/Entity/SizeStones.cs`; SQL in `Database/Updates/World/2026-10-10-00-Size-Stones.sql`. Next free id in the pet block: `78780267` |
| `78780310`-`78780329` | **Salvage Bags** (created as Gear Essences) | Core: Forgetfulness (310), Memory (311), Second Thoughts (312), Tempering (313). Extras: Fortune (314), Rebirth (315), Locking (316), Vengeance (317), Madness (318), Transmutation (319), Emptiness (323), Exchange (324). Crafting steps (2026-11-26): Genesis (320), Augmentation (321), Alteration (322), Reforging (325). Key bag (2026-11-28): Sundering (326). Use on T11+ Zone gear. Code `Source/ACE.Server/Entity/GearEssences.cs`; SQL `Database/Updates/World/2026-10-02-00-Salvage-Bags.sql` (the 2026-11-26 four and Sundering are added by the admins, not kept in the repo); see `SALVAGE_BAGS.md`. 327-329 free. (78780300 is used as an example id in `TemplateExportTests.cs`, so the block starts at 310.) |
| `78780400`-`78780449` | **Blacksmithing** | Forge smith NPC `78780400` (npc-forge-smith, Aldric the Forgemaster; PropertyBool 52000 ForgeSmith; SQL in `Database/Updates/World/2026-10-02-00-Forge-Smith-NPC.sql`). Smithy in `Database/Updates/World/2026-10-03-00-Forge-Smithy.sql`: `78780401` Grindstone (PropertyBool 52001), `78780402` Dye Vat (52002), `78780403` tool vendor (npc-forge-apprentice, Mei), `78780404` dyes-only vendor (npc-forge-dyer, Sorrel), `78780410`-`78780417` hone stones (PropertyInt 52004 ForgeTool 1, 52005 = stat line 1-8), `78780418` Smith's Flux, `78780419` Unbinding Oil, `78780420`-`78780429` dyes (any colour, then 9 colour families). `78780430` Quiver Tailoring Kit and `78780431` Quiver Pattern, `78780432` / `78780433` Arrow Enlarging / Shrinking Stones, `78780434` Quiver Unraveling Kit (sold by Sorrel; arrow looks and arrow size for the Universal Quiver Charm and launchers; SQL in `Database/Updates/World/2026-11-11-01-Quiver-Looks.sql`). `78780405`-`78780409` unused. Moved from `787803xx` on 2026-10-05, when the Salvage Bags took `78780310`-`78780329`; both SQL files remove the rows they made at the old ids. Blacksmithing properties are 52000+ in every property type. Next free: `78780435` |
| `78783000`-`78783999` | **Bags of Vengeance, as game clients see them** | **Never create a weenie here.** Clients are shown 78783000 plus the bag's species (`CreatureType`) in place of `78780317`, so that they don't try to stack bags of different species. See `GearEssences.ClientWcid`. |
| **`78790000`–`78799999`** | **Template exports - TEMPORARY staging** (owner: `@export-template` / `@et` / `@ed template`) | The whole **7879** prefix is the automatic export space; **7878 stays hand-authored**, so a generated file can never sit next to something made by hand. `@export-template` allocates the lowest free id here (`content_template_export_wcid_start` / `_end`, persisted high-water mark `content_template_export_next_wcid`; see `Source/ACE.Server/Entity/TemplateExport.cs`). Nothing lives here long term: export, spawn, iterate, then **renumber into your own 7878 range** when the creature is final. `@id` / `@import-discord`, `@import-sql`, `@import-sql-folders` and `@import-json` **refuse** a wcid in this block unless the word `force` is added; `@ci` / `@create` / `@createinst` spawn from it freely. Do not hand-author here. |

## Legacy block (pre-7878 ids still in use)

These predate the 7878 scheme and are **not** being renumbered; the code references them by
number, so leave them where they are.

| WCID | Purpose | Defined in |
|------|---------|------------|
| `98760388` | Portal to Seedy Motel (destination cell `0x01060186`, variation 2: the annex) | `Database/Updates/World/2026-07-26-00-Seedy-Motel-Portal.sql` |
| `787801001`-`787801072` | Pet device essences (250/300) | Do not use for charms |
| `787802001`-`787802072` | Combat pet summon weenies | Do not use for charms |
| `787802073`+ | Future combat pets / extensions | Append only |

The pet kits (Neutering, Tailoring, Tailoring Filled) lived at `98760399`-`98760401` until 2026-09-21 and moved
to `78780258`-`78780260`: **production already uses 98760399-98760401 for other content** (Tyrannical Drudge Gen,
Realm of Woe, Doriathazaar). Never reuse or delete those ids from any script that can reach prod.

The breeding sinks briefly lived at `98760410`-`98760412`, `98760415` and `98760418` before
moving to `78780250`-`78780254`; the sinks patch deletes those old rows on every run.

## Ability charms (`78780030`–`78780089`)

- **60 WCIDs**, sequential assignment recommended.
- Register each WCID in `CharmAbilityRegistry.WCIDToAbilityId` (C#) with a unique `CharmGrantsAbility` id (int).
- Weenie: `type` 38 (Gem), `IsAbilityCharm`, `CharmGrantsAbility`, `IsCharm` (9040).

| WCID | Assigned |
|------|----------|
| `78780030` | Summon Essence Refill Charm (`CharmGrantsAbility` 24) |
| `78780031` | Universal Summoning Mastery Charm (`CharmGrantsAbility` 25) |
| `78780032` | Universal Quiver Charm (`CharmGrantsAbility` 36; `Database/Updates/World/2026-11-11-00-Universal-Quiver-Charm.sql`) |
| `78780033` | Bounty Hunters Charm (`CharmGrantsAbility` 37; levelled with Charm Infusion Gems, settings `/charm bountyhunters`; `Database/Updates/World/2026-12-13-00-Bounty-Hunters-Charm.sql`) |
| `78780034`–`78780089` | *Available* |

Tier variants of the same ability (if needed later) can use adjacent IDs (e.g. 31–33) without leaving the block.

## Next free charm WCID

```sql
SELECT MIN(seq.id) AS next_charm_wcid
FROM (
    SELECT 78780030 + n AS id
    FROM (
        SELECT a.N + b.N * 10 + c.N * 100 AS n
        FROM (SELECT 0 N UNION SELECT 1 UNION SELECT 2 UNION SELECT 3 UNION SELECT 4
              UNION SELECT 5 UNION SELECT 6 UNION SELECT 7 UNION SELECT 8 UNION SELECT 9) a
        CROSS JOIN (SELECT 0 N UNION SELECT 1 UNION SELECT 2 UNION SELECT 3 UNION SELECT 4
              UNION SELECT 5 UNION SELECT 6) b
        CROSS JOIN (SELECT 0 N UNION SELECT 1) c
    ) nums
    WHERE 78780030 + n <= 78780089
) seq
LEFT JOIN weenie w ON w.class_Id = seq.id
WHERE w.class_Id IS NULL;
```

## Related server config

| Charm / feature | ServerConfig | Default |
|-----------------|--------------|---------|
| Summon Essence Refill (ability 24) | `pet_device_pyreal_auto_refill_enabled`, `pet_device_pyreal_auto_refill_cost_per_charge` | off / 1 pyreal |
| Universal Summoning Mastery (ability 25) | `pet_charm_universal_summoning_mastery_enabled` | on |

Enable at runtime: `/modifybool pet_charm_universal_summoning_mastery_enabled true`

**Note:** Universal mastery charm does not change player `PropertyInt` 362; it sets bool `50038` while active. See admin doc for VTank / client implications.
