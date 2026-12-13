import { useCallback, useEffect, useRef, useState } from 'react'
import { Bug } from 'lucide-react'
import { useSearchParams } from 'react-router-dom'
import { api } from '../../services/api'
import PageHeader from '../common/PageHeader'
import {
  FEEDBACK_STATUSES, FEEDBACK_TYPES, FeedbackReport, MAX_REPLY, StatusBadge, fieldClass, useNewFeedbackCount, when,
} from './shared'

interface Listing {
  items: FeedbackReport[]
  total: number
  pageSize: number
  newCount: number
}

/** Staff: everybody's bug reports and ideas, with status and reply. */
export default function FeedbackManage() {
  // ?report=<id> (the link in the staff Discord post) shows just that report.
  const [params, setParams] = useSearchParams()
  const reportId = Number(params.get('report')) || 0
  return reportId > 0
    ? <SingleReport key={reportId} id={reportId} showAll={() => setParams({})} />
    : <AllReports />
}

/** One report, opened from a link. */
function SingleReport({ id, showAll }: { id: number; showAll: () => void }) {
  const [report, setReport] = useState<FeedbackReport | null>(null)
  const [error, setError] = useState<string | null>(null)
  const latest = useRef(0)
  const load = useCallback(() => {
    const request = ++latest.current
    setError(null)
    api.get<FeedbackReport>(`/api/feedback/admin/${id}`)
      .then(r => { if (request === latest.current) setReport(r ?? null) })
      .catch((e: Error) => { if (request === latest.current) setError(e.message) })
  }, [id])
  useEffect(load, [load])

  return (
    <div className="flex-1 min-w-0 overflow-y-auto custom-scrollbar bg-neutral-900 text-neutral-100">
      <div className="max-w-4xl mx-auto p-4 sm:p-8 flex flex-col gap-4">
        <PageHeader title={`Bug report #${id}`} icon={Bug} className="!mb-0">
          <button type="button" onClick={showAll} className="px-3 py-2 rounded-xl bg-neutral-800 hover:bg-neutral-700 text-sm font-semibold">Show all reports</button>
        </PageHeader>
        {error ? (
          <div className="flex flex-wrap items-center gap-3 text-sm text-red-400" role="alert">
            {error}
            <button type="button" onClick={load} className="px-3 py-1.5 rounded-lg bg-neutral-800 hover:bg-neutral-700 text-neutral-100 font-semibold">Try again</button>
          </div>
        ) : !report ? (
          <div className="h-24 rounded-2xl bg-neutral-800/50 animate-pulse" role="status" aria-label="Loading" />
        ) : (
          <Report key={report.id} report={report} saved={load} />
        )}
      </div>
    </div>
  )
}

/** Everybody's reports, filtered and paged. */
function AllReports() {
  const setNewCount = useNewFeedbackCount(s => s.set)
  const [type, setType] = useState('')
  const [status, setStatus] = useState('')
  const [page, setPage] = useState(1)
  const [listing, setListing] = useState<Listing | null>(null)
  // The filter and page the shown list is for. While another one loads, the old rows are dimmed.
  const query = `${type}|${status}|${page}`
  const [listingQuery, setListingQuery] = useState(query)
  const [error, setError] = useState<string | null>(null)
  // The old rows stay dimmed and inert until the new filter's list arrives; a failed load shows its error instead of
  // 'Loading...', but the rows still belong to the old filter.
  const stale = listing !== null && listingQuery !== query
  // Only the newest request may fill the list: an older filter's answer can arrive late.
  const latest = useRef(0)

  const load = useCallback(() => {
    const request = ++latest.current
    setError(null)
    api.get<Listing>(`/api/feedback/admin?${new URLSearchParams({ type, status, page: String(page) })}`)
      .then(r => {
        if (request !== latest.current || !r) return
        setListing(r)
        setListingQuery(`${type}|${status}|${page}`)
        setNewCount(r.newCount)
      })
      .catch((e: Error) => {
        if (request === latest.current) setError(e.message)
      })
  }, [type, status, page, setNewCount])
  useEffect(load, [load])
  // A save that finishes after the filters changed must reload the current ones.
  const current = useRef(load)
  current.current = load
  const reload = useCallback(() => current.current(), [])

  const pages = listing ? Math.max(1, Math.ceil(listing.total / listing.pageSize)) : 1
  // A status change can empty the last page.
  useEffect(() => {
    if (listing && page > pages) setPage(pages)
  }, [listing, page, pages])

  const filter = (value: string, set: (v: string) => void, all: string, options: readonly string[], name: string) => (
    <select aria-label={name} className={`${fieldClass} !w-auto`} value={value} onChange={e => { set(e.target.value); setPage(1) }}>
      <option value="">{all}</option>
      {options.map(o => <option key={o} value={o}>{o}</option>)}
    </select>
  )

  return (
    <div className="flex-1 min-w-0 overflow-y-auto custom-scrollbar bg-neutral-900 text-neutral-100">
      <div className="max-w-4xl mx-auto p-4 sm:p-8 flex flex-col gap-4">
        <PageHeader title="Bug reports" icon={Bug} className="!mb-0">
          {filter(type, setType, 'All types', FEEDBACK_TYPES, 'Type')}
          {filter(status, setStatus, 'All statuses', FEEDBACK_STATUSES, 'Status')}
        </PageHeader>

        {error && (
          <div className="flex flex-wrap items-center gap-3 text-sm text-red-400" role="alert">
            {error}
            <button type="button" onClick={load} className="px-3 py-1.5 rounded-lg bg-neutral-800 hover:bg-neutral-700 text-neutral-100 font-semibold">Try again</button>
          </div>
        )}
        {!listing ? (
          !error && <div className="h-24 rounded-2xl bg-neutral-800/50 animate-pulse" role="status" aria-label="Loading" />
        ) : (
          <>
          {/* Outside the inert rows, so screen readers still hear it. */}
          <p className="text-sm text-neutral-400" role="status">
            {stale ? (error ? 'Not loaded: these are the previous results.' : 'Loading...') : `${listing.total} report${listing.total === 1 ? '' : 's'}, ${listing.newCount} new`}
          </p>
          <div className={`flex flex-col gap-4 transition-opacity ${stale ? 'opacity-40' : ''}`} aria-busy={stale} inert={stale}>
            {listing.items.map(r => <Report key={r.id} report={r} saved={reload} />)}
            {pages > 1 && (
              <div className="flex items-center justify-center gap-3 text-sm">
                <button type="button" disabled={page <= 1} onClick={() => setPage(page - 1)} className="px-3 py-1.5 rounded-lg bg-neutral-800 disabled:opacity-40">Newer</button>
                <span className="text-neutral-400">Page {page} of {pages}</span>
                <button type="button" disabled={page >= pages} onClick={() => setPage(page + 1)} className="px-3 py-1.5 rounded-lg bg-neutral-800 disabled:opacity-40">Older</button>
              </div>
            )}
          </div>
          </>
        )}
      </div>
    </div>
  )
}

function Report({ report, saved }: { report: FeedbackReport; saved: () => void }) {
  const [status, setStatus] = useState(report.status)
  const [reply, setReply] = useState(report.reply ?? '')
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState<string | null>(null)
  // A reload can bring somebody else's change. An untouched form takes it; a draft is kept, with a warning.
  const [base, setBase] = useState({ status: report.status, reply: report.reply ?? '' })
  const [clash, setClash] = useState(false)
  if (base.status !== report.status || base.reply !== (report.reply ?? '')) {
    const untouched = status === base.status && reply.trim() === base.reply
    const ours = status === report.status && reply.trim() === (report.reply ?? '')
    setBase({ status: report.status, reply: report.reply ?? '' })
    setClash(!untouched && !ours)
    if (untouched) {
      setStatus(report.status)
      setReply(report.reply ?? '')
    }
  }
  const changed = status !== report.status || reply.trim() !== (report.reply ?? '')

  const save = async () => {
    setSaving(true)
    setError(null)
    try {
      await api.put(`/api/feedback/admin/${report.id}`, { status, reply, seenStatus: report.status, seenReply: report.reply })
      setClash(false)
      saved()
    } catch (e) {
      setError((e as Error).message)
      saved() // reload, in case the report has changed or gone
    } finally {
      setSaving(false)
    }
  }

  return (
    <details className="rounded-2xl border border-neutral-800/60 bg-neutral-900/40 group">
      <summary className="cursor-pointer list-none p-4 flex items-start justify-between gap-3">
        <span className="min-w-0">
          <span className="block text-sm font-bold text-white break-words">{report.title}</span>
          <span className="block text-xs text-neutral-500 break-words">
            {[report.type, report.account, report.character, when(report.createdAt)].filter(Boolean).join(' - ')}
          </span>
        </span>
        <StatusBadge status={report.status} />
      </summary>
      <div className="px-4 pb-4 flex flex-col gap-3">
        {report.page && <p className="text-xs text-neutral-500 break-all">Page: {report.page}</p>}
        <p className="text-sm text-neutral-300 whitespace-pre-wrap break-words">{report.description}</p>
        <p className="text-xs text-neutral-400">
          Your reply is shown to the player on the website, on their Report a bug page, with a marker until they open it.
          They also get a short in-game notice (not your text): at once if online, and at each login until they open it.
        </p>
        <textarea
          aria-label="Reply to the player"
          className={`${fieldClass} min-h-[5rem]`}
          value={reply}
          onChange={e => setReply(e.target.value)}
          maxLength={MAX_REPLY}
          placeholder="Reply (the player sees this)"
        />
        {clash && (
          <p className="text-sm text-amber-300 whitespace-pre-wrap break-words" role="alert">
            Changed while you were writing. It is now {report.status}, with {report.reply ? `this reply: ${report.reply}` : 'no reply'}
            {'\n'}Saving replaces it with what you have here.
          </p>
        )}
        <div className="flex flex-wrap items-center gap-3">
          <select aria-label="New status" className={`${fieldClass} !w-auto`} value={status} onChange={e => setStatus(e.target.value)}>
            {FEEDBACK_STATUSES.map(s => <option key={s} value={s}>{s}</option>)}
          </select>
          <button type="button" onClick={save} disabled={saving || !changed} className="px-4 py-2.5 rounded-xl bg-blue-600 hover:bg-blue-500 disabled:opacity-40 disabled:cursor-not-allowed text-white text-sm font-bold">
            {saving ? 'Saving...' : 'Save'}
          </button>
          {report.updatedBy && <span className="text-xs text-neutral-500">Last changed by {report.updatedBy}, {when(report.updatedAt)}</span>}
        </div>
        {error && <p className="text-sm text-red-400" role="alert">{error}</p>}
      </div>
    </details>
  )
}
