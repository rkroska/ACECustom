import { useCallback, useEffect, useRef, useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { ArrowLeft, History, Search, Store, Tag, Wallet } from 'lucide-react'
import { api } from '../../services/api'
import { useDebounce } from '../../hooks/useDebounce'
import PageHeader from '../common/PageHeader'
import TabButton from '../common/TabButton'
import Modal from '../common/Modal'
import { CURRENCIES, ITEM_TYPES, endsIn, errText, fmtDate, fmtNum, fmtShort, parseAmount, prettyKey } from './marketUtil'
import type { Listing, MarketCharacter, MarketSnapshot, MarketStatus, Suggestion, WalletInfo } from './marketUtil'
import { ItemIcon, ItemName, Notice, Price, btnCls, cardCls, ghostCls, inputCls, tdCls, thCls, useMinuteTick } from './marketUi'
import type { Msg } from './marketUi'
import { Mine, Sell, Sold } from './MarketTabs'

type Tab = 'browse' | 'sell' | 'mine' | 'sold'
const TABS: Tab[] = ['browse', 'sell', 'mine', 'sold']
const PAGE = 25

/** Player market: browse, sell, my market and sold history. /market and /market/listing/:id */
export default function Market() {
  const { id } = useParams<{ id?: string }>()
  const [params, setParams] = useSearchParams()
  const [status, setStatus] = useState<MarketStatus | null>(null)
  const [statusErr, setStatusErr] = useState<string | null>(null)

  useEffect(() => {
    api.get<MarketStatus>('/api/market/status').then(s => setStatus(s)).catch(e => setStatusErr(errText(e, 'Could not load the market status.')))
  }, [])

  const tabParam = params.get('tab') as Tab | null
  const tab: Tab = tabParam && TABS.includes(tabParam) ? tabParam : 'browse'
  const closed = status != null && (!status.ready || !status.enabled)

  return (
    <div className="h-full min-h-0 p-4 sm:p-6 overflow-y-auto animate-in fade-in duration-500">
      <PageHeader title="Market" icon={Store} />
      {statusErr && <div className="mb-4"><Notice kind="bad">{statusErr}</Notice></div>}
      {closed && (
        <div className="mb-4"><Notice kind="warn">
          <span className="font-bold">The market is closed.</span>{' '}
          {status && !status.ready ? 'It is not available right now.' : status?.exitsEnabled ? 'Buying and selling are switched off. You can still unlist your items and look around.' : 'Buying, selling and unlisting are switched off. You can still look around.'}
        </Notice></div>
      )}
      {id ? (
        <ListingDetail key={id} id={Number(id)} status={status} />
      ) : (
        <>
          <div className="flex flex-wrap border-b border-neutral-800 mb-4">
            <TabButton label="Browse" icon={<Search />} active={tab === 'browse'} onClick={() => setParams({ tab: 'browse' })} />
            <TabButton label="Sell" icon={<Tag />} active={tab === 'sell'} onClick={() => setParams({ tab: 'sell' })} />
            <TabButton label="My market" icon={<Wallet />} active={tab === 'mine'} onClick={() => setParams({ tab: 'mine' })} />
            <TabButton label="Sold history" icon={<History />} active={tab === 'sold'} onClick={() => setParams({ tab: 'sold' })} />
          </div>
          {tab === 'browse' && <Browse />}
          {/* until the status loads (or if it fails), the tax rate and whether trading is open are unknown: keep actions off */}
          {tab === 'sell' && <Sell status={status} closed={status == null || closed} />}
          {tab === 'mine' && <Mine closed={status == null || !status.ready || !status.exitsEnabled} />}
          {tab === 'sold' && <Sold />}
        </>
      )}
    </div>
  )
}

/** useState kept in sessionStorage, so the Browse filters and page survive opening a listing and coming back. */
function useSaved<T>(key: string, init: T): [T, (v: T) => void] {
  const full = 'market.browse.' + key
  const [v, setV] = useState<T>(() => {
    try { const s = sessionStorage.getItem(full); return s == null ? init : (JSON.parse(s) as T) } catch { return init }
  })
  const set = useCallback((n: T) => { setV(n); try { sessionStorage.setItem(full, JSON.stringify(n)) } catch { /* storage full or off */ } }, [full])
  return [v, set]
}

function Browse() {
  useMinuteTick()
  const nav = useNavigate()
  const [q, setQ] = useSaved('q', '')
  const dq = useDebounce(q, 350)
  const [itemType, setItemType] = useSaved('itemType', '')
  const [tier, setTier] = useSaved('tier', '')
  const [currency, setCurrency] = useSaved('currency', '')
  const [maxPrice, setMaxPrice] = useSaved('maxPrice', '')
  const dMax = useDebounce(maxPrice, 450)
  const [sort, setSort] = useSaved('sort', 'new')
  // item filters (Caleb, 2026-12-22); the slayer, skill and set lists come from what is for sale right now
  const [more, setMore] = useSaved('more', false)
  const [slayer, setSlayer] = useSaved('slayer', '')
  const [imbue, setImbue] = useSaved('imbue', '')
  const [element, setElement] = useSaved('element', '')
  const [skill, setSkill] = useSaved('skill', '')
  const [setId, setSetId] = useSaved('setId', '')
  const [minWork, setMinWork] = useSaved('minWork', '')
  const [maxWield, setMaxWield] = useSaved('maxWield', '')
  const dWield = useDebounce(maxWield, 450)
  const [spell, setSpell] = useSaved('spell', '')
  const dSpell = useDebounce(spell, 350)
  const [choices, setChoices] = useState<FilterChoices | null>(null)
  useEffect(() => { api.get<FilterChoices>('/api/market/filters').then(setChoices).catch(() => setChoices(null)) }, [])
  const moreCount = [slayer, imbue, element, skill, setId, minWork, maxWield, spell].filter(v => v.trim() !== '').length
  const clearMore = () => { setSlayer(''); setImbue(''); setElement(''); setSkill(''); setSetId(''); setMinWork(''); setMaxWield(''); setSpell('') }
  const [page, setPage] = useSaved('page', 0)
  const [rows, setRows] = useState<Listing[]>([])
  const [total, setTotal] = useState(0)
  const [loading, setLoading] = useState(false)
  const [err, setErr] = useState<string | null>(null)

  // back to page 1 when a filter changes, but not on the first render: that would drop a page restored from storage
  const firstRun = useRef(true)
  useEffect(() => { if (firstRun.current) { firstRun.current = false; return } setPage(0) }, [dq, itemType, tier, currency, dMax, sort, slayer, imbue, element, skill, setId, minWork, dWield, dSpell])

  useEffect(() => {
    const p = new URLSearchParams()
    if (dq.trim()) p.set('q', dq.trim())
    if (itemType) p.set('itemType', itemType)
    if (tier) p.set('tier', tier)
    if (currency) p.set('currency', currency)
    // a price ceiling means nothing across currencies: it applies once a currency is picked
    const mp = currency && dMax.trim() ? parseAmount(dMax) : null
    if (mp) p.set('maxPrice', String(mp))
    if (slayer) p.set('slayer', slayer)
    if (imbue) p.set('imbue', imbue)
    if (element) p.set('damageType', element)
    if (skill) p.set('weaponSkill', skill)
    if (setId) p.set('setId', setId)
    if (minWork) p.set('minWork', minWork)
    if (dWield.trim() && Number(dWield) > 0) p.set('maxWieldReq', String(Math.floor(Number(dWield))))
    if (dSpell.trim()) p.set('spell', dSpell.trim())
    p.set('sort', sort)
    p.set('offset', String(page * PAGE))
    p.set('limit', String(PAGE))
    const ctrl = new AbortController()
    setLoading(true)
    setErr(null)
    api.get<{ total: number; items: Listing[] }>(`/api/market/search?${p}`, { signal: ctrl.signal })
      .then(r => {
        const t = r?.total ?? 0
        setRows(r?.items ?? [])
        setTotal(t)
        // a page restored from storage can be past the end once listings sell: go to the last page that has rows
        const last = Math.max(0, Math.ceil(t / PAGE) - 1)
        if (page > last) setPage(last)
      })
      .catch(e => { if (e?.name !== 'AbortError') { setErr(errText(e, 'Search failed.')); setRows([]); setTotal(0) } })
      .finally(() => { if (!ctrl.signal.aborted) setLoading(false) })
    return () => ctrl.abort()
  }, [dq, itemType, tier, currency, dMax, sort, page, slayer, imbue, element, skill, setId, minWork, dWield, dSpell])

  const badMax = !!currency && maxPrice.trim() !== '' && !parseAmount(maxPrice)

  const pages = Math.max(1, Math.ceil(total / PAGE))
  return (
    <div className="space-y-4">
      <div className="grid grid-cols-2 lg:grid-cols-6 gap-2">
        <input className={`${inputCls} col-span-2`} placeholder="Search by name" value={q} onChange={e => setQ(e.target.value)} />
        <select className={inputCls} value={itemType} onChange={e => setItemType(e.target.value)} aria-label="Item type">
          <option value="">Any type</option>
          {ITEM_TYPES.map(t => <option key={t.value} value={t.value}>{t.label}</option>)}
        </select>
        <input className={inputCls} type="number" min={1} placeholder="Tier" value={tier} onChange={e => setTier(e.target.value)} />
        <select className={inputCls} value={currency} onChange={e => setCurrency(e.target.value)} aria-label="Currency">
          <option value="">Any currency</option>
          {CURRENCIES.map(c => <option key={c.code} value={c.code}>{c.name}</option>)}
        </select>
        <input className={`${inputCls} ${badMax ? 'border-red-500' : ''}`} title={badMax ? 'Not a price: use a whole number, or 1.5k, 2m, 1.5b' : undefined} placeholder={currency ? 'Max price (1.5b)' : 'Max price (pick a currency)'} disabled={!currency} value={maxPrice} onChange={e => setMaxPrice(e.target.value)} />
        <select className={inputCls} value={sort} onChange={e => setSort(e.target.value)} aria-label="Sort">
          <option value="new">Newest</option>
          <option value="price">Price, low to high</option>
          <option value="price_desc">Price, high to low</option>
          <option value="ending">Ending soon</option>
        </select>
      </div>
      <div className="flex items-center gap-3 text-xs">
        <button className="text-neutral-400 hover:text-white" onClick={() => setMore(!more)}>{more ? 'Fewer filters' : 'More filters'}{moreCount > 0 ? ` (${moreCount} on)` : ''}</button>
        {moreCount > 0 && <button className="text-neutral-500 hover:text-white" onClick={clearMore}>Clear them</button>}
        {badMax && <span className="text-red-400">That max price isn't a number, so it isn't used.</span>}
      </div>
      {more && (
        <div className="grid grid-cols-2 lg:grid-cols-4 gap-2">
          <input className={inputCls} placeholder="Has spell (e.g. Legendary Mana)" value={spell} onChange={e => setSpell(e.target.value)} />
          <select className={inputCls} value={slayer} onChange={e => setSlayer(e.target.value)} aria-label="Slayer">
            <option value="">Any slayer</option>
            {slayer && !choices?.slayers.some(c => String(c.id) === slayer) && <option value={slayer}>Saved filter (none for sale now)</option>}
            {choices?.slayers.map(c => <option key={c.id} value={c.id}>{c.name} slayer</option>)}
          </select>
          <select className={inputCls} value={imbue} onChange={e => setImbue(e.target.value)} aria-label="Imbue">
            <option value="">Any imbue</option>
            {IMBUES.map(c => <option key={c.value} value={c.value}>{c.label}</option>)}
          </select>
          <select className={inputCls} value={element} onChange={e => setElement(e.target.value)} aria-label="Damage type">
            <option value="">Any damage type</option>
            {ELEMENTS.map(c => <option key={c.value} value={c.value}>{c.label}</option>)}
          </select>
          <select className={inputCls} value={skill} onChange={e => setSkill(e.target.value)} aria-label="Weapon skill">
            <option value="">Any weapon skill</option>
            {skill && !choices?.skills.some(c => String(c.id) === skill) && <option value={skill}>Saved filter (none for sale now)</option>}
            {choices?.skills.map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
          </select>
          <select className={inputCls} value={setId} onChange={e => setSetId(e.target.value)} aria-label="Armor set">
            <option value="">Any set</option>
            {setId && !choices?.sets.some(c => String(c.id) === setId) && <option value={setId}>Saved filter (none for sale now)</option>}
            {choices?.sets.map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
          </select>
          <select className={inputCls} value={minWork} onChange={e => setMinWork(e.target.value)} aria-label="Workmanship">
            <option value="">Any workmanship</option>
            {[5, 6, 7, 8, 9, 10].map(v => <option key={v} value={v}>Workmanship {v}+</option>)}
          </select>
          <input className={inputCls} type="number" min={1} placeholder="I am level (hide higher wield reqs)" value={maxWield} onChange={e => setMaxWield(e.target.value)} />
        </div>
      )}
      {err && <Notice kind="bad">{err}</Notice>}
      <div className="overflow-x-auto border border-neutral-800 rounded-xl">
        <table className="w-full min-w-[720px]">
          <thead className="bg-neutral-900/60"><tr>
            <th className={thCls} /><th className={thCls}>Item</th><th className={thCls}>Tier</th><th className={thCls}>Wield req</th>
            <th className={`${thCls} text-right`}>Price</th><th className={thCls}>Seller</th><th className={thCls}>Ends in</th>
          </tr></thead>
          <tbody>
            {rows.map(l => (
              <tr key={l.id} onClick={() => nav(`/market/listing/${l.id}`)} className="cursor-pointer border-t border-neutral-800 hover:bg-neutral-900/60">
                <td className="pl-3 py-1.5"><ItemIcon item={l} /></td>
                <td className={tdCls}><Link to={`/market/listing/${l.id}`} onClick={e => e.stopPropagation()} className="hover:underline focus:underline outline-none"><ItemName name={l.name} stack={l.stackSize} /></Link></td>
                <td className={tdCls}>{l.tier ?? ''}</td>
                <td className={tdCls}>{l.wieldReq ?? ''}</td>
                <td className={`${tdCls} text-right`}><Price value={l.price} cur={l.currency} /></td>
                <td className={tdCls}>{l.seller}{l.mine && <span className="ml-2 text-[10px] text-emerald-400 uppercase">yours</span>}</td>
                <td className={tdCls}>{endsIn(l.endsAt)}</td>
              </tr>
            ))}
            {!loading && !err && rows.length === 0 && <tr><td colSpan={7} className="px-3 py-8 text-center text-sm text-neutral-500">Nothing is for sale with those filters.</td></tr>}
          </tbody>
        </table>
      </div>
      <div className="flex items-center justify-between text-xs text-neutral-500">
        <span>{loading ? 'Loading...' : `${fmtNum(total)} listings`}</span>
        <div className="flex items-center gap-2">
          <button className={ghostCls} disabled={page === 0} onClick={() => setPage(page - 1)}>Prev</button>
          <span>Page {page + 1} of {pages}</span>
          <button className={ghostCls} disabled={page + 1 >= pages} onClick={() => setPage(page + 1)}>Next</button>
        </div>
      </div>
    </div>
  )
}

interface FilterChoices {
  slayers: { id: number; name: string }[]
  skills: { id: number; name: string }[]
  sets: { id: number; name: string }[]
}

// ImbuedEffectType and DamageType bits, worded as the game's ID panel words them
const IMBUES = [
  { value: 0x1, label: 'Critical Strike' }, { value: 0x2, label: 'Crippling Blow' }, { value: 0x4, label: 'Armor Rending' },
  { value: 0x8, label: 'Slash Rending' }, { value: 0x10, label: 'Pierce Rending' }, { value: 0x20, label: 'Bludgeon Rending' },
  { value: 0x40, label: 'Acid Rending' }, { value: 0x80, label: 'Cold Rending' }, { value: 0x100, label: 'Lightning Rending' },
  { value: 0x200, label: 'Fire Rending' }, { value: 0x4000, label: 'Nether Rending' },
  { value: 0x400, label: 'Melee Defense' }, { value: 0x800, label: 'Missile Defense' }, { value: 0x1000, label: 'Magic Defense' },
]
const ELEMENTS = [
  { value: 0x1, label: 'Slashing' }, { value: 0x2, label: 'Piercing' }, { value: 0x4, label: 'Bludgeoning' },
  { value: 0x8, label: 'Cold' }, { value: 0x10, label: 'Fire' }, { value: 0x20, label: 'Acid' },
  { value: 0x40, label: 'Lightning' }, { value: 0x400, label: 'Nether' },
]

function StatTable({ title, data, fmt }: { title: string; data: Record<string, unknown> | undefined; fmt?: (v: unknown) => string }) {
  const entries = Object.entries(data ?? {})
  if (entries.length === 0) return null
  return (
    <div>
      <h4 className="text-[10px] font-bold text-neutral-500 uppercase tracking-wider mb-1">{title}</h4>
      <dl className="grid grid-cols-[minmax(0,1fr)_auto] gap-x-4 text-sm">
        {entries.map(([k, v]) => (
          <div key={k} className="contents">
            <dt className="text-neutral-400 py-0.5 border-b border-neutral-900">{prettyKey(k)}</dt>
            <dd className="text-neutral-100 font-mono text-right py-0.5 border-b border-neutral-900">{fmt ? fmt(v) : String(v)}</dd>
          </div>
        ))}
      </dl>
    </div>
  )
}

const numFmt = (v: unknown) => typeof v === 'number' ? (Number.isInteger(v) ? fmtNum(v) : String(Math.round(v * 1000) / 1000)) : String(v)

/** The item's ID panel as the game draws it: the client's dark parchment box, its font size, the same lines. */
function IdPanel({ name, text }: { name: string; text: string }) {
  return (
    <div className="rounded-md border border-[#6b5a3a] bg-black shadow-inner">
      <div className="text-center text-sm font-serif text-[#e8d9b0] border-b border-[#6b5a3a] py-1">{name}</div>
      <pre className="whitespace-pre-wrap break-words font-serif text-[13px] leading-snug text-neutral-100 px-3 py-2 max-h-[70vh] overflow-y-auto">{text}</pre>
    </div>
  )
}

function ItemStats({ item, setName, idText }: { item: MarketSnapshot; setName?: string | null; idText?: string | null }) {
  if (idText)
    return (
      <div className="space-y-3">
        <IdPanel name={item.name} text={idText} />
        <details className="text-sm">
          <summary className="cursor-pointer text-xs text-neutral-500 hover:text-neutral-300">All stored numbers</summary>
          <div className="mt-3"><ItemStatsRaw item={item} setName={setName} /></div>
        </details>
      </div>
    )
  return <ItemStatsRaw item={item} setName={setName} />
}

function ItemStatsRaw({ item, setName }: { item: MarketSnapshot; setName?: string | null }) {
  return (
    <div className="space-y-4">
      <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-sm">
        {item.tier != null && <><dt className="text-neutral-500">Tier</dt><dd>{item.tier}</dd></>}
        {item.wieldReq != null && <><dt className="text-neutral-500">Wield requirement</dt><dd>{item.wieldReq}</dd></>}
        {item.setId != null && <><dt className="text-neutral-500">Set</dt><dd>{setName ?? `Set ${item.setId}`}</dd></>}
        {item.stackSize > 1 && <><dt className="text-neutral-500">Stack</dt><dd>{fmtNum(item.stackSize)}</dd></>}
      </dl>
      {item.spells?.length > 0 && (
        <div>
          <h4 className="text-[10px] font-bold text-neutral-500 uppercase tracking-wider mb-1">Spells</h4>
          <div className="flex flex-wrap gap-1.5">
            {item.spells.map(s => <span key={s.id} className="text-xs px-2 py-0.5 rounded-md bg-neutral-900 border border-neutral-800 text-blue-200">{s.name || `Spell ${s.id}`}</span>)}
          </div>
        </div>
      )}
      <StatTable title="Numbers" data={{ ...item.ints, ...item.int64s }} fmt={numFmt} />
      <StatTable title="Ratings and multipliers" data={item.floats} fmt={numFmt} />
      <StatTable title="Flags" data={item.bools} fmt={v => (v ? 'yes' : 'no')} />
      <StatTable title="Text" data={item.strings} />
    </div>
  )
}

function ListingDetail({ id, status }: { id: number; status: MarketStatus | null }) {
  useMinuteTick()
  const [data, setData] = useState<{ listing: Listing; price: Suggestion | null } | null>(null)
  const [err, setErr] = useState<string | null>(null)
  const [msg, setMsg] = useState<Msg | null>(null)
  const [confirm, setConfirm] = useState(false)
  const [busy, setBusy] = useState(false)
  const [wallet, setWallet] = useState<WalletInfo | null>(null)
  const [walletErr, setWalletErr] = useState<string | null>(null)
  // characters on the account that are logged in: the website can only pay from an online character's bank
  const [online, setOnline] = useState<MarketCharacter[] | null>(null)
  const [onlineErr, setOnlineErr] = useState<string | null>(null)
  const [payer, setPayer] = useState<number>(0)

  // each load gets a number; an answer that comes back after a newer load is dropped (an old "for sale" must not
  // replace a newer "sold")
  const loadSeq = useRef(0)
  const load = useCallback(() => {
    const seq = ++loadSeq.current
    api.get<{ listing: Listing; price: Suggestion | null }>(`/api/market/listing/${id}`)
      .then(d => { if (seq === loadSeq.current) { setData(d); setErr(null) } })
      .catch(e => { if (seq === loadSeq.current) setErr(errText(e, 'Could not load the listing.')) })
  }, [id])
  useEffect(load, [load])

  // a bank buy that was still running when the server answered: refresh every 10 s for up to a minute (stops once the
  // listing is no longer for sale), then say so instead of leaving it looking for sale
  const pendingTimer = useRef<number | null>(null)
  const pendingTries = useRef(0)
  // while a bank buy is still finishing, the Buy buttons stay off so a second buy can't be sent on top of it
  const [pendingBuy, setPendingBuy] = useState(false)
  const stopPending = () => { if (pendingTimer.current != null) { window.clearInterval(pendingTimer.current); pendingTimer.current = null } setPendingBuy(false) }
  // a buy answer that arrives after the page closed must not start the timer again
  const mounted = useRef(true)
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; stopPending() } }, [])
  // once the listing is no longer for sale, the pending buy has ended: replace its "still finishing" message with the result
  useEffect(() => {
    const done = data?.listing
    if (!done || done.state === 'active') return
    const watching = pendingTimer.current != null
    stopPending()
    if (!watching) return
    setMsg(done.boughtByMe
      ? { kind: 'ok', text: 'Bought. Collect it in game from a Market Broker.' }
      : { kind: 'bad', text: 'Your purchase did not go through: the listing is no longer for sale. Check /market wallet in game.' })
  }, [data])
  const watchPending = () => {
    stopPending()
    if (!mounted.current) return
    pendingTries.current = 0
    setPendingBuy(true)
    pendingTimer.current = window.setInterval(() => {
      if (++pendingTries.current > 6) {
        stopPending()
        setMsg({ kind: 'warn', text: 'The purchase is still finishing in game. Check with a Market Broker in game, or reload this page in a minute.' })
        return
      }
      load()
    }, 10000)
  }

  const l = data?.listing
  const price = data?.price
  const open = l?.state === 'active'
  // a listing whose deadline passed while the page was open can't be bought; a date that does not parse leaves it to
  // the server. A timer re-renders at the deadline itself, so the buttons switch off then, not at the next minute tick.
  const endsAtMs = l ? new Date(l.endsAt).getTime() : NaN
  const notEnded = () => !(endsAtMs <= Date.now())
  const buyable = open && notEnded()
  const [endedTick, setEndedTick] = useState(0)
  useEffect(() => {
    if (!open || !Number.isFinite(endsAtMs)) return
    const wait = endsAtMs - Date.now()
    if (wait <= 0) return
    // setTimeout can't wait longer than about 24.8 days: a longer listing fires early, and the tick re-runs this to
    // wait the rest
    const t = window.setTimeout(() => setEndedTick(n => n + 1), Math.min(wait + 50, 2147483647))
    return () => window.clearTimeout(t)
  }, [open, endsAtMs, endedTick])

  const cur = l?.currency ?? ''
  // each opening of the buy box gets a number; an answer that comes back after a newer opening is dropped
  const openSeq = useRef(0)
  const openConfirm = () => {
    const seq = ++openSeq.current
    const current = () => seq === openSeq.current
    setConfirm(true)
    setWalletErr(null)
    setWallet(null)
    api.get<WalletInfo>('/api/market/wallet')
      .then(w => { if (current()) setWallet(w) })
      .catch(e => { if (current()) setWalletErr(errText(e, 'Could not load your balance.')) })
    setOnline(null)
    setOnlineErr(null)
    api.get<MarketCharacter[]>('/api/market/characters')
      .then(cs => {
        if (!current()) return
        const on = (cs ?? []).filter(c => c.online)
        setOnline(on)
        // keep the last pick if it is still online, else the character with the most in the bank for this currency
        const best = [...on].sort((x, y) => (y.bank?.[cur] ?? 0) - (x.bank?.[cur] ?? 0))[0]
        setPayer(p => (on.some(c => c.id === p) ? p : best?.id ?? 0))
      })
      .catch(e => { if (!current()) return; setOnline([]); setOnlineErr(errText(e, 'Could not check which of your characters are logged in. Try again in a moment.')) })
  }

  const buy = async () => {
    if (!l) return
    if (!open || !notEnded()) { setConfirm(false); setMsg({ kind: 'bad', text: 'This listing has ended.' }); return }
    setBusy(true)
    try {
      const fromBank = free != null && free < l.price && payer !== 0
      const r = await api.post<{ message: string; pending?: boolean }>('/api/market/buy', {
        listingId: l.id, expectedPrice: l.price, expectedCurrency: l.currency,
        ...(fromBank ? { charId: payer, payFromBank: true } : {}),
      })
      setMsg({ kind: 'ok', text: r?.message ?? 'Bought.' })
      if (r?.pending) watchPending() // the bank buy is still running: keep refreshing until it has finished
    } catch (e) {
      setMsg({ kind: 'bad', text: errText(e, 'The purchase failed.') })
    } finally {
      setConfirm(false)
      setBusy(false)
      load()
    }
  }

  const cancel = async () => {
    if (!l) return
    setBusy(true)
    try {
      const r = await api.post<{ message: string }>(`/api/market/cancel/${l.id}`)
      setMsg({ kind: 'ok', text: r?.message ?? 'Cancelled.' })
    } catch (e) {
      setMsg({ kind: 'bad', text: errText(e, 'Could not unlist.') })
    } finally {
      setBusy(false)
      load()
    }
  }

  const free = wallet?.balances.find(b => b.code === l?.currency)?.free
  // only a loaded, ready, switched-on market takes money or moves listings
  const enabled = status != null && status.ready && status.enabled
  const exits = status != null && status.ready && status.exitsEnabled

  return (
    <div className="space-y-4">
      <Link to="/market" className="inline-flex items-center gap-1 text-xs text-neutral-400 hover:text-white"><ArrowLeft className="w-3.5 h-3.5" /> Back to the market</Link>
      {err && <Notice kind="bad">{err}</Notice>}
      {msg && <Notice kind={msg.kind}>{msg.text}</Notice>}
      {l && (
        <>
          <div className="flex items-center gap-4">
            <ItemIcon item={{ ...l, ...(l.item ?? {}) }} size={56} />
            <div>
              <h2 className="text-xl font-bold text-white"><ItemName name={l.name} stack={l.stackSize} /></h2>
              <div className="text-xs text-neutral-400 mt-1">
                Seller {l.seller} - {open ? `ends in ${endsIn(l.endsAt)} (${fmtDate(l.endsAt)})` : `${l.state}${l.soldAt ? ` ${fmtDate(l.soldAt)}` : ''}`}
                {l.buyer ? ` - buyer ${l.buyer}` : ''}
              </div>
              {l.note && <div className="text-sm text-neutral-300 mt-1">"{l.note}"</div>}
            </div>
          </div>
          <div className="grid lg:grid-cols-[minmax(0,1.2fr)_minmax(0,1fr)] gap-4 items-start">
            <div className={cardCls}>{l.item ? <ItemStats item={l.item} setName={l?.setName} idText={l.idText} /> : <div className="text-sm text-neutral-500">No item details were saved.</div>}</div>
            <div className="space-y-4">
              <div className={cardCls}>
                <div className="text-[10px] font-bold text-neutral-500 uppercase tracking-wider">Price</div>
                <div className="text-3xl mt-1"><Price value={l.price} cur={l.currency} /></div>
                <div className="text-xs text-neutral-500 mt-1">{fmtShort(l.price)} {l.currency}</div>
                <div className="mt-3 flex gap-2">
                  {open && l.mine && <button className={ghostCls} disabled={busy || !exits} onClick={cancel}>Unlist (back to stash)</button>}
                  {open && !l.mine && <button className={btnCls} disabled={busy || pendingBuy || !enabled || !buyable} onClick={openConfirm}>Buy</button>}
                </div>
              </div>
              <div className={cardCls}>
                <div className="text-[10px] font-bold text-neutral-500 uppercase tracking-wider mb-1">Usual price</div>
                {price?.hasPrices ? (
                  <>
                    <div className="text-lg"><Price value={price.fair} cur={l.currency} /></div>
                    <div className="text-xs text-neutral-500">From {price.sales} recent sales. Quick {fmtShort(price.quick)}, high {fmtShort(price.high)}.</div>
                    {price.closest?.length > 0 && (
                      <ul className="mt-2 space-y-1 text-xs text-neutral-300">
                        {price.closest.slice(0, 6).map(c => (
                          <li key={c.listingId} className="flex justify-between gap-2">
                            <span className="truncate">{c.name}{c.stackSize > 1 ? ` x${c.stackSize}` : ''}{c.tier != null ? ` (T${c.tier})` : ''}</span>
                            <span className="font-mono text-neutral-400 whitespace-nowrap">{fmtNum(c.price)} - {new Date(c.soldAt).toLocaleDateString()}</span>
                          </li>
                        ))}
                      </ul>
                    )}
                  </>
                ) : <div className="text-sm text-neutral-500">Not enough sales to say what this usually costs.</div>}
              </div>
            </div>
          </div>
          <Modal isOpen={confirm} onClose={() => setConfirm(false)} title="Confirm purchase" hideFooter>
            {(() => {
              const short = free == null ? null : Math.max(0, l.price - Math.max(0, free))
              const fromWallet = free == null ? null : Math.min(l.price, Math.max(0, free))
              const who = online?.find(c => c.id === payer)
              const bank = who?.bank?.[l.currency]
              const canPay = (c: MarketCharacter) => short != null && (c.bank?.[l.currency] ?? 0) >= short
              const anyCan = !!online?.some(canPay)
              const ok = free != null && (short === 0 || (!!who && canPay(who)))
              return (
                <div className="space-y-3 text-sm text-neutral-200">
                  <p>Buy <ItemName name={l.name} stack={l.stackSize} /> for <Price value={l.price} cur={l.currency} />?</p>
                  {walletErr && <Notice kind="bad">{walletErr}</Notice>}
                  {free == null && !walletErr && <p className="text-neutral-400">Checking your balances...</p>}
                  {free != null && (
                    <div className="rounded-lg border border-neutral-800 divide-y divide-neutral-800">
                      <div className="flex justify-between gap-3 px-3 py-2">
                        <span className="text-neutral-400">From your market wallet</span>
                        <span><Price value={fromWallet ?? 0} cur={l.currency} /></span>
                      </div>
                      {short != null && short > 0 && (
                        <div className="px-3 py-2 space-y-2">
                          <div className="flex justify-between gap-3">
                            <span className="text-neutral-400">From a bank</span>
                            <span><Price value={short} cur={l.currency} /></span>
                          </div>
                          {onlineErr ? <Notice kind="bad">{onlineErr}</Notice>
                          : online == null ? <p className="text-neutral-400">Checking which of your characters are logged in...</p>
                          : online.length === 0 ? <Notice kind="warn">None of your characters is logged in. Log one in and its bank can pay, or fill your market wallet with /market deposit.</Notice>
                          : (
                            <>
                              <select aria-label="Pay from this character's bank" className={`${inputCls} w-full`} value={payer} onChange={e => setPayer(Number(e.target.value))}>
                                {online.map(c => (
                                  <option key={c.id} value={c.id} disabled={!canPay(c)}>
                                    {c.name} - bank {fmtNum(c.bank?.[l.currency] ?? 0)} {l.currency}{canPay(c) ? '' : ' (not enough)'}
                                  </option>
                                ))}
                              </select>
                              {who && bank != null && canPay(who) && (
                                <p className="text-xs text-neutral-500">{who.name}'s bank goes from {fmtNum(bank)} to {fmtNum(bank - short)} {l.currency}. Stay logged in until the buy finishes; {who.name} hears the result in game.</p>
                              )}
                              {!anyCan && <Notice kind="warn">None of your logged-in characters has {fmtNum(short)} {l.currency} in the bank.</Notice>}
                            </>
                          )}
                        </div>
                      )}
                    </div>
                  )}
                  <div className="flex gap-2 justify-end pt-2">
                    <button className={ghostCls} onClick={() => setConfirm(false)}>Not now</button>
                    <button className={btnCls} disabled={busy || pendingBuy || !enabled || !ok || !buyable} onClick={buy}>{busy ? 'Buying...' : 'Buy it'}</button>
                  </div>
                </div>
              )
            })()}
          </Modal>
        </>
      )}
    </div>
  )
}
