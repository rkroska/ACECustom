import { useCallback, useEffect, useState } from 'react'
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
          {tab === 'sell' && <Sell status={status} closed={closed} />}
          {tab === 'mine' && <Mine closed={status != null && (!status.ready || !status.exitsEnabled)} />}
          {tab === 'sold' && <Sold />}
        </>
      )}
    </div>
  )
}

function Browse() {
  useMinuteTick()
  const nav = useNavigate()
  const [q, setQ] = useState('')
  const dq = useDebounce(q, 350)
  const [itemType, setItemType] = useState('')
  const [tier, setTier] = useState('')
  const [currency, setCurrency] = useState('')
  const [maxPrice, setMaxPrice] = useState('')
  const dMax = useDebounce(maxPrice, 450)
  const [sort, setSort] = useState('new')
  const [page, setPage] = useState(0)
  const [rows, setRows] = useState<Listing[]>([])
  const [total, setTotal] = useState(0)
  const [loading, setLoading] = useState(false)
  const [err, setErr] = useState<string | null>(null)

  useEffect(() => { setPage(0) }, [dq, itemType, tier, currency, dMax, sort])

  useEffect(() => {
    const p = new URLSearchParams()
    if (dq.trim()) p.set('q', dq.trim())
    if (itemType) p.set('itemType', itemType)
    if (tier) p.set('tier', tier)
    if (currency) p.set('currency', currency)
    // a price ceiling means nothing across currencies: it applies once a currency is picked
    const mp = currency && dMax.trim() ? parseAmount(dMax) : null
    if (mp) p.set('maxPrice', String(mp))
    p.set('sort', sort)
    p.set('offset', String(page * PAGE))
    p.set('limit', String(PAGE))
    const ctrl = new AbortController()
    setLoading(true)
    setErr(null)
    api.get<{ total: number; items: Listing[] }>(`/api/market/search?${p}`, { signal: ctrl.signal })
      .then(r => { setRows(r?.items ?? []); setTotal(r?.total ?? 0) })
      .catch(e => { if (e?.name !== 'AbortError') { setErr(errText(e, 'Search failed.')); setRows([]); setTotal(0) } })
      .finally(() => { if (!ctrl.signal.aborted) setLoading(false) })
    return () => ctrl.abort()
  }, [dq, itemType, tier, currency, dMax, sort, page])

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
        <input className={inputCls} placeholder={currency ? 'Max price (1.5b)' : 'Max price (pick a currency)'} disabled={!currency} value={maxPrice} onChange={e => setMaxPrice(e.target.value)} />
        <select className={inputCls} value={sort} onChange={e => setSort(e.target.value)} aria-label="Sort">
          <option value="new">Newest</option>
          <option value="price">Price, low to high</option>
          <option value="price_desc">Price, high to low</option>
          <option value="ending">Ending soon</option>
        </select>
      </div>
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
            {!loading && rows.length === 0 && <tr><td colSpan={7} className="px-3 py-8 text-center text-sm text-neutral-500">Nothing is for sale with those filters.</td></tr>}
          </tbody>
        </table>
      </div>
      <div className="flex items-center justify-between text-xs text-neutral-500">
        <span>{loading ? 'Loading...' : `${fmtNum(total)} listings`}</span>
        <div className="flex items-center gap-2">
          <button className={ghostCls} disabled={page === 0} onClick={() => setPage(p => p - 1)}>Prev</button>
          <span>Page {page + 1} of {pages}</span>
          <button className={ghostCls} disabled={page + 1 >= pages} onClick={() => setPage(p => p + 1)}>Next</button>
        </div>
      </div>
    </div>
  )
}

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

function ItemStats({ item, setName }: { item: MarketSnapshot; setName?: string | null }) {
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
  const [payer, setPayer] = useState<number>(0)

  const load = useCallback(() => {
    api.get<{ listing: Listing; price: Suggestion | null }>(`/api/market/listing/${id}`)
      .then(d => { setData(d); setErr(null) })
      .catch(e => setErr(errText(e, 'Could not load the listing.')))
  }, [id])
  useEffect(load, [load])

  const l = data?.listing
  const price = data?.price
  const open = l?.state === 'active'

  const openConfirm = () => {
    setConfirm(true)
    setWalletErr(null)
    setWallet(null)
    api.get<WalletInfo>('/api/market/wallet').then(setWallet).catch(e => setWalletErr(errText(e, 'Could not load your balance.')))
    setOnline(null)
    api.get<MarketCharacter[]>('/api/market/characters')
      .then(cs => {
        const on = (cs ?? []).filter(c => c.online)
        setOnline(on)
        setPayer(p => (on.some(c => c.id === p) ? p : on[0]?.id ?? 0))
      })
      .catch(() => setOnline([]))
  }

  const buy = async () => {
    if (!l) return
    setBusy(true)
    try {
      const fromBank = free != null && free < l.price && payer !== 0
      const r = await api.post<{ message: string; pending?: boolean }>('/api/market/buy', {
        listingId: l.id, expectedPrice: l.price, expectedCurrency: l.currency,
        ...(fromBank ? { charId: payer, payFromBank: true } : {}),
      })
      setMsg({ kind: 'ok', text: r?.message ?? 'Bought.' })
      if (r?.pending) setTimeout(load, 30000) // the bank buy is still running: refresh again once it has finished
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
            <div className={cardCls}>{l.item ? <ItemStats item={l.item} setName={l?.setName} /> : <div className="text-sm text-neutral-500">No item details were saved.</div>}</div>
            <div className="space-y-4">
              <div className={cardCls}>
                <div className="text-[10px] font-bold text-neutral-500 uppercase tracking-wider">Price</div>
                <div className="text-3xl mt-1"><Price value={l.price} cur={l.currency} /></div>
                <div className="text-xs text-neutral-500 mt-1">{fmtShort(l.price)} {l.currency}</div>
                <div className="mt-3 flex gap-2">
                  {open && l.mine && <button className={ghostCls} disabled={busy || !exits} onClick={cancel}>Unlist (back to stash)</button>}
                  {open && !l.mine && <button className={btnCls} disabled={busy || !enabled} onClick={openConfirm}>Buy</button>}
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
          <Modal isOpen={confirm} onClose={() => setConfirm(false)} title="Confirm purchase">
            <div className="space-y-3 text-sm text-neutral-200">
              <p>Buy <ItemName name={l.name} stack={l.stackSize} /> for <Price value={l.price} cur={l.currency} />?</p>
              {walletErr ? <Notice kind="bad">{walletErr}</Notice> : (
                <p className="text-neutral-400">Your free balance: {free == null ? '...' : <Price value={free} cur={l.currency} />}</p>
              )}
              {free != null && free < l.price && (
                online == null ? <p className="text-neutral-400">Checking which of your characters are logged in...</p>
                : online.length > 0 ? (
                  <div className="space-y-1">
                    <label className="block text-neutral-400">
                      Your wallet is short by <Price value={l.price - Math.max(0, free)} cur={l.currency} />. Pay that from the bank of
                      <select className={`${inputCls} mt-1 w-full`} value={payer} onChange={e => setPayer(Number(e.target.value))}>
                        {online.map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
                      </select>
                    </label>
                    <p className="text-xs text-neutral-500">That character must stay logged in until the buy finishes. It also hears the result in game.</p>
                  </div>
                ) : <Notice kind="warn">Not enough in your market wallet. Log in a character and its bank can pay, or move money here with /market deposit.</Notice>
              )}
              <div className="flex gap-2 justify-end pt-2">
                <button className={ghostCls} onClick={() => setConfirm(false)}>Not now</button>
                <button className={btnCls} disabled={busy || !enabled || free == null || (l.price > free && !online?.length)} onClick={buy}>{busy ? 'Buying...' : 'Buy it'}</button>
              </div>
            </div>
          </Modal>
        </>
      )}
    </div>
  )
}
