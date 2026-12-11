import { useEffect } from 'react'
import { create } from 'zustand'
import {
  LucideIcon,
  Puzzle,
  Calendar,
  CalendarDays,
  Trophy,
  Gamepad2,
  PartyPopper,
  Map as MapIcon,
  Star,
  Swords,
  Fish,
  Gift,
  Users,
  BarChart3,
  ScrollText,
  Clock,
  Shield,
} from 'lucide-react'
import { useAuthStore } from './store/useAuthStore'

/**
 * Pages added by server mods (ACE.Server.Web.ModWeb). The server lists the ones this login may see at
 * /api/mods/pages; each opens its mod's file inside the portal at #/mod/<mod>/<key>.
 */
export interface ModPage {
  mod: string
  key: string
  title: string
  url: string
  /** Where the menu lists it: as the mod registered it, or as an admin placed it (Menu Layout). */
  area: ModMenuArea
  section: string
  icon?: string | null
  minAccess?: number | string | null
  order: number
}

/** The player menu, or under Staff Tools. */
export type ModMenuArea = 'player' | 'admin'

/**
 * What makes two heading names the same, like the server's OrdinalIgnoreCase: one character at a time, upper-cased,
 * keeping a character whose upper case is longer.
 */
export const headingKey = (name: string) =>
  Array.from(name, c => {
    const upper = c.toUpperCase()
    return upper.length === c.length ? upper : c
  }).join('')

/** The list arrives in menu order; this only splits it into headings (names ignore case), keeping that order. */
export function groupByHeading<T>(pages: T[], headingOf: (page: T) => string): [string, T[]][] {
  const groups = new Map<string, [string, T[]]>()
  for (const page of pages) {
    const heading = headingOf(page)
    const id = headingKey(heading)
    if (!groups.has(id)) groups.set(id, [heading, []])
    groups.get(id)![1].push(page)
  }
  return Array.from(groups.values())
}

/** Icon names a mod can pass to ModWeb.RegisterPage (case-insensitive). Anything else gets the puzzle piece. */
const MOD_PAGE_ICONS: Record<string, LucideIcon> = {
  puzzle: Puzzle,
  calendar: Calendar,
  schedule: CalendarDays,
  trophy: Trophy,
  game: Gamepad2,
  party: PartyPopper,
  event: PartyPopper,
  map: MapIcon,
  star: Star,
  swords: Swords,
  fish: Fish,
  gift: Gift,
  users: Users,
  chart: BarChart3,
  scroll: ScrollText,
  clock: Clock,
  shield: Shield,
}

export const modPageIcon = (name?: string | null): LucideIcon => {
  const key = name?.toLowerCase() ?? ''
  // Own keys only: a name like "__proto__" must not reach the object's inherited members.
  return Object.prototype.hasOwnProperty.call(MOD_PAGE_ICONS, key) ? MOD_PAGE_ICONS[key] : Puzzle
}

export const modPagePath = (p: Pick<ModPage, 'mod' | 'key'>) => `/mod/${p.mod}/${p.key}`

// One list shared by every consumer, so a retry that succeeds updates the menu and an open mod page together.
interface Discovery {
  /** The login the rest of this describes. */
  login: string | null
  pages: ModPage[]
  /** The server has answered for this login (an empty list is an answer). */
  loaded: boolean
  /** The last request failed; another one is scheduled unless `gaveUp`. */
  failed: boolean
  /** Requests in a row that failed for this login. */
  failures: number
  /** The server has no mod page support (404): no more automatic retries. */
  gaveUp: boolean
}

const useDiscovery = create<Discovery>(() => ({ login: null, pages: [], loaded: false, failed: false, failures: 0, gaveUp: false }))

class HttpError extends Error {
  constructor(readonly status: number) { super(`Mod pages: HTTP ${status}`) }
}

const RETRY_DELAYS_MS = [2000, 5000, 15000, 60000]
let pending: { login: string } | null = null
let retryTimer: ReturnType<typeof setTimeout> | undefined
let failures = 0

async function requestModPages(): Promise<ModPage[]> {
  const response = await fetch('/api/mods/pages', { credentials: 'same-origin', headers: { Accept: 'application/json' } })
  if (!response.ok) throw new HttpError(response.status)
  const list: unknown = await response.json()
  if (!Array.isArray(list)) throw new Error('Mod pages: not a list')
  return list as ModPage[]
}

// Requests are shared per login: one started before a sign-in or sign-out must not answer for the new login.
function discover(login: string, signedIn: boolean) {
  if (pending?.login === login) return
  clearTimeout(retryTimer)
  const mine = { login }
  pending = mine
  if (useDiscovery.getState().login !== login) {
    failures = 0
    useDiscovery.setState({ login, pages: [], loaded: false, failed: false, failures: 0, gaveUp: false })
  }
  requestModPages().then(
    list => {
      if (pending !== mine) return
      pending = null
      failures = 0
      // Signed out, keep only what a guest gets (pages that need no login): right after a sign-out the request can
      // still carry the old cookie, so the server may have answered for the previous login.
      const pages = signedIn ? list : list.filter(p => p.minAccess == null)
      useDiscovery.setState({ pages, loaded: true, failed: false, failures: 0, gaveUp: false })
    },
    err => {
      if (pending !== mine) return
      pending = null
      // A list already loaded for this login stays as it is. A 404 means this server build has no mod pages at all,
      // so asking again on a timer would only keep a spinner going.
      const gaveUp = err instanceof HttpError && err.status === 404
      const delay = RETRY_DELAYS_MS[Math.min(failures++, RETRY_DELAYS_MS.length - 1)]
      useDiscovery.setState({ failed: true, failures, gaveUp })
      if (!gaveUp) retryTimer = setTimeout(() => discover(login, signedIn), delay)
    },
  )
}

/** Fetch the list again, after the menu layout was saved. The old list stays up until the answer arrives. */
export function reloadModPages() {
  const { isAuthenticated, accessLevel, user } = useAuthStore.getState()
  pending = null
  discover(`${isAuthenticated}:${accessLevel}:${user ?? ''}`, isAuthenticated)
}

let lastSignedIn = false

/** Asks for the list again now (a Retry button), whatever the retry timer says. */
export function retryModPages() {
  const login = useDiscovery.getState().login
  if (login === null) return
  pending = null
  discover(login, lastSignedIn)
}

/** The mod pages this login may see; refetched when the login changes, retried while a request fails. */
export function useModPages(): { pages: ModPage[]; loaded: boolean; failed: boolean; failures: number; gaveUp: boolean } {
  const { isAuthenticated, accessLevel, user } = useAuthStore()
  // The account is part of the key: a mod may list pages per account, so another account at the same level refetches.
  const login = `${isAuthenticated}:${accessLevel}:${user ?? ''}`
  const discovery = useDiscovery()

  useEffect(() => {
    lastSignedIn = isAuthenticated
    discover(login, isAuthenticated)
  }, [login, isAuthenticated])

  const current = discovery.login === login
  return {
    pages: current ? discovery.pages : [],
    loaded: current && discovery.loaded,
    failed: current && discovery.failed,
    failures: current ? discovery.failures : 0,
    gaveUp: current && discovery.gaveUp,
  }
}
