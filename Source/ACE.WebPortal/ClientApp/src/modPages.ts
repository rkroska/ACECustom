import { useEffect, useState } from 'react'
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
  section?: string | null
  icon?: string | null
  minAccess?: number | string | null
  order: number
}

/** The section mod pages go in when they don't name one. */
export const MOD_PAGES_SECTION = 'Community'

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

export const modPageIcon = (name?: string | null): LucideIcon =>
  (name && MOD_PAGE_ICONS[name.toLowerCase()]) || Puzzle

export const modPagePath = (p: Pick<ModPage, 'mod' | 'key'>) => `/mod/${p.mod}/${p.key}`

let cache: { forLevel: number | null; signedIn: boolean; pages: ModPage[] } | null = null
let inflight: Promise<ModPage[]> | null = null

async function fetchModPages(): Promise<ModPage[]> {
  inflight ??= fetch('/api/mods/pages', { credentials: 'same-origin', headers: { Accept: 'application/json' } })
    .then(r => (r.ok ? r.json() : []))
    .then(d => (Array.isArray(d) ? (d as ModPage[]) : []))
    .catch(() => [])
    .finally(() => { inflight = null })
  return inflight
}

/** The mod pages this login may see; refetched when the login changes. */
export function useModPages(): { pages: ModPage[]; loaded: boolean } {
  const { isAuthenticated, accessLevel } = useAuthStore()
  const fresh = cache && cache.signedIn === isAuthenticated && cache.forLevel === accessLevel
  const [pages, setPages] = useState<ModPage[]>(fresh ? cache!.pages : [])
  const [loaded, setLoaded] = useState<boolean>(!!fresh)

  useEffect(() => {
    let live = true
    fetchModPages().then(list => {
      cache = { forLevel: accessLevel, signedIn: isAuthenticated, pages: list }
      if (live) { setPages(list); setLoaded(true) }
    })
    return () => { live = false }
  }, [isAuthenticated, accessLevel])

  return { pages, loaded }
}
