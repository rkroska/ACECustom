import { useEffect, useState } from 'react'

/** Shape of /api/beyond-retail (BeyondRetailController). */
export interface BeyondRetailData {
  features: {
    bank: boolean
    enlightenment: boolean
    questBonus: boolean
    deeds: boolean
    zoneTiers: boolean
    rares: boolean
    pets: boolean
    petBond: boolean
    petPotency: boolean
    breeding: boolean
    forge: boolean
    dressingRoom: boolean
    itemRename: boolean
    powerball: boolean
    personalLifestone: boolean
    tierDip: boolean
  }
  numbers: {
    questBonusXpPerQuest: number
    enlightenmentXpPerLevel: number
    deedsMaxTier: number
    deedsQbPerTier: number
    tierMin: number
    tierMax: number
    petBondLevelCap: number
    powerballTicketLuminance: number
  }
  /** Null when the world database could not be counted; the page then leaves the counts out. */
  content: { objects: number; creatures: number; quests: number } | null
}

export function useBeyondRetail() {
  const [data, setData] = useState<BeyondRetailData | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    fetch('/api/beyond-retail')
      .then(res => {
        if (!res.ok) throw new Error(`The server answered ${res.status}.`)
        return res.json()
      })
      .then(json => {
        if (!isData(json)) throw new Error('The server sent incomplete data. It may need a restart after an update.')
        if (!cancelled) setData(json)
      })
      .catch(err => { if (!cancelled) setError(err instanceof Error ? err.message : String(err)) })
    return () => { cancelled = true }
  }, [])

  return { data, error }
}

const isObject = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null

function isData(v: unknown): v is BeyondRetailData {
  return isObject(v) && isObject(v.features) && isObject(v.numbers)
}
