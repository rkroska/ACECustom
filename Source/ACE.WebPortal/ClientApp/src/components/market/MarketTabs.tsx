import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { AlertTriangle, Coins, Hammer } from 'lucide-react'
import { api } from '../../services/api'
import { CURRENCIES, endsIn, errText, fmtDate, fmtNum, fmtShort, parseAmount, taxFor } from './marketUtil'
import type { Listing, MarketStatus, Suggestion, WalletInfo } from './marketUtil'
import { ItemIcon, ItemName, Notice, Price, btnCls, cardCls, ghostCls, inputCls, tdCls, thCls, useMinuteTick } from './marketUi'
import type { Msg } from './marketUi'

/* ---------------- Sell ---------------- */

const STATE_LABEL: Record<string, string> = {
  pending_escrow: 'Going to the broker', stashed: 'In your stash', active: 'For sale', sold: 'Sold, waiting for collection',
  claiming: 'Being delivered', claimed: 'Collected', expired: 'In your stash', cancelled: 'In your stash',
  delivering: 'Bought, being delivered to you', returning: 'Being returned', returned: 'Taken back', failed: 'Failed', frozen: 'Held by staff',
}
const stateLabel = (s: string) => STATE_LABEL[s] ?? s
/** States where the item sits with the Market Broker, unpriced, and can be listed. */
const STASHED = ['stashed', 'expired', 'cancelled']

export function Sell({ status, closed }: { status: MarketStatus | null; closed: boolean }) {
  const nav = useNavigate()
  const [items, setItems] = useState<Listing[]>([])
  const [loadingItems, setLoadingItems] = useState(true)
  const [itemErr, setItemErr] = useState<string | null>(null)
  const [pick, setPick] = useState<Listing | null>(null)
  const [currency, setCurrency] = useState('py')
  const [priceText, setPriceText] = useState('')
  const [days, setDays] = useState(0)
  const [note, setNote] = useState('')
  const [sugg, setSugg] = useState<Suggestion | null>(null)
  const [msg, setMsg] = useState<Msg | null>(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    api.get<Listing[]>('/api/market/mine')
      .then(m => setItems((m ?? []).filter(l => l.mine && STASHED.includes(l.state))))
      .catch(e => setItemErr(errText(e, 'Could not load your stash.')))
      .finally(() => setLoadingItems(false))
  }, [])

  const maxDays = status?.maxDays ?? 7
  useEffect(() => { if (status) setDays(status.maxDays) }, [status])

  useEffect(() => {
    setSugg(null)
    if (!pick) return
    let stale = false
    api.get<Suggestion>(`/api/market/price/${pick.id}?currency=${encodeURIComponent(currency)}`)
      .then(s => { if (!stale) setSugg(s) }).catch(() => { if (!stale) setSugg(null) })
    return () => { stale = true }
  }, [pick, currency])

  const price = parseAmount(priceText)
  const rate = status?.taxRate ?? 0
  const tax = price ? taxFor(price, rate) : 0
  const fair = sugg?.hasPrices ? sugg.fair : 0
  const warn = price && fair ? (price < fair * 0.3 ? 'That is far below the usual price.' : price > fair * 3 ? 'That is far above the usual price. It may not sell.' : null) : null

  const submit = async () => {
    if (!pick || !price) return
    setBusy(true)
    setMsg(null)
    try {
      await api.post<{ message: string }>(`/api/market/list/${pick.id}`, { currency, price, days: days || maxDays, note: note.trim() || null })
      nav('/market?tab=mine')
    } catch (e) {
      setMsg({ kind: 'bad', text: errText(e, 'Could not list the item.') })
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="grid lg:grid-cols-2 gap-4 items-start">
      <div className={`${cardCls} space-y-3`}>
        <h3 className="text-sm font-bold text-white">1. Pick an item from your stash</h3>
        <p className="text-xs text-neutral-400">To sell something, give it to the Market Broker in the Marketplace. It waits here, off your
          character, until you list it. Use /market claim &lt;#&gt; in game to take an item back.</p>
        {itemErr && <Notice kind="bad">{itemErr}</Notice>}
        {loadingItems && <div className="text-sm text-neutral-500">Loading your stash...</div>}
        <ul className="max-h-[28rem] overflow-y-auto divide-y divide-neutral-900">
          {items.map(it => {
            const sel = pick?.id === it.id
            return (
              <li key={it.id}>
                <button type="button" onClick={() => { if (pick?.id !== it.id) { setPick(it); setPriceText(''); setNote(''); setMsg(null) } }}
                  className={`w-full flex items-center gap-3 px-2 py-2 text-left hover:bg-neutral-900 ${sel ? 'bg-blue-950/40' : ''}`}>
                  <ItemIcon item={it} />
                  <span className="min-w-0 flex-1 text-sm"><ItemName name={it.name} stack={it.stackSize} /><span className="ml-2 text-[10px] text-neutral-500">#{it.id}</span></span>
                </button>
              </li>
            )
          })}
          {!loadingItems && items.length === 0 && !itemErr && <li className="text-sm text-neutral-500 py-2">Your stash is empty. Give an item to the Market Broker to sell it.</li>}
        </ul>
      </div>

      <div className={`${cardCls} space-y-3`}>
        <h3 className="text-sm font-bold text-white">2. Set the price</h3>
        {!pick ? <div className="text-sm text-neutral-500">Pick an item first.</div> : (
          <>
            <div className="flex items-center gap-3"><ItemIcon item={pick} size={44} /><ItemName name={pick.name} stack={pick.stackSize} /></div>
            <div className="grid grid-cols-2 gap-2">
              <label className="text-xs text-neutral-400">Currency
                <select className={`${inputCls} mt-1`} value={currency} onChange={e => setCurrency(e.target.value)}>
                  {(status?.currencies?.length ? status.currencies : CURRENCIES).map(c => <option key={c.code} value={c.code}>{c.name}</option>)}
                </select>
              </label>
              <label className="text-xs text-neutral-400">Days (1 to {maxDays})
                <input className={`${inputCls} mt-1`} type="number" min={1} max={maxDays} value={days || ''} onChange={e => setDays(Math.min(maxDays, Math.max(0, Number(e.target.value) || 0)))} />
              </label>
            </div>
            <label className="block text-xs text-neutral-400">Price (1.5b, 25k, 2t all work)
              <input className={`${inputCls} mt-1`} value={priceText} onChange={e => setPriceText(e.target.value)} placeholder="e.g. 250m" />
            </label>
            {priceText && !price && <div className="text-xs text-red-300">That is not an amount.</div>}
            {price && <div className="text-xs text-neutral-500">= {fmtNum(price)} {currency}</div>}
            {sugg?.hasPrices ? (
              <div className="flex flex-wrap gap-2 items-center">
                {([['Quick', sugg.quick], ['Fair', sugg.fair], ['High', sugg.high]] as const).map(([label, v]) => (
                  <button key={label} type="button" className={ghostCls} onClick={() => setPriceText(String(v))}>{label} {fmtShort(v)}</button>
                ))}
                <span className="text-xs text-neutral-500">from {sugg.sales} sales</span>
              </div>
            ) : sugg ? <div className="text-xs text-neutral-500">Not enough sales to suggest a price.</div> : null}
            {warn && <div className="flex items-center gap-2 text-sm text-amber-300"><AlertTriangle className="w-4 h-4 shrink-0" />{warn}</div>}
            <label className="block text-xs text-neutral-400">Note (optional)
              <input className={`${inputCls} mt-1`} maxLength={120} value={note} onChange={e => setNote(e.target.value)} />
            </label>
            <dl className="grid grid-cols-[1fr_auto] gap-y-1 text-sm border-t border-neutral-800 pt-3">
              <dt className="text-neutral-400">Listing fee</dt><dd>none</dd>
              {status == null
                ? <><dt className="text-neutral-400">Tax on sale</dt><dd>-</dd></>
                : rate > 0
                ? <><dt className="text-neutral-400">Tax on sale ({Math.round(rate * 10000) / 100}%)</dt><dd className="font-mono">{price ? fmtNum(tax) : '-'}</dd></>
                : <><dt className="text-neutral-400">Tax on sale</dt><dd>none</dd></>}
              <dt className="text-neutral-200 font-semibold">You receive</dt><dd className="font-mono font-semibold">{price && status != null ? `${fmtNum(price - tax)} ${currency}` : '-'}</dd>
            </dl>
            {msg && <Notice kind={msg.kind}>{msg.text}</Notice>}
            <button className={btnCls} disabled={busy || closed || !price || !days} onClick={submit}>List for sale</button>
          </>
        )}
      </div>
    </div>
  )
}

/* ---------------- My market ---------------- */

export function Mine({ closed }: { closed: boolean }) {
  useMinuteTick()
  const [wallet, setWallet] = useState<WalletInfo | null>(null)
  const [mine, setMine] = useState<Listing[]>([])
  const [mineLoaded, setMineLoaded] = useState(false) // "no listings yet" only after a real answer
  const [err, setErr] = useState<string | null>(null)
  const [msg, setMsg] = useState<Msg | null>(null)

  const gen = useRef(0)
  const load = useCallback(() => {
    const g = ++gen.current // only the newest refresh may update the page
    setErr(null)
    api.get<WalletInfo>('/api/market/wallet').then(w => { if (g === gen.current) setWallet(w) }).catch(e => { if (g === gen.current) setErr(errText(e, 'Could not load your wallet.')) })
    api.get<Listing[]>('/api/market/mine').then(m => { if (g === gen.current) { setMine(m ?? []); setMineLoaded(true) } }).catch(e => { if (g === gen.current) setErr(errText(e, 'Could not load your listings.')) })
  }, [])
  useEffect(load, [load])

  const [unlisting, setUnlisting] = useState<number | null>(null)
  const cancel = async (id: number) => {
    if (unlisting !== null) return
    setUnlisting(id)
    try {
      const r = await api.post<{ message: string }>(`/api/market/cancel/${id}`)
      setMsg({ kind: 'ok', text: r?.message ?? 'Unlisted.' })
    } catch (e) {
      setMsg({ kind: 'bad', text: errText(e, 'Could not unlist.') })
    } finally {
      setUnlisting(null)
    }
    load()
  }

  const groups = useMemo(() => {
    const m = new Map<string, Listing[]>()
    for (const l of mine) {
      // bought items waiting are listed under "Items waiting for you"; a purchase mid-delivery (or stuck in delivery
      // recovery) gets its own table, so it never drops out of sight
      let k: string
      if (!l.mine) {
        if (l.state !== 'claiming') continue
        k = 'delivering'
      } else k = STASHED.includes(l.state) ? 'stashed' : l.state
      m.set(k, [...(m.get(k) ?? []), l])
    }
    const order = ['delivering', 'active', 'stashed', 'sold']
    return [...m.entries()].sort((a, b) => (order.indexOf(a[0]) + 1 || 99) - (order.indexOf(b[0]) + 1 || 99))
  }, [mine])

  return (
    <div className="space-y-4">
      {err && <Notice kind="bad">{err}</Notice>}
      {msg && <Notice kind={msg.kind}>{msg.text}</Notice>}
      <div className="grid sm:grid-cols-3 gap-3">
        {(wallet?.balances ?? []).map(b => (
          <div key={b.code} className={cardCls}>
            <div className="text-[10px] font-bold text-neutral-500 uppercase tracking-wider flex items-center gap-1"><Coins className="w-3 h-3" />{b.name}</div>
            <div className="text-xl mt-1"><Price value={b.free} cur={b.code} /></div>
            {b.held > 0 && <div className="text-xs text-neutral-500">{fmtNum(b.held)} held</div>}
          </div>
        ))}
      </div>
      <div className={`${cardCls} text-sm text-neutral-300 space-y-1`}>
        <div className="font-semibold text-white">Your bank pays and gets paid</div>
        <div>When something of yours sells, the money goes to your bank by itself, on whichever character of yours is online. Buying in game pays from your bank. Buying here pays from this wallet first; if it is short, the bank of a character you have logged in covers the rest.</div>
        <div>Keep money here to buy on the website while none of your characters is logged in: <code className="text-blue-300">/market deposit &lt;amount&gt; &lt;py|lum|ec&gt;</code> fills it from your bank, <code className="text-blue-300">/market withdraw</code> takes it back.</div>
        <div>To sell, sell items to Tamsin (Market Stash) in the Marketplace: she pays nothing then, and they wait in your stash until you list them. Her window, or <code className="text-blue-300">/market claim all</code>, gives you what you bought.</div>
      </div>
      {wallet && wallet.waiting.some(l => l.boughtByMe) && (
        <div className={cardCls}>
          <h3 className="text-sm font-bold text-white mb-1">Items waiting for you</h3>
          <p className="text-xs text-neutral-400 mb-2">Collect in game with /market claim all</p>
          <ul className="space-y-1">
            {wallet.waiting.filter(l => l.boughtByMe).map(l => (
              <li key={l.id} className="flex items-center gap-3 text-sm"><ItemIcon item={l} size={28} /><ItemName name={l.name} stack={l.stackSize} /><span className="text-neutral-500 text-xs">{l.boughtByMe ? 'Bought' : stateLabel(l.state)}</span></li>
            ))}
          </ul>
        </div>
      )}
      {groups.map(([state, rows]) => (
        <div key={state} className={cardCls}>
          <h3 className="text-sm font-bold text-white mb-2">{stateLabel(state)} ({rows.length})</h3>
          <div className="overflow-x-auto">
            <table className="w-full min-w-[560px]">
              <tbody>
                {rows.map(l => (
                  <tr key={l.id} className="border-t border-neutral-900">
                    <td className="py-1.5 pr-2"><ItemIcon item={l} size={28} /></td>
                    <td className={tdCls}><Link to={`/market/listing/${l.id}`} className="hover:text-blue-300"><ItemName name={l.name} stack={l.stackSize} /></Link>{l.tier != null && <span className="text-neutral-500 text-xs ml-2">T{l.tier}</span>}</td>
                    <td className={`${tdCls} text-right`}>{state === 'stashed' ? <span className="text-neutral-500 text-xs">#{l.id}</span> : <Price value={l.price} cur={l.currency} />}</td>
                    <td className={tdCls}>{state === 'active' ? `ends in ${endsIn(l.endsAt)}` : state === 'stashed' ? '' : fmtDate(l.soldAt ?? l.endsAt)}</td>
                    <td className={`${tdCls} text-right`}>
                      {state === 'active' && <button className={ghostCls} disabled={closed || unlisting !== null} onClick={() => cancel(l.id)}>{unlisting === l.id ? 'Unlisting...' : 'Unlist'}</button>}
                      {state === 'stashed' && <Link className={ghostCls} to="/market?tab=sell">Sell</Link>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      ))}
      {mineLoaded && mine.length === 0 && <div className="text-sm text-neutral-500 flex items-center gap-2"><Hammer className="w-4 h-4" />You have no listings yet.</div>}
    </div>
  )
}

/* ---------------- Sold history ---------------- */

export function Sold() {
  const [currency, setCurrency] = useState('')
  const [days, setDays] = useState(30)
  const [rows, setRows] = useState<Listing[]>([])
  const [err, setErr] = useState<string | null>(null)
  const [loading, setLoading] = useState(false)

  useEffect(() => {
    const p = new URLSearchParams({ days: String(days), limit: '200' })
    if (currency) p.set('currency', currency)
    let stale = false
    setLoading(true)
    setRows([]) // never show the last filter's rows under the new one
    api.get<Listing[]>(`/api/market/history?${p}`)
      .then(r => { if (!stale) { setRows(r ?? []); setErr(null) } })
      .catch(e => { if (!stale) { setRows([]); setErr(errText(e, 'Could not load the history.')) } })
      .finally(() => { if (!stale) setLoading(false) })
    return () => { stale = true }
  }, [currency, days])

  return (
    <div className="space-y-4">
      <div className="flex gap-2 max-w-md">
        <select className={inputCls} value={currency} onChange={e => setCurrency(e.target.value)} aria-label="Currency">
          <option value="">Any currency</option>
          {CURRENCIES.map(c => <option key={c.code} value={c.code}>{c.name}</option>)}
        </select>
        <select className={inputCls} value={days} onChange={e => setDays(Number(e.target.value))} aria-label="Period">
          {[1, 7, 30, 90, 365].map(d => <option key={d} value={d}>{d === 1 ? 'Last 24 hours' : `Last ${d} days`}</option>)}
        </select>
      </div>
      {err && <Notice kind="bad">{err}</Notice>}
      <div className="overflow-x-auto border border-neutral-800 rounded-xl">
        <table className="w-full min-w-[560px]">
          <thead className="bg-neutral-900/60"><tr><th className={thCls}>Date</th><th className={thCls}>Item</th><th className={`${thCls} text-right`}>Price</th></tr></thead>
          <tbody>
            {rows.map(l => (
              <tr key={l.id} className="border-t border-neutral-800">
                <td className={tdCls}>{fmtDate(l.soldAt)}</td>
                <td className={tdCls}><ItemName name={l.name} stack={l.stackSize} />{l.tier != null && <span className="text-neutral-500 text-xs ml-2">T{l.tier}</span>}</td>
                <td className={`${tdCls} text-right`}><Price value={l.price} cur={l.currency} /></td>
              </tr>
            ))}
            {!loading && !err && rows.length === 0 && <tr><td colSpan={3} className="px-3 py-8 text-center text-sm text-neutral-500">No sales in that period.</td></tr>}
          </tbody>
        </table>
      </div>
    </div>
  )
}
