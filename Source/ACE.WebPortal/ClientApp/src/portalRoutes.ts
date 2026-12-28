import {
  LucideIcon,
  User,
  Rocket,
  LayoutDashboard,
  Users,
  Globe,
  Swords,
  Search,
  Book,
  Package,
  ScrollText,
  GitBranch,
  FileCode,
  Terminal,
  Settings,
  Calendar,
  Shield,
  Trophy,
  ClipboardList,
  FileText,
  Skull,
  Heart,
  Tag,
  PawPrint,
  Shirt,
  Coins,
  Landmark,
  SlidersHorizontal,
  Sparkles,
  Mountain,
  Gauge,
  LayoutList,
  Wifi,
  MessageCircle,
  Wrench,
  FlaskConical,
  Dices,
  Bug,
  ListChecks,
  Archive,
} from 'lucide-react'
import { headingKey } from './modPages'

export interface PortalRouteDefinition {
  key: string
  path: string
  label: string
  section?: string
  icon?: LucideIcon
  /** Set for player pages: the menu group they are listed under. Pages without it are listed under Staff Tools. */
  menu?: PlayerMenuId
  /** When true, route is registered but has no real page yet */
  placeholder?: boolean
}

export type PlayerMenuId = 'start' | 'account' | 'guides' | 'tools'

/** The player menu's groups, in menu order. A mod page whose heading matches a label is listed in that group. */
export const PLAYER_MENUS: { id: PlayerMenuId; label: string }[] = [
  { id: 'start', label: 'Start here' },
  { id: 'account', label: 'My account' },
  { id: 'guides', label: 'Guides' },
  { id: 'tools', label: 'Tools' },
]

export const PORTAL_ROUTES: PortalRouteDefinition[] = [
  { key: 'dashboard', path: '/dashboard', label: 'Dashboard', section: 'Player', icon: LayoutDashboard, menu: 'start' },
  { key: 'how-to-play', path: '/how-to-play', label: 'How to Play', section: 'Player', icon: Rocket, menu: 'start' },
  { key: 'characters', path: '/characters', label: 'Characters', icon: User, menu: 'account' },
  { key: 'storage', path: '/storage', label: 'Storage', section: 'Player', icon: Archive, menu: 'account' },
  { key: 'beyond-retail', path: '/beyond-retail', label: 'Beyond Retail', section: 'Player', icon: Sparkles, menu: 'start' },
  { key: 'leaderboards', path: '/leaderboards', label: 'Leaderboards', section: 'Player', icon: Trophy, menu: 'account' },
  { key: 'connection-history', path: '/connection-history', label: 'Connection History', section: 'Player', icon: Wifi, menu: 'account' },
  { key: 't11-guide', path: '/t11', label: 'T11+ Guide', section: 'Player', icon: Mountain, menu: 'guides' },
  { key: 'pet-guide', path: '/pets', label: 'Pet Guide', section: 'Player', icon: PawPrint, menu: 'guides' },
  { key: 'player-tools', path: '/tools', label: 'Player Tools', section: 'Player', icon: Wrench, menu: 'tools' },
  { key: 'dressing-room', path: '/dressing-room', label: 'Dressing Room', section: 'Player', icon: Shirt, menu: 'guides' },
  { key: 'recipes', path: '/recipes', label: 'Recipes', section: 'Player', icon: FlaskConical, menu: 'guides' },
  { key: 'bag-tester', path: '/bag-tester', label: 'Salvage Bag Tester', section: 'Player', icon: Dices, menu: 'tools' },
  { key: 'active-bonuses', path: '/active-bonuses', label: 'Active Bonuses', section: 'Player', icon: Sparkles, menu: 'tools' },
  { key: 'market', path: '/market', label: 'Market', section: 'Player', icon: Landmark, menu: 'tools' },
  { key: 'patch-notes', path: '/patch-notes', label: 'Patch Notes', section: 'Player', icon: FileText, menu: 'start' },
  { key: 'map', path: '/map', label: '3D Showroom', section: 'Player', icon: Globe, placeholder: false, menu: 'tools' },
  { key: 'pet-breeding', path: '/pet-breeding', label: 'Pet Breeding', section: 'Player', icon: Heart, menu: 'tools' },
  { key: 'players', path: '/players', label: 'Player List', section: 'Players', icon: Users },
  { key: 'corpse-finder', path: '/corpse-finder', label: 'Corpse Finder', section: 'Players', icon: Skull },
  { key: 'pet-naming', path: '/pet-names', label: 'Name Approvals', section: 'Players', icon: Tag },
  { key: 'feedback-admin', path: '/feedback/manage', label: 'Bug Reports', section: 'Players', icon: Bug },
  { key: 'player-reports', path: '/player-reports', label: 'Player Reports', section: 'Players', icon: ListChecks },
  { key: 'portal-security', path: '/portal-security', label: 'Portal Security', section: 'Players', icon: Shield },
  { key: 'discord-roles', path: '/discord-roles', label: 'Discord Roles', section: 'Players', icon: MessageCircle },
  { key: 'audit-log', path: '/audit', label: 'Audit Log', section: 'Economy and logs', icon: ClipboardList },
  { key: 'pyreal-ledger', path: '/audit/pyreals', label: 'Pyreal Ledger', section: 'Economy and logs', icon: Coins },
  { key: 'economy', path: '/audit/economy', label: 'Economy', section: 'Economy and logs', icon: Landmark },
  { key: 'kill-rates', path: '/audit/kill-rates', label: 'Kill Rates', section: 'Economy and logs', icon: Gauge },
  { key: 'zone-control', path: '/zone-control', label: 'Zone Control', section: 'Events and zones', icon: SlidersHorizontal },
  { key: 'bounties', path: '/bounties', label: 'Bounties', section: 'Events and zones', icon: Coins },
  { key: 'tiered-colosseum', path: '/tiered-colosseum', label: 'Tiered Colosseum', section: 'Events and zones', icon: Swords },
  { key: 'events', path: '/events', label: 'Server Events', section: 'Events and zones', icon: Calendar },
  { key: 'bonuses', path: '/bonuses', label: 'Bonuses', section: 'Events and zones', icon: Sparkles },
  { key: 'properties', path: '/properties', label: 'Property Explorer', section: 'Content tools', icon: Search },
  { key: 'lookup', path: '/lookup', label: 'Lookup Tables', section: 'Content tools', icon: Book },
  { key: 'items', path: '/items', label: 'Item Search', section: 'Content tools', icon: Package },
  { key: 'stamps', path: '/stamps', label: 'Stamp Search', section: 'Content tools', icon: ScrollText },
  { key: 'quest-builder', path: '/quest-builder', label: 'Quest Builder', section: 'Content tools', icon: GitBranch },
  { key: 'weenie', path: '/weenie', label: 'Weenie Editor', section: 'Content tools', icon: FileCode, placeholder: true },
  { key: 'combat-calculator', path: '/combat-calculator', label: 'Combat Calculator', section: 'Content tools', icon: Swords },
  { key: 'patch-notes-admin', path: '/patch-notes/manage', label: 'Manage Patch Notes', section: 'Website', icon: FileText },
  { key: 'player-tools-admin', path: '/tools/manage', label: 'Manage Player Tools', section: 'Website', icon: Wrench },
  { key: 'menu-layout', path: '/menu-layout', label: 'Menu Layout', section: 'Website', icon: LayoutList },
  { key: 'params', path: '/params', label: 'Server Params', section: 'Server', icon: Settings },
  { key: 'console', path: '/console', label: 'Console', section: 'Server', icon: Terminal, placeholder: true },
]

/** The portal's own Staff Tools headings, in menu order. Mod pages can be placed under them. */
export const ADMIN_HEADINGS = Array.from(
  new Set(PORTAL_ROUTES.filter(r => !r.menu).map(r => r.section ?? 'Other')),
)

// Headings the portal used to have. Menu Layout settings and mods saved under them still land with the pages they
// were next to. ("Content Tools" needs no entry: heading names ignore case.)
const FORMER_ADMIN_HEADINGS: [string, string][] = [
  ['Monitoring', 'Players'],
  ['Server Management', 'Server'],
]

export const builtInAdminHeading = (name: string) => {
  const key = headingKey(name.trim())
  const current = FORMER_ADMIN_HEADINGS.find(([former]) => headingKey(former) === key)?.[1]
  return current ?? ADMIN_HEADINGS.find(h => headingKey(h) === key)
}

/** The portal's own headings in an area. They keep their places in the menu; added headings follow them. */
export const builtInHeadings = (area: 'player' | 'admin') =>
  area === 'admin' ? ADMIN_HEADINGS : PLAYER_MENUS.map(m => m.label)

export const builtInHeading = (area: 'player' | 'admin', name: string) =>
  area === 'admin' ? builtInAdminHeading(name) : PLAYER_MENUS.map(m => m.label).find(h => headingKey(h) === headingKey(name.trim()))

