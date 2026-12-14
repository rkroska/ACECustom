import { FormEvent, ReactNode, useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { Activity, Package, RefreshCw, Search } from 'lucide-react'
import { api } from '../../services/api'
import { searchItems } from '../../services/itemSearch'
import { AccountItemSearchResult, InventoryItem, StorageBox, StorageItem, StorageOverview } from '../../types'
import { getIconUrl } from '../../utils/icon'
import StorageItemDetails from './StorageItemDetails'
import StorageItemRow, { ListedItem } from './StorageItemRow'

/** A place in the list on the left, as the address has it: a strongbox ("b" + id) or a character ("c" + guid). */
type Place = `b${number}` | `c${number}`

interface Group {
  title: string | null
  items: ListedItem[]
}

/** A character's items by where they are: worn, the main pack, then each pack by its name. */
function groupCarried(items: InventoryItem[], character: number): Group[] {
  const packs = items.filter(i => i.isContainer && i.containerGuid === character)
  const inPack = new Set(packs.map(p => p.guid))
  const loose = items.filter(i => !i.isContainer)
  return [
    { title: 'Worn', items: loose.filter(i => i.isEquipped) },
    { title: 'Main pack', items: loose.filter(i => !i.isEquipped && !inPack.has(i.containerGuid)) },
    ...packs.map(p => ({ title: p.name, items: loose.filter(i => !i.isEquipped && i.containerGuid === p.guid) })),
  ]
}

const matches = (item: ListedItem, words: string) =>
  !words || item.name.toLowerCase().includes(words) || (item.kind ?? '').toLowerCase().includes(words) || (!!item.attuned && words === 'attuned')

const errorText = (err: unknown) => err instanceof Error ? err.message : 'Something went wrong. Try again.'

const heading = 'px-3 pt-3 pb-1 text-[11px] font-bold text-neutral-400'
const card = 'bg-neutral-950/50 border border-neutral-800 rounded-xl overflow-hidden flex flex-col'

/**
 * The strongboxes of an account and the packs of its characters: places on the left, what is in the chosen one in the middle, an item's details
 * on the right. It only looks. `character` = staff looking at the account of that character.
 */
export default function StorageView({ character, className = '' }: { character?: number; className?: string }) {
  const [params, setParams] = useSearchParams()
  const query = params.get('q')?.trim() ?? ''
  const searching = query.length >= 2
  const [overview, setOverview] = useState<StorageOverview | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [reads, setReads] = useState(0)   // one more = read everything again
  const [content, setContent] = useState<{ place: Place; groups?: Group[]; error?: string } | null>(null)
  const [found, setFound] = useState<{ q: string; result?: AccountItemSearchResult | null; error?: string } | null>(null)
  const [busy, setBusy] = useState(true)
  const [words, setWords] = useState(query)
  const [filter, setFilter] = useState('')
  const [tooShort, setTooShort] = useState(false)
  const details = useRef<HTMLDivElement>(null)

  const enabled = overview?.enabled === true
  const boxes = overview?.boxes ?? []
  const characters = overview?.characters ?? []
  const asked = params.get('place')
  const places: Place[] = [...boxes.map(b => `b${b.id}` as Place), ...characters.map(c => `c${c.guid}` as Place)]
  const known = places.find(p => p === asked)
  const place = known ?? places[0] ?? null
  const itemGuid = Number(params.get('item') ?? 0)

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

  const readAgain = () => {
    setBusy(true)
    setReads(n => n + 1)
  }

  useEffect(() => {
    const controller = new AbortController()
    api.get<StorageOverview>(`/api/storage${character ? `?character=${character}` : ''}`, { signal: controller.signal })
      .then(data => { setOverview(data); setError(null) })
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
    if (q !== query) go({ q: q || null, item: null })
    else if (searching) readAgain()
  }
  const choosePlace = (next: Place) => go({ place: next, item: null, q: null })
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
    return [
      ...(r.stored?.items ?? []).map(i => ({ item: i as ListedItem, at: `b${i.boxId}` as Place, where: boxName.get(i.boxId) ?? 'Strongbox' })),
      ...r.matches.map(m => ({ item: m.item as ListedItem, at: `c${m.characterGuid}` as Place, where: `${m.characterName}, ${m.location}` })),
    ]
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

  const placeButton = (key: Place, name: string, picture: ReactNode, under: ReactNode) => {
    const active = key === place && !searching
    return (
      <button
        key={key}
        type="button"
        onClick={() => choosePlace(key)}
        aria-current={active}
        className={`w-full flex items-center gap-2.5 px-2.5 py-1.5 text-left border-l-[3px] transition-colors ${active ? 'bg-blue-600/15 border-blue-600' : 'border-transparent hover:bg-white/[0.04]'}`}
      >
        {picture}
        <span className="flex-1 min-w-0">
          <span className="block truncate text-[13px] font-semibold text-neutral-200" title={name}>{name}</span>
          {under}
        </span>
      </button>
    )
  }
  const boxButton = (b: StorageBox) => {
    const full = b.count >= b.maxItems
    return placeButton(`b${b.id}`, b.name, <img src={getIconUrl(b)} alt="" className="w-7 h-7 object-contain shrink-0" loading="lazy" />, (
      <>
        <span className="block truncate text-[11px] text-neutral-400" title={b.rule ? `Sort rule: ${b.rule}` : undefined}>
          <span className={full ? 'text-amber-400' : ''}>{b.count}/{b.maxItems}</span>
          {b.ownerName && `, ${b.ownerName}`}{b.rule && `, sort: ${b.rule}`}
        </span>
        <span className="block h-[3px] mt-1 rounded bg-neutral-800">
          <span className={`block h-[3px] rounded ${full ? 'bg-amber-400' : 'bg-blue-600'}`} style={{ width: `${Math.min(100, b.count / b.maxItems * 100)}%` }} />
        </span>
      </>
    ))
  }
  const own = boxes.filter(b => !b.bound)
  const bound = boxes.filter(b => b.bound)

  return (
    <div className={`${className} flex flex-col gap-3 lg:min-h-0`}>
      <form onSubmit={submit} className="flex items-center gap-2 shrink-0">
        <div className="relative flex-1 min-w-0">
          <Search className="absolute left-3 top-1/2 -translate-y-1/2 w-4 h-4 text-neutral-400" />
          <input
            type="text"
            value={words}
            onChange={e => setWords(e.target.value)}
            placeholder="Search every strongbox and every character"
            aria-label="Search every strongbox and every character"
            className="w-full bg-neutral-950 border border-neutral-800 rounded-xl py-2.5 pl-10 pr-4 text-sm text-white placeholder-neutral-600 focus:outline-none focus:border-blue-500/50"
          />
        </div>
        <button type="submit" className="px-4 py-2.5 rounded-xl bg-blue-600 hover:bg-blue-500 text-white text-[13px] font-bold">Search</button>
        {searching && (
          <button type="button" onClick={endSearch} className="px-3 py-2.5 rounded-xl border border-neutral-800 text-neutral-300 hover:text-white text-[13px]">Clear</button>
        )}
        <button type="button" onClick={readAgain} title="Read it again" aria-label="Read it again" className="p-2.5 rounded-xl border border-neutral-800 text-neutral-400 hover:text-white">
          <RefreshCw className={`w-4 h-4 ${busy ? 'animate-spin' : ''}`} />
        </button>
      </form>
      {error && <p className="text-[13px] text-red-400 shrink-0">{error}</p>}
      {tooShort && <p className="text-[13px] text-red-400 shrink-0">Enter at least 2 characters.</p>}
      {asked && !known && !searching && !busy && <p className="text-[13px] text-amber-400 shrink-0">That strongbox or character is not on this account.</p>}

      <div className="lg:flex-1 lg:min-h-0 grid gap-3 grid-cols-1 lg:grid-cols-[240px_minmax(0,1fr)] lg:grid-rows-[minmax(0,3fr)_minmax(0,2fr)] xl:grid-cols-[240px_minmax(0,1fr)_310px] xl:grid-rows-[minmax(0,1fr)]">
        <nav className={`${card} min-h-0 max-h-72 lg:max-h-none lg:row-span-2 xl:row-span-1`} aria-label="Places">
          <div className="overflow-y-auto custom-scrollbar pb-2">
            {bound.length > 0 && <div className={heading}>Personal Strongboxes</div>}
            {bound.map(boxButton)}
            {own.length > 0 && <div className={heading}>Strongboxes (whole account)</div>}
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
          <div className="flex items-center gap-3 px-3 py-2 border-b border-neutral-800 shrink-0">
            {searching ? (
              <div className="flex-1 min-w-0">
                <h2 className="text-sm font-bold text-white truncate">{!foundNow ? 'Searching' : foundNow.error ? 'Search' : `${foundTotal.toLocaleString()} found`}</h2>
                <p className="text-[11px] text-neutral-400 truncate">for "{query}"{results.length < foundTotal && `, ${results.length} shown`}</p>
              </div>
            ) : (
              <>
                {box && <img src={getIconUrl(box)} alt="" className="w-7 h-7 object-contain shrink-0" />}
                <div className="flex-1 min-w-0">
                  <h2 className="text-sm font-bold text-white truncate">{box?.name ?? owner?.name ?? 'Storage'}</h2>
                  <p className="text-[11px] text-neutral-400 truncate">
                    {[
                      shown?.groups && `${total.toLocaleString()} item${total === 1 ? '' : 's'}`,
                      box?.ownerName && `only for ${box.ownerName}`,
                      box?.rule && `sort rule: ${box.rule}`,
                    ].filter(Boolean).join(', ')}
                  </p>
                </div>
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
          <div className="flex-1 overflow-y-auto custom-scrollbar" key={searching ? `q${query}` : place}>
            {searching ? (
              <>
                {!foundNow && <Activity className="w-6 h-6 my-10 mx-auto text-blue-500 animate-spin" />}
                {foundNow?.error && <p className="p-6 text-center text-[13px] text-red-400">{foundNow.error}</p>}
                {foundNow?.result?.storedFailed && <p className="px-3 py-2 text-[13px] text-amber-400">The strongboxes could not be searched. These are only the characters' items.</p>}
                {foundNow?.result && foundTotal === 0 && !foundNow.result.storedFailed && <p className="p-10 text-center text-[13px] text-neutral-400">No item with that name.</p>}
                {results.map(r => (
                  <StorageItemRow key={`${r.at}-${r.item.guid}`} item={r.item} note={r.where} selected={r.item === picked} onClick={() => chooseItem(r.item.guid, r.at)} />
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
                    {g.items.map(i => <StorageItemRow key={i.guid} item={i} selected={i === picked} onClick={() => chooseItem(i.guid, place)} />)}
                  </div>
                ))}
              </>
            )}
          </div>
        </div>

        <div ref={details} className={`${card} min-h-[70vh] lg:min-h-0`}>
          <div className="overflow-y-auto custom-scrollbar">
            <StorageItemDetails item={picked} url={pickedUrl} empty={gone ? 'That item is not in here any more.' : 'Click an item to see its details.'} />
          </div>
        </div>
      </div>
    </div>
  )
}
