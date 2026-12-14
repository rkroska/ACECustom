import { Activity } from 'lucide-react'
import { StorageBox } from '../../../types'
import { getIconUrl } from '../../../utils/icon'
import { addKind, isAllWord, ruleWords, shownWord, takesKind, withoutKind } from '../../../utils/sortRule'
import { DAMAGE, damageText, groupName, panel, panelHead, panelTitle, ruleText, SortLayoutProps, tierText } from './sortLayout'

const DIFFERENT = -1
const NO_RULE = 0   // strongbox numbers start at 1
const row = 'grid gap-2.5 items-center px-4 grid-cols-[28px_minmax(0,1fr)_64px_minmax(0,1.4fr)] md:grid-cols-[28px_minmax(90px,170px)_84px_minmax(160px,280px)_minmax(0,1fr)]'

const LOOK_WORDS: Record<string, string> = { 'Thrown Weapons': 'thrown', 'Two-Handed': 'twohanded', 'Keys and Notes': 'keys' }

/** Layout 4, the other way round: a line for every kind of item there is, with the strongbox it goes to. */
export default function SortByKind({ boxes, words, ruleOf, setRules, preview }: SortLayoutProps) {
  const kinds = words.filter(w => w.group !== DAMAGE)
  const kindWords = kinds.map(w => w.word)
  const own = (word: string) => preview?.own[word]?.count ?? 0
  const takers = (word: string) => boxes.filter(b => takesKind(ruleOf(b), word))
  const hasKind = (b: StorageBox) => ruleWords(ruleOf(b)).some(w => kindWords.includes(w))
  /** A strongbox that cannot get this kind here without losing what it takes now, or could never take it. */
  const isClosed = (b: StorageBox, group: string) =>
    !!ruleOf(b) && (!hasKind(b) || (group !== 'Weapons' && !!damageText(ruleOf(b), words)) || (group === 'Things' && !!tierText(ruleOf(b))))
  /** What a rule starts from: a strongbox that takes its kind by its look goes on taking it. */
  const startOf = (b: StorageBox) => ruleOf(b) || (!b.label && kindWords.find(w => w === (LOOK_WORDS[b.category] ?? b.category.toLowerCase()))) || ''
  const only = (b: StorageBox) => [tierText(ruleOf(b)), damageText(ruleOf(b), words)].filter(Boolean).join(' / ')

  /** These kinds leave every other strongbox and go to this one. */
  const send = (some: string[], to: number) => {
    const changed: Record<number, string> = {}
    for (const b of boxes) {
      const now = ruleOf(b)
      const next = b.number === to ? some.reduce((rule, w) => takesKind(rule, w) ? rule : addKind(rule, w), startOf(b)) : some.reduce((rule, w) => withoutKind(rule, w, kindWords), now)
      if (next !== now) changed[b.number] = next
    }
    setRules(changed)
  }
  const choice = (label: string, group: string, value: number, byLook: StorageBox | undefined, pick: (to: number) => void) => (
    <select
      aria-label={`Strongbox for ${label}`} value={value} onChange={e => pick(Number(e.target.value))}
      className={`w-full rounded-lg border px-2.5 py-1.5 text-[13px] focus:outline-none focus:border-blue-400 ${value > NO_RULE ? 'bg-blue-600/15 border-blue-600 text-white' : 'bg-neutral-900 border-neutral-700 text-neutral-300'}`}
    >
      {value === DIFFERENT && <option value={DIFFERENT} disabled className="bg-neutral-900">Different strongboxes</option>}
      <option value={NO_RULE} className="bg-neutral-900 text-white">{byLook ? `${byLook.name} (by its look)` : 'What is left over'}</option>
      {boxes.map(b => {
        const closed = b.number !== value && isClosed(b, group)
        return <option key={b.id} value={b.number} disabled={closed} className="bg-neutral-900 text-white">{b.name}{closed && ` (only ${ruleText(ruleOf(b), words)})`}</option>
      })}
    </select>
  )

  return (
    <div className={`${panel} lg:h-full`}>
      <div className={panelHead}>
        <h2 className={panelTitle}>Where does it go?</h2>
        <span className="hidden sm:inline text-[13px] text-neutral-300">Only the kinds you have stored</span>
      </div>
      <div className="overflow-y-auto custom-scrollbar pb-3">
        {!preview && <Activity className="w-6 h-6 my-10 mx-auto text-blue-500 animate-spin" />}
        {preview && !kindWords.some(w => own(w) > 0) && <p className="p-10 text-center text-[13px] text-neutral-400">Nothing is stored in your account strongboxes.</p>}
        {[...new Set(kinds.map(w => w.group))].map(g => {
          const inGroup = kinds.filter(w => w.group === g).map(w => w.word)
          const rows = inGroup.filter(w => !isAllWord(w) && own(w) > 0)
          if (rows.length === 0) return null
          const now = [...new Set(rows.map(w => takers(w)[0]?.number ?? NO_RULE))]
          const whole = inGroup.filter(w => !inGroup.some(o => o !== w && takesKind(o, w)))   // "All jewelry", and what that does not stand for
          return (
            <section key={g}>
              <div className={`${row} pt-4 pb-1.5`}>
                <h3 className="col-span-3 text-[13px] font-bold text-white">{groupName(g)}</h3>
                {choice(groupName(g), g, now.length === 1 ? now[0] : DIFFERENT, undefined, to => send(whole, to))}
              </div>
              {rows.map(w => {
                const [to, ...more] = takers(w)
                const note = [to && only(to) && `only ${only(to)}`, more.length > 0 && `also ${more.map(b => b.name).join(', ')}`].filter(Boolean).join(', ')
                const sample = preview?.own[w]?.sample
                const byLook = sample ? boxes.find(b => !ruleOf(b) && !b.label && b.category === sample.kind) : undefined
                return (
                  <div key={w} className={`${row} py-1.5 border-t border-white/[0.05]`}>
                    {sample ? <img src={getIconUrl(sample)} alt="" className="w-7 h-7 object-contain" loading="lazy" /> : <span />}
                    <span className="truncate text-[13px] text-neutral-200">{shownWord(w)}</span>
                    <span className="text-[12px] text-neutral-400 whitespace-nowrap">{own(w).toLocaleString()} item{own(w) === 1 ? '' : 's'}</span>
                    {choice(shownWord(w), g, to?.number ?? NO_RULE, byLook, n => send([w], n))}
                    <span className="hidden md:block truncate text-[12px] text-neutral-400" title={note}>{note}</span>
                  </div>
                )
              })}
            </section>
          )
        })}
      </div>
    </div>
  )
}
