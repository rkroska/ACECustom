import { StorageBox, StorageOrder } from '../../../types'
import { ruleWords, shownWord, tiersOf } from '../../../utils/sortRule'

export const ORDERS: [StorageOrder, string][] = [['high', 'Highest tier first'], ['low', 'Lowest tier first'], ['kind', 'By damage and slot']]
export const TIERS = [11, 12, 13, 14, 15, 16]   // as the game's Sort page with nothing stored; "and higher" covers what comes after
export const DAMAGE = 'Damage'                  // the one group of words that is not what an item is
export const groupName = (group: string) => group === 'Things' ? 'Other things' : group

export interface RuleWord { word: string; group: string }

export const panel = 'bg-neutral-950/50 border border-neutral-800 rounded-xl overflow-hidden flex flex-col min-h-0'
export const panelHead = 'flex items-center gap-3 min-h-[48px] px-4 py-2 bg-neutral-800/70 border-b-2 border-neutral-700 shrink-0'
export const panelTitle = 'flex-1 min-w-0 truncate text-[15px] font-bold text-white'

/** What a strongbox without a rule does. */
export const withoutRule = (b: StorageBox) => b.label ? 'Stays as it is' : b.category === 'General' ? 'Takes what is left over' : `Its look: ${b.category}`

const damageText = (rule: string, words: RuleWord[]) => ruleWords(rule).filter(w => words.some(x => x.word === w && x.group === DAMAGE)).map(shownWord).join(', ')
/** What it is, and parts of its name. */
const whatText = (rule: string, words: RuleWord[]) =>
  ruleWords(rule).filter(w => w.startsWith('name:') || words.some(x => x.word === w && x.group !== DAMAGE)).map(shownWord).join(', ')
function tierText(rule: string): string {
  const { tiers, andHigher } = tiersOf(rule)
  return tiers.map(t => `T${t}`).join(', ') + (andHigher ? ' and higher' : '')
}

/** A rule as it is read: tiers, damage, what it is. */
export const ruleText = (rule: string, words: RuleWord[]) => [tierText(rule), damageText(rule, words), whatText(rule, words)].filter(Boolean).join(' / ')
