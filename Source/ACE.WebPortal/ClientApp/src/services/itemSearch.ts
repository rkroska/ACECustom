import { api } from './api'
import { AccountItemSearchResult } from '../types'

/** A little over the server's one-search-per-account cooldown (CharacterController.AccountItemSearchCooldown). */
const COOLDOWN_RETRY_MS = 2100

/**
 * Searches every character and strongbox of the logged-in account - or, for staff, of the account `character` is on.
 * A search within the cooldown of the last one is refused (429): it waits that out and asks once more, unless `isStale` says
 * nobody wants the answer any more.
 */
export async function searchItems(q: string, isStale: () => boolean, character?: number): Promise<AccountItemSearchResult | null> {
  const ask = () => api.get<AccountItemSearchResult>(
    `/api/character/inventory-search?q=${encodeURIComponent(q)}${character ? `&character=${character}` : ''}`)
  try {
    return await ask()
  } catch (err) {
    if ((err as { code?: string }).code !== '429') throw err
    await new Promise(resolve => setTimeout(resolve, COOLDOWN_RETRY_MS))
    if (isStale()) throw err
    return ask()
  }
}
