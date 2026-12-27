import { Dispatch, SetStateAction, useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { Activity } from 'lucide-react'
import { api } from '../../services/api'
import { StorageBox, StorageOrder, StorageSortState } from '../../types'
import { sameRule, withoutLoneOrder } from '../../utils/sortRule'
import SortOneAtATime from './sort/SortOneAtATime'
import { ORDERS } from './sort/sortLayout'
import { useSortPreview } from './sort/useSortPreview'

const ASK_EVERY = 2500
const card = 'bg-neutral-950/50 border border-neutral-800 rounded-xl flex flex-col'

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
  const [error, setError] = useState<string | null>(null)
  const [asking, setAsking] = useState(false)
  const [result, setResult] = useState<string[] | null>(null)   // what the sort that just ended said, until the next change
  const wasRunning = useRef(runs)
  const [sortedAt, setSortedAt] = useState(-1)   // the version when the last sort ended
  const versionNow = useRef(version)   // the newest one: an answer to a POST from an older render must not end the freeze early
  useLayoutEffect(() => { versionNow.current = version }, [version])

  const [readFor, setReadFor] = useState(-1)   // the version the shown state was read for: Sort waits for the read after a Refresh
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
      setSortedAt(versionNow.current)
      onSorted()
    }
    wasRunning.current = runsNow
    setRuns(runsNow)
  }, [onSorted, setNewOrder, setRuns])

  useEffect(() => {
    const controller = new AbortController()
    let retry: number | undefined
    const ask = () => api.get<StorageSortState>('/api/storage/sort', { signal: controller.signal })
      .then(s => { take(s); setReadFor(version) })
      .catch(err => {
        if (controller.signal.aborted) return
        setError(err instanceof Error ? err.message : 'The sort could not be read.')
        if (!asksOn) retry = window.setTimeout(ask, ASK_EVERY)   // a failed read is tried again; Sort waits for it (CodeRabbit #699)
      })
    ask()
    const timer = asksOn ? window.setInterval(ask, ASK_EVERY) : undefined
    return () => { controller.abort(); window.clearInterval(timer); window.clearTimeout(retry) }
  }, [asksOn, take, version])   // Refresh (a new version) reads the sort's state again too: an order changed in the game shows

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
  const setRule = (b: StorageBox, rule: string) => {
    if (running || asking) return   // the sort takes what it was sent; a change meanwhile would be lost
    changes()
    const next = withoutLoneOrder(rule)
    setDrafts(d => sameRule(next, b.rule ?? '') ? Object.fromEntries(Object.entries(d).filter(([number]) => Number(number) !== b.number)) : { ...d, [b.number]: next })
  }
  const changedRules = Object.fromEntries(changed.map(b => [b.number, ruleOf(b)]))
  const look = useSortPreview(newOrder, changedRules, shown?.id ?? 0, version, running || !state?.enabled || !shown)

  const sort = async () => {
    setAsking(true)
    changes()
    try {
      const s = await api.post<StorageSortState>('/api/storage/sort', {
        order: newOrder,
        rules: changedRules,
      })
      if (s) wasRunning.current = true   // accepted: it ran, even if it is over by the time the answer comes
      take(s)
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

  return (
    <div className="lg:flex-1 lg:min-h-0 flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-x-5 gap-y-2 shrink-0">
        <label className="flex items-center gap-2 text-[13px] text-neutral-300">
          Order in the strongboxes
          <select value={order} disabled={running || asking} onChange={e => { changes(); setNewOrder(e.target.value === state.order ? null : e.target.value as StorageOrder) }} className="bg-neutral-900 border border-neutral-700 rounded-lg px-2.5 py-1.5 text-[13px] text-white focus:outline-none focus:border-blue-400">
            {ORDERS.map(([key, label]) => <option key={key} value={key}>{label}</option>)}
          </select>
        </label>
        <button type="button" onClick={onClose} className="sm:ml-auto px-3 py-1.5 rounded-lg border border-neutral-700 text-[13px] text-neutral-300 hover:text-white">Back to the strongboxes</button>
      </div>

      <div className="lg:flex-1 lg:min-h-0">
        <SortOneAtATime boxes={boxes} words={state.words} ruleOf={ruleOf} onChange={rule => setRule(shown, rule)} preview={look.preview} selected={shown} onSelect={setSelected} items={look.items} failed={!!look.error} />
      </div>

      <div className="flex flex-wrap sm:flex-nowrap items-center gap-2 px-4 py-2.5 rounded-xl border border-neutral-700 bg-neutral-900 shrink-0">
        <div className="flex-1 basis-full sm:basis-0 min-w-0 max-h-28 overflow-y-auto custom-scrollbar text-[13px]" role="status">
          {error || (look.error && !running) ? <p className="text-red-400">{error ?? look.error}</p>
            : state.place > 0 ? <p className="text-white">Waiting: number {state.place} in the line.</p>
            : running ? <p className="text-white">Sorting...</p>
            : result?.length ? result.map((line, n) => <p key={n} className={n === 0 ? 'text-white' : 'text-neutral-400'}>{line}</p>)
            : plan || <p className="text-neutral-400">Every item in your account strongboxes goes where its rule says.</p>}
        </div>
        {dirty && !running && !asking && (   // the POST took these drafts already
          <button type="button" onClick={() => { setDrafts({}); setNewOrder(null); changes() }} className="px-3 py-1.5 rounded-lg border border-neutral-700 text-[13px] text-neutral-300 hover:text-white">Undo changes</button>
        )}
        <button type="button" onClick={sort} disabled={running || asking || wait > 0 || readFor !== version} className="shrink-0 px-4 py-1.5 rounded-lg bg-blue-600 hover:bg-blue-500 disabled:bg-neutral-800 disabled:text-neutral-400 text-[13px] font-bold text-white">
          {running ? 'Sorting...' : wait > 0 ? `Sort in ${wait > 60 ? `${Math.ceil(wait / 60)} min` : `${wait} s`}` : dirty ? 'Save and sort' : 'Sort now'}
        </button>
      </div>
    </div>
  )
}
