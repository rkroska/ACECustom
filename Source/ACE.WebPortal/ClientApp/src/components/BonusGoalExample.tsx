import { Example, V } from './ZoneControlExamples'

// Worked example for the Bonuses page's Goals tab: the Gauntlet shiny week from docs/HOWTO_GAUNTLET_SHINY_WEEK.md, run end to end
// on the local test server on 2026-12-03. "Load into the form" only fills a New goal form; nothing is saved until staff press Save.

/** The example goal's settings, in the shape the goal form edits (everything else stays at the form's defaults). */
export const GAUNTLET_EXAMPLE = {
  id: 'gauntlet-300',
  name: 'Gauntlet Shiny Week',
  description: '300 Gauntlet wins unlock double shiny chance for a week.',
  kind: 'quest',
  quest: 'GauntletWinsCounter',
  target: 300,
  maxPerAccount: 0,
  durationHours: 168,
  cooldownHours: 720,
  windowHours: 0,
  bonuses: [{ reward: 'Shiny', mult: 2 }],
}

/** A free id for the example: gauntlet-300, or gauntlet-300-2, -3 ... when that one is taken (so loading never edits a goal). */
export const freeExampleId = (taken: string[]) => {
  const ids = new Set(taken.map(t => t.toLowerCase()))
  if (!ids.has(GAUNTLET_EXAMPLE.id)) return GAUNTLET_EXAMPLE.id
  for (let n = 2; ; n++) if (!ids.has(`${GAUNTLET_EXAMPLE.id}-${n}`)) return `${GAUNTLET_EXAMPLE.id}-${n}`
}

export function GoalExample({ onLoad, ro }: { onLoad: () => void; ro: boolean }) {
  return (
    <Example id="bonus-goal-gauntlet" title="See example: 300 Gauntlet wins unlock a 2x shiny week">
      <ol className="list-decimal pl-5 space-y-1">
        <li>Press <V>New goal</V>. Id <V>gauntlet-300</V> (lower case, unused), name players see <V>Gauntlet Shiny Week</V>, and a
          short description such as <V>300 Gauntlet wins unlock double shiny chance for a week.</V></li>
        <li>Requirement: <V>Quest completions (quest flag)</V>, quest flag <V>GauntletWinsCounter</V>.</li>
        <li>Target <V>300</V>. Max per account <V>0</V>, so every win counts (1 would need 300 different accounts).</li>
        <li>Bonus length <V>168</V> hours (7 days), cooldown <V>720</V> hours, time limit <V>0</V>.</li>
        <li>Under "Bonus unlocked for everyone", keep one row: <V>Shiny spawn chance</V> x<V>2</V>.</li>
        <li>Press <V>Save goal</V> (it is saved off), then <V>Start</V>. The count starts at 0 and is announced.</li>
      </ol>
      <p>
        What counts: each time a player claims the stage 12 victory from a Master of the Gauntlet adds 1 (every fellowship
        member who claims counts). Wins from before Start do not count. Players see it with <V>/goals</V> and on Active Bonuses.
      </p>
      <p>
        At 300 the bonus turns on by itself for 7 days and doubles <V>creature_variant_chance</V> for monsters that spawn while it
        is on, stacking with other shiny bonuses up to the x3 cap. To run it only once, press Stop after the week, during the
        cooldown (Stop while the bonus is on ends it at once).
      </p>
      <div className="pt-1">
        <button type="button" disabled={ro} onClick={onLoad}
          className="px-2.5 py-1 rounded-md border border-blue-500/40 bg-blue-600/20 text-blue-300 hover:bg-blue-600/30 font-bold uppercase tracking-wider text-[10px] disabled:opacity-40 disabled:cursor-not-allowed">
          Load into the form
        </button>
        <span className="ml-2 text-neutral-500">Fills a New goal form only. Check it, then press Save goal yourself.</span>
      </div>
    </Example>
  )
}
