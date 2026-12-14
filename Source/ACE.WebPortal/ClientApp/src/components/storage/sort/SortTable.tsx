import { useEffect, useState } from 'react'
import { createPortal } from 'react-dom'
import { ChevronDown } from 'lucide-react'
import { StorageBox } from '../../../types'
import { getIconUrl } from '../../../utils/icon'
import { ruleWords } from '../../../utils/sortRule'
import { damageText, ORDERS, panel, SortLayoutProps, tierText, whatText, withoutRule } from './sortLayout'
import { AfterCount, DamagePicks, KindPicks, NamePicks, OrderPicks, TierPicks } from './SortParts'

type Field = 'what' | 'tier' | 'damage' | 'order'
const COLUMNS: { field: Field; title: string; width: string }[] = [
  { field: 'what', title: 'What', width: 'w-[32%]' }, { field: 'tier', title: 'Tier', width: 'w-[17%]' },
  { field: 'damage', title: 'Damage', width: 'w-[15%]' }, { field: 'order', title: 'Order inside', width: 'w-[16%]' },
]
const EDGE = 8
const head = 'sticky top-0 z-10 bg-neutral-800 border-b-2 border-neutral-700 px-3 py-3 text-left text-[12px] font-bold text-neutral-200'

/** Layout 2: a line for every strongbox. A cell opens what can be picked for it. */
export default function SortTable({ boxes, words, ruleOf, setRules, preview }: SortLayoutProps) {
  const [open, setOpen] = useState<{ number: number; field: Field; at: DOMRect } | null>(null)
  useEffect(() => {
    if (!open) return
    const close = () => setOpen(null)
    const key = (e: KeyboardEvent) => { if (e.key === 'Escape') close() }
    window.addEventListener('keydown', key)
    window.addEventListener('resize', close)
    return () => { window.removeEventListener('keydown', key); window.removeEventListener('resize', close) }
  }, [open])

  const text = (b: StorageBox, field: Field): string => {
    const rule = ruleOf(b)
    return field === 'what' ? whatText(rule, words) : field === 'tier' ? tierText(rule) : field === 'damage' ? damageText(rule, words)
      : ORDERS.find(([key]) => ruleWords(rule).includes(key))?.[1] ?? ''
  }
  const nothing = (b: StorageBox, field: Field) =>
    field === 'what' ? ruleOf(b) ? 'Anything' : withoutRule(b) : field === 'tier' ? 'Every tier' : field === 'damage' ? 'All' : 'Same as all'

  const box = open && boxes.find(b => b.number === open.number)
  const picks = () => {
    if (!open || !box) return null
    const props = { rule: ruleOf(box), onChange: (next: string) => setRules({ [box.number]: next }) }
    const width = Math.min(open.field === 'what' ? 460 : 280, window.innerWidth - 2 * EDGE)
    const below = open.at.top < window.innerHeight / 2
    const place = below
      ? { top: open.at.bottom + 4, maxHeight: window.innerHeight - open.at.bottom - 4 - EDGE }
      : { bottom: window.innerHeight - open.at.top + 4, maxHeight: open.at.top - 4 - EDGE }
    return createPortal(
      <div className="fixed inset-0 z-50" onClick={() => setOpen(null)}>
        <div
          role="dialog" aria-label={`${COLUMNS.find(c => c.field === open.field)?.title} of ${box.name}`} onClick={e => e.stopPropagation()}
          className="absolute overflow-y-auto custom-scrollbar rounded-xl border border-neutral-600 bg-neutral-900 p-3 shadow-2xl"
          style={{ width, left: Math.max(EDGE, Math.min(open.at.left, window.innerWidth - width - EDGE)), ...place }}
        >
          <h3 className="text-[13px] font-bold text-white mb-2 truncate">{box.name}</h3>
          {open.field === 'what' && <>
            <KindPicks {...props} words={words} preview={preview} />
            <h4 className="text-[11px] font-bold text-neutral-400 mb-1">Part of the name</h4>
            <NamePicks {...props} />
          </>}
          {open.field === 'tier' && <TierPicks {...props} />}
          {open.field === 'damage' && <DamagePicks {...props} words={words} />}
          {open.field === 'order' && <OrderPicks {...props} />}
        </div>
      </div>, document.body)
  }

  return (
    <div className={`${panel} lg:h-full`}>
      <div className="overflow-auto custom-scrollbar">
        <table className="w-full min-w-[820px] border-separate border-spacing-0 text-[13px]">
          <thead>
            <tr>
              <th className={head}>Strongbox</th>
              {COLUMNS.map(c => <th key={c.field} className={`${head} ${c.width}`}>{c.title}</th>)}
              <th className={head}>Items</th>
            </tr>
          </thead>
          <tbody className="[&_td]:border-b [&_td]:border-neutral-800 [&_td]:px-3 [&_td]:py-2">
            {boxes.map(b => (
              <tr key={b.id}>
                <td className="max-w-[220px]">
                  <span className="flex items-center gap-2.5">
                    <img src={getIconUrl(b)} alt="" className="w-7 h-7 object-contain shrink-0" loading="lazy" />
                    <span className="truncate font-semibold text-neutral-200" title={b.name}>{b.name}</span>
                  </span>
                </td>
                {COLUMNS.map(({ field, title }) => {
                  const set = text(b, field)
                  return (
                    <td key={field}>
                      <button
                        type="button" aria-haspopup="dialog" aria-label={`${title} of ${b.name}: ${set || nothing(b, field)}`}
                        onClick={e => setOpen({ number: b.number, field, at: e.currentTarget.getBoundingClientRect() })}
                        className={`w-full flex items-center gap-2 rounded-lg border px-2.5 py-1.5 text-left ${set ? 'bg-blue-600/15 border-blue-600 text-white' : 'bg-neutral-900 border-neutral-700 text-neutral-400 hover:border-neutral-500'}`}
                      >
                        <span className="flex-1 min-w-0">{set || nothing(b, field)}</span>
                        <ChevronDown className="w-3.5 h-3.5 shrink-0 text-neutral-400" />
                      </button>
                    </td>
                  )
                })}
                <td><AfterCount box={b} preview={preview} /></td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {picks()}
    </div>
  )
}
