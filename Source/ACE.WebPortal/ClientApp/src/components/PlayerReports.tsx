import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import {
  AlertTriangle,
  ChevronDown,
  ChevronRight,
  Clock,
  ExternalLink,
  Gamepad2,
  ListChecks,
  Loader2,
  MessageSquare,
  Paperclip,
  Play,
  RefreshCw,
  Save,
  Settings2,
  ShieldCheck,
  Users,
  type LucideIcon,
} from 'lucide-react'
import { api } from '../services/api'
import PageHeader from './common/PageHeader'
import AdminToast, { type AdminToastVariant } from './common/AdminToast'
import type {
  PlayerReport,
  PlayerReportChannelOption,
  PlayerReportEvidence,
  PlayerReportItem,
  PlayerReportListItem,
  PlayerReportSettings,
  PlayerReportSeverity,
  PlayerReportsStatus,
} from '../types/playerReports'

/**
 * Player Reports (admin accounts only): once a day the server's Discord bot reads what players wrote in a few Discord channels,
 * Claude turns it into action items ranked most critical first, and they are listed here with the messages behind each one.
 */

const API = '/api/player-reports'

const SEVERITIES: PlayerReportSeverity[] = ['critical', 'high', 'medium', 'low']

const severityLabel: Record<PlayerReportSeverity, string> = {
  critical: 'Critical',
  high: 'High',
  medium: 'Medium',
  low: 'Low',
}

const severityBadge: Record<PlayerReportSeverity, string> = {
  critical: 'bg-red-500/15 text-red-300 border-red-500/30',
  high: 'bg-orange-500/15 text-orange-300 border-orange-500/30',
  medium: 'bg-amber-500/10 text-amber-200 border-amber-500/25',
  low: 'bg-neutral-700/30 text-neutral-300 border-neutral-600/40',
}

const severityEdge: Record<PlayerReportSeverity, string> = {
  critical: 'border-l-red-500',
  high: 'border-l-orange-500',
  medium: 'border-l-amber-400',
  low: 'border-l-neutral-600',
}

const inputClass =
  'w-full px-3 py-2 text-sm rounded-lg bg-neutral-950 border border-neutral-800 text-neutral-100 focus:outline-none focus:border-blue-500/60'
const buttonClass =
  'inline-flex items-center gap-2 px-3 py-1.5 text-sm rounded-lg border disabled:opacity-50 disabled:cursor-not-allowed'
const plainButton = `${buttonClass} bg-neutral-800 hover:bg-neutral-700 text-neutral-200 border-neutral-700`
const blueButton = `${buttonClass} bg-blue-600/20 hover:bg-blue-600/30 text-blue-200 border-blue-500/30`

function errorText(err: unknown, fallback: string): string {
  return err instanceof Error && err.message ? err.message : fallback
}

function plural(count: number, word: string, many?: string): string {
  return `${count.toLocaleString()} ${count === 1 ? word : many ?? `${word}s`}`
}

function isSeverity(value: string): value is PlayerReportSeverity {
  return (SEVERITIES as string[]).includes(value)
}

/** "Dec 11, 6:05 AM" in the viewer's own time zone. */
function when(iso: string | null | undefined): string {
  if (!iso) return ''
  const d = new Date(iso)
  return Number.isNaN(d.getTime())
    ? ''
    : d.toLocaleString(undefined, { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' })
}

/** A UTC hour as the viewer's local time today, e.g. 11 -> "6:00 AM". */
function hourLabel(hourUtc: number): string {
  const now = new Date()
  const d = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate(), hourUtc))
  return d.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' })
}

function minutesSince(iso: string | null | undefined): number | null {
  if (!iso) return null
  const t = new Date(iso).getTime()
  return Number.isNaN(t) ? null : Math.max(0, Math.round((Date.now() - t) / 60000))
}

function sameSettings(a: PlayerReportSettings, b: PlayerReportSettings): boolean {
  return (
    a.enabled === b.enabled &&
    a.hourUtc === b.hourUtc &&
    a.windowHours === b.windowHours &&
    a.model === b.model &&
    a.maxChars === b.maxChars &&
    a.channels.join(',') === b.channels.join(',')
  )
}

/** The form's channels: the ids of the channels the setting matches, in the server's channel order. */
function selectedChannelIds(status: PlayerReportsStatus): string[] {
  return status.channels.filter((c) => c.selected).map((c) => c.id)
}

function Card({ title, icon: Icon, actions, children }: { title: string; icon: LucideIcon; actions?: ReactNode; children: ReactNode }) {
  return (
    <section className="rounded-xl border border-neutral-800 bg-neutral-900/50 p-5">
      <div className="flex flex-wrap items-center justify-between gap-3 mb-4">
        <h2 className="flex items-center gap-2 text-sm font-bold uppercase tracking-widest text-neutral-300">
          <Icon className="w-4 h-4 text-blue-400" />
          {title}
        </h2>
        {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
      </div>
      {children}
    </section>
  )
}

function Banner({ variant, children }: { variant: 'error' | 'warning' | 'info'; children: ReactNode }) {
  const styles = {
    error: 'bg-red-500/10 border-red-500/20 text-red-200',
    warning: 'bg-amber-500/10 border-amber-500/20 text-amber-100',
    info: 'bg-blue-500/10 border-blue-500/20 text-blue-100',
  }
  return <div className={`px-4 py-3 rounded-lg border text-sm leading-relaxed ${styles[variant]}`}>{children}</div>
}

function SeverityBadge({ severity }: { severity: PlayerReportSeverity }) {
  return (
    <span className={`px-2 py-0.5 rounded-md border text-[10px] font-bold uppercase tracking-wider ${severityBadge[severity]}`}>
      {severityLabel[severity]}
    </span>
  )
}

function EvidenceLine({ message }: { message: PlayerReportEvidence }) {
  return (
    <li className="py-2 border-t border-neutral-800/70 first:border-t-0">
      <div className="flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-neutral-500">
        <span className="font-semibold text-neutral-300">{message.author}</span>
        {message.staff && (
          <span className="inline-flex items-center gap-1 text-emerald-300">
            <ShieldCheck className="w-3 h-3" /> staff
          </span>
        )}
        {message.inGame && (
          <span className="inline-flex items-center gap-1 text-sky-300">
            <Gamepad2 className="w-3 h-3" /> in game
          </span>
        )}
        <span>{message.place}</span>
        <span>{when(message.timeUtc)}</span>
        {message.url && (
          <a
            href={message.url}
            target="_blank"
            rel="noopener noreferrer"
            className="inline-flex items-center gap-1 text-blue-400 hover:text-blue-300"
          >
            Open in Discord <ExternalLink className="w-3 h-3" />
          </a>
        )}
      </div>
      <p className="mt-1 text-sm text-neutral-300 whitespace-pre-wrap break-words">
        {message.text}
        {message.hasAttachment && (
          <span className="inline-flex items-center gap-1 ml-2 text-xs text-neutral-500">
            <Paperclip className="w-3 h-3" /> attachment
          </span>
        )}
      </p>
    </li>
  )
}

function ItemCard({ item }: { item: PlayerReportItem }) {
  const [open, setOpen] = useState(false)
  const severity: PlayerReportSeverity = isSeverity(item.severity) ? item.severity : 'medium'
  const shown = open ? item.evidence : item.evidence.slice(0, 2)
  const people =
    item.reporters > 0 ? plural(item.reporters, 'player') : 'staff only'

  return (
    <article className={`rounded-xl border border-neutral-800 border-l-4 ${severityEdge[severity]} bg-neutral-900/60 p-4`}>
      <div className="flex flex-wrap items-start gap-3">
        <span className="text-lg font-black text-neutral-500 tabular-nums w-8 shrink-0">#{item.rank}</span>
        <div className="flex-1 min-w-0 space-y-2">
          <div className="flex flex-wrap items-center gap-2">
            <SeverityBadge severity={severity} />
            <span className="px-2 py-0.5 rounded-md bg-neutral-800 text-[10px] font-semibold uppercase tracking-wider text-neutral-400">
              {item.category}
            </span>
            <span className="inline-flex items-center gap-1 text-xs text-neutral-400">
              <Users className="w-3.5 h-3.5" /> {people}, {plural(item.mentions, 'message')}
            </span>
            {item.staffAware && (
              <span className="inline-flex items-center gap-1 text-xs text-emerald-300">
                <ShieldCheck className="w-3.5 h-3.5" /> staff already replied
              </span>
            )}
          </div>
          <h3 className="text-base font-bold text-white leading-snug">{item.title}</h3>
          {item.summary && <p className="text-sm text-neutral-300 leading-relaxed">{item.summary}</p>}
          {item.action && (
            <p className="text-sm text-neutral-200 leading-relaxed">
              <span className="font-semibold text-blue-300">What to do: </span>
              {item.action}
            </p>
          )}
          {item.evidence.length > 0 && (
            <div className="rounded-lg border border-neutral-800 bg-neutral-950/50 px-3 py-1">
              <ul>
                {shown.map((m) => (
                  <EvidenceLine key={m.ref} message={m} />
                ))}
              </ul>
              {item.evidence.length > 2 && (
                <button
                  type="button"
                  onClick={() => setOpen((o) => !o)}
                  className="inline-flex items-center gap-1 py-2 text-xs text-blue-400 hover:text-blue-300"
                >
                  {open ? <ChevronDown className="w-3.5 h-3.5" /> : <ChevronRight className="w-3.5 h-3.5" />}
                  {open
                    ? 'Show fewer messages'
                    : `Show all ${plural(item.evidence.length, 'message')}${
                        item.mentions > item.evidence.length ? ` (of ${item.mentions.toLocaleString()})` : ''
                      }`}
                </button>
              )}
            </div>
          )}
        </div>
      </div>
    </article>
  )
}

function ReportView({ report }: { report: PlayerReport }) {
  const [filter, setFilter] = useState<PlayerReportSeverity | 'all'>('all')
  const counts = useMemo(() => {
    const c: Record<PlayerReportSeverity, number> = { critical: 0, high: 0, medium: 0, low: 0 }
    for (const item of report.items) if (isSeverity(item.severity)) c[item.severity] += 1
    return c
  }, [report])
  const items = filter === 'all' ? report.items : report.items.filter((i) => i.severity === filter)

  const channels = report.channels
    .map((c) => {
      const threads = c.threads > 0 ? `, ${plural(c.threads, 'thread')}` : ''
      return `${c.name} (${c.messagesRead.toLocaleString()}${threads})`
    })
    .join(', ')

  return (
    <div className="space-y-4">
      <div className="text-xs text-neutral-500 leading-relaxed">
        Covers {when(report.windowStartUtc)} to {when(report.windowEndUtc)}. Read {plural(report.messagesRead, 'message')} from{' '}
        {channels || 'no channels'}
        {report.messagesSent > 0 && (
          <>
            ; {report.messagesSent.toLocaleString()} sent to {report.model} ({report.inputTokens.toLocaleString()} input and{' '}
            {report.outputTokens.toLocaleString()} output tokens)
          </>
        )}
        . {report.trigger === 'daily' ? 'Daily report' : `Made with Run now by ${report.requestedBy ?? 'an admin'}`}
        {report.seconds > 0 ? ` in ${Math.round(report.seconds)} s` : ''}.
      </div>

      {report.overview && (
        <p className="text-sm text-neutral-200 leading-relaxed rounded-lg border border-neutral-800 bg-neutral-950/40 px-4 py-3">
          {report.overview}
        </p>
      )}

      {report.items.length > 0 && (
        <div className="flex flex-wrap items-center gap-2">
          <button
            type="button"
            onClick={() => setFilter('all')}
            className={`px-3 py-1 rounded-full border text-xs ${
              filter === 'all' ? 'border-blue-500/50 bg-blue-600/20 text-blue-100' : 'border-neutral-700 text-neutral-400 hover:text-neutral-200'
            }`}
          >
            All {report.items.length}
          </button>
          {SEVERITIES.filter((s) => counts[s] > 0).map((s) => (
            <button
              key={s}
              type="button"
              onClick={() => setFilter(s)}
              className={`px-3 py-1 rounded-full border text-xs ${
                filter === s ? severityBadge[s] : 'border-neutral-700 text-neutral-400 hover:text-neutral-200'
              }`}
            >
              {severityLabel[s]} {counts[s]}
            </button>
          ))}
        </div>
      )}

      {report.items.length === 0 ? (
        <p className="text-sm text-neutral-400">No action items in this report.</p>
      ) : (
        <div className="space-y-3">
          {items.map((item) => (
            <ItemCard key={`${report.id}-${item.rank}`} item={item} />
          ))}
        </div>
      )}

      {report.notes.length > 0 && (
        <div className="space-y-1">
          <div className="text-[10px] font-bold uppercase tracking-wider text-neutral-500">Notes</div>
          <ul className="list-disc pl-5 text-xs text-neutral-400 space-y-1">
            {report.notes.map((note, i) => (
              <li key={i}>{note}</li>
            ))}
          </ul>
        </div>
      )}
    </div>
  )
}

function ChannelPicker({
  channels,
  selected,
  onToggle,
}: {
  channels: PlayerReportChannelOption[]
  selected: Set<string>
  onToggle: (id: string) => void
}) {
  const groups = useMemo(() => {
    const map = new Map<string, PlayerReportChannelOption[]>()
    for (const c of channels) {
      const key = c.category ?? 'No category'
      const list = map.get(key) ?? []
      list.push(c)
      map.set(key, list)
    }
    return Array.from(map.entries())
  }, [channels])

  if (channels.length === 0) return <p className="text-sm text-neutral-500">The bot can't see any channels right now.</p>

  return (
    <div className="max-h-72 overflow-auto rounded-lg border border-neutral-800 bg-neutral-950/50 p-3 space-y-3">
      {groups.map(([category, list]) => (
        <div key={category}>
          <div className="text-[10px] font-bold uppercase tracking-wider text-neutral-500 mb-1">{category}</div>
          <div className="grid grid-cols-1 sm:grid-cols-2 gap-1">
            {list.map((c) => (
              <label key={c.id} className="flex items-center gap-2 text-sm text-neutral-200 cursor-pointer">
                <input type="checkbox" checked={selected.has(c.id)} onChange={() => onToggle(c.id)} className="rounded border-neutral-700" />
                <span>#{c.name}</span>
                {c.forum && <span className="text-xs text-neutral-500">(forum)</span>}
                {!c.canRead && <span className="text-xs text-amber-300">(bot can't read)</span>}
              </label>
            ))}
          </div>
        </div>
      ))}
    </div>
  )
}

export default function PlayerReports() {
  const [status, setStatus] = useState<PlayerReportsStatus | null>(null)
  const [reports, setReports] = useState<PlayerReportListItem[]>([])
  const [selectedId, setSelectedId] = useState<number | null>(null)
  const [report, setReport] = useState<PlayerReport | null>(null)
  /** Bumped by Refresh so the chosen report is fetched again even when the choice didn't change. */
  const [reportReload, setReportReload] = useState(0)
  const [error, setError] = useState<string | null>(null)
  const [reportError, setReportError] = useState<string | null>(null)
  const [isLoading, setIsLoading] = useState(false)
  const [isStarting, setIsStarting] = useState(false)
  const [isSaving, setIsSaving] = useState(false)
  const [showSettings, setShowSettings] = useState(false)
  const [form, setForm] = useState<PlayerReportSettings | null>(null)
  const [savedForm, setSavedForm] = useState<PlayerReportSettings | null>(null)
  const [toast, setToast] = useState<{ message: string; variant: AdminToastVariant } | null>(null)
  /** The report Run now started, followed until the server says it ended: its number, and the server instance it belongs
   *  to (the numbers start again at 1 when the server restarts). */
  const [waitingForRun, setWaitingForRun] = useState<{ run: number; instance: string } | null>(null)
  const wasRunning = useRef(false)
  /** Status answers are shown in the order their requests were sent: an answer to a request sent before the one already
   *  shown (a Refresh sent just before Run now, say) is out of date, and is dropped. A change (Save, Run now) drops every
   *  request sent before its answer came: the server may have read those before the change. */
  const statusAsked = useRef(0)
  const statusShown = useRef(0)
  const shownStatus = useRef<PlayerReportsStatus | null>(null)
  const dismissToast = useCallback(() => setToast(null), [])

  /** Shows a status answer unless a newer one is already shown. asked: the number its request got from statusAsked. */
  const showStatus = useCallback((asked: number, data: PlayerReportsStatus): boolean => {
    if (asked <= statusShown.current) return false
    statusShown.current = asked
    shownStatus.current = data
    setStatus(data)
    return true
  }, [])

  /** The form follows the server only when asked (first load, Refresh, after Save), so polling never wipes an edit. */
  const resetForm = useCallback((data: PlayerReportsStatus) => {
    const next = { ...data.settings, channels: selectedChannelIds(data) }
    setForm(next)
    setSavedForm(next)
  }, [])

  /** Asks for the status. Returns the newest status shown afterwards (this answer, or a newer one already shown); null when
   *  the request failed. */
  const loadStatus = useCallback(async (): Promise<PlayerReportsStatus | null> => {
    const asked = ++statusAsked.current
    try {
      const data = await api.get<PlayerReportsStatus>(`${API}/status`)
      if (data && showStatus(asked, data)) setError(null)
      return shownStatus.current
    } catch (err) {
      setError(errorText(err, 'Failed to load the Player Reports status.'))
      return null
    }
  }, [showStatus])

  /** Shows a change's own answer (Save, Run now). Every status request sent so far is dropped (it may have been read before
   *  the change, and nothing may poll to correct it), then a fresh status is asked for, read after the change. */
  const showChangedStatus = useCallback(
    (data: PlayerReportsStatus) => {
      statusShown.current = statusAsked.current
      shownStatus.current = data
      setStatus(data)
      void loadStatus()
    },
    [loadStatus],
  )

  /** Reloads the list. select: show that report (when it's listed); otherwise keep the current choice, or the newest. */
  const loadReports = useCallback(async (select: number | null) => {
    try {
      const list = (await api.get<PlayerReportListItem[]>(API)) ?? []
      setReports(list)
      setSelectedId((current) => {
        if (select !== null && list.some((r) => r.id === select)) return select
        if (current !== null && list.some((r) => r.id === current)) return current
        return list[0]?.id ?? null
      })
    } catch (err) {
      setError(errorText(err, 'Failed to load the reports.'))
    }
  }, [])

  const refresh = useCallback(async () => {
    setIsLoading(true)
    const data = await loadStatus()
    if (data) {
      resetForm(data)
      wasRunning.current = data.running
    }
    await loadReports(null)
    setReportReload((n) => n + 1)
    setIsLoading(false)
  }, [loadStatus, loadReports, resetForm])

  useEffect(() => {
    void refresh()
  }, [refresh])

  // the chosen report (again after Refresh, even when the choice is the same)
  useEffect(() => {
    if (selectedId === null) {
      setReport(null)
      return
    }
    let cancelled = false
    setReportError(null)
    api
      .get<PlayerReport>(`${API}/${selectedId}`)
      .then((data) => {
        if (!cancelled) setReport(data)
      })
      .catch((err) => {
        if (!cancelled) {
          setReport(null)
          setReportError(errorText(err, 'Failed to load the report.'))
        }
      })
    return () => {
      cancelled = true
    }
  }, [selectedId, reportReload])

  // while a report is being made (or Run now's report hasn't been seen to end), ask every 3 seconds: a failed request
  // doesn't stop the asking
  const polling = (status?.running ?? false) || waitingForRun !== null
  useEffect(() => {
    if (!polling) return
    const timer = window.setInterval(() => {
      void loadStatus()
    }, 3000)
    return () => window.clearInterval(timer)
  }, [polling, loadStatus])

  // when Run now's report ends: show it, or say why it failed (by that report's own outcome, never the latest one's)
  useEffect(() => {
    if (!status) return
    if (waitingForRun !== null) {
      if (status.serverInstance !== waitingForRun.instance) {
        // the server restarted: its report numbers started again, so they say nothing about this report
        setWaitingForRun(null)
        setToast({
          message: "The server restarted, so this page can't tell how the report went. Check the list, or press Run now to try again.",
          variant: 'warning',
        })
        void loadReports(null)
      } else if (status.runsFinished >= waitingForRun.run) {
        setWaitingForRun(null)
        const outcome = status.recentRuns.find((r) => r.run === waitingForRun.run)
        if (!outcome) {
          setToast({ message: 'The report ended, but the server no longer says how it went. Check the list.', variant: 'warning' })
          void loadReports(null)
        } else if (outcome.ok) {
          setToast({ message: 'The new report is ready.', variant: 'success' })
          void loadReports(outcome.reportId)
        } else {
          setToast({ message: `The report failed: ${outcome.error ?? 'see the server log'}`, variant: 'error' })
        }
      }
    } else if (wasRunning.current && !status.running) {
      // a report ended while the page was open (the daily one, or one another admin started): list it
      void loadReports(null)
    }
    wasRunning.current = status.running
  }, [status, waitingForRun, loadReports])

  const runNow = async () => {
    setIsStarting(true)
    try {
      const data = await api.post<PlayerReportsStatus>(`${API}/run`)
      if (data) {
        // the run is known by its number and server instance, whatever status answers come after this
        if (typeof data.startedRun === 'number') setWaitingForRun({ run: data.startedRun, instance: data.serverInstance })
        wasRunning.current = data.running
        showChangedStatus(data)
      }
    } catch (err) {
      setToast({ message: errorText(err, 'The report could not be started.'), variant: 'error' })
    } finally {
      setIsStarting(false)
    }
  }

  const saveSettings = async () => {
    if (!form) return
    setIsSaving(true)
    try {
      const data = await api.put<PlayerReportsStatus>(`${API}/settings`, form)
      if (data) {
        showChangedStatus(data)
        resetForm(data)
      }
      if (data?.settingsSavePending) {
        setToast({
          message: "Settings applied, but saving them to the database isn't confirmed yet. The server keeps trying every few minutes.",
          variant: 'warning',
        })
      } else {
        setToast({ message: 'Settings saved.', variant: 'success' })
      }
    } catch (err) {
      setToast({ message: errorText(err, 'The settings could not be saved.'), variant: 'error' })
    } finally {
      setIsSaving(false)
    }
  }

  const toggleChannel = (id: string) => {
    if (!form || !status) return
    const chosen = new Set(form.channels)
    if (chosen.has(id)) chosen.delete(id)
    else chosen.add(id)
    // keep the server's channel order
    setForm({ ...form, channels: status.channels.filter((c) => chosen.has(c.id)).map((c) => c.id) })
  }

  const dirty = form !== null && savedForm !== null && !sameSettings(form, savedForm)
  const hours = useMemo(() => Array.from({ length: 24 }, (_, h) => h), [])
  const running = status?.running ?? false
  const runningMinutes = minutesSince(status?.runningSinceUtc)
  const canRun = !!status && status.connected && status.apiKeySet && !running && waitingForRun === null

  return (
    <div className="p-6 space-y-6 max-w-6xl">
      <PageHeader title="Player Reports" icon={ListChecks}>
        <button type="button" onClick={() => void refresh()} disabled={isLoading} className={plainButton}>
          <RefreshCw className={`w-4 h-4 ${isLoading ? 'animate-spin' : ''}`} /> Refresh
        </button>
        <button type="button" onClick={() => void runNow()} disabled={!canRun || isStarting} className={blueButton}>
          {running || isStarting || waitingForRun !== null ? <Loader2 className="w-4 h-4 animate-spin" /> : <Play className="w-4 h-4" />} Run now
        </button>
      </PageHeader>

      <p className="text-sm text-neutral-400 leading-relaxed -mt-3">
        What players report on Discord, turned into action items by Claude and ranked most critical first. Each item links to the
        messages it is based on.
      </p>

      {error && <Banner variant="error">{error}</Banner>}

      {status && (
        <div className="space-y-3">
          {running && (
            <Banner variant="info">
              <span className="inline-flex items-center gap-2">
                <Loader2 className="w-4 h-4 animate-spin" />
                Making a report{status.runningFor ? ` (${status.runningFor})` : ''}: {status.runningStep ?? 'working'}
                {runningMinutes !== null && runningMinutes > 0 ? `, ${plural(runningMinutes, 'minute')} so far` : ''}. It shows up here when it's
                done.
              </span>
            </Banner>
          )}
          {status.problems.map((p) => (
            <Banner key={p} variant="warning">
              {p}
            </Banner>
          ))}
          {!running && status.lastError && (
            <Banner variant="error">
              The last report failed ({when(status.lastErrorUtc)}): {status.lastError}
            </Banner>
          )}
          <div className="flex flex-wrap items-center gap-x-6 gap-y-2 text-sm text-neutral-400">
            <span className="inline-flex items-center gap-2">
              <Clock className="w-4 h-4 text-neutral-500" />
              {status.settings.enabled ? (
                <>
                  Daily report at {hourLabel(status.settings.hourUtc)} your time ({String(status.settings.hourUtc).padStart(2, '0')}:00 UTC)
                  {status.nextRunUtc && !running
                    ? new Date(status.nextRunUtc).getTime() <= Date.now()
                      ? ', due now (within 5 minutes)'
                      : `, next ${when(status.nextRunUtc)}`
                    : ''}
                </>
              ) : (
                <>The daily report is off: turn it on under Settings. Run now works either way.</>
              )}
            </span>
            {status.connected && status.guildName && (
              <span className="inline-flex items-center gap-2">
                <MessageSquare className="w-4 h-4 text-neutral-500" /> {status.guildName}
              </span>
            )}
          </div>
        </div>
      )}

      <Card
        title="Report"
        icon={ListChecks}
        actions={
          reports.length > 0 && (
            <select
              aria-label="Report to show"
              value={selectedId ?? ''}
              onChange={(e) => setSelectedId(Number(e.target.value))}
              className="px-3 py-1.5 text-sm rounded-lg bg-neutral-950 border border-neutral-800 text-neutral-100 focus:outline-none focus:border-blue-500/60"
            >
              {reports.map((r) => (
                <option key={r.id} value={r.id}>
                  {when(r.createdUtc)} - {r.trigger === 'daily' ? 'daily' : 'run now'} - {plural(r.itemCount, 'item')}
                  {r.criticalCount > 0 ? `, ${r.criticalCount} critical` : ''}
                  {r.highCount > 0 ? `, ${r.highCount} high` : ''}
                </option>
              ))}
            </select>
          )
        }
      >
        {reportError && <Banner variant="error">{reportError}</Banner>}
        {!reportError && reports.length === 0 && (
          <p className="text-sm text-neutral-400">
            No reports yet. Press Run now for the first one, or turn on the daily report under Settings.
          </p>
        )}
        {!reportError && selectedId !== null && (report?.id === selectedId ? (
          <ReportView key={report.id} report={report} />
        ) : (
          <p className="inline-flex items-center gap-2 text-sm text-neutral-400">
            <Loader2 className="w-4 h-4 animate-spin" /> Loading the report...
          </p>
        ))}
      </Card>

      <Card
        title="Settings"
        icon={Settings2}
        actions={
          <button type="button" onClick={() => setShowSettings((s) => !s)} className={plainButton}>
            {showSettings ? <ChevronDown className="w-4 h-4" /> : <ChevronRight className="w-4 h-4" />}
            {showSettings ? 'Hide' : 'Show'}
          </button>
        }
      >
        {!showSettings && status && (
          <p className="text-sm text-neutral-400">
            Reads {plural(status.settings.windowHours, 'hour')} of messages from{' '}
            {status.channels.filter((c) => c.selected).map((c) => `#${c.name}`).join(', ') || 'no channels'} with{' '}
            {status.settings.model}. Claude API key: {status.apiKeySet ? `set (${status.apiKeySource})` : 'not set'}.
          </p>
        )}
        {showSettings && status && form && (
          <div className="space-y-5">
            <label className="flex items-center gap-2 text-sm text-neutral-200 cursor-pointer">
              <input
                type="checkbox"
                checked={form.enabled}
                onChange={(e) => setForm({ ...form, enabled: e.target.checked })}
                className="rounded border-neutral-700"
              />
              Make a report every day
            </label>

            <div className="grid grid-cols-1 md:grid-cols-3 gap-4">
              <div>
                <label htmlFor="player-reports-hour" className="block text-[10px] font-bold text-neutral-500 uppercase tracking-wider mb-1.5">
                  Time of day
                </label>
                <select
                  id="player-reports-hour"
                  value={form.hourUtc}
                  onChange={(e) => setForm({ ...form, hourUtc: Number(e.target.value) })}
                  className={inputClass}
                >
                  {hours.map((h) => (
                    <option key={h} value={h}>
                      {hourLabel(h)} your time ({String(h).padStart(2, '0')}:00 UTC)
                    </option>
                  ))}
                </select>
              </div>
              <div>
                <label htmlFor="player-reports-window" className="block text-[10px] font-bold text-neutral-500 uppercase tracking-wider mb-1.5">
                  Hours of messages read
                </label>
                <input
                  id="player-reports-window"
                  type="number"
                  min={1}
                  max={status.maxWindowHours}
                  value={form.windowHours}
                  onChange={(e) => setForm({ ...form, windowHours: Number(e.target.value) })}
                  className={inputClass}
                />
              </div>
              <div>
                <label htmlFor="player-reports-model" className="block text-[10px] font-bold text-neutral-500 uppercase tracking-wider mb-1.5">
                  Claude model
                </label>
                <input
                  id="player-reports-model"
                  list="player-report-models"
                  value={form.model}
                  onChange={(e) => setForm({ ...form, model: e.target.value.trim() })}
                  className={inputClass}
                />
                <datalist id="player-report-models">
                  {status.suggestedModels.map((m) => (
                    <option key={m} value={m} />
                  ))}
                </datalist>
              </div>
            </div>

            <div>
              <label htmlFor="player-reports-size" className="block text-[10px] font-bold text-neutral-500 uppercase tracking-wider mb-1.5">
                Size limit (characters of messages sent to Claude)
              </label>
              <input
                id="player-reports-size"
                type="number"
                min={status.minChars}
                max={status.maxChars}
                step={10000}
                value={form.maxChars}
                onChange={(e) => setForm({ ...form, maxChars: Number(e.target.value) })}
                className={`${inputClass} md:w-72`}
              />
              <p className="mt-1 text-xs text-neutral-500">
                About 4 characters to a token, so {form.maxChars.toLocaleString()} is roughly{' '}
                {Math.round(form.maxChars / 4).toLocaleString()} input tokens per report. Past it, very short chatter, then messages
                with no sign of a problem, then the oldest are left out.
              </p>
            </div>

            <fieldset>
              <legend className="text-[10px] font-bold text-neutral-500 uppercase tracking-wider mb-1.5">Channels read</legend>
              <ChannelPicker channels={status.channels} selected={new Set(form.channels)} onToggle={toggleChannel} />
              <p className="mt-1 text-xs text-neutral-500">
                Open threads and forum posts in these channels are read too. In-game chat the bot mirrors to Discord (in the
                chat channels Config.js names) counts as the player's own message.
              </p>
              {status.missingChannels.length > 0 && (
                <p className="mt-1 text-xs text-amber-300">
                  Not found: {status.missingChannels.join(', ')}. Saving drops them.
                </p>
              )}
            </fieldset>

            <div className="text-xs text-neutral-500 leading-relaxed space-y-1">
              <p>
                Claude API key: {status.apiKeySet ? `set (${status.apiKeySource})` : 'not set'}. It lives in Config.js
                (Anthropic.ApiKey) and is never shown here.
              </p>
              <p>
                The messages are sent to Anthropic's Claude API. Reports keep quotes of them and are kept{' '}
                {status.keepDays > 0 ? `${plural(status.keepDays, 'day')}` : 'forever'}. That isn't set here: use{' '}
                <code>/modifylong player_reports_keep_days &lt;days&gt;</code> (0 keeps them all).
              </p>
            </div>

            <div className="flex flex-wrap items-center gap-3">
              <button type="button" onClick={() => void saveSettings()} disabled={!dirty || isSaving} className={blueButton}>
                <Save className="w-4 h-4" /> {isSaving ? 'Saving...' : 'Save settings'}
              </button>
              {dirty && (
                <button type="button" onClick={() => savedForm && setForm(savedForm)} className={plainButton}>
                  Undo changes
                </button>
              )}
              {dirty && form.channels.length === 0 && (
                <span className="inline-flex items-center gap-1 text-xs text-amber-300">
                  <AlertTriangle className="w-3.5 h-3.5" /> Pick at least one channel.
                </span>
              )}
            </div>
          </div>
        )}
      </Card>

      {toast && <AdminToast message={toast.message} variant={toast.variant} onDismiss={dismissToast} />}
    </div>
  )
}
