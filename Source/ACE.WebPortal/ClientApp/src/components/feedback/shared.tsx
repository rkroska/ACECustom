import { create } from 'zustand'
import { useAuthStore } from '../../store/useAuthStore'
import { api } from '../../services/api'

export const FEEDBACK_TYPES = ['Bug', 'Idea', 'Other'] as const
export const FEEDBACK_STATUSES = ['New', 'Looking', 'Planned', 'Fixed', 'Closed'] as const

/** Match PortalFeedback on the server. */
export const MAX_TITLE = 120
export const MAX_DESCRIPTION = 4000
export const MAX_REPLY = 2000

export interface FeedbackReport {
  id: number
  type: string
  title: string
  description: string
  character: string | null
  page: string | null
  status: string
  reply: string | null
  createdAt: string
  updatedAt: string
  /** The sender's own list only. */
  replyUnread?: boolean
  /** Staff list only. */
  account?: string | null
  updatedBy?: string | null
}

const STATUS_STYLE: Record<string, string> = {
  New: 'bg-blue-500/15 text-blue-300 border-blue-500/30',
  Looking: 'bg-amber-500/15 text-amber-300 border-amber-500/30',
  Planned: 'bg-violet-500/15 text-violet-300 border-violet-500/30',
  Fixed: 'bg-green-500/15 text-green-300 border-green-500/30',
  Closed: 'bg-neutral-700/40 text-neutral-300 border-neutral-600/40',
}

export const StatusBadge = ({ status }: { status: string }) => (
  <span className={`shrink-0 px-2 py-0.5 rounded-md border text-[11px] font-bold uppercase tracking-wider ${STATUS_STYLE[status] ?? STATUS_STYLE.Closed}`}>
    {status}
  </span>
)

export const when = (iso: string) => new Date(iso).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })

export const fieldClass =
  'w-full min-w-0 bg-neutral-950 border border-neutral-800 rounded-xl px-3 py-2.5 text-base sm:text-sm text-neutral-100 placeholder-neutral-600 focus:outline-none focus:border-blue-500'

// Only the newest answer for each count is kept.
let unreadRequest = 0
let newRequest = 0

/** How many staff replies the signed-in player has not opened. A failed request leaves the last number. */
export const useUnreadReplies = create<{ count: number; refresh: () => void }>(set => ({
  count: 0,
  refresh: () => {
    const request = ++unreadRequest
    api.get<{ count: number }>('/api/feedback/mine/unread')
      .then(r => { if (request === unreadRequest) set({ count: r?.count ?? 0 }) })
      .catch(() => {})
  },
}))

/** How many reports are still New, for the staff menu. A failed request leaves the last number. */
export const useNewFeedbackCount = create<{ count: number; set: (count: number) => void; refresh: () => void }>(set => ({
  count: 0,
  set: count => {
    newRequest++
    set({ count })
  },
  refresh: () => {
    const request = ++newRequest
    api.get<{ count: number }>('/api/feedback/admin/new-count')
      .then(r => { if (request === newRequest) set({ count: r?.count ?? 0 }) })
      .catch(() => {})
  },
}))

const POLL_MS = 60_000
let polling = false

/**
 * Checks both counts again about once a minute while the portal is in front, and when the visitor comes back to it,
 * so a reply or report shows without moving to another page. Started once; later calls do nothing.
 */
export function startFeedbackPolling() {
  if (polling || typeof document === 'undefined') return
  polling = true
  const check = () => {
    if (document.visibilityState !== 'visible') return
    const auth = useAuthStore.getState()
    if (!auth.user) return
    useUnreadReplies.getState().refresh()
    if (auth.canAccessPage('feedback-admin')) useNewFeedbackCount.getState().refresh()
  }
  window.setInterval(check, POLL_MS)
  document.addEventListener('visibilitychange', check)
}

// A count belongs to the account it was read for: another sign-in starts from nothing.
useAuthStore.subscribe((state, before) => {
  if (state.user === before.user) return
  unreadRequest++
  newRequest++
  useUnreadReplies.setState({ count: 0 })
  useNewFeedbackCount.setState({ count: 0 })
})
