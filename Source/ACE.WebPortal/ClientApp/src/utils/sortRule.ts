/** A strongbox's sort rule as text, "t16 acid bows high". The server reads and checks it (VaultManager.SortRules.cs); this only edits its words. */

export const ORDER_WORDS = ['high', 'low', 'kind']

const SHOWN: Record<string, string> = {
  high: 'Highest first', low: 'Lowest first', kind: 'By damage and slot', twohanded: 'Two-handed', keys: 'Keys and notes', weapons: 'All weapons',
  melee: 'All melee', missile: 'All missile', armor: 'All armor', jewelry: 'All jewelry', other: 'Everything else',
}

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
export const sameRule = (a: string, b: string) => ruleWords(a).sort().join('\n').toLowerCase() === ruleWords(b).sort().join('\n').toLowerCase()

/** A word on or off. One order at a time. */
export function toggleWord(text: string, word: string): string {
  const words = ruleWords(text)
  if (words.includes(word)) return ruleText(words.filter(w => w !== word))
  return ruleText([...words.filter(w => !(ORDER_WORDS.includes(word) && ORDER_WORDS.includes(w))), word])
}

export function shownWord(word: string): string {
  if (word.startsWith('name:')) return `"${word.slice(5)}"`
  const tiers = word.match(/^t(\d+)(\+|-t?(\d+))?$/)
  if (tiers) return tiers[2] === '+' ? `T${tiers[1]} and higher` : tiers[3] ? `T${tiers[1]} to T${tiers[3]}` : `T${tiers[1]}`
  return SHOWN[word] ?? word[0].toUpperCase() + word.slice(1)
}
