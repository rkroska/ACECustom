import { FormEvent, ReactNode, useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useSearchParams } from 'react-router-dom'
import { Activity, ArrowRightLeft, ArrowUpDown, Image, Package, Pencil, RefreshCw, Search } from 'lucide-react'
import { api } from '../../services/api'
import { searchItems } from '../../services/itemSearch'
import SearchWordsHelp from '../character/SearchWordsHelp'
import { keywordsText } from '../../utils/searchWords'
import { moveItems, MoveResult, PickedItem, Place } from '../../services/storageMoves'
import { AccountItemSearchResult, InventoryItem, StorageBox, StorageItem, StorageOrder, StorageOverview, StorageSortState } from '../../types'
import { getIconUrl } from '../../utils/icon'
import { sameRule } from '../../utils/sortRule'
import StorageItemDetails from './StorageItemDetails'
import StorageItemRow, { ListedItem } from './StorageItemRow'
import StorageMoveDialog from './StorageMoveDialog'
import StorageNameField from './StorageNameField'
import StoragePicturePicker from './StoragePicturePicker'
import StorageResult, { StorageNews } from './StorageResult'
import StorageSort from './StorageSort'
import { reorder, useRowDrag } from './useRowDrag'

interface Group {
  title: string | null
  items: ListedItem[]
  /** Nothing in here can be moved: it is worn. */
  fixed?: boolean
}

/** A character's items by where they are: worn, the main pack, then each pack by its name. */
function groupCarried(items: InventoryItem[], character: number): Group[] {
  const packs = items.filter(i => i.isContainer && i.containerGuid === character)
  const inPack = new Set(packs.map(p => p.guid))
  const loose = items.filter(i => !i.isContainer)
  return [
    { title: 'Worn', items: loose.filter(i => i.isEquipped), fixed: true },
    { title: 'Main pack', items: loose.filter(i => !i.isEquipped && !inPack.has(i.containerGuid)) },
    ...packs.map(p => ({ title: p.name, items: loose.filter(i => !i.isEquipped && i.containerGuid === p.guid) })),
  ]
}

const matches = (item: ListedItem, words: string) =>
  !words || item.name.toLowerCase().includes(words) || (item.kind ?? '').toLowerCase().includes(words) || (!!item.attuned && words === 'attuned')

const count = (n: number) => `${n.toLocaleString()} item${n === 1 ? '' : 's'}`

const errorText = (err: unknown) => err instanceof Error ? err.message : 'Something went wrong. Try again.'

const heading = 'px-3 pt-3 pb-1 text-[11px] font-bold text-neutral-400'
const card = 'bg-neutral-950/50 border border-neutral-800 rounded-xl overflow-hidden flex flex-col'

/**
 * The strongboxes of an account and the packs of its characters: places on the left, what is in the chosen one in the middle, an item's details
 * on the right. On the own account strongboxes can be named and dragged to another place, and items moved, dragged and sorted when the server allows it. `character` = staff looking at the
 * account of that character: they only look.
 */
export default function StorageView({ character, className = '' }: { character?: number; className?: string }) {
  const [params, setParams] = useSearchParams()
  const query = params.get('q')?.trim() ?? ''
  const searching = query.length >= 2
  const [overview, setOverview] = useState<StorageOverview | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [reads, setReads] = useState(0)   // one more = read everything again
  const [version, setVersion] = useState(0)
  const [content, setContent] = useState<{ place: Place; groups?: Group[]; error?: string } | null>(null)
  const [found, setFound] = useState<{ q: string; result?: AccountItemSearchResult | null; error?: string } | null>(null)
  const [busy, setBusy] = useState(true)
  const [words, setWords] = useState(query)
  const [filter, setFilter] = useState('')
  const [tooShort, setTooShort] = useState(false)
  const details = useRef<HTMLDivElement>(null)
  const [naming, setNaming] = useState<number | null>(null)   // the strongbox whose name is being typed
  const [picturing, setPicturing] = useState<StorageBox | null>(null)   // the strongbox whose picture is being picked
  const dragRow = useRowDrag()                                // a strongbox, or an item, on its way to another place in its list
  const [movingOn, setMovingOn] = useState(false)             // "Move items" is on: the lists have tick boxes
  const [picks, setPicks] = useState<PickedItem[]>([])
  const [choosing, setChoosing] = useState(false)             // the "Move to" window is open
  const [moving, setMoving] = useState(false)
  const ordering = useRef(false)                              // a new order is being saved
  const changing = useRef(false)                              // a second click on the way out of the window is not a second move
  const [news, setNews] = useState<StorageNews | null>(null)
  const [drafts, setDrafts] = useState<Record<number, string>>({})   // the Sort view's, see there
  const [newOrder, setNewOrder] = useState<StorageOrder | null>(null)

  // what a strongbox is, on mouse-over: beside the list, never under the mouse (the browser's own tooltip hid the row)
  const [hint, setHint] = useState<{ text: string; x: number; y: number; below: boolean } | null>(null)
  const hintTimer = useRef(0)
  const showHint = (row: HTMLElement, text: string) => {
    window.clearTimeout(hintTimer.current)
    hintTimer.current = window.setTimeout(() => {
      const r = row.getBoundingClientRect()
      const below = r.right + 280 > window.innerWidth   // a narrow screen: under the row
      setHint({ text, x: below ? r.left + 12 : r.right + 8, y: below ? r.bottom + 4 : r.top + r.height / 2, below })
    }, 350)
  }
  const hideHint = () => {
    window.clearTimeout(hintTimer.current)
    setHint(null)
  }
  useEffect(() => {
    if (!hint) return
    const off = () => setHint(null)
    window.addEventListener('scroll', off, true)
    return () => window.removeEventListener('scroll', off, true)
  }, [hint])
  useEffect(() => () => window.clearTimeout(hintTimer.current), [])

  const [sortRuns, setSortRuns] = useState(false)
  const enabled = overview?.enabled === true
  const boxes = overview?.boxes ?? []
  const characters = overview?.characters ?? []
  const asked = params.get('place')
  const places: Place[] = [...boxes.map(b => `b${b.id}` as Place), ...characters.map(c => `c${c.guid}` as Place)]
  const known = places.find(p => p === asked)
  const place = known ?? places[0] ?? null
  const itemGuid = Number(params.get('item') ?? 0)
  const canMove = overview?.canMove === true
  const sorting = canMove && params.get('view') === 'sort'

  /** Changes the address, which the page follows: Back and a copied link work. Picking an item adds no step to go back through. */
  const go = useCallback((change: Record<string, string | null>, replace = false) => {
    setParams(prev => {
      const next = new URLSearchParams(prev)
      for (const [key, value] of Object.entries(change)) {
        if (value) next.set(key, value)
        else next.delete(key)
      }
      return next
    }, { replace })
  }, [setParams])

  // what the address says NOW: after an await, the params (and go) of the render that started it can be old
  const paramsNow = useRef(params)
  useEffect(() => { paramsNow.current = params })
  /** The free first strongbox has an id of its own now: the address follows it, only while it is still the one picked. */
  const follow = (from: Place, to: Place) => {
    const now = paramsNow.current
    if (to === from || now.get('place') !== from) return
    const next = new URLSearchParams(now)
    next.set('place', to)
    setParams(next, { replace: true })
  }

  const readAgain = useCallback(() => {
    setBusy(true)
    setReads(n => n + 1)
  }, [])

  useEffect(() => {
    const controller = new AbortController()
    api.get<StorageOverview>(`/api/storage${character ? `?character=${character}` : ''}`, { signal: controller.signal })
      .then(data => {
        setOverview(data)
        setVersion(n => n + 1)
        setError(null)
        const rules = new Map((data?.boxes ?? []).filter(b => !b.bound).map(b => [String(b.number), b.rule ?? '']))
        setDrafts(d => Object.fromEntries(Object.entries(d).filter(([number, rule]) => rules.has(number) && !sameRule(rule, rules.get(number)!))))   // saved by now
      })
      .catch(err => { if (!controller.signal.aborted) setError(errorText(err)) })
      .finally(() => { if (!controller.signal.aborted) setBusy(false) })
    return () => controller.abort()
  }, [character, reads])

  useEffect(() => {
    if (!enabled || searching || !place || place === 'b0') return   // b0 = the free first strongbox, nothing was put in it yet
    const id = Number(place.slice(1))
    const controller = new AbortController()
    const read: Promise<Group[]> = place.startsWith('b')
      ? api.get<StorageItem[]>(`/api/storage/box/${id}`, { signal: controller.signal }).then(items => [{ title: null, items: items ?? [] }])
      : api.get<InventoryItem[]>(`/api/character/inventory/${id}`, { signal: controller.signal }).then(items => groupCarried(items ?? [], id))
    read.then(groups => setContent({ place, groups }))
      .catch(err => { if (!controller.signal.aborted) setContent({ place, error: errorText(err) }) })
    return () => controller.abort()
  }, [enabled, searching, place, reads])

  const leftTheSort = sortRuns && !sorting
  useEffect(() => {   // the lists are read again when it is done
    if (!leftTheSort) return
    const controller = new AbortController()
    const timer = window.setInterval(() => {
      api.get<StorageSortState>('/api/storage/sort', { signal: controller.signal })
        .then(s => {
          if (!s || s.sorting || s.place > 0) return
          setSortRuns(false)
          readAgain()
        })
        .catch(() => { /* asked again */ })
    }, 2500)
    return () => { controller.abort(); window.clearInterval(timer) }
  }, [leftTheSort, readAgain])

  // the address is the search: typing only fills the box, Enter asks
  const [seenQuery, setSeenQuery] = useState(query)
  if (query !== seenQuery) {
    setSeenQuery(query)
    setWords(query)
  }
  const [seenPlace, setSeenPlace] = useState(place)
  if (place !== seenPlace) {   // a filter is for the place it was typed in
    setSeenPlace(place)
    setFilter('')
  }
  const list = sorting ? 'sort' : searching ? `q${query}` : place
  const [seenList, setSeenList] = useState(list)
  if (list !== seenList) {     // what is picked is always in the list on the screen
    setSeenList(list)
    setPicks([])
    setChoosing(false)
    if (sorting) setNews(null)   // it would lie over the Sort button
  }
  useEffect(() => {
    if (query.length < 2) return
    let stale = false
    searchItems(query, () => stale, character)
      .then(result => { if (!stale) setFound({ q: query, result }) })
      .catch(err => { if (!stale) setFound({ q: query, error: errorText(err) }) })
    return () => { stale = true }
  }, [query, character, reads])

  const submit = (e: FormEvent) => {
    e.preventDefault()
    const q = words.trim()
    setTooShort(q.length === 1)
    if (q.length === 1) return
    if (q !== query || sorting) go({ q: q || null, item: null, view: null })
    else if (searching) readAgain()
  }
  const choosePlace = (next: Place) => go({ place: next, item: null, q: null, view: null })
  /** The strongboxes are read again too: the search can have found things in one that is newer than this page. */
  const endSearch = () => {
    go({ q: null })
    readAgain()
  }
  const chooseItem = (guid: number, at: Place) => {
    go({ item: String(guid), place: at }, true)
    if (window.matchMedia('(max-width: 1023px)').matches) details.current?.scrollIntoView({ behavior: 'smooth' })
  }

  const foundNow = found?.q === query ? found : null
  const results = useMemo(() => {
    const r = foundNow?.result
    if (!r) return []
    const boxName = new Map((r.stored?.boxes ?? []).map(b => [b.id, b.ownerName ? `${b.name}, ${b.ownerName}` : b.name]))
    const seen = new Set<number>()   // one row per item: picks are kept by guid, so an item read in two places mid-move shows once (its first, a strongbox)
    return [
      ...(r.stored?.items ?? []).map(i => ({ item: i as ListedItem, at: `b${i.boxId}` as Place, where: boxName.get(i.boxId) ?? 'Strongbox', fixed: false })),
      ...r.matches.map(m => ({ item: m.item as ListedItem, at: `c${m.characterGuid}` as Place, where: `${m.characterName}, ${m.location}`, fixed: m.item.isEquipped || m.item.isContainer })),
    ].filter(row => !seen.has(row.item.guid) && !!seen.add(row.item.guid))
  }, [foundNow])
  const foundTotal = (foundNow?.result?.totalMatches ?? 0) + (foundNow?.result?.stored?.total ?? 0)

  const shown = place === 'b0' ? { groups: [] as Group[], error: undefined } : content?.place === place ? content : null
  const listed = useMemo(() => {
    const f = filter.trim().toLowerCase()
    return (content?.place === place ? content?.groups ?? [] : []).map(g => ({ ...g, items: g.items.filter(i => matches(i, f)) })).filter(g => g.items.length > 0)
  }, [content, place, filter])

  if (!overview) {
    return (
      <div className={`${className} flex flex-col items-center justify-center gap-4 text-center p-8 min-h-[300px]`}>
        {error ? (
          <>
            <p className="text-sm text-red-400">{error}</p>
            <button type="button" onClick={readAgain} className="px-4 py-2 rounded-xl bg-neutral-800 hover:bg-neutral-700 text-sm text-white">Try again</button>
          </>
        ) : <Activity className="w-8 h-8 text-blue-500 animate-spin" />}
      </div>
    )
  }
  if (!overview.enabled) {
    return <p className={`${className} p-12 text-center text-sm text-neutral-400`}>Storage is turned off on the server right now.</p>
  }

  const box = boxes.find(b => `b${b.id}` === place)
  const owner = characters.find(c => `c${c.guid}` === place)
  const total = (shown?.groups ?? []).reduce((n, g) => n + g.items.length, 0)
  const picked = searching
    ? results.find(r => r.item.guid === itemGuid && r.at === asked)?.item ?? null
    : shown?.groups?.flatMap(g => g.items).find(i => i.guid === itemGuid) ?? null
  const pickedAt = searching ? asked : place
  const pickedUrl = pickedAt ? `/api/storage/${pickedAt.startsWith('b') ? 'box' : 'character'}/${pickedAt.slice(1)}/item/${itemGuid}` : ''
  const gone = itemGuid > 0 && !searching && !!known && !!shown?.groups   // a copied link, or the item was moved meanwhile

  // ---- changes: the own account only

  const own = boxes.filter(b => !b.bound)
  const bound = boxes.filter(b => b.bound)
  const order = [...bound, ...own]   // as the list on the left shows them
  const saveName = async (b: StorageBox, name: string) => {
    try {
      const answer = await api.post<{ id: number }>(`/api/storage/box/${b.id}/name`, { name })
      if (answer) follow(`b${b.id}`, `b${answer.id}`)   // the free first strongbox is a real one now
      readAgain()
      return null
    } catch (err) {
      return errorText(err)
    }
  }
  const savePicture = async (b: StorageBox, icon: number | null) => {
    try {
      const answer = await api.post<{ id: number }>(`/api/storage/box/${b.id}/look`, { icon })
      if (answer) follow(`b${b.id}`, `b${answer.id}`)   // the free first strongbox is a real one now
      readAgain()
      return null
    } catch (err) {
      return errorText(err)
    }
  }
  const nameNext = (b: StorageBox, step: -1 | 0 | 1) =>
    setNaming(now => now !== b.id ? now : step === 0 ? null : order[order.findIndex(x => x.id === b.id) + step]?.id ?? null)   // another one was opened meanwhile

  /** A new order is on the screen already; the reading after it has the last word. */
  const saveOrder = async (url: string, body: object) => {
    ordering.current = true
    try {
      await api.post(url, body)
      setNews(n => n?.result ? n : null)   // an earlier order's error; a move's Undo stays
    } catch (err) {
      setNews(n => n?.result ? { ...n, text: `${n.text} ${errorText(err)}` } : { text: errorText(err), undo: false })   // a move's Undo stays
    }
    ordering.current = false
    readAgain()
  }
  const kindOf = (b: StorageBox) => b.bound ? `personal ${b.ownerGuid}` : 'account'   // a strongbox is dragged among its own kind
  const dropBox = (id: number, onto: number, after: boolean) => {
    const dragged = boxes.find(b => b.id === id)
    if (!dragged || ordering.current) return
    const group = boxes.filter(b => kindOf(b) === kindOf(dragged))
    const next = reorder(group, b => b.id, id, onto, after)
    if (!next) return
    const left = [...next]
    setOverview({ ...overview, boxes: boxes.map(b => kindOf(b) === kindOf(dragged) ? left.shift()! : b) })
    saveOrder('/api/storage/order', { boxes: next.map(b => b.id) })
  }
  const dropItem = (guid: number, onto: number, after: boolean) => {
    const items = box && content?.place === place ? content.groups?.[0]?.items : undefined   // all of them, whatever the filter shows
    const next = items && !ordering.current ? reorder<ListedItem>(items, i => i.guid, guid, onto, after) : null
    if (!box || !next) return
    setContent({ place: `b${box.id}`, groups: [{ title: null, items: next }] })
    saveOrder(`/api/storage/box/${box.id}/place`, { item: guid, onto, after })
  }

  const online = new Set(characters.filter(c => c.isOnline).map(c => `c${c.guid}`))
  const canPick = (at: Place, fixed?: boolean) => canMove && movingOn && !fixed && (at.startsWith('b') || online.has(at))
  const ticked = new Set(picks.map(p => p.guid))
  const asPick = (i: ListedItem, at: Place): PickedItem => ({ guid: i.guid, name: i.name, at, attuned: !!i.attuned })
  const tick = (i: ListedItem, at: Place) => setPicks(p => ticked.has(i.guid) ? p.filter(x => x.guid !== i.guid) : [...p, asPick(i, at)])
  const pickable = searching
    ? results.filter(r => canPick(r.at, r.fixed)).map(r => asPick(r.item, r.at))
    : place ? listed.filter(g => canPick(place, g.fixed)).flatMap(g => g.items.map(i => asPick(i, place))) : []
  const allTicked = pickable.length > 0 && pickable.every(p => ticked.has(p.guid))
  const tickAll = () => setPicks(p => allTicked ? [] : [...p, ...pickable.filter(x => !ticked.has(x.guid))])

  const placeName = (at: Place) =>
    at.startsWith('c') ? `the packs of ${characters.find(c => `c${c.guid}` === at)?.name ?? 'a character'}` : boxes.find(b => `b${b.id}` === at)?.name ?? 'the strongbox'
  const move = async (items: PickedItem[], to: Place) => {
    if (changing.current) return
    changing.current = true
    setChoosing(false)
    setNews(null)
    setMoving(true)
    const result = await moveItems(items, to)
    changing.current = false
    setMoving(false)
    setPicks(p => p.filter(x => !items.some(i => i.guid === x.guid)))
    setNews({ text: `${count(result.moved.length)} moved to ${placeName(to)}.`, result, undo: result.moved.length > 0 })
    follow(to, result.to)   // moved into the free first strongbox: it has an id of its own now
    readAgain()
  }
  /** Everything back to where it came from. */
  const undo = async ({ moved, to }: MoveResult) => {
    if (changing.current) return
    changing.current = true
    setNews(null)
    setMoving(true)
    const back: MoveResult = { moved: [], to, stayed: [], stopped: null }
    for (const from of new Set(moved.map(i => i.at))) {
      const part = await moveItems(moved.filter(i => i.at === from).map(i => ({ ...i, at: to })), from)
      back.moved.push(...part.moved)
      back.stayed.push(...part.stayed)
      back.stopped = part.stopped ?? back.stopped
    }
    changing.current = false
    setMoving(false)
    setNews({ text: `${count(back.moved.length)} moved back.`, result: back, undo: false })
    readAgain()
  }

  /** @param tip shown on mouse-over; the name when there is none */
  const placeButton = (key: Place, name: string, picture: ReactNode, under: ReactNode, named?: StorageBox, tip?: string) => {
    const active = key === place && !searching && !sorting
    const drag = named && dragRow({
      id: named.id, name: named.name, group: kindOf(named), onDrop: dropBox,
      can: overview.canRename && naming === null && named.id !== 0 && boxes.filter(b => kindOf(b) === kindOf(named)).length > 1,
    })
    const look = `group flex items-center border-l-[3px] transition-colors ${active ? 'bg-blue-600/15 border-blue-600' : 'border-transparent hover:bg-white/[0.04]'}`
    if (named && naming === named.id) {
      return (
        <div key={key} className={`${look} gap-2.5 px-2.5 py-1.5`}>
          {picture}
          <StorageNameField box={named} onSave={n => saveName(named, n)} onDone={step => nameNext(named, step)} />
        </div>
      )
    }
    return (
      <div
        key={key}
        {...drag}
        className={`${look} ${drag?.className ?? ''}`}
        title={drag?.draggable ? 'Drag it up or down to change its place' : undefined}
      >
        <button type="button" onClick={() => choosePlace(key)} onDoubleClick={named && (() => setNaming(named.id))} aria-current={active} aria-description={tip} onMouseEnter={e => showHint(e.currentTarget.parentElement ?? e.currentTarget, tip ?? name)} onMouseLeave={hideHint} onMouseDown={hideHint} className="flex-1 min-w-0 flex items-center gap-2.5 px-2.5 py-1.5 text-left">
          {picture}
          <span className="flex-1 min-w-0">
            <span className="block truncate text-[13px] font-semibold text-neutral-200">{name}</span>
            {under}
          </span>
        </button>
        {named && (
          <button type="button" onClick={() => setPicturing(named)} title={`A picture for ${name}`} aria-label={`A picture for ${name}`} className="shrink-0 p-2 rounded-md text-neutral-500 hover:text-white lg:opacity-0 group-hover:opacity-100 focus-visible:opacity-100">
            <Image className="w-3.5 h-3.5" />
          </button>
        )}
        {named && (
          <button type="button" onClick={() => setNaming(named.id)} title={`Rename ${name}`} aria-label={`Rename ${name}`} className="shrink-0 p-2 mr-1 rounded-md text-neutral-500 hover:text-white lg:opacity-0 group-hover:opacity-100 focus-visible:opacity-100">
            <Pencil className="w-3.5 h-3.5" />
          </button>
        )}
      </div>
    )
  }
  const boxButton = (b: StorageBox) => {
    return placeButton(`b${b.id}`, b.name, <img src={getIconUrl(b)} alt="" draggable={false} className="w-7 h-7 object-contain shrink-0" loading="lazy" />, (
      <>
        <span className="block truncate text-[11px] text-neutral-400">{b.count}/{b.maxItems}{b.ownerName && `, ${b.ownerName}`}</span>
        <span className="block h-[3px] mt-1 rounded bg-neutral-800">
          <span className="block h-[3px] rounded bg-blue-600" style={{ width: `${Math.min(100, b.count / b.maxItems * 100)}%` }} />
        </span>
      </>
    ), overview.canRename ? b : undefined, b.rule ? `${b.name}\nSorts: ${b.rule}` : undefined)
  }

  return (
    <div className={`${className} flex flex-col gap-3 lg:min-h-0`}>
      {hint && createPortal(
        <div role="tooltip" style={{ left: hint.x, top: hint.y }} className={`fixed z-50 max-w-[260px] px-3 py-2 rounded-lg border border-neutral-600 bg-neutral-900 shadow-lg pointer-events-none whitespace-pre-line text-[12px] text-neutral-200 ${hint.below ? '' : '-translate-y-1/2'}`}>
          {hint.text}
        </div>,
        document.body,
      )}
      <form onSubmit={submit} className="flex flex-wrap sm:flex-nowrap items-center gap-2 shrink-0">
        <div className="relative flex-1 basis-full sm:basis-0 min-w-0">
          <Search className="absolute left-3 top-1/2 -translate-y-1/2 w-4 h-4 text-neutral-400" />
          <input
            type="text"
            value={words}
            onChange={e => setWords(e.target.value)}
            placeholder="Search every strongbox and every character - a name, or words like rend, slayer, t16"
            aria-label="Search every strongbox and every character"
            className="w-full bg-neutral-950 border border-neutral-800 rounded-xl py-2.5 pl-10 pr-4 text-sm text-white placeholder-neutral-600 focus:outline-none focus:border-blue-500/50"
          />
        </div>
        <button type="submit" className="px-4 py-2.5 rounded-xl bg-blue-600 hover:bg-blue-500 text-white text-[13px] font-bold">Search</button>
        {searching && (
          <button type="button" onClick={endSearch} className="px-3 py-2.5 rounded-xl border border-neutral-800 text-neutral-300 hover:text-white text-[13px]">Clear</button>
        )}
        {canMove && (
          <button type="button" onClick={() => { setMovingOn(on => sorting || !on); setPicks([]); if (sorting) go({ view: null }) }} aria-pressed={movingOn && !sorting} className={`flex items-center gap-1.5 px-3 py-2.5 rounded-xl border text-[13px] font-bold ${movingOn && !sorting ? 'bg-blue-600/20 border-blue-600 text-white' : 'border-neutral-800 text-neutral-300 hover:text-white'}`}>
            <ArrowRightLeft className="w-4 h-4" /> Move items
          </button>
        )}
        {canMove && (
          <button type="button" onClick={() => go({ view: sorting ? null : 'sort', q: null, item: null })} aria-pressed={sorting} className={`flex items-center gap-1.5 px-3 py-2.5 rounded-xl border text-[13px] font-bold ${sorting ? 'bg-blue-600/20 border-blue-600 text-white' : 'border-neutral-800 text-neutral-300 hover:text-white'}`}>
            <ArrowUpDown className="w-4 h-4" /> Sort
          </button>
        )}
        <button type="button" onClick={readAgain} title="Read it again" aria-label="Read it again" className="p-2.5 rounded-xl border border-neutral-800 text-neutral-400 hover:text-white">
          <RefreshCw className={`w-4 h-4 ${busy ? 'animate-spin' : ''}`} />
        </button>
      </form>
      <SearchWordsHelp />
      {error && <p className="text-[13px] text-red-400 shrink-0">{error}</p>}
      {tooShort && <p className="text-[13px] text-red-400 shrink-0">Enter at least 2 characters.</p>}
      {asked && !known && !searching && !busy && <p className="text-[13px] text-amber-400 shrink-0">That strongbox or character is not on this account.</p>}

      {sorting ? (
        <StorageSort boxes={own.filter(b => b.id !== 0)} drafts={drafts} setDrafts={setDrafts} newOrder={newOrder} setNewOrder={setNewOrder} version={version} reading={busy} runs={sortRuns} setRuns={setSortRuns} onSorted={readAgain} onClose={() => go({ view: null })} />
      ) : (
      <div className="lg:flex-1 lg:min-h-0 grid gap-3 grid-cols-1 lg:grid-cols-[240px_minmax(0,1fr)] lg:grid-rows-[minmax(0,3fr)_minmax(0,2fr)] xl:grid-cols-[240px_minmax(0,1.15fr)_minmax(340px,1fr)] xl:grid-rows-[minmax(0,1fr)]">
        <nav className={`${card} min-h-0 max-h-72 lg:max-h-none lg:row-span-2 xl:row-span-1`} aria-label="Places">
          <div className="overflow-y-auto custom-scrollbar pb-2">
            {bound.length > 0 && <div className={heading}>Personal Strongboxes</div>}
            {bound.map(boxButton)}
            {own.length > 0 && <div className={heading}>Account Strongboxes</div>}
            {own.map(boxButton)}
            {characters.length > 0 && <div className={heading}>Characters</div>}
            {characters.map(c => placeButton(
              `c${c.guid}`, c.name,
              <span className={`w-2 h-2 rounded-full shrink-0 ${c.isOnline ? 'bg-green-500' : 'bg-neutral-600'}`} />,
              <span className="block text-[11px] text-neutral-400">{c.isOnline ? 'in the game' : 'logged out'}</span>,
            ))}
          </div>
        </nav>

        <div className={`${card} min-h-[200px] lg:min-h-0 max-h-[70vh] lg:max-h-none`}>
          <div className="flex items-center gap-4 min-h-[52px] px-4 py-2 bg-neutral-800/70 border-b-2 border-neutral-700 shrink-0">
            {searching ? (
              <>
                <h2 className="flex-1 min-w-0 truncate text-[15px] font-bold text-white">
                  Search: {query}
                  {keywordsText(foundNow?.result, query) && <span className="ml-2 text-[12px] font-normal text-neutral-400">{keywordsText(foundNow?.result, query)}</span>}
                </h2>
                {foundNow && !foundNow.error && <span className="shrink-0 text-[13px] text-neutral-300">{foundTotal.toLocaleString()} found{results.length < foundTotal && `, ${results.length} shown`}</span>}
              </>
            ) : (
              <>
                <h2 className="flex-1 min-w-0 truncate text-[15px] font-bold text-white">
                  {box?.name ?? owner?.name ?? 'Storage'}
                  {box?.ownerName && <span className="ml-2 text-[13px] font-normal text-neutral-400">{box.ownerName}</span>}
                </h2>
                {shown?.groups && <span className="shrink-0 text-[13px] text-neutral-300">{count(total)}</span>}
                <input
                  type="text"
                  value={filter}
                  onChange={e => setFilter(e.target.value)}
                  placeholder="Filter"
                  aria-label="Filter these items"
                  className="w-28 sm:w-40 bg-neutral-950 border border-neutral-800 rounded-lg px-2.5 py-1.5 text-[13px] text-white placeholder-neutral-600 focus:outline-none focus:border-blue-500/50"
                />
              </>
            )}
          </div>
          <div className="flex-1 overflow-y-auto custom-scrollbar py-2" key={searching ? `q${query}` : place}>
            {searching ? (
              <>
                {!foundNow && <Activity className="w-6 h-6 my-10 mx-auto text-blue-500 animate-spin" />}
                {foundNow?.error && <p className="p-6 text-center text-[13px] text-red-400">{foundNow.error}</p>}
                {foundNow?.result?.storedFailed && <p className="px-3 py-2 text-[13px] text-amber-400">The strongboxes could not be searched. These are only the characters' items.</p>}
                {foundNow?.result && foundTotal === 0 && !foundNow.result.storedFailed && <p className="p-10 text-center text-[13px] text-neutral-400">{foundNow.result.keywords?.length ? 'No item has that.' : 'No item with that name.'}</p>}
                {results.map(r => (
                  <StorageItemRow key={`${r.at}-${r.item.guid}`} item={r.item} note={r.where} selected={r.item === picked} onClick={() => chooseItem(r.item.guid, r.at)}
                    ticks={pickable.length > 0} ticked={ticked.has(r.item.guid)} onTick={canPick(r.at, r.fixed) ? () => tick(r.item, r.at) : undefined} />
                ))}
              </>
            ) : (
              <>
                {!shown && place && <Activity className="w-6 h-6 my-10 mx-auto text-blue-500 animate-spin" />}
                {shown?.error && <p className="p-6 text-center text-[13px] text-red-400">{shown.error}</p>}
                {shown?.groups && listed.length === 0 && (
                  <div className="p-10 text-center text-[13px] text-neutral-400">
                    <Package className="w-8 h-8 mx-auto mb-2 text-neutral-700" />
                    {total > 0 ? 'Nothing here matches the filter.' : 'Nothing in here.'}
                  </div>
                )}
                {place && listed.map((g, n) => (
                  <div key={n}>
                    {g.title && <div className={heading}>{g.title} ({g.items.length})</div>}
                    {g.items.map(i => (
                      <StorageItemRow key={i.guid} item={i} selected={i === picked} onClick={() => chooseItem(i.guid, place)}
                        ticks={pickable.length > 0} ticked={ticked.has(i.guid)} onTick={canPick(place, g.fixed) ? () => tick(i, place) : undefined}
                        drag={canMove && box ? dragRow({ id: i.guid, name: i.name, group: 'items', can: total > 1, onDrop: dropItem }) : undefined} />
                    ))}
                  </div>
                ))}
              </>
            )}
          </div>
          {canMove && movingOn && (
            <div className="flex items-center gap-2 px-4 py-2 border-t-2 border-neutral-700 bg-neutral-800/70 shrink-0">
              <span className="flex-1 min-w-0 truncate text-[13px] font-semibold text-white">
                {moving ? 'Moving...' : picks.length > 0 ? `${count(picks.length)} picked` : owner && !owner.isOnline && !searching ? 'Log this character in to move its items' : 'Pick the items to move'}
              </span>
              {!moving && pickable.length > 0 && (
                <button type="button" onClick={tickAll} className="px-3 py-1.5 rounded-lg border border-neutral-700 text-[13px] text-neutral-300 hover:text-white">{allTicked ? 'Pick none' : `Pick all ${pickable.length}`}</button>
              )}
              <button type="button" onClick={() => setChoosing(true)} disabled={moving || picks.length === 0} className="px-3 py-1.5 rounded-lg bg-blue-600 hover:bg-blue-500 disabled:bg-neutral-800 disabled:text-neutral-500 text-[13px] font-bold text-white">Move to...</button>
            </div>
          )}
        </div>

        <div ref={details} className={`${card} min-h-[70vh] lg:min-h-0`}>
          <div className="overflow-y-auto custom-scrollbar">
            <StorageItemDetails item={picked} url={pickedUrl} empty={gone ? 'That item is not in here any more.' : 'Click an item to see its details.'} />
          </div>
        </div>
      </div>
      )}
      {overview.canRename && <StoragePicturePicker box={picturing} onClose={() => setPicturing(null)} onPick={savePicture} />}
      {canMove && <StorageMoveDialog open={choosing && picks.length > 0} items={picks} overview={overview} onPick={to => move(picks, to)} onClose={() => setChoosing(false)} />}
      {news && <StorageResult news={news} onUndo={() => news.result && undo(news.result)} onClose={() => setNews(null)} />}
    </div>
  )
}
