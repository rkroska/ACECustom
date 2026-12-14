import { DragEvent, useEffect, useState } from 'react'
import { StorageBox } from '../../../types'
import { getIconUrl } from '../../../utils/icon'
import { isAllWord, ORDER_WORDS, ruleWords, shownWord, takesKind, tiersOf, toggleWord } from '../../../utils/sortRule'
import { DAMAGE, groupName, panel, panelHead, panelTitle, putWord, SortLayoutProps, TIERS, withoutRule } from './sortLayout'
import { AfterCount } from './SortParts'

const title = 'mt-3 mb-1.5 text-[11px] font-bold text-neutral-400'

/** Layout 3: kinds of items on the left are dragged onto a strongbox; or a click on one, then a click on the strongbox. */
export default function SortDragAndDrop({ boxes, words, ruleOf, setRules, preview }: SortLayoutProps) {
  const [held, setHeld] = useState<string | null>(null)
  const [over, setOver] = useState<number | null>(null)
  useEffect(() => {
    if (!held) return
    const key = (e: KeyboardEvent) => { if (e.key === 'Escape') setHeld(null) }
    window.addEventListener('keydown', key)
    return () => window.removeEventListener('keydown', key)
  }, [held])

  const isDamage = (word: string) => words.some(w => w.word === word && w.group === DAMAGE)
  const fits = (b: StorageBox) => held !== null && (held !== 'higher' || tiersOf(ruleOf(b)).tiers.length > 0)   // "and higher" needs a tier
  const put = (b: StorageBox) => {
    if (held && fits(b)) setRules({ [b.number]: putWord(ruleOf(b), held, words) })
    setHeld(null)
    setOver(null)
  }
  const accept = (b: StorageBox) => (e: DragEvent) => {
    if (!fits(b)) return
    e.preventDefault()
    if (over !== b.number) setOver(b.number)
  }
  const chip = (word: string, label: string, count?: number) => {
    const used = words.some(w => w.word === word && w.group !== DAMAGE) && boxes.some(b => takesKind(ruleOf(b), word))
    return (
      <button
        key={word} type="button" draggable aria-pressed={held === word} onClick={() => setHeld(h => h === word ? null : word)}
        onDragStart={e => { e.dataTransfer.effectAllowed = 'copy'; e.dataTransfer.setData('text/plain', label); setHeld(word) }}
        onDragEnd={() => { setHeld(null); setOver(null) }}
        title={used ? 'A strongbox takes it already' : undefined}
        className={`cursor-grab px-2.5 py-1 rounded-md border text-[13px] ${held === word ? 'bg-blue-600 border-blue-600 text-white' : used ? 'border-dashed border-neutral-600 text-neutral-400 hover:text-white' : 'bg-neutral-800 border-neutral-700 text-neutral-200 hover:bg-neutral-700'}`}
      >
        {label}{count !== undefined && <span className="ml-1.5 text-[11px] opacity-70">{count.toLocaleString()}</span>}
      </button>
    )
  }
  const label = (b: StorageBox, w: string) => {
    const look = isDamage(w) ? 'bg-amber-700 hover:bg-amber-600' : /^t\d/.test(w) ? 'bg-purple-700 hover:bg-purple-600' : ORDER_WORDS.includes(w) ? 'bg-neutral-700 hover:bg-neutral-600' : 'bg-blue-600 hover:bg-blue-500'
    return (
      <button key={w} type="button" title="Take it out" onClick={() => { if (!held) setRules({ [b.number]: toggleWord(ruleOf(b), w) }) }} className={`max-w-full truncate px-2 py-0.5 rounded-md text-[13px] text-white ${look}`}>
        {shownWord(w)} &times;
      </button>
    )
  }

  return (
    <div className="grid gap-3 lg:h-full lg:min-h-0 grid-cols-1 lg:grid-cols-[290px_minmax(0,1fr)] lg:grid-rows-[minmax(0,1fr)]">
      <div className={`${panel} max-h-[45vh] lg:max-h-none`}>
        <div className={panelHead}><h2 className={panelTitle}>Your items</h2></div>
        <div className="overflow-y-auto custom-scrollbar px-3 pb-3">
          {[...new Set(words.map(w => w.group))].filter(g => g !== DAMAGE).map(g => {
            const own = words.filter(w => w.group === g).map(w => w.word).filter(w => !preview || (preview.own[w]?.count ?? 0) > 0)
            return own.length > 0 && (
              <div key={g}>
                <h3 className={title}>{groupName(g)}</h3>
                <div className="flex flex-wrap gap-1.5">{[...own.filter(isAllWord), ...own.filter(w => !isAllWord(w))].map(w => chip(w, shownWord(w), preview?.own[w]?.count))}</div>
              </div>
            )
          })}
          <h3 className={title}>Only this tier</h3>
          <div className="flex flex-wrap gap-1.5">{TIERS.map(t => chip(`t${t}`, `T${t}`))}{chip('higher', 'and higher')}</div>
          <h3 className={title}>Only this damage</h3>
          <div className="flex flex-wrap gap-1.5">{words.filter(w => w.group === DAMAGE).map(w => chip(w.word, shownWord(w.word)))}</div>
        </div>
      </div>

      <div className={panel}>
        <div className={panelHead}>
          <h2 className={panelTitle}>Account Strongboxes</h2>
          <span className={`text-[13px] ${held ? 'text-white font-semibold' : 'text-neutral-300'}`}>{held ? held === 'higher' ? 'Now pick a strongbox with a tier' : 'Now pick a strongbox' : 'Drop a kind on a strongbox'}</span>
        </div>
        <div className="overflow-y-auto custom-scrollbar p-3 grid gap-2.5 grid-cols-[repeat(auto-fill,minmax(240px,1fr))] content-start">
          {boxes.map(b => {
            const rule = ruleWords(ruleOf(b))
            return (
              <div
                key={b.id} onDragEnter={accept(b)} onDragOver={accept(b)} onDrop={e => { e.preventDefault(); put(b) }} onClick={() => held && put(b)}
                className={`min-h-[104px] rounded-lg border p-2.5 ${held && over === b.number ? 'border-blue-400 bg-blue-600/25' : fits(b) ? 'border-dashed border-blue-600 bg-neutral-900 cursor-pointer' : 'border-neutral-700 bg-neutral-900'}`}
              >
                <button type="button" disabled={!fits(b)} aria-label={held ? `Put it on ${b.name}` : undefined} className="w-full flex items-center gap-2.5 mb-2 text-left">
                  <img src={getIconUrl(b)} alt="" draggable={false} className="w-7 h-7 object-contain shrink-0" loading="lazy" />
                  <span className="flex-1 min-w-0 truncate text-[13px] font-semibold text-neutral-200" title={b.name}>{b.name}</span>
                  <AfterCount box={b} preview={preview} />
                </button>
                <div className="flex flex-wrap gap-1.5">
                  {rule.map(w => label(b, w))}
                  {rule.length === 0 && <span className="text-[13px] text-neutral-400">{withoutRule(b)}</span>}
                </div>
              </div>
            )
          })}
        </div>
      </div>
    </div>
  )
}
