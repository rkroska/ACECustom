import { api } from './api'
import { StorageMoveAnswer } from '../types'

/** A place as the page and the server name it: "b" + a strongbox's id, "c" + a character's guid (its packs). */
export type Place = `b${number}` | `c${number}`

/** A picked item and where it is. */
export interface PickedItem {
  guid: number
  name: string
  at: Place
  attuned: boolean
}

export interface MoveResult {
  moved: PickedItem[]
  /** Where they are now: the free first strongbox has an id of its own once something is in it. */
  to: Place
  stayed: { name: string; why: string }[]
  /** Why it ended early. */
  stopped: string | null
}

const MOST_AT_ONCE = 250   // VaultManager.SiteMostAtOnce

/** Moves the items, place after place. What the server said it moved before something went wrong is in the answer. */
export async function moveItems(items: PickedItem[], to: Place): Promise<MoveResult> {
  const result: MoveResult = { moved: [], to, stayed: [], stopped: null }
  const places = new Map<Place, PickedItem[]>()
  for (const item of items) if (item.at !== to) places.set(item.at, [...(places.get(item.at) ?? []), item])
  for (const [from, all] of places) {
    for (let n = 0; n < all.length; n += MOST_AT_ONCE) {
      const some = all.slice(n, n + MOST_AT_ONCE)
      try {
        const answer = await api.post<StorageMoveAnswer>('/api/storage/move', { from, to: result.to, items: some.map(i => i.guid) })
        if (!answer) throw new Error('The server gave no answer. Look at both places again.')
        const moved = new Set(answer.moved)
        result.moved.push(...some.filter(i => moved.has(i.guid)))
        result.stayed.push(...answer.stayed.map(s => ({ name: s.name ?? some.find(i => i.guid === s.guid)?.name ?? 'An item', why: s.why })))
        if (answer.boxId) result.to = `b${answer.boxId}`
        result.stopped = answer.stopped ?? null
      } catch (err) {
        // no answer at all is not "nothing was moved": the server goes on with what it has begun
        result.stopped = err instanceof Error && err.name === 'ApiError' ? err.message : 'The answer of the server was lost. Look at both places: some or all of it may have been moved.'
      }
      if (result.stopped) return result
    }
  }
  return result
}
