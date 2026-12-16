/** What a search with keywords looked for: 'items with Fire Rend and "bow" in the name, or "fire rend bow" in the name'; null = a name search.
 *  The whole search is shown as the server read it: quotes off, one space between words. */
export function keywordsText(r: { keywords?: string[]; keywordName?: string; alsoAName?: boolean } | null | undefined, q: string): string | null {
  if (!r?.keywords?.length) return null
  const whole = q.replace(/"/g, ' ').replace(/\s+/g, ' ').trim()
  const named = whole.includes(' ') ? `"${whole}" in the name` : `the word "${whole}" in the name`   // one word: as a whole word only
  return `items with ${r.keywords.join(' + ')}${r.keywordName ? ` and "${r.keywordName}" in the name` : ''}${r.alsoAName ? `, or ${named}` : ''}`
}
