/** What a search with keywords looked for: 'items with Fire Rend and "bow" in the name, or named "fire rend bow"'; null = a name search. */
export function keywordsText(r: { keywords?: string[]; keywordName?: string; alsoAName?: boolean } | null | undefined, q: string): string | null {
  if (!r?.keywords?.length) return null
  return `items with ${r.keywords.join(' + ')}${r.keywordName ? ` and "${r.keywordName}" in the name` : ''}${r.alsoAName ? `, or named "${q}"` : ''}`
}
