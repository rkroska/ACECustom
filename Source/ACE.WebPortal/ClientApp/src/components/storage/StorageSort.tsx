import { Dispatch, SetStateAction, useCallback, useEffect, useRef, useState } from 'react'
import { Activity } from 'lucide-react'
import { api } from '../../services/api'
import { StorageBox, StorageOrder, StorageSortState } from '../../types'
import { sameRule, withoutLoneOrder } from '../../utils/sortRule'
import SortByKind from './sort/SortByKind'
import SortDragAndDrop from './sort/SortDragAndDrop'
import SortOneAtATime from './sort/SortOneAtATime'
import SortTable from './sort/SortTable'
import { ORDERS } from './sort/sortLayout'
import { useSortPreview } from './sort/useSortPreview'

const ASK_EVERY = 2500
const card = 'bg-neutral-950/50 border border-neutral-800 rounded-xl flex flex-col'

// four ways to pick the same rules: the owner tries them and keeps one
const LAYOUTS = [['one', 'One at a time'], ['table', 'Table'], ['drag', 'Drag and drop'], ['kind', 'Where does it go?']] as const
type Layout = typeof LAYOUTS[number][0]
const LAYOUT_KEY = 'storage-sort-layout'
function savedLayout(): Layout {
  try {
    return LAYOUTS.find(([key]) => key === localStorage.getItem(LAYOUT_KEY))?.[0] ?? 'one'
  } catch {
    return 'one'   // no storage in this browser: it starts with the first one each time
  }
}

interface StorageSortProps {
  /** The account strongboxes: a sort leaves the personal ones alone. */
  boxes: StorageBox[]
  /** Strongbox number -> the rule it would get. Kept by the page: a look into a strongbox does not lose them. */
  drafts: Record<number, string>
  setDrafts: Dispatch<SetStateAction<Record<number, string>>>
  newOrder: StorageOrder | null
  setNewOrder: Dispatch<SetStateAction<StorageOrder | null>>
  /** One more each time the strongboxes were read; reading = it is on its way. */
  version: number
  reading: boolean
  /** A sort of the account runs or waits. Kept by the page: it goes on when this view is left. */
  runs: boolean
  setRuns: (runs: boolean) => void
  onSorted: () => void
  onClose: () => void
}

/**
 * The sort: what goes in which account strongbox, and what it would do with the items. Nothing is sent before the button: the new rules are saved
 * with the sort, in the game's one line for sorting.
 */
export default function StorageSort({ boxes, drafts, setDrafts, newOrder, setNewOrder, version, reading, runs, setRuns, onSorted, onClose }: StorageSortProps) {
  const [state, setState] = useState<StorageSortState | null>(null)
  const [readyAt, setReadyAt] = useState(0)   // when the next sort is allowed
  const [now, setNow] = useState(0)
  const [selected, setSelected] = useState<number | null>(null)
  const [layout, setLayout] = useState(savedLayout)
  const [error, setError] = useState<string | null>(null)
  const [asking, setAsking] = useState(false)
  const [result, setResult] = useState<string[] | null>(null)   // what the sort that just ended said, until the next change
  const wasRunning = useRef(runs)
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
    const runsNow = s.sorting || s.place > 0
    if (wasRunning.current && !runsNow) {
      setResult(s.lines ?? null)
      setSortedAt(version)
      onSorted()
    }
    wasRunning.current = runsNow
    setRuns(runsNow)
  }, [onSorted, setNewOrder, setRuns, version])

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
  const changes = () => {   // what was said is about the rules before
    setError(null)
    setResult(null)
  }
  const setRules = (rules: Record<number, string>) => {
    changes()
    const saved = new Map(boxes.map(b => [b.number, b.rule ?? '']))
    setDrafts(d => Object.fromEntries(Object.entries({ ...d, ...rules }).map(([number, rule]) => [number, withoutLoneOrder(rule)] as const)
      .filter(([number, rule]) => !sameRule(rule, saved.get(Number(number)) ?? ''))))
  }
  const changedRules = Object.fromEntries(changed.map(b => [b.number, ruleOf(b)]))
  const look = useSortPreview(newOrder, changedRules, layout === 'one' ? shown?.id ?? 0 : 0, version, running || !state?.enabled || !shown)
  const pickLayout = (next: Layout) => {
    setLayout(next)
    try {
      localStorage.setItem(LAYOUT_KEY, next)
    } catch { /* it is only not remembered */ }
  }

  const sort = async () => {
    setAsking(true)
    changes()
    try {
      take(await api.post<StorageSortState>('/api/storage/sort', {
        order: newOrder,
        rules: changedRules,
      }))
    } catch (err) {
      setError(err instanceof Error ? err.message : 'The sort could not be started.')
    }
    setAsking(false)
  }

  if (!state) {
    return (
      <div className={`${card} flex-1 items-center justify-center p-10`}>
        {error ? <p className="text-[13px] text-red-400">{error}</p> : <Activity className="w-6 h-6 text-blue-500 animate-spin" />}
      </div>
    )
  }
  if (!state.enabled || !shown) {
    return (
      <p className={`${card} p-10 text-center text-[13px] text-neutral-400`}>
        {!state.enabled ? 'Sorting is switched off right now.' : 'There is nothing to sort yet. The first strongbox comes with the first item you store.'}
      </p>
    )
  }

  const leftOver = boxes.filter(b => !ruleOf(b) && !b.label && b.category === 'General').sort((a, b) => a.number - b.number)   // filled in this order
  const left = changed.filter(b => !ruleOf(b) && b.label && b.count > 0)
  const plan = look.preview && !running && (
    <p className="text-white">
      <b>{look.preview.moves === 0 ? look.preview.noPlace > 0 ? 'Nothing will move.' : 'Everything is in its strongbox already.' : `${look.preview.moves.toLocaleString()} item${look.preview.moves === 1 ? '' : 's'} will move.`}</b>{' '}
      <span className="text-neutral-300">{leftOver.length > 0 ? `What fits nowhere goes to ${leftOver[0].name}${leftOver.length > 1 ? ', then the next one without a rule' : ''}.` : 'No strongbox takes what is left over.'}</span>
      {look.preview.noPlace > 0 && <span className="text-amber-400"> {look.preview.noPlace.toLocaleString()} item{look.preview.noPlace === 1 ? ' has' : 's have'} no strongbox to go to, or no room in it.</span>}
      {left.length > 0 && <span className="text-amber-400"> {left.map(b => b.name).join(', ')}: with a name and no rule, what is in there stays.</span>}
    </p>
  )
  const props = { boxes, words: state.words, ruleOf, setRules, preview: look.preview }

  return (
    <div className="lg:flex-1 lg:min-h-0 flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-x-5 gap-y-2 shrink-0">
        <div className="flex flex-wrap gap-1.5" role="group" aria-label="Layout">
          {LAYOUTS.map(([key, label], n) => (
            <button key={key} type="button" aria-pressed={layout === key} onClick={() => pickLayout(key)} className={`px-3 py-1.5 rounded-lg border text-[13px] font-semibold ${layout === key ? 'bg-blue-600 border-blue-600 text-white' : 'border-neutral-700 text-neutral-300 hover:text-white'}`}>{n + 1}. {label}</button>
          ))}
        </div>
        <label className="flex items-center gap-2 text-[13px] text-neutral-300">
          Order in the strongboxes
          <select value={order} onChange={e => { changes(); setNewOrder(e.target.value === state.order ? null : e.target.value as StorageOrder) }} className="bg-neutral-900 border border-neutral-700 rounded-lg px-2.5 py-1.5 text-[13px] text-white focus:outline-none focus:border-blue-400">
            {ORDERS.map(([key, label]) => <option key={key} value={key}>{label}</option>)}
          </select>
        </label>
        <button type="button" onClick={onClose} className="sm:ml-auto px-3 py-1.5 rounded-lg border border-neutral-700 text-[13px] text-neutral-300 hover:text-white">Back to the strongboxes</button>
      </div>

      <div className="lg:flex-1 lg:min-h-0">
        {layout === 'one' && <SortOneAtATime {...props} selected={shown} onSelect={setSelected} items={look.items} failed={!!look.error} />}
        {layout === 'table' && <SortTable {...props} />}
        {layout === 'drag' && <SortDragAndDrop {...props} />}
        {layout === 'kind' && <SortByKind {...props} />}
      </div>

      <div className="flex flex-wrap sm:flex-nowrap items-center gap-2 px-4 py-2.5 rounded-xl border border-neutral-700 bg-neutral-900 shrink-0">
        <div className="flex-1 basis-full sm:basis-0 min-w-0 max-h-28 overflow-y-auto custom-scrollbar text-[13px]" role="status">
          {error || (look.error && !running) ? <p className="text-red-400">{error ?? look.error}</p>
            : state.place > 0 ? <p className="text-white">Waiting: number {state.place} in the line.</p>
            : running ? <p className="text-white">Sorting...</p>
            : result?.length ? result.map((line, n) => <p key={n} className={n === 0 ? 'text-white' : 'text-neutral-400'}>{line}</p>)
            : plan || <p className="text-neutral-400">Every item in your account strongboxes goes where its rule says.</p>}
        </div>
        {dirty && !running && (
          <button type="button" onClick={() => { setDrafts({}); setNewOrder(null); changes() }} className="px-3 py-1.5 rounded-lg border border-neutral-700 text-[13px] text-neutral-300 hover:text-white">Undo changes</button>
        )}
        <button type="button" onClick={sort} disabled={running || asking || wait > 0} className="shrink-0 px-4 py-1.5 rounded-lg bg-blue-600 hover:bg-blue-500 disabled:bg-neutral-800 disabled:text-neutral-400 text-[13px] font-bold text-white">
          {running ? 'Sorting...' : wait > 0 ? `Sort in ${wait > 60 ? `${Math.ceil(wait / 60)} min` : `${wait} s`}` : dirty ? 'Save and sort' : 'Sort now'}
        </button>
      </div>
    </div>
  )
}
