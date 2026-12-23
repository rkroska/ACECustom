import { useCallback, useEffect, useState } from 'react'
import type { ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { AlertTriangle, ChevronRight, FileText, Landmark, LayoutDashboard, Sparkles, Swords, Target, Users } from 'lucide-react'
import type { LucideIcon } from 'lucide-react'
import { api } from '../../services/api'
import { useAuthStore } from '../../store/useAuthStore'
import { useUnreadReplies } from '../feedback/shared'
import { PatchNotePublic, PatchNotesPaged } from '../../types/patchNotes'
import { SERVER_LINKS } from '../beyond-retail/links'
import PageHeader from '../common/PageHeader'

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

function Card({ title, icon: Icon, to, toLabel, stale, children }: {
  title: string; icon: LucideIcon; to?: string; toLabel?: string; children: ReactNode
  /** Set when a refresh failed and what is shown is older; retries. */
  stale?: (() => void) | false
}) {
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
      {stale && (
        <div className="flex flex-wrap items-center gap-3 text-xs text-amber-300" role="status">
          Could not refresh, so this may be out of date.
          <button type="button" onClick={stale} className="px-2.5 py-1 rounded-lg bg-neutral-800 hover:bg-neutral-700 text-neutral-100 font-semibold">Try again</button>
        </div>
      )}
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

interface AccountCharacter {
  guid: number; name: string; online: boolean; level: number; enlightenment: number; ownTier: number
}
interface Account { characters: AccountCharacter[]; bank: Record<string, number> }

const num = (n: number) => n.toLocaleString()

function CharactersCard({ account }: { account: Load<Account> }) {
  const { data, failed, reload } = account
  // Online characters first, then the furthest along.
  const sorted = [...(data?.characters ?? [])].sort((a, b) =>
    Number(b.online) - Number(a.online) || b.enlightenment - a.enlightenment || b.level - a.level || a.name.localeCompare(b.name))

  return (
    <Card title="My characters" icon={Users} to="/characters" toLabel={sorted.length > CHARACTERS_SHOWN ? `All ${sorted.length}` : 'Open'} stale={!!data && failed && reload}>
      {!data ? (failed ? <Failed what="your characters" retry={reload} /> : <Loading />)
        : sorted.length === 0 ? <Empty>No characters on this account yet. Log in to the game to create one.</Empty>
        : (
          <div className="flex flex-col gap-1.5">
            {sorted.slice(0, CHARACTERS_SHOWN).map(c => (
                <Link key={c.guid} to={`/characters/${c.guid}/general`} className={row}>
                  <span className={`w-2 h-2 rounded-full shrink-0 ${c.online ? 'bg-green-500' : 'bg-neutral-700'}`} aria-hidden="true" />
                  <span className="min-w-0 flex-1">
                    <span className="flex flex-wrap items-baseline gap-x-2">
                      <span className="text-sm font-bold text-white break-all">{c.name}</span>
                      <span className={`text-xs font-semibold ${c.online ? 'text-green-400' : 'text-neutral-600'}`}>{c.online ? 'Online' : 'Offline'}</span>
                    </span>
                    <span className="block text-xs text-neutral-400">
                      Level {c.level} - Enlightenment {c.enlightenment} - {c.ownTier > 0 ? `Tier ${c.ownTier}` : 'No T11+ tier yet'}
                    </span>
                  </span>
                  <ChevronRight className="w-4 h-4 shrink-0 text-neutral-600" />
                </Link>
            ))}
          </div>
        )}
    </Card>
  )
}

interface PublicBonus { name: string; endUtc: string; rewards: { label: string; mult: number; isFlag: boolean }[] }
interface PublicGoal { name: string; state: string; progress: number; target: number; activeUntilUtc?: string | null }
interface WeeklyRotation { label: string; name: string; endUtc: string | null }

const timeLeft = (end: string, now: number) => {
  const ms = Math.max(0, new Date(end).getTime() - now)
  const h = Math.floor(ms / 3600000), m = Math.floor((ms % 3600000) / 60000)
  return h >= 24 ? `${Math.floor(h / 24)}d ${h % 24}h left` : `${h}h ${m}m left`
}

function LiveCard() {
  const { data, failed, reload } = useLoad<{ weekly?: WeeklyRotation[]; bonuses: PublicBonus[]; goals: PublicGoal[] }>('/api/bonuses/public', REFRESH_MS)
  // A clock of its own, so an ended bonus drops out even while refreshing fails.
  const [now, setNow] = useState(Date.now)
  useEffect(() => {
    const clock = setInterval(() => setNow(Date.now()), 30000)
    return () => clearInterval(clock)
  }, [])
  const bonuses = data?.bonuses.filter(b => new Date(b.endUtc).getTime() > now) ?? []
  const goals = data?.goals ?? []
  // A server older than this page does not send these.
  const weekly = data?.weekly ?? []

  return (
    <Card title="Live now" icon={Sparkles} to="/active-bonuses" toLabel="Details" stale={!!data && failed && reload}>
      {!data ? (failed ? <Failed what="what is live" retry={reload} /> : <Loading />)
        : (
          <div className="flex flex-col gap-1.5">
            {weekly.map((w, i) => (
              <div key={`weekly-${i}`} className="px-3 py-2.5 rounded-lg bg-neutral-950 border border-neutral-800/80">
                <div className="flex items-baseline gap-3">
                  <span className="min-w-0 text-sm font-bold text-white">{w.name}</span>
                  {w.endUtc && <span className="ml-auto shrink-0 text-xs text-neutral-400">{timeLeft(w.endUtc, now)}</span>}
                </div>
                <div className="mt-0.5 text-xs text-neutral-400">{w.label}</div>
              </div>
            ))}
            {bonuses.length === 0 && <Empty>No bonuses are running right now.</Empty>}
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
            {goals.map((g, i) => (
              <div key={`goal-${i}`} className="px-3 py-2.5 rounded-lg bg-neutral-950 border border-neutral-800/80">
                <div className="flex items-baseline gap-2">
                  <Target className="w-3.5 h-3.5 self-center shrink-0 text-amber-300" />
                  <span className="min-w-0 truncate text-sm font-bold text-white">{g.name}</span>
                  <span className="ml-auto shrink-0 text-xs text-neutral-400">
                    {g.state === 'active' && g.activeUntilUtc ? `Reached! ${timeLeft(g.activeUntilUtc, now)}`
                      : g.state === 'waiting' ? 'Reached! Starting soon'
                      : `${num(g.progress)} / ${num(g.target)}`}
                  </span>
                </div>
                <div className="w-full h-1.5 mt-2 rounded-full bg-neutral-800 overflow-hidden">
                  <div className="h-full bg-amber-400" style={{ width: `${Math.min(100, (g.progress / Math.max(1, g.target)) * 100)}%` }} />
                </div>
              </div>
            ))}
          </div>
        )}
    </Card>
  )
}

interface KillHour { start: number; kills: number; luminance: number | null }
interface KillCharacter {
  guid: number; name: string; recent: KillHour[]; today: number; week: number; averagePerHour: number
  todayLuminance: number | null; styles: Record<string, number>
}

// Luminance runs into the billions: short on screen, in full on hover.
const short = (n: number) => n.toLocaleString(undefined, { notation: 'compact', maximumFractionDigits: 1 })

const clock = (unix: number) => new Date(unix * 1000).toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' })

const styleSplit = (styles: Record<string, number>) => {
  const total = Object.values(styles).reduce((a, b) => a + b, 0)
  return Object.entries(styles)
    .sort((a, b) => b[1] - a[1])
    .map(([name, kills]) => `${name} ${Math.round((kills / total) * 100)}%`)
    .join(', ')
}

// A null value is an hour that was not recorded: a dash, never a zero.
function HourBars({ hours, label, unit, values, color }: {
  hours: KillHour[]; label: string; unit: string; values: (number | null)[]; color: string
}) {
  const most = Math.max(1, ...values.map(v => v ?? 0))
  const last = values[values.length - 1]
  const said = (v: number | null) => v === null ? 'not recorded' : num(v)
  return (
    <div>
      <div className="flex items-end gap-0.5 h-10" role="img"
        aria-label={`${label} in each of the last ${hours.length} finished hours, oldest first: ${values.map(said).join(', ')}`}>
        {hours.map((h, i) => {
          const v = values[i]
          return (
            <div key={h.start} className="flex-1 h-full flex items-end"
              title={`${clock(h.start)}: ${v === null ? 'not recorded' : `${num(v)} ${unit}`}`}>
              {v === null
                ? <div className="w-full border-b border-dashed border-neutral-700" />
                : <div className={`w-full rounded-sm ${v > 0 ? color : 'bg-neutral-800'}`}
                    style={{ height: v > 0 ? `${Math.max(8, (v / most) * 100)}%` : '2px' }} />}
            </div>
          )
        })}
      </div>
      <div className="flex justify-between gap-2 text-[10px] text-neutral-600 mt-0.5">
        <span>{hours.length > 0 && clock(hours[0].start)}</span>
        <span>{label}, last finished hour: {hours.length > 0 ? said(last) : 0}</span>
      </div>
    </div>
  )
}

function KillRatesCard() {
  const { data, failed, reload } = useLoad<{ characters: KillCharacter[]; historyUnavailable: boolean }>('/api/character/kill-rates', REFRESH_MS)

  return (
    <Card title="Kills and luminance" icon={Swords} stale={!!data && failed && reload}>
      <p className="text-xs text-neutral-500 -mt-2">
        Kills you landed, in T10 and T11+ zones only. Luminance is what you banked from your kills and fellowship shares, anywhere.
        T11+ aug gems you have earned cost no luminance to use, so this adds to your savings. Counts finished hours; days are UTC.
      </p>
      {!data ? (failed ? <Failed what="your kill rates" retry={reload} /> : <Loading />)
        : (
          <div className="flex flex-col gap-1.5">
            {data.historyUnavailable && <p className="text-xs text-amber-300">Some hours could not be read, so these totals may be low.</p>}
            {data.characters.length === 0 && <Empty>No kills in those zones, and no kill luminance, in the last 7 days.</Empty>}
            {data.characters.map(c => (
              <div key={c.guid} className="px-3 py-2.5 rounded-lg bg-neutral-950 border border-neutral-800/80 flex flex-col gap-2">
                <span className="text-sm font-bold text-white break-all">{c.name}</span>
                <div className="grid grid-cols-2 sm:grid-cols-4 gap-2">
                  {([
                    ['Kills today (UTC)', num(c.today), num(c.today)],
                    ['Kills per hour (7 days)', num(c.averagePerHour), num(c.averagePerHour)],
                    ['Kills, 7 days', num(c.week), num(c.week)],
                    ['Lum today (UTC)', c.todayLuminance === null ? '-' : short(c.todayLuminance), c.todayLuminance === null ? 'Not recorded' : num(c.todayLuminance)],
                  ] as const).map(([label, value, full]) => (
                    <div key={label} title={full}>
                      <div className="text-lg font-black text-white leading-tight">{value}</div>
                      <div className="text-[10px] uppercase tracking-wider text-neutral-500">{label}</div>
                    </div>
                  ))}
                </div>
                <HourBars hours={c.recent} label="Kills" unit="kills" values={c.recent.map(h => h.kills)} color="bg-blue-500" />
                <HourBars hours={c.recent} label="Luminance" unit="luminance" values={c.recent.map(h => h.luminance)} color="bg-amber-400" />
                {c.week > 0 && <p className="text-xs text-neutral-400">{styleSplit(c.styles)}</p>}
              </div>
            ))}
          </div>
        )}
    </Card>
  )
}

const BANK: [string, string][] = [
  ['Luminance', 'Luminance'],
  ['Pyreals', 'Pyreals'],
  ['EnlightenedCoins', 'Enlightened Coins'],
  ['WeaklyEnlightenedCoins', 'Weakly Enlightened Coins'],
  ['LegendaryKeys', 'Legendary Keys'],
  ['MythicalKeys', 'Mythical Keys'],
]

function BankCard({ account }: { account: Load<Account> }) {
  const { data, failed, reload } = account
  return (
    <Card title="Account bank" icon={Landmark} stale={!!data && failed && reload}>
      <p className="text-xs text-neutral-500 -mt-2">Totals across all your characters.</p>
      {!data ? (failed ? <Failed what="your bank" retry={reload} /> : <Loading />)
        : (
          <dl className="flex flex-col divide-y divide-neutral-800/60">
            {BANK.map(([key, label]) => (
              <div key={key} className="flex items-baseline justify-between gap-3 py-1.5">
                <dt className="text-sm text-neutral-400">{label}</dt>
                <dd className="text-sm font-bold text-white tabular-nums break-all text-right">{num(data.bank[key] ?? 0)}</dd>
              </div>
            ))}
          </dl>
        )}
    </Card>
  )
}

function PatchNotesCard() {
  const { data, failed, reload } = useLoad<PatchNotesPaged<PatchNotePublic>>(`/api/patch-notes?page=1&pageSize=${NOTES_SHOWN}`)

  return (
    <Card title="Patch notes" icon={FileText} to="/patch-notes" toLabel="All notes" stale={!!data && failed && reload}>
      {!data ? (failed ? <Failed what="patch notes" retry={reload} /> : <Loading />)
        : data.items.length === 0 ? <Empty>No patch notes have been posted yet.</Empty>
        : (
          <div className="flex flex-col gap-1.5">
            {data.items.slice(0, NOTES_SHOWN).map(n => (
              <Link key={n.id} to={`/patch-notes/${encodeURIComponent(n.slug)}`} className={row}>
                <span className="min-w-0 flex-1 text-sm font-semibold text-white">{n.title}</span>
                <ChevronRight className="w-4 h-4 shrink-0 text-neutral-600" />
              </Link>
            ))}
          </div>
        )}
    </Card>
  )
}

/** Only appears when the connection diagnosis has found a problem; silent while loading, on errors and when all is well. */
function ConnectionCard() {
  const { data } = useLoad<{ enabled: boolean; findings: { code: string; title: string }[] }>('/api/connectionhistory/diagnosis')
  if (!data?.enabled || data.findings.length === 0) return null

  return (
    <Card title="Connection trouble" icon={AlertTriangle} to="/connection-history" toLabel="What to do">
      <ul className="flex flex-col gap-1.5">
        {data.findings.slice(0, 3).map(f => (
          <li key={f.code} className="px-3 py-2.5 rounded-lg border border-amber-500/30 bg-amber-500/5 text-sm text-white">{f.title}</li>
        ))}
      </ul>
    </Card>
  )
}

function AccountCards() {
  const account = useLoad<Account>('/api/character/dashboard', REFRESH_MS)
  return (
    <>
      <CharactersCard account={account} />
      <LiveCard />
      <KillRatesCard />
      <BankCard account={account} />
    </>
  )
}

/** The page a signed-in visitor lands on (#/dashboard). A card is left out when its page is closed to them. */
export default function Dashboard() {
  const { canAccessPage } = useAuthStore()
  // The menu asks for this number as the page opens.
  const unreadReplies = useUnreadReplies(s => s.count)

  return (
    <div className="flex-1 min-h-0 overflow-y-auto custom-scrollbar bg-neutral-950 p-4 sm:p-8 text-neutral-100">
      <div className="max-w-5xl mx-auto w-full">
        <PageHeader title="Welcome back" icon={LayoutDashboard} />
        {unreadReplies > 0 && (
          <Link to="/feedback" className="flex items-center gap-3 mb-4 px-4 py-3 rounded-xl border border-amber-500/40 bg-amber-500/10 text-sm font-semibold text-amber-200 hover:bg-amber-500/20">
            <span className="min-w-0 flex-1">
              Staff replied to {unreadReplies === 1 ? 'your report' : `${unreadReplies} of your reports`}.
            </span>
            <ChevronRight className="w-4 h-4 shrink-0" />
          </Link>
        )}
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-4 items-start">
          {canAccessPage('characters') ? <AccountCards /> : <LiveCard />}
          {canAccessPage('patch-notes') && <PatchNotesCard />}
          {canAccessPage('connection-history') && <ConnectionCard />}
        </div>
        <p className="mt-6 text-center text-sm text-neutral-500">
          Questions or trouble?{' '}
          <a href={SERVER_LINKS.discordUrl} target="_blank" rel="noopener noreferrer" className="text-blue-400 hover:text-blue-300 font-semibold">
            Join the Infinite Leaftide Discord
          </a>
        </p>
      </div>
    </div>
  )
}
