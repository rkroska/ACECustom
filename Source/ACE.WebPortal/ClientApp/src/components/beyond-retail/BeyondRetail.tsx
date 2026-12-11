import { KeyboardEvent as ReactKeyboardEvent, ReactNode, useEffect, useMemo, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { AlertTriangle, ArrowRight, ChevronRight, Compass, MessageCircle, Rocket, Search, Sparkles, Terminal, X } from 'lucide-react'
import { cn } from '../../utils/cn'
import { useBeyondRetail, BeyondRetailData } from './beyondRetailApi'
import { CATEGORIES, CategoryId, LOOPS, STAGES, StageId, SYSTEMS, SystemCard, featureOn } from './systems'
import { FEATURED, SCREENSHOT_DIR, SERVER_LINKS } from './links'

/**
 * Public showcase of what this server adds to retail Asheron's Call (#/beyond-retail): a player journey from day
 * one to the new tiers, a searchable atlas of every system with a retail-vs-here flip, the loops that tie the
 * systems together, and a few live headline numbers. Words live in systems.ts, numbers come from /api/beyond-retail.
 */

// Full class strings per colour so Tailwind keeps them.
const TONE: Record<string, { chip: string; chipOn: string; ring: string; text: string; dot: string; glow: string }> = {
  violet: { chip: 'border-violet-500/30 text-violet-300', chipOn: 'bg-violet-600 border-violet-500 text-white', ring: 'hover:border-violet-500/50', text: 'text-violet-300', dot: 'bg-violet-400', glow: 'from-violet-500/25' },
  amber: { chip: 'border-amber-500/30 text-amber-300', chipOn: 'bg-amber-600 border-amber-500 text-white', ring: 'hover:border-amber-500/50', text: 'text-amber-300', dot: 'bg-amber-400', glow: 'from-amber-500/25' },
  rose: { chip: 'border-rose-500/30 text-rose-300', chipOn: 'bg-rose-600 border-rose-500 text-white', ring: 'hover:border-rose-500/50', text: 'text-rose-300', dot: 'bg-rose-400', glow: 'from-rose-500/25' },
  emerald: { chip: 'border-emerald-500/30 text-emerald-300', chipOn: 'bg-emerald-600 border-emerald-500 text-white', ring: 'hover:border-emerald-500/50', text: 'text-emerald-300', dot: 'bg-emerald-400', glow: 'from-emerald-500/25' },
  sky: { chip: 'border-sky-500/30 text-sky-300', chipOn: 'bg-sky-600 border-sky-500 text-white', ring: 'hover:border-sky-500/50', text: 'text-sky-300', dot: 'bg-sky-400', glow: 'from-sky-500/25' },
  orange: { chip: 'border-orange-500/30 text-orange-300', chipOn: 'bg-orange-600 border-orange-500 text-white', ring: 'hover:border-orange-500/50', text: 'text-orange-300', dot: 'bg-orange-400', glow: 'from-orange-500/25' },
  teal: { chip: 'border-teal-500/30 text-teal-300', chipOn: 'bg-teal-600 border-teal-500 text-white', ring: 'hover:border-teal-500/50', text: 'text-teal-300', dot: 'bg-teal-400', glow: 'from-teal-500/25' },
}
const toneOf = (c: CategoryId) => TONE[CATEGORIES.find(x => x.id === c)?.color ?? 'violet']
const categoryLabel = (c: CategoryId) => CATEGORIES.find(x => x.id === c)?.label ?? c

const fmt = (n: number) => n.toLocaleString('en-US')
const pct = (x: number) => `${+(x * 100).toFixed(2)}%`

export default function BeyondRetail() {
  const { data, error } = useBeyondRetail()
  const [open, setOpen] = useState<string | null>(null)
  const atlasRef = useRef<HTMLDivElement>(null)

  // A system shows unless its live switch says it is off (while loading, or if the switches could not be read, everything
  // shows and the error notice says so). A card covering several switches adjusts its text to the ones that are on.
  const systems = useMemo(
    () => SYSTEMS
      .filter(s => !s.hidden && (!data || featureOn(s.feature, data)))
      .map(s => (data && s.live ? { ...s, ...s.live(data) } : s)),
    [data]
  )
  const byId = useMemo(() => new Map(systems.map(s => [s.id, s])), [systems])
  const opened = open ? byId.get(open) ?? null : null

  return (
    <div className="absolute inset-0 bg-neutral-950 text-neutral-200 overflow-y-auto overflow-x-hidden font-sans selection:bg-violet-500/30">
      <div className="absolute top-[-10%] left-[-10%] w-[50%] h-[50%] rounded-full bg-violet-500/10 blur-[120px] pointer-events-none" />
      <div className="absolute top-[40%] right-[-10%] w-[45%] h-[45%] rounded-full bg-amber-500/5 blur-[120px] pointer-events-none" />

      <div className="max-w-6xl mx-auto px-4 md:px-8 py-8 md:py-12 space-y-16 relative z-10">
        <Hero data={data} onExplore={() => atlasRef.current?.scrollIntoView({ behavior: 'smooth' })} />

        {error && (
          <div className="flex items-center gap-2 text-sm text-amber-300 bg-amber-500/10 border border-amber-500/30 rounded-xl px-4 py-3">
            <AlertTriangle className="w-4 h-4 shrink-0" />
            Live numbers could not be loaded ({error}). Below is every system without its figures; a few may be switched off on the server right now.
          </div>
        )}

        <Journey systems={systems} onOpen={setOpen} />
        <Loops byId={byId} onOpen={setOpen} />
        <div ref={atlasRef} className="scroll-mt-6">
          <Atlas systems={systems} data={data} onOpen={setOpen} />
        </div>
        <Featured data={data} />
        <CallToAction />
      </div>

      {opened && <Detail system={opened} data={data} byId={byId} onOpen={setOpen} onClose={() => setOpen(null)} />}
    </div>
  )
}

// ---- hero -----------------------------------------------------------------------------------------

function Hero({ data, onExplore }: { data: BeyondRetailData | null; onExplore: () => void }) {
  const stats: { value: string; label: string }[] = [
    { value: `${SERVER_LINKS.enlightenmentCap}`, label: 'enlightenments, and the cap keeps rising' },
  ]
  if (data) {
    stats.push({ value: `T${data.numbers.tierMin}-T${data.numbers.tierMax}`, label: 'new tiers past retail' })
    if (data.content) {
      stats.push({ value: `${fmt(roundDown(data.content.creatures))}+`, label: 'new creatures and NPCs' })
      stats.push({ value: `${fmt(roundDown(data.content.quests))}+`, label: 'new quests and milestones' })
    }
    stats.push({ value: `+${pct(data.numbers.questBonusXpPerQuest)}`, label: 'XP for every quest, account-wide' })
  }

  return (
    <header className="space-y-8">
      <div className="grid lg:grid-cols-[1fr_auto] gap-10 items-center">
      <div className="space-y-4 max-w-3xl">
        <div className="inline-flex items-center gap-2 text-[11px] font-black uppercase tracking-[0.2em] text-violet-300 bg-violet-500/10 border border-violet-500/30 rounded-full px-3 py-1">
          <Sparkles className="w-3.5 h-3.5" /> Asheron's Call, continued
        </div>
        <h1 className="text-4xl md:text-6xl font-extrabold tracking-tight text-white leading-[1.05]">
          The Dereth you remember.<br />
          <span className="bg-gradient-to-r from-violet-400 via-rose-300 to-amber-300 bg-clip-text text-transparent">And everything that came after.</span>
        </h1>
        <p className="text-base md:text-lg text-neutral-300 leading-relaxed">
          Asheron's Call is the fantasy MMORPG that launched in 1999. Its official servers, "retail", closed in 2017.
          {' '}{SERVER_LINKS.serverName} keeps every retail quest, dungeon and skill, then keeps going: enlightenment far past retail,
          new tiers past retail's top, an account-wide bank, pets you capture and breed, a dressing room, live events and a lot
          more. Here is what is new, in the order you will run into it.
        </p>
        <div className="flex flex-wrap gap-3 pt-2">
          <button onClick={onExplore} className="inline-flex items-center gap-2 px-5 py-2.5 rounded-xl bg-violet-600 hover:bg-violet-500 text-white text-sm font-black shadow-lg shadow-violet-600/20 cursor-pointer">
            <Compass className="w-4 h-4" /> Explore every system
          </button>
          <CtaButton href={SERVER_LINKS.howToConnectUrl} icon={<Rocket className="w-4 h-4" />} label="How to play" subtle />
          <CtaButton href={SERVER_LINKS.discordUrl} icon={<MessageCircle className="w-4 h-4" />} label="Join the Discord" subtle />
          <Link to="/patch-notes" className="inline-flex items-center gap-1.5 px-3 py-2.5 text-sm font-black text-neutral-400 hover:text-white">
            Latest patch notes <ArrowRight className="w-4 h-4" />
          </Link>
        </div>
      </div>
      <IconMosaic />
      </div>
      <Shot file="hero.jpg" alt={`${SERVER_LINKS.serverName} in game`} className="w-full max-h-[420px] object-cover rounded-3xl border border-neutral-800" />

      <div className="grid grid-cols-2 md:grid-cols-5 gap-3">
        {stats.map(s => (
          <div key={s.label} className="bg-neutral-900/70 border border-neutral-800 rounded-2xl px-4 py-4">
            <div className="text-2xl md:text-3xl font-black text-white tracking-tight">{s.value}</div>
            <div className="text-[11px] text-neutral-400 font-semibold mt-1 leading-snug">{s.label}</div>
          </div>
        ))}
      </div>
      <Glossary />
    </header>
  )
}

/** 2,254 -> 2,250 and 743 -> 740: "N+" claims never overstate. */
function roundDown(n: number) {
  const step = n >= 1000 ? 50 : n >= 100 ? 10 : 1
  return Math.floor(n / step) * step
}

// ---- journey --------------------------------------------------------------------------------------

function Journey({ systems, onOpen }: { systems: SystemCard[]; onOpen: (id: string) => void }) {
  const [stage, setStage] = useState<StageId>('start')
  const index = STAGES.findIndex(s => s.id === stage)
  const current = STAGES[index]
  const here = systems.filter(s => s.stage === stage)

  return (
    <section className="space-y-6">
      <SectionTitle kicker="Your path" title="From day one to the new tiers" lead="Pick a stop to see what is new at that point." />

      <div className="relative">
        <div className="absolute left-0 right-0 top-5 h-0.5 bg-neutral-800 hidden md:block" />
        <div
          className="absolute left-0 top-5 h-0.5 bg-gradient-to-r from-violet-500 to-amber-400 hidden md:block transition-all duration-500"
          style={{ width: `${(index / (STAGES.length - 1)) * 100}%` }}
        />
        <ol className="relative grid grid-cols-1 md:grid-cols-5 gap-2 md:gap-4">
          {STAGES.map((s, i) => {
            const active = s.id === stage
            const passed = i <= index
            return (
              <li key={s.id}>
                <button onClick={() => setStage(s.id)} className="group w-full flex md:flex-col items-center md:items-start gap-3 text-left cursor-pointer">
                  <span className={cn(
                    'w-10 h-10 shrink-0 rounded-full border-2 flex items-center justify-center text-sm font-black transition-all',
                    active ? 'bg-violet-600 border-violet-400 text-white scale-110 shadow-lg shadow-violet-600/30'
                      : passed ? 'bg-neutral-900 border-violet-500/60 text-violet-300'
                        : 'bg-neutral-900 border-neutral-700 text-neutral-500 group-hover:border-neutral-500'
                  )}>{i + 1}</span>
                  <span>
                    <span className={cn('block text-sm font-black', active ? 'text-white' : 'text-neutral-300 group-hover:text-white')}>{s.label}</span>
                    <span className="block text-[11px] font-semibold text-neutral-500">{s.levels}</span>
                  </span>
                </button>
              </li>
            )
          })}
        </ol>
      </div>

      <div className="bg-neutral-900/70 backdrop-blur-md border border-neutral-800 rounded-2xl p-5 md:p-6 grid md:grid-cols-[1fr_1.4fr] gap-6">
        <div className="space-y-3">
          <div className="text-[11px] font-black uppercase tracking-[0.2em] text-violet-300">Stop {index + 1} - {current.levels}</div>
          <h3 className="text-2xl font-black text-white">{current.label}</h3>
          <p className="text-sm text-neutral-300 leading-relaxed">{current.blurb}</p>
          <div className="flex gap-2 pt-1">
            {index > 0 && <button onClick={() => setStage(STAGES[index - 1].id)} className="text-xs font-black text-neutral-400 hover:text-white cursor-pointer">Back</button>}
            {index < STAGES.length - 1 && (
              <button onClick={() => setStage(STAGES[index + 1].id)} className="inline-flex items-center gap-1 text-xs font-black text-violet-300 hover:text-white cursor-pointer">
                Next: {STAGES[index + 1].label} <ArrowRight className="w-3.5 h-3.5" />
              </button>
            )}
          </div>
        </div>
        <div className="grid sm:grid-cols-2 gap-2 content-start">
          {here.map(s => (
            <button key={s.id} onClick={() => onOpen(s.id)} className={cn('text-left bg-neutral-950/60 border border-neutral-800 rounded-xl px-4 py-3 transition-colors cursor-pointer group', toneOf(s.category).ring)}>
              <div className="flex items-center gap-2">
                <GameIcon id={s.icon} size={28} />
                <span className="text-sm font-black text-white">{s.name}</span>
                <ChevronRight className="w-4 h-4 ml-auto text-neutral-600 group-hover:text-neutral-300" />
              </div>
              <div className="text-[12px] text-neutral-400 leading-snug mt-1">{s.pitch}</div>
            </button>
          ))}
        </div>
      </div>
    </section>
  )
}

// ---- loops ----------------------------------------------------------------------------------------

function Loops({ byId, onOpen }: { byId: Map<string, SystemCard>; onOpen: (id: string) => void }) {
  const loops = LOOPS.map(l => ({ ...l, steps: l.steps.map(id => byId.get(id)).filter((s): s is SystemCard => !!s) }))
    .filter(l => l.steps.length >= 2)

  return (
    <section className="space-y-6">
      <SectionTitle kicker="How it fits together" title="Everything feeds something else" lead="Nothing here is a side system you can ignore. Each one moves the others along." />
      <div className="bg-neutral-900/70 border border-neutral-800 rounded-2xl divide-y divide-neutral-800">
        {loops.map(l => (
          <div key={l.title} className="p-4 md:px-5 flex flex-col md:flex-row md:items-center gap-3">
            <div className="text-[11px] font-black uppercase tracking-[0.2em] text-neutral-400 md:w-44 shrink-0">{l.title}</div>
            <div className="flex flex-wrap items-center gap-1.5">
              {l.steps.map((s, i) => (
                <span key={s.id} className="inline-flex items-center gap-1.5">
                  {i > 0 && <ArrowRight className="w-3.5 h-3.5 text-neutral-600" />}
                  <button onClick={() => onOpen(s.id)} className={cn('inline-flex items-center gap-1.5 pl-1 pr-2.5 py-1 rounded-lg border bg-neutral-950/60 text-xs font-black cursor-pointer hover:bg-neutral-800', toneOf(s.category).chip)}>
                    <GameIcon id={s.icon} size={20} /> {s.name}
                  </button>
                </span>
              ))}
            </div>
          </div>
        ))}
      </div>
    </section>
  )
}

// ---- atlas ----------------------------------------------------------------------------------------

function Atlas({ systems, data, onOpen }: { systems: SystemCard[]; data: BeyondRetailData | null; onOpen: (id: string) => void }) {
  const [query, setQuery] = useState('')
  const [retailView, setRetailView] = useState(false)

  const q = query.trim().toLowerCase()
  const matches = (s: SystemCard) => !q || [s.name, s.pitch, s.here, s.retail, ...(s.commands ?? [])].some(t => t.toLowerCase().includes(q))
  const groups = CATEGORIES
    .map(c => ({ category: c, items: systems.filter(s => s.category === c.id && matches(s)) }))
    .filter(g => g.items.length > 0)

  return (
    <section className="space-y-6">
      <SectionTitle kicker="The atlas" title={`Every system, in ${CATEGORIES.length} groups`} lead="Open any system for the full story. Flip the switch to see what retail had instead." />

      <div className="flex flex-wrap items-center gap-3">
        <div className="relative flex-1 min-w-[220px]">
          <Search className="w-4 h-4 absolute left-3 top-1/2 -translate-y-1/2 text-neutral-500" />
          <input
            value={query}
            onChange={e => setQuery(e.target.value)}
            placeholder="Search: bank, pets, /enlighten ..."
            aria-label="Search systems"
            className="w-full bg-neutral-900 border border-neutral-800 rounded-xl pl-9 pr-3 py-2 text-sm text-neutral-100 placeholder:text-neutral-600 focus:outline-none focus:border-violet-500/60"
          />
        </div>
        <div className="flex items-center bg-neutral-900 border border-neutral-800 rounded-xl p-1 text-xs font-black">
          <span className="px-2 text-neutral-500">Compare with</span>
          <button onClick={() => setRetailView(true)} aria-pressed={retailView} className={cn('px-3 py-1.5 rounded-lg cursor-pointer', retailView ? 'bg-neutral-700 text-white' : 'text-neutral-400 hover:text-neutral-200')}>In retail</button>
          <button onClick={() => setRetailView(false)} aria-pressed={!retailView} className={cn('px-3 py-1.5 rounded-lg cursor-pointer', !retailView ? 'bg-violet-600 text-white' : 'text-neutral-400 hover:text-neutral-200')}>Here</button>
        </div>
      </div>

      {groups.length === 0 ? (
        <div className="text-sm text-neutral-500 py-10 text-center">Nothing matches "{query}".</div>
      ) : (
        <div className="columns-1 md:columns-2 lg:columns-3 gap-4 [&>*]:mb-4 [&>*]:break-inside-avoid">
          {groups.map(g => <CategoryTile key={g.category.id} category={g.category} items={g.items} data={data} retailView={retailView} onOpen={onOpen} />)}
        </div>
      )}
    </section>
  )
}

function CategoryTile({ category: c, items, data, retailView, onOpen }: {
  category: (typeof CATEGORIES)[number]; items: SystemCard[]; data: BeyondRetailData | null; retailView: boolean; onOpen: (id: string) => void
}) {
  const tone = TONE[c.color]
  return (
    <div className="relative bg-neutral-900/70 border border-neutral-800 rounded-2xl overflow-hidden">
      <div className={cn('absolute inset-x-0 top-0 h-28 bg-gradient-to-b to-transparent pointer-events-none', tone.glow)} />
      <div className="relative p-5 pb-3 flex items-start gap-4">
        <div className="w-14 h-14 shrink-0 rounded-2xl bg-neutral-950/70 border border-neutral-700/60 flex items-center justify-center shadow-inner">
          <GameIcon id={c.icon} size={40} />
        </div>
        <div className="min-w-0">
          <h3 className="text-lg font-black text-white leading-tight">{c.label}</h3>
          <p className="text-[12px] text-neutral-400 leading-snug mt-1">{c.blurb}</p>
        </div>
      </div>
      <ul className="relative px-2 pb-2">
        {items.map(s => {
          const facts = !retailView && data && s.facts ? s.facts(data) : []
          return (
            <li key={s.id}>
              <button onClick={() => onOpen(s.id)} className="w-full text-left flex items-start gap-3 px-3 py-2.5 rounded-xl hover:bg-neutral-800/70 cursor-pointer group transition-colors">
                <GameIcon id={s.icon} size={28} className="mt-0.5" />
                <span className="min-w-0 flex-1">
                  <span className="block text-sm font-black text-white leading-tight">{s.name}</span>
                  <span className="block text-[12px] text-neutral-400 leading-snug mt-0.5">
                    {retailView ? <><span className="font-black text-neutral-500">Retail: </span>{s.retail}</> : s.pitch}
                  </span>
                  {facts.length > 0 && <span className={cn('block text-[11px] font-bold mt-1', tone.text)}>{facts[0]}</span>}
                </span>
                <ChevronRight className="w-4 h-4 mt-1 shrink-0 text-neutral-600 group-hover:text-white" />
              </button>
            </li>
          )
        })}
      </ul>
    </div>
  )
}

// ---- detail drawer ----------------------------------------------------------------------------------

function Detail({ system: s, data, byId, onOpen, onClose }: { system: SystemCard; data: BeyondRetailData | null; byId: Map<string, SystemCard>; onOpen: (id: string) => void; onClose: () => void }) {
  const tone = toneOf(s.category)
  const facts = data && s.facts ? s.facts(data) : []
  const related = (s.links ?? []).map(id => byId.get(id)).filter((x): x is SystemCard => !!x)

  const panelRef = useRef<HTMLElement>(null)
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') onClose() }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onClose])

  // Keyboard focus moves into the drawer while it is open, Tab stays inside it, and closing gives focus back to the
  // control that opened it.
  useEffect(() => {
    const opener = document.activeElement as HTMLElement | null
    panelRef.current?.focus()
    return () => opener?.focus?.()
  }, [])
  useEffect(() => { panelRef.current?.focus() }, [s.id])
  const trapTab = (e: ReactKeyboardEvent) => {
    if (e.key !== 'Tab' || !panelRef.current) return
    const items = Array.from(panelRef.current.querySelectorAll<HTMLElement>('a[href], button:not([disabled]), [tabindex]:not([tabindex="-1"])'))
    if (items.length === 0) { e.preventDefault(); return }
    const first = items[0], last = items[items.length - 1]
    if (e.shiftKey && (document.activeElement === first || document.activeElement === panelRef.current)) { e.preventDefault(); last.focus() }
    else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus() }
  }

  return (
    <div className="fixed inset-0 z-50 flex justify-end" role="dialog" aria-modal="true" aria-label={s.name} onKeyDown={trapTab}>
      <div className="absolute inset-0 bg-black/60 backdrop-blur-sm" onClick={onClose} />
      <aside ref={panelRef} tabIndex={-1} className="outline-none relative w-full max-w-lg h-full bg-neutral-950 border-l border-neutral-800 overflow-y-auto p-6 md:p-8 space-y-6 shadow-2xl">
        <div className="flex items-start justify-between gap-4">
          <div className="flex items-center gap-4">
            <div className="w-16 h-16 shrink-0 rounded-2xl bg-neutral-900 border border-neutral-700/60 flex items-center justify-center">
              <GameIcon id={s.icon} size={44} />
            </div>
            <div className="space-y-1">
              <div className={cn('text-[11px] font-black uppercase tracking-wider', tone.text)}>{categoryLabel(s.category)} - {STAGES.find(x => x.id === s.stage)?.label}</div>
              <h2 className="text-2xl md:text-3xl font-black text-white tracking-tight">{s.name}</h2>
            </div>
          </div>
          <button onClick={onClose} className="p-2 rounded-lg text-neutral-400 hover:text-white hover:bg-neutral-800 cursor-pointer" aria-label="Close"><X className="w-5 h-5" /></button>
        </div>

        <p className="text-base text-neutral-200 leading-relaxed">{s.pitch}</p>

        <Shot key={s.id} file={`${s.id}.jpg`} alt={`${s.name} in game`} className="w-full rounded-xl border border-neutral-800" />

        <div className="grid gap-3">
          <div className="rounded-xl border border-neutral-800 bg-neutral-900/50 p-4">
            <div className="text-[10px] font-black uppercase tracking-[0.2em] text-neutral-500 mb-1">In retail</div>
            <p className="text-sm text-neutral-400 leading-relaxed">{s.retail}</p>
          </div>
          <div className="rounded-xl border border-violet-500/30 bg-violet-500/5 p-4">
            <div className="text-[10px] font-black uppercase tracking-[0.2em] text-violet-300 mb-1">Here</div>
            <p className="text-sm text-neutral-200 leading-relaxed">{s.here}</p>
          </div>
        </div>

        {facts.length > 0 && (
          <div className="space-y-2">
            <div className="text-[10px] font-black uppercase tracking-[0.2em] text-neutral-500">Live from the server</div>
            <ul className="space-y-1.5">
              {facts.map(f => <li key={f} className="text-sm text-amber-200 flex gap-2"><span className="text-amber-400">-</span>{f}</li>)}
            </ul>
          </div>
        )}

        {s.commands && s.commands.length > 0 && (
          <div className="space-y-2">
            <div className="text-[10px] font-black uppercase tracking-[0.2em] text-neutral-500 flex items-center gap-1.5"><Terminal className="w-3.5 h-3.5" /> Try in game</div>
            <div className="flex flex-wrap gap-1.5">
              {s.commands.map(c => <code key={c} className="text-xs font-mono text-emerald-300 bg-emerald-500/10 border border-emerald-500/20 rounded px-2 py-1">{c}</code>)}
            </div>
          </div>
        )}

        {related.length > 0 && (
          <div className="space-y-2">
            <div className="text-[10px] font-black uppercase tracking-[0.2em] text-neutral-500">Connects to</div>
            <div className="flex flex-wrap gap-1.5">
              {related.map(r => (
                <button key={r.id} onClick={() => onOpen(r.id)} className={cn('px-2.5 py-1 rounded-lg border bg-neutral-900 text-xs font-black cursor-pointer hover:bg-neutral-800', toneOf(r.category).chip)}>{r.name}</button>
              ))}
            </div>
          </div>
        )}

        {s.more && (
          <Link to={s.more.to} onClick={onClose} className="inline-flex items-center gap-2 px-4 py-2 rounded-xl bg-neutral-800 hover:bg-neutral-700 text-sm font-black text-white">
            {s.more.label} <ArrowRight className="w-4 h-4" />
          </Link>
        )}
      </aside>
    </div>
  )
}

// ---- featured + CTA -------------------------------------------------------------------------------

function Featured({ data }: { data: BeyondRetailData | null }) {
  return (
    <section className="space-y-6">
      <SectionTitle
        kicker="Things to do"
        title="A taste of what is waiting"
        lead={data?.content
          ? `On top of every retail quest, this server's own NPCs hand out ${fmt(roundDown(data.content.quests))}+ quest flags, with ${fmt(roundDown(data.content.objects))}+ new items, creatures and places built for them. A few to start with:`
          : 'On top of every retail quest, there is a large library of new content. A few to start with:'}
      />
      <div className="grid sm:grid-cols-2 lg:grid-cols-4 gap-3">
        {FEATURED.filter(f => !f.feature || !data || data.features[f.feature]).map(f => (
          <div key={f.title} className="bg-neutral-900/70 border border-neutral-800 rounded-2xl p-5 space-y-2">
            <div className="flex items-center justify-between">
              <span className="text-[10px] font-black uppercase tracking-wider text-orange-300">{f.tag}</span>
              <GameIcon id={f.icon} size={32} />
            </div>
            <h3 className="text-base font-black text-white">{f.title}</h3>
            <p className="text-[13px] text-neutral-400 leading-relaxed">{f.text}</p>
          </div>
        ))}
      </div>
    </section>
  )
}

function CallToAction() {
  return (
    <section className="rounded-3xl border border-violet-500/30 bg-gradient-to-br from-violet-600/20 via-neutral-900 to-amber-500/10 p-8 md:p-12 text-center space-y-5">
      <h2 className="text-3xl md:text-4xl font-extrabold text-white tracking-tight">Ready to come home to Dereth?</h2>
      <p className="text-neutral-300 max-w-2xl mx-auto">Join the community, grab the client and start a character. Your first quest already counts toward your account bonus.</p>
      <div className="flex flex-wrap justify-center gap-3">
        <CtaButton href={SERVER_LINKS.discordUrl} icon={<MessageCircle className="w-4 h-4" />} label="Join the Discord" />
        <CtaButton href={SERVER_LINKS.howToConnectUrl} icon={<Rocket className="w-4 h-4" />} label="How to play" subtle />
      </div>
    </section>
  )
}

function CtaButton({ href, icon, label, subtle }: { href: string; icon: ReactNode; label: string; subtle?: boolean }) {
  const base = 'inline-flex items-center gap-2 px-5 py-2.5 rounded-xl text-sm font-black'
  if (!href) {
    return <span className={cn(base, 'border border-dashed border-neutral-700 text-neutral-500 cursor-not-allowed')} title="Link coming soon">{icon}{label} <span className="text-[10px] font-bold">(soon)</span></span>
  }
  // A page of this portal ("#/..."): stay in this tab.
  if (href.startsWith('#/')) {
    return <Link to={href.slice(1)} className={cn(base, subtle ? 'bg-neutral-800 hover:bg-neutral-700 text-white' : 'bg-violet-600 hover:bg-violet-500 text-white shadow-lg shadow-violet-600/20')}>{icon}{label}</Link>
  }
  return (
    <a href={href} target="_blank" rel="noopener noreferrer" className={cn(base, subtle ? 'bg-neutral-800 hover:bg-neutral-700 text-white' : 'bg-violet-600 hover:bg-violet-500 text-white shadow-lg shadow-violet-600/20')}>
      {icon}{label}
    </a>
  )
}

// ---- small parts ----------------------------------------------------------------------------------

function SectionTitle({ kicker, title, lead }: { kicker: string; title: string; lead?: string }) {
  return (
    <div className="space-y-2 max-w-3xl">
      <div className="text-[11px] font-black uppercase tracking-[0.2em] text-violet-300">{kicker}</div>
      <h2 className="text-2xl md:text-3xl font-black text-white tracking-tight">{title}</h2>
      {lead && <p className="text-sm text-neutral-400 leading-relaxed">{lead}</p>}
    </div>
  )
}

/** A 32x32 game icon from the client DAT, scaled up with crisp pixels. Decorative: the text next to it says what it is. */
function GameIcon({ id, size, className }: { id: number; size: number; className?: string }) {
  const [failed, setFailed] = useState(false)
  if (failed) return <span style={{ width: size, height: size }} className={cn('shrink-0', className)} />
  return (
    <img
      src={`/api/icon/${id}`}
      alt=""
      width={size}
      height={size}
      loading="lazy"
      onError={() => setFailed(true)}
      style={{ imageRendering: 'pixelated' }}
      className={cn('shrink-0 drop-shadow-[0_2px_4px_rgba(0,0,0,0.6)]', className)}
    />
  )
}

/** An optional screenshot from public/beyond-retail; renders nothing until the file exists. */
function Shot({ file, alt, className }: { file: string; alt: string; className?: string }) {
  const [state, setState] = useState<'loading' | 'ok' | 'missing'>('loading')
  if (state === 'missing') return null
  return (
    <img
      src={`${SCREENSHOT_DIR}/${file}`}
      alt={alt}
      onLoad={() => setState('ok')}
      onError={() => setState('missing')}
      className={cn(className, state !== 'ok' && 'hidden')}
    />
  )
}

const WORDS: [string, string][] = [
  ['Retail', 'the original game, as it ran on the official servers until 2017.'],
  ['Tier', 'how tough a zone is. Higher tiers have harder monsters and better loot.'],
  ['Enlightenment', 'going back to level 1 with a permanent bonus, then levelling again.'],
  ['QB', 'Quest Bonus: the number of different quests your account has finished.'],
  ['Luminance', 'a second kind of experience, spent on augmentations and enlightenment.'],
]

/** Plain-words strip for people who never played AC. */
function Glossary() {
  return (
    <details className="group bg-neutral-900/40 border border-neutral-800 rounded-2xl px-4 py-3">
      <summary className="cursor-pointer text-sm font-black text-neutral-300 hover:text-white list-none flex items-center gap-2">
        <ChevronRight className="w-4 h-4 transition-transform group-open:rotate-90" /> New to Asheron's Call? Five words to know
      </summary>
      <dl className="grid sm:grid-cols-2 lg:grid-cols-3 gap-x-6 gap-y-2 mt-3 text-[13px]">
        {WORDS.map(([w, d]) => (
          <div key={w}><dt className="inline font-black text-white">{w}: </dt><dd className="inline text-neutral-400">{d}</dd></div>
        ))}
      </dl>
    </details>
  )
}

/** Hero art: one icon from each group, on glowing tiles. */
function IconMosaic() {
  const tiles: { icon: number; color: string }[] = [
    { icon: 100667330, color: 'violet' }, { icon: 100672159, color: 'amber' }, { icon: 100693001, color: 'rose' },
    { icon: 100690688, color: 'emerald' }, { icon: 100671751, color: 'emerald' }, { icon: 100690337, color: 'amber' },
    { icon: 100693328, color: 'rose' }, { icon: 100690891, color: 'sky' }, { icon: 100671514, color: 'teal' },
  ]
  return (
    <div className="hidden lg:grid grid-cols-3 gap-3 rotate-3" aria-hidden="true">
      {tiles.map((t, i) => (
        <div key={i} className={cn('w-24 h-24 rounded-3xl border border-neutral-700/60 bg-gradient-to-br to-neutral-950 flex items-center justify-center shadow-xl shadow-black/40', TONE[t.color].glow, i % 2 ? 'translate-y-3' : '-translate-y-1')}>
          <GameIcon id={t.icon} size={56} />
        </div>
      ))}
    </div>
  )
}
