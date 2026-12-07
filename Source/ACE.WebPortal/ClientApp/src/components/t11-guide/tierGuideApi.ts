import { useEffect, useState } from 'react'

/**
 * Shape of /api/t11-guide (TierGuideController). Every number the T11+ guide shows comes from here, so the page always
 * matches the live server: settings changed in game show on the next load.
 */

export type AugMode = 'off' | 'roll' | 'pool' | 'bands' | 'gems'

export interface AugTier {
  mode: AugMode
  /** True for the T11-T14 aug pool tiers. */
  pool: boolean
  rollOdds?: number
  /** T15+ roll odds once the first weekly band is used up; 0 when there is none. */
  rollOdds2?: number
  /** False for a T11-T14 roll, which has no weekly limit. */
  weeklyBands?: boolean
  band1Kills?: number
  band2Kills?: number
  floorKph?: number
  ceilingKph?: number
  slowWeeks?: number
  fastWeeks?: number
  /** T15+: Creature / Item / Life have a weekly pace of their own beside the roll. */
  cilOwnPace?: boolean
  killsPerReward1?: number
  killsPerReward2?: number
}

export interface TierRow {
  tier: number
  creature: number
  item: number
  life: number
  enlightenment: number
  /** At least one hunting zone of this tier is open. */
  hasZone: boolean
  coinsPerKill: number
  /** Luminance one kill pays at this tier by monster rank (the whole pot, before shares and bonuses); null where it pays none. */
  killLum: { regular: number | null; leader: number | null; boss: number | null }
  augs: AugTier
}

export interface TierGuideData {
  generatedUtc: string
  features: {
    hitGate: boolean
    tierDip: boolean
    tierDipXp: boolean
    killTaskDecimals: boolean
    enlightenmentGateFee: boolean
    itemBounties: boolean
    rares: boolean
    weaponZoneLock: boolean
    armorZoneLock: boolean
    t10Dip: boolean
  }
  firstTier: number
  maxTier: number
  tiers: TierRow[]
  tierDip: { step: number; floor: number; table: { tiersBelow: number; credit: number }[] }
  prestigeCoins: {
    baseAtFirstTier: number
    tierStep: number
    coinHourMinutes: number
    falloff: {
      on: boolean
      start: number
      interval: number
      reduction: number
      max: number
      /** In order. upTo null = runs on with no end. */
      bands: { upTo: number | null; share: number }[]
    }
  }
  augs: {
    poolOn: boolean
    huntingOn: boolean
    schoolGemsOn: boolean
    gemsAsLoot: boolean
    attackShare: number
    rollMaxPerHour: number
    skillsStopWeekly: boolean
    poolFirstTier: number
    poolLastTier: number
    weekReset: { day: string; hour: number; timeZone: string; nextUtc: string }
  }
  enlightenmentGates: {
    enlightenment: number
    skippedBy: string
    pyreals: number
    enlightenedCoins: number
    prestigeCoins: number
  }[]
  bounties: { startingSlots: number; ledgerGrowth: number[]; confirmSeconds: number }
  loot: {
    setPieceChance: number
    essenceChance: number
    mundaneChance: number
    aetheria: boolean
    rares: {
      pristine: boolean
      ascendant: boolean
      ascendantTierBonus: number
      oneTierBelowShare: number
      twoTiersBelowShare: number
    }
  }
  t10Dip: { step: number; maxTier: number; table: { tier: number; keep: number }[] }
}

function isGuideData(json: unknown): json is TierGuideData {
  const d = json as TierGuideData
  return !!d && !!d.features && Array.isArray(d.tiers) && !!d.tierDip && Array.isArray(d.tierDip.table)
    && !!d.prestigeCoins?.falloff && Array.isArray(d.prestigeCoins.falloff.bands)
    && !!d.augs?.weekReset && Array.isArray(d.enlightenmentGates) && !!d.bounties && !!d.loot?.rares && !!d.t10Dip
    && d.tiers.every(t => typeof t.tier === 'number' && !!t.augs && typeof t.augs.mode === 'string')
}

export function useTierGuide() {
  const [data, setData] = useState<TierGuideData | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    fetch('/api/t11-guide')
      .then(res => {
        if (!res.ok) throw new Error(`The server answered ${res.status}.`)
        return res.json()
      })
      .then(json => {
        if (!isGuideData(json)) throw new Error('The server sent incomplete guide data. It may need a restart after an update.')
        if (!cancelled) setData(json)
      })
      .catch(e => { if (!cancelled) setError(e instanceof Error ? e.message : String(e)) })
    return () => { cancelled = true }
  }, [])

  return { data, error }
}
