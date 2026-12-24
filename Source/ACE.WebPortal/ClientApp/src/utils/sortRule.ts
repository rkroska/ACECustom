/** A strongbox's sort rule as text, "t16 acid bows high". The server reads and checks it (VaultManager.SortRules.cs); this only edits its words. */

export const ORDER_WORDS = ['high', 'low', 'kind']
/** Items with no tier: T10 and lower carry none. */
export const NO_TIER = 'notier'
/** owner 12-14: "IE only 3 enabled to be checked". A word for several ("All melee") is one. */
export const MAX_KINDS = 3

const SHOWN: Record<string, string> = {
  high: 'Highest first', low: 'Lowest first', kind: 'By damage and slot', twohanded: 'Two-handed', keys: 'Keys and notes', weapons: 'All weapons',
  melee: 'All melee', missile: 'All missile', armor: 'All armor', jewelry: 'All jewelry', other: 'Everything else',
  crossbows: 'Xbows', auggems: 'Aug gems', notier: 'No tier',
}

const TIER = /^t(\d+)(\+|-t?(\d+))?$/
const MISSILE = ['bows', 'crossbows', 'thrown']
const MELEE = ['swords', 'axes', 'maces', 'spears', 'daggers', 'staves', 'unarmed', 'twohanded']
/** The words that stand for several others. */
const MEANS: Record<string, string[]> = {
  weapons: ['melee', 'missile', ...MISSILE, 'casters', ...MELEE], melee: MELEE, missile: MISSILE,
  armor: ['helms', 'chest', 'girth', 'pauldrons', 'bracers', 'gauntlets', 'tassets', 'greaves', 'boots'],
  jewelry: ['necklaces', 'bracelets', 'rings', 'trinkets'],
}
const means = (word: string, other: string) => MEANS[word]?.includes(other) ?? false
/** Picking it takes the place of a word the rule has ("All weapons" for "Bows"), so it adds no kind. */
export const replacesOne = (text: string, word: string) => ruleWords(text).some(w => means(w, word) || means(word, w))
/** It stands for others ("All weapons"). */
export const isAllWord = (word: string) => word in MEANS

/** Its words, each once. A part of a name ("name:dark heart") is one word. */
export function ruleWords(text: string): string[] {
  const words = [...text.matchAll(/"([^"]*)"|([^\s,"]+)/g)].map(m => {
    const word = m[1] !== undefined && !/^name:/i.test(m[1]) ? `name:${m[1]}` : m[1] ?? m[2]
    return /^name:/i.test(word) ? `name:${word.slice(5)}` : word.toLowerCase()
  })
  return [...new Set(words)]
}

const ruleText = (words: string[]) => words.map(w => /[ ,]/.test(w) ? `"${w}"` : w).join(' ')

/** The same rule, whatever the order of its words. */
export function sameRule(a: string, b: string): boolean {
  const plain = (text: string) => JSON.stringify([tiersOf(text), ruleWords(text).filter(w => !TIER.test(w)).map(w => w.toLowerCase()).sort()])   // "t11-t12" is "t11 t12"
  return plain(a) === plain(b)
}

/** A word on or off. One order at a time. */
export function toggleWord(text: string, word: string): string {
  const words = ruleWords(text)
  if (words.includes(word)) return ruleText(words.filter(w => w !== word))
  return ruleText([...words.filter(w => !(ORDER_WORDS.includes(word) && ORDER_WORDS.includes(w))), word])
}

/** The server takes no rule that says only an order. */
export const withoutLoneOrder = (text: string) => ruleWords(text).every(w => ORDER_WORDS.includes(w)) ? '' : text

/** Adds a word for what an item is. The words it stands for, and those that stand for it, give way: "All weapons" or "Bows", not both. */
const addKind = (text: string, word: string) => ruleText([...ruleWords(text).filter(w => w !== word && !means(w, word) && !means(word, w)), word])
export const toggleKind = (text: string, word: string) => ruleWords(text).includes(word) ? toggleWord(text, word) : addKind(text, word)

/** The tiers a rule names. andHigher = the last of them, and every tier above it. */
export function tiersOf(text: string): { tiers: number[]; andHigher: boolean } {
  const tiers = new Set<number>()
  let from = Infinity
  for (const word of ruleWords(text)) {
    const m = word.match(TIER)
    if (!m) continue
    const one = Number(m[1])
    const other = Number(m[3] ?? m[1])
    if (m[2] === '+') from = Math.min(from, one)
    else for (let t = Math.min(one, other); t <= Math.max(one, other); t++) tiers.add(t)
  }
  const picked = [...tiers].filter(t => t < from).sort((a, b) => a - b)
  return from < Infinity ? { tiers: [...picked, from], andHigher: true } : { tiers: picked, andHigher: false }
}

function withTiers(text: string, tiers: number[], andHigher: boolean): string {
  const sorted = [...tiers].sort((a, b) => a - b)
  return ruleText([...sorted.map((t, n) => `t${t}${andHigher && n === sorted.length - 1 ? '+' : ''}`), ...ruleWords(text).filter(w => !TIER.test(w))])
}

/** The rule takes the tier already, as one of those above its highest. */
export const isAbove = (text: string, tier: number) => {
  const { tiers, andHigher } = tiersOf(text)
  return andHigher && tier > tiers[tiers.length - 1]
}
export function toggleTier(text: string, tier: number): string {
  const { tiers, andHigher } = tiersOf(text)
  if (isAbove(text, tier)) return text
  const last = tiers[tiers.length - 1] === tier   // "and higher" belongs to it
  return withTiers(text, tiers.includes(tier) ? tiers.filter(t => t !== tier) : [...tiers, tier], andHigher && !last)
}

export function toggleHigher(text: string): string {
  const { tiers, andHigher } = tiersOf(text)
  return withTiers(text, tiers, !andHigher)
}

export function shownWord(word: string): string {
  if (word.startsWith('name:')) return `"${word.slice(5)}"`
  const tiers = word.match(TIER)
  if (tiers) return tiers[2] === '+' ? `T${tiers[1]} and higher` : tiers[3] ? `T${tiers[1]} to T${tiers[3]}` : `T${tiers[1]}`
  return SHOWN[word] ?? word[0].toUpperCase() + word.slice(1)
}
