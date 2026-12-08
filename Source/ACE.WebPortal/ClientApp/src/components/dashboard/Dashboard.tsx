import { useCallback, useEffect, useState } from 'react'
import type { ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { ChevronRight, ExternalLink, FileText, FlaskConical, LayoutDashboard, Link2, MessageCircle, Mountain, PawPrint, Rocket, Sparkles, Users } from 'lucide-react'
import type { LucideIcon } from 'lucide-react'
import { api } from '../../services/api'
import { useAuthStore } from '../../store/useAuthStore'
import { Character } from '../../types'
import { PatchNotePublic, PatchNotesPaged } from '../../types/patchNotes'
import { SERVER_LINKS } from '../beyond-retail/links'
import PageHeader from '../common/PageHeader'

// Levels come from one stats request per character, so only the characters shown are asked for.
const CHARACTERS_SHOWN = 6
const NOTES_SHOWN = 3
const REFRESH_MS = 60000

interface Load<T> { data: T | null; failed: boolean; reload: () => void }

/** Loads on mount (and every `everyMs`). A failed refresh keeps what is already on screen. */
function useLoad<T>(url: string, everyMs?: number): Load<T> {
  const [data, setData] = useState<T | null>(null)
  const [failed, setFailed] = useState(false)
  const [attempt, setAttempt] = useState(0)

  useEffect(() => {
    let live = true
    let newest = 0
    const load = () => {
      const mine = ++newest
      const stale = () => !live || mine !== newest
      api.get<T>(url)
        .then(d => {
          if (stale()) return
          if (d == null) setFailed(true)
          else { setData(d); setFailed(false) }
        })
        .catch(() => { if (!stale()) setFailed(true) })
    }
    load()
    const timer = everyMs ? setInterval(load, everyMs) : undefined
    return () => { live = false; if (timer) clearInterval(timer) }
  }, [url, everyMs, attempt])

  const reload = useCallback(() => { setFailed(false); setAttempt(a => a + 1) }, [])
  return { data, failed, reload }
}

function Card({ title, icon: Icon, to, toLabel, children }: { title: string; icon: LucideIcon; to?: string; toLabel?: string; children: ReactNode }) {
  return (
    <section className="min-w-0 bg-neutral-900/40 border border-neutral-800/60 rounded-2xl p-4 sm:p-5 flex flex-col gap-3">
      <div className="flex items-center gap-2">
        <Icon className="w-4 h-4 text-blue-400 shrink-0" />
        <h2 className="text-sm font-bold uppercase tracking-widest text-white min-w-0 truncate">{title}</h2>
        {to && (
          <Link to={to} className="ml-auto shrink-0 text-xs font-semibold text-blue-400 hover:text-blue-300 py-1">
            {toLabel}
          </Link>
        )}
      </div>
      {children}
    </section>
  )
}

const Loading = () => (
  <div className="flex flex-col gap-2" role="status" aria-label="Loading">
    {[0, 1, 2].map(i => <div key={i} className="h-10 rounded-lg bg-neutral-800/50 animate-pulse" />)}
  </div>
)

const Empty = ({ children }: { children: ReactNode }) => <p className="text-sm text-neutral-400">{children}</p>

const Failed = ({ what, retry }: { what: string; retry: () => void }) => (
  <div className="flex flex-wrap items-center gap-3 text-sm text-red-400" role="alert">
    Could not load {what}.
    <button type="button" onClick={retry} className="px-3 py-1.5 rounded-lg bg-neutral-800 hover:bg-neutral-700 text-neutral-100 font-semibold">
      Try again
    </button>
  </div>
)

const row = 'flex items-center gap-3 px-3 py-2.5 rounded-lg bg-neutral-950 border border-neutral-800/80 hover:border-blue-500/40 transition-colors'

function CharacterRow({ character }: { character: Character }) {
  const [level, setLevel] = useState<number | null>(null)

  // The level is extra detail: if it cannot be read, the row simply has none.
  useEffect(() => {
    let live = true
    api.get<{ level: number }>(`/api/character/stats/${character.guid}`)
      .then(s => { if (live && s?.level) setLevel(s.level) })
      .catch(() => {})
    return () => { live = false }
  }, [character.guid])

  return (
    <Link to={`/characters/${character.guid}/general`} className={row}>
      <span className={`w-2 h-2 rounded-full shrink-0 ${character.isOnline ? 'bg-green-500' : 'bg-neutral-700'}`} aria-hidden="true" />
      <span className="min-w-0 truncate text-sm font-bold text-white">{character.name}</span>
      <span className="ml-auto shrink-0 text-xs text-neutral-400">{level != null && `Level ${level}`}</span>
      <span className={`shrink-0 w-12 text-right text-xs font-semibold ${character.isOnline ? 'text-green-400' : 'text-neutral-600'}`}>
        {character.isOnline ? 'Online' : 'Offline'}
      </span>
      <ChevronRight className="w-4 h-4 shrink-0 text-neutral-600" />
    </Link>
  )
}

function CharactersCard() {
  const { data, failed, reload } = useLoad<Character[]>('/api/character/list', REFRESH_MS)
  // Online characters first, then by name.
  const sorted = [...(data ?? [])].sort((a, b) => Number(b.isOnline) - Number(a.isOnline) || a.name.localeCompare(b.name))

  return (
    <Card title="Your characters" icon={Users} to="/characters" toLabel={sorted.length > CHARACTERS_SHOWN ? `All ${sorted.length}` : 'Open'}>
      {!data ? (failed ? <Failed what="your characters" retry={reload} /> : <Loading />)
        : sorted.length === 0 ? <Empty>No characters on this account yet. Log in to the game to create one.</Empty>
        : <div className="flex flex-col gap-1.5">{sorted.slice(0, CHARACTERS_SHOWN).map(c => <CharacterRow key={c.guid} character={c} />)}</div>}
    </Card>
  )
}

const formatDate = (iso: string | null) => {
  if (!iso) return ''
  const d = new Date(iso)
  return Number.isNaN(d.getTime()) ? '' : d.toLocaleDateString(undefined, { dateStyle: 'medium' })
}

function PatchNotesCard() {
  const { data, failed, reload } = useLoad<PatchNotesPaged<PatchNotePublic>>(`/api/patch-notes?page=1&pageSize=${NOTES_SHOWN}`)

  return (
    <Card title="Latest patch notes" icon={FileText} to="/patch-notes" toLabel="All notes">
      {!data ? (failed ? <Failed what="patch notes" retry={reload} /> : <Loading />)
        : data.items.length === 0 ? <Empty>No patch notes have been posted yet.</Empty>
        : (
          <div className="flex flex-col gap-1.5">
            {data.items.slice(0, NOTES_SHOWN).map(n => (
              <Link key={n.id} to={`/patch-notes/${encodeURIComponent(n.slug)}`} className={`${row} !items-start flex-col !gap-0.5`}>
                <span className="text-sm font-bold text-white">{n.title}</span>
                <span className="text-xs text-neutral-500">{formatDate(n.publishedAt)}</span>
                {n.summary && <span className="text-xs text-neutral-400 line-clamp-2">{n.summary}</span>}
              </Link>
            ))}
          </div>
        )}
    </Card>
  )
}

interface PublicBonus { name: string; endUtc: string; rewards: { label: string; mult: number; isFlag: boolean }[] }

const timeLeft = (end: string, now: number) => {
  const ms = new Date(end).getTime() - now
  const h = Math.floor(ms / 3600000), m = Math.floor((ms % 3600000) / 60000)
  return h >= 24 ? `${Math.floor(h / 24)}d ${h % 24}h left` : `${h}h ${m}m left`
}

function BonusesCard() {
  const { data, failed, reload } = useLoad<{ bonuses: PublicBonus[] }>('/api/bonuses/public', REFRESH_MS)
  // The 60 s refresh re-renders the card; a bonus that has ended drops out then.
  const now = Date.now()
  const bonuses = data?.bonuses.filter(b => new Date(b.endUtc).getTime() > now) ?? []

  return (
    <Card title="Bonuses right now" icon={Sparkles} to="/active-bonuses" toLabel="Details">
      {!data ? (failed ? <Failed what="bonuses" retry={reload} /> : <Loading />)
        : bonuses.length === 0 ? <Empty>No bonuses are running right now.</Empty>
        : (
          <div className="flex flex-col gap-1.5">
            {bonuses.map((b, i) => (
              <div key={i} className="px-3 py-2.5 rounded-lg bg-neutral-950 border border-blue-500/30">
                <div className="flex items-baseline gap-3">
                  <span className="min-w-0 truncate text-sm font-bold text-white">{b.name}</span>
                  <span className="ml-auto shrink-0 text-xs text-blue-300">{timeLeft(b.endUtc, now)}</span>
                </div>
                <ul className="mt-1 text-xs text-neutral-300">
                  {b.rewards.map((r, j) => (
                    <li key={j}><span className="font-bold text-blue-300 mr-2">{r.isFlag ? 'ON' : `x${Number(r.mult.toFixed(2))}`}</span>{r.label}</li>
                  ))}
                </ul>
              </div>
            ))}
          </div>
        )}
    </Card>
  )
}

const QUICK_LINKS: { key: string; to: string; label: string; icon: LucideIcon }[] = [
  { key: 'how-to-play', to: '/how-to-play', label: 'How to Play', icon: Rocket },
  { key: 'recipes', to: '/recipes', label: 'Recipes', icon: FlaskConical },
  { key: 't11-guide', to: '/t11', label: 'T11+ Guide', icon: Mountain },
  { key: 'pet-guide', to: '/pets', label: 'Pet Guide', icon: PawPrint },
]

function QuickLinksCard() {
  const { canAccessPage } = useAuthStore()

  return (
    <Card title="Quick links" icon={Link2}>
      <div className="grid grid-cols-2 gap-1.5">
        {QUICK_LINKS.filter(l => canAccessPage(l.key)).map(({ key, to, label, icon: Icon }) => (
          <Link key={key} to={to} className={row}>
            <Icon className="w-4 h-4 shrink-0 text-blue-400" />
            <span className="min-w-0 text-sm font-semibold text-white">{label}</span>
          </Link>
        ))}
        <a href={SERVER_LINKS.discordUrl} target="_blank" rel="noopener noreferrer"
          className="col-span-2 flex items-center justify-center gap-2 px-3 py-3 rounded-lg bg-indigo-600 hover:bg-indigo-500 text-sm font-bold text-white">
          <MessageCircle className="w-4 h-4 shrink-0" />
          Join the Infinite Leaftide Discord
          <ExternalLink className="w-3.5 h-3.5 shrink-0 opacity-70" />
        </a>
      </div>
    </Card>
  )
}

/** The page a signed-in visitor lands on (#/dashboard). A card is left out when its page is closed to them. */
export default function Dashboard() {
  const { canAccessPage } = useAuthStore()

  return (
    <div className="flex-1 min-h-0 overflow-y-auto custom-scrollbar bg-neutral-950 p-4 sm:p-8 text-neutral-100">
      <div className="max-w-5xl mx-auto w-full">
        <PageHeader title="Welcome back" icon={LayoutDashboard} />
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-4 items-start">
          {canAccessPage('characters') && <CharactersCard />}
          <QuickLinksCard />
          {canAccessPage('patch-notes') && <PatchNotesCard />}
          {canAccessPage('active-bonuses') && <BonusesCard />}
        </div>
      </div>
    </div>
  )
}
