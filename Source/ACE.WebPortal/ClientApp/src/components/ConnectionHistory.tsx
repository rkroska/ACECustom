import { useEffect, useState } from 'react'
import { Wifi, Loader, AlertTriangle, Server, Gamepad2, UserRound, Router, HelpCircle } from 'lucide-react'
import { api } from '../services/api'
import ConnectionDiagnosisCard from './ConnectionDiagnosisCard'

interface Entry {
  time: string
  kind: string
  title: string
  explanation: string
  side: 'connection' | 'game' | 'account' | 'server' | 'unknown'
  character: string | null
  ip: string | null
  beforeLogin: boolean
  serverWide: boolean
  tip: string
  othersDropped: number | null
  crowdNote: string | null
}

interface HistoryResponse {
  enabled: boolean
  yourIp: string | null
  days?: number
  entries: Entry[]
}

const SIDES: Record<Entry['side'], { label: string; className: string; Icon: typeof Wifi }> = {
  connection: { label: 'Your connection', className: 'text-amber-300 bg-amber-500/10 border-amber-500/20', Icon: Router },
  game: { label: 'Your game', className: 'text-sky-300 bg-sky-500/10 border-sky-500/20', Icon: Gamepad2 },
  account: { label: 'Your account', className: 'text-violet-300 bg-violet-500/10 border-violet-500/20', Icon: UserRound },
  server: { label: 'Server', className: 'text-red-300 bg-red-500/10 border-red-500/20', Icon: Server },
  unknown: { label: 'Unknown', className: 'text-neutral-300 bg-neutral-500/10 border-neutral-500/20', Icon: HelpCircle },
}

const RANGES = [1, 3, 7, 14]

// one plain sentence over the whole period: how many of the player's own disconnects fell on each side
function summarize(entries: Entry[], days: number) {
  // a stuck-loading rescue is not a disconnect: the player stayed online, so it gets its own count
  const own = entries.filter(e => !e.beforeLogin && !e.serverWide && e.kind !== 'StuckLoading')
  const stuck = entries.filter(e => e.kind === 'StuckLoading').length
  const restarts = entries.filter(e => e.serverWide).length
  const period = days === 1 ? 'the last 24 hours' : `the last ${days} days`
  if (own.length === 0 && restarts === 0 && stuck === 0) return null
  const counts: Record<string, number> = {}
  for (const e of own) counts[e.side] = (counts[e.side] ?? 0) + 1
  const parts: string[] = []
  const add = (n: number | undefined, label: string) => { if (n) parts.push(`${n} ${label}`) }
  add(counts.connection, 'from your connection')
  add(counts.game, 'from your game closing')
  add(counts.account, 'about your account')
  add(counts.server, 'from the server')
  add(counts.unknown, 'with no known cause')
  const total = `${own.length} disconnect${own.length === 1 ? '' : 's'}`
  const restartText = restarts ? ` The server restarted ${restarts} time${restarts === 1 ? '' : 's'}.` : ''
  const stuckText = stuck ? ` The server moved you in ${stuck} time${stuck === 1 ? '' : 's'} when your game was stuck loading.` : ''
  const shared = own.filter(e => (e.othersDropped ?? 0) >= 5).length
  const sharedText = shared ? ` ${shared} of your drops happened while many other players dropped too, which points at the server or the internet between you, not your home.` : ''
  return `In ${period}: ${total}${parts.length ? ` (${parts.join(', ')})` : ''}.${restartText}${stuckText}${sharedText}`
}

function formatTime(iso: string) {
  const d = new Date(iso.endsWith('Z') ? iso : iso + 'Z')
  return d.toLocaleString(undefined, { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit' })
}

export default function ConnectionHistory() {
  const [days, setDays] = useState(7)
  const [data, setData] = useState<HistoryResponse | null>(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    setLoading(true)
    setError(null)
    setData(null)   // never show the previous range's entries under the new range (or under an error)
    api.get<HistoryResponse>(`/api/connectionhistory?days=${days}`)
      .then(res => { if (!cancelled) setData(res) })
      .catch(err => { if (!cancelled) setError(err instanceof Error ? err.message : 'Could not load connection history.') })
      .finally(() => { if (!cancelled) setLoading(false) })
    return () => { cancelled = true }
  }, [days])

  const entries = data?.entries ?? []
  const summary = data?.enabled ? summarize(entries, data.days ?? days) : null

  return (
    <div className="flex-1 flex flex-col min-h-0 overflow-hidden">
      <div className="flex-1 overflow-y-auto custom-scrollbar p-4 sm:p-6 lg:p-8 space-y-6 max-w-5xl mx-auto w-full">
        <div className="flex flex-col md:flex-row md:items-center justify-between gap-4 border-b border-neutral-800 pb-5">
          <div>
            <h1 className="text-2xl font-bold text-white flex items-center gap-3">
              <Wifi className="w-7 h-7 text-sky-400" />
              Connection History
            </h1>
            <p className="text-sm text-neutral-400 mt-1">
              Why your connections ended, as the server saw it, so you can tell a problem on your side from one on ours.
            </p>
          </div>
          <div className="flex gap-1 rounded-xl border border-neutral-800 bg-neutral-950 p-1">
            {RANGES.map(r => (
              <button
                key={r}
                onClick={() => setDays(r)}
                className={`px-3 py-1.5 text-xs font-semibold rounded-lg transition-colors ${days === r ? 'bg-sky-500/20 text-sky-300' : 'text-neutral-400 hover:text-neutral-200'}`}
              >
                {r === 1 ? '24 h' : `${r} days`}
              </button>
            ))}
          </div>
        </div>

        <ConnectionDiagnosisCard />

        {error && (
          <div className="rounded-xl border border-red-500/20 bg-red-500/5 text-red-400 text-sm p-4 flex items-center gap-3">
            <AlertTriangle className="w-5 h-5 flex-shrink-0" />
            <span>{error}</span>
          </div>
        )}

        {data && !data.enabled && (
          <div className="rounded-xl border border-neutral-800 bg-neutral-950/40 text-neutral-400 text-sm p-4">
            Connection history is turned off on this server.
          </div>
        )}

        {!loading && summary && (
          <div className="rounded-xl border border-sky-500/20 bg-sky-500/5 text-sky-200 text-sm p-4">
            {summary}
          </div>
        )}

        {loading ? (
          <div className="flex flex-col items-center justify-center py-20 text-neutral-500 gap-3">
            <Loader className="w-8 h-8 animate-spin text-sky-400" />
            <span className="text-sm">Loading your connections...</span>
          </div>
        ) : data?.enabled && entries.length === 0 ? (
          <div className="text-center py-20 border border-dashed border-neutral-800 rounded-2xl bg-neutral-950/20">
            <Wifi className="w-12 h-12 text-neutral-600 mx-auto mb-3" />
            <h3 className="text-sm font-bold text-neutral-300 uppercase tracking-wider">Nothing recorded</h3>
            <p className="text-xs text-neutral-500 mt-1">No disconnects for your account in this period.</p>
          </div>
        ) : (
          <ul className="space-y-3">
            {entries.map((e, i) => {
              const side = SIDES[e.side] ?? SIDES.unknown
              return (
                <li key={`${e.time}-${i}`} className="rounded-2xl border border-neutral-800 bg-neutral-950/40 p-4">
                  <div className="flex flex-wrap items-center gap-2 justify-between">
                    <div className="flex items-center gap-2 min-w-0">
                      <span className={`inline-flex items-center gap-1.5 text-[11px] font-semibold uppercase tracking-wider px-2 py-0.5 rounded-full border ${side.className}`}>
                        <side.Icon className="w-3.5 h-3.5" />
                        {side.label}
                      </span>
                      <span className="text-sm font-semibold text-neutral-100 truncate">{e.title}</span>
                    </div>
                    <span className="text-xs text-neutral-500 tabular-nums">{formatTime(e.time)}</span>
                  </div>
                  <p className="text-sm text-neutral-300 mt-2">{e.explanation}</p>
                  {e.crowdNote && (
                    <p className={`text-sm mt-2 ${(e.othersDropped ?? 0) >= 5 ? 'text-red-300' : 'text-neutral-400'}`}>{e.crowdNote}</p>
                  )}
                  {e.tip && <p className="text-sm text-emerald-300/90 mt-2">What you can do: {e.tip}</p>}
                  <div className="flex flex-wrap gap-x-4 gap-y-1 mt-2 text-xs text-neutral-500">
                    {e.character && <span>Character: <span className="text-neutral-300">{e.character}</span></span>}
                    {e.ip && <span>From: <span className="text-neutral-300 tabular-nums">{e.ip}</span></span>}
                    {e.beforeLogin && <span>Before login, from your current address ({data?.yourIp})</span>}
                    {e.serverWide && <span>Affected everyone online</span>}
                  </div>
                </li>
              )
            })}
          </ul>
        )}
      </div>
    </div>
  )
}
