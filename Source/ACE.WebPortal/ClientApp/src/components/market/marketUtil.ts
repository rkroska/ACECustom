import { getIconUrl } from '../../utils/icon'

export interface MarketSnapshot {
  wcid: number
  name: string
  stackSize: number
  itemType: number
  tier?: number | null
  rare?: number | null
  setId?: number | null
  wieldReq?: number | null
  icon: number
  iconUnderlay: number
  iconOverlay: number
  iconOverlaySecondary: number
  uiEffects: number
  ints: Record<string, number>
  int64s: Record<string, number>
  floats: Record<string, number>
  bools: Record<string, boolean>
  strings: Record<string, string>
  spells: { id: number; name: string }[]
}

export interface Listing {
  id: number
  wcid: number
  name: string
  stackSize: number
  itemType: number
  tier: number | null
  wieldReq: number | null
  setId: number | null
  setName?: string | null
  seller: string
  currency: string
  price: number
  state: string
  createdAt: string
  endsAt: string
  soldAt: string | null
  buyer?: string | null
  tax?: number | null
  note?: string | null
  mine: boolean
  boughtByMe: boolean
  icon: number
  iconUnderlay: number
  iconOverlay: number
  item: MarketSnapshot | null
}

export interface PriceComp {
  listingId: number
  name: string
  price: number
  stackSize: number
  tier?: number | null
  soldAt: string
}

export interface Suggestion {
  hasPrices: boolean
  quick: number
  fair: number
  high: number
  sales: number
  basis?: string
  closest: PriceComp[]
}

export interface MarketStatus {
  ready: boolean
  enabled: boolean
  exitsEnabled: boolean
  taxRate: number
  maxDays: number
  maxListings: number
  newListingDelaySeconds: number
  minSalesForPrice: number
  currencies: { code: string; name: string }[]
}

export interface WalletInfo {
  balances: { code: string; name: string; free: number; held: number }[]
  waiting: Listing[]
}

export interface MarketCharacter { id: number; name: string; online: boolean }

export interface ItemChoice {
  guid: number
  name: string
  stackSize: number
  equipped: boolean
  refusal: string | null
  snapshot: MarketSnapshot
}

export const CURRENCIES = [
  { code: 'py', name: 'Pyreals' },
  { code: 'lum', name: 'Luminance' },
  { code: 'EC', name: 'Enlightened Coins' },
]

export const ITEM_TYPES: { value: number; label: string }[] = [
  { value: 1, label: 'Melee weapon' },
  { value: 2, label: 'Armor' },
  { value: 4, label: 'Clothing' },
  { value: 8, label: 'Jewelry' },
  { value: 16, label: 'Creature' },
  { value: 32, label: 'Food' },
  { value: 64, label: 'Money' },
  { value: 128, label: 'Misc' },
  { value: 256, label: 'Missile weapon' },
  { value: 512, label: 'Container' },
  { value: 2048, label: 'Gem' },
  { value: 4096, label: 'Spell component' },
  { value: 8192, label: 'Writable' },
  { value: 16384, label: 'Key' },
  { value: 32768, label: 'Caster' },
  { value: 65536, label: 'Portal' },
  { value: 262144, label: 'Promissory note' },
  { value: 524288, label: 'Mana stone' },
  { value: 268435456, label: 'Life stone' },
]

export function itemIconUrl(x: { icon: number; iconUnderlay?: number; iconOverlay?: number; iconOverlaySecondary?: number; uiEffects?: number }): string {
  return getIconUrl({
    iconId: x.icon,
    iconUnderlayId: x.iconUnderlay,
    iconOverlayId: x.iconOverlay,
    iconOverlaySecondaryId: x.iconOverlaySecondary,
    uiEffects: x.uiEffects,
  } as never)
}

export function fmtNum(n: number | null | undefined): string {
  return n == null ? '' : Math.trunc(n).toLocaleString('en-US')
}

/** Short form for big numbers: 1.5b, 25k. */
export function fmtShort(n: number): string {
  const units: [number, string][] = [[1e12, 't'], [1e9, 'b'], [1e6, 'm'], [1e3, 'k']]
  for (const [v, s] of units) {
    if (n >= v) {
      const x = n / v
      return `${x >= 100 ? x.toFixed(0) : x >= 10 ? x.toFixed(1) : x.toFixed(2)}`.replace(/\.0+$|(\.\d*?)0+$/, '$1') + s
    }
  }
  return String(n)
}

/** Reads 1500000, 1,500,000, 1.5m, 25k, 2t, 1.5b. Returns null when it isn't a number. */
export function parseAmount(text: string): number | null {
  const m = /^\s*([0-9][0-9,]*(?:\.[0-9]+)?)\s*([kmbt]?)\s*$/i.exec(text)
  if (!m) return null
  const base = Number(m[1].replace(/,/g, ''))
  const mult = { '': 1, k: 1e3, m: 1e6, b: 1e9, t: 1e12 }[m[2].toLowerCase() as '' | 'k' | 'm' | 'b' | 't']
  const v = Math.round(base * mult)
  return Number.isFinite(v) && v > 0 && v <= Number.MAX_SAFE_INTEGER ? v : null
}

export function endsIn(iso: string): string {
  const ms = new Date(iso).getTime() - Date.now()
  if (ms <= 0) return 'ended'
  const mins = Math.floor(ms / 60000)
  if (mins < 60) return `${Math.max(mins, 1)}m`
  const hours = Math.floor(mins / 60)
  if (hours < 48) return `${hours}h ${mins % 60}m`
  return `${Math.floor(hours / 24)}d ${hours % 24}h`
}

export function fmtDate(iso: string | null | undefined): string {
  return iso ? new Date(iso).toLocaleString() : ''
}

/** "ArmorLevel" -> "Armor Level". */
export function prettyKey(k: string): string {
  return k.replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/_/g, ' ')
}

export function taxFor(price: number, rate: number): number {
  if (rate <= 0) return 0
  return Math.max(1, Math.floor(price * rate))
}

export function errText(e: unknown, fallback: string): string {
  return e instanceof Error && e.message ? e.message : fallback
}
