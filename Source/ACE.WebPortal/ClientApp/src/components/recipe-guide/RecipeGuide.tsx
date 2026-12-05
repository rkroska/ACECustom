import { ReactNode, useEffect, useRef, useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { AlertTriangle, ArrowRight, ChevronRight, FlaskConical, Hammer, Loader2, MapPin, Search, Sparkles, X } from 'lucide-react'
import { cn } from '../../utils/cn'
import {
  CraftRecipe, CraftSide, EnlightenmentBand, ItemRef, QuickPick, RecipeSection, TurnIn, TurnInKind,
  useGoals, useItem, useSearch,
} from './recipeGuideApi'

/**
 * Public recipe finder (#/recipes, #/recipes/:wcid). Search an item to see how it is made and what it is used for;
 * every ingredient links to its own recipes, so a chain (powder -> chunk -> coin) can be followed click by click.
 * Nothing is typed in here: recipes, NPCs, amounts and the enlightenment ladder all come from /api/recipe-guide.
 */
export default function RecipeGuide() {
  const { wcid: wcidParam } = useParams()
  const [params, setParams] = useSearchParams()
  const navigate = useNavigate()
  const scroller = useRef<HTMLDivElement>(null)

  const wcid = wcidParam && /^\d+$/.test(wcidParam) ? Number(wcidParam) : null
  const query = params.get('q') ?? ''
  const [input, setInput] = useState(query)
  const typing = useRef<ReturnType<typeof setTimeout> | undefined>(undefined)

  // The url holds the search (back button, quick picks, shared links); the box follows it, and typing writes it
  // back after a short pause.
  useEffect(() => { setInput(query) }, [query])
  useEffect(() => () => clearTimeout(typing.current), [])
  const setQuery = (value: string) => {
    clearTimeout(typing.current)
    setParams(value.trim() ? { q: value } : {}, { replace: true })
  }
  const onType = (value: string) => {
    setInput(value)
    clearTimeout(typing.current)
    typing.current = setTimeout(() => setQuery(value), 250)
  }

  useEffect(() => { scroller.current?.scrollTo({ top: 0 }) }, [wcid])

  const openItem = (id: number) => { clearTimeout(typing.current); navigate(`/recipes/${id}`) }
  const openPick = (pick: QuickPick) => {
    if (pick.wcids.length === 1) openItem(pick.wcids[0])
    else navigate(`/recipes?q=${encodeURIComponent(pick.name)}`)
  }
  const clearSearch = () => { setInput(''); setQuery('') }

  return (
    <div ref={scroller} className="absolute inset-0 bg-neutral-950 text-neutral-200 overflow-y-auto overflow-x-hidden p-3 sm:p-4 md:p-8 font-sans selection:bg-amber-500/30">
      <div className="absolute top-[-10%] left-[-10%] w-[50%] h-[50%] rounded-full bg-amber-500/10 blur-[120px] pointer-events-none" />
      <div className="absolute bottom-[-10%] right-[-10%] w-[50%] h-[50%] rounded-full bg-sky-500/10 blur-[120px] pointer-events-none" />

      <div className="max-w-5xl mx-auto space-y-5 relative z-10">
        <header className="flex items-center gap-3 sm:gap-4 border-b border-neutral-800/80 pb-4">
          <Link to="/recipes" className="w-11 h-11 sm:w-12 sm:h-12 shrink-0 rounded-xl bg-gradient-to-tr from-amber-600 to-sky-500 flex items-center justify-center shadow-lg shadow-amber-500/20">
            <FlaskConical className="w-6 h-6 text-white" />
          </Link>
          <div className="min-w-0">
            <h1 className="text-2xl md:text-3xl font-extrabold tracking-tight text-white">Recipes</h1>
            <p className="text-xs md:text-sm text-neutral-400 font-medium">How to make an item, and what it is used for. Read live from the game world.</p>
          </div>
        </header>

        <div className="relative">
          <Search className="w-4 h-4 text-neutral-500 absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none" />
          <input
            value={input}
            onChange={e => onType(e.target.value)}
            placeholder="Search an item, e.g. Enlightened Coin or Aetheria"
            aria-label="Search items"
            className="w-full bg-neutral-900 border border-neutral-700 focus:border-amber-500 rounded-xl pl-9 pr-10 py-3 text-base sm:text-sm text-white placeholder:text-neutral-500 outline-none"
          />
          {input && (
            <button onClick={clearSearch} aria-label="Clear search" className="absolute right-2 top-1/2 -translate-y-1/2 p-1.5 rounded-lg text-neutral-400 hover:text-white hover:bg-neutral-800 cursor-pointer">
              <X className="w-4 h-4" />
            </button>
          )}
        </div>

        {query.trim().length >= 2 && <SearchResults query={query} onOpen={openItem} />}

        {wcid ? <ItemView wcid={wcid} onOpen={openItem} /> : !query.trim() && <Landing onPick={openPick} onOpen={openItem} />}
      </div>
    </div>
  )
}

// ------------------------------------------------------------------ landing

function Landing({ onPick, onOpen }: { onPick: (p: QuickPick) => void; onOpen: (wcid: number) => void }) {
  const { data, error, loading } = useGoals()
  if (error) return <ErrorBox message={error} />
  if (loading || !data) return <Spinner />

  return (
    <div className="space-y-5">
      {data.groups.map(group => (
        <section key={group.name} className="space-y-2">
          <h2 className="text-[11px] font-black uppercase tracking-widest text-neutral-500">{group.name}</h2>
          <div className="flex flex-wrap gap-2">
            {group.picks.map(pick => (
              <button
                key={pick.name}
                onClick={() => onPick(pick)}
                className="inline-flex items-center gap-2 bg-neutral-900 hover:bg-neutral-800 border border-neutral-800 hover:border-amber-500/40 rounded-xl pl-1.5 pr-3 py-1.5 text-sm font-bold text-neutral-200 cursor-pointer transition-colors"
              >
                <Icon src={pick.icon} size="sm" />
                {pick.name}
              </button>
            ))}
          </div>
        </section>
      ))}

      {data.enlightenment.length > 0 && <EnlightenmentLadder bands={data.enlightenment} onOpen={onOpen} />}
    </div>
  )
}

function EnlightenmentLadder({ bands, onOpen }: { bands: EnlightenmentBand[]; onOpen: (wcid: number) => void }) {
  return (
    <section className="bg-neutral-900/70 border border-neutral-800 rounded-2xl p-4 space-y-3">
      <div className="flex items-center gap-2">
        <Sparkles className="w-4 h-4 text-amber-400" />
        <h2 className="text-sm font-black text-white">Items needed to enlighten</h2>
      </div>
      <p className="text-xs text-neutral-400">Each enlightenment uses up items. The count grows with the level you are enlightening to. Tap an item to see how to make it.</p>
      <div className="divide-y divide-neutral-800">
        {bands.map(b => {
          const first = Math.max(0, b.minLevel - b.countMinus)
          return (
            <div key={b.minLevel} className="flex flex-col sm:flex-row sm:items-center gap-2 py-2.5">
              <div className="sm:w-40 shrink-0 text-xs font-black text-neutral-300">
                Level {b.minLevel}{b.maxLevel ? `-${b.maxLevel}` : '+'}
              </div>
              <div className="flex items-center gap-2 flex-wrap min-w-0">
                <ItemChip item={b.item} onOpen={onOpen} />
                <span className="text-xs text-neutral-400">
                  level minus {b.countMinus} ({first} for level {b.minLevel}{b.maxLevel ? `, ${b.maxLevel - b.countMinus} for level ${b.maxLevel}` : ''})
                </span>
                {b.needsFlag && <Badge tone="violet">plus an unlock quest</Badge>}
              </div>
            </div>
          )
        })}
      </div>
    </section>
  )
}

// ------------------------------------------------------------------ search

function SearchResults({ query, onOpen }: { query: string; onOpen: (wcid: number) => void }) {
  const { results, error, loading } = useSearch(query)
  if (error) return <ErrorBox message={error} />
  if (loading || !results) return <Spinner />
  if (results.length === 0) return <p className="text-sm text-neutral-400 px-1">No recipe uses or makes an item called "{query}".</p>

  return (
    <div className="bg-neutral-900/70 border border-neutral-800 rounded-2xl divide-y divide-neutral-800 overflow-hidden">
      {results.map(r => (
        <button key={r.wcid} onClick={() => onOpen(r.wcid)} className="w-full flex items-center gap-3 px-3 py-2.5 text-left hover:bg-neutral-800/60 cursor-pointer">
          <Icon src={r.icon} />
          <span className="flex-1 min-w-0">
            <span className="block text-sm font-bold text-white truncate">{r.name}</span>
            <span className="block text-[11px] text-neutral-500">
              {r.made > 0 ? `${r.made} way${r.made === 1 ? '' : 's'} to make` : 'not made by a recipe'}
              {' / '}
              {r.used > 0 ? `used in ${r.used}` : 'not an ingredient'}
            </span>
          </span>
          <ChevronRight className="w-4 h-4 text-neutral-600 shrink-0" />
        </button>
      ))}
    </div>
  )
}

// ------------------------------------------------------------------ one item

function ItemView({ wcid, onOpen }: { wcid: number; onOpen: (wcid: number) => void }) {
  const [allFor, setAllFor] = useState<number | null>(null)
  const all = allFor === wcid
  const { data, error, loading } = useItem(wcid, all)
  const [tab, setTab] = useState<'made' | 'used'>('made')
  const [trail, setTrail] = useState<ItemRef[]>([])

  // Remember the chain of items followed, so players can step back along it.
  useEffect(() => {
    if (!data) return
    setTrail(t => {
      const at = t.findIndex(i => i.wcid === data.item.wcid)
      return at >= 0 ? t.slice(0, at + 1) : [...t, data.item].slice(-6)
    })
  }, [data])

  // A new item opens on "how to make it", unless nothing makes it.
  useEffect(() => {
    if (!data) return
    setTab(data.made.craftTotal + data.made.turnInTotal > 0 || data.used.craftTotal + data.used.turnInTotal === 0 ? 'made' : 'used')
  }, [data?.item.wcid]) // eslint-disable-line react-hooks/exhaustive-deps

  if (error) return <ErrorBox message={error} />
  if (!data) return <Spinner />

  const madeCount = data.made.craftTotal + data.made.turnInTotal
  const usedCount = data.used.craftTotal + data.used.turnInTotal
  const section = tab === 'made' ? data.made : data.used

  return (
    <div className="space-y-4">
      {trail.length > 1 && (
        <nav className="flex items-center gap-1 flex-wrap text-xs" aria-label="Items followed">
          {trail.map((t, i) => (
            <span key={t.wcid} className="inline-flex items-center gap-1">
              {i > 0 && <ChevronRight className="w-3 h-3 text-neutral-600" />}
              {t.wcid === wcid
                ? <span className="font-black text-amber-300">{t.name}</span>
                : <button onClick={() => onOpen(t.wcid)} className="font-bold text-neutral-400 hover:text-white cursor-pointer">{t.name}</button>}
            </span>
          ))}
        </nav>
      )}

      <div className="flex items-center gap-3">
        <Icon src={data.item.icon} size="lg" />
        <h2 className="text-xl sm:text-2xl font-extrabold text-white leading-tight">{data.item.name}</h2>
        {loading && <Loader2 className="w-4 h-4 animate-spin text-neutral-500" />}
      </div>

      <div className="flex bg-neutral-900 border border-neutral-800 rounded-xl p-1 gap-1">
        <TabButton active={tab === 'made'} onClick={() => setTab('made')} label="How to make it" count={madeCount} />
        <TabButton active={tab === 'used'} onClick={() => setTab('used')} label="What it is used for" count={usedCount} />
      </div>

      <RecipeList
        section={section}
        current={wcid}
        onOpen={onOpen}
        empty={tab === 'made'
          ? 'No crafting recipe or NPC turn-in makes this item. It may drop from monsters, be sold by a vendor, or come from a quest.'
          : 'This item is not an ingredient in any crafting recipe or NPC turn-in.'}
      />

      {!all && (section.craft.length < section.craftTotal || section.turnIns.length < section.turnInTotal) && (
        <button onClick={() => setAllFor(wcid)} className="w-full py-2.5 rounded-xl bg-neutral-900 border border-neutral-800 hover:bg-neutral-800 text-sm font-bold text-neutral-300 cursor-pointer">
          Show all ({section.craftTotal + section.turnInTotal})
        </button>
      )}
    </div>
  )
}

function TabButton({ active, onClick, label, count }: { active: boolean; onClick: () => void; label: string; count: number }) {
  return (
    <button
      onClick={onClick}
      className={cn(
        'flex-1 px-2 py-2 rounded-lg text-xs sm:text-sm font-black transition-all cursor-pointer',
        active ? 'bg-amber-600 text-white shadow' : 'text-neutral-400 hover:text-neutral-200 hover:bg-neutral-800/50'
      )}
    >
      {label} <span className={cn('ml-1 text-[11px]', active ? 'text-amber-100' : 'text-neutral-500')}>{count}</span>
    </button>
  )
}

function RecipeList({ section, current, onOpen, empty }: { section: RecipeSection; current: number; onOpen: (wcid: number) => void; empty: string }) {
  if (section.craft.length === 0 && section.turnIns.length === 0)
    return <p className="text-sm text-neutral-400 bg-neutral-900/60 border border-neutral-800 rounded-2xl p-4">{empty}</p>

  return (
    <div className="space-y-5">
      {section.craft.length > 0 && (
        <div className="space-y-2">
          <SectionTitle icon={<Hammer className="w-3.5 h-3.5" />} label="Crafting" count={section.craftTotal} />
          {section.craft.map(r => <CraftCard key={r.id} recipe={r} current={current} onOpen={onOpen} />)}
        </div>
      )}
      {section.turnIns.length > 0 && (
        <div className="space-y-2">
          <SectionTitle icon={<MapPin className="w-3.5 h-3.5" />} label="NPC turn-ins and items to open" count={section.turnInTotal} />
          {section.turnIns.map((t, i) => <TurnInCard key={`${t.npc.wcid}-${i}`} turnIn={t} current={current} onOpen={onOpen} />)}
        </div>
      )}
    </div>
  )
}

function SectionTitle({ icon, label, count }: { icon: ReactNode; label: string; count: number }) {
  return (
    <h3 className="flex items-center gap-1.5 text-[11px] font-black uppercase tracking-widest text-neutral-500 px-1">
      {icon}{label}<span className="text-neutral-600">({count})</span>
    </h3>
  )
}

// ------------------------------------------------------------------ recipe cards

function CraftCard({ recipe: r, current, onOpen }: { recipe: CraftRecipe; current: number; onOpen: (wcid: number) => void }) {
  return (
    <div className="bg-neutral-900/70 border border-neutral-800 rounded-2xl p-3 sm:p-4 space-y-3">
      <div className="flex flex-col md:flex-row md:items-center gap-2 md:gap-3">
        <SideBox label="Use" side={r.tool} current={current} onOpen={onOpen} />
        <span className="text-neutral-500 font-black text-center md:px-1">on</span>
        <SideBox label="Target" side={r.target} current={current} onOpen={onOpen} />
        <ArrowRight className="w-5 h-5 text-amber-400 self-center rotate-90 md:rotate-0 shrink-0" />
        <div className="md:w-56 shrink-0">
          {r.result
            ? <ItemChip item={r.result} amount={r.resultAmount} current={current} onOpen={onOpen} highlight />
            : <span className="text-xs font-bold text-neutral-400">Changes the target</span>}
        </div>
      </div>
      <div className="flex flex-wrap gap-1.5">
        {r.skill
          ? <Badge tone="sky">{r.skill} {r.difficulty}</Badge>
          : <Badge tone="emerald">No skill check</Badge>}
        {r.canFail && r.fail && <Badge tone="rose">On failure: {r.failAmount > 1 ? `${r.failAmount} x ` : ''}{r.fail.name}</Badge>}
      </div>
    </div>
  )
}

function SideBox({ label, side, current, onOpen }: { label: string; side: CraftSide; current: number; onOpen: (wcid: number) => void }) {
  const [open, setOpen] = useState(false)
  const shown = open ? side.items : side.items.slice(0, 3)
  const hidden = side.total - shown.length
  return (
    <div className="flex-1 min-w-0 space-y-1">
      <div className="text-[10px] font-black uppercase tracking-widest text-neutral-500">
        {label}{side.total > 1 ? ` (any of ${side.total})` : ''}{side.kept ? ' - kept' : ''}
      </div>
      <div className="flex flex-col gap-1">
        {shown.map(i => <ItemChip key={i.wcid} item={i} amount={side.amount > 1 ? side.amount : undefined} current={current} onOpen={onOpen} />)}
      </div>
      {side.items.length > 3 && (
        <button onClick={() => setOpen(o => !o)} className="text-[11px] font-bold text-amber-300 hover:text-amber-200 cursor-pointer">
          {open ? 'Show fewer' : `+${hidden} more`}
        </button>
      )}
      {open && side.items.length < side.total && (
        <div className="text-[11px] text-neutral-500">and {side.total - side.items.length} more not listed</div>
      )}
    </div>
  )
}

const KIND_LABEL: Record<TurnInKind, string> = {
  give: 'Give to',
  show: 'Hand to',
  use: 'Use',
  open: 'Open',
  talk: 'Quest reward from',
}

function TurnInCard({ turnIn: t, current, onOpen }: { turnIn: TurnIn; current: number; onOpen: (wcid: number) => void }) {
  const isItem = t.kind === 'open'
  return (
    <div className="bg-neutral-900/70 border border-neutral-800 rounded-2xl p-3 sm:p-4 space-y-3">
      <div className="flex items-start gap-2 flex-wrap">
        <span className="text-[10px] font-black uppercase tracking-widest text-neutral-500 pt-1">{KIND_LABEL[t.kind]}</span>
        {!isItem && (
          <span className="inline-flex items-center gap-1.5 min-w-0">
            <Icon src={t.npc.icon} size="sm" />
            <strong className="text-sm text-white">{t.npc.name}</strong>
          </span>
        )}
        {isItem && <span className="text-sm text-neutral-300">the item from your pack</span>}
        {!isItem && <Where spots={t.npc.spots} />}
      </div>

      <div className="flex flex-col md:flex-row md:items-center gap-2 md:gap-3">
        <div className="flex-1 min-w-0 flex flex-col gap-1">
          {t.inputs.length === 0 && <span className="text-xs text-neutral-400">Nothing to bring</span>}
          {t.inputs.map(i => (
            <ItemChip key={i.item.wcid} item={i.item} amount={i.amount} current={current} onOpen={onOpen} note={i.kept ? 'shown, not taken' : undefined} />
          ))}
        </div>
        <ArrowRight className="w-5 h-5 text-amber-400 self-center rotate-90 md:rotate-0 shrink-0" />
        <div className="flex-1 min-w-0 flex flex-col gap-1">
          {t.outputs.map(o => (
            <ItemChip key={o.item.wcid} item={o.item} amount={o.amount} current={current} onOpen={onOpen} highlight note={o.chance ? 'chance' : undefined} />
          ))}
        </div>
      </div>

      {(t.conditional || t.kind === 'talk') && (
        <div className="flex flex-wrap gap-1.5">
          <Badge tone="violet">{t.kind === 'talk' ? 'Needs a quest step, kill task or timer' : 'May need a quest step or wait for a timer'}</Badge>
        </div>
      )}
    </div>
  )
}

function Where({ spots }: { spots: TurnIn['npc']['spots'] }) {
  if (spots.length === 0) return null
  const parts = spots.map(s => s.coords ? `${s.coords}${s.indoors ? ' (inside)' : ''}` : s.place ? `dungeon: ${s.place}` : 'in a dungeon')
  return (
    <span className="inline-flex items-center gap-1 text-[11px] font-bold text-emerald-300 bg-emerald-500/10 border border-emerald-500/20 rounded px-1.5 py-0.5">
      <MapPin className="w-3 h-3 shrink-0" />
      {Array.from(new Set(parts)).join(' / ')}
    </span>
  )
}

// ------------------------------------------------------------------ small parts

function ItemChip({ item, amount, current, onOpen, highlight, note }: {
  item: ItemRef
  amount?: number
  current?: number
  onOpen: (wcid: number) => void
  highlight?: boolean
  note?: string
}) {
  const isCurrent = item.wcid === current
  const qty = amount === -1 ? 'all' : amount && amount > 1 ? `${amount.toLocaleString()} x` : null
  const body = (
    <>
      <Icon src={item.icon} size="sm" />
      <span className="min-w-0 flex-1 text-left">
        <span className={cn('block text-sm font-bold leading-tight break-words', isCurrent ? 'text-amber-300' : highlight ? 'text-white' : 'text-neutral-200')}>
          {qty && <span className="text-neutral-400 font-black mr-1">{qty}</span>}
          {item.name}
        </span>
        {note && <span className="block text-[10px] font-bold text-neutral-500">{note}</span>}
      </span>
    </>
  )
  const base = 'w-full inline-flex items-center gap-2 rounded-xl pl-1.5 pr-2.5 py-1.5 border'
  if (isCurrent)
    return <div className={cn(base, 'bg-amber-500/10 border-amber-500/30')}>{body}</div>
  return (
    <button onClick={() => onOpen(item.wcid)} title={`How to make ${item.name}`} className={cn(base, 'bg-neutral-950/60 border-neutral-800 hover:border-amber-500/40 hover:bg-neutral-800/60 cursor-pointer')}>
      {body}
    </button>
  )
}

function Icon({ src, size = 'md' }: { src: string | null; size?: 'sm' | 'md' | 'lg' }) {
  const box = size === 'sm' ? 'w-7 h-7' : size === 'lg' ? 'w-12 h-12' : 'w-9 h-9'
  return (
    <span className={cn(box, 'shrink-0 rounded-md bg-neutral-800/80 border border-neutral-700/60 flex items-center justify-center overflow-hidden')}>
      {src && <img src={src} alt="" loading="lazy" className="w-full h-full object-contain" style={{ imageRendering: 'pixelated' }} />}
    </span>
  )
}

function Badge({ tone, children }: { tone: 'sky' | 'emerald' | 'rose' | 'violet'; children: ReactNode }) {
  const tones = {
    sky: 'text-sky-300 bg-sky-500/10 border-sky-500/20',
    emerald: 'text-emerald-300 bg-emerald-500/10 border-emerald-500/20',
    rose: 'text-rose-300 bg-rose-500/10 border-rose-500/20',
    violet: 'text-violet-300 bg-violet-500/10 border-violet-500/20',
  }
  return <span className={cn('inline-flex items-center text-[11px] font-bold border rounded px-1.5 py-0.5', tones[tone])}>{children}</span>
}

function Spinner() {
  return <div className="flex justify-center py-10"><Loader2 className="w-6 h-6 animate-spin text-neutral-500" /></div>
}

function ErrorBox({ message }: { message: string }) {
  return (
    <div className="flex items-center gap-2 text-sm text-rose-300 bg-rose-500/10 border border-rose-500/20 rounded-2xl p-4">
      <AlertTriangle className="w-4 h-4 shrink-0" />
      {message}
    </div>
  )
}
