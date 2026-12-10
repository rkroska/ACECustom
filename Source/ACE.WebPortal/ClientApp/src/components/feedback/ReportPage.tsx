import { FormEvent, useCallback, useEffect, useRef, useState } from 'react'
import { useLocation } from 'react-router-dom'
import { Bug } from 'lucide-react'
import { api } from '../../services/api'
import PageHeader from '../common/PageHeader'
import {
  FEEDBACK_TYPES, FeedbackReport, MAX_DESCRIPTION, MAX_TITLE, StatusBadge, fieldClass, useNewFeedbackCount, useUnreadReplies, when,
} from './shared'
import { useAuthStore } from '../../store/useAuthStore'

interface Mine {
  reports: FeedbackReport[]
  characters: { id: number; name: string }[]
}

const card = 'min-w-0 bg-neutral-900/40 border border-neutral-800/60 rounded-2xl p-4 sm:p-5'
const label = 'block text-xs font-bold uppercase tracking-widest text-neutral-400 mb-1.5'

/** Send a bug report or idea, and see what happened to the ones you sent. */
export default function ReportPage() {
  const from = (useLocation().state as { from?: string } | null)?.from ?? ''
  const staff = useAuthStore(s => s.canAccessPage('feedback-admin'))
  const refreshCount = useNewFeedbackCount(s => s.refresh)

  const [mine, setMine] = useState<Mine | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [type, setType] = useState<string>('Bug')
  const [title, setTitle] = useState('')
  const [description, setDescription] = useState('')
  const [characterId, setCharacterId] = useState('')
  const [page, setPage] = useState(from)
  const [sending, setSending] = useState(false)
  const [result, setResult] = useState<{ ok: boolean; text: string } | null>(null)

  // Only the newest request may fill the list.
  const latest = useRef(0)
  // Replies opened on this page, so a list asked for earlier cannot hide one again. upTo is the last request that may
  // still predate the saved acknowledgement; lists asked for after it was saved are trusted as they are.
  const opened = useRef(new Map<number, { reply: string; upTo: number }>())
  const load = useCallback(() => {
    const request = ++latest.current
    setLoadError(null)
    api.get<Mine>('/api/feedback/mine')
      // Reports with a reply still to open come first. Sorted here, so opening one does not move it away.
      .then(r => {
        if (request !== latest.current) return
        const reports = (r?.reports ?? [])
          .map(x => {
            const seen = opened.current.get(x.id)
            return x.reply && seen && seen.reply === x.reply && request <= seen.upTo ? { ...x, replyUnread: false } : x
          })
          .sort((a, b) => Number(b.replyUnread ?? false) - Number(a.replyUnread ?? false))
        setMine({ characters: r?.characters ?? [], reports })
      })
      .catch((e: Error) => { if (request === latest.current) setLoadError(e.message) })
  }, [])
  useEffect(load, [load])

  const refreshUnread = useUnreadReplies(s => s.refresh)
  // A new reply arrived while this page is open (the count rose): show it in the list too.
  const unreadCount = useUnreadReplies(s => s.count)
  const lastUnread = useRef(unreadCount)
  useEffect(() => {
    if (unreadCount > lastUnread.current) load()
    lastUnread.current = unreadCount
  }, [unreadCount, load])
  // Opening a reply shows it and clears its marker; if that cannot be saved the marker comes back, so opening it again retries.
  const openReply = (id: number, reply: string) => {
    const entry = { reply, upTo: Infinity }
    opened.current.set(id, entry)
    setMine(m => m && { ...m, reports: m.reports.map(r => r.id === id ? { ...r, replyUnread: false } : r) })
    api.post<{ saved: boolean }>(`/api/feedback/mine/${id}/read`, { reply })
      .then(r => {
        entry.upTo = latest.current
        refreshUnread()
        // Staff changed the reply since this list was loaded: show the new one.
        if (r && !r.saved) load()
      })
      .catch(() => {
        // not saved: if this reply is still the one shown, put its marker back so opening it again retries
        if (opened.current.get(id) !== entry) return
        opened.current.delete(id)
        setMine(m => m && { ...m, reports: m.reports.map(r => r.id === id && r.reply === reply ? { ...r, replyUnread: true } : r) })
      })
  }

  const send = async (event: FormEvent) => {
    event.preventDefault()
    setSending(true)
    setResult(null)
    try {
      await api.post('/api/feedback', {
        type, title, description, page, characterId: characterId ? Number(characterId) : null,
      })
      setTitle('')
      setDescription('')
      setResult({ ok: true, text: 'Thanks, your report was received. You can follow it below.' })
      load()
      if (staff) refreshCount()
    } catch (e) {
      setResult({ ok: false, text: (e as Error).message })
    } finally {
      setSending(false)
    }
  }

  return (
    <div className="flex-1 min-w-0 overflow-y-auto custom-scrollbar bg-neutral-900 text-neutral-100">
      <div className="max-w-3xl mx-auto p-4 sm:p-8 flex flex-col gap-6">
        <PageHeader title="Report a bug" icon={Bug} className="!mb-0" />

        <form onSubmit={send} className={`${card} flex flex-col gap-4`}>
          <p className="text-sm text-neutral-400">
            Found something broken, or have an idea? Staff read these here, and you can see the answer on this page.
          </p>
          <fieldset>
            <legend className={label}>Type</legend>
            <div className="flex flex-wrap gap-2">
              {FEEDBACK_TYPES.map(t => (
                <button
                  key={t}
                  type="button"
                  aria-pressed={type === t}
                  onClick={() => setType(t)}
                  className={`px-4 py-2 rounded-xl text-sm font-semibold border ${type === t ? 'bg-blue-600 border-blue-500 text-white' : 'bg-neutral-950 border-neutral-800 text-neutral-400 hover:text-neutral-200'}`}
                >
                  {t}
                </button>
              ))}
            </div>
          </fieldset>

          <div>
            <label className={label} htmlFor="fb-title">Title</label>
            <input id="fb-title" disabled={sending} className={fieldClass} value={title} onChange={e => setTitle(e.target.value)} maxLength={MAX_TITLE} required placeholder="One line: what is wrong?" />
          </div>

          <div>
            <label className={label} htmlFor="fb-description">Description</label>
            <textarea id="fb-description" disabled={sending} className={`${fieldClass} min-h-[9rem]`} value={description} onChange={e => setDescription(e.target.value)} maxLength={MAX_DESCRIPTION} required placeholder="What did you do, what happened, and what did you expect?" />
            <p className="mt-1 text-xs text-neutral-500 text-right">{description.length} / {MAX_DESCRIPTION}</p>
          </div>

          <div className="grid gap-4 sm:grid-cols-2">
            <div>
              <label className={label} htmlFor="fb-character">Character (optional)</label>
              <select id="fb-character" className={fieldClass} value={characterId} onChange={e => setCharacterId(e.target.value)}>
                <option value="">None</option>
                {mine?.characters.map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
              </select>
            </div>
            <div>
              <label className={label} htmlFor="fb-page">Website page (optional)</label>
              <input id="fb-page" className={fieldClass} value={page} onChange={e => setPage(e.target.value)} maxLength={200} placeholder="Filled in when you come from a page" />
            </div>
          </div>

          {result && (
            <p role={result.ok ? 'status' : 'alert'} className={`text-sm ${result.ok ? 'text-green-400' : 'text-red-400'}`}>{result.text}</p>
          )}
          <button type="submit" disabled={sending || !title.trim() || !description.trim()} className="self-start px-5 py-2.5 rounded-xl bg-blue-600 hover:bg-blue-500 disabled:opacity-40 disabled:cursor-not-allowed text-white text-sm font-bold">
            {sending ? 'Sending...' : 'Send report'}
          </button>
        </form>

        <section className={`${card} flex flex-col gap-3`}>
          <h2 className="text-sm font-bold uppercase tracking-widest text-white">Your reports</h2>
          {loadError ? (
            <div className="flex flex-wrap items-center gap-3 text-sm text-red-400" role="alert">
              {loadError}
              <button type="button" onClick={load} className="px-3 py-1.5 rounded-lg bg-neutral-800 hover:bg-neutral-700 text-neutral-100 font-semibold">Try again</button>
            </div>
          ) : !mine ? (
            <div className="h-10 rounded-lg bg-neutral-800/50 animate-pulse" role="status" aria-label="Loading" />
          ) : mine.reports.length === 0 ? (
            <p className="text-sm text-neutral-400">You have not sent any reports yet.</p>
          ) : (
            mine.reports.map(r => (
              <article key={r.id} className="rounded-xl border border-neutral-800 bg-neutral-950/60 p-3 flex flex-col gap-2">
                <div className="flex items-start justify-between gap-3">
                  <h3 className="min-w-0 text-sm font-bold text-white break-words">{r.title}</h3>
                  <StatusBadge status={r.status} />
                </div>
                <p className="text-xs text-neutral-500">
                  {[r.type, when(r.createdAt), r.character, r.page].filter(Boolean).join(' - ')}
                </p>
                <p className="text-sm text-neutral-300 whitespace-pre-wrap break-words">{r.description}</p>
                {r.reply && r.replyUnread && (
                  <button type="button" onClick={() => openReply(r.id, r.reply!)} className="self-start px-3 py-2 rounded-lg bg-amber-500 hover:bg-amber-400 text-neutral-950 text-sm font-bold">
                    New staff reply - show
                  </button>
                )}
                {r.reply && !r.replyUnread && (
                  <div className="rounded-lg border-l-2 border-blue-500 bg-blue-500/5 px-3 py-2">
                    <p className="text-[11px] font-bold uppercase tracking-widest text-blue-400">Staff reply</p>
                    <p className="text-sm text-neutral-200 whitespace-pre-wrap break-words">{r.reply}</p>
                  </div>
                )}
              </article>
            ))
          )}
        </section>
      </div>
    </div>
  )
}
