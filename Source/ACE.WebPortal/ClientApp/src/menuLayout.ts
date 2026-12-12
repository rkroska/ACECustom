/**
 * The Menu Layout page's working copy. arrange() orders pages the way the server does (ModMenuLayout.Apply in
 * ACE.Server), so what the editor shows is what the menu will list after saving.
 */
import { ModMenuArea, groupByHeading, headingKey } from './modPages'
import { builtInHeading, builtInHeadings } from './portalRoutes'

export const MAX_HEADING_LENGTH = 40
const MAX_ORDER = 10000
const MAX_HEADINGS = 100

export interface LayoutPage {
  id: string
  title: string
  icon?: string | null
  /** Who sees it, as the mod registered it; null = anyone. Not editable. */
  minAccess: number | null
  modOrder: number
  /** Where the mod registered it: this heading in the player menu. */
  modHeading: string
  area: ModMenuArea
  heading: string
  /** The saved position in its heading, or null while it is where the mod put it. */
  placedOrder: number | null
}

export type HeadingOrders = Record<ModMenuArea, string[]>

export interface Draft {
  pages: LayoutPage[]
  headings: HeadingOrders
  resetAll: boolean
}

export interface LayoutResponse {
  revision: number
  playerHeadings: string[]
  adminHeadings: string[]
  /** Saved places of pages whose mod is not loaded. */
  notLoaded: number
  pages: LayoutPage[]
}

// A portal heading is always written the portal's way, so an old or differently cased name cannot make a second one.
const currentHeading = (p: LayoutPage): LayoutPage => ({ ...p, heading: builtInHeading(p.area, p.heading) ?? p.heading })

export const draftFrom = (r: LayoutResponse): Draft => ({
  pages: r.pages.map(currentHeading),
  headings: { player: r.playerHeadings, admin: r.adminHeadings },
  resetAll: false,
})

const same = (a: string, b: string) => headingKey(a) === headingKey(b)

// Compared by character code after upper-casing, like the server's OrdinalIgnoreCase.
const compareText = (a: string, b: string) => {
  const x = headingKey(a)
  const y = headingKey(b)
  return x < y ? -1 : x > y ? 1 : 0
}

const byMod = (a: LayoutPage, b: LayoutPage) => a.modOrder - b.modOrder || compareText(a.title, b.title)

/** One area's headings and their pages, in menu order. */
export function arrange(draft: Draft, area: ModMenuArea): [string, LayoutPage[]][] {
  const saved = draft.headings[area]
  const rank = (name: string) => saved.findIndex(h => same(h, name))
  const groups = groupByHeading(draft.pages.filter(p => p.area === area), p => p.heading).map(([name, pages]) => {
    const inModOrder = [...pages].sort(byMod)
    const at = rank(name)
    const builtIn = builtInHeading(area, name)
    return {
      name: builtIn ?? (at < 0 ? inModOrder[0].heading : saved[at]),
      // The portal's own headings keep their places, ahead of added ones.
      fixed: builtIn ? builtInHeadings(area).indexOf(builtIn) : builtInHeadings(area).length,
      at: at < 0 ? Number.MAX_SAFE_INTEGER : at,
      first: inModOrder[0],
      pages: [...inModOrder].sort((a, b) => (a.placedOrder ?? Number.MAX_SAFE_INTEGER) - (b.placedOrder ?? Number.MAX_SAFE_INTEGER)),
    }
  })
  groups.sort((a, b) => a.fixed - b.fixed || a.at - b.at || byMod(a.first, b.first))
  return groups.map(g => [g.name, g.pages])
}

/** Headings an admin can pick in an area: the portal's own, and the ones in use. */
export function headingChoices(draft: Draft, area: ModMenuArea): string[] {
  const names = [...builtInHeadings(area), ...arrange(draft, area).map(([name]) => name)]
  return names.filter((name, i) => names.findIndex(n => same(n, name)) === i)
}

/** Puts a page in another area or heading, after the pages already placed there. */
export function movePage(draft: Draft, id: string, area: ModMenuArea, typed: string): Draft {
  const heading = typed.trim().slice(0, MAX_HEADING_LENGTH).trim()
  const page = draft.pages.find(p => p.id === id)
  if (!page || !heading) return draft
  // An existing heading keeps its spelling.
  // An old portal heading name goes to the heading it is listed under.
  const name = builtInHeading(area, heading) ?? headingChoices(draft, area).find(h => same(h, heading)) ?? heading
  if (page.area === area && same(page.heading, name)) return draft
  // The pages already placed there, in the order the menu lists them.
  const placed = (arrange(draft, area).find(([h]) => same(h, name))?.[1] ?? [])
    .filter(p => p.id !== id && p.placedOrder !== null)
  let placedOrder = placed.length ? placed[placed.length - 1].placedOrder! + 1 : 0
  // At the highest number the server takes, number them again from 0 so the moved page still goes after them.
  const renumbered = new Map<string, number>()
  if (placedOrder > MAX_ORDER) {
    placed.forEach((p, i) => renumbered.set(p.id, i))
    placedOrder = placed.length
  }
  return {
    ...draft,
    pages: draft.pages.map(p => {
      if (p.id === id) return { ...p, area, heading: name, placedOrder }
      const at = renumbered.get(p.id)
      return at === undefined ? p : { ...p, placedOrder: at }
    }),
  }
}

/**
 * Moves a page up or down inside its heading. Placed pages are listed ahead of the others, so only as many from the
 * top as the new order needs are given a position; the rest keep following their mod's order.
 */
export function shiftPage(draft: Draft, id: string, by: -1 | 1): Draft {
  const page = draft.pages.find(p => p.id === id)
  if (!page) return draft
  const group = arrange(draft, page.area).find(([name]) => same(name, page.heading))!
  const ids = group[1].map(p => p.id)
  const from = ids.indexOf(id)
  const to = from + by
  if (to < 0 || to >= ids.length) return draft
  ;[ids[from], ids[to]] = [ids[to], ids[from]]
  // Sorted from the draft's own order, so ties break as they do in arrange().
  const inModOrder = draft.pages.filter(p => ids.includes(p.id)).sort(byMod).map(p => p.id)
  const rank = ids.map(i => inModOrder.indexOf(i))
  // Pages placed before stay placed, so the positions reach at least the last of them.
  let count = 1 + Math.max(-1, ...group[1].filter(p => p.placedOrder !== null).map(p => ids.indexOf(p.id)))
  while (rank.slice(count).some((r, i, rest) => i > 0 && r < rest[i - 1])) count++
  return {
    ...draft,
    pages: draft.pages.map(p => {
      const at = ids.indexOf(p.id)
      return at < 0 || at >= count ? p : { ...p, placedOrder: at }
    }),
  }
}

/** Whether a heading may move that way: the portal's own headings don't move, nor go past. */
export function canShiftHeading(draft: Draft, area: ModMenuArea, name: string, by: -1 | 1): boolean {
  const movable = movableHeadings(draft, area)
  const at = movable.findIndex(h => same(h, name))
  return at >= 0 && at + by >= 0 && at + by < movable.length
}

const movableHeadings = (draft: Draft, area: ModMenuArea) =>
  arrange(draft, area)
    .map(([name]) => name)
    .filter(name => !builtInHeading(area, name))

export function shiftHeading(draft: Draft, area: ModMenuArea, name: string, by: -1 | 1): Draft {
  if (!canShiftHeading(draft, area, name, by)) return draft
  const order = movableHeadings(draft, area)
  const from = order.findIndex(h => same(h, name))
  ;[order[from], order[from + by]] = [order[from + by], order[from]]
  // Saved places of headings that are not on screen (their mod is not loaded) are kept at the end.
  const hidden = draft.headings[area].filter(h => !order.some(o => same(o, h)))
  // The server takes a limited list, so the last of the unused places are dropped.
  return { ...draft, headings: { ...draft.headings, [area]: [...order, ...hidden].slice(0, MAX_HEADINGS) } }
}

const asRegistered = (p: LayoutPage): LayoutPage =>
  currentHeading({ ...p, area: 'player', heading: p.modHeading, placedOrder: null })

export const resetPage = (draft: Draft, id: string): Draft => ({
  ...draft,
  pages: draft.pages.map(p => (p.id === id ? asRegistered(p) : p)),
})

export const resetEverything = (draft: Draft): Draft => ({
  pages: draft.pages.map(asRegistered),
  headings: { player: [], admin: [] },
  resetAll: true,
})

const placementOf = (p: LayoutPage) =>
  p.placedOrder === null ? null : { area: p.area, heading: p.heading, order: p.placedOrder }

/** What to send to the server: only what differs from what was loaded. Null when nothing does. */
export function changeFrom(saved: LayoutResponse, draft: Draft) {
  // A saved old heading name counts as a change, so saving writes the current one and the menu orders as shown here.
  // A difference of case alone does not.
  const stored = (p: LayoutPage) => {
    const now = currentHeading(p)
    return same(now.heading, p.heading) ? now : p
  }
  const before = new Map(saved.pages.map(p => [p.id, JSON.stringify(placementOf(stored(p)))]))
  const pages: Record<string, ReturnType<typeof placementOf>> = {}
  for (const page of draft.pages) {
    const placement = placementOf(page)
    // After Reset all the server starts empty, so every placed page is sent again.
    const changed = draft.resetAll ? placement !== null : JSON.stringify(placement) !== before.get(page.id)
    if (changed) pages[page.id] = placement
  }
  const headings = (area: ModMenuArea, was: string[]) =>
    draft.resetAll || JSON.stringify(draft.headings[area]) !== JSON.stringify(was) ? draft.headings[area] : null
  const playerHeadings = headings('player', saved.playerHeadings)
  const adminHeadings = headings('admin', saved.adminHeadings)
  if (!draft.resetAll && !Object.keys(pages).length && !playerHeadings && !adminHeadings) return null
  return { revision: saved.revision, resetAll: draft.resetAll, pages, playerHeadings, adminHeadings }
}
