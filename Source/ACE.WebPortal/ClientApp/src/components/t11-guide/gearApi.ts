import { useEffect, useState } from 'react'

// The gear half of the T11+ guide (/api/t11-guide/gear). Every number here comes from the server: the tier Default rows,
// the levelled charm settings and the world database. Nothing is typed into the page.

/** How a weapon property's value reads: pct = 0..1 as a percent, x = multiplier, vuln = 1 + v as x damage taken,
 *  count = extra targets, num = plain number. */
export type CardUnit = 'pct' | 'x' | 'vuln' | 'count' | 'num'

export interface WeaponCard {
  key: string
  name: string
  on: 'all' | 'melee' | 'missile' | 'melee+missile' | 'caster'
  unit: CardUnit
  what: string
  /** per tier, matching weapons.tiers, when the description differs between them */
  whatByTier?: string[] | null
  chance: (number | null)[]
  min: (number | null)[]
  max: (number | null)[]
}

export interface WeaponGroups { melee1H: number | null; melee2H: number | null; missile: number | null; war: number | null; void: number | null }

export interface ArmorLine {
  key: number
  name: string
  format: string | null
  /** per tier, matching armor.tiers */
  slots: string[]
  always: boolean
  chance: (number | null)[]
  min: number[]
  max: number[]
}

export interface Seller { vendor: string; price: number; currency: string }

export interface Charm {
  name: string
  summary: string
  enabled: boolean
  levels: { level: number; text: string; coins: number }[]
  maxCoins: number
  soldBy: Seller[]
}

export interface Bounty {
  name: string
  tiers: number[]
  regions: string[]
  regionKey: string | null
  tierOfDrop: boolean
  target: string | null
  kills: number | null
  killsMin: number | null
  killsMax: number | null
  /** the count is a mystery until the bounty is started; else a range is rolled when the item drops */
  killsAtStart: boolean
  reward: string | null
  rewardTable: string | null
}

export interface SalvageTier {
  tier: number
  /** 1 in this many kills drops a bag; null = bags are off at this tier */
  oneIn: number | null
  /** the drop odds per monster rank; ranks that drop no bags are left out */
  byRank: { rank: string; oneIn: number }[]
  /** one entry per distinct bag list; ranks that share the same weights are grouped */
  tables: { ranks: string[]; bags: { name: string; share: number; what: string }[] }[]
  baneChance: number
  traits: { name: string; bane: boolean; effect: string }[]
}

export interface GearData {
  weapons: {
    tiers: number[]
    cards: WeaponCard[]
    cap: (number | null)[]
    floor: (number | null)[]
    groups: WeaponGroups[]
    attuned: boolean[]
    bonded: boolean[]
  }
  armor: { tiers: number[]; lines: ArmorLine[]; cap: (number | null)[]; floor: (number | null)[] }
  charms: {
    minTier: number
    maxLevel: number
    levelCaps: { tier: number; cap: number | null }[]
    charms: Charm[]
    gems: { name: string; coins: number; soldBy: Seller[] }[]
  }
  bounties: { enabled: boolean; ledger: boolean; list: Bounty[]; tables: { name: string; items: string[] }[] }
  salvage: { tiers: SalvageTier[] }
}

function isGearData(x: unknown): x is GearData {
  const d = x as GearData
  return !!d && Array.isArray(d.weapons?.tiers) && Array.isArray(d.weapons?.cards) && Array.isArray(d.armor?.lines)
    && Array.isArray(d.charms?.charms) && Array.isArray(d.charms?.gems) && Array.isArray(d.bounties?.list) && Array.isArray(d.bounties?.tables)
    && Array.isArray(d.salvage?.tiers)
}

export function useGearGuide() {
  const [data, setData] = useState<GearData | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    let timer: ReturnType<typeof setTimeout> | undefined
    // a 503 means the server is still building its first answer: ask again a few times before giving up
    const load = (attempt: number) => {
      fetch('/api/t11-guide/gear')
        .then(res => {
          if (res.status === 503 && attempt < 4) {
            timer = setTimeout(() => { if (!cancelled) load(attempt + 1) }, 4000)
            return null
          }
          if (!res.ok) throw new Error(`The server answered ${res.status}.`)
          return res.json()
        })
        .then(json => {
          if (json == null) return
          if (!isGearData(json)) throw new Error('The server sent incomplete gear data. It may need a restart after an update.')
          if (!cancelled) setData(json)
        })
        .catch(e => { if (!cancelled) setError(e instanceof Error ? e.message : String(e)) })
    }
    load(0)
    return () => { cancelled = true; if (timer) clearTimeout(timer) }
  }, [])

  return { data, error }
}
