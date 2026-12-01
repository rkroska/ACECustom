import type { BeyondRetailData } from './beyondRetailApi'

/**
 * The words on the Beyond Retail page. Numbers never go in here: anything that is a tuning value comes from
 * /api/beyond-retail (BeyondRetailController) through the `facts` functions, so the page always matches the live
 * server. Keep earn odds, kill-rate bands, conversion ratios and similar exploit-relevant detail OFF this page.
 */

export type CategoryId = 'progression' | 'economy' | 'crafting' | 'pets' | 'combat' | 'activities' | 'qol'

export const CATEGORIES: { id: CategoryId; label: string; color: string }[] = [
  { id: 'progression', label: 'Progression', color: 'violet' },
  { id: 'economy', label: 'Economy', color: 'amber' },
  { id: 'combat', label: 'Endgame & Gear', color: 'rose' },
  { id: 'pets', label: 'Pets', color: 'emerald' },
  { id: 'crafting', label: 'Crafting & Looks', color: 'sky' },
  { id: 'activities', label: 'Activities', color: 'orange' },
  { id: 'qol', label: 'Quality of Life', color: 'teal' },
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
    levels: 'Levels 50 - 275',
    blurb: 'All the retail quests, dungeons and gear are here. On the way to 275 you pick up luminance and keys and store them in the bank, and you can start catching pets.',
  },
  {
    id: 'enlighten',
    label: 'Enlightenment',
    levels: 'Level 275, again and again',
    blurb: 'In retail the road ended at 275. Here you can Enlighten: go back to level 1 with a permanent bonus, then climb again. It has no cap, and every enlightenment makes the next run faster and your character stronger.',
  },
  {
    id: 'endgame',
    label: 'Retail endgame',
    levels: 'Tiers 8 - 10',
    blurb: 'The hardest retail content and its loot, as you remember it. It is also where you build up the augmentations you need to take the next step.',
  },
  {
    id: 'beyond',
    label: 'Beyond retail',
    levels: 'Tiers 11+',
    blurb: 'New difficulty tiers past anything retail had. Each has its own zones, monsters and rewards: perfect-roll rares, levelled charms, bounties, forged weapons and pets that fight at your side.',
  },
]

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
  /** The live feature switch that must be on for the card to show. */
  feature?: keyof BeyondRetailData['features']
  /** A portal page with more. */
  more?: { label: string; to: string }
}

const pct = (x: number) => `${+(x * 100).toFixed(2)}%`
const big = (n: number) => n.toLocaleString('en-US')
const short = (n: number) => {
  if (n >= 1e12) return `${+(n / 1e12).toFixed(1)} trillion`
  if (n >= 1e9) return `${+(n / 1e9).toFixed(1)} billion`
  if (n >= 1e6) return `${+(n / 1e6).toFixed(1)} million`
  return big(n)
}

export const SYSTEMS: SystemCard[] = [
  // ---- Progression -------------------------------------------------------------------------------
  {
    id: 'enlightenment',
    name: 'Unlimited Enlightenment',
    category: 'progression',
    stage: 'enlighten',
    feature: 'enlightenment',
    pitch: 'Reach 275, go back to level 1 with a permanent bonus, and do it again. There is no cap.',
    retail: 'Enlightenment came late in retail and only went a handful of ranks.',
    here: 'You can enlighten as often as you can earn it. Each rank adds bonus XP, extra skills and vitality, and more damage. You keep your stats, augmentations, spells and unspent XP. Higher ranks ask for luminance and rarer tokens, and the big milestone ranks have gates of their own.',
    facts: d => [`+${pct(d.numbers.enlightenmentXpPerLevel)} XP from every enlightenment, stacking`, 'No level cap and no enlightenment cap'],
    commands: ['/enlighten'],
    links: ['luminance', 'coins', 'questbonus'],
  },
  {
    id: 'questbonus',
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
    name: 'The Bank',
    category: 'economy',
    stage: 'start',
    feature: 'bank',
    pitch: 'A real bank: deposit, withdraw and send currency to any character, anywhere.',
    retail: 'You carried everything or filled up storage chests.',
    here: 'Store pyreals, luminance, keys, Enlightened Coins and trade notes on your account, and send them to anyone with one command. Coins dropped by your kills can go straight into your bank, and fees for services are taken from it, so you stop hauling pyreals around.',
    commands: ['/bank', '/b d a', '/b w p 10m', '/b t p 5m <character>'],
    links: ['coins', 'luminance'],
  },
  {
    id: 'coins',
    name: 'Enlightened Coins & Tokens',
    category: 'economy',
    stage: 'enlighten',
    pitch: 'New endgame currencies that turn high-level loot into progress.',
    retail: 'Did not exist.',
    here: 'Enlightened Coins come from turning endgame loot such as Aetheria and trinkets in. Enlightenment Tokens and Prestige Coins come from the endgame. Together they pay for enlightenment milestones, charms and other endgame goals, and all of them can be stored in the bank.',
    commands: ['/bank', '/clap all'],
    links: ['enlightenment', 'charms', 'bank'],
  },
  {
    id: 'powerball',
    name: 'Powerball',
    category: 'economy',
    stage: 'road',
    feature: 'powerball',
    pitch: 'A weekly server lottery paid out in luminance.',
    retail: 'Did not exist.',
    here: 'Buy quick-pick tickets with banked luminance and wait for the weekly draw.',
    facts: d => [`Tickets cost ${short(d.numbers.powerballTicketLuminance)} luminance`],
    commands: ['/powerball', '/powerball buy <qty>'],
    links: ['bank'],
  },

  // ---- Endgame & gear ----------------------------------------------------------------------------
  {
    id: 'tiers',
    name: 'Tiers 11 and up',
    category: 'combat',
    stage: 'beyond',
    feature: 'zoneTiers',
    pitch: 'New difficulty tiers past retail, each with its own zones, monsters and rewards.',
    retail: 'Tier 8 was the top of retail loot.',
    here: 'Zones across Dereth run at higher tiers with tougher monsters and better rewards. Your augmentations decide which tiers you can fight in, so every tier is a real step up. Hunting below your tier pays less, which keeps everyone moving forward instead of farming easy spots.',
    facts: d => [`Tiers ${d.numbers.tierMin} to ${d.numbers.tierMax}`],
    commands: ['/tierdip'],
    links: ['luminance', 'rares', 'charms', 'bounties'],
  },
  {
    id: 'rares',
    name: 'Pristine & Ascendant Rares',
    category: 'combat',
    stage: 'beyond',
    feature: 'rares',
    pitch: 'Very rare drops with every roll at its maximum.',
    retail: 'Rares were fixed named items.',
    here: 'Any kill in the new tiers has a tiny chance to turn a drop into a Pristine item, with every stat at the best it can roll for that tier. Ascendant items are rarer still and roll as if they came from the tier above. They are the chase items of the endgame.',
    links: ['tiers'],
  },
  {
    id: 'charms',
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
    name: 'Pet Bond & Potency',
    category: 'pets',
    stage: 'beyond',
    feature: 'petBond',
    pitch: 'Pets that grow with you and keep up in the endgame.',
    retail: 'Did not exist.',
    here: 'Your bonded pet levels up its bond from the damage it deals and becomes steadier and stronger. Savage Echo crystals dropped from your pet\'s kills train extra Potency into it.',
    facts: d => [`Bond goes up to level ${big(d.numbers.petBondLevelCap)}`],
    links: ['pets', 'breeding'],
    more: { label: 'Bond & Potency guide', to: '/pets/bond' },
  },
  {
    id: 'breeding',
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
    name: 'Vaulted Dungeons & Auto Fellowship',
    category: 'activities',
    stage: 'road',
    pitch: 'Private rooms nobody can steal from, and easy grouping.',
    retail: 'Busy spots meant waiting for spawns or fighting over them.',
    here: 'Room portals put you in your own copy of a hunting room. In shared hunting areas you are added to the local fellowship automatically, so everyone nearby shares XP without any setup.',
    commands: ['/vault', '/autofellow on|off'],
  },
  {
    id: 'games',
    name: 'Blackjack Tables',
    category: 'activities',
    stage: 'start',
    pitch: 'Play blackjack alone or with your fellowship.',
    retail: 'Did not exist.',
    here: 'Bet against the house solo, or sit the whole fellowship at one table.',
    commands: ['/blackjack <bet>', '/fblackjack <bet>'],
  },
  {
    id: 'leaderboards',
    name: 'Leaderboards',
    category: 'activities',
    stage: 'start',
    pitch: 'See where you stand in QB, level, enlightenment, pets and more.',
    retail: 'Did not exist.',
    here: 'Boards rank Quest Bonus, level, enlightenment, augmentations, bank, pets, shinies, mutations and more. You can see them in game and on the web portal, and inactive accounts are left off.',
    commands: ['/top qb', '/top enl', '/top pets'],
    links: ['questbonus', 'pets'],
  },

  // ---- Quality of life ---------------------------------------------------------------------------
  {
    id: 'lifestone',
    name: 'Personal Lifestone',
    category: 'qol',
    stage: 'road',
    feature: 'personalLifestone',
    pitch: 'Set a lifestone anywhere you are about to hunt.',
    retail: 'You bound at fixed lifestones only.',
    here: 'A carried stone raises a lifestone right where you stand for a short time, so you can bind next to the dungeon you are about to run.',
  },
  {
    id: 'qol',
    name: 'Everyday Fixes',
    category: 'qol',
    stage: 'start',
    pitch: 'Small things that save time every session.',
    retail: 'Stuck characters meant a petition and a wait.',
    here: 'Commands fix a stuck character, clear a stuck casting state and list your corpses. Patch notes are in game and on the web. Universal masteries let any build use the weapon it likes.',
    commands: ['/unstuck', '/fixbusy', '/corpses', '/patchnotes'],
  },
]

/** How the big systems feed each other: each loop reads left to right. */
export const LOOPS: { title: string; steps: string[] }[] = [
  { title: 'The leveling loop', steps: ['questbonus', 'enlightenment', 'luminance'] },
  { title: 'The endgame loop', steps: ['luminance', 'tiers', 'rares', 'forge'] },
  { title: 'The pet loop', steps: ['pets', 'bond', 'breeding'] },
  { title: 'The currency loop', steps: ['tiers', 'coins', 'bank', 'charms'] },
]
