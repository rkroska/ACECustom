using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using ACE.Server.Managers.ZoneControl;

namespace ACE.Server.Command.Handlers
{
    /// <summary>
    /// THE registry of every chat command the ZoneControl plugin sends, plus the player commands this registry lists
    /// (/bounty, /vault, /triune) (owner 2026-09-03: a GM Tools > Chat Commands tab "that we keep updated"). The plugin renders
    /// this list; it never carries its own.
    /// `/zonecontrol help` prints it as prose, `/zonecontrol help --wire` emits one [[ZCHELP]] row per entry.
    ///
    /// KEEP IT UPDATED: when a verb is added, removed or re-shaped in ZoneControlCommands.cs (or any other
    /// command the plugin sends, or a player command listed here), edit the matching row here in the same change. A row is
    /// (Group, Command, Usage, What it does) - one line each, plain ASCII, no '~' (the wire separator).
    /// </summary>
    // NOTE for the next audit: `cantrip` is a deliberate silent alias of `modifier` and is not listed.
    // NOTE: `killreward` (zone and dungeon) is a deliberate silent alias of `bounty` (renamed 2026-09-26) and is not listed.
    public static class ZoneControlCommandHelp
    {
        public readonly struct Entry
        {
            public readonly string Group, Command, Usage, Description;
            public Entry(string group, string command, string usage, string description)
            { Group = group; Command = command; Usage = usage; Description = description; }
        }

        private static Entry E(string g, string c, string u, string d) => new Entry(g, c, u, d);

        public static readonly Entry[] All =
        {
            // ── Zones ──────────────────────────────────────────────────────────
            E("Zones", "/zonecontrol create", "<name...> <variation|here> [here|<hex>]", "Create a zone at a variation; multi-word names are fine (create Tou Tou here)."),
            E("Zones", "/zonecontrol delete", "<name>", "Delete a zone and everything it authors."),
            E("Zones", "/zonecontrol rename", "<old> <new...>", "Rename a zone."),
            E("Zones", "/zonecontrol enable", "<name>", "Turn a zone on (its stats, props and effects apply)."),
            E("Zones", "/zonecontrol disable", "<name>", "Turn a zone off without deleting it."),
            E("Zones", "/zonecontrol setvar", "<name> <variation>", "Move a zone to another variation (11-25 = the Zone Control tiers)."),
            E("Zones", "/zonecontrol clonelayer", "<zone> <variation|lo-hi> [update] [prune] [restore] [dry]", "Copy the zone's own placements (NPCs, generators, decor) onto other tiers, e.g. clonelayer Tou Tou 12-25 dry. Adds what is missing; update / prune are opt-in; never touches rows it did not create or adopt."),
            E("Zones", "/zonecontrol clonezone", "<zone> <variation|lo-hi>", "Clone a zone to other variations, e.g. clonezone Tou Tou 12-25."),
            E("Zones", "/zonecontrol damagemult", "<wcid> <factor|clear> | list", "One monster's multiplier on all its damage to players inside an enabled Zone Control zone (melee + spells, every tier). 1.0 = unchanged, 2 = double, 0.5 = half."),
            E("Zones", "/zonecontrol addlb", "<name> <hex|here> [more...]", "Add landblocks to a zone (comma lists ok: F559,F55A)."),
            E("Zones", "/zonecontrol removelb", "<name> <hex>", "Remove one landblock from a zone."),
            E("Zones", "/zonecontrol boundary", "<name> <on|off|show>", "Bounded zones keep players inside their landblocks at that variation."),
            E("Zones", "/zonecontrol arealist", "", "List every zone with its variation and state (the plugin's zone list)."),
            E("Zones", "/zonecontrol list", "", "Compact one-line-per-zone listing for chat."),
            E("Zones", "/zonecontrol here", "", "Which zone governs where you stand, and at what variation."),
            E("Zones", "/zonecontrol show", "<name> [--wcid <id>]", "Print a zone's authored stats (or one monster's merged view)."),
            E("Zones", "/zonecontrol reload", "", "Re-read the whole Zone Control store from the shard DB."),

            // ── Sync / plugin plumbing ─────────────────────────────────────────
            E("Plugin Sync", "/zonecontrol get", "[<name>] [--wcid <id>]", "One-shot [[ZC]] sync of a zone (bare get = session state only)."),
            E("Plugin Sync", "/zonecontrol sync", "on <name> [--wcid <id>] | off", "Start / stop the 2 s live sync stream the plugin window reads."),
            E("Plugin Sync", "/zonecontrol mobs", "<name>", "The zone's monster list (every creature reachable from placed generators)."),
            E("Plugin Sync", "/zonecontrol mobinfo", "<wcid>", "A weenie's base stats for the plugin's hints."),
            E("Plugin Sync", "/zonecontrol propsof", "<wcid> <i|f|b|l>:<id>,...", "A weenie's own values for a list of properties (the Props tab's hints)."),
            E("Plugin Sync", "/zonecontrol selinfo", "", "What you have selected in game (wcid, name, creature or not)."),
            E("Plugin Sync", "/zonecontrol findmob", "<text or wcid>", "Search creature weenies by name or id."),
            E("Plugin Sync", "/zonecontrol help", "[--wire | <stat> | <text>]", "This list. <stat> = what that stat does, how to set it and undo it; <text> filters the list; --wire feeds the Chat Commands tab."),

            // ── Stats + ranks ─────────────────────────────────────────────────
            E("Stats", "/zonecontrol set", "<name> <stat> <value> [--wcid <id>] [--rank regular|leader|boss]", "Author a stat on the zone, one monster's bucket, or a rank row."),
            E("Stats", "/zonecontrol clearstat", "<name> <stat> [--wcid <id>] [--rank r]", "Unset a stat at that scope (it inherits again)."),
            E("Stats", "/zonecontrol togglestat", "<name> <stat> <on|off|clear> | list", "Zone-scope only: OFF makes a stat count as unset here even if the tier authors it."),
            E("Stats", "/zonecontrol default", "<var> <show|set|clearstat|clear|list> ...", "The Tier Default layer every zone at that variation inherits. set/clearstat take --rank."),
            E("Stats", "/zonecontrol defaultget", "<variation>", "One-shot [[ZCD]] sync of a Tier Default."),
            E("Stats", "/zonecontrol tier", "<stat> <t11value> <t25value> [--curve augs|linear] | show <stat> | clear <stat> | curves", "Author all 15 Tier Defaults of a stat from a T11..T25 curve."),
            E("Stats", "/zonecontrol simstats", "<name> --wcid <id>", "Rank-aware effective offense numbers for the Curves simulator."),
            E("Stats", "/zonecontrol resetmob", "<zone> --wcid <id>", "Remove ALL of one monster's overrides: stats, props, loot, appearance."),

            // ── Master switches ───────────────────────────────────────────────
            E("Exempt", "/zonecontrol exempt", "<zone> <on|off> --wcid <id>", "Master switch per monster: exempt = the zone leaves it alone entirely."),
            E("Exempt", "/zonecontrol exempt", "<zone> <on|off> --gen <generator wcid>", "Master switch per generator: everything it spawns here is ungoverned (nested too)."),
            E("Exempt", "/zonecontrol exempt", "<zone> list", "Print both exempt sets for a zone."),

            // ── Props + body parts ────────────────────────────────────────────
            E("Props", "/zonecontrol prop", "<name> <int|int64|float|bool> <idOrName> <value> [--wcid <id>]", "Stamp a weenie property onto every governed spawn (or one monster). Applies on respawn."),
            E("Props", "/zonecontrol clearprop", "<name> <int|int64|float|bool> <idOrName> [--wcid <id>]", "Stop stamping that property."),
            E("Body Parts", "/zonecontrol part", "<name> <part> <armor|damage|variance|dmgtype> <value> [--wcid <id>]", "Override one body part's armor / damage / variance / damage type."),
            E("Body Parts", "/zonecontrol clearpart", "<name> <part> [field] [--wcid <id>]", "Clear a body-part override (no field = all four)."),
            E("Body Parts", "/zonecontrol partsof", "<wcid | sel>", "List a monster's body parts with their weenie values."),
            E("Body Parts", "/zonecontrol listparts", "<wcid | 0xSetupId>", "List the parts a setup carries."),

            // ── Appearance ────────────────────────────────────────────────────
            E("Appearance", "/zonecontrol appearance", "<name> <palette|shade|scale|translucency|shiny> <value> [--wcid <id>]", "Cosmetic layer for the zone or one monster; separate from stats."),
            E("Appearance", "/zonecontrol appearance", "<name> animpart <index> <gfxObjHex> [--wcid <id>]", "Swap one model part."),
            E("Appearance", "/zonecontrol appearance", "<zone> name <new name> --wcid <id>", "Display name for one monster in this zone."),
            E("Appearance", "/zonecontrol clearappearance", "<name> [field] [--wcid <id>]", "Clear the cosmetic layer (no field = everything)."),
            E("Appearance", "/zonecontrol copylook", "<name> <donorWcid> [--wcid <id>]", "Copy a donor weenie's look onto the zone default or one monster."),
            E("Appearance", "/zonecontrol becomemob", "<donorWcid> --wcid <targetWcid>", "The target becomes a full copy of the donor; keeps its name and scale."),
            E("Appearance", "/zonecontrol clonemob", "<zone> <newWcid> [new display name] --wcid <srcWcid>", "Mint a new weenie from an existing monster."),
            E("Appearance", "/zonecontrol bakemob", "<zone> --wcid <id>", "Write the monster's current look into its weenie permanently."),
            E("Appearance", "/zonecontrol previewmob", "<wcid> [distance]", "Spawn a short-lived preview of a weenie in front of you."),
            E("Appearance", "/zonecontrol draftslot", "<zone> [release]", "Reserve / release the Look Lab's draft weenie slot."),
            E("Appearance", "/zonecontrol copydraft", "<zone> <destWcid>", "Save the drafted look onto the destination's zone appearance."),
            E("Appearance", "/zonecontrol seticon", "<wcid> <iconDid|clear> [icon|overlay|overlay2|underlay]", "Set or clear a weenie's icon layers."),

            // ── Spells + effects ──────────────────────────────────────────────
            E("Spells", "/zonecontrol spell", "<name> <off|on|add|chance|remove|list> [spellId] [chancePct] [--wcid <id>]", "Zone-added spells and cast chances, per zone or per monster."),
            E("Effects", "/zonecontrol effect", "<name> [show | dot on|off | dmg <n> | type <t> | interval <s> | suppress on|off | suppress prodigal on|off | suppress regen <pct>]", "Zone-wide DoT and suppression effects."),

            // ── Loot ──────────────────────────────────────────────────────────
            E("Loot", "/zonecontrol currency", "<name> <add|remove|list> [itemWcid] [amount] [chance] [direct|corpse] [--wcid <id>]", "Bonus currency drops per kill."),
            E("Loot", "/zonecontrol modifier", "<name> <add|remove|list|catalog|band|slots|special|chance> [args] [--wcid <id>]", "Modifier (cantrip) pool, bands, slots, specials and chances."),
            E("Loot", "/zonecontrol modifier default", "<variation> <band|slots|special|chance> ...", "The same, on a Tier Default."),
            E("Loot", "/zonecontrol weaponcard", "<name> <chance_stat> <on|off|clear> | list", "Weapon card on/off per zone (default <var> weaponcard ... for a tier)."),
            E("Loot", "/zonecontrol craft", "<material> <itemtype> auto|allow|deny | list | get | materials | components ... | enabled true|false | mintier <tier> | test <material> <itemtype>", "Crafting rules for the zone's drops."),
            E("Loot", "/zonecontrol ladder", "status | apply [tier|all] | migrate [here|<player>] [--dry] | show", "Armor-level ladder: status, re-price, migrate."),

            // ── Generators + territory ────────────────────────────────────────
            E("Generators", "/zonecontrol genlist", "[<zone>]", "Placed generators in a zone (or where you stand) with counts; feeds the Generators tab."),
            E("Generators", "/zonecontrol geninfo", "<wcid>", "One generator's knobs: delay, radius, stagger, init, max."),
            E("Generators", "/zonecontrol genedit", "<wcid> delay|radius|stagger|init|max <value>", "Edit a generator weenie (ace_world) and clear its cache."),
            E("Generators", "/bossgroup", "status [--wire] | set <group> delay|radius <v> | clear <group> delay|radius | enable|disable <group> | respawn <group>", "Boss groups: generators sharing a BossGroupId. Overrides are runtime (shard store)."),
            E("Weapon Scaling", "/missilepower", "[<fast> <full> [<mid>]]", "Show or set the missile power ladder: damage multiplier at full speed / mid / full draw (0.1-10; mid omitted = the average). Only in force while missile_power_bar (Bow Power Bar) is ON. No restart."),
            E("Territory", "/zonecontrol survey", "<name> [lbHex]", "Per-landblock survey: generators and creatures reachable."),
            E("Territory", "/zonecontrol terrain", "<name> <hex> <type|clear>", "Terrain override for a landblock (spawn redirection)."),
            E("Territory", "/zonecontrol quests", "<name>", "The zone's quest registry rows."),

            // ── Sharing + rewards (zones at v11+; dungeons have their own below) ──
            E("Rewards", "/zonecontrol zoneshare", "<name> on|off|show", "Zone Share: everyone in the zone shares kill XP, luminance and kill tasks as one fellowship (one character per account, everyone in the zone except staff). v11+ only. Changing it needs Admin."),
            E("Rewards", "/zonecontrol luminance", "<name> on|off|auto|show", "Kill luminance for players with the augs and Enlightenment for the zone: off = they bank none from kills there (own or shared), everyone else as normal. auto = off when the zone's tier is above zc_lum_bank_max_tier; such a zone stops everyone past that tier (a T17 zone stops T16 augs too). Only an enabled zone can be off. v11+ only. Changing it needs Admin."),
            E("Rewards", "/zonecontrol bounty", "<name> show | on | off | add <wcid> <amount> <kills> <minutes> [qb=N] | set <id> <wcid> <amount> <kills> <minutes> [qb=N] | remove <id>", "Bounty: items every N of a player's own kills, at most once per cooldown. qb=N: only players with at least N QB count toward that reward (0 = everyone; set without qb= keeps it). v11+ only. Changing it needs Admin."),
            E("Rewards", "/zonecontrol regionbounty", "<vod|t10> show | on | off | add <wcid> <amount> <kills> <minutes> [qb=N] | set <id> <wcid> <amount> <kills> <minutes> [qb=N] | remove <id> | itemodds <N>", "Bounty for Valley of Death or Thaelaryn Island (T10): items every N of a player's own kills, at most once per cooldown. Below T11 only. qb=N: only players with at least N QB count toward that reward. itemodds N: 1 in N kills there drops an item bounty made for that region (0 = none), whether the region's own bounty is on or off. Changing it needs Admin and posts to the audit channel."),
            E("Rewards", "/zonecontrol bountyweight", $"list | <wcid> | <wcid> <weight 0-{BountyRewardTable.MaxWeight}|clear> <places> | <wcid> off|on|reset", "Item bounty drop weights PER PLACE, live: each place (t11-t25, vod, t10) has its own pool, and a bounty's weight there is its share when a kill's bounty roll hits there (how OFTEN that roll hits is bounty_odds for T11+ and regionbounty <key> itemodds for regions). Places: t15, a run t11-t15, a list t11,t13,vod, or tiers / regions / all. A weight set for a place replaces the weenie's own ItemBountyDropWeight there (0 = out of that pool); clear = its own weight there again; places it isn't set for keep its own weight in its own places (its tier band, fixed tier or region). off = it drops nowhere (weights kept), on = back, reset = every setting removed. Refused where it can't drop: a tier bounty in a region, a region bounty in a tier, a fixed-tier bounty in another tier (all / tiers / regions just skip those). list = one 'bw' line per bounty, which the Bounty Editor loads as the live state; <wcid> alone = that bounty in every place. Changing it needs Admin, posts old -> new to the audit channel, and the reply gives the undo commands."),
            E("Rewards", "/zonecontrol bountypool", "<place>", "One place's item bounty pool (t11-t25, vod, t10): every bounty that can drop there with its weight, its share, and whether the weight is its own or set for that place; for a region also 1 in N kills from its itemodds. Read-only."),
            E("Rewards", "/zonecontrol bountytable", "list | <name> show | <name> add <wcid> <amount> <weight> | <name> set <id> <wcid> <amount> <weight> | <name> remove <id> | <name> delete", "Item bounty reward tables: the weighted rewards a MYSTERY bounty rolls from when it is done (its weenie names the table). Live - a re-weighted or removed reward reaches every mystery bounty already out there. <name>.<place> overrides <name> at that place: a tier (mystery.t15) or a region (mystery.vod, mystery.t10). A done mystery whose table has nothing to pay waits until it has. Changing it needs Admin and posts the row added, changed or removed to the audit channel."),
            E("Rewards", "/bounty", "[list|all]", "Any player: the bounties where you stand - kills so far, how long until the next one unlocks, or the QB a reward needs - and anything held for you, then your item bounties going (#1-#4, item_bounty_max_active; your Bounty Ledger grows one more slot at each step of item_bounty_ledger_growth, up to #10, each a quest from the Projection of Silas) and how far your ledger is toward its next slot. list/all: every bounty on the server and your progress on each. silas: where you stand in your ledger's quest, and Silas sent for if he should be with you (Developer: silas set <0-4> [count] [slots grown])."),
            E("Rewards", "/bounty", "abandon <#>", "Any player, item bounties: double-click a bounty item and then click your Bounty Ledger to start it in your lowest free slot, #1-#4 (item_bounty_max_active), more as your ledger grows (one more slot at each step of item_bounty_ledger_growth - by default 100 completed bounties for #5, then 500 more for #6, 1,500 for #7, 4,000 for #8, 10,000 for #9 and 25,000 for #10. Each is a quest: your first completed bounty brings the Projection of Silas (item_bounty_silas_wcid), whom only you can see; he follows you until you double-click him and gives the quest, the count starting then; when it is done he comes back, and double-clicking him grows the slot and starts the next quest; the ledger shows how far you are); standing below its tier, in another region, or where kills are too far below your tier to count (/tierdip), use it on the ledger a second time (within item_bounty_confirm_seconds) to confirm. Double-click the ledger to read a page per bounty with its progress; appraise it for a summary. A bounty used on yourself or a ring shows its terms and hands you a ledger if you have none (item_bounty_ledger_wcid; 0 = no ledgers: two uses of the bounty within item_bounty_confirm_seconds start it). Only your own kills count - the top damager (a pet's kill for its owner), never fellows; T11+ kills in the bounty's tier or any higher tier at the tier dip's rate, region (Valley of Death, Thaelaryn Island) kills in full. The reward is paid to your pack when done (held for you when it is full). abandon (also remove, drop) FORFEITS a bounty: the first time it says what would be forfeited; type the same command again within item_bounty_confirm_seconds to do it (doing nothing cancels). A slot is typed 2, #2 or slot 2; the old r1, r2, b1, b2 still work as #1-#4."),
            E("Rewards", "/bounty", "data | sync", "Any player, for the Bounty Tracker window: data = your slots as BOUNTYDATA lines in chat; sync = re-sends your slots to the window with no chat line."),
            E("Rewards", "/bounty", "<player> | abandon <#> <player>", "Admin: an online player's item bounties. abandon works as for a player - type it twice - then tells the player and posts to the audit channel."),
            E("Rewards", "/bounty", "make <wcid> [tier 11-25] | droptable", "Developer: make = a bounty into your pack, made the way loot makes it (its kill count rolled unless it is a mystery); a bounty with no tier of its own takes [tier] (default where you stand, else 11), a region bounty ignores it. droptable = which bounties drop from monsters and each one's share of every place's pool (tiers and regions), with the Zone Control weights (/zonecontrol bountyweight) applied."),
            E("Rewards", "/zonecontrol triune", "[show] | get | on | off | gems on|off | gemloot on|off | skillstop on|off | gembase <n> | drip on|off | dripbase <creature> <item/life> | reload | movestatus | move on|off | reset <day> <hour> [tz] | tier <11-25|all> [floor <kph>] [ceiling <kph>] [slow <weeks>] [fast <weeks>] [points <n>] [gemslow <weeks>] [gemfast <weeks>] [odds <1 in N, 0 = off>] [odds2 <1 in N, T15+ band 2>] | rollattack <0-100> | rollcap <kills/h>", "Hunting rewards: own-tier kills add +1 Creature, Item or Life (T15-T25) or grow all seven together (the T11-T14 aug pool, 'drip'); T15+ attack skills grow straight onto the aug at the gem pace; 'gemloot on' = every hunting gain drops as an earned gem in the top damager's corpse instead (stacks of 1,000, used with a double-click or /usegems); weekly floor / ceiling pace per tier and the weekly reset. Past both weekly bands Creature, Item and Life earn nothing until the reset; the T15+ attack skills keep the second band's pace ('skillstop off', the default; 'skillstop on' = they stop too). Once Creature, Item and Life are full for the tier, the T11-T14 pool and the kill roll add nothing there; the T15+ attack-skill gains (without the kill roll) still grow from the floor up to the tier's ceiling. T11-T14 'odds' = the kill roll: 1 in N kills adds +1 to one of the seven augs (rollattack % to War / Void / Melee / Missile), capped augs re-roll, no weekly bands, rollcap = kills an hour that roll. T15+ 'odds' / 'odds2' = the same roll inside the two weekly bands (band 1, band 2, then band 2's odds for the attack skills only unless 'skillstop on' or 'rollattack 0'), no attack-skill floor; it replaces the Creature / Item / Life rewards and the skill gains. 'tier all odds' / 'odds2' only change tiers whose roll is already on. movestatus / move on|off = the one-time login move of the retired Triune Weave and charm counts onto the augmentations. Changing it needs Admin."),
            E("Rewards", "/triune", "[all]", "Any player: the same as /aug - your augmentations and, while you are in the T11+ lands, this week's hunting rewards (kills, the pace, when the week turns) and how far this tier goes. all: the hunting rewards anywhere."),

            // ── Readiness ─────────────────────────────────────────────────────
            E("Readiness", "/zonecontrol mobcheck", "[<zone>] [<wcid>]", "Is this monster ready in this zone? No wcid = the creature you have selected."),
            E("Readiness", "/zonecontrol mobcheckget", "[<zone>] [--wcid <id>]", "Machine twin of mobcheck ([[ZCMC]]) for the Readiness tab."),

            // ── Dungeons (one-player room dungeons) ─────────────────────────
            E("Dungeons", "/vault", "", "Any player inside a Vaulted Dungeon: how many other players are in it, and who (at most 50 names). Your own name, staff and + characters are left out. One list every 30 seconds; being told you are not in one does not use it up."),
            E("Dungeons", "/zonecontrol dungeon status", "", "Every room of the dungeon you are in (or the one picked in the Dungeon dropdown): who stands in it, reservation, hold."),
            E("Dungeons", "/zonecontrol dungeon list", "", "Every room dungeon the server knows ([[ZCDGL]] lines for the plugin's Dungeon dropdown)."),
            E("Dungeons", "/zonecontrol dungeon select", "here | <source wcid> <variation>", "Point the dungeon tools at a dungeon you are not standing in; here = follow where you stand again."),
            E("Dungeons", "/zonecontrol dungeon entrance", "", "Teleport to the dungeon's entrance: its portal or plate, as placed in the world. Admin."),
            E("Dungeons", "/zonecontrol dungeon goto", "<room>", "Teleport to a room's landing. A plain teleport, no room is claimed. Admin."),
            E("Dungeons", "/zonecontrol dungeon add", "[room]", "New room where you stand; lowest free number, or that one. Variation 3 and up only. Admin."),
            E("Dungeons", "/zonecontrol dungeon remove", "<room>", "Take a room out of the room list - refused while anyone stands in it, holds it or is on the way in. Variation 3 and up only. Admin."),
            E("Dungeons", "/zonecontrol dungeon land", "", "The landing of the room you stand in = exactly here, facing its generator. Makes the room if the cell is none. Admin."),
            E("Dungeons", "/zonecontrol dungeon cell", "<room> <cell>", "Add a cell to a room, or take it out - how a room of several cells is built. Admin."),
            E("Dungeons", "/zonecontrol dungeon place", "player|monster|door <cell> <x> <y> [cell|middle|<door wcid>]", "Place by map pin: landing in the nearest corner (middle = the room's middle), generator at the room middle (cell = the pinned cell's centre), wall in the nearest doorway (a door wcid picks which wall). Admin."),
            E("Dungeons", "/zonecontrol dungeon monster here", "", "The room's generator is placed, or moved, exactly where you stand. Admin."),
            E("Dungeons", "/zonecontrol dungeon nudge", "<guid> <east> <north> [turn degrees]", "Move a placed wall or generator by a small step, or turn it - the Nudge pop-out in the plugin. Admin."),
            E("Dungeons", "/zonecontrol dungeon doors", "", "Every door weenie the Door pin can use ([[ZCDGD]] lines for the plugin's door picker)."),
            E("Dungeons", "/zonecontrol dungeon zoneshare", "on|off", "Everyone in this dungeon shares kill XP, luminance and kill tasks as one fellowship (one character per account). Admin."),
            E("Dungeons", "/zonecontrol dungeon bounty", "on | off | add <wcid> <amount> <kills> <minutes> [qb=N] | set <id> <wcid> <amount> <kills> <minutes> [qb=N] | remove <id>", "Bounty for this dungeon: items every N of a player's own kills, at most once per cooldown. qb=N: only players with at least N QB count toward that reward. Admin."),
            E("Dungeons", "/zonecontrol dungeon state", "", "The [[ZCDG]] data line for the plugin's Dungeons tab."),
            E("Dungeons", "/zonecontrol dungeon map", "", "The [[ZCDGM]] map lines for the plugin's Dungeons tab."),
            E("Dungeons", "/zonecontrol dungeon admin", "on|off", "TEST TOOL: admins count as players. Needs room_assign_test_tools. Admin."),
            E("Dungeons", "/zonecontrol dungeon fill", "here|<room>|random [count]|random leave <n>", "TEST TOOL: fake players that make rooms count as taken. Memory only. Needs room_assign_test_tools. Admin."),
            E("Dungeons", "/zonecontrol dungeon clear", "[room]", "TEST TOOL: remove one fake player, or all of them. Needs room_assign_test_tools. Admin."),
            E("Dungeons", "/zonecontrol dungeon markers", "all [minutes] | clear", "TEST TOOL: a WCID 1 marker on every landing, temporary, never saved. Needs room_assign_test_tools (clear works without). Admin."),
            E("Dungeons", "/zonecontrol dungeon doors show", "[seconds] | clear", "TEST TOOL: one of each door in a row in front of you, named, for a few seconds. Needs room_assign_test_tools (clear works without). Admin."),

            // ── Weapon scaling ────────────────────────────────────────────────
            E("Weapon Scaling", "/weaponscale", "show | enable on|off | tier <t> cap|minwield|minwieldcreature|minwieldlife|minwieldskillcharm <n> | tier add|remove <t> | script <name> kmin|kmax|variance <v> | script <name> ladder <anchorS>|clear | script <name> grade <S..F-> <k> | script sword_ms|dagger_ms hitshare <full> [half] [fast] | script add|remove <name> | grade ... | kc min|max <v> | sync on|off | reset | reload | tighten", "Weapon aug-scaling config."),

            // ── Character forge ───────────────────────────────────────────────
            E("Character", "/testchar", "T0 | set attrs|vitals|level|enl|augs|charms|raugs <csv> | apply skills,spells,aetheria,manastone | extra <keys> | save | report | gems | charms | print <wcid>", "Test-character builder behind the Character tab."),
            E("Character", "/asforge", "<piece|suit|jewel|all> [tier 10-25] [cards:...] | premade <tier 10-25> <avg|bis> [force]", "Forge test armor / jewelry; premade = the 18-piece suit at a tier's Avg or BiS."),
            E("Character", "/wsforge", "<class|all> [quality 0-1000] [element] [tier 10-25] [cards:key=val,...] [bag] [force]", "Forge one Weapon Scaling test weapon (or a full set)."),

            // Retail admin / session commands (@cloak, @smite, /createliveops, /clearcache ...) are NOT listed
            // here (owner 2026-09-03: "not zc stuff - just normal admin commands").
        };

        /// <summary>Groups in first-seen order, for the prose form.</summary>
        public static IEnumerable<string> Groups => All.Select(e => e.Group).Distinct();

        private static string Wire(string s) => (s ?? "").Replace('~', '-');

        /// <summary>One [[ZCHELP]] line per entry: "[[ZCHELP]]i~n~group~command~usage~description" - '~' separated
        /// so usage strings keep their '|' alternatives readable; the plugin splits on '~' at most 6 ways.</summary>
        public static IEnumerable<string> WireLines()
        {
            var n = All.Length;
            for (var i = 0; i < n; i++)
            {
                var e = All[i];
                yield return new StringBuilder("[[ZCHELP]]").Append(i).Append('~').Append(n).Append('~')
                    .Append(Wire(e.Group)).Append('~').Append(Wire(e.Command)).Append('~')
                    .Append(Wire(e.Usage)).Append('~').Append(Wire(e.Description)).ToString();
            }
        }
    }
}
