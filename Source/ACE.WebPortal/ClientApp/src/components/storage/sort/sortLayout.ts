import { StorageBox, StorageOrder, StorageSortPreview } from '../../../types'
import { addKind, ruleWords, shownWord, takesKind, tiersOf, toggleHigher, toggleTier, toggleWord } from '../../../utils/sortRule'

export const ORDERS: [StorageOrder, string][] = [['high', 'Highest tier first'], ['low', 'Lowest tier first'], ['kind', 'By damage and slot']]
export const TIERS = [11, 12, 13, 14, 15, 16]   // as the game's Sort page with nothing stored; "and higher" covers what comes after
export const DAMAGE = 'Damage'                  // the one group of words that is not what an item is
export const groupName = (group: string) => group === 'Things' ? 'Other things' : group

export interface RuleWord { word: string; group: string }

/** What every Sort layout gets. The rules are the same ones in all of them. */
export interface SortLayoutProps {
  boxes: StorageBox[]
  words: RuleWord[]
  ruleOf: (b: StorageBox) => string
  /** Strongbox number -> its new rule; the others keep theirs. */
  setRules: (rules: Record<number, string>) => void
  preview: StorageSortPreview | null
}

export const panel = 'bg-neutral-950/50 border border-neutral-800 rounded-xl overflow-hidden flex flex-col min-h-0'
export const panelHead = 'flex items-center gap-3 min-h-[48px] px-4 py-2 bg-neutral-800/70 border-b-2 border-neutral-700 shrink-0'
export const panelTitle = 'flex-1 min-w-0 truncate text-[15px] font-bold text-white'

/** What a strongbox without a rule does. */
export const withoutRule = (b: StorageBox) => b.label ? 'Stays as it is' : b.category === 'General' ? 'Takes what is left over' : `Its look: ${b.category}`

export const damageText = (rule: string, words: RuleWord[]) => ruleWords(rule).filter(w => words.some(x => x.word === w && x.group === DAMAGE)).map(shownWord).join(', ')
/** What it is, and parts of its name. */
export const whatText = (rule: string, words: RuleWord[]) =>
  ruleWords(rule).filter(w => w.startsWith('name:') || words.some(x => x.word === w && x.group !== DAMAGE)).map(shownWord).join(', ')
export function tierText(rule: string): string {
  const { tiers, andHigher } = tiersOf(rule)
  return tiers.map(t => `T${t}`).join(', ') + (andHigher ? ' and higher' : '')
}

/** A rule as it is read: tiers, damage, what it is. */
export const ruleText = (rule: string, words: RuleWord[]) => [tierText(rule), damageText(rule, words), whatText(rule, words)].filter(Boolean).join(' / ')

/** Puts a word on a rule; one that is there already stays. "higher" = and all tiers above the highest one. */
export function putWord(rule: string, word: string, words: RuleWord[]): string {
  const { tiers, andHigher } = tiersOf(rule)
  if (word === 'higher') return andHigher || tiers.length === 0 ? rule : toggleHigher(rule)
  if (/^t\d+$/.test(word)) return tiers.includes(Number(word.slice(1))) ? rule : toggleTier(rule, Number(word.slice(1)))
  if (words.some(w => w.word === word && w.group !== DAMAGE)) return takesKind(rule, word) ? rule : addKind(rule, word)
  return ruleWords(rule).includes(word) ? rule : toggleWord(rule, word)
}
