import { Children, createContext, isValidElement, useContext, useEffect, useRef, useState, type ReactElement, type ReactNode } from 'react'
import { Activity, AlertTriangle, ArrowLeft, ArrowRight, ChevronDown, Compass, Crosshair, Gem, HelpCircle, Layers, MapPin, Mountain, Search, Terminal, Coins, DoorOpen } from 'lucide-react'
import { Cmd, Disabled } from '../pet-guide/ui'
import { api } from '../../services/api'
import { useAuthStore } from '../../store/useAuthStore'
import { num, pct } from '../pet-guide/format'
import { useTierGuide, type AugTier, type TierGuideData, type TierRow } from './tierGuideApi'
import GearGuide from './GearGuide'

/**
 * Public player guide to T11 and above (#/t11). Every number comes from /api/t11-guide; the tier checker asks
 * /api/t11-guide/check, which runs the game's own tier rules.
 */
export default function TierGuide() {
  const { data, error } = useTierGuide()

  return (
    <div className="absolute inset-0 bg-neutral-950 text-neutral-200 overflow-y-auto overflow-x-hidden p-4 md:p-8 font-sans selection:bg-violet-500/30">
      <div className="absolute top-[-10%] left-[-10%] w-[50%] h-[50%] rounded-full bg-violet-500/10 blur-[120px] pointer-events-none" />
      <div className="absolute bottom-[-10%] right-[-10%] w-[50%] h-[50%] rounded-full bg-amber-500/10 blur-[120px] pointer-events-none" />

      <div className="max-w-4xl mx-auto space-y-8 relative z-10">
        <div className="flex items-center gap-4 border-b border-neutral-800/80 pb-5">
          <div className="w-12 h-12 rounded-xl bg-gradient-to-tr from-violet-600 to-amber-500 flex items-center justify-center shadow-lg shadow-violet-500/20">
            <Mountain className="w-6 h-6 text-white" />
          </div>
          <div>
            <h1 className="text-2xl md:text-3xl font-extrabold tracking-tight text-white">T11+ Guide</h1>
            <p className="text-xs md:text-sm text-neutral-400 font-medium">Where you stand, where to hunt, and what you need next.</p>
          </div>
        </div>

        <div className="flex items-start gap-2 text-[13px] text-amber-200/90 bg-amber-500/10 border border-amber-500/30 rounded-xl px-4 py-3">
          <AlertTriangle className="w-4 h-4 shrink-0 mt-0.5" />
          <span>Every value on this page is read live from the server and is liable to change at any time as T11+ is balanced. Treat it as a guide to how things work today, not a promise.</span>
        </div>

        {error && (
          <div className="flex items-center gap-2 text-sm text-rose-300 bg-rose-500/10 border border-rose-500/30 rounded-xl px-4 py-3">
            <AlertTriangle className="w-4 h-4 shrink-0" />
            The guide could not load the server's T11+ settings ({error}). Try again in a moment.
          </div>
        )}

        {!data && !error && (
          <div className="flex flex-col items-center justify-center py-24 gap-4 text-neutral-500">
            <Activity className="w-8 h-8 animate-spin opacity-50" />
            <div className="text-[10px] font-black uppercase tracking-[0.2em]">Loading the guide</div>
          </div>
        )}

        {data && <Guide data={data} />}
      </div>
    </div>
  )
}

// ---- small helpers ----------------------------------------------------------------------------

/**
 * Coins per 100 kills, so tiers compare at a glance (a "1 per N kills" form rounds T23-T25 all to "1 per 2").
 * 0.05 -> "5 per 100 kills"; 0.6386 -> "63.9 per 100 kills".
 */
function coinRate(perKill: number): string {
  if (!(perKill > 0)) return 'none'
  const per100 = perKill * 100
  return `${num(+per100.toFixed(per100 < 100 ? 1 : 0))} per 100 kills`
}
const odds = (n: number | undefined) => (n && n >= 1 ? `1 in ${num(Math.round(n))}` : '-')
const weeks = (w: number | undefined) => (w && w > 0 ? `${+w.toFixed(1)} weeks` : '-')

function Table({ head, rows }: { head: ReactNode[]; rows: ReactNode[][] }) {
  return (
    <div className="overflow-x-auto rounded-xl border border-neutral-800">
      <table className="w-full text-[13px]">
        <thead className="bg-neutral-900/80 text-[10px] uppercase tracking-widest text-neutral-500">
          <tr>{head.map((h, i) => <th key={i} className="px-3 py-2 text-left font-bold whitespace-nowrap">{h}</th>)}</tr>
        </thead>
        <tbody>
          {rows.map((r, i) => (
            <tr key={i} className="border-t border-neutral-800/70 odd:bg-neutral-950/40">
              {r.map((c, j) => <td key={j} className="px-3 py-1.5 whitespace-nowrap text-neutral-200">{c}</td>)}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

/** A question that folds open: the one-line answer shows on the closed card, the full answer and the numbers open up. */
function Question({ q, teaser, children, numbers }: { q: string; topic?: string; teaser?: string; children: ReactNode; numbers?: ReactNode }) {
  const [showNumbers, setShowNumbers] = useState(false)
  return (
    <details className="group bg-neutral-900/70 border border-neutral-800 rounded-2xl open:border-violet-500/40">
      <summary className="flex items-start justify-between gap-3 cursor-pointer list-none px-5 py-4">
        <span>
          <span className="block font-bold text-white">{q}</span>
          {teaser && <span className="block text-[13px] text-neutral-400 mt-0.5 group-open:hidden">{teaser}</span>}
        </span>
        <ChevronDown className="w-4 h-4 mt-1 text-neutral-500 transition-transform group-open:rotate-180 shrink-0" />
      </summary>
      <div className="px-5 pb-5 space-y-3 text-[14px] text-neutral-300 leading-relaxed">
        {children}
        {numbers && (
          <>
            <button type="button" onClick={() => setShowNumbers(s => !s)}
              className="text-[11px] font-bold uppercase tracking-wider text-violet-300 hover:text-violet-200">
              {showNumbers ? 'Hide the numbers' : 'Show the numbers'}
            </button>
            {showNumbers && <div className="space-y-3">{numbers}</div>}
          </>
        )}
      </div>
    </details>
  )
}

const FAQ_TOPICS: { key: string; label: string; blurb: string; icon: ReactNode }[] = [
  { key: 'in', label: 'Getting in and fighting', blurb: 'Augs, the envoy, why you miss.', icon: <DoorOpen className="w-4 h-4" /> },
  { key: 'pay', label: 'Getting paid', blurb: 'Coins, pay tier, bounties and kill tasks.', icon: <Coins className="w-4 h-4" /> },
  { key: 'loot', label: 'Loot', blurb: 'What drops and what is rare.', icon: <Gem className="w-4 h-4" /> },
  { key: 'cmd', label: 'Commands', blurb: 'What to type in game.', icon: <Terminal className="w-4 h-4" /> },
]

/** The questions page: a search box, topic filters, then the questions grouped by topic. Reads topic and teaser off each Question child. */
function FaqList({ children, onStart }: { children: ReactNode; onStart: () => void }) {
  const [query, setQuery] = useState('')
  const [topic, setTopic] = useState<string | null>(null)
  const items = Children.toArray(children).filter(isValidElement) as ReactElement<{ q: string; topic?: string; teaser?: string }>[]
  const words = query.toLowerCase().split(/\s+/).filter(Boolean)
  const matches = (e: ReactElement<{ q: string; teaser?: string }>) => {
    const hay = `${e.props.q} ${e.props.teaser ?? ''}`.toLowerCase()
    return words.every(w => hay.includes(w))
  }
  const shown = items.filter(e => matches(e) && (topic == null || (e.props.topic ?? 'in') === topic))
  return (
    <div className="space-y-4">
      <div className="space-y-1">
        <h2 className="text-lg font-black text-white flex items-center gap-2"><HelpCircle className="w-5 h-5 text-violet-300" /> Questions</h2>
        <p className="text-[14px] text-neutral-400">Quick answers. Open one for the detail, and "Show the numbers" for the live figures. New here? <button type="button" onClick={onStart} className="underline text-violet-300">Start with the walkthrough</button>.</p>
      </div>
      <div className="relative">
        <Search className="w-4 h-4 text-neutral-500 absolute left-3 top-1/2 -translate-y-1/2" />
        <input value={query} onChange={e => setQuery(e.target.value)} placeholder="Search the questions, e.g. coins, miss, gate" aria-label="Search the questions"
          className="w-full bg-neutral-900/70 border border-neutral-700 focus:border-violet-500 outline-none rounded-xl pl-9 pr-3 py-2.5 text-[14px] text-white placeholder:text-neutral-500" />
      </div>
      <div className="flex flex-wrap gap-2">
        {[{ key: null as string | null, label: 'All', icon: null as ReactNode }, ...FAQ_TOPICS].map(t => (
          <button key={t.key ?? 'all'} type="button" onClick={() => setTopic(t.key)} aria-pressed={topic === t.key}
            className={`flex items-center gap-1.5 px-3 py-1.5 rounded-lg text-[12px] font-bold border ${topic === t.key ? 'border-violet-400 bg-violet-500/30 text-white' : 'border-neutral-700 bg-neutral-900/70 text-neutral-300 hover:bg-neutral-800'}`}>
            {t.icon}{t.label}
          </button>
        ))}
      </div>
      {shown.length === 0 && <p className="text-[14px] text-neutral-400">Nothing matches that. Try one word, or clear the search.</p>}
      {FAQ_TOPICS.map(t => {
        const inTopic = shown.filter(e => (e.props.topic ?? 'in') === t.key)
        if (inTopic.length === 0) return null
        return (
          <section key={t.key} className="space-y-2">
            <div className="flex items-baseline gap-2 pt-1">
              <h3 className="text-[11px] font-black uppercase tracking-widest text-violet-300 flex items-center gap-1.5">{t.icon}{t.label}</h3>
              <span className="text-[12px] text-neutral-500">{t.blurb}</span>
            </div>
            {inTopic}
          </section>
        )
      })}
    </div>
  )
}

// ---- tier checker -----------------------------------------------------------------------------

interface Shortfall { tier: number; creature: number; item: number; life: number; enlightenment: number }
interface CheckResult { hitTier: number; rewardTier: number; ownTier: number; nextHit: Shortfall | null; nextReward: Shortfall | null }
interface MyCharacter { guid: number; name: string; online: boolean; creature: number; item: number; life: number; enlightenment: number; result: CheckResult }

/** The signed-in account's characters with their own counts and tiers (/api/t11-guide/mine). Empty for guests. */
function useMyCharacters(): MyCharacter[] {
  const isAuthenticated = useAuthStore(st => st.isAuthenticated)
  const [chars, setChars] = useState<MyCharacter[]>([])
  useEffect(() => {
    if (!isAuthenticated) { setChars([]); return }
    let cancelled = false
    api.get<MyCharacter[]>('/api/t11-guide/mine')
      .then(list => { if (!cancelled) setChars(Array.isArray(list) ? list : []) })
      .catch(() => { if (!cancelled) setChars([]) })
    return () => { cancelled = true }
  }, [isAuthenticated])
  return chars
}

function shortList(s: Shortfall, withEnl: boolean): string {
  const parts: string[] = []
  if (s.creature > 0) parts.push(`${num(s.creature)} Creature`)
  if (s.item > 0) parts.push(`${num(s.item)} Item`)
  if (s.life > 0) parts.push(`${num(s.life)} Life`)
  if (withEnl && s.enlightenment > 0) parts.push(`${num(s.enlightenment)} Enlightenment`)
  return parts.length ? parts.join(', ') : 'nothing more'
}

function TierChecker({ data }: { data: TierGuideData }) {
  const [form, setForm] = useState(() => {
    try { return JSON.parse(localStorage.getItem('t11guide.check') ?? '') as Record<string, string> } catch { return { creature: '', item: '', life: '', enlightenment: '' } }
  })
  const [result, setResult] = useState<CheckResult | null>(null)
  const [status, setStatus] = useState<'idle' | 'loading' | 'error'>('idle')
  const [attempt, setAttempt] = useState(0)
  const myChars = useMyCharacters()
  const [picked, setPicked] = useState<number | null>(null)
  // a character's numbers are never saved in the browser, only what the player typed
  const typed = useRef(form)
  const pick = (guid: number | null) => {
    setPicked(guid)
    const c = myChars.find(x => x.guid === guid)
    if (c) setForm({ creature: String(c.creature), item: String(c.item), life: String(c.life), enlightenment: String(c.enlightenment) })
    else setForm(typed.current)
  }
  const filled = ['creature', 'item', 'life'].some(k => (form[k] ?? '') !== '')

  useEffect(() => {
    // saved even when cleared, so an emptied form stays empty
    if (picked == null) {
      typed.current = form
      try { localStorage.setItem('t11guide.check', JSON.stringify(form)) } catch { /* private mode */ }
    }
    setResult(null)
    setStatus(filled ? 'loading' : 'idle')
    if (!filled) return
    let cancelled = false
    const clean = (k: string) => String(Math.max(0, Math.floor(Number((form[k] ?? '').replace(/[,\s]/g, '')) || 0)))
    const qs = new URLSearchParams({ creature: clean('creature'), item: clean('item'), life: clean('life'), enlightenment: clean('enlightenment') })
    const t = setTimeout(() => {
      fetch(`/api/t11-guide/check?${qs}`).then(r => { if (!r.ok) throw new Error(String(r.status)); return r.json() })
        .then(j => { if (!cancelled) { setResult(j); setStatus('idle') } })
        .catch(() => { if (!cancelled) setStatus('error') })
    }, 250)
    return () => { cancelled = true; clearTimeout(t) }
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [form, filled, attempt])

  const field = (key: string, label: string) => (
    <label className="flex flex-col gap-1">
      <span className="text-[10px] font-bold uppercase tracking-widest text-neutral-500">{label}</span>
      <input inputMode="numeric" value={form[key] ?? ''} placeholder="0"
        onChange={e => { setPicked(null); setForm(f => ({ ...f, [key]: e.target.value })) }}
        className="bg-neutral-950 border border-neutral-700 focus:border-violet-500 outline-none rounded-lg px-3 py-2 text-white font-bold w-full" />
    </label>
  )

  const first = data.tiers[0]
  const r = result
  const reach = data.features.hitGate ? 'fight' : 'reach'
  return (
    <div className="bg-gradient-to-br from-violet-950/60 to-neutral-900/80 border border-violet-500/30 rounded-2xl p-5 md:p-6 space-y-4 shadow-xl">
      <div>
        <h2 className="text-lg font-black text-white flex items-center gap-2"><Crosshair className="w-5 h-5 text-violet-300" /> Check your tier</h2>
        <p className="text-sm text-neutral-400">{myChars.length > 0 ? 'Pick one of your characters, or type numbers in.' : <>Type <Cmd>/aug</Cmd> in game and copy your numbers here. Sign in to pick your characters instead.</>}</p>
      </div>
      {myChars.length > 0 && (
        <label className="flex flex-col gap-1">
          <span className="text-[10px] font-bold uppercase tracking-widest text-neutral-500">Your characters</span>
          <select value={picked ?? ''} onChange={e => pick(e.target.value ? Number(e.target.value) : null)}
            className="bg-neutral-950 border border-neutral-700 focus:border-violet-500 outline-none rounded-lg px-3 py-2 text-white font-bold">
            <option value="">Choose a character...</option>
            {myChars.map(c => (
              <option key={c.guid} value={c.guid}>
                {c.name}{c.result.hitTier > 0 ? ` - T${c.result.hitTier}${c.result.rewardTier !== c.result.hitTier ? ` (paid T${c.result.rewardTier || '-'})` : ''}` : ' - below T11'}{c.online ? ' (online)' : ''}
              </option>
            ))}
          </select>
        </label>
      )}
      <div className="grid grid-cols-2 md:grid-cols-4 gap-3">
        {field('creature', 'Creature augs')}
        {field('item', 'Item augs')}
        {field('life', 'Life augs')}
        {field('enlightenment', 'Enlightenment')}
      </div>

      {status === 'loading' && <p className="text-sm text-neutral-400">Checking...</p>}
      {status === 'error' && (
        <p className="text-sm text-rose-300">
          The server didn't answer.{' '}
          <button type="button" onClick={() => setAttempt(n => n + 1)} className="font-bold underline hover:text-rose-200">Try again</button>
        </p>
      )}
      {r && (
        <div className="space-y-2 text-[15px]">
          {r.hitTier === 0 ? (
            <p className="text-white"><b>Not T{data.firstTier} yet.</b> {r.nextHit && <>To {reach} T{r.nextHit.tier} you still need {shortList(r.nextHit, false)}.</>}</p>
          ) : (
            <>
              <p className="text-white">{data.features.hitGate ? 'You can fight up to' : 'Your augs reach'} <b className="text-violet-300">T{r.hitTier}</b>.</p>
              <p className="text-white">
                You are paid as <b className="text-amber-300">T{r.rewardTier || '-'}</b>
                {r.ownTier > 0 && r.ownTier < r.rewardTier && <> by your augs and Enlightenment, but only up to T{r.ownTier} has an open hunting zone, so kill credit and rares use T{r.ownTier}</>}
                {r.ownTier > 0 && <>, so hunt <b className="text-emerald-300">T{r.ownTier}</b> for full rewards and hunting augs</>}.
              </p>
              {r.nextReward && (
                <p className="text-amber-200 text-sm">Your Enlightenment is holding you back: to be paid as T{r.nextReward.tier} you need {shortList(r.nextReward, true)}.</p>
              )}
              {r.nextHit && (
                <p className="text-neutral-300 text-sm">Next tier, T{r.nextHit.tier}: to {reach} it you still need {shortList(r.nextHit, false)}.{r.nextHit.enlightenment > 0 && <> To be paid as it you also need {num(r.nextHit.enlightenment)} Enlightenment.</>}</p>
              )}
              {!r.nextHit && <p className="text-neutral-300 text-sm">{r.hitTier >= data.maxTier ? 'That is the top tier.' : "The next tier isn't set up right now."}</p>}
            </>
          )}
        </div>
      )}
      {!r && first && (
        <p className="text-sm text-neutral-500">T{first.tier} starts at {num(first.creature)} Creature, {num(first.item)} Item and {num(first.life)} Life augs.</p>
      )}
    </div>
  )
}

/** At most six falloff bands, always keeping the last one (where coins stop). */
function shortBands(bands: { upTo: number | null; share: number }[]) {
  const all = bands.map((b, i) => ({ b, i }))
  return all.length <= 6 ? all : [...all.slice(0, 5), all[all.length - 1]]
}

/** The other things a kill can drop, leaving out whatever is at zero. */
function extraDrops(data: TierGuideData): string[] {
  const out: string[] = []
  if (data.loot.essenceChance > 0) out.push(`essences (${pct(data.loot.essenceChance)})`)
  if (data.loot.mundaneChance > 0) out.push(`mundane items (${pct(data.loot.mundaneChance)})`)
  if (data.loot.aetheria) out.push('Aetheria')
  return out
}

// ---- the guide --------------------------------------------------------------------------------

function Guide({ data }: { data: TierGuideData }) {
  const firstEnl = data.tiers.find(t => t.enlightenment > 0)
  const pc = data.prestigeCoins
  const f = pc.falloff
  const [page, setPage] = useState<Page>('start')
  const top = useRef<HTMLDivElement>(null)
  const go = (p: Page) => {
    setPage(p)
    // the page scrolls inside its own container, so bring the step bar back into view
    requestAnimationFrame(() => {
      top.current?.scrollIntoView({ block: 'start' })
      top.current?.focus({ preventScroll: true })
    })
  }
  const stepIndex = typeof page === 'number' ? page : -1

  return (
    <NavContext.Provider value={go}>
      <div ref={top} tabIndex={-1} aria-label="Guide content" className="scroll-mt-4 outline-none" />
      <Stepper page={page} go={go} />

      {page === 'start' && <StartHere data={data} />}
      {page === 0 && <StepOne data={data} checker={<TierChecker data={data} />} />}
      {page === 1 && <StepTwo data={data} />}
      {page === 2 && <StepThree data={data} />}
      {page === 3 && <StepFour data={data} />}
      {page === 4 && <StepFive data={data} />}
      {page === 'tiers' && <AllTiers data={data} />}
      {page === 'loot' && (
        <>
          <p className="text-[14px] text-neutral-400">Pick a tier, then browse what drops there. {data.loot.setPieceChance > 0 ? `Dropped armour is a set piece ${pct(data.loot.setPieceChance)} of the time. ` : ''}{extraDrops(data).length > 0 ? `Kills can also drop ${extraDrops(data).join(', ')}.` : ''}</p>
          <GearGuide firstTier={data.firstTier} />
        </>
      )}
      {page === 'faq' && (
        <>
          <FaqList onStart={() => go('start')}>
            <Question q="How do I get augs past T10?" topic="in" teaser="Where augs past T10 come from, and how fast." numbers={<AugTable data={data} />}>
              <AugAnswer data={data} />
            </Question>

            <Question q="How do I get to Tou-Tou, and who do I talk to?" topic="in" teaser="Use the Town Network portal, then find Watch Envoy Sen Arau.">
              <p>Tou-Tou is reached the normal way, through the <b>Town Network</b> portal. When you arrive, <b>Watch Envoy Sen Arau</b> stands near where you land, by a building. He gives you the T{data.firstTier} portal gem if your augs are high enough.</p>
              <p className="text-neutral-400">Step 2 of the walkthrough has the town's coordinates and what is nearby.</p>
            </Question>

            <Question q="Why do my attacks keep missing?" topic="in" teaser="You are below a tier's Creature, Item or Life numbers."
              numbers={<TierTable data={data} />}>
              <Disabled when={!data.features.hitGate} what="The tier hit gate" />
              <p>Your Creature, Item or Life augs are below that tier's numbers. Melee, missile and spells all miss until you have all three, and the game tells you which one is short. Your attack skills don't matter for this.</p>
              <p>You have to meet every tier on the way up; you can't skip one.</p>
            </Question>

            <Question q="Why am I paid as a lower tier than my augs?" topic="pay" teaser="Your pay tier also needs that tier's Enlightenment.">
              <p>Your pay tier also needs that tier's Enlightenment{firstEnl ? <>, starting at {num(firstEnl.enlightenment)} for T{firstEnl.tier}</> : null}. Prestige Coins, kill tasks, bounties, hunting augs and rares all use your pay tier.</p>
              {firstEnl && <p>For example, with T{firstEnl.tier} augs but less than {num(firstEnl.enlightenment)} Enlightenment you {data.features.hitGate ? 'can fight' : 'have the augs for'} T{firstEnl.tier}, but you're paid as T{firstEnl.tier - 1}. Enlighten to fix it. The tier checker on step 1 of the walkthrough shows how much you need.</p>}
            </Question>

            <Question q="Is it worth hunting a lower tier?" topic="pay" teaser="What hunting below your tier does to your pay."
              numbers={data.features.tierDip ? (
                <Table head={['Tiers below yours', 'You get']}
                  rows={data.tierDip.table.map(r => [r.tiersBelow === 0 ? 'Your own tier' : `${r.tiersBelow} below`, pct(r.credit)])} />
              ) : undefined}>
              {data.features.tierDip ? (
                <p>Usually not. Each tier below your own pays {pct(data.tierDip.step)} less in Prestige Coins, kill-task credit and bounty kills{data.features.tierDipXp ? ', XP and luminance' : ''}{data.tierDip.floor > 0 ? <>, down to {pct(data.tierDip.floor)}</> : null}. Hunting augs only come from your own tier.</p>
              ) : (
                <p>Lower tiers pay the same coins right now, but hunting augs still only come from your own tier.</p>
              )}
              {data.features.t10Dip && (
                <p>Thaelaryn Island (T10) also gives T11+ characters less kill XP and luminance: {data.t10Dip.table.filter(r => r.tier <= Math.max(11, data.t10Dip.maxTier)).map(r => `T${r.tier} keeps ${pct(r.keep)}`).join(', ')}.</p>
              )}
            </Question>

            <Question q="How do Prestige Coins work, and why did mine slow down?" topic="pay" teaser="Who gets coins, and what limits them."
              numbers={
                <>
                  <Table head={['Zone tier', 'Coins']} rows={data.tiers.map(t => [`T${t.tier}`, coinRate(t.coinsPerKill)])} />
                  {f.on && (
                    <Table head={['Kills in your coin hour', 'Pay']}
                      rows={shortBands(f.bands).map(({ b, i }) => {
                        const from = i === 0 ? 1 : (f.bands[i - 1].upTo ?? 0) + 1
                        return [b.upTo == null ? `${num(from)}+` : `${num(from)} - ${num(b.upTo)}`, pct(b.share)]
                      })} />
                  )}
                </>
              }>
              <p>Every T11+ zone kill pays the top damager (a pet's kill pays its owner). T{data.firstTier} pays {coinRate(pc.baseAtFirstTier)}, and each tier up pays {pct(pc.tierStep - 1)} more.</p>
              {f.on ? (
                <p>Coins slow down after <b>{num(f.start)} kills</b> in an hour: the hour starts at your first coin kill and lasts {num(pc.coinHourMinutes)} minutes. After that the pay {f.reduction === 0.5 ? 'halves' : `drops to ${pct(1 - f.reduction)} of what it was`}{f.interval > 0 ? ` every ${num(f.interval)} kills` : ''}.{f.max > 0 ? ` Coins stop after ${num(f.max)} kills in the hour.` : ''} Only coins slow down; XP, loot, kill tasks and bounties don't. Some zones have their own limit: <Cmd>/tierdip</Cmd> shows yours.</p>
              ) : (
                <p>There is no hourly coin limit right now.</p>
              )}
            </Question>

            <Question q={data.enlightenmentGates.length > 0 ? `What does it cost to get past Enlightenment ${data.enlightenmentGates.map(g => g.enlightenment).join(' and ')}?` : 'What does the Enlightenment gate fee cost?'} topic="in" teaser="What the gate asks of you, and the fee to pass it.">
              <Disabled when={!data.features.enlightenmentGateFee} what="The gate fee" />
              {data.enlightenmentGates.map(g => (
                <p key={g.enlightenment}><b>{g.enlightenment}:</b> the {g.skippedBy}, or {num(g.pyreals)} pyreals, {num(g.enlightenedCoins)} Enlightened Coins and {num(g.prestigeCoins)} Prestige Coins.</p>
              ))}
              <p className="text-neutral-400">You're offered the fee when the gate refuses you. Pyreals come from your pack first, then your bank. Paying doesn't enlighten you, so enlighten again after paying.</p>
            </Question>

            <Question q="How do bounties and kill tasks count?" topic="pay" teaser="Bounty items and kill tasks count your own kills in the right tier.">
              {data.features.itemBounties && (
                <p><b>Bounties:</b> use a bounty item on your Bounty Ledger. Only your own kills in the bounty's tier count. You start with {num(data.bounties.startingSlots)} slots{data.bounties.ledgerGrowth.length > 0 && <>, and the Projection of Silas adds more as you complete bounties, up to {num(data.bounties.startingSlots + data.bounties.ledgerGrowth.length)}</>}.</p>
              )}
              {data.features.killTaskDecimals ? (
                <p><b>Kill tasks:</b> T11+ monsters give part-credit. You get full credit if you hit it, or your fellowship share if a fellow killed it, reduced if it's below your tier.</p>
              ) : (
                <p><b>Kill tasks</b> use the normal rules.</p>
              )}
            </Question>

            <Question q="How do I get my first charm?" topic="loot" teaser="Kill the Remains of Theodore, then trade its Crown to the Projection of Theo.">
              <p>Kill <b>Remains of Theodore</b>. It drops the <b>Crown of Theodore Maximillian</b>. Give the Crown to the <b>Projection of Theo</b> and you get a <b>Prestige Palace Gem</b>, which starts your charms.</p>
              <p className="text-neutral-400">Charm levels and costs are in the Charms part of the Loot and drops tab.</p>
            </Question>

            <Question q="What drops at T11+?" topic="loot" teaser="Weapons, armour, charms, essences and rares: the Loot and drops tab has every detail.">
              <p>Every weapon property, armour line, charm and bounty, tier by tier, is on the <button type="button" className="underline text-violet-300" onClick={() => go('loot')}>Loot and drops</button> tab.</p>
              {data.loot.setPieceChance > 0 && <p>Dropped armour is a set piece {pct(data.loot.setPieceChance)} of the time.</p>}
              {extraDrops(data).length > 0 && <p>Kills can also drop {extraDrops(data).join(', ')}.</p>}
              {data.features.rares ? (
                <p><b>Rares:</b> a kill can turn one item into a rare.{data.loot.rares.pristine && ' Pristine has the best rolls for its tier.'}{data.loot.rares.ascendant && ` Ascendant, rarer still, has the best rolls for ${data.loot.rares.ascendantTierBonus === 1 ? 'the tier above' : `${data.loot.rares.ascendantTierBonus} tiers up`}.`} Your best chance is at your own tier; it drops to {pct(data.loot.rares.oneTierBelowShare)} one tier below, {pct(data.loot.rares.twoTiersBelowShare)} two below, and none further down.</p>
              ) : (
                <p className="text-neutral-400">T11+ rares aren't dropping yet.</p>
              )}
              {(data.features.weaponZoneLock || data.features.armorZoneLock) && (
                <p><b>Zone-locked gear:</b> T11+ {data.features.weaponZoneLock && data.features.armorZoneLock ? 'weapons and armour' : data.features.weaponZoneLock ? 'weapons' : 'armour'} only have full power inside T11+ zones. Outside them, they count as top T10 gear.</p>
              )}
            </Question>

            <Question q="Which commands help?" topic="cmd" teaser="/tierdip, /aug, /bounty and the leaderboards.">
              <ul className="space-y-1.5">
                <li><Cmd>/tierdip</Cmd> your tiers, your pay where you stand, and your coin hour.</li>
                <li><Cmd>/aug</Cmd> your aug counts and this week's hunting progress.</li>
                {data.augs.gemsAsLoot && <li><Cmd>/usegems</Cmd> use all your aug gems at once.</li>}
                <li><Cmd>/bounty</Cmd> your bounties and slots.</li>
                <li><Cmd>/top pcoins</Cmd> and <Cmd>/top augs</Cmd> leaderboards.</li>
              </ul>
            </Question>
          </FaqList>

          <p className="text-[11px] text-neutral-600">Numbers are live from the server, as of {new Date(data.generatedUtc).toLocaleString()}, and are liable to change.</p>
        </>
      )}

      {(page === 'start' || stepIndex >= 0) && <StepNav page={page} go={go} />}
    </NavContext.Provider>
  )
}

function TierTable({ data }: { data: TierGuideData }) {
  return (
    <Table
      head={['Tier', 'Creature', 'Item', 'Life', 'Enlightenment to be paid', 'Zone open']}
      rows={data.tiers.map((t: TierRow) => [
        <b key="t">T{t.tier}</b>, num(t.creature), num(t.item), num(t.life),
        t.enlightenment > 0 ? num(t.enlightenment) : 'none',
        t.hasZone ? 'yes' : <span key="z" className="text-neutral-500">not yet</span>,
      ])}
    />
  )
}

function AugAnswer({ data }: { data: TierGuideData }) {
  const a = data.augs
  const modes = new Set(data.tiers.map(t => t.augs.mode))
  const attackEach = a.attackShare / 4
  const cilEach = (1 - a.attackShare) / 3
  return (
    <>
      <p>By hunting <b>your own tier</b>. Luminance purchases still work too, and they shorten the climb right away.</p>
      {data.tiers.some(t => t.augs.mode === 'off') && (
        <p className="text-amber-200">Hunting augs are off right now at {data.tiers.filter(t => t.augs.mode === 'off').map(t => `T${t.tier}`).join(', ')}: there, augs come from luminance only.</p>
      )}
      {modes.has('roll') && (
        <p><b>Kill roll:</b> each kill you make at your tier has a small chance to give +1 to one aug, usually an attack skill (War, Void, Melee, Missile {pct(attackEach)} each; Creature, Item, Life {pct(cilEach)} each). Augs that already reach the next tier are skipped.</p>
      )}
      {modes.has('pool') && (
        <p><b>Aug pool:</b> each kill at your tier adds a little to all seven augs, so they all reach the next tier together.</p>
      )}
      {(modes.has('bands') || modes.has('gems') || data.tiers.some(t => t.augs.mode === 'roll' && t.augs.weeklyBands)) && (
        <p><b>Weekly pace:</b> most tiers pay best on your first kills each week, slower after that, then {a.skillsStopWeekly ? 'stop' : 'stop for Creature, Item and Life (the attack skills keep going slowly from T15)'} until the reset on {a.weekReset.day} at {String(a.weekReset.hour).padStart(2, '0')}:00 {a.weekReset.timeZone}.</p>
      )}
      {a.gemsAsLoot && data.tiers.some(t => t.augs.mode !== 'off') && (
        <p><b>Aug gems:</b> your hunting augs drop as gems in the corpse. They only work for you. Use them, or <Cmd>/usegems</Cmd>, and the confirm box shows the luminance it saved you.</p>
      )}
    </>
  )
}

function augModeText(a: AugTier): string {
  switch (a.mode) {
    case 'roll': return a.weeklyBands ? `Kill roll ${odds(a.rollOdds)}${a.rollOdds2 ? `, then ${odds(a.rollOdds2)}` : ''}` : `Kill roll ${odds(a.rollOdds)}`
    case 'pool': return 'Aug pool'
    case 'bands': return 'Weekly rewards'
    case 'gems': return 'School gems only'
    default: return 'Off'
  }
}

function AugTable({ data }: { data: TierGuideData }) {
  return (
    <>
      <Table
        head={['Tier', 'How augs come', 'Fastest', 'Steady']}
        rows={data.tiers.map(t => {
          const g = t.augs
          const banded = g.mode !== 'off' && g.weeklyBands !== false
          return [
            <b key="t">T{t.tier}</b>,
            augModeText(g) + (g.cilOwnPace ? ' + weekly Creature/Item/Life' : ''),
            banded ? `${weeks(g.fastWeeks)} (${num(g.ceilingKph ?? 0)}/hr)` : '-',
            banded ? `${weeks(g.slowWeeks)} (${num(g.floorKph ?? 0)}/hr)` : '-',
          ]
        })}
      />
      <p className="text-[12px] text-neutral-500">Fastest and steady are for hunting around the clock at that many kills an hour. Most players take longer.</p>
    </>
  )
}

// ---- the journey: five steps, then a hard line, then reference ------------------------------------

const ART = { envoy: 100667446, portalGem: 100668362, augGem: 100686475, coin: 100675573 } as const

const STEPS: { id: string; label: string; art: number }[] = [
  { id: 't11-s1', label: 'Know your numbers', art: ART.augGem },
  { id: 't11-s2', label: 'The envoy', art: ART.envoy },
  { id: 't11-s3', label: 'Through the gem', art: ART.portalGem },
  { id: 't11-s4', label: 'First blood', art: ART.coin },
  { id: 't11-s5', label: 'Deeper in', art: ART.envoy },
]

type Page = 'start' | 0 | 1 | 2 | 3 | 4 | 'loot' | 'tiers' | 'faq'
const NavContext = createContext<(p: Page) => void>(() => {})
const useGo = () => useContext(NavContext)

/** Two bars. The top one is the four sections of the guide. While you are in the walkthrough, a second bar shows its five steps. */
function Stepper({ page, go }: { page: Page; go: (p: Page) => void }) {
  const inJourney = page === 'start' || typeof page === 'number'
  const main = (on: boolean, p: Page, label: string, icon: ReactNode) => (
    <button key={label} type="button" onClick={() => go(p)} aria-current={on ? 'page' : undefined}
      className={`flex items-center gap-2 px-4 py-2 rounded-xl text-[13px] font-black border transition-colors ${on ? 'border-violet-400 bg-violet-500/30 text-white shadow-[0_0_0_1px_rgba(167,139,250,0.3)]' : 'border-neutral-700 bg-neutral-900/70 text-neutral-300 hover:bg-neutral-800'}`}>
      {icon}{label}
    </button>
  )
  const step = (i: number, s: { id: string; label: string; art: number }) => {
    const on = page === i
    const done = typeof page === 'number' && i < page
    return (
      <button key={s.id} type="button" onClick={() => go(i as Page)} aria-current={on ? 'step' : undefined} title={s.label}
        className={`flex items-center gap-2 px-2.5 py-1 rounded-lg text-[12px] font-bold border ${on ? 'border-violet-400 bg-violet-500/25 text-white' : done ? 'border-emerald-500/40 bg-emerald-500/10 text-emerald-200' : 'border-neutral-800 bg-neutral-900/50 text-neutral-400 hover:bg-neutral-800'}`}>
        <img src={`/api/icon/${s.art}`} alt="" className="w-5 h-5" style={{ imageRendering: 'pixelated' }} onError={e => { e.currentTarget.style.display = 'none' }} />
        <span className="hidden lg:inline">{i + 1}. {s.label}</span><span className="lg:hidden text-[11px] font-black">{i + 1}</span>
      </button>
    )
  }
  return (
    <div className="sticky top-0 z-20 -mx-1 px-1 py-2 bg-neutral-950/90 backdrop-blur space-y-2">
      <div className="flex flex-wrap items-center gap-2">
        {main(inJourney, 'start', 'Get started', <Compass className="w-4 h-4" />)}
        {main(page === 'loot', 'loot', 'Loot and drops', <Gem className="w-4 h-4" />)}
        {main(page === 'tiers', 'tiers', 'All tiers', <Layers className="w-4 h-4" />)}
        {main(page === 'faq', 'faq', 'Questions', <HelpCircle className="w-4 h-4" />)}
      </div>
      {inJourney && (
        <div className="flex flex-wrap items-center gap-1.5 pl-1">
          <span className="text-[10px] font-black uppercase tracking-widest text-neutral-500 mr-1">Steps</span>
          {STEPS.map((s, i) => step(i, s))}
        </div>
      )}
    </div>
  )
}

/** Back and Next under each journey page. The last step ends at the reference pages. */
function StepNav({ page, go }: { page: Page; go: (p: Page) => void }) {
  const order: Page[] = ['start', 0, 1, 2, 3, 4]
  const i = order.indexOf(page)
  const prev = i > 0 ? order[i - 1] : null
  const next = i >= 0 && i < order.length - 1 ? order[i + 1] : null
  const btn = 'flex items-center gap-2 px-4 py-2.5 rounded-xl text-[13px] font-bold border'
  return (
    <div className="flex items-center justify-between gap-3 pt-2">
      {prev !== null ? (
        <button type="button" onClick={() => go(prev)} className={`${btn} border-neutral-700 text-neutral-300 hover:bg-neutral-800`}><ArrowLeft className="w-4 h-4" /> Back</button>
      ) : <span />}
      {next !== null ? (
        <button type="button" onClick={() => go(next)} className={`${btn} border-violet-400 bg-violet-500/30 text-white hover:bg-violet-500/40`}>
          {page === 'start' ? 'Begin step 1' : `Next: ${STEPS[next as number].label}`} <ArrowRight className="w-4 h-4" />
        </button>
      ) : (
        <div className="flex gap-2">
          <button type="button" onClick={() => go('loot')} className={`${btn} border-violet-400 bg-violet-500/30 text-white hover:bg-violet-500/40`}>Loot and drops</button>
          <button type="button" onClick={() => go('tiers')} className={`${btn} border-neutral-700 text-neutral-300 hover:bg-neutral-800`}>All tiers</button>
          <button type="button" onClick={() => go('faq')} className={`${btn} border-neutral-700 text-neutral-300 hover:bg-neutral-800`}>Questions</button>
        </div>
      )}
    </div>
  )
}

const augsOf = (t: TierRow) => `${num(t.creature)} Creature, ${num(t.item)} Item and ${num(t.life)} Life`

/** What one kill pays in coins. A rate under one a kill reads as "per 100 kills" with the gap between coins beside it. */
function coinsPerKillText(perKill: number): string {
  if (!(perKill > 0)) return ''
  if (perKill >= 1) return `${num(+perKill.toFixed(1))} per kill`
  return `about ${num(+(perKill * 100).toFixed(1))} per 100 kills (one every ${num(Math.round(1 / perKill))} kills)`
}

function Do({ children }: { children: ReactNode }) {
  return (
    <div className="flex gap-3 items-start bg-violet-500/10 border border-violet-500/30 rounded-xl px-4 py-3">
      <span className="text-[10px] font-black uppercase tracking-widest text-violet-300 pt-1 shrink-0 w-14">Do this</span>
      <div className="text-[14px] text-neutral-100">{children}</div>
    </div>
  )
}

function Worked({ children }: { children: ReactNode }) {
  return (
    <div className="flex gap-3 items-start bg-emerald-500/10 border border-emerald-500/30 rounded-xl px-4 py-3">
      <span className="text-[10px] font-black uppercase tracking-widest text-emerald-300 pt-1 shrink-0 w-14">It worked</span>
      <div className="text-[14px] text-neutral-100">{children}</div>
    </div>
  )
}

function Warning({ children }: { children: ReactNode }) {
  return (
    <div className="flex gap-3 items-start bg-rose-500/10 border-2 border-rose-500/60 rounded-xl px-4 py-3">
      <AlertTriangle className="w-5 h-5 text-rose-300 shrink-0 mt-0.5" />
      <div className="text-[14px] text-rose-100"><b>Warning.</b> {children}</div>
    </div>
  )
}

/** In-game art, drawn by the server from the client's own icon files. Art ids only; no numbers on this page come from here. */

function GameIcon({ id, label, size = 44 }: { id: number; label: string; size?: number }) {
  const [ok, setOk] = useState(true)
  if (!ok) return null
  return (
    <div className="flex flex-col items-center gap-1 w-[72px]" title={label}>
      <div className="rounded-lg bg-neutral-950/70 border border-neutral-700 shadow-inner p-1.5">
        <img src={`/api/icon/${id}`} alt="" width={size} height={size} style={{ width: size, height: size, imageRendering: 'pixelated' }} onError={() => setOk(false)} />
      </div>
      <span className="text-[10px] leading-tight text-center text-neutral-400">{label}</span>
    </div>
  )
}

/** One chapter of the story: a scene line in the story's voice, what to do, and what is in your pack at this point. */
function Section({ id, step, title, story, pack, children }: { id: string; step: number; title: string; story: string; pack?: { id: number; label: string }[]; children: ReactNode }) {
  return (
    <section id={id} className="space-y-3 scroll-mt-16">
      <div className="rounded-2xl border border-violet-500/30 bg-gradient-to-br from-violet-950/60 via-neutral-900/80 to-amber-950/30 p-5 flex items-start gap-4">
        <div className="shrink-0 w-14 h-14 rounded-2xl bg-violet-500/20 border border-violet-400/50 flex items-center justify-center text-2xl font-black text-white">{step}</div>
        <div className="space-y-1">
          <div className="text-[10px] font-black uppercase tracking-[0.2em] text-violet-300">Chapter {step}</div>
          <h2 className="text-xl font-black text-white">{title}</h2>
          <p className="text-[14px] italic text-neutral-300 leading-relaxed">{story}</p>
        </div>
      </div>
      <div className="bg-neutral-900/70 border border-neutral-800 rounded-2xl p-5 space-y-3 text-[14px] text-neutral-300 leading-relaxed">{children}</div>
      {pack && pack.length > 0 && (
        <div className="flex items-center gap-4 rounded-2xl border border-neutral-800 bg-neutral-900/50 px-5 py-3">
          <span className="text-[10px] font-black uppercase tracking-widest text-neutral-500 shrink-0">In your pack</span>
          <div className="flex flex-wrap gap-3">{pack.map(p => <GameIcon key={p.label} id={p.id} label={p.label} />)}</div>
        </div>
      )}
    </section>
  )
}

/** Title, one promise, the quick start for people who know, the four words, and the progress rail. */
function StartHere({ data }: { data: TierGuideData }) {
  const go = useGo()
  const t1 = data.tiers[0]
  const firstEnl = data.tiers.find(t => t.enlightenment > 0)
  return (
    <>
      <div className="bg-neutral-900/70 border border-neutral-800 rounded-2xl p-5 space-y-3">
        <div className="text-[10px] font-black uppercase tracking-[0.2em] text-amber-300">The story so far</div>
        <h2 className="text-2xl font-black text-white">A beach town, a stranger with a gem, and a harder copy of the world.</h2>
        <p className="text-[14px] italic text-neutral-300 leading-relaxed">You have outgrown everything the world offers. Somewhere on the east coast a watch envoy keeps a gate to something tougher, and richer. This is how you get through it, in five short chapters.</p>
        <div className="flex flex-wrap items-center gap-3 pt-1">
          <GameIcon id={ART.augGem} label="Your augs" /><span className="text-neutral-600">&rarr;</span>
          <GameIcon id={ART.envoy} label="The envoy" /><span className="text-neutral-600">&rarr;</span>
          <GameIcon id={ART.portalGem} label="The gem" /><span className="text-neutral-600">&rarr;</span>
          <GameIcon id={ART.coin} label="The reward" />
        </div>
        <p className="text-[13px] text-neutral-400">Every number here is read from the server right now. Use the bar above to jump around, or press Begin.</p>
        {t1 && (
          <details className="group border border-neutral-800 rounded-xl">
            <summary className="cursor-pointer list-none px-4 py-2.5 text-[13px] font-bold text-violet-300 flex items-center justify-between">
              Already know T{data.firstTier}+? Quick start
              <ChevronDown className="w-4 h-4 transition-transform group-open:rotate-180" />
            </summary>
            <p className="px-4 pb-3 text-[13px] text-neutral-300 leading-relaxed">
              You need {augsOf(t1)} augs (<Cmd>/aug</Cmd>). Talk to Watch Envoy Sen Arau in Tou-Tou, about 30.5 S, 94.7 E, by the fountain. Use the portal gem.
              {data.features.hitGate ? ' Short on any aug for a tier means every attack misses there.' : ''} The next envoy stands inside the tier below it.
              {firstEnl ? <> Enlightenment is asked from T{firstEnl.tier}.</> : null} <button type="button" className="underline text-violet-300" onClick={() => go('tiers')}>All tiers</button>.
            </p>
          </details>
        )}
      </div>

      <div className="bg-neutral-900/70 border border-neutral-800 rounded-2xl p-5 space-y-2">
        <h2 className="text-[11px] font-black uppercase tracking-widest text-violet-300">Words you need</h2>
        <ul className="space-y-1.5 text-[13px] text-neutral-300">
          <li><b className="text-white">Aug:</b> a permanent upgrade to your character. You raise them with luminance and by hunting.</li>
          <li><b className="text-white">Creature, Item and Life augs:</b> the three kinds that T{data.firstTier}+ counts. Type <Cmd>/aug</Cmd> in game to see how many of each you have.</li>
          <li><b className="text-white">Tier (T{data.firstTier}, T{data.firstTier + 1}...):</b> a difficulty level of hunting area. A higher number means tougher monsters and better pay.</li>
          {firstEnl && <li><b className="text-white">Enlightenment:</b> a separate number on your character. It only matters from T{firstEnl.tier}, so ignore it until then.</li>}
        </ul>
      </div>
    </>
  )
}

/** The one picture: each tier is the same Tou-Tou map; a portal gem moves you down one, and the next envoy is inside it. */
function Ladder({ data }: { data: TierGuideData }) {
  const [a, b] = [data.tiers[0], data.tiers[1]]
  if (!a) return null
  const box = (x: number, label: string, sub: string, shade: number, dim = false) => (
    <g key={x} opacity={dim ? 0.45 : 1}>
      <rect x={x} y={20} width={150} height={92} rx={12} fill={`rgba(139,92,246,${shade})`} stroke="rgb(139,92,246)" strokeOpacity={0.5} />
      <path d={`M${x + 30} 82 q18 -34 40 -14 q22 -26 48 6 q-4 14 -28 14 h-50 z`} fill="rgba(255,255,255,0.14)" />
      <text x={x + 75} y={42} textAnchor="middle" fill="#fff" fontSize="13" fontWeight="800">{label}</text>
      <circle cx={x + 118} cy={62} r={5} fill="rgb(251,191,36)" />
      <text x={x + 75} y={104} textAnchor="middle" fill="rgb(212,212,212)" fontSize="10">{sub}</text>
    </g>
  )
  const arrow = (x: number, text: string) => (
    <g key={x}>
      <line x1={x} y1={66} x2={x + 56} y2={66} stroke="rgb(167,139,250)" strokeWidth={2} />
      <path d={`M${x + 56} 66 l-8 -5 v10 z`} fill="rgb(167,139,250)" />
      <text x={x + 28} y={56} textAnchor="middle" fill="rgb(196,181,253)" fontSize="9" fontWeight="700">portal gem</text>
      <text x={x + 28} y={86} textAnchor="middle" fill="rgb(163,163,163)" fontSize="9">{text}</text>
    </g>
  )
  return (
    <div className="bg-neutral-900/70 border border-neutral-800 rounded-2xl p-4 space-y-2">
      <svg viewBox="0 0 680 130" className="w-full h-auto" role="img"
        aria-label="Each tier is the same Tou-Tou map. A portal gem from the envoy takes you into the next tier, and the envoy after that stands inside it.">
        {box(4, 'Tou-Tou town', `envoy for T${a.tier}`, 0.12)}
        {arrow(160, `${num(a.creature)} / ${num(a.item)} / ${num(a.life)}`)}
        {box(224, `T${a.tier} zone`, b ? `envoy for T${b.tier} (inside)` : 'harder copy', 0.22)}
        {b ? arrow(380, `${num(b.creature)} / ${num(b.item)} / ${num(b.life)}`) : null}
        {b ? box(444, `T${b.tier} zone`, 'envoy for the next tier', 0.32) : null}
      </svg>
      <p className="text-[12px] text-neutral-400">Each tier is the same map as Tou-Tou, a harder copy. Gold dot: the envoy. Under each arrow: the Creature / Item / Life augs that portal gem asks for.</p>
    </div>
  )
}

/** Step 1: look up your numbers. The checker lives here, folded away, so it is met when someone knows what to type. */
function StepOne({ data, checker }: { data: TierGuideData; checker: ReactNode }) {
  const t1 = data.tiers[0]
  if (!t1) return null
  return (
    <Section id="t11-s1" step={1} title="Know your numbers" story="Before you set out, you take stock of yourself. The gate ahead does not care about your level, only about three numbers.">
      <p>T{t1.tier} does not ask for a level. It asks for {t1.enlightenment > 0 ? 'four numbers' : 'three numbers'}.</p>
      <Do>Type <Cmd>/aug</Cmd> in game. It prints <b>Creature</b>, <b>Item</b> and <b>Life</b>. Compare them with these:</Do>
      <Table head={['Tier', 'Creature', 'Item', 'Life', ...(t1.enlightenment > 0 ? ['Enlightenment'] : [])]}
        rows={[[<b key="t">T{t1.tier}</b>, num(t1.creature), num(t1.item), num(t1.life), ...(t1.enlightenment > 0 ? [num(t1.enlightenment)] : [])]]} />
      <Worked>All three of your numbers are at or above these. Short on one? Raise that one first, then come back.</Worked>
      <details className="group border border-neutral-800 rounded-xl">
        <summary className="cursor-pointer list-none px-4 py-2.5 text-[13px] font-bold text-violet-300 flex items-center justify-between">
          Check for me
          <ChevronDown className="w-4 h-4 transition-transform group-open:rotate-180" />
        </summary>
        <div className="p-3">{checker}</div>
      </details>
    </Section>
  )
}

/** Step 2: find the envoy, with the place to look. No route is given: none is confirmed. */
function StepTwo({ data }: { data: TierGuideData }) {
  const t1 = data.tiers[0]
  if (!t1) return null
  return (
    <Section id="t11-s2" step={2} title="The envoy on the beach" story="Far down the east coast, in a quiet beach town, a watch envoy waits by the fountain. He is the only one who can open the way." pack={[{ id: ART.envoy, label: 'Watch Envoy' }]}>
      <Do>Go to Tou-Tou and talk to <b>Watch Envoy Sen Arau</b>. You get there the normal way, through the Town Network portal.</Do>
      <div className="grid sm:grid-cols-2 gap-3">
        <div className="bg-neutral-950/50 border border-neutral-800 rounded-xl p-4 space-y-1 text-[13px]">
          <div className="flex items-center gap-2 text-[11px] font-black uppercase tracking-widest text-amber-300"><MapPin className="w-4 h-4" /> Where to look</div>
          <div><b className="text-white">Town:</b> Tou-Tou, the beach town on the east coast</div>
          <div><b className="text-white">Coordinates:</b> about 30.5 S, 94.7 E</div>
          <div><b className="text-white">Look for:</b> the town fountain and pool. The envoy stands a few steps away.</div>
          <div className="text-neutral-400">Also close by: a Leather Crafter, Royal Guards, and a Portal to Town Network.</div>
        </div>
        <Ladder data={data} />
      </div>
      <Worked>The envoy hands you a <b>portal gem</b>. If you are short, the envoy names the aug you still need. There is no fee.</Worked>
    </Section>
  )
}

/** Step 3: use the gem. The warning sits here, before the first fight. */
function StepThree({ data }: { data: TierGuideData }) {
  const t1 = data.tiers[0]
  if (!t1) return null
  return (
    <Section id="t11-s3" step={3} title="Through the gem" story="The envoy presses a glowing gem into your hand. The world around you folds, and the same beach looks suddenly hostile." pack={[{ id: ART.portalGem, label: 'Portal gem' }]}>
      {!t1.hasZone && (
        <p className="text-amber-200">The T{t1.tier} hunting zone is not open yet, so a portal gem has nowhere to take you. Check back here when it opens.</p>
      )}
      <p>A portal gem takes you into a tier's hunting area. Only the envoy gives them: they never drop from monsters, and nobody else can use yours. Lost yours? Talk to the envoy again.</p>
      {t1.hasZone && <Do>Open your pack and use the portal gem.</Do>}
      {t1.hasZone && <Worked>You are standing on the Tou-Tou beach again, but the monsters are much tougher. This is the T{t1.tier} zone: the same map, a harder copy.</Worked>}
      {data.features.hitGate && (
        <Warning>If even one of your three aug numbers is too low for a tier, every attack you make there misses. The game tells you which aug is short. Leave, raise it, and come back.</Warning>
      )}
    </Section>
  )
}

/** Step 4: the first kills and what one pays. Anything at 0 or off is left out. */
function StepFour({ data }: { data: TierGuideData }) {
  const pc = data.prestigeCoins
  const f = pc.falloff
  const t1 = data.tiers[0]
  const lum = t1?.killLum
  const lumParts = lum ? ([['regular', 'regular'], ['leader', 'leader'], ['boss', 'boss']] as const).filter(([k]) => (lum[k] ?? 0) > 0) : []
  return (
    <Section id="t11-s4" step={4} title="First blood" story="The creatures here are tougher, but your augs hold. You cut one down and kneel at the corpse." pack={[{ id: ART.coin, label: 'Prestige Coin' }, { id: ART.augGem, label: 'Aug gem' }]}>
      <Do>Kill a regular monster and open the corpse.</Do>
      <Worked>Your attacks hit and the monster goes down.</Worked>
      {t1 && (t1.coinsPerKill > 0 || lumParts.length > 0) && (
        <div className="bg-neutral-950/50 border border-neutral-800 rounded-xl p-4 space-y-1.5 text-[13px]">
          <div className="text-[11px] font-black uppercase tracking-widest text-violet-300">Each T{t1.tier} kill pays</div>
          {t1.coinsPerKill > 0 && <div><b className="text-white">Prestige Coins:</b> {coinsPerKillText(t1.coinsPerKill)}{f.on ? <>. After {num(f.start)} kills in one coin hour ({num(pc.coinHourMinutes)} minutes from your first coin kill) the pay slows down.</> : null}</div>}
          {lumParts.length > 0 && <div><b className="text-white">Luminance:</b> {lumParts.map(([k, n]) => `${num(lum![k] as number)} for a ${n}`).join(', ')}. These are the tier's standard numbers; a zone or a single monster can differ. In a group it is shared by damage done.</div>}
          <div className="text-neutral-400">Coins go to the top damager; a pet's kill pays its owner. Each tier up pays {pct(pc.tierStep - 1)} more coins.</div>
        </div>
      )}
      {data.augs.gemsAsLoot && t1 && t1.augs.mode !== 'off' && (
        <p><b>Aug gems:</b> sometimes the corpse holds an aug gem. Use it to gain 1 aug, or type <Cmd>/usegems</Cmd> to use every aug gem you carry. It goes to whoever did the most damage, and only that player can use it. It has nothing to do with portal gems.</p>
      )}
    </Section>
  )
}

/** Step 5: climbing. Only T11 and T12 are named here; the full table is in the reference. */
function StepFive({ data }: { data: TierGuideData }) {
  const go = useGo()
  const t2 = data.tiers[1]
  const firstEnl = data.tiers.find(t => t.enlightenment > 0)
  return (
    <Section id="t11-s5" step={5} title="Deeper in" story="You are not the same hunter who walked in. Somewhere inside this zone, another envoy waits with the next gem." pack={[{ id: ART.envoy, label: 'Next envoy' }, { id: ART.portalGem, label: 'Next portal gem' }]}>
      {t2 && (
        <>
          <Do>{data.tiers[0]?.augs.mode === 'off' ? <>Buy augs with luminance</> : <>Keep hunting T{data.firstTier}</>} until <Cmd>/aug</Cmd> shows {augsOf(t2)}. Then find the next envoy: same name, but this one stands inside the T{data.firstTier} zone, not in town.</Do>
          <Worked>You receive a T{t2.tier} portal gem.</Worked>
        </>
      )}
      <p>
        Hunt your own tier{data.features.tierDip ? <>: each tier below your own pays {pct(data.tierDip.step)} less{data.tierDip.floor > 0 ? <> (down to {pct(data.tierDip.floor)})</> : null}</> : null}. Hunting augs only come from your own tier.
        {data.features.t10Dip ? <> Thaelaryn Island (T10) pays T{data.firstTier}+ characters less kill XP and luminance: {data.t10Dip.table.filter(r => r.tier <= Math.max(data.firstTier, data.t10Dip.maxTier)).map(r => `T${r.tier} keeps ${pct(r.keep)}`).join(', ')}.</> : null}
      </p>
      {firstEnl && (
        <p>
          From T{firstEnl.tier} the envoy also checks Enlightenment ({num(firstEnl.enlightenment)} to start). It also sets what you are paid: your pay tier is the highest tier where you have both the augs and its Enlightenment,
          and coins, kill tasks, bounties, hunting augs and rares all use that pay tier. So you can be fighting in one tier and paid as a lower one. Pay is also limited to the highest tier whose hunting zone is open.
        </p>
      )}
      {data.features.enlightenmentGateFee && data.enlightenmentGates.length > 0 && (
        <p>Enlightenment {data.enlightenmentGates.map(g => num(g.enlightenment)).join(' and ')} each have a gate. You can pass one by paying a fee (see the questions below).</p>
      )}
      <button type="button" onClick={() => go('tiers')} className="text-[13px] font-bold text-violet-300 underline">Show all tiers</button>
    </Section>
  )
}

/** Every tier, folded away. Kill luminance and coins are per tier here. */
function AllTiers({ data }: { data: TierGuideData }) {
  const lumCols = (['regular', 'leader', 'boss'] as const).filter(k => data.tiers.some(t => (t.killLum?.[k] ?? 0) > 0))
  const lumNames = { regular: 'Luminance (regular)', leader: 'Luminance (leader)', boss: 'Luminance (boss)' }
  return (
    <div className="bg-neutral-900/50 border border-neutral-800 rounded-2xl">
      <h2 className="px-5 pt-4 text-lg font-black text-white">All tiers</h2>
      <div className="px-5 py-4 space-y-3">
        <TierTable data={data} />
        <Table head={['Zone tier', 'Coins', ...lumCols.map(k => lumNames[k])]}
          rows={data.tiers.filter(t => t.coinsPerKill > 0 || lumCols.some(k => (t.killLum?.[k] ?? 0) > 0)).map(t => [
            <b key="t">T{t.tier}</b>, t.coinsPerKill > 0 ? coinsPerKillText(t.coinsPerKill) : '-',
            ...lumCols.map(k => ((t.killLum?.[k] ?? 0) > 0 ? num(t.killLum![k] as number) : '-'))])} />
      </div>
    </div>
  )
}
