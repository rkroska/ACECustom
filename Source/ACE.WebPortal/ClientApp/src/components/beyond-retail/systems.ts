import type { BeyondRetailData } from './beyondRetailApi'
import { SERVER_LINKS } from './links'

/**
 * The words on the Beyond Retail page. Numbers never go in here: anything that is a tuning value comes from
 * /api/beyond-retail (BeyondRetailController) through the `facts` functions, so the page always matches the live
 * server. Keep earn odds, kill-rate bands, conversion ratios and similar exploit-relevant detail OFF this page.
 */

export type CategoryId = 'progression' | 'economy' | 'crafting' | 'pets' | 'combat' | 'community'

/** Game icon ids (Icon DID) for the art, served by /api/icon/{id} from the client DAT. */
export const CATEGORIES: { id: CategoryId; label: string; color: string; icon: number; blurb: string }[] = [
  { id: 'progression', label: 'Progression', color: 'violet', icon: 100673788, blurb: 'Level, enlighten and level again. Everything you do makes the next character faster.' },
  { id: 'economy', label: 'Economy', color: 'amber', icon: 100673377, blurb: 'A real bank and new currencies that turn endgame loot into progress.' },
  { id: 'combat', label: 'Endgame & Gear', color: 'rose', icon: 100686710, blurb: 'New tiers far past retail, with chase loot and abilities to match.' },
  { id: 'pets', label: 'Pets', color: 'emerald', icon: 100670841, blurb: 'Capture monsters, bond with them, breed them, and fight side by side.' },
  { id: 'crafting', label: 'Looks', color: 'sky', icon: 100670264, blurb: 'Wear the best stats and still look exactly how you want.' },
  { id: 'community', label: 'Community & Convenience', color: 'teal', icon: 100693301, blurb: 'Live events, leaderboards, private rooms, and a team that keeps building.' },
]

export type StageId = 'start' | 'road' | 'enlighten' | 'endgame' | 'beyond'

export const STAGES: { id: StageId; label: string; levels: string; blurb: string }[] = [
  {
    id: 'start',
    label: 'Day one',
    levels: 'Level 1+',
    blurb: 'You arrive in a Dereth that plays like the one you remember, with a few things that make life easier from the first hour. Every quest your account finishes starts adding to a permanent XP bonus.',
  },
  {
    id: 'road',
    label: 'The retail road',
    levels: 'Up to level 275',
    blurb: 'All the retail quests, dungeons and gear are here. On the way to 275 you pick up luminance and keys and store them in the bank, and you can start catching pets.',
  },
  {
    id: 'enlighten',
    label: 'Enlightenment',
    levels: 'Again and again',
    blurb: 'In retail the road ended at the level cap. Here you can Enlighten: go back to level 1 with a permanent bonus, then climb again. The cap is raised as new releases come out, and every enlightenment makes the next run faster and your character stronger.',
  },
  {
    id: 'endgame',
    label: 'The late game',
    levels: 'Tiers 9 - 10 (new)',
    blurb: 'Retail stopped at tier 8. Here the Valley of Death was remade as tier 9 and a whole tier 10 was added on top, with loot to match. This is also where you build up the augmentations you need to take the next step.',
  },
  {
    id: 'beyond',
    label: 'Beyond retail',
    levels: 'Tiers 11 and up',
    blurb: 'New difficulty tiers past anything retail had. Each has its own zones, monsters and rewards: perfect-roll rares, levelled charms, bounties, forged weapons and pets that fight at your side.',
  },
]

type FeatureKey = keyof BeyondRetailData['features']

export interface SystemCard {
  id: string
  name: string
  category: CategoryId
  stage: StageId
  /** One line a new player gets at a glance. */
  pitch: string
  /** What retail had. */
  retail: string
  /** What it is here, in plain words. */
  here: string
  /** Optional live numbers, as short lines. Return [] when there is nothing to show. */
  facts?: (d: BeyondRetailData) => string[]
  /** In-game commands worth knowing. */
  commands?: string[]
  /** Systems this one feeds or relies on (ids). */
  links?: string[]
  /** The live feature switch that must be on for the card to show; with a list, any one of them. */
  feature?: FeatureKey | FeatureKey[]
  /** Changes to the card once the live switches are known (for a card that covers more than one switch). */
  live?: (d: BeyondRetailData) => Partial<SystemCard>
  /** Game icon id (Icon DID), shown through /api/icon/{id}. */
  icon: number
  /** True keeps the card off the page (not released yet). */
  hidden?: boolean
  /** A portal page with more. */
  more?: { label: string; to: string }
}

const pct = (x: number) => `${+(x * 100).toFixed(2)}%`
const big = (n: number) => n.toLocaleString('en-US')

export const SYSTEMS: SystemCard[] = [
  // ---- Progression -------------------------------------------------------------------------------
  {
    id: 'enlightenment',
    icon: 100667330,
    name: 'Enlightenment, Far Past Retail',
    category: 'progression',
    stage: 'enlighten',
    feature: 'enlightenment',
    pitch: `Go back to level 1 with a permanent bonus and climb again, up to ${SERVER_LINKS.enlightenmentCap} times, with more added in future releases.`,
    retail: 'Enlightenment came late in retail and only went a handful of ranks.',
    here: 'You can enlighten as often as you can earn it. Each rank adds bonus XP, extra skills and vitality, and more damage. You keep your stats, augmentations, spells and unspent XP. Higher ranks ask for luminance and rarer tokens, and the big milestone ranks have gates of their own.',
    facts: d => [`+${pct(d.numbers.enlightenmentXpPerLevel)} XP from every enlightenment, stacking`, `Enlighten up to ${SERVER_LINKS.enlightenmentCap} times today, raised in future releases`],
    commands: ['/enlighten'],
    links: ['luminance', 'coins', 'questbonus'],
  },
  {
    id: 'questbonus',
    icon: 100676673,
    name: 'Quest Bonus (QB)',
    category: 'progression',
    stage: 'start',
    feature: 'questBonus',
    pitch: 'Every quest your account finishes makes every character on it level faster, permanently.',
    retail: 'Quests gave their reward and that was all.',
    here: 'The server counts each different quest finished by any character on your account. That count is a permanent XP bonus for all your characters, so alts and new characters start ahead. It also climbs a leaderboard and unlocks Deeds.',
    facts: d => [`+${pct(d.numbers.questBonusXpPerQuest)} XP for each quest completed`],
    commands: ['/qb', '/qb list'],
    links: ['deeds', 'enlightenment', 'leaderboards'],
  },
  {
    id: 'deeds',
    icon: 100671679,
    name: 'Deeds',
    category: 'progression',
    stage: 'endgame',
    feature: 'deeds',
    pitch: 'Quest Bonus milestones that unlock permanent buffs and special effects.',
    retail: 'Did not exist.',
    here: 'As your account QB grows you unlock Deed tiers. Each tier adds always-on buffs and, higher up, special effects such as a healing burst or one chance to cheat death. A Deed never replaces a stronger buff from your own gear.',
    facts: d => [`${d.numbers.deedsMaxTier} tiers, one every ${big(d.numbers.deedsQbPerTier)} QB`],
    commands: ['/deeds', '/deeds list'],
    links: ['questbonus'],
  },
  {
    id: 'luminance',
    icon: 100671683,
    name: 'Luminance & Augmentations',
    category: 'progression',
    stage: 'endgame',
    pitch: 'Augmentations far past the retail limits, earned by hunting.',
    retail: 'A short list of luminance auras with low caps.',
    here: 'Luminance can be stored in the bank and is spent on enlightenment and more. On top of that you keep raising augmentations for Creature, Item, Life, War, Void, Melee and Missile, into the thousands. You earn them by hunting at your own tier, and they decide how far into the new tiers you can push.',
    commands: ['/aug', '/triune'],
    links: ['tiers', 'enlightenment', 'bank'],
  },

  // ---- Economy -----------------------------------------------------------------------------------
  {
    id: 'bank',
    icon: 100672159,
    name: 'The Bank',
    category: 'economy',
    stage: 'start',
    feature: 'bank',
    pitch: 'An account-wide bank: deposit, withdraw and send currency to any character, anywhere.',
    retail: 'You carried everything or filled up storage chests.',
    here: 'Store pyreals, luminance, keys, Enlightened Coins and trade notes on your account, and send them to anyone with one command. Coins dropped by your kills can go straight into your bank, and fees for services are taken from it, so you stop hauling pyreals around.',
    commands: ['/bank', '/b d a', '/b w p 10m', '/b t p 5m <character>'],
    links: ['coins', 'luminance'],
  },
  {
    id: 'coins',
    icon: 100690337,
    name: 'Enlightened Coins & Tokens',
    category: 'economy',
    stage: 'enlighten',
    pitch: 'Three new currencies that turn endgame hunting into progress.',
    retail: 'Did not exist.',
    here: 'Enlightened Coins: turn in endgame loot such as Aetheria and trinkets. Enlightenment Tokens: earned in the endgame and asked for by the higher enlightenments. Prestige Coins: earned from kills in the new tiers and spent levelling your charms. All three can be stored in the bank.',
    commands: ['/bank', '/clap all'],
    links: ['enlightenment', 'charms', 'bank'],
  },

  // ---- Endgame & gear ----------------------------------------------------------------------------
  {
    id: 'tiers',
    icon: 100693001,
    name: 'Tiers 11 and up',
    category: 'combat',
    stage: 'beyond',
    feature: 'zoneTiers',
    pitch: 'New difficulty tiers past retail, each with its own zones, monsters and rewards.',
    retail: 'Tier 8 was the top of retail.',
    here: 'After remaking the Valley of Death as tier 9 and adding tier 10, the server opened tiers 11 to 25. Zones across Dereth run at these tiers with tougher monsters and better rewards. Your augmentations decide which tiers you can fight in, so every tier is a real step up. Hunting below your tier pays less, so the best rewards are always at your own tier.',
    facts: d => [`Tiers ${d.numbers.tierMin} to ${d.numbers.tierMax}`],
    commands: ['/tierdip'],
    links: ['luminance', 'rares', 'charms', 'bounties'],
  },
  {
    id: 'rares',
    icon: 100693328,
    name: 'Pristine & Ascendant Rares',
    category: 'combat',
    stage: 'beyond',
    feature: 'rares',
    pitch: 'A new family of rares, made for tiers 11 and up.',
    retail: 'Rares were fixed named items, and none were made for the tiers that came later.',
    here: 'Any kill in the new tiers has a tiny chance to turn a drop into a Pristine item, with every stat at the best it can roll for that tier. Ascendant items are rarer still and roll as if they came from the tier above. They are the chase items of the endgame.',
    links: ['tiers'],
  },
  {
    id: 'charms',
    icon: 100670801,
    name: 'Levelled Charms',
    category: 'combat',
    stage: 'beyond',
    pitch: 'Abilities you level up that change how your build fights.',
    retail: 'Did not exist.',
    here: 'Charms add new abilities in the new tiers: extra arrows, war bolts that jump between monsters, void damage that spreads, wider melee cleaves, armour-breaking dual wield and shield arcs. You level them up with Prestige Coins earned from your kills.',
    links: ['coins', 'tiers'],
  },
  {
    id: 'bounties',
    icon: 100672190,
    name: 'Bounties & Kill Rewards',
    category: 'combat',
    stage: 'beyond',
    pitch: 'Hunting contracts and reward drops that give your hunt a goal.',
    retail: 'Kill tasks were fixed NPC quests.',
    here: 'Bounty items name a target, a tier and a kill count. Start one at the Bounty Ledger and claim your reward when it is done. Many zones also hand out reward items to whoever does the most damage every so many kills.',
    commands: ['/bounty'],
    links: ['tiers'],
  },

  // ---- Pets --------------------------------------------------------------------------------------
  {
    id: 'pets',
    icon: 100690688,
    name: 'Monster Capture',
    category: 'pets',
    stage: 'road',
    feature: 'pets',
    pitch: 'Catch monsters and fight with them at your side.',
    retail: 'Summoning gems made generic creatures.',
    here: 'Weaken a monster and capture its essence with a lens. Put that essence in your summoning device and your pet takes its look. Collect rare shiny colours, fill your pet log and climb the pet leaderboards.',
    commands: ['/pets', '/shinies'],
    links: ['bond', 'breeding'],
    more: { label: 'Pet Guide', to: '/pets' },
  },
  {
    id: 'bond',
    icon: 100671751,
    name: 'Pet Bond & Potency',
    category: 'pets',
    stage: 'beyond',
    feature: ['petBond', 'petPotency'],
    live: d => !d.features.petPotency
      ? { name: 'Pet Bond', here: 'Your bonded pet levels up its bond from the damage it deals and becomes steadier and stronger.' }
      : !d.features.petBond
        ? { name: 'Pet Potency', pitch: 'Pets you can train to keep up in the endgame.', here: 'Savage Echo crystals dropped from your pet\'s kills train extra Potency into it.' }
        : {},
    pitch: 'Pets that grow with you and keep up in the endgame.',
    retail: 'Did not exist.',
    here: 'Your bonded pet levels up its bond from the damage it deals and becomes steadier and stronger. Savage Echo crystals dropped from your pet\'s kills train extra Potency into it.',
    links: ['pets', 'breeding'],
    more: { label: 'Bond & Potency guide', to: '/pets/bond' },
  },
  {
    id: 'breeding',
    icon: 100667460,
    name: 'Pet Breeding',
    category: 'pets',
    stage: 'beyond',
    feature: 'breeding',
    pitch: 'Breed two pets for a baby that may mutate into a stronger, one-of-a-kind colour.',
    retail: 'Did not exist.',
    here: 'Take a pair of well-bonded pets to the Seedy Motel and dance. The baby grows up as you hunt with it, and some litters mutate into better stats or a new colour nobody else has.',
    links: ['pets', 'bond'],
    more: { label: 'Breeding guide', to: '/pets/breeding' },
  },

  // ---- Crafting & looks --------------------------------------------------------------------------
  {
    id: 'forge',
    icon: 100686710,
    hidden: true, // not released yet: flip to show it
    name: 'Blacksmithing',
    category: 'crafting',
    stage: 'beyond',
    feature: 'forge',
    pitch: 'Merge two weapons into a better one, then hone, dye and unbind it.',
    retail: 'Tinkering and imbues only.',
    here: 'Give a forge smith two weapons of the same kind and get back one weapon that takes the better of each. Hone stones raise it further, dyes recolour it fully, and unbinding oil frees a bonded item.',
    links: ['dressing', 'rename'],
  },
  {
    id: 'dressing',
    icon: 100690891,
    name: 'Dressing Room',
    category: 'crafting',
    stage: 'road',
    feature: 'dressingRoom',
    pitch: 'Wear the best stats and still look the way you want.',
    retail: 'Tailoring kits, one look transfer at a time.',
    here: 'Show an attendant the armour whose look you like and they lock it in for that slot. From then on you can wear any gear you want and still look the way you chose. Nothing you show them is used up or changed.',
    more: { label: 'Dressing Room guide', to: '/dressing-room' },
    links: ['tailoring'],
  },
  {
    id: 'tailoring',
    icon: 100670494,
    name: 'Tailoring, Size Stones & Pet Looks',
    category: 'crafting',
    stage: 'road',
    pitch: 'More ways to make your gear and pets your own.',
    retail: 'Basic tailoring kits.',
    here: 'Tailoring works as in retail, with more on top: Size Stones make a weapon or shield look bigger or smaller, and a Pet Tailoring Kit moves one pet\'s whole look onto another.',
    links: ['dressing', 'pets'],
  },
  {
    id: 'rename',
    icon: 100693217,
    name: 'Name Your Weapon',
    category: 'crafting',
    stage: 'beyond',
    feature: 'itemRename',
    pitch: 'Give your favourite weapon a name of its own.',
    retail: 'Did not exist.',
    here: 'Select a weapon or caster and ask for a new name. Staff approve it, and if they turn it down the fee goes back to your bank. Your pets can be named too.',
    commands: ['@item-name <name>', '@pet-name <name>'],
    links: ['forge'],
  },

  // ---- Activities --------------------------------------------------------------------------------
  {
    id: 'vaults',
    icon: 100668437,
    name: 'Vaulted Dungeons & Auto Fellowship',
    category: 'community',
    stage: 'road',
    pitch: 'Private rooms nobody can steal from, and easy grouping.',
    retail: 'Busy spots meant waiting for spawns or fighting over them.',
    here: 'Room portals put you in your own copy of a hunting room. In shared hunting areas you are added to the local fellowship automatically, so everyone nearby shares XP without any setup.',
    commands: ['/vault', '/autofellow on|off'],
  },
  {
    id: 'leaderboards',
    icon: 100671514,
    name: 'Leaderboards',
    category: 'community',
    stage: 'start',
    pitch: 'See where you stand in QB, level, enlightenment, pets and more.',
    retail: 'Did not exist.',
    here: 'Boards rank Quest Bonus, level, enlightenment, augmentations, bank, pets, shinies, mutations and more. You can see them in game and on the web portal, and inactive accounts are left off.',
    commands: ['/top qb', '/top enl', '/top pets'],
    links: ['questbonus', 'pets'],
  },

  {
    id: 'events',
    icon: 100671217,
    name: 'Live Events',
    category: 'community',
    stage: 'start',
    pitch: 'Regular events run by staff, where everyone can join in.',
    retail: 'Live events were rare, story-driven and over quickly.',
    here: 'Staff run live events throughout the month: games, races, hunts and other contests where players of any level can take part and win event rewards. Watch the Discord for the next one.',
    links: ['leaderboards'],
  },

  // ---- Quality of life ---------------------------------------------------------------------------
  {
    id: 'lifestone',
    icon: 100674860,
    name: 'Personal Lifestone',
    category: 'community',
    stage: 'road',
    feature: 'personalLifestone',
    pitch: 'Set a lifestone anywhere you are about to hunt.',
    retail: 'You bound at fixed lifestones only.',
    here: 'A carried stone raises a lifestone right where you stand for a short time, so you can bind next to the dungeon you are about to run.',
  },
  {
    id: 'qol',
    icon: 100668117,
    name: 'Active Development',
    category: 'community',
    stage: 'start',
    pitch: 'A team that is still building, and listens.',
    retail: 'Retail updates ended when the servers closed.',
    here: 'The developers are active and the server changes all the time. New content, fixes and balance passes land regularly, and many of them start as player feedback. Every change is written up in the patch notes, in game and on the web.',
    commands: ['/patchnotes'],
    more: { label: 'Patch notes', to: '/patch-notes' },
  },
]

/** How the big systems feed each other: each loop reads left to right. */
export const LOOPS: { title: string; steps: string[] }[] = [
  { title: 'The leveling loop', steps: ['questbonus', 'enlightenment', 'luminance'] },
  { title: 'The endgame loop', steps: ['luminance', 'tiers', 'rares', 'forge'] },
  { title: 'The pet loop', steps: ['pets', 'bond', 'breeding'] },
  { title: 'The currency loop', steps: ['tiers', 'coins', 'bank', 'charms'] },
]

/** True when the card's switch is on (any one of a list). */
export function featureOn(feature: FeatureKey | FeatureKey[] | undefined, d: BeyondRetailData): boolean {
  if (!feature) return true
  return (Array.isArray(feature) ? feature : [feature]).some(k => d.features[k])
}
