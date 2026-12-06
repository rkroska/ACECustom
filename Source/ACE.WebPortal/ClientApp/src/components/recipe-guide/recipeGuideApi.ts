import { useCallback, useEffect, useState } from 'react'
import { api } from '../../services/api'
import { useAuthStore } from '../../store/useAuthStore'

/** Shapes of /api/recipe-guide (RecipeGuideController). Every value comes live from the world database. */

export interface ItemRef {
  wcid: number
  name: string
  /** /api/icon/... url, or null when the item has no icon. */
  icon: string | null
}

export interface QuickPick {
  name: string
  /** One id opens that item; several (items sharing a name) open a search for the name. */
  wcids: number[]
  icon: string | null
}

export interface EnlightenmentBand {
  minLevel: number
  maxLevel: number | null
  /** Items needed to reach level T = max(0, T - countMinus). */
  countMinus: number
  label: string
  /** The band also needs a quest unlock (or the gate fee). */
  needsFlag: boolean
  item: ItemRef
}

export interface GoalsData {
  groups: { name: string; picks: QuickPick[] }[]
  enlightenment: EnlightenmentBand[]
}

export interface SearchResult extends ItemRef {
  made: number
  used: number
}

export interface CraftSide {
  items: ItemRef[]
  /** All items that fit this slot; items lists only the first ones. */
  total: number
  /** The item stays in the pack after the recipe. */
  kept: boolean
  amount: number
}

export interface CraftRecipe {
  id: number
  skill: string | null
  difficulty: number | null
  tool: CraftSide
  target: CraftSide
  /** Null: the recipe changes the target itself. */
  result: ItemRef | null
  resultAmount: number
  fail: ItemRef | null
  failAmount: number
  canFail: boolean
}

export type TurnInKind = 'give' | 'show' | 'use' | 'open' | 'talk'

export interface Spot {
  coords: string | null
  indoors: boolean
  place: string | null
}

export interface TurnIn {
  kind: TurnInKind
  npc: { name: string; wcid: number; icon: string | null; spots: Spot[] }
  /** amount -1 = all you carry; kept = shown to the NPC, not taken. */
  inputs: { item: ItemRef; amount: number; kept: boolean }[]
  /** chance = one of several possible rewards. */
  outputs: { item: ItemRef; amount: number; chance: boolean }[]
  /** Depends on quest progress or a timer. */
  conditional: boolean
  /** From the quest the reward stamps: seconds between solves (0 = no wait), solves allowed (null = no limit), who shares it. */
  timer: { seconds: number; maxSolves: number | null; scope: 'character' | 'account' | 'ip' | 'everyone' | 'fellowship'; perIp: number | null } | null
}

export interface RecipeSection {
  craft: CraftRecipe[]
  craftTotal: number
  turnIns: TurnIn[]
  turnInTotal: number
}

export interface ItemData {
  item: ItemRef
  made: RecipeSection
  used: RecipeSection
}

const isObject = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null

async function getJson(url: string): Promise<unknown> {
  const res = await fetch(url)
  if (res.status === 404) throw new Error('That item was not found.')
  if (!res.ok) throw new Error(`The server answered ${res.status}.`)
  return res.json()
}

/** Runs one fetch per key change; drops answers that arrive after the key moved on. */
function useFetch<T>(url: string | null, check: (v: unknown) => v is T) {
  const [state, setState] = useState<{ url: string | null; data: T | null; error: string | null }>({ url: null, data: null, error: null })

  useEffect(() => {
    if (!url) return
    let cancelled = false
    getJson(url)
      .then(json => {
        if (!check(json)) throw new Error('The server sent incomplete data. It may need a restart after an update.')
        if (!cancelled) setState({ url, data: json, error: null })
      })
      .catch(err => { if (!cancelled) setState({ url, data: null, error: err instanceof Error ? err.message : String(err) }) })
    return () => {
      cancelled = true
      // Don't show an old error when this url is asked for again.
      setState(s => s.error ? { url: null, data: null, error: null } : s)
    }
  }, [url, check])

  const current = state.url === url
  return { data: current ? state.data : null, error: current ? state.error : null, loading: !!url && !current }
}

const isGoals = (v: unknown): v is GoalsData => isObject(v) && Array.isArray(v.groups) && Array.isArray(v.enlightenment)
const isSearch = (v: unknown): v is { results: SearchResult[] } => isObject(v) && Array.isArray(v.results)
const isItem = (v: unknown): v is ItemData => isObject(v) && isObject(v.item) && isObject(v.made) && isObject(v.used)

/** The most entries the server sends in one list (RecipeGuideController.MaxLimit). */
export const MAX_LIST = 500

export const useGoals = () => useFetch('/api/recipe-guide/goals', isGoals)

export function useSearch(query: string) {
  const q = query.trim()
  const { data, error, loading } = useFetch(q.length >= 2 ? `/api/recipe-guide/search?q=${encodeURIComponent(q)}` : null, isSearch)
  return { results: data?.results ?? null, error, loading }
}

/** Hide editor state. Only Developer+ accounts ask the server; for everyone else canEdit stays false. */
export interface AdminState {
  canEdit: boolean
  hidden: ItemRef[]
}

const isAdmin = (v: unknown): v is AdminState => isObject(v) && typeof v.canEdit === 'boolean' && Array.isArray(v.hidden)
const DEVELOPER = 4

export function useRecipeAdmin() {
  const accessLevel = useAuthStore(s => s.accessLevel)
  const mayEdit = (accessLevel ?? 0) >= DEVELOPER
  const [state, setState] = useState<AdminState>({ canEdit: false, hidden: [] })
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    if (!mayEdit) { setState({ canEdit: false, hidden: [] }); return }
    let cancelled = false
    api.get<unknown>('/api/recipe-guide/admin')
      .then(v => { if (!cancelled && isAdmin(v)) setState(v) })
      .catch(() => { /* not an editor after all: the page stays read-only */ })
    return () => { cancelled = true }
  }, [mayEdit])

  const setHidden = useCallback(async (wcid: number, hidden: boolean) => {
    setBusy(true); setError(null)
    try {
      const v = await api.post<unknown>('/api/recipe-guide/hidden', { wcid, hidden })
      if (isAdmin(v)) setState(v)
      if (isObject(v) && v.saved === false) setError('Applied, but not saved to the database yet. The server will try again; check it is saved before a restart.')
    } catch (e) {
      setError(e instanceof Error ? e.message : 'The change was refused.')
    } finally {
      setBusy(false)
    }
  }, [])

  const clearError = useCallback(() => setError(null), [])
  const isHidden = useCallback((wcid: number) => state.hidden.some(h => h.wcid === wcid), [state.hidden])
  return { ...state, isHidden, setHidden, error, clearError, busy }
}

export type RecipeAdmin = ReturnType<typeof useRecipeAdmin>

export function useItem(wcid: number | null, all: boolean) {
  return useFetch(wcid ? `/api/recipe-guide/item/${wcid}${all ? `?limit=${MAX_LIST}` : ''}` : null, isItem)
}
