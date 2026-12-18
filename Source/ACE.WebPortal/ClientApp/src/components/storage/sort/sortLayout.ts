import { StorageBox, StorageOrder } from '../../../types'
import { NO_TIER, ORDER_WORDS, ruleWords, shownWord, tiersOf } from '../../../utils/sortRule'

export const ORDERS: [StorageOrder, string][] = [['high', 'Highest tier first'], ['low', 'Lowest tier first'], ['kind', 'By damage and slot']]
export const TIERS = Array.from({ length: 15 }, (_, n) => 11 + n)   // T11 to T25 (owner 12-14); "and higher" covers what comes after
export const groupName = (group: string) => group === 'Things' ? 'Other things' : group

export interface RuleWord { word: string; group: string }

export const panel = 'bg-neutral-950/50 border border-neutral-800 rounded-xl overflow-hidden flex flex-col min-h-0'
export const panelHead = 'flex items-center gap-3 min-h-[48px] px-4 py-2 bg-neutral-800/70 border-b-2 border-neutral-700 shrink-0'
export const panelTitle = 'flex-1 min-w-0 truncate text-[15px] font-bold text-white'

/** What a strongbox without a rule does. */
export const withoutRule = (b: StorageBox) => b.label ? 'Stays as it is' : b.category === 'General' ? 'Takes what is left over' : `Its look: ${b.category}`

const isTierWord = (w: string) => w === NO_TIER || /^t\d/.test(w)
/** What it is: the words with a button, then any a rule saved before 12-14 has (fire, rings, a part of a name). */
const whatText = (rule: string, words: RuleWord[]) => {
  const own = ruleWords(rule).filter(w => !isTierWord(w) && !ORDER_WORDS.includes(w))
  return [...own.filter(w => words.some(x => x.word === w)), ...own.filter(w => !words.some(x => x.word === w))].map(shownWord).join(', ')
}
function tierText(rule: string): string {
  const { tiers, andHigher } = tiersOf(rule)
  return [...tiers.map(t => `T${t}`), ...(ruleWords(rule).includes(NO_TIER) ? ['No tier'] : [])].join(', ') + (andHigher ? ' and higher' : '')
}

/** The words of a rule that no button has any more (saved before 12-14): they can only be taken away. */
export const oldWords = (rule: string, words: RuleWord[]) =>
  ruleWords(rule).filter(w => !isTierWord(w) && !ORDER_WORDS.includes(w) && !words.some(x => x.word === w))

/** A rule as it is read: tiers, what it is. */
export const ruleText = (rule: string, words: RuleWord[]) => [tierText(rule), whatText(rule, words)].filter(Boolean).join(' / ')
