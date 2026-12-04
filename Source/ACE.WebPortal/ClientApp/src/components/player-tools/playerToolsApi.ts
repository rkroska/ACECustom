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
/** Each load gets a number, and only the newest may change the list: an older answer that arrives late is dropped. */
let latest = 0

async function load(login: string) {
  const mine = ++latest
  try {
    const response = await fetch('/api/player-tools', { credentials: 'same-origin', headers: { Accept: 'application/json' } })
    if (!response.ok) throw new Error(`HTTP ${response.status}`)
    const data = (await response.json()) as Partial<PlayerToolList>
    if (mine !== latest) return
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
    if (mine !== latest) return
    useToolsState.setState({ login, error: err instanceof Error ? err.message : 'The tools could not be loaded.' })
  }
}

/** Who the list is for: signed in or not, the account and its level. */
const loginKey = ({ isAuthenticated, accessLevel, user }: { isAuthenticated: boolean; accessLevel: number | null; user: string | null }) =>
  `${isAuthenticated}:${accessLevel}:${user ?? ''}`

/**
 * The tools this login may see. Every page that shows them asks the server again when it opens (the last list stays up
 * until the answer arrives), and a different login never sees the previous one's list.
 */
export function usePlayerTools(): { list: PlayerToolList | null; error: string | null; retry: () => void } {
  const auth = useAuthStore()
  const login = loginKey(auth)
  const state = useToolsState()

  useEffect(() => {
    if (useToolsState.getState().login !== login) useToolsState.setState({ login, list: null, error: null })
    load(login)
  }, [login])

  const current = state.login === login
  return { list: current ? state.list : null, error: current ? state.error : null, retry: () => { load(login) } }
}

/** Fetch the list again (after Manage Player Tools saved something). The old list stays up until the answer arrives. */
export function reloadPlayerTools() {
  load(loginKey(useAuthStore.getState()))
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

/**
 * How a tool opens: `frame` = its page shown inside the portal at #/tools/<id>; `route` = a link to another portal page;
 * `tab` = a new browser tab.
 */
export type OpenTarget = { frame: string } | { route: string } | { tab: string }

export function openTarget(tool: Pick<PlayerTool, 'kind' | 'url' | 'newTab'>): OpenTarget {
  if (tool.kind === 'link' && tool.url.startsWith('#/')) return tool.newTab ? { tab: tool.url } : { route: tool.url.slice(1) }
  if (tool.newTab || (tool.kind === 'link' && !tool.url.startsWith('/mods/'))) return { tab: safeHref(tool.url) }
  return { frame: safeHref(tool.url) }
}

/** The portal route that shows a tool: framed, or passed on to where it links. */
export const toolRoute = (id: string) => `/tools/${encodeURIComponent(id)}`

/** A tool id from a title: lower case letters, digits and dashes, at most 48. */
export const idFromTitle = (title: string) =>
  title.toLowerCase().normalize('NFKD').replace(/[\u0300-\u036f]/g, '').replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 48).replace(/-+$/, '')

export const ID_PATTERN = /^[a-z0-9][a-z0-9-]{0,47}$/

export const RESERVED_IDS = ['manage', 'admin', 'order', 'new']

export const fileSize = (bytes: number) =>
  bytes >= 1024 * 1024 ? `${(bytes / (1024 * 1024)).toFixed(1)} MB` : bytes >= 1024 ? `${Math.round(bytes / 1024)} KB` : `${bytes} bytes`
