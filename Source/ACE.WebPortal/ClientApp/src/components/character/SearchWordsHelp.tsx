/** The words the item search reads from what an item has, not its name (server: VaultManager.SearchWords). Words mix: "fire rend bow". */
const GROUPS: [string, string][] = [
  ['Imbues', 'rend, fire rend (also armor, slash, pierce, bludgeon, acid, cold, lightning, nether), crit strike / cs, crippling blow / cb, imbued'],
  ['Slayers', 'slayer, or the creature: olthoi slayer, undead slayer ...'],
  ['Ratings', 'dr (damage rating), drr (damage resist), crit, cr (crit resist), cd (crit damage), cdr (crit damage resist), heal boost, max health'],
  ['Sets', 'set, or the set: adepts set, defenders set ...'],
  ['Other', 'attuned, bonded, rare'],
  ['Tiers', 't16, t11-t15, t16+, no tier (T10 and lower)'],
]

export default function SearchWordsHelp({ className = '' }: { className?: string }) {
  return (
    <details className={`text-[12px] text-neutral-500 shrink-0 ${className}`}>
      <summary className="cursor-pointer select-none hover:text-neutral-300 w-fit">Search words</summary>
      <div className="mt-1.5 grid gap-1 sm:grid-cols-[auto_1fr] sm:gap-x-3">
        {GROUPS.map(([name, words]) => (
          <div key={name} className="contents">
            <span className="font-bold text-neutral-400">{name}</span>
            <span>{words}</span>
          </div>
        ))}
        <span className="sm:col-span-2 text-neutral-600">Words mix with a name: "fire rend bow", "t16 olthoi slayer". Up to 6 at once. A word in quotes is only a name: "set".</span>
      </div>
    </details>
  )
}
