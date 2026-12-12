import {
  LucideIcon,
  User,
  Rocket,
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
  { key: 'how-to-play', path: '/how-to-play', label: 'How to Play', section: 'Player', icon: Rocket, menu: 'start' },
  { key: 'characters', path: '/characters', label: 'Characters', icon: User, menu: 'account' },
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
  { key: 'patch-notes', path: '/patch-notes', label: 'Patch Notes', section: 'Player', icon: FileText, menu: 'start' },
  { key: 'players', path: '/players', label: 'Player List', section: 'Monitoring', icon: Users },
  { key: 'corpse-finder', path: '/corpse-finder', label: 'Corpse Finder', section: 'Monitoring', icon: Skull },
  { key: 'pet-naming', path: '/pet-names', label: 'Name Approvals', section: 'Monitoring', icon: Tag },
  { key: 'audit-log', path: '/audit', label: 'Audit Log', section: 'Monitoring', icon: ClipboardList },
  { key: 'pyreal-ledger', path: '/audit/pyreals', label: 'Pyreal Ledger', section: 'Monitoring', icon: Coins },
  { key: 'economy', path: '/audit/economy', label: 'Economy', section: 'Monitoring', icon: Landmark },
  { key: 'kill-rates', path: '/audit/kill-rates', label: 'Kill Rates', section: 'Monitoring', icon: Gauge },
  { key: 'map', path: '/map', label: '3D Showroom', section: 'Content Tools', icon: Globe, placeholder: false, menu: 'tools' },
  { key: 'combat-calculator', path: '/combat-calculator', label: 'Combat Calculator', section: 'Content Tools', icon: Swords },
  { key: 'pet-breeding', path: '/pet-breeding', label: 'Pet Breeding', section: 'Content Tools', icon: Heart, menu: 'tools' },
  { key: 'properties', path: '/properties', label: 'Property Explorer', section: 'Content Tools', icon: Search },
  { key: 'lookup', path: '/lookup', label: 'Lookup Tables', section: 'Content Tools', icon: Book },
  { key: 'items', path: '/items', label: 'Item Search', section: 'Content Tools', icon: Package },
  { key: 'stamps', path: '/stamps', label: 'Stamp Search', section: 'Content Tools', icon: ScrollText },
  { key: 'quest-builder', path: '/quest-builder', label: 'Quest Builder', section: 'Content Tools', icon: GitBranch },
  { key: 'weenie', path: '/weenie', label: 'Weenie Editor', section: 'Content Tools', icon: FileCode, placeholder: true },
  { key: 'console', path: '/console', label: 'Console', section: 'Server Management', icon: Terminal, placeholder: true },
  { key: 'params', path: '/params', label: 'Server Params', section: 'Server Management', icon: Settings },
  { key: 'bonuses', path: '/bonuses', label: 'Bonuses', section: 'Server Management', icon: Sparkles },
  { key: 'zone-control', path: '/zone-control', label: 'Zone Control', section: 'Server Management', icon: SlidersHorizontal },
  { key: 'bounties', path: '/bounties', label: 'Bounties', section: 'Server Management', icon: Coins },
  { key: 'tiered-colosseum', path: '/tiered-colosseum', label: 'Tiered Colosseum', section: 'Server Management', icon: Swords },
  { key: 'events', path: '/events', label: 'Server Events', section: 'Server Management', icon: Calendar },
  { key: 'portal-security', path: '/portal-security', label: 'Portal Security', section: 'Server Management', icon: Shield },
  { key: 'patch-notes-admin', path: '/patch-notes/manage', label: 'Manage Patch Notes', section: 'Server Management', icon: FileText },
  { key: 'player-tools-admin', path: '/tools/manage', label: 'Manage Player Tools', section: 'Server Management', icon: Wrench },
  { key: 'menu-layout', path: '/menu-layout', label: 'Menu Layout', section: 'Server Management', icon: LayoutList },
  { key: 'discord-roles', path: '/discord-roles', label: 'Discord Roles', section: 'Server Management', icon: MessageCircle },
]

/** The portal's own Staff Tools headings, in menu order. Mod pages can be placed under them. */
export const ADMIN_HEADINGS = Array.from(
  new Set(PORTAL_ROUTES.filter(r => !r.menu).map(r => r.section ?? 'Other')),
)

export const builtInAdminHeading = (name: string) =>
  ADMIN_HEADINGS.find(h => headingKey(h) === headingKey(name.trim()))

/** The portal's own headings in an area. They keep their places in the menu; added headings follow them. */
export const builtInHeadings = (area: 'player' | 'admin') =>
  area === 'admin' ? ADMIN_HEADINGS : PLAYER_MENUS.map(m => m.label)

export const builtInHeading = (area: 'player' | 'admin', name: string) =>
  builtInHeadings(area).find(h => headingKey(h) === headingKey(name.trim()))

