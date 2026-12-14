import { Dispatch, ReactNode, SetStateAction, useCallback, useEffect, useRef, useState } from 'react'
import { Activity } from 'lucide-react'
import { api } from '../../services/api'
import { StorageBox, StorageOrder, StorageSortState } from '../../types'
import { getIconUrl } from '../../utils/icon'
import { ruleWords, sameRule, shownWord, toggleWord } from '../../utils/sortRule'

const ORDERS: [StorageOrder, string][] = [['high', 'Highest tier first'], ['low', 'Lowest tier first'], ['kind', 'By damage and slot']]
const GROUPS: Record<string, string> = { Things: 'Other things' }
const TIERS = [11, 12, 13, 14, 15, 16]   // as the game's Sort page with nothing stored; "and higher" covers what comes after
const ASK_EVERY = 2500

const chip = 'px-2 py-0.5 rounded text-[12px] transition-colors'
const lit = 'bg-blue-600 text-white'
const unlit = 'bg-neutral-800 text-neutral-300 hover:bg-neutral-700'

const withoutRule = (b: StorageBox) => b.label ? 'Named: stays as it is' : b.category === 'General' ? 'Takes what is left over' : `Its look: ${b.category}`

interface StorageSortProps {
  /** The account strongboxes: a sort leaves the personal ones alone. */
  boxes: StorageBox[]
  /** Strongbox number -> the rule it would get. Kept by the page: a look into a strongbox does not lose them. */
  drafts: Record<number, string>
  setDrafts: Dispatch<SetStateAction<Record<number, string>>>
  newOrder: StorageOrder | null
  setNewOrder: Dispatch<SetStateAction<StorageOrder | null>>
  className: string
  /** One more each time the strongboxes were read; reading = it is on its way. */
  version: number
  reading: boolean
  onSorted: () => void
}

/**
 * The sort, as on the game's Sort page: every account strongbox is a card with the words of its rule on it, the words to add are beside them.
 * Nothing is sent before the button: the new rules are saved with the sort, in the game's one line for sorting.
 */
export default function StorageSort({ boxes, drafts, setDrafts, newOrder, setNewOrder, className, version, reading, onSorted }: StorageSortProps) {
  const [state, setState] = useState<StorageSortState | null>(null)
  const [readyAt, setReadyAt] = useState(0)   // when the next sort is allowed
  const [now, setNow] = useState(0)
  const [selected, setSelected] = useState<number | null>(null)
  const [name, setName] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [asking, setAsking] = useState(false)
  const wasRunning = useRef(false)
  const [sortedAt, setSortedAt] = useState(-1)   // the version when the last sort ended

  const asksOn = !state || state.sorting || state.place > 0   // until there is a first answer too
  const running = !!state && (asksOn || (reading && sortedAt === version))   // with the new counts and rules on the screen it is over
  const take = useCallback((s: StorageSortState | null) => {
    if (!s) return
    setState(s)
    setError(null)
    setNewOrder(o => o === s.order ? null : o)   // the server has it by now
    setNow(Date.now())
    setReadyAt(Date.now() + s.wait * 1000)
    const runs = s.sorting || s.place > 0
    if (wasRunning.current && !runs) {
      setSortedAt(version)
      onSorted()
    }
    wasRunning.current = runs
  }, [onSorted, setNewOrder, version])

  useEffect(() => {
    const controller = new AbortController()
    const ask = () => api.get<StorageSortState>('/api/storage/sort', { signal: controller.signal })
      .then(take)
      .catch(err => { if (!controller.signal.aborted) setError(err instanceof Error ? err.message : 'The sort could not be read.') })
    ask()
    const timer = asksOn ? window.setInterval(ask, ASK_EVERY) : undefined
    return () => { controller.abort(); window.clearInterval(timer) }
  }, [asksOn, take])

  const wait = Math.max(0, Math.ceil((readyAt - now) / 1000))
  useEffect(() => {
    if (wait <= 0) return
    const timer = window.setTimeout(() => setNow(Date.now()), 1000)
    return () => window.clearTimeout(timer)
  }, [wait, now])

  const ruleOf = (b: StorageBox) => drafts[b.number] ?? b.rule ?? ''
  const changed = boxes.filter(b => !sameRule(ruleOf(b), b.rule ?? ''))
  const order = newOrder ?? state?.order
  const dirty = changed.length > 0 || newOrder !== null
  const shown = boxes.find(b => b.number === selected) ?? boxes[0]
  const words = shown ? ruleWords(ruleOf(shown)) : []
  const toggle = (b: StorageBox, ...some: string[]) =>
    setDrafts(d => ({ ...d, [b.number]: some.reduce(toggleWord, d[b.number] ?? b.rule ?? '') }))

  const sort = async () => {
    setAsking(true)
    setError(null)
    try {
      take(await api.post<StorageSortState>('/api/storage/sort', {
        order: newOrder,
        rules: Object.fromEntries(changed.map(b => [b.number, ruleOf(b)])),
      }))
    } catch (err) {
      setError(err instanceof Error ? err.message : 'The sort could not be started.')
    }
    setAsking(false)
  }

  if (!state) {
    return (
      <div className={`${className} items-center justify-center p-10`}>
        {error ? <p className="text-[13px] text-red-400">{error}</p> : <Activity className="w-6 h-6 text-blue-500 animate-spin" />}
      </div>
    )
  }
  if (!state.enabled || !shown) {
    return (
      <p className={`${className} p-10 text-center text-[13px] text-neutral-400`}>
        {!state.enabled ? 'Sorting is switched off right now.' : 'There is nothing to sort yet. The first strongbox comes with the first item you store.'}
      </p>
    )
  }

  const wordButton = (word: string, label = shownWord(word), on = words.includes(word), click = () => toggle(shown, word)) => (
    <button key={label} type="button" aria-pressed={on} onClick={click} className={`${chip} ${on ? lit : unlit}`}>{label}</button>
  )
  const hasTier = (t: number) => words.includes(`t${t}`) || words.includes(`t${t}+`)
  const highest = [...TIERS].reverse().find(hasTier)
  const andHigher = highest !== undefined && words.includes(`t${highest}+`)
  const row = (title: string, buttons: ReactNode) => (
    <div key={title} className="mb-3">
      <h3 className="text-[11px] font-bold text-neutral-400 mb-1">{title}</h3>
      <div className="flex flex-wrap gap-1">{buttons}</div>
    </div>
  )
  const addName = () => {
    const clean = name.replace(/[^ -~]|[|~;="]/g, '').replace(/ +/g, ' ').trim()
    if (clean.length < 2) return
    if (!words.includes(`name:${clean}`)) toggle(shown, `name:${clean}`)
    setName('')
  }

  return (
    <div className={className}>
      <div className="flex flex-wrap items-center gap-2 px-3 py-2 border-b border-neutral-800 shrink-0">
        <span className="text-[11px] text-neutral-400">Order in the strongboxes</span>
        {ORDERS.map(([key, label]) => (
          <button key={key} type="button" aria-pressed={order === key} onClick={() => setNewOrder(key === state.order ? null : key)} className={`${chip} ${order === key ? lit : unlit}`}>{label}</button>
        ))}
      </div>

      <div className="flex-1 lg:min-h-0 lg:overflow-y-auto xl:overflow-hidden grid grid-cols-1 xl:grid-cols-[minmax(0,1fr)_300px] xl:grid-rows-[minmax(0,1fr)] content-start xl:content-stretch">
        <div className="max-h-[50vh] xl:max-h-none overflow-y-auto custom-scrollbar p-3 grid gap-2 grid-cols-[repeat(auto-fill,minmax(190px,1fr))] content-start">
          {boxes.map(b => {
            const own = ruleWords(ruleOf(b))
            const isChanged = changed.includes(b)
            return (
              <div key={b.id} className={`rounded-lg border p-2 ${b === shown ? 'bg-blue-600/15' : 'bg-neutral-900'} ${isChanged ? 'border-green-500' : b === shown ? 'border-blue-600' : 'border-neutral-800'}`}>
                <button type="button" onClick={() => setSelected(b.number)} aria-current={b === shown} className="w-full flex items-center gap-2 text-left">
                  <img src={getIconUrl(b)} alt="" className="w-7 h-7 object-contain shrink-0" loading="lazy" />
                  <span className="min-w-0">
                    <span className="block truncate text-[13px] font-semibold text-neutral-200" title={b.name}>{b.name}</span>
                    <span className="block text-[11px] text-neutral-400">{b.count} of {b.maxItems}{isChanged && ', changed'}</span>
                  </span>
                </button>
                <div className="flex flex-wrap gap-1 mt-1.5">
                  {own.map(w => (
                    <button key={w} type="button" title="Take it out of the rule" onClick={() => { setSelected(b.number); toggle(b, w) }} className={`${chip} ${lit} max-w-full truncate hover:bg-blue-500`}>{shownWord(w)}</button>
                  ))}
                  {own.length === 0 && <button type="button" onClick={() => setSelected(b.number)} className="text-[11px] text-neutral-400">{withoutRule(b)}</button>}
                </div>
              </div>
            )
          })}
        </div>

        <div className="border-t xl:border-t-0 xl:border-l border-neutral-800 overflow-y-auto custom-scrollbar p-3">
          <h2 className="text-sm font-bold text-white truncate mb-3" title={shown.name}>Words for {shown.name}</h2>
          {row('Tier', <>
            {TIERS.map(t => wordButton(`t${t}`, `T${t}`, hasTier(t), () => toggle(shown, words.includes(`t${t}+`) ? `t${t}+` : `t${t}`)))}
            <button
              type="button" disabled={highest === undefined} aria-pressed={andHigher} title="The highest tier picked, and every tier above it"
              onClick={() => toggle(shown, `t${highest}`, `t${highest}+`)}
              className={`${chip} ${andHigher ? lit : unlit} disabled:opacity-40`}
            >and higher</button>
          </>)}
          {[...new Set(state.words.map(w => w.group))].map(g => row(GROUPS[g] ?? g, state.words.filter(w => w.group === g).map(w => wordButton(w.word))))}
          {row('Part of the name', <>
            <form onSubmit={e => { e.preventDefault(); addName() }} className="flex gap-1 w-full">
              <input value={name} onChange={e => setName(e.target.value)} maxLength={60} placeholder="At least 2 letters" aria-label="Part of the name" className="flex-1 min-w-0 bg-neutral-950 border border-neutral-800 rounded px-2 py-1 text-[12px] text-white placeholder-neutral-500 focus:outline-none focus:border-blue-500/50" />
              <button type="submit" className={`${chip} ${unlit}`}>Add</button>
            </form>
            {words.filter(w => w.startsWith('name:')).map(w => wordButton(w))}
          </>)}
          {row('Order in this strongbox', ORDERS.map(([key]) => wordButton(key)))}
        </div>
      </div>

      <div className="flex items-center gap-2 px-3 py-2 border-t border-neutral-800 bg-neutral-900 shrink-0">
        <div className="flex-1 min-w-0 max-h-28 overflow-y-auto custom-scrollbar text-[13px]" role="status">
          {error ? <p className="text-red-400">{error}</p>
            : state.place > 0 ? <p className="text-white">Waiting: number {state.place} in the line.</p>
            : running ? <p className="text-white">Sorting...</p>
            : dirty ? <p className="text-white">{changed.length > 0 ? `${changed.length} strongbox${changed.length === 1 ? '' : 'es'} changed. The sort saves it.` : 'The order is changed. The sort saves it.'}</p>
            : state.lines?.length ? state.lines.map((line, n) => <p key={n} className={n === 0 ? 'text-white' : 'text-neutral-400'}>{line}</p>)
            : <p className="text-neutral-400">Every item in your account strongboxes goes where its rule says.</p>}
        </div>
        {dirty && !running && (
          <button type="button" onClick={() => { setDrafts({}); setNewOrder(null); setError(null) }} className="px-3 py-1.5 rounded-lg border border-neutral-700 text-[13px] text-neutral-300 hover:text-white">Undo</button>
        )}
        <button type="button" onClick={sort} disabled={running || asking || wait > 0} className="shrink-0 px-4 py-1.5 rounded-lg bg-blue-600 hover:bg-blue-500 disabled:bg-neutral-800 disabled:text-neutral-400 text-[13px] font-bold text-white">
          {running ? 'Sorting...' : wait > 0 ? `Sort in ${wait > 60 ? `${Math.ceil(wait / 60)} min` : `${wait} s`}` : dirty ? 'Save and sort' : 'Sort now'}
        </button>
      </div>
    </div>
  )
}
