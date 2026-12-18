import { ReactNode } from 'react'
import { StorageBox, StorageSortPreview } from '../../../types'
import { isAbove, isAllWord, MAX_KINDS, NO_TIER, ORDER_WORDS, replacesOne, ruleWords, shownWord, tiersOf, toggleHigher, toggleKind, toggleTier, toggleWord, withoutLoneOrder } from '../../../utils/sortRule'
import { groupName, oldWords, ORDERS, RuleWord, TIERS } from './sortLayout'

/** How many items a strongbox has now, and after the sort. */
export function AfterCount({ box, preview }: { box: StorageBox; preview: StorageSortPreview | null }) {
  const after = preview?.boxes.find(b => b.id === box.id)?.count
  const look = 'shrink-0 text-[12px] tabular-nums whitespace-nowrap text-neutral-400'
  if (after === undefined || after === box.count) return <span className={look}>{box.count}</span>
  return <span className={look} title={`${box.count} now, ${after} after the sort`}>{box.count} &rarr; <b className={after > box.count ? 'text-green-400' : 'text-amber-400'}>{after}</b></span>
}

interface ChipProps {
  on?: boolean
  count?: number
  disabled?: boolean
  onClick: () => void
  children: ReactNode
}

export function Chip({ on, count, disabled, onClick, children }: ChipProps) {
  return (
    <button type="button" aria-pressed={!!on} disabled={disabled} onClick={onClick} className={`px-2.5 py-1 rounded-md border text-[13px] transition-colors disabled:opacity-40 ${on ? 'bg-blue-600 border-blue-600 text-white' : 'bg-neutral-800 border-neutral-700 text-neutral-200 hover:bg-neutral-700'} ${count === 0 && !on ? 'opacity-50' : ''}`}>
      {children}
      {count !== undefined && <span className={`ml-1.5 text-[11px] ${on ? 'text-blue-100' : 'text-neutral-400'}`}>{count.toLocaleString()}</span>}
    </button>
  )
}

interface PickProps {
  rule: string
  onChange: (rule: string) => void
}

export function KindPicks({ rule, onChange, words, preview }: PickProps & { words: RuleWord[]; preview: StorageSortPreview | null }) {
  const picked = ruleWords(rule)
  const full = picked.filter(w => words.some(x => x.word === w)).length >= MAX_KINDS   // old words (fire, rings) are not counted here; the server says if one is too many
  return [...new Set(words.map(w => w.group))].map(g => {
    const own = words.filter(w => w.group === g).map(w => w.word)
    return (
      <div key={g} className="mb-2.5">
        <h4 className="text-[11px] font-bold text-neutral-400 mb-1">{groupName(g)}</h4>
        <div className="flex flex-wrap gap-1.5">
          {[...own.filter(isAllWord), ...own.filter(w => !isAllWord(w))].map(w => (
            <Chip key={w} on={picked.includes(w)} disabled={full && !picked.includes(w) && !replacesOne(rule, w)} count={preview?.own[w]?.count} onClick={() => onChange(toggleKind(rule, w))}>{shownWord(w)}</Chip>
          ))}
        </div>
      </div>
    )
  })
}

export function TierPicks({ rule, onChange }: PickProps) {
  const { tiers, andHigher } = tiersOf(rule)
  return (
    <div className="flex flex-wrap gap-1.5">
      {[...new Set([...TIERS, ...tiers])].sort((a, b) => a - b).map(t => (
        <Chip key={t} on={tiers.includes(t) || isAbove(rule, t)} disabled={isAbove(rule, t)} onClick={() => onChange(toggleTier(rule, t))}>T{t}</Chip>
      ))}
      <Chip on={andHigher} disabled={tiers.length === 0} onClick={() => onChange(toggleHigher(rule))}>and higher</Chip>
      <Chip on={ruleWords(rule).includes(NO_TIER)} onClick={() => onChange(toggleWord(rule, NO_TIER))}>No tier</Chip>
    </div>
  )
}

/** Words a rule saved before 12-14 has (fire, rings, a part of a name): no button has them any more, so they can only be taken away. */
export function OldPicks({ rule, onChange, words }: PickProps & { words: RuleWord[] }) {
  return (
    <div className="flex flex-wrap gap-1.5">
      {oldWords(rule, words).map(w => <Chip key={w} on onClick={() => onChange(toggleWord(rule, w))}>{shownWord(w)} &times;</Chip>)}
    </div>
  )
}

/** The order in one strongbox. A strongbox without a rule has the order of all. */
export function OrderPicks({ rule, onChange }: PickProps) {
  const own = ruleWords(rule).find(w => ORDER_WORDS.includes(w))
  const none = withoutLoneOrder(rule) === ''
  return (
    <div className="flex flex-wrap items-center gap-1.5">
      <Chip on={!own} onClick={() => own && onChange(toggleWord(rule, own))}>Same as all</Chip>
      {ORDERS.map(([key, label]) => <Chip key={key} on={own === key} disabled={none} onClick={() => own !== key && onChange(toggleWord(rule, key))}>{label}</Chip>)}
      {none && <span className="text-[12px] text-neutral-400">Pick what goes in it first.</span>}
    </div>
  )
}
