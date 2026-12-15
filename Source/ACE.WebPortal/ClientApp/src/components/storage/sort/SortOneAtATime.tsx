import { ReactNode } from 'react'
import { Activity } from 'lucide-react'
import { StorageBox, StorageSortPreview } from '../../../types'
import { getIconUrl } from '../../../utils/icon'
import { withRendLook } from '../../../utils/imbues'
import { oldWords, panel, panelHead, panelTitle, ruleText, RuleWord, withoutRule } from './sortLayout'
import { AfterCount, KindPicks, OldPicks, OrderPicks, TierPicks } from './SortParts'

interface Props {
  boxes: StorageBox[]
  words: RuleWord[]
  ruleOf: (b: StorageBox) => string
  /** The new rule of the selected strongbox. */
  onChange: (rule: string) => void
  preview: StorageSortPreview | null
  selected: StorageBox
  onSelect: (number: number) => void
  /** What is in it after the sort, null = on its way. */
  items: NonNullable<StorageSortPreview['items']> | null
  /** No answer comes: the line at the bottom says why. */
  failed: boolean
}

/** A strongbox on the left, a few questions about it, and what will be in it. */
export default function SortOneAtATime({ boxes, words, ruleOf, onChange, preview, selected, onSelect, items, failed }: Props) {
  const rule = ruleOf(selected)
  const nameOf = new Map(boxes.map(b => [b.id, b.name]))
  const question = (title: string, hint: string, picks: ReactNode) => (
    <section className="mb-5">
      <h3 className="text-[13px] font-bold text-white mb-1.5">{title} <span className="ml-1 text-[12px] font-normal text-neutral-400">{hint}</span></h3>
      {picks}
    </section>
  )
  return (
    <div className="grid gap-3 lg:h-full lg:min-h-0 grid-cols-1 lg:grid-cols-[240px_minmax(0,1fr)] xl:grid-cols-[240px_minmax(0,1fr)_310px] lg:grid-rows-[minmax(0,3fr)_minmax(0,2fr)] xl:grid-rows-[minmax(0,1fr)]">
      <nav className={`${panel} max-h-72 lg:max-h-none lg:row-span-2 xl:row-span-1`} aria-label="Account Strongboxes">
        <div className={panelHead}><h2 className={panelTitle}>Account Strongboxes</h2></div>
        <div className="overflow-y-auto custom-scrollbar py-2">
          {boxes.map(b => {
            const text = ruleText(ruleOf(b), words)
            return (
              <button key={b.id} type="button" onClick={() => onSelect(b.number)} aria-current={b === selected} className={`w-full flex items-center gap-2.5 px-2.5 py-2 text-left border-l-[3px] ${b === selected ? 'bg-blue-600/15 border-blue-600' : 'border-transparent hover:bg-white/[0.04]'}`}>
                <img src={getIconUrl(b)} alt="" className="w-7 h-7 object-contain shrink-0" loading="lazy" />
                <span className="flex-1 min-w-0">
                  <span className="block truncate text-[13px] font-semibold text-neutral-200" title={b.name}>{b.name}</span>
                  <span className="block truncate text-[11px] text-neutral-400" title={text}>{text || withoutRule(b)}</span>
                </span>
                <AfterCount box={b} preview={preview} />
              </button>
            )
          })}
        </div>
      </nav>

      <div className={panel}>
        <div className={panelHead}>
          <h2 className={panelTitle}>What goes in {selected.name}?</h2>
          {rule && <button type="button" onClick={() => onChange('')} className="px-3 py-1 rounded-lg border border-neutral-700 text-[13px] text-neutral-300 hover:text-white">Clear</button>}
        </div>
        <div className="flex-1 overflow-y-auto custom-scrollbar p-4">
          {question('What is it?', 'up to 3, none picked = anything. The number is how many are in your strongboxes', <KindPicks rule={rule} onChange={onChange} words={words} preview={preview} />)}
          {question('Which tier?', 'none picked = every tier. No tier = T10 and lower, and things that never have one', <TierPicks rule={rule} onChange={onChange} />)}
          {oldWords(rule, words).length > 0 && question('Also in its rule', 'from before; click to take one away', <OldPicks rule={rule} onChange={onChange} words={words} />)}
          {question('Order inside', '', <OrderPicks rule={rule} onChange={onChange} />)}
        </div>
      </div>

      <div className={`${panel} max-h-[70vh] lg:max-h-none`}>
        <div className={panelHead}>
          <h2 className={panelTitle}>After the sort</h2>
          {items && <span className="text-[13px] text-neutral-300">{items.length} item{items.length === 1 ? '' : 's'}</span>}
        </div>
        <div className="flex-1 overflow-y-auto custom-scrollbar py-2" key={selected.number}>
          {!items && !failed && <Activity className="w-6 h-6 my-10 mx-auto text-blue-500 animate-spin" />}
          {items?.length === 0 && <p className="p-8 text-center text-[13px] text-neutral-400">Nothing you have stored goes in here.</p>}
          {items?.map(({ item, tier }) => (
            <div key={item.guid} className="flex items-center gap-2.5 px-3 py-1 border-b border-white/[0.03]">
              <img src={getIconUrl(withRendLook(item))} alt="" className="w-7 h-7 object-contain shrink-0" loading="lazy" />
              <span className="flex-1 min-w-0">
                <span className="block truncate text-[13px] text-neutral-200" title={item.name}>{item.name}</span>
                {item.boxId !== selected.id && <span className="block truncate text-[11px] text-green-400">from {nameOf.get(item.boxId) ?? 'another strongbox'}</span>}
              </span>
              {tier > 0 && <span className="shrink-0 text-[11px] text-neutral-400">T{tier}</span>}
            </div>
          ))}
        </div>
      </div>
    </div>
  )
}
