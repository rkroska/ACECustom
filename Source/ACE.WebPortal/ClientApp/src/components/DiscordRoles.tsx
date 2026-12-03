import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import {
  Activity,
  AlertTriangle,
  Calendar,
  CheckCircle2,
  ExternalLink,
  MessageCircle,
  RefreshCw,
  Save,
  Search,
  Send,
  Trash2,
  UserPlus,
  UserSearch,
  Users,
  X,
  type LucideIcon,
} from 'lucide-react'
import { api } from '../services/api'
import PageHeader from './common/PageHeader'
import Modal from './common/Modal'
import AdminToast, { type AdminToastVariant } from './common/AdminToast'
import type {
  DiscordEventPanelResult,
  DiscordMember,
  DiscordPreview,
  DiscordRoleChangeRequest,
  DiscordRoleInfo,
  DiscordRoleJob,
  DiscordRoleSettings,
  DiscordRolesStatus,
  DiscordRoster,
} from '../types/discordRoles'

/**
 * Discord Roles (admin accounts only by default): the Event role players give themselves with /event, and moving people
 * between the active Dev roles and the Retired Dev role. Every change is previewed first, then runs on the server.
 */

const API = '/api/discord-roles'

const inputClass =
  'w-full px-3 py-2 text-sm rounded-lg bg-neutral-950 border border-neutral-800 text-neutral-100 focus:outline-none focus:border-blue-500/60'
const compactSelectClass =
  'px-3 py-1.5 text-sm rounded-lg bg-neutral-950 border border-neutral-800 text-neutral-100 focus:outline-none focus:border-blue-500/60'
const buttonClass =
  'inline-flex items-center gap-2 px-3 py-1.5 text-sm rounded-lg border disabled:opacity-50 disabled:cursor-not-allowed'
const plainButton = `${buttonClass} bg-neutral-800 hover:bg-neutral-700 text-neutral-200 border-neutral-700`
const blueButton = `${buttonClass} bg-blue-600/20 hover:bg-blue-600/30 text-blue-200 border-blue-500/30`
const redButton = `${buttonClass} bg-red-600/20 hover:bg-red-600/30 text-red-200 border-red-500/30`
const greenButton = `${buttonClass} bg-emerald-600/20 hover:bg-emerald-600/30 text-emerald-200 border-emerald-500/30`

function errorText(err: unknown, fallback: string): string {
  return err instanceof Error && err.message ? err.message : fallback
}

function plural(count: number, word: string): string {
  return `${count.toLocaleString()} ${word}${count === 1 ? '' : 's'}`
}

function sameSettings(a: DiscordRoleSettings, b: DiscordRoleSettings): boolean {
  return (
    a.eventRoleId === b.eventRoleId &&
    a.retiredDevRoleId === b.retiredDevRoleId &&
    a.logChannelId === b.logChannelId &&
    a.activeDevRoleIds.join(',') === b.activeDevRoleIds.join(',')
  )
}

function Card({ title, icon: Icon, actions, children }: { title: string; icon: LucideIcon; actions?: ReactNode; children: ReactNode }) {
  return (
    <section className="rounded-xl border border-neutral-800 bg-neutral-900/50 p-5">
      <div className="flex items-center justify-between gap-3 mb-4">
        <h2 className="flex items-center gap-2 text-sm font-bold uppercase tracking-widest text-neutral-300">
          <Icon className="w-4 h-4 text-blue-400" />
          {title}
        </h2>
        {actions && <div className="flex items-center gap-2">{actions}</div>}
      </div>
      {children}
    </section>
  )
}

function RoleDot({ color }: { color: string | null }) {
  return <span className="inline-block w-2.5 h-2.5 rounded-full shrink-0" style={{ backgroundColor: color ?? '#99aab5' }} />
}

function RoleSelect({
  value,
  onChange,
  roles,
  noneLabel,
}: {
  value: string
  onChange: (id: string) => void
  roles: DiscordRoleInfo[]
  noneLabel: string
}) {
  return (
    <select value={value} onChange={(e) => onChange(e.target.value)} className={inputClass}>
      <option value="0">{noneLabel}</option>
      {roles.map((r) => (
        <option key={r.id} value={r.id} disabled={r.managed}>
          {r.name}
          {r.managed ? ' (belongs to a bot)' : !r.botCanAssign ? ' (above the bot - move the bot higher)' : ''}
        </option>
      ))}
    </select>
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

function JobPanel({
  job,
  trackingError,
  onClose,
}: {
  job: DiscordRoleJob
  trackingError: string | null
  onClose: () => void
}) {
  const percent = job.total > 0 ? Math.round((job.done / job.total) * 100) : 100
  const running = job.status === 'running'
  const unknown = job.status === 'unknown'
  return (
    <section className="rounded-xl border border-blue-500/30 bg-blue-950/20 p-5">
      <div className="flex items-center justify-between gap-3 mb-3">
        <h2 className="flex items-center gap-2 text-sm font-bold text-blue-100">
          {running ? (
            <Activity className="w-4 h-4 animate-spin" />
          ) : unknown ? (
            <AlertTriangle className="w-4 h-4" />
          ) : (
            <CheckCircle2 className="w-4 h-4" />
          )}
          {running
            ? 'Changing roles in Discord...'
            : job.status === 'failed'
              ? 'The change stopped'
              : unknown
                ? 'Outcome unknown'
                : 'Change finished'}
        </h2>
        {!running && (
          <button type="button" onClick={onClose} className="text-neutral-400 hover:text-white" aria-label="Close">
            <X className="w-4 h-4" />
          </button>
        )}
      </div>
      <div className="h-2 rounded-full bg-neutral-800 overflow-hidden mb-2">
        <div className="h-full bg-blue-500 transition-all" style={{ width: `${percent}%` }} />
      </div>
      <p className="text-sm text-neutral-300">
        {job.done.toLocaleString()} of {job.total.toLocaleString()} done: {job.changed.length.toLocaleString()} changed,{' '}
        {job.unchanged.length.toLocaleString()} already right, {job.failed.length.toLocaleString()} failed.
        {running && ' Discord limits how fast roles change, so big batches take a minute or two. You can leave this page.'}
      </p>
      {running && trackingError && (
        <p className="mt-2 text-sm text-amber-300">
          Lost contact with the server ({trackingError}). Retrying; the change itself carries on.
        </p>
      )}
      {unknown && (
        <p className="mt-2 text-sm text-amber-300">
          The server no longer has this change&apos;s record (it may have restarted), so how it ended isn&apos;t known. Press
          Refresh, check the lists (if reading them fails, the page says so: try again), and run the change again for anyone
          it missed.
        </p>
      )}
      {job.error && <p className="mt-2 text-sm text-red-300">{job.error}</p>}
      {job.failed.length > 0 && (
        <ul className="mt-3 max-h-40 overflow-y-auto text-xs text-red-200 space-y-1">
          {job.failed.map((f) => (
            <li key={f.userId}>
              {f.name}: {f.detail}
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}

function PreviewBody({ preview }: { preview: DiscordPreview }) {
  return (
    <div className="space-y-4 text-sm">
      {preview.warnings.length > 0 && (
        <Banner variant="warning">
          {preview.warnings.map((w) => (
            <p key={w}>{w}</p>
          ))}
        </Banner>
      )}
      {preview.changes.length === 0 ? (
        <p className="text-neutral-300">Nothing to change: everyone listed is already set the right way.</p>
      ) : (
        <div>
          <p className="text-neutral-300 mb-2">
            {plural(preview.changes.length, 'member')} will change. Nothing happens until you press the button below.
          </p>
          <ul className="max-h-64 overflow-y-auto rounded-lg border border-neutral-800 divide-y divide-neutral-800">
            {preview.changes.map((c) => (
              <li key={c.userId} className="px-3 py-2 flex flex-wrap items-center gap-x-3 gap-y-1">
                <span className="text-neutral-100">{c.name}</span>
                {c.remove.map((r) => (
                  <span key={`-${r}`} className="text-xs text-red-300">
                    - {r}
                  </span>
                ))}
                {c.add.map((r) => (
                  <span key={`+${r}`} className="text-xs text-emerald-300">
                    + {r}
                  </span>
                ))}
              </li>
            ))}
          </ul>
        </div>
      )}
      {preview.unchanged.length > 0 && (
        <details className="text-neutral-400">
          <summary className="cursor-pointer">{plural(preview.unchanged.length, 'member')} left as they are</summary>
          <ul className="mt-2 max-h-32 overflow-y-auto text-xs space-y-1">
            {preview.unchanged.map((u) => (
              <li key={u.userId}>
                {u.name}: {u.reason}
              </li>
            ))}
          </ul>
        </details>
      )}
      {(preview.notFound.length > 0 || preview.ambiguous.length > 0) && (
        <Banner variant="warning">
          {preview.notFound.length > 0 && (
            <p>
              Not found in the Discord server, so left out: <span className="font-mono">{preview.notFound.join(', ')}</span>
            </p>
          )}
          {preview.ambiguous.map((a) => (
            <p key={a.text} className="mt-1">
              &quot;{a.text}&quot; matches more than one person ({a.matches.join(', ')}), so it was left out. Use their
              @username or ID instead.
            </p>
          ))}
        </Banner>
      )}
    </div>
  )
}

function MemberRoles({
  member,
  roles,
  disabled,
  onGive,
  onTake,
  onMakeActive,
}: {
  member: DiscordMember
  /** The server's roles, highest first. */
  roles: DiscordRoleInfo[]
  disabled: boolean
  onGive: (roleId: string) => void
  onTake: (roleId: string) => void
  onMakeActive?: () => void
}) {
  const [giveRoleId, setGiveRoleId] = useState('')
  const held = roles.filter((r) => member.roleIds.includes(r.id))
  const givable = roles.filter((r) => r.botCanAssign && !member.roleIds.includes(r.id))
  // after a change the member may already hold the picked role: then nothing is picked
  const picked = givable.some((r) => r.id === giveRoleId && !r.administrator) ? giveRoleId : ''
  return (
    <div className="px-4 py-3 text-sm space-y-2">
      <div className="flex items-center gap-3">
        <span className="flex-1 text-neutral-100 font-medium">
          {member.label}
          {member.isBot && <span className="ml-2 text-xs text-neutral-500">(bot - left alone)</span>}
        </span>
        {onMakeActive && (
          <button onClick={onMakeActive} disabled={disabled} className={greenButton}>
            Make active dev
          </button>
        )}
      </div>
      <div className="flex flex-wrap items-center gap-2">
        {held.length === 0 && <span className="text-xs text-neutral-500">No roles.</span>}
        {held.map((r) => (
          <span
            key={r.id}
            className="inline-flex items-center gap-1.5 px-2 py-0.5 rounded-full border border-neutral-700 bg-neutral-900 text-xs text-neutral-200"
          >
            <RoleDot color={r.color} />
            {r.name}
            {r.botCanAssign && !member.isBot && (
              <button
                type="button"
                onClick={() => onTake(r.id)}
                disabled={disabled}
                aria-label={`Take ${r.name} from ${member.label}`}
                className="text-neutral-500 hover:text-red-300 disabled:opacity-50"
              >
                <X className="w-3 h-3" />
              </button>
            )}
          </span>
        ))}
      </div>
      {!member.isBot && (
        <div className="flex items-center gap-2">
          <select
            value={picked}
            onChange={(e) => setGiveRoleId(e.target.value)}
            className={compactSelectClass}
            aria-label={`Role to give ${member.label}`}
          >
            <option value="">Give a role...</option>
            {givable.map((r) => (
              <option key={r.id} value={r.id} disabled={r.administrator}>
                {r.name}
                {r.administrator ? ' (Administrator - give it in Discord)' : r.riskyPermissions.length > 0 ? ' (moderator permissions)' : ''}
              </option>
            ))}
          </select>
          <button onClick={() => picked && onGive(picked)} disabled={disabled || !picked} className={blueButton}>
            Give
          </button>
        </div>
      )}
    </div>
  )
}

interface PendingChange {
  title: string
  request: DiscordRoleChangeRequest
  preview: DiscordPreview
  /** Runs once the change has started: clears the selection or pasted list it came from. */
  onStarted?: () => void
}

export default function DiscordRoles() {
  const [status, setStatus] = useState<DiscordRolesStatus | null>(null)
  const [roster, setRoster] = useState<DiscordRoster | null>(null)
  const [isLoading, setIsLoading] = useState(false)
  const [rosterLoading, setRosterLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [rosterError, setRosterError] = useState<string | null>(null)
  const [toast, setToast] = useState<{ message: string; variant: AdminToastVariant } | null>(null)

  const [form, setForm] = useState<DiscordRoleSettings | null>(null)
  const [savingSettings, setSavingSettings] = useState(false)

  const [selected, setSelected] = useState<Set<string>>(new Set())
  const [filter, setFilter] = useState('')
  const [lookupText, setLookupText] = useState('')
  const [searchText, setSearchText] = useState('')
  const [searchResults, setSearchResults] = useState<DiscordMember[] | null>(null)
  const [searching, setSearching] = useState(false)
  const [activateRoleId, setActivateRoleId] = useState('')
  const [bulkAction, setBulkAction] = useState<'add-role' | 'remove-role'>('add-role')
  const [bulkRoleId, setBulkRoleId] = useState('')
  const [bulkText, setBulkText] = useState('')
  const [bulkEveryone, setBulkEveryone] = useState(false)
  const lastQuery = useRef('')
  const searchSeq = useRef(0)

  const [panelChannelId, setPanelChannelId] = useState('')
  const [panelUrl, setPanelUrl] = useState<string | null>(null)
  const [postingPanel, setPostingPanel] = useState(false)

  const [busy, setBusy] = useState(false)
  const [pending, setPending] = useState<PendingChange | null>(null)
  const [job, setJob] = useState<DiscordRoleJob | null>(null)
  const [pollError, setPollError] = useState<string | null>(null)
  const [pollRetry, setPollRetry] = useState(0)
  // changes that ended (or were dismissed): never re-attached, and reported once
  const finishedJobs = useRef<Set<string>>(new Set())
  const dismissToast = useCallback(() => setToast(null), [])

  const loadStatus = useCallback(async (): Promise<DiscordRolesStatus | null> => {
    setIsLoading(true)
    setError(null)
    try {
      const data = await api.get<DiscordRolesStatus>(`${API}/status`)
      setStatus(data)
      if (data) setForm(data.settings)
      return data
    } catch (err) {
      setError(errorText(err, 'Failed to load the Discord status.'))
      return null
    } finally {
      setIsLoading(false)
    }
  }, [])

  const loadRoster = useCallback(async () => {
    setRosterLoading(true)
    setRosterError(null)
    try {
      const data = await api.get<DiscordRoster>(`${API}/roster`)
      setRoster(data)
      setSelected(new Set())
    } catch (err) {
      setRosterError(errorText(err, 'Failed to read the members from Discord.'))
    } finally {
      setRosterLoading(false)
    }
  }, [])

  const runSearch = useCallback(async (q: string) => {
    const seq = ++searchSeq.current
    // the newest search asked for, set before the answer comes: the refresh after a change repeats this one, never an older one
    lastQuery.current = q
    setSearching(true)
    try {
      const results = await api.get<DiscordMember[]>(`${API}/members/search?q=${encodeURIComponent(q)}`)
      if (seq !== searchSeq.current) return
      setSearchResults(results ?? [])
    } catch (err) {
      if (seq === searchSeq.current) setToast({ message: errorText(err, 'The search failed.'), variant: 'error' })
    } finally {
      if (seq === searchSeq.current) setSearching(false)
    }
  }, [])

  // Refresh reads everything again, the last member search included (its role chips can be out of date too)
  const refresh = useCallback(async () => {
    const data = await loadStatus()
    if (!data?.connected) return
    await loadRoster()
    if (lastQuery.current) await runSearch(lastQuery.current)
  }, [loadStatus, loadRoster, runSearch])

  useEffect(() => {
    refresh()
  }, [refresh])

  // pick up a change that was already running (another tab, or a reload) - but not one that already ended here
  useEffect(() => {
    const runningId = status?.runningJobId
    if (!runningId || job || finishedJobs.current.has(runningId)) return
    api
      .get<DiscordRoleJob>(`${API}/jobs/${runningId}`)
      .then((found) => {
        if (found) setJob(found)
      })
      .catch(() => undefined)
  }, [status?.runningJobId, job])

  // follow a running change once a second. A failed request is not a failed change: keep the last state the server
  // reported, say contact was lost, and try again. Only the server ends the job (or 404s: it no longer knows it).
  useEffect(() => {
    if (!job || job.status !== 'running') return
    const timer = window.setTimeout(async () => {
      try {
        const next = await api.get<DiscordRoleJob>(`${API}/jobs/${job.id}`)
        setPollError(null)
        if (next) setJob(next)
        else setPollRetry((n) => n + 1)
      } catch (err) {
        if ((err as { code?: unknown } | null)?.code === '404') {
          // the record is gone (a restart): the change may have finished or been cut off - say so, don't call it failed
          setPollError(null)
          setJob({ ...job, status: 'unknown' })
        } else {
          setPollError(errorText(err, 'no answer'))
          setPollRetry((n) => n + 1)
        }
      }
    }, pollError ? 5000 : 1000)
    return () => window.clearTimeout(timer)
  }, [job, pollRetry, pollError])

  // when a change finishes: say so and read the members again
  useEffect(() => {
    if (!job || job.status === 'running' || finishedJobs.current.has(job.id)) return
    finishedJobs.current.add(job.id)
    const failed = job.failed.length
    setToast({
      message:
        job.status === 'failed'
          ? `The change stopped: ${job.error ?? 'unknown error'}`
          : job.status === 'unknown'
            ? 'Lost track of the change: the server no longer has its record. Press Refresh and check the members.'
            : `Done: ${job.changed.length} changed, ${job.unchanged.length} already right, ${failed} failed.`,
      variant: job.status !== 'finished' || failed > 0 ? 'warning' : 'success',
    })
    loadRoster()
    if (lastQuery.current) runSearch(lastQuery.current)
  }, [job, loadRoster, runSearch])

  const roles = useMemo(() => status?.roles ?? [], [status])
  const settings = status?.settings ?? null
  const roleById = useMemo(() => new Map<string, DiscordRoleInfo>(roles.map((r) => [r.id, r])), [roles])
  const roleName = (id: string) => roleById.get(id)?.name ?? id
  const activeRoleIds = settings?.activeDevRoleIds ?? []
  // a Make active role that is no longer an active Dev role (Settings changed) falls back to the default, the first one
  const activatePicked = activeRoleIds.slice(1).includes(activateRoleId) ? activateRoleId : ''
  const jobRunning = job?.status === 'running'
  // a role picked for "many people" that was deleted, can't be handed out any more, or is Administrator while giving
  const bulkRole = roles.find((r) => r.id === bulkRoleId && r.botCanAssign && !(bulkAction === 'add-role' && r.administrator))
  const bulkPicked = bulkRole?.id ?? ''

  const activeShown = useMemo(() => {
    const q = filter.trim().toLowerCase()
    const list = roster?.active ?? []
    return q ? list.filter((m) => m.label.toLowerCase().includes(q)) : list
  }, [roster, filter])

  const allShownSelected = activeShown.length > 0 && activeShown.every((m) => selected.has(m.id))

  const toggle = (id: string) =>
    setSelected((prev) => {
      const next = new Set(prev)
      if (next.has(id)) next.delete(id)
      else next.add(id)
      return next
    })

  const toggleAllShown = () =>
    setSelected((prev) => {
      const next = new Set(prev)
      for (const m of activeShown) {
        if (allShownSelected) next.delete(m.id)
        else next.add(m.id)
      }
      return next
    })

  const saveSettings = async () => {
    if (!form) return
    setSavingSettings(true)
    try {
      const data = await api.put<DiscordRolesStatus>(`${API}/settings`, form)
      if (data) {
        setStatus(data)
        setForm(data.settings)
      }
      setToast({ message: 'Settings saved.', variant: 'success' })
      await loadRoster()
    } catch (err) {
      setToast({ message: errorText(err, 'Saving the settings failed.'), variant: 'error' })
    } finally {
      setSavingSettings(false)
    }
  }

  const registerCommand = async () => {
    setBusy(true)
    try {
      const data = await api.post<DiscordRolesStatus>(`${API}/event-command`)
      if (data) setStatus(data)
      setToast(
        data?.commandsScopeUrl
          ? { message: 'Discord still refused /event; see the problems list.', variant: 'warning' }
          : data?.eventCommandActive
            ? { message: '/event is registered.', variant: 'success' }
            : { message: '/event is off: no Event role is picked.', variant: 'success' },
      )
    } catch (err) {
      setToast({ message: errorText(err, 'Syncing /event failed.'), variant: 'error' })
    } finally {
      setBusy(false)
    }
  }

  const preview = async (request: DiscordRoleChangeRequest, title: string, onStarted?: () => void) => {
    setBusy(true)
    try {
      const result = await api.post<DiscordPreview>(`${API}/preview`, request)
      if (result) setPending({ title, request, preview: result, onStarted })
    } catch (err) {
      setToast({ message: errorText(err, 'The preview failed.'), variant: 'error' })
    } finally {
      setBusy(false)
    }
  }

  const confirmPending = async (): Promise<boolean> => {
    if (!pending || pending.preview.userIds.length === 0) return true
    try {
      const started = await api.post<DiscordRoleJob>(`${API}/jobs`, {
        action: pending.request.action,
        userIds: pending.preview.userIds,
        roleId: pending.request.roleId,
        planKey: pending.preview.planKey,
      })
      if (started) setJob(started)
      pending.onStarted?.()
      return true
    } catch (err) {
      setToast({ message: errorText(err, 'Starting the change failed.'), variant: 'error' })
      return false
    }
  }

  const search = () => {
    const q = searchText.trim()
    if (q) runSearch(q)
  }

  const postPanel = async () => {
    if (!panelChannelId) return
    setPostingPanel(true)
    try {
      const result = await api.post<DiscordEventPanelResult>(`${API}/event-panel`, { channelId: panelChannelId })
      setPanelUrl(result?.messageUrl ?? null)
      setToast({ message: 'Posted the Join/Leave Event buttons.', variant: 'success' })
    } catch (err) {
      setToast({ message: errorText(err, 'Posting the buttons failed.'), variant: 'error' })
    } finally {
      setPostingPanel(false)
    }
  }

  const activateRequest = (member: DiscordMember): DiscordRoleChangeRequest => ({
    action: 'activate',
    userIds: [member.id],
    roleId: activatePicked || undefined,
  })

  const devRolesText = (member: DiscordMember) => {
    const names = member.roleIds.filter((id) => activeRoleIds.includes(id)).map(roleName)
    return names.join(', ')
  }

  const settingsChanged = form !== null && settings !== null && !sameSettings(form, settings)
  const retiredRoleSet = settings !== null && settings.retiredDevRoleId !== '0'
  const devRolesSet = activeRoleIds.length > 0
  const eventRoleSet = settings !== null && settings.eventRoleId !== '0'

  return (
    <div className="p-6 space-y-6 max-w-6xl">
      <PageHeader title="Discord Roles" icon={MessageCircle}>
        <button onClick={refresh} disabled={isLoading || rosterLoading} className={plainButton}>
          <RefreshCw className={`w-4 h-4 ${isLoading || rosterLoading ? 'animate-spin' : ''}`} />
          Refresh
        </button>
      </PageHeader>

      {error && <Banner variant="error">{error}</Banner>}

      {job && <JobPanel job={job} trackingError={pollError} onClose={() => setJob(null)} />}

      {status && (
        <Card title="Bot" icon={MessageCircle}>
          <div className="space-y-3 text-sm">
            {status.connected ? (
              <p className="text-neutral-300">
                Connected to <span className="text-white font-medium">{status.guildName}</span> as{' '}
                <span className="text-white font-medium">{status.botName}</span>.{' '}
                {status.eventCommandActive ? (
                  <span className="text-emerald-300">Players can use /event join and /event leave.</span>
                ) : (
                  <span className="text-neutral-400">/event is off until an Event role is picked under Settings.</span>
                )}
              </p>
            ) : (
              <p className="text-neutral-300">The Discord bot isn&apos;t connected.</p>
            )}
            <p className="text-xs text-neutral-500">
              {status.everyAdminAccount
                ? 'Every Admin account can use this page (setting discord_roles_admin_characters is *).'
                : `Only the Admin accounts of ${status.adminCharacters.join(', ')} can use this page (setting discord_roles_admin_characters).`}
            </p>
            {status.problems.length > 0 && (
              <Banner variant="warning">
                <div className="flex items-start gap-2">
                  <AlertTriangle className="w-4 h-4 mt-0.5 shrink-0" />
                  <ul className="space-y-1">
                    {status.problems.map((p) => (
                      <li key={p}>{p}</li>
                    ))}
                  </ul>
                </div>
              </Banner>
            )}
            {status.connected && (
              <div className="flex flex-wrap items-center gap-3">
                {status.commandsScopeUrl && (
                  <a href={status.commandsScopeUrl} target="_blank" rel="noreferrer" className={blueButton}>
                    <ExternalLink className="w-4 h-4" />
                    Give the bot the applications.commands scope
                  </a>
                )}
                <button
                  onClick={registerCommand}
                  disabled={busy}
                  className={plainButton}
                  title="Registers /event while an Event role is picked, removes it when none is"
                >
                  Sync /event command
                </button>
              </div>
            )}
          </div>
        </Card>
      )}

      {status?.connected && form && (
        <Card
          title="Settings"
          icon={Save}
          actions={
            <button onClick={saveSettings} disabled={savingSettings || !settingsChanged} className={blueButton}>
              <Save className="w-4 h-4" />
              {savingSettings ? 'Saving...' : 'Save'}
            </button>
          }
        >
          <div className="grid gap-5 md:grid-cols-2 text-sm">
            <label className="space-y-1.5">
              <span className="text-neutral-400">Event role (players give it to themselves)</span>
              <RoleSelect
                value={form.eventRoleId}
                onChange={(id) => setForm({ ...form, eventRoleId: id })}
                roles={roles}
                noneLabel="None - /event is off"
              />
            </label>
            <label className="space-y-1.5">
              <span className="text-neutral-400">Retired Dev role</span>
              <RoleSelect
                value={form.retiredDevRoleId}
                onChange={(id) => setForm({ ...form, retiredDevRoleId: id })}
                roles={roles}
                noneLabel="Not picked"
              />
            </label>
            <div className="space-y-1.5">
              <span className="text-neutral-400">
                Active Dev roles (retiring takes all of these away; the first ticked is what &quot;Make active&quot; gives)
              </span>
              <div className="max-h-56 overflow-y-auto rounded-lg border border-neutral-800 bg-neutral-950 divide-y divide-neutral-900">
                {roles
                  .filter((r) => !r.managed)
                  .map((r) => {
                    const index = form.activeDevRoleIds.indexOf(r.id)
                    return (
                      <label key={r.id} className="flex items-center gap-2 px-3 py-1.5 cursor-pointer hover:bg-neutral-900">
                        <input
                          type="checkbox"
                          checked={index >= 0}
                          onChange={() =>
                            setForm({
                              ...form,
                              activeDevRoleIds:
                                index >= 0
                                  ? form.activeDevRoleIds.filter((id) => id !== r.id)
                                  : [...form.activeDevRoleIds, r.id],
                            })
                          }
                        />
                        <RoleDot color={r.color} />
                        <span className="text-neutral-200">{r.name}</span>
                        {index === 0 && <span className="text-xs text-blue-300">(given by Make active)</span>}
                        {!r.botCanAssign && <span className="text-xs text-amber-300">(above the bot)</span>}
                      </label>
                    )
                  })}
              </div>
            </div>
            <label className="space-y-1.5">
              <span className="text-neutral-400">Record of changes goes to</span>
              <select
                value={form.logChannelId}
                onChange={(e) => setForm({ ...form, logChannelId: e.target.value })}
                className={inputClass}
              >
                <option value="0">
                  {status.auditChannelName
                    ? `The admin audit channel (#${status.auditChannelName})`
                    : 'The admin audit channel (not set in Config.js: nothing is posted)'}
                </option>
                {status.channels.map((c) => (
                  <option key={c.id} value={c.id}>
                    #{c.name}
                  </option>
                ))}
              </select>
              <span className="block text-xs text-neutral-500">
                Every change also shows in Discord&apos;s own audit log with the portal account that made it.
              </span>
            </label>
          </div>
          {settingsChanged && <p className="mt-4 text-xs text-amber-300">Unsaved changes.</p>}
        </Card>
      )}

      {status?.connected && rosterError && <Banner variant="error">{rosterError}</Banner>}

      {status?.connected && roster && (
        <>
          <Card
            title={`Active devs (${roster.active.length.toLocaleString()})`}
            icon={Users}
            actions={
              <button
                onClick={() =>
                  preview(
                    { action: 'retire', userIds: [...selected] },
                    `Retire ${plural(selected.size, 'dev')}`,
                    () => setSelected(new Set()),
                  )
                }
                disabled={selected.size === 0 || busy || jobRunning || !retiredRoleSet}
                className={redButton}
              >
                <Trash2 className="w-4 h-4" />
                Retire selected ({selected.size})
              </button>
            }
          >
            {!devRolesSet || !retiredRoleSet ? (
              <p className="text-sm text-neutral-400">Pick the Retired Dev role and the active Dev role(s) under Settings first.</p>
            ) : (
              <>
                <p className="text-sm text-neutral-400 mb-3">
                  Everyone with {activeRoleIds.map(roleName).join(' or ')}. Tick the ones who aren&apos;t active any more and
                  press Retire selected: they lose every active Dev role and get {roleName(settings?.retiredDevRoleId ?? '')}.
                </p>
                <div className="flex items-center gap-3 mb-3">
                  <input
                    value={filter}
                    onChange={(e) => setFilter(e.target.value)}
                    placeholder="Filter by name"
                    aria-label="Filter the active devs by name"
                    className={`${inputClass} max-w-xs`}
                  />
                  <label className="flex items-center gap-2 text-sm text-neutral-300 cursor-pointer">
                    <input type="checkbox" checked={allShownSelected} onChange={toggleAllShown} />
                    Select all shown
                  </label>
                </div>
                <div className="max-h-96 overflow-y-auto rounded-lg border border-neutral-800 divide-y divide-neutral-800">
                  {activeShown.length === 0 && (
                    <p className="px-4 py-6 text-center text-sm text-neutral-500">
                      {roster.active.length === 0 ? 'Nobody has an active Dev role.' : 'Nobody matches the filter.'}
                    </p>
                  )}
                  {activeShown.map((m) => (
                    <label key={m.id} className="flex items-center gap-3 px-4 py-2 text-sm cursor-pointer hover:bg-neutral-900/60">
                      <input type="checkbox" checked={selected.has(m.id)} onChange={() => toggle(m.id)} />
                      <span className="flex-1 text-neutral-100">{m.label}</span>
                      <span className="text-xs text-neutral-400">{devRolesText(m)}</span>
                      {settings && m.roleIds.includes(settings.retiredDevRoleId) && (
                        <span className="text-xs text-amber-300">also Retired Dev</span>
                      )}
                    </label>
                  ))}
                </div>
                <p className="mt-2 text-xs text-neutral-500">
                  Read {plural(roster.memberCount, 'member')} from Discord at {new Date(roster.fetchedAt).toLocaleTimeString()}.
                </p>
              </>
            )}
          </Card>

          <Card title="Retire by name or ID" icon={UserSearch}>
            <p className="text-sm text-neutral-400 mb-3">
              For retired devs who no longer hold a Dev role (or anyone not in the list above). Paste @mentions, user IDs,
              usernames or display names, separated by commas or new lines. You&apos;ll see who matched before anything
              changes.
            </p>
            <textarea
              value={lookupText}
              onChange={(e) => setLookupText(e.target.value)}
              rows={4}
              placeholder={'oldDevOne, 123456789012345678\nSome Display Name'}
              aria-label="People to retire: mentions, user IDs, usernames or display names"
              className={`${inputClass} font-mono`}
            />
            <div className="mt-3">
              <button
                onClick={() => preview({ action: 'retire', lookup: lookupText }, 'Retire from a list', () => setLookupText(''))}
                disabled={!lookupText.trim() || busy || jobRunning || !retiredRoleSet || !devRolesSet}
                className={redButton}
              >
                <Search className="w-4 h-4" />
                Preview
              </button>
            </div>
          </Card>

          <Card
            title={`Retired devs (${roster.retired.length.toLocaleString()})`}
            icon={Users}
            actions={
              activeRoleIds.length > 1 ? (
                <select
                  value={activatePicked}
                  onChange={(e) => setActivateRoleId(e.target.value)}
                  className={compactSelectClass}
                  aria-label="Role Make active gives"
                >
                  <option value="">Make active gives {roleName(activeRoleIds[0])}</option>
                  {activeRoleIds.slice(1).map((id) => (
                    <option key={id} value={id}>
                      Make active gives {roleName(id)}
                    </option>
                  ))}
                </select>
              ) : undefined
            }
          >
            {!retiredRoleSet ? (
              <p className="text-sm text-neutral-400">Pick the Retired Dev role under Settings first.</p>
            ) : roster.retired.length === 0 ? (
              <p className="text-sm text-neutral-500">Nobody has the {roleName(settings?.retiredDevRoleId ?? '')} role yet.</p>
            ) : (
              <div className="max-h-96 overflow-y-auto rounded-lg border border-neutral-800 divide-y divide-neutral-800">
                {roster.retired.map((m) => (
                  <div key={m.id} className="flex items-center gap-3 px-4 py-2 text-sm">
                    <span className="flex-1 text-neutral-200">{m.label}</span>
                    <button
                      onClick={() => preview(activateRequest(m), `Make ${m.label} an active dev`)}
                      disabled={busy || jobRunning || !devRolesSet}
                      className={greenButton}
                    >
                      Make active
                    </button>
                  </div>
                ))}
              </div>
            )}
          </Card>

          <Card title="Find a member: change their roles" icon={UserPlus}>
            <p className="text-sm text-neutral-400 mb-3">
              Find anyone in the Discord server by the start of their username or nickname, or by user ID. Take a role away
              with its x, give one from the list, or make them an active dev. Every change is previewed first.
            </p>
            <form
              className="flex items-center gap-3"
              onSubmit={(e) => {
                e.preventDefault()
                search()
              }}
            >
              <input
                value={searchText}
                onChange={(e) => setSearchText(e.target.value)}
                placeholder="Username, nickname or ID"
                aria-label="Find a member by username, nickname or user ID"
                className={`${inputClass} max-w-xs`}
              />
              <button type="submit" disabled={!searchText.trim() || searching} className={plainButton}>
                <Search className="w-4 h-4" />
                {searching ? 'Searching...' : 'Search'}
              </button>
            </form>
            {searchResults && (
              <div className="mt-3 rounded-lg border border-neutral-800 divide-y divide-neutral-800">
                {searchResults.length === 0 && <p className="px-4 py-3 text-sm text-neutral-500">Nobody found.</p>}
                {searchResults.map((m) => (
                  <MemberRoles
                    key={m.id}
                    member={m}
                    roles={roles}
                    disabled={busy || jobRunning}
                    onGive={(roleId) =>
                      preview({ action: 'add-role', userIds: [m.id], roleId }, `Give ${roleName(roleId)} to ${m.label}`)
                    }
                    onTake={(roleId) =>
                      preview({ action: 'remove-role', userIds: [m.id], roleId }, `Take ${roleName(roleId)} from ${m.label}`)
                    }
                    onMakeActive={
                      devRolesSet && !m.isBot
                        ? () => preview(activateRequest(m), `Make ${m.label} an active dev`)
                        : undefined
                    }
                  />
                ))}
              </div>
            )}
          </Card>

          <Card title="Give or take a role for many people" icon={Users}>
            <p className="text-sm text-neutral-400 mb-3">
              Paste @mentions, user IDs, usernames or display names, separated by commas or new lines. You&apos;ll see who
              matched before anything changes.
            </p>
            <div className="flex flex-wrap items-center gap-3 mb-3">
              <select
                value={bulkAction}
                onChange={(e) => setBulkAction(e.target.value === 'remove-role' ? 'remove-role' : 'add-role')}
                className={compactSelectClass}
                aria-label="Give or take away"
              >
                <option value="add-role">Give</option>
                <option value="remove-role">Take away</option>
              </select>
              <select
                value={bulkPicked}
                onChange={(e) => setBulkRoleId(e.target.value)}
                className={compactSelectClass}
                aria-label="Role to give or take away"
              >
                <option value="">Pick a role</option>
                {roles
                  .filter((r) => r.botCanAssign)
                  .map((r) => {
                    const blocked = bulkAction === 'add-role' && r.administrator
                    return (
                      <option key={r.id} value={r.id} disabled={blocked}>
                        {r.name}
                        {blocked ? ' (Administrator - give it in Discord)' : ''}
                      </option>
                    )
                  })}
              </select>
            </div>
            {bulkAction === 'remove-role' && (
              <label className="flex items-center gap-2 mb-3 text-sm text-neutral-300 cursor-pointer">
                <input type="checkbox" checked={bulkEveryone} onChange={(e) => setBulkEveryone(e.target.checked)} />
                Everyone who has it (for example an old Event role after Settings changed it)
              </label>
            )}
            {!(bulkAction === 'remove-role' && bulkEveryone) && (
              <textarea
                value={bulkText}
                onChange={(e) => setBulkText(e.target.value)}
                rows={4}
                placeholder={'someone, 123456789012345678\nAnother Display Name'}
                aria-label="People to give the role to or take it from"
                className={`${inputClass} font-mono`}
              />
            )}
            <div className="mt-3">
              <button
                onClick={() =>
                  bulkAction === 'remove-role' && bulkEveryone
                    ? preview(
                        { action: 'remove-role', roleId: bulkPicked, allWithRole: true },
                        `Take ${roleName(bulkPicked)} away from everyone who has it`,
                        () => setBulkEveryone(false),
                      )
                    : preview(
                        { action: bulkAction, roleId: bulkPicked, lookup: bulkText },
                        `${bulkAction === 'add-role' ? 'Give' : 'Take away'} ${roleName(bulkPicked)}`,
                        () => setBulkText(''),
                      )
                }
                disabled={
                  !bulkPicked || (!(bulkAction === 'remove-role' && bulkEveryone) && !bulkText.trim()) || busy || jobRunning
                }
                className={blueButton}
              >
                <Search className="w-4 h-4" />
                Preview
              </button>
            </div>
          </Card>

          <Card title="Event role" icon={Calendar}>
            {!eventRoleSet ? (
              <p className="text-sm text-neutral-400">Pick the Event role under Settings to switch /event on.</p>
            ) : (
              <div className="space-y-5 text-sm">
                <p className="text-neutral-300">
                  {plural(roster.eventCount, 'member')} {roster.eventCount === 1 ? 'has' : 'have'} the{' '}
                  {roleName(settings?.eventRoleId ?? '')} role. Players add or drop it with /event join and /event leave, or
                  the buttons below.
                </p>
                <div>
                  <p className="text-neutral-400 mb-2">Post the Join Event / Leave Event buttons in a channel:</p>
                  <div className="flex flex-wrap items-center gap-3">
                    <select
                      value={panelChannelId}
                      onChange={(e) => setPanelChannelId(e.target.value)}
                      aria-label="Channel for the Join/Leave Event buttons"
                      className={`${inputClass} max-w-xs`}
                    >
                      <option value="">Pick a channel</option>
                      {status.channels.map((c) => (
                        <option key={c.id} value={c.id}>
                          #{c.name}
                        </option>
                      ))}
                    </select>
                    <button onClick={postPanel} disabled={!panelChannelId || postingPanel} className={blueButton}>
                      <Send className="w-4 h-4" />
                      {postingPanel ? 'Posting...' : 'Post buttons'}
                    </button>
                    {panelUrl && (
                      <a href={panelUrl} target="_blank" rel="noreferrer" className="inline-flex items-center gap-1 text-blue-300 hover:text-blue-200">
                        <ExternalLink className="w-4 h-4" />
                        Open in Discord
                      </a>
                    )}
                  </div>
                </div>
                <div>
                  <p className="text-neutral-400 mb-2">After an event, take the role off everyone who has it:</p>
                  <button
                    onClick={() =>
                      preview({ action: 'remove-event', allEventMembers: true }, 'Remove the Event role from everyone')
                    }
                    disabled={roster.eventCount === 0 || busy || jobRunning}
                    className={redButton}
                  >
                    <Trash2 className="w-4 h-4" />
                    Remove from everyone ({roster.eventCount.toLocaleString()})
                  </button>
                </div>
              </div>
            )}
          </Card>
        </>
      )}

      <Modal
        isOpen={pending !== null}
        onClose={() => setPending(null)}
        title={pending?.title ?? ''}
        type="confirm"
        maxWidth="2xl"
        cancelLabel={pending && pending.preview.userIds.length > 0 ? 'Cancel' : 'Close'}
        confirmLabel={pending ? `Change ${plural(pending.preview.userIds.length, 'member')}` : 'Change'}
        onConfirm={pending && pending.preview.userIds.length > 0 ? confirmPending : undefined}
      >
        {pending && <PreviewBody preview={pending.preview} />}
      </Modal>

      {toast && <AdminToast message={toast.message} variant={toast.variant} onDismiss={dismissToast} />}
    </div>
  )
}
