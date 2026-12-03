import { useEffect } from 'react'
import { create } from 'zustand'
import { BookOpen, Calculator, Coins, Compass, FlaskConical, Hammer, LucideIcon, PawPrint, Sparkles, Wrench } from 'lucide-react'
import { modPageIcon } from '../../modPages'
import { useAuthStore } from '../../store/useAuthStore'
import { getRoleName } from '../../utils/auth'

/**
 * The Player Tools page (#/tools): tools built into the server, tools admins add on Manage Player Tools (an uploaded
 * HTML page or a link) and tools server mods register (ModWeb.RegisterTool). Shapes of /api/player-tools
 * (PlayerToolsController).
 */
export interface PlayerTool {
  id: string
  title: string
  description: string
  category: string
  icon?: string | null
  /** page: a page the server keeps; link: a portal page, a mod's file or another website; mod-page: a mod's file. */
  kind: 'page' | 'link' | 'mod-page'
  url: string
  newTab: boolean
  /** An uploaded page an admin did not mark trusted: it runs in a sandbox, without the portal login or browser storage. */
  sandboxed: boolean
  /** null = everyone, including guests; otherwise a login at this level or higher. */
  minAccess: number | null
  source: 'built-in' | 'admin' | 'mod'
  mod?: string | null
  featured: boolean
}

export interface PlayerToolList {
  tools: PlayerTool[]
  categories: string[]
  canManage: boolean
}

/** One tool as Manage Player Tools sees it (/api/player-tools/admin). */
export interface ManagedTool extends Omit<PlayerTool, 'minAccess'> {
  /** -1 = everyone (guests too), 0 = signed-in players, 1-5 = that staff level and higher. */
  minAccess: number
  order: number
  hidden: boolean
  customized: boolean
  /** The saved revision to send back with a change (0 = nothing saved for it). */
  revision: number
  updatedAt?: string | null
  updatedBy?: string | null
  fileName?: string | null
  fileSize: number
  /** An added link as it was saved. */
  link?: string | null
  /** What a built-in or mod tool comes with. */
  own?: {
    title: string
    description: string
    category: string
    icon?: string | null
    minAccess: number
    order: number
  } | null
}

export interface ManageResponse {
  tools: ManagedTool[]
  /** Saved changes to tools of mods that are not running. */
  notLoaded: { id: string; revision: number; updatedAt?: string | null; updatedBy?: string | null }[]
  categories: string[]
  maxHtmlBytes: number
  /** Whether this login may mark an uploaded page trusted (Admin accounts only). */
  canTrust: boolean
}

/** What Manage Player Tools sends to add or change a tool. */
export interface ToolChange {
  revision: number
  id?: string
  title?: string
  description?: string
  category?: string
  icon?: string | null
  kind?: 'page' | 'link'
  url?: string
  newTab?: boolean
  trusted?: boolean
  hidden?: boolean
  featured?: boolean
  minAccess?: number
  order?: number
  fileName?: string
  html?: string
}

export const MANAGE_ENDPOINT = '/api/player-tools/admin'

/** Flags for a page an admin did not mark trusted (the server sends the same sandbox as a header). */
export const SANDBOX = 'allow-scripts allow-forms allow-popups allow-modals allow-downloads'

// ---- the list, shared by the page, the tool view and the manage page --------------------------

interface ToolsState {
  /** The login the rest describes. */
  login: string | null
  list: PlayerToolList | null
  error: string | null
}

const useToolsState = create<ToolsState>(() => ({ login: null, list: null, error: null }))
let loading: string | null = null

async function load(login: string) {
  loading = login
  try {
    const response = await fetch('/api/player-tools', { credentials: 'same-origin', headers: { Accept: 'application/json' } })
    if (!response.ok) throw new Error(`HTTP ${response.status}`)
    const data = (await response.json()) as Partial<PlayerToolList>
    if (loading !== login) return
    useToolsState.setState({
      login,
      error: null,
      list: {
        tools: Array.isArray(data.tools) ? data.tools : [],
        categories: Array.isArray(data.categories) ? data.categories : [],
        canManage: data.canManage === true,
      },
    })
  } catch (err) {
    if (loading !== login) return
    useToolsState.setState({ login, error: err instanceof Error ? err.message : 'The tools could not be loaded.' })
  } finally {
    if (loading === login) loading = null
  }
}

/** The tools this login may see: loaded once per login, and again after reloadPlayerTools(). */
export function usePlayerTools(): { list: PlayerToolList | null; error: string | null; retry: () => void } {
  const { isAuthenticated, accessLevel } = useAuthStore()
  const login = `${isAuthenticated}:${accessLevel}`
  const state = useToolsState()

  useEffect(() => {
    const now = useToolsState.getState()
    if (now.login !== login) {
      useToolsState.setState({ login, list: null, error: null })
      load(login)
    } else if (!now.list && !now.error && loading !== login) {
      load(login)
    }
  }, [login])

  const current = state.login === login
  return { list: current ? state.list : null, error: current ? state.error : null, retry: () => { load(login) } }
}

/** Fetch the list again (after Manage Player Tools saved something). The old list stays up until the answer arrives. */
export function reloadPlayerTools() {
  const { isAuthenticated, accessLevel } = useAuthStore.getState()
  load(`${isAuthenticated}:${accessLevel}`)
}

// ---- icons, audiences and links -----------------------------------------------------------------

const TOOL_ICONS: Record<string, LucideIcon> = {
  wrench: Wrench,
  calculator: Calculator,
  sparkles: Sparkles,
  book: BookOpen,
  flask: FlaskConical,
  paw: PawPrint,
  coins: Coins,
  hammer: Hammer,
  compass: Compass,
}

/** Icon names a tool can use: these, then the mod page set. Unknown names get the puzzle piece. */
export const TOOL_ICON_NAMES = [
  'wrench', 'calculator', 'sparkles', 'book', 'flask', 'paw', 'coins', 'hammer', 'compass',
  'puzzle', 'calendar', 'trophy', 'game', 'map', 'star', 'swords', 'fish', 'gift', 'users', 'chart', 'scroll', 'clock', 'shield',
]

export const toolIcon = (name?: string | null): LucideIcon => {
  const key = name?.toLowerCase() ?? ''
  if (!key) return Wrench
  // Own keys only: a name like "__proto__" must not reach the object's inherited members.
  return Object.prototype.hasOwnProperty.call(TOOL_ICONS, key) ? TOOL_ICONS[key] : modPageIcon(key)
}

/** Who can see a tool, for the -1..5 levels Manage Player Tools uses. */
export const LEVELS: { value: number; label: string }[] = [
  { value: -1, label: 'Everyone, including guests' },
  { value: 0, label: 'Signed-in players' },
  ...[1, 2, 3, 4].map(level => ({ value: level, label: `${getRoleName(level)} and higher` })),
  { value: 5, label: 'Admin only' },
]

export const audience = (minAccess: number | null) => {
  if (minAccess === null || minAccess < 0) return 'Everyone'
  if (minAccess === 0) return 'Signed-in players'
  return minAccess >= 5 ? 'Admin only' : `${getRoleName(minAccess)}+`
}

/**
 * An address the portal may put in a link or frame: the server only sends these, but the page checks again so a bad
 * row can never become a script link.
 */
export const safeHref = (url: string) =>
  /^(https?:\/\/|#\/|\/mods\/|\/player-tools\/)/i.test(url) ? url : '#/tools'

/** Where a click on a tool goes: a portal route (the tool framed at #/tools/<id>, or a portal page), or a new tab. */
export function openTarget(tool: Pick<PlayerTool, 'id' | 'kind' | 'url' | 'newTab'>): { route: string } | { tab: string } {
  if (tool.kind === 'link' && tool.url.startsWith('#/')) return tool.newTab ? { tab: tool.url } : { route: tool.url.slice(1) }
  if (tool.newTab || (tool.kind === 'link' && !tool.url.startsWith('/mods/'))) return { tab: safeHref(tool.url) }
  return { route: `/tools/${encodeURIComponent(tool.id)}` }
}

/** A tool id from a title: lower case letters, digits and dashes, at most 48. */
export const idFromTitle = (title: string) =>
  title.toLowerCase().normalize('NFKD').replace(/[\u0300-\u036f]/g, '').replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 48).replace(/-+$/, '')

export const ID_PATTERN = /^[a-z0-9][a-z0-9-]{0,47}$/

export const RESERVED_IDS = ['manage', 'admin', 'order', 'new']

export const fileSize = (bytes: number) =>
  bytes >= 1024 * 1024 ? `${(bytes / (1024 * 1024)).toFixed(1)} MB` : bytes >= 1024 ? `${Math.round(bytes / 1024)} KB` : `${bytes} bytes`
