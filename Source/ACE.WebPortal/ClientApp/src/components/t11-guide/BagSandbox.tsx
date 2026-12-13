import { useEffect, useMemo, useRef, useState } from 'react'
import { AlertTriangle, Dices, Info, Lock, RefreshCw, RotateCcw, Skull, Undo2, X } from 'lucide-react'

// "Try it": the Salvage Bag sandbox. The server rolls a real T11+ item and runs the game's own bag code on it
// (/api/t11-guide/bags, TierGuideController.BagSandbox.cs), so every check, roll and message here is what the game does.
// The page keeps only tokens: each use returns a new one, and undo goes back to an earlier one.

type Role = 'key' | 'filler' | 'bane' | 'fixed' | 'built-in'

interface BagInfo { wcid: number; name: string; what: string; icon: string | null; species: boolean }
interface Options {
  tiers: { tier: number; bags: BagInfo[] }[]
  kinds: { kind: string; label: string }[]
  species: { id: number; name: string }[]
}
interface Prop {
  key: number | null
  text: string
  role: Role
  grade: number | null
  overMax: boolean
  locked: boolean
  removable: boolean
  rerollable: boolean
  counts: boolean
}
interface BagCheck { wcid: number; refusal: string | null; prompt: string | null }
interface Item {
  token: string
  name: string
  icon: string | null
  tier: number
  weapon: boolean
  count: number
  cap: number | null
  stepCount: number
  tainted: boolean
  damageType: string | null
  weaponGrade: string | null
  slayer: string | null
  properties: Prop[]
  bags: BagCheck[]
}
interface MineItem { characterGuid: number; characterName: string; guid: number; name: string; icon: string | null; tier: number; where: string }
interface MineList { items: MineItem[]; total: number; truncated: boolean }
interface UseResult { used: boolean; bag: string; refusal?: string; prompt?: string; result?: string; item: Item }

/** One step of the history: the item after it, and what happened. */
interface Step { item: Item; bag?: string; wcid?: number; result?: string }

const ROLE: Record<Role, { label: string; cls: string; tip: string }> = {
  key: { label: 'Key', cls: 'bg-amber-500/15 text-amber-300 border-amber-500/40', tip: 'Only a drop or its own bag puts it on, and the common bags never take it off. Reroll bags can still change its value.' },
  filler: { label: 'Filler', cls: 'bg-sky-500/15 text-sky-300 border-sky-500/40', tip: 'The common bags add, remove and replace these.' },
  bane: { label: 'Jinx', cls: 'bg-rose-500/15 text-rose-300 border-rose-500/40', tip: 'Works against you. A bag that adds a property can land one; the common bags can remove it.' },
  fixed: { label: 'Fixed', cls: 'bg-neutral-500/15 text-neutral-300 border-neutral-500/40', tip: 'Counts toward the item\'s limit, but no bag adds, removes or rerolls it.' },
  'built-in': { label: 'Built-in', cls: 'bg-neutral-800 text-neutral-400 border-neutral-700', tip: 'Always on this kind of item. Uses no slot and no bag touches it.' },
}

async function call<T>(url: string, body?: unknown): Promise<T> {
  const res = await fetch(url, body === undefined ? undefined : {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
  })
  let json: unknown = null
  try { json = await res.json() } catch { /* no body */ }
  if (!res.ok) {
    const msg = (json as { error?: string } | null)?.error
    throw new Error(msg ?? `The server answered ${res.status}.`)
  }
  return json as T
}

/** The step's changes against the item before it: keys added, keys gone (with their old text), keys whose text changed. */
function diff(before: Item | undefined, after: Item) {
  const added = new Set<string>()
  const changed = new Set<string>()
  const removed: Prop[] = []
  if (!before) return { added, changed, removed }
  const id = (p: Prop) => `${p.key ?? p.text}`
  const old = new Map(before.properties.map(p => [id(p), p]))
  const now = new Set(after.properties.map(id))
  for (const p of after.properties) {
    const o = old.get(id(p))
    if (!o) added.add(id(p))
    else if (o.text !== p.text || o.locked !== p.locked) changed.add(id(p))
  }
  for (const p of before.properties) if (!now.has(id(p))) removed.push(p)
  return { added, changed, removed }
}

/** With a tier (the T11+ guide's tab): rolls items at that tier. Without one (the Bag Tester player page, signed in):
 *  the player's own items come first and a rolled sample item at a tier of their choice is the fallback. */
export default function BagSandbox({ tier: tierProp }: { tier?: number }) {
  const page = tierProp === undefined
  const [rollTier, setRollTier] = useState<number | null>(null)
  const [mine, setMine] = useState<MineList | null>(null)
  const [mineError, setMineError] = useState<string | null>(null)
  const [mineFilter, setMineFilter] = useState('')

  const [options, setOptions] = useState<Options | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [kind, setKind] = useState('melee')
  const [steps, setSteps] = useState<Step[]>([])
  const [busy, setBusy] = useState(false)
  const [picked, setPicked] = useState<number | null>(null)
  const [species, setSpecies] = useState<number | null>(null)
  const [notice, setNotice] = useState<{ bag: string; refusal: string } | null>(null)
  const [info, setInfo] = useState(false)
  const [picker, setPicker] = useState<'mine' | 'roll' | null>(null)

  useEffect(() => {
    call<Options>('/api/t11-guide/bags').then(setOptions).catch(e => setError(e instanceof Error ? e.message : String(e)))
  }, [])

  const tier = tierProp ?? rollTier ?? options?.tiers[0]?.tier ?? 11
  const item = steps.length > 0 ? steps[steps.length - 1].item : null
  const tierBags = options?.tiers.find(t => t.tier === (page && item ? item.tier : tier))?.bags ?? []
  const changes = useMemo(() => item ? diff(steps[steps.length - 2]?.item, item) : null, [steps, item])

  // a new tier: the old item belongs to the old tier, and a roll or use still in flight is for the old tier too
  const generation = useRef(0)
  useEffect(() => {
    generation.current++
    setSteps([]); setPicked(null); setNotice(null); setBusy(false)
  }, [tierProp])

  // Escape closes the bag popup
  useEffect(() => {
    if (picked == null) return
    const opener = document.activeElement as HTMLElement | null
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setPicked(null) }
    window.addEventListener('keydown', onKey)
    return () => { window.removeEventListener('keydown', onKey); opener?.focus?.() }   // focus goes back to the tile that opened it
  }, [picked])

  const loadMine = async () => {
    setMineError(null)
    try { setMine(await call<MineList>('/api/t11-guide/bags/mine')) }
    catch (e) { setMine(null); setMineError(e instanceof Error ? e.message : String(e)) }
  }
  useEffect(() => { if (page) void loadMine() }, [page])

  const pickMine = async (m: MineItem) => {
    const g = generation.current
    setBusy(true); setError(null); setNotice(null); setPicked(null)
    try {
      const it = await call<Item>('/api/t11-guide/bags/mine', { character: m.characterGuid, item: m.guid })
      if (g === generation.current) setSteps([{ item: it }])
    } catch (e) { if (g === generation.current) setError(e instanceof Error ? e.message : String(e)) }
    finally { if (g === generation.current) setBusy(false) }
  }

  const roll = async () => {
    const g = generation.current
    setBusy(true); setError(null); setNotice(null); setPicked(null)
    try {
      const it = await call<Item>('/api/t11-guide/bags/item', { tier, kind })
      if (g === generation.current) setSteps([{ item: it }])
    } catch (e) { if (g === generation.current) setError(e instanceof Error ? e.message : String(e)) }
    finally { if (g === generation.current) setBusy(false) }
  }

  const use = async (wcid: number) => {
    if (!item) return
    const g = generation.current
    setBusy(true); setError(null); setNotice(null)
    try {
      const r = await call<UseResult>('/api/t11-guide/bags/use', { token: item.token, bag: wcid, species: species ?? undefined })
      if (g !== generation.current) return
      if (r.used) {
        setSteps(s => [...s, { item: r.item, bag: r.bag, wcid, result: r.result }])
        setPicked(null)
      } else {
        setNotice({ bag: r.bag, refusal: r.refusal ?? 'The bag would not work.' })
      }
    } catch (e) { if (g === generation.current) setError(e instanceof Error ? e.message : String(e)) }
    finally { if (g === generation.current) setBusy(false) }
  }

  // Undo / Start over: keep the first `keep` steps. The earlier state is read again, which also keeps its token alive
  // on the server; if it has expired there, say so rather than show an item no bag can be used on.
  const goBack = async (keep: number) => {
    const back = steps[keep - 1]
    if (!back) return
    const g = generation.current
    setBusy(true); setError(null); setNotice(null); setPicked(null)
    try {
      const it = await call<Item>(`/api/t11-guide/bags/item/${encodeURIComponent(back.item.token)}`)
      if (g === generation.current) setSteps(s => [...s.slice(0, keep - 1), { ...s[keep - 1], item: it }])
    } catch (e) { if (g === generation.current) setError(e instanceof Error ? e.message : String(e)) }
    finally { if (g === generation.current) setBusy(false) }
  }

  if (error && !options) {
    return <ErrorLine text={`The sandbox couldn't load (${error}).`} />
  }
  if (!options) return <div className="text-sm text-neutral-500">Loading the sandbox...</div>
  if (!page && tierBags.length === 0) return <p className="text-sm text-neutral-400">No salvage bags drop in T{tier} right now, so there is nothing to try here.</p>

  const pickedBag = tierBags.find(b => b.wcid === picked) ?? null
  const pickedCheck = item?.bags.find(b => b.wcid === picked) ?? null
  const isVengeance = !!pickedBag?.species   // a Bag of Vengeance: it needs the monster type it remembers

  const before = steps.length > 1 ? steps[steps.length - 2].item : null
  const last = steps.length > 1 ? steps[steps.length - 1] : null
  const usedWcid = last?.wcid ?? null   // the bag behind the result shown; Undo steps back to the one before, Start over clears it
  const cmp = before && item ? diff(before, item) : null
  const afterIds = item ? new Set(item.properties.map(p => `${p.key ?? p.text}`)) : new Set<string>()
  const gone = new Set((before?.properties ?? []).map(p => `${p.key ?? p.text}`).filter(k => !afterIds.has(k)))
  const was = new Map((before?.properties ?? []).map(p => [`${p.key ?? p.text}`, p.text]))
  const none = { added: new Set<string>(), changed: new Set<string>(), removed: [] as Prop[] }
  const chooser = !page ? 'roll' : picker ?? (item ? null : (mine && mine.items.length > 0 ? 'mine' : 'roll'))

  const rollControls = (
    <div className="flex flex-wrap items-center gap-2">
      {page && (
        <select value={tier} onChange={e => setRollTier(Number(e.target.value))} aria-label="Tier of the sample item"
          className="bg-neutral-900 border border-neutral-700 rounded-lg px-2 py-1.5 text-[13px] font-bold text-neutral-200">
          {options.tiers.map(t => <option key={t.tier} value={t.tier}>T{t.tier}</option>)}
        </select>
      )}
      {options.kinds.map(k => (
        <button key={k.kind} type="button" onClick={() => setKind(k.kind)}
          className={`px-3 py-1.5 rounded-lg text-[13px] font-bold border transition-colors ${kind === k.kind
            ? 'bg-violet-500/20 border-violet-500/50 text-white' : 'border-neutral-800 text-neutral-400 hover:text-neutral-200'}`}>
          {k.label}
        </button>
      ))}
      <button type="button" onClick={() => { setPicker(null); void roll() }} disabled={busy}
        className="flex items-center gap-1.5 px-3 py-1.5 rounded-lg text-[13px] font-black bg-amber-500/20 border border-amber-500/50 text-amber-200 hover:bg-amber-500/30 disabled:opacity-50">
        <Dices className="w-4 h-4" /> {item ? 'New item' : 'Get an item'}
      </button>
    </div>
  )

  return (
    <div className="space-y-5">
      <div className="flex items-start justify-between gap-3">
        <p className="text-[14px] text-neutral-300">Pick an item, pick a bag, see what it does. Nothing here touches your characters.</p>
        <button type="button" onClick={() => setInfo(v => !v)} aria-expanded={info} aria-label="How this works"
          className={`shrink-0 p-1.5 rounded-lg border ${info ? 'border-violet-500/60 text-violet-300' : 'border-neutral-700 text-neutral-400 hover:text-neutral-200'}`}>
          <Info className="w-4 h-4" />
        </button>
      </div>
      {info && (
        <div className="rounded-xl border border-neutral-800 bg-neutral-950/40 p-3 space-y-2 text-[12px] text-neutral-400 leading-relaxed">
          <p>{page ? 'A rolled item is made' : `The item is made`} by the same code as a real {page ? 'T11+' : `T${tierProp}`} drop, and every bag runs the game's own rules and rolls, so what happens here can happen in game.</p>
          {page && <p>An item of yours is copied into a throwaway sandbox: the real one is never changed, and nothing you try here is saved.</p>}
          <p>A rolled item uses the tier's default drop settings, so a zone with its own settings can roll a slightly different one. Monster cards such as Slayer don't roll here; a Bag of Vengeance can add one. Bags never look at the zone, only the item's tier and properties.</p>
          <Legend />
        </div>
      )}

      {error && <ErrorLine text={error} />}

      {/* 1. ITEM */}
      <section className="space-y-2">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h3 className="text-[12px] font-bold uppercase tracking-wider text-neutral-400">1. Item</h3>
          {page && (
            <div className="flex gap-1.5">
              {(['mine', 'roll'] as const).map(k => (
                <button key={k} type="button" aria-pressed={chooser === k} onClick={() => setPicker(chooser === k ? null : k)}
                  className={`px-4 py-1.5 rounded-lg text-[13px] font-black border ${chooser === k ? 'bg-violet-500/30 border-violet-500/70 text-white' : 'bg-amber-500/15 border-amber-500/50 text-amber-200 hover:bg-amber-500/25'}`}>
                  {k === 'mine' ? 'My items' : 'Roll a sample'}
                </button>
              ))}
            </div>
          )}
        </div>
        {chooser === 'mine' && (
          <MinePicker mine={mine} error={mineError} filter={mineFilter} setFilter={setMineFilter} busy={busy}
            onPick={m => { setPicker(null); void pickMine(m) }} onReload={loadMine} />
        )}
        {chooser === 'roll' && rollControls}
        {item && changes
          ? <ItemCard item={item} changes={none} />
          : <div className="rounded-xl border border-dashed border-amber-500/50 bg-amber-500/5 px-4 py-6 text-center text-[14px] font-bold text-amber-200">
              {page ? 'Start here: pick My items or Roll a sample.' : 'Start here: pick a kind of item and press Get an item.'}
            </div>}
      </section>

      {/* 2. BAGS */}
      {!item && (
        <section className="space-y-2 opacity-40" aria-disabled="true">
          <h3 className="text-[12px] font-bold uppercase tracking-wider text-neutral-400">2. Bag</h3>
          <p className="text-[13px] text-neutral-500">Pick an item first.</p>
        </section>
      )}
      {!item && (
        <section className="space-y-2 opacity-40" aria-disabled="true">
          <h3 className="text-[12px] font-bold uppercase tracking-wider text-neutral-400">3. Result</h3>
          <p className="text-[13px] text-neutral-500">Pick an item first.</p>
        </section>
      )}
      {item && (
        <section className="space-y-2">
          <h3 className="text-[12px] font-bold uppercase tracking-wider text-neutral-400">2. Bag</h3>
          <div className="flex flex-wrap gap-2">
            {tierBags.map(b => {
              const blocked = !!item.bags.find(c => c.wcid === b.wcid)?.refusal
              return (
                <button key={b.wcid} type="button" title={blocked ? `${b.name} (won't work on this item)` : b.name}
                  onClick={() => { setPicked(b.wcid); setNotice(null) }}
                  className={`w-[84px] flex flex-col items-center gap-1 px-1.5 py-2 rounded-xl border text-center transition-colors ${usedWcid === b.wcid ? 'border-emerald-400 bg-emerald-500/15 ring-2 ring-emerald-400/60' : 'border-neutral-800 bg-neutral-950/40 hover:border-violet-500/60'} ${blocked ? 'opacity-45' : ''}`}>
                  <Icon src={b.icon} size={40} />
                  <span className="text-[11px] leading-tight font-bold text-neutral-200 line-clamp-2">{b.name.replace(/^Bag of /, '')}</span>
                  {usedWcid === b.wcid && <span className="text-[10px] font-black uppercase text-emerald-300">Used</span>}
                </button>
              )
            })}
          </div>
        </section>
      )}

      {/* 3. RESULT */}
      {item && last && before && cmp && (
        <section className="space-y-2">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h3 className="text-[12px] font-bold uppercase tracking-wider text-neutral-400">3. Result</h3>
            <div className="flex gap-2">
              <button type="button" disabled={busy} onClick={() => goBack(steps.length - 1)}
                className="flex items-center gap-1.5 px-3 py-1.5 rounded-lg text-[13px] font-bold border border-neutral-700 text-neutral-300 hover:text-white disabled:opacity-40">
                <Undo2 className="w-4 h-4" /> Undo
              </button>
              <button type="button" disabled={busy} onClick={() => goBack(1)}
                className="flex items-center gap-1.5 px-3 py-1.5 rounded-lg text-[13px] font-bold border border-neutral-700 text-neutral-300 hover:text-white disabled:opacity-40">
                <RotateCcw className="w-4 h-4" /> Start over
              </button>
            </div>
          </div>
          <div className="rounded-lg border border-emerald-500/40 bg-emerald-500/10 px-3 py-2 text-[13px] text-neutral-100">{last.result ?? last.bag}</div>
          <div className="grid gap-3 md:grid-cols-2">
            <div className="space-y-1">
              <div className="text-[11px] font-black uppercase tracking-wider text-neutral-500">Before</div>
              <ItemCard item={before} changes={{ added: new Set(), changed: cmp.changed, removed: [] }} gone={gone} />
            </div>
            <div className="space-y-1">
              <div className="text-[11px] font-black uppercase tracking-wider text-emerald-300">After</div>
              <ItemCard item={item} changes={{ added: cmp.added, changed: cmp.changed, removed: [] }} was={was} />
            </div>
          </div>
          {steps.length > 2 && (
            <details className="text-[12px] text-neutral-400">
              <summary className="cursor-pointer">All uses so far ({steps.length - 1})</summary>
              <ol className="mt-1 space-y-1">
                {steps.slice(1).map((s, i) => <li key={i}><b>{i + 1}.</b> {s.result ?? s.bag}</li>)}
              </ol>
            </details>
          )}
        </section>
      )}

      {/* bag detail popup */}
      {item && pickedBag && (
        <div className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/70" onClick={() => setPicked(null)} role="presentation">
          <div role="dialog" aria-modal="true" aria-label={pickedBag.name} onClick={e => e.stopPropagation()}
            onKeyDown={e => {
              // keep Tab inside the dialog
              if (e.key !== 'Tab') return
              const f = Array.from(e.currentTarget.querySelectorAll<HTMLElement>('button:not(:disabled), select:not(:disabled), [href], input:not(:disabled)'))
              if (f.length === 0) return
              const first = f[0], lastEl = f[f.length - 1]
              if (e.shiftKey && document.activeElement === first) { e.preventDefault(); lastEl.focus() }
              else if (!e.shiftKey && document.activeElement === lastEl) { e.preventDefault(); first.focus() }
            }}
            className="w-full max-w-md max-h-[90vh] overflow-y-auto rounded-2xl border border-violet-500/50 bg-neutral-950 p-4 space-y-3 text-[13px]">
            <div className="flex items-start justify-between gap-2">
              <div className="flex items-center gap-2 font-black text-white text-[15px]"><Icon src={pickedBag.icon} size={40} />{pickedBag.name}</div>
              <button type="button" autoFocus onClick={() => setPicked(null)} aria-label="Close" className="p-1 rounded-lg text-neutral-400 hover:text-white"><X className="w-5 h-5" /></button>
            </div>
            {pickedBag.what && <p className="text-neutral-300">{pickedBag.what}</p>}
            {isVengeance && (
              <label className="block text-neutral-400">
                The monster type that dropped it:{' '}
                <select value={species ?? ''} disabled={busy} onChange={e => { setSpecies(e.target.value ? Number(e.target.value) : null); setNotice(null) }}
                  className="mt-1 w-full bg-neutral-900 border border-neutral-700 rounded-lg px-2 py-1 text-neutral-200">
                  <option value="">Choose one</option>
                  {options.species.map(s => <option key={s.id} value={s.id}>{s.name}</option>)}
                </select>
              </label>
            )}
            {pickedCheck?.refusal ? (
              <div className="rounded-lg border border-rose-500/30 bg-rose-500/10 px-3 py-2 text-rose-200">
                <div className="text-[11px] font-bold uppercase tracking-wider text-rose-300/80">In game you'd see</div>
                {pickedCheck.refusal}
                <div className="mt-1 text-[12px] text-rose-200/70">The bag is not used up when it refuses.</div>
              </div>
            ) : pickedCheck?.prompt && !isVengeance ? (
              <div className="rounded-lg border border-neutral-700 bg-neutral-900 px-3 py-2 text-neutral-200 whitespace-pre-line">
                <div className="text-[11px] font-bold uppercase tracking-wider text-neutral-500">The game asks</div>
                {pickedCheck.prompt}
              </div>
            ) : null}
            {error && <ErrorLine text={error} />}
            {notice && notice.bag === pickedBag.name && (
              <div className="rounded-lg border border-rose-500/30 bg-rose-500/10 px-3 py-2 text-rose-200">{notice.refusal}</div>
            )}
            <button type="button" disabled={busy || !!pickedCheck?.refusal || (isVengeance && species == null)} onClick={() => use(pickedBag.wcid)}
              className="w-full px-4 py-2.5 rounded-lg font-black bg-violet-500/30 border border-violet-500/60 text-white hover:bg-violet-500/40 disabled:opacity-40">
              {busy ? 'Using...' : isVengeance && species == null ? 'Choose a monster type first' : 'Use this bag'}
            </button>
          </div>
        </div>
      )}
    </div>
  )
}

/** The signed-in player's own T11+ items (packs and equipped), filterable by name or character. */
function MinePicker({ mine, error, filter, setFilter, busy, onPick, onReload }: {
  mine: MineList | null; error: string | null; filter: string; setFilter: (v: string) => void; busy: boolean
  onPick: (m: MineItem) => void; onReload: () => void
}) {
  const q = filter.trim().toLowerCase()
  const shown = (mine?.items ?? []).filter(i => !q || i.name.toLowerCase().includes(q) || i.characterName.toLowerCase().includes(q))
  return (
    <div className="space-y-2">
      <div className="flex items-center justify-between gap-2">
        <div className="text-[12px] font-bold uppercase tracking-wider text-neutral-400">Pick one of your items</div>
        <button type="button" onClick={onReload} aria-label="Reload my items" className="p-1.5 rounded-lg border border-neutral-700 text-neutral-400 hover:text-neutral-200">
          <RefreshCw className="w-3.5 h-3.5" />
        </button>
      </div>
      {error && <ErrorLine text={error} />}
      {!error && !mine && <div className="text-[13px] text-neutral-500">Loading your items...</div>}
      {mine && mine.items.length === 0 && <p className="text-[13px] text-neutral-400">No T11+ items on your characters yet. Roll a sample item below.</p>}
      {mine && mine.items.length > 0 && (
        <>
          <input value={filter} onChange={e => setFilter(e.target.value)} placeholder="Filter by item or character"
            className="w-full sm:w-72 bg-neutral-900 border border-neutral-700 rounded-lg px-3 py-1.5 text-[13px] text-neutral-200" />
          <div className="max-h-64 overflow-y-auto grid grid-cols-1 sm:grid-cols-2 gap-2 pr-1">
            {shown.map(m => (
              <button key={`${m.characterGuid}-${m.guid}`} type="button" disabled={busy} onClick={() => onPick(m)}
                className="flex items-center gap-2 text-left px-3 py-2 rounded-xl border border-neutral-800 bg-neutral-950/40 hover:border-neutral-600 disabled:opacity-50">
                <Icon src={m.icon} size={32} />
                <div className="min-w-0">
                  <div className="text-[13px] font-bold text-white truncate">{m.name}</div>
                  <div className="text-[11px] text-neutral-500 truncate">T{m.tier} - {m.characterName} - {m.where}</div>
                </div>
              </button>
            ))}
            {shown.length === 0 && <p className="text-[13px] text-neutral-500">Nothing matches.</p>}
          </div>
          {mine.truncated && <p className="text-[11px] text-neutral-500">Showing the first {mine.items.length} of {mine.total} (highest tier first).</p>}
        </>
      )}
    </div>
  )
}

function ErrorLine({ text }: { text: string }) {
  return (
    <div className="flex items-center gap-2 text-sm text-rose-300 bg-rose-500/10 border border-rose-500/30 rounded-xl px-4 py-3">
      <AlertTriangle className="w-4 h-4 shrink-0" /> {text}
    </div>
  )
}

/** `gone`: lines the next state no longer has (Before side). `was`: each line's earlier text, shown under a changed line (After side). */
function ItemCard({ item, changes, gone, was }: { item: Item; changes: ReturnType<typeof diff>; gone?: Set<string>; was?: Map<string, string> }) {
  const id = (p: Prop) => `${p.key ?? p.text}`
  const full = item.cap != null && item.count >= item.cap
  return (
    <div className={`rounded-xl border p-3 space-y-2 ${item.tainted ? 'border-rose-500/50 bg-rose-950/20' : 'border-neutral-700 bg-neutral-950/60'}`}>
      <div className="flex flex-wrap items-baseline justify-between gap-x-3">
        <div className="flex items-center gap-2 font-black text-white text-[15px]"><Icon src={item.icon} size={40} />{item.name}</div>
        <div className="text-[12px] text-neutral-400">T{item.tier}</div>
      </div>
      <div className="flex flex-wrap gap-x-4 gap-y-1 text-[12px] text-neutral-400">
        <span>Properties: <b className={full ? 'text-amber-300' : 'text-neutral-100'}>{item.count}{item.cap != null && ` of ${item.cap}`}</b>{full && ' (full)'}</span>
        {item.damageType && <span>Damage: <b className="text-neutral-100">{item.damageType}</b></span>}
        {item.weaponGrade && <span>Weapon Grade: <b className="text-neutral-100">{item.weaponGrade}</b></span>}
        {item.slayer && <span>Slayer: <b className="text-neutral-100">{item.slayer}</b></span>}
      </div>
      {item.tainted && (
        <div className="flex items-center gap-1.5 text-[12px] font-bold text-rose-300"><Skull className="w-4 h-4" /> Tainted: no bag works on it any more.</div>
      )}
      <ul className="space-y-1">
        {item.properties.map(p => {
          const k = id(p)
          const mark = gone?.has(k) ? 'ring-1 ring-rose-500/60 bg-rose-500/10' : changes.added.has(k) ? 'ring-1 ring-emerald-500/60 bg-emerald-500/10' : changes.changed.has(k) ? 'ring-1 ring-amber-500/60 bg-amber-500/10' : ''
          return (
            <li key={k} className={`flex items-start gap-2 rounded-lg px-2 py-1 ${mark}`}>
              <RoleBadge role={p.role} />
              <div className="min-w-0 flex-1">
                <div className="text-[13px] text-neutral-100 break-words">
                  {p.locked && <Lock className="inline w-3.5 h-3.5 mr-1 text-amber-300 -mt-0.5" aria-label="Locked" />}
                  {p.text}
                  {changes.added.has(k) && <span className="ml-1.5 text-[11px] font-bold text-emerald-300">new</span>}
                  {changes.changed.has(k) && <span className="ml-1.5 text-[11px] font-bold text-amber-300">changed</span>}
                  {gone?.has(k) && <span className="ml-1.5 text-[11px] font-bold text-rose-300">removed</span>}
                </div>
                {was && changes.changed.has(k) && was.get(k) && <div className="text-[11px] text-neutral-500 line-through break-words">{was.get(k)}</div>}
                {p.grade != null && <GradeBar grade={p.grade} valueOver={p.overMax} />}
              </div>
            </li>
          )
        })}
        {changes.removed.map(p => (
          <li key={`gone-${id(p)}`} className="flex items-start gap-2 rounded-lg px-2 py-1 ring-1 ring-rose-500/40 bg-rose-500/5">
            <RoleBadge role={p.role} />
            <div className="text-[13px] text-neutral-500 line-through break-words">{p.text}</div>
            <span className="text-[11px] font-bold text-rose-300 no-underline">removed</span>
          </li>
        ))}
        {item.properties.length === 0 && changes.removed.length === 0 && <li className="text-[13px] text-neutral-500">No properties.</li>}
      </ul>
    </div>
  )
}

function RoleBadge({ role }: { role: Role }) {
  const r = ROLE[role]
  return <span title={r.tip} className={`shrink-0 mt-0.5 px-1.5 py-px rounded border text-[10px] font-black uppercase tracking-wider ${r.cls}`}>{r.label}</span>
}

/** Where the roll sits in its range at this tier: low end to high end, and past the end after a Bag of Madness. */
function GradeBar({ grade, valueOver }: { grade: number; valueOver: boolean }) {
  // a Madness grade past 1000 on a property already at its hard limit (T25 Rending) leaves the value where it was
  const over = grade > 1000 && valueOver
  const held = grade > 1000 && !valueOver
  const w = Math.min(100, grade / 10)
  return (
    <div className="mt-0.5 flex items-center gap-2" title={over ? 'Past the top of its range (Bag of Madness)' : held ? 'Pushed past max by a Bag of Madness, but already at its hard limit, so the value stays' : 'Where this roll sits in its range'}>
      <div className="h-1.5 flex-1 max-w-[160px] rounded-full bg-neutral-800 overflow-hidden">
        <div className={`h-full ${over ? 'bg-fuchsia-400' : 'bg-sky-400/80'}`} style={{ width: `${w}%` }} />
      </div>
      <span className={`text-[10px] ${over ? 'text-fuchsia-300 font-bold' : 'text-neutral-500'}`}>{over ? 'over max' : held ? 'at its limit' : grade >= 667 ? 'high roll' : grade >= 334 ? 'mid roll' : 'low roll'}</span>
    </div>
  )
}

/** A game icon from the portal's icon endpoint; hidden if it fails to load. */
function Icon({ src, size }: { src: string | null; size: number }) {
  const [failed, setFailed] = useState<string | null>(null)   // the URL that failed, so a new icon gets its own try
  if (!src || failed === src) return null
  return <img src={src} alt="" width={size} height={size} className="shrink-0 rounded" style={{ width: size, height: size, imageRendering: 'pixelated' }} onError={() => setFailed(src)} />
}

function Legend() {
  return (
    <div className="rounded-xl border border-neutral-800 bg-neutral-950/40 p-3 space-y-1.5 text-[12px] text-neutral-400">
      <div className="text-[11px] font-bold uppercase tracking-wider text-neutral-500">Reading the item</div>
      {(Object.keys(ROLE) as Role[]).map(r => (
        <div key={r} className="flex items-start gap-2"><RoleBadge role={r} /><span>{ROLE[r].tip}</span></div>
      ))}
      <div className="flex items-start gap-2"><Lock className="w-3.5 h-3.5 mt-0.5 text-amber-300 shrink-0" /><span>Locked by a Bag of Locking: other bags skip it. One lock per item.</span></div>
      <div>"Properties: X of Y" is the count the game shows when you appraise the item; Y is the tier's limit.</div>
    </div>
  )
}
