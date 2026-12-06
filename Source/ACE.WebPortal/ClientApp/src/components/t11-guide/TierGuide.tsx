import { useEffect, useState, type ReactNode } from 'react'
import { Activity, AlertTriangle, ChevronDown, Crosshair, HelpCircle, Mountain } from 'lucide-react'
import { Cmd, Disabled } from '../pet-guide/ui'
import { api } from '../../services/api'
import { useAuthStore } from '../../store/useAuthStore'
import { num, pct } from '../pet-guide/format'
import { useTierGuide, type AugTier, type TierGuideData, type TierRow } from './tierGuideApi'
import GearGuide from './GearGuide'

/**
 * Public player guide to T11 and above (#/t11). Every number comes from /api/t11-guide; the tier checker asks
 * /api/t11-guide/check, which runs the game's own tier rules.
 */
export default function TierGuide() {
  const { data, error } = useTierGuide()

  return (
    <div className="absolute inset-0 bg-neutral-950 text-neutral-200 overflow-y-auto overflow-x-hidden p-4 md:p-8 font-sans selection:bg-violet-500/30">
      <div className="absolute top-[-10%] left-[-10%] w-[50%] h-[50%] rounded-full bg-violet-500/10 blur-[120px] pointer-events-none" />
      <div className="absolute bottom-[-10%] right-[-10%] w-[50%] h-[50%] rounded-full bg-amber-500/10 blur-[120px] pointer-events-none" />

      <div className="max-w-4xl mx-auto space-y-8 relative z-10">
        <div className="flex items-center gap-4 border-b border-neutral-800/80 pb-5">
          <div className="w-12 h-12 rounded-xl bg-gradient-to-tr from-violet-600 to-amber-500 flex items-center justify-center shadow-lg shadow-violet-500/20">
            <Mountain className="w-6 h-6 text-white" />
          </div>
          <div>
            <h1 className="text-2xl md:text-3xl font-extrabold tracking-tight text-white">T11+ Guide</h1>
            <p className="text-xs md:text-sm text-neutral-400 font-medium">Where you stand, where to hunt, and what you need next.</p>
          </div>
        </div>

        <div className="flex items-start gap-2 text-[13px] text-amber-200/90 bg-amber-500/10 border border-amber-500/30 rounded-xl px-4 py-3">
          <AlertTriangle className="w-4 h-4 shrink-0 mt-0.5" />
          <span>Every value on this page is read live from the server and is liable to change at any time as T11+ is balanced. Treat it as a guide to how things work today, not a promise.</span>
        </div>

        {error && (
          <div className="flex items-center gap-2 text-sm text-rose-300 bg-rose-500/10 border border-rose-500/30 rounded-xl px-4 py-3">
            <AlertTriangle className="w-4 h-4 shrink-0" />
            The guide could not load the server's T11+ settings ({error}). Try again in a moment.
          </div>
        )}

        {!data && !error && (
          <div className="flex flex-col items-center justify-center py-24 gap-4 text-neutral-500">
            <Activity className="w-8 h-8 animate-spin opacity-50" />
            <div className="text-[10px] font-black uppercase tracking-[0.2em]">Loading the guide</div>
          </div>
        )}

        {data && <Guide data={data} />}
      </div>
    </div>
  )
}

// ---- small helpers ----------------------------------------------------------------------------

/**
 * Coins per 100 kills, so tiers compare at a glance (a "1 per N kills" form rounds T23-T25 all to "1 per 2").
 * 0.05 -> "5 per 100 kills"; 0.6386 -> "63.9 per 100 kills".
 */
function coinRate(perKill: number): string {
  if (!(perKill > 0)) return 'none'
  const per100 = perKill * 100
  return `${num(+per100.toFixed(per100 < 100 ? 1 : 0))} per 100 kills`
}
const odds = (n: number | undefined) => (n && n >= 1 ? `1 in ${num(Math.round(n))}` : '-')
const weeks = (w: number | undefined) => (w && w > 0 ? `${+w.toFixed(1)} weeks` : '-')

function Table({ head, rows }: { head: ReactNode[]; rows: ReactNode[][] }) {
  return (
    <div className="overflow-x-auto rounded-xl border border-neutral-800">
      <table className="w-full text-[13px]">
        <thead className="bg-neutral-900/80 text-[10px] uppercase tracking-widest text-neutral-500">
          <tr>{head.map((h, i) => <th key={i} className="px-3 py-2 text-left font-bold whitespace-nowrap">{h}</th>)}</tr>
        </thead>
        <tbody>
          {rows.map((r, i) => (
            <tr key={i} className="border-t border-neutral-800/70 odd:bg-neutral-950/40">
              {r.map((c, j) => <td key={j} className="px-3 py-1.5 whitespace-nowrap text-neutral-200">{c}</td>)}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

/** A question that folds open. Answer first, numbers behind "Show the numbers". */
function Question({ q, children, numbers }: { q: string; children: ReactNode; numbers?: ReactNode }) {
  const [showNumbers, setShowNumbers] = useState(false)
  return (
    <details className="group bg-neutral-900/70 border border-neutral-800 rounded-2xl open:border-violet-500/40">
      <summary className="flex items-center justify-between gap-3 cursor-pointer list-none px-5 py-4">
        <span className="font-bold text-white">{q}</span>
        <ChevronDown className="w-4 h-4 text-neutral-500 transition-transform group-open:rotate-180 shrink-0" />
      </summary>
      <div className="px-5 pb-5 space-y-3 text-[14px] text-neutral-300 leading-relaxed">
        {children}
        {numbers && (
          <>
            <button type="button" onClick={() => setShowNumbers(s => !s)}
              className="text-[11px] font-bold uppercase tracking-wider text-violet-300 hover:text-violet-200">
              {showNumbers ? 'Hide the numbers' : 'Show the numbers'}
            </button>
            {showNumbers && <div className="space-y-3">{numbers}</div>}
          </>
        )}
      </div>
    </details>
  )
}

// ---- tier checker -----------------------------------------------------------------------------

interface Shortfall { tier: number; creature: number; item: number; life: number; enlightenment: number }
interface CheckResult { hitTier: number; rewardTier: number; ownTier: number; nextHit: Shortfall | null; nextReward: Shortfall | null }
interface MyCharacter { guid: number; name: string; online: boolean; creature: number; item: number; life: number; enlightenment: number; result: CheckResult }

/** The signed-in account's characters with their own counts and tiers (/api/t11-guide/mine). Empty for guests. */
function useMyCharacters(): MyCharacter[] {
  const isAuthenticated = useAuthStore(st => st.isAuthenticated)
  const [chars, setChars] = useState<MyCharacter[]>([])
  useEffect(() => {
    if (!isAuthenticated) { setChars([]); return }
    let cancelled = false
    api.get<MyCharacter[]>('/api/t11-guide/mine')
      .then(list => { if (!cancelled) setChars(Array.isArray(list) ? list : []) })
      .catch(() => { if (!cancelled) setChars([]) })
    return () => { cancelled = true }
  }, [isAuthenticated])
  return chars
}

function shortList(s: Shortfall, withEnl: boolean): string {
  const parts: string[] = []
  if (s.creature > 0) parts.push(`${num(s.creature)} Creature`)
  if (s.item > 0) parts.push(`${num(s.item)} Item`)
  if (s.life > 0) parts.push(`${num(s.life)} Life`)
  if (withEnl && s.enlightenment > 0) parts.push(`${num(s.enlightenment)} Enlightenment`)
  return parts.length ? parts.join(', ') : 'nothing more'
}

function TierChecker({ data }: { data: TierGuideData }) {
  const [form, setForm] = useState(() => {
    try { return JSON.parse(localStorage.getItem('t11guide.check') ?? '') as Record<string, string> } catch { return { creature: '', item: '', life: '', enlightenment: '' } }
  })
  const [result, setResult] = useState<CheckResult | null>(null)
  const [status, setStatus] = useState<'idle' | 'loading' | 'error'>('idle')
  const [attempt, setAttempt] = useState(0)
  const myChars = useMyCharacters()
  const [picked, setPicked] = useState<number | null>(null)
  const pick = (guid: number | null) => {
    setPicked(guid)
    const c = myChars.find(x => x.guid === guid)
    if (c) setForm({ creature: String(c.creature), item: String(c.item), life: String(c.life), enlightenment: String(c.enlightenment) })
  }
  const filled = ['creature', 'item', 'life'].some(k => (form[k] ?? '') !== '')

  useEffect(() => {
    // saved even when cleared, so an emptied form stays empty
    try { localStorage.setItem('t11guide.check', JSON.stringify(form)) } catch { /* private mode */ }
    setResult(null)
    setStatus(filled ? 'loading' : 'idle')
    if (!filled) return
    let cancelled = false
    const clean = (k: string) => String(Math.max(0, Math.floor(Number((form[k] ?? '').replace(/[,\s]/g, '')) || 0)))
    const qs = new URLSearchParams({ creature: clean('creature'), item: clean('item'), life: clean('life'), enlightenment: clean('enlightenment') })
    const t = setTimeout(() => {
      fetch(`/api/t11-guide/check?${qs}`).then(r => { if (!r.ok) throw new Error(String(r.status)); return r.json() })
        .then(j => { if (!cancelled) { setResult(j); setStatus('idle') } })
        .catch(() => { if (!cancelled) setStatus('error') })
    }, 250)
    return () => { cancelled = true; clearTimeout(t) }
  }, [form, filled, attempt])

  const field = (key: string, label: string) => (
    <label className="flex flex-col gap-1">
      <span className="text-[10px] font-bold uppercase tracking-widest text-neutral-500">{label}</span>
      <input inputMode="numeric" value={form[key] ?? ''} placeholder="0"
        onChange={e => { setPicked(null); setForm(f => ({ ...f, [key]: e.target.value })) }}
        className="bg-neutral-950 border border-neutral-700 focus:border-violet-500 outline-none rounded-lg px-3 py-2 text-white font-bold w-full" />
    </label>
  )

  const first = data.tiers[0]
  const r = result
  const reach = data.features.hitGate ? 'fight' : 'reach'
  return (
    <div className="bg-gradient-to-br from-violet-950/60 to-neutral-900/80 border border-violet-500/30 rounded-2xl p-5 md:p-6 space-y-4 shadow-xl">
      <div>
        <h2 className="text-lg font-black text-white flex items-center gap-2"><Crosshair className="w-5 h-5 text-violet-300" /> Check your tier</h2>
        <p className="text-sm text-neutral-400">{myChars.length > 0 ? 'Pick one of your characters, or type numbers in.' : <>Type <Cmd>/aug</Cmd> in game and copy your numbers here. Sign in to pick your characters instead.</>}</p>
      </div>
      {myChars.length > 0 && (
        <label className="flex flex-col gap-1">
          <span className="text-[10px] font-bold uppercase tracking-widest text-neutral-500">Your characters</span>
          <select value={picked ?? ''} onChange={e => pick(e.target.value ? Number(e.target.value) : null)}
            className="bg-neutral-950 border border-neutral-700 focus:border-violet-500 outline-none rounded-lg px-3 py-2 text-white font-bold">
            <option value="">Choose a character...</option>
            {myChars.map(c => (
              <option key={c.guid} value={c.guid}>
                {c.name}{c.result.hitTier > 0 ? ` - T${c.result.hitTier}${c.result.rewardTier !== c.result.hitTier ? ` (paid T${c.result.rewardTier || '-'})` : ''}` : ' - below T11'}{c.online ? ' (online)' : ''}
              </option>
            ))}
          </select>
        </label>
      )}
      <div className="grid grid-cols-2 md:grid-cols-4 gap-3">
        {field('creature', 'Creature augs')}
        {field('item', 'Item augs')}
        {field('life', 'Life augs')}
        {field('enlightenment', 'Enlightenment')}
      </div>

      {status === 'loading' && <p className="text-sm text-neutral-400">Checking...</p>}
      {status === 'error' && (
        <p className="text-sm text-rose-300">
          The server didn't answer.{' '}
          <button type="button" onClick={() => setAttempt(n => n + 1)} className="font-bold underline hover:text-rose-200">Try again</button>
        </p>
      )}
      {r && (
        <div className="space-y-2 text-[15px]">
          {r.hitTier === 0 ? (
            <p className="text-white"><b>Not T{data.firstTier} yet.</b> {r.nextHit && <>To {reach} T{r.nextHit.tier} you still need {shortList(r.nextHit, false)}.</>}</p>
          ) : (
            <>
              <p className="text-white">{data.features.hitGate ? 'You can fight up to' : 'Your augs reach'} <b className="text-violet-300">T{r.hitTier}</b>.</p>
              <p className="text-white">
                You are paid as <b className="text-amber-300">T{r.rewardTier || '-'}</b>
                {r.ownTier > 0 && <>, so hunt <b className="text-emerald-300">T{r.ownTier}</b> for full rewards and hunting augs</>}.
              </p>
              {r.nextReward && (
                <p className="text-amber-200 text-sm">Your Enlightenment is holding you back: to be paid as T{r.nextReward.tier} you need {shortList(r.nextReward, true)}.</p>
              )}
              {r.nextHit && (
                <p className="text-neutral-300 text-sm">Next tier, T{r.nextHit.tier}: to {reach} it you still need {shortList(r.nextHit, false)}.{r.nextHit.enlightenment > 0 && <> To be paid as it you also need {num(r.nextHit.enlightenment)} Enlightenment.</>}</p>
              )}
              {!r.nextHit && <p className="text-neutral-300 text-sm">{r.hitTier >= data.maxTier ? 'That is the top tier.' : "The next tier isn't set up right now."}</p>}
            </>
          )}
        </div>
      )}
      {!r && first && (
        <p className="text-sm text-neutral-500">T{first.tier} starts at {num(first.creature)} Creature, {num(first.item)} Item and {num(first.life)} Life augs.</p>
      )}
    </div>
  )
}

/** At most six falloff bands, always keeping the last one (where coins stop). */
function shortBands(bands: { upTo: number | null; share: number }[]) {
  const all = bands.map((b, i) => ({ b, i }))
  return all.length <= 6 ? all : [...all.slice(0, 5), all[all.length - 1]]
}

/** The other things a kill can drop, leaving out whatever is at zero. */
function extraDrops(data: TierGuideData): string[] {
  const out: string[] = []
  if (data.loot.essenceChance > 0) out.push(`essences (${pct(data.loot.essenceChance)})`)
  if (data.loot.mundaneChance > 0) out.push(`mundane items (${pct(data.loot.mundaneChance)})`)
  if (data.loot.aetheria) out.push('Aetheria')
  return out
}

// ---- the guide --------------------------------------------------------------------------------

function Guide({ data }: { data: TierGuideData }) {
  const firstEnl = data.tiers.find(t => t.enlightenment > 0)
  const pc = data.prestigeCoins
  const f = pc.falloff

  return (
    <>
      <StartHere data={data} />
      <div id="t11-check" className="scroll-mt-4"><TierChecker data={data} /></div>
      <Plan data={data} />
      <GettingIn data={data} />
      <ClimbStep data={data} />
      <PayStep data={data} />

      <div className="space-y-3">
        <h2 className="text-lg font-black text-white flex items-center gap-2"><HelpCircle className="w-5 h-5 text-violet-300" /> Reference: common questions</h2>

        <Question q="Why do my attacks keep missing?"
          numbers={<TierTable data={data} />}>
          <Disabled when={!data.features.hitGate} what="The tier hit gate" />
          <p>Your Creature, Item or Life augs are below that tier's numbers. Melee, missile and spells all miss until you have all three, and the game tells you which one is short. Your attack skills don't matter for this.</p>
          <p>You have to meet every tier on the way up; you can't skip one.</p>
        </Question>

        <Question q="Why am I paid as a lower tier than my augs?">
          <p>Your pay tier also needs that tier's Enlightenment{firstEnl ? <>, starting at {num(firstEnl.enlightenment)} for T{firstEnl.tier}</> : null}. Prestige Coins, kill tasks, bounties, hunting augs and rares all use your pay tier.</p>
          {firstEnl && <p>For example, with T{firstEnl.tier} augs but less than {num(firstEnl.enlightenment)} Enlightenment you {data.features.hitGate ? 'can fight' : 'have the augs for'} T{firstEnl.tier}, but you're paid as T{firstEnl.tier - 1}. Enlighten to fix it. The checker above shows how much you need.</p>}
        </Question>

        <Question q="Is it worth hunting a lower tier?"
          numbers={data.features.tierDip ? (
            <Table head={['Tiers below yours', 'You get']}
              rows={data.tierDip.table.map(r => [r.tiersBelow === 0 ? 'Your own tier' : `${r.tiersBelow} below`, pct(r.credit)])} />
          ) : undefined}>
          {data.features.tierDip ? (
            <p>Usually not. Each tier below your own pays {pct(data.tierDip.step)} less in Prestige Coins, kill-task credit and bounty kills{data.features.tierDipXp ? ', XP and luminance' : ''}{data.tierDip.floor > 0 ? <>, down to {pct(data.tierDip.floor)}</> : null}. Hunting augs only come from your own tier.</p>
          ) : (
            <p>Lower tiers pay the same coins right now, but hunting augs still only come from your own tier.</p>
          )}
          {data.features.t10Dip && (
            <p>Thaelaryn Island (T10) also gives T11+ characters less kill XP and luminance: {data.t10Dip.table.filter(r => r.tier <= Math.max(11, data.t10Dip.maxTier)).map(r => `T${r.tier} keeps ${pct(r.keep)}`).join(', ')}.</p>
          )}
        </Question>

        <Question q="How do Prestige Coins work, and why did mine slow down?"
          numbers={
            <>
              <Table head={['Zone tier', 'Coins']} rows={data.tiers.map(t => [`T${t.tier}`, coinRate(t.coinsPerKill)])} />
              {f.on && (
                <Table head={['Kills in your coin hour', 'Pay']}
                  rows={shortBands(f.bands).map(({ b, i }) => {
                    const from = i === 0 ? 1 : (f.bands[i - 1].upTo ?? 0) + 1
                    return [b.upTo == null ? `${num(from)}+` : `${num(from)} - ${num(b.upTo)}`, pct(b.share)]
                  })} />
              )}
            </>
          }>
          <p>Every T11+ zone kill pays the top damager (a pet's kill pays its owner). T{data.firstTier} pays {coinRate(pc.baseAtFirstTier)}, and each tier up pays {pct(pc.tierStep - 1)} more.</p>
          {f.on ? (
            <p>Coins slow down after <b>{num(f.start)} kills</b> in an hour: the hour starts at your first coin kill and lasts {num(pc.coinHourMinutes)} minutes. After that the pay {f.reduction === 0.5 ? 'halves' : `drops to ${pct(1 - f.reduction)} of what it was`}{f.interval > 0 ? ` every ${num(f.interval)} kills` : ''}.{f.max > 0 ? ` Coins stop after ${num(f.max)} kills in the hour.` : ''} Only coins slow down; XP, loot, kill tasks and bounties don't. Some zones have their own limit: <Cmd>/tierdip</Cmd> shows yours.</p>
          ) : (
            <p>There is no hourly coin limit right now.</p>
          )}
        </Question>

        <Question q="What does it cost to get past Enlightenment 150 and 300?">
          <Disabled when={!data.features.enlightenmentGateFee} what="The gate fee" />
          {data.enlightenmentGates.map(g => (
            <p key={g.enlightenment}><b>{g.enlightenment}:</b> the {g.skippedBy}, or {num(g.pyreals)} pyreals, {num(g.enlightenedCoins)} Enlightened Coins and {num(g.prestigeCoins)} Prestige Coins.</p>
          ))}
          <p className="text-neutral-400">You're offered the fee when the gate refuses you. Pyreals come from your pack first, then your bank. Paying doesn't enlighten you, so enlighten again after paying.</p>
        </Question>

        <Question q="How do bounties and kill tasks count?">
          {data.features.itemBounties && (
            <p><b>Bounties:</b> use a bounty item on your Bounty Ledger. Only your own kills in the bounty's tier count. You start with {num(data.bounties.startingSlots)} slots{data.bounties.ledgerGrowth.length > 0 && <>, and the Projection of Silas adds more as you complete bounties, up to {num(data.bounties.startingSlots + data.bounties.ledgerGrowth.length)}</>}.</p>
          )}
          {data.features.killTaskDecimals ? (
            <p><b>Kill tasks:</b> T11+ monsters give part-credit. You get full credit if you hit it, or your fellowship share if a fellow killed it, reduced if it's below your tier.</p>
          ) : (
            <p><b>Kill tasks</b> use the normal rules.</p>
          )}
        </Question>

        <Question q="What drops at T11+?">
          <p>Every weapon property, armour line, charm and bounty, tier by tier, is in <b>What drops, charms and bounties</b> below.</p>
          {data.loot.setPieceChance > 0 && <p>Dropped armour is a set piece {pct(data.loot.setPieceChance)} of the time.</p>}
          {extraDrops(data).length > 0 && <p>Kills can also drop {extraDrops(data).join(', ')}.</p>}
          {data.features.rares ? (
            <p><b>Rares:</b> a kill can turn one item into a rare.{data.loot.rares.pristine && ' Pristine has the best rolls for its tier.'}{data.loot.rares.ascendant && ` Ascendant, rarer still, has the best rolls for ${data.loot.rares.ascendantTierBonus === 1 ? 'the tier above' : `${data.loot.rares.ascendantTierBonus} tiers up`}.`} Your best chance is at your own tier; it drops to {pct(data.loot.rares.oneTierBelowShare)} one tier below, {pct(data.loot.rares.twoTiersBelowShare)} two below, and none further down.</p>
          ) : (
            <p className="text-neutral-400">T11+ rares aren't dropping yet.</p>
          )}
          {(data.features.weaponZoneLock || data.features.armorZoneLock) && (
            <p><b>Zone-locked gear:</b> T11+ {data.features.weaponZoneLock && data.features.armorZoneLock ? 'weapons and armour' : data.features.weaponZoneLock ? 'weapons' : 'armour'} only have full power inside T11+ zones. Outside them, they count as top T10 gear.</p>
          )}
        </Question>

        <Question q="Which commands help?">
          <ul className="space-y-1.5">
            <li><Cmd>/tierdip</Cmd> your tiers, your pay where you stand, and your coin hour.</li>
            <li><Cmd>/aug</Cmd> your aug counts and this week's hunting progress.</li>
            {data.augs.gemsAsLoot && <li><Cmd>/usegems</Cmd> use all your aug gems at once.</li>}
            <li><Cmd>/bounty</Cmd> your bounties and slots.</li>
            <li><Cmd>/top pcoins</Cmd> and <Cmd>/top augs</Cmd> leaderboards.</li>
          </ul>
        </Question>
      </div>

      <GearGuide firstTier={data.firstTier} />

      <p className="text-[11px] text-neutral-600">Numbers are live from the server, as of {new Date(data.generatedUtc).toLocaleString()}, and are liable to change.</p>
    </>
  )
}

function TierTable({ data }: { data: TierGuideData }) {
  return (
    <Table
      head={['Tier', 'Creature', 'Item', 'Life', 'Enlightenment to be paid', 'Zone open']}
      rows={data.tiers.map((t: TierRow) => [
        <b key="t">T{t.tier}</b>, num(t.creature), num(t.item), num(t.life),
        t.enlightenment > 0 ? num(t.enlightenment) : 'none',
        t.hasZone ? 'yes' : <span key="z" className="text-neutral-500">not yet</span>,
      ])}
    />
  )
}

function AugAnswer({ data }: { data: TierGuideData }) {
  const a = data.augs
  const modes = new Set(data.tiers.map(t => t.augs.mode))
  const attackEach = a.attackShare / 4
  const cilEach = (1 - a.attackShare) / 3
  return (
    <>
      <p>By hunting <b>your own tier</b>. Luminance purchases still work too, and they shorten the climb right away.</p>
      {data.tiers.some(t => t.augs.mode === 'off') && (
        <p className="text-amber-200">Hunting augs are off right now at {data.tiers.filter(t => t.augs.mode === 'off').map(t => `T${t.tier}`).join(', ')}: there, augs come from luminance only.</p>
      )}
      {modes.has('roll') && (
        <p><b>Kill roll:</b> each kill you make at your tier has a small chance to give +1 to one aug, usually an attack skill (War, Void, Melee, Missile {pct(attackEach)} each; Creature, Item, Life {pct(cilEach)} each). Augs that already reach the next tier are skipped.</p>
      )}
      {modes.has('pool') && (
        <p><b>Aug pool:</b> each kill at your tier adds a little to all seven augs, so they all reach the next tier together.</p>
      )}
      {(modes.has('bands') || modes.has('gems') || data.tiers.some(t => t.augs.mode === 'roll' && t.augs.weeklyBands)) && (
        <p><b>Weekly pace:</b> most tiers pay best on your first kills each week, slower after that, then {a.skillsStopWeekly ? 'stop' : 'stop for Creature, Item and Life (the attack skills keep going slowly from T15)'} until the reset on {a.weekReset.day} at {String(a.weekReset.hour).padStart(2, '0')}:00 {a.weekReset.timeZone}.</p>
      )}
      {a.gemsAsLoot && (
        <p><b>Aug gems:</b> your hunting augs drop as gems in the corpse. They only work for you. Use them, or <Cmd>/usegems</Cmd>, and the confirm box shows the luminance it saved you.</p>
      )}
    </>
  )
}

function augModeText(a: AugTier): string {
  switch (a.mode) {
    case 'roll': return a.weeklyBands ? `Kill roll ${odds(a.rollOdds)}${a.rollOdds2 ? `, then ${odds(a.rollOdds2)}` : ''}` : `Kill roll ${odds(a.rollOdds)}`
    case 'pool': return 'Aug pool'
    case 'bands': return 'Weekly rewards'
    case 'gems': return 'School gems only'
    default: return 'Off'
  }
}

function AugTable({ data }: { data: TierGuideData }) {
  return (
    <>
      <Table
        head={['Tier', 'How augs come', 'Fastest', 'Steady']}
        rows={data.tiers.map(t => {
          const g = t.augs
          const banded = g.mode !== 'off' && g.weeklyBands !== false
          return [
            <b key="t">T{t.tier}</b>,
            augModeText(g) + (g.cilOwnPace ? ' + weekly Creature/Item/Life' : ''),
            banded ? `${weeks(g.fastWeeks)} (${num(g.ceilingKph ?? 0)}/hr)` : '-',
            banded ? `${weeks(g.slowWeeks)} (${num(g.floorKph ?? 0)}/hr)` : '-',
          ]
        })}
      />
      <p className="text-[12px] text-neutral-500">Fastest and steady are for hunting around the clock at that many kills an hour. Most players take longer.</p>
    </>
  )
}

// ---- the journey: start here, plan, then one section per step -----------------------------------

const STEPS: { id: string; label: string }[] = [
  { id: 't11-check', label: 'Check where you stand' },
  { id: 't11-plan', label: 'Your plan' },
  { id: 't11-enter', label: 'Get in' },
  { id: 't11-climb', label: 'Move up' },
  { id: 't11-pay', label: 'What a kill pays' },
]

function goTo(id: string) {
  document.getElementById(id)?.scrollIntoView({ behavior: 'smooth', block: 'start' })
}

function StartHere({ data }: { data: TierGuideData }) {
  return (
    <div className="bg-neutral-900/70 border border-neutral-800 rounded-2xl p-5 space-y-3">
      <div>
        <h2 className="text-lg font-black text-white">New to T{data.firstTier}? Start here.</h2>
        <p className="text-[14px] text-neutral-300 leading-relaxed">
          T{data.firstTier} to T{data.maxTier} are the endgame hunting areas. You get in with augs, not levels. This page walks you through it,
          in order, and every number on it is read from the server right now.
        </p>
      </div>
      <div className="flex flex-wrap gap-2">
        {STEPS.map((s, i) => (
          <button key={s.id} type="button" onClick={() => goTo(s.id)}
            className="flex items-center gap-2 px-3 py-1.5 rounded-lg text-[13px] font-bold border border-violet-500/40 bg-violet-500/10 text-violet-200 hover:bg-violet-500/20">
            <span className="w-5 h-5 rounded-full bg-violet-500/30 text-[11px] font-black flex items-center justify-center">{i + 1}</span>
            {s.label}
          </button>
        ))}
      </div>
    </div>
  )
}

function Section({ id, step, title, children }: { id: string; step?: number; title: string; children: ReactNode }) {
  return (
    <section id={id} className="space-y-3 scroll-mt-4">
      <h2 className="text-lg font-black text-white flex items-center gap-2">
        {step != null && <span className="w-6 h-6 rounded-full bg-violet-500/20 border border-violet-500/40 text-[11px] font-black flex items-center justify-center">{step}</span>}
        {title}
      </h2>
      <div className="bg-neutral-900/70 border border-neutral-800 rounded-2xl p-5 space-y-3 text-[14px] text-neutral-300 leading-relaxed">{children}</div>
    </section>
  )
}

const augLine = (t: TierRow) => `${num(t.creature)} Creature, ${num(t.item)} Item and ${num(t.life)} Life augs`

/** First / Next / Later, written from the live numbers. A line whose feature is off is left out. */
function Plan({ data }: { data: TierGuideData }) {
  const t1 = data.tiers[0]
  const t2 = data.tiers[1]
  const firstEnl = data.tiers.find(t => t.enlightenment > 0)
  const pc = data.prestigeCoins
  const first: ReactNode[] = []
  const next: ReactNode[] = []
  const later: ReactNode[] = []

  if (t1) {
    first.push(<>Raise your augs to {augLine(t1)}. Luminance buys them, and so does hunting.</>)
    first.push(<>Talk to the Watch Envoy Sen Arau and take your portal gem.</>)
    first.push(<>Use the portal gem. It lands you by the lifestone of T{t1.tier}; tie to it.</>)
  }
  first.push(<>Type <Cmd>/tierdip</Cmd> to see your tier and what you are paid.</>)

  next.push(<>Hunt your own tier. Lower tiers pay less{data.features.tierDip ? <> ({pct(data.tierDip.step)} less for each tier below yours)</> : null}, and hunting augs only come from your own tier.</>)
  if (data.augs.gemsAsLoot) next.push(<>Pick up the aug gems your kills drop and use them, or type <Cmd>/usegems</Cmd>. They only work for you.</>)
  if (t1 && t1.coinsPerKill > 0) next.push(<>Collect Prestige Coins: T{t1.tier} pays {coinRate(t1.coinsPerKill)}.{pc.falloff.on ? <> After {num(pc.falloff.start)} kills in an hour the pay slows down.</> : null}</>)
  if (data.features.itemBounties) next.push(<>Use bounty items on your Bounty Ledger and take kill tasks. They pay at your tier.</>)
  if (t2) next.push(<>When your augs reach {augLine(t2)}, see the envoy for T{t2.tier}.</>)

  if (firstEnl) later.push(<>From T{firstEnl.tier} you also need Enlightenment ({num(firstEnl.enlightenment)} to start) to be paid as that tier.</>)
  if (data.features.enlightenmentGateFee && data.enlightenmentGates.length > 0)
    later.push(<>Enlightenment {data.enlightenmentGates.map(g => num(g.enlightenment)).join(' and ')} each have a gate. You can pass one by paying a fee.</>)
  later.push(<>Charms, set gear{data.features.rares ? ' and rares' : ''} are in the gear guide near the bottom.</>)

  const col = (title: string, items: ReactNode[]) => (
    <div className="bg-neutral-950/50 border border-neutral-800 rounded-xl p-4 space-y-2">
      <div className="text-[11px] font-black uppercase tracking-widest text-violet-300">{title}</div>
      <ol className="list-decimal pl-5 space-y-1.5 text-[13px] text-neutral-300">{items.map((x, i) => <li key={i}>{x}</li>)}</ol>
    </div>
  )
  return (
    <Section id="t11-plan" step={2} title="Your plan">
      <div className="grid grid-cols-1 md:grid-cols-3 gap-3">
        {col('First', first)}
        {col('Next', next)}
        {col('Later', later)}
      </div>
    </Section>
  )
}

function GettingIn({ data }: { data: TierGuideData }) {
  const t1 = data.tiers[0]
  if (!t1) return null
  return (
    <Section id="t11-enter" step={3} title={`Getting in: the Watch Envoy and your portal gem`}>
      <p>You enter T{t1.tier} through a Watch Envoy. Talk to <b>Watch Envoy Sen Arau</b>. The envoy checks your augs:</p>
      <Table head={['Tier', 'Creature augs', 'Item augs', 'Life augs', ...(t1.enlightenment > 0 ? ['Enlightenment'] : [])]}
        rows={[[<b key="t">T{t1.tier}</b>, num(t1.creature), num(t1.item), num(t1.life), ...(t1.enlightenment > 0 ? [num(t1.enlightenment)] : [])]]} />
      <p>If you have them all, the envoy gives you a <b>portal gem</b>. If you are short, the envoy names which aug is short. Use the portal gem and it sets you down by the lifestone of that tier's hunting area.</p>
      <ul className="list-disc pl-5 space-y-1">
        <li><b>Portal gems do not drop from monsters.</b> Only the envoy gives them, so do not hunt for one.</li>
        <li>A portal gem is yours alone. Nobody else can use it, and you cannot use someone else's.</li>
        <li>The gem checks your numbers again when you use it.</li>
        <li>Every tier has its own envoy and its own portal gem, and they work the same way. The requirements for each tier are in the table below.</li>
      </ul>
      {data.augs.gemsAsLoot && <p className="text-neutral-400">Portal gems are not the same as aug gems. Aug gems drop from kills and give you augs; see <button type="button" className="underline text-violet-300" onClick={() => goTo('t11-pay')}>what a kill pays</button>.</p>}
    </Section>
  )
}

function ClimbStep({ data }: { data: TierGuideData }) {
  const firstEnl = data.tiers.find(t => t.enlightenment > 0)
  return (
    <Section id="t11-climb" step={4} title="Moving up the tiers">
      <p>
        {data.features.hitGate
          ? <><b>Hitting:</b> to hit a tier's monsters you need all three of its aug numbers (Creature, Item and Life). If one is short, every attack misses, and the game tells you which one. You cannot skip a tier on the way up.</>
          : <><b>Your tier:</b> your Creature, Item and Life augs decide how high your tier is. You cannot skip a tier on the way up.</>}
      </p>
      {firstEnl && (
        <p><b>Being paid:</b> you are paid as the highest tier where you also have its Enlightenment (from T{firstEnl.tier}: {num(firstEnl.enlightenment)}). Coins, kill tasks, bounties, hunting augs and rares all use that pay tier, so you can be fighting one tier and paid as a lower one.</p>
      )}
      <TierTable data={data} />
      <p>You move up by hunting your own tier and raising your augs to the next row. The details of how augs come in are below.</p>
      <Question q="How do I get augs past T10?" numbers={<AugTable data={data} />}>
        <AugAnswer data={data} />
      </Question>
    </Section>
  )
}

function PayStep({ data }: { data: TierGuideData }) {
  const pc = data.prestigeCoins
  const f = pc.falloff
  const lumRows = data.tiers.filter(t => t.killLum && (t.killLum.regular ?? 0) + (t.killLum.leader ?? 0) + (t.killLum.boss ?? 0) > 0)
  const cols = (['regular', 'leader', 'boss'] as const).filter(k => lumRows.some(t => (t.killLum[k] ?? 0) > 0))
  const names = { regular: 'Regular monster', leader: 'Leader', boss: 'Boss' }
  return (
    <Section id="t11-pay" step={5} title="What a kill pays">
      <p><b>Prestige Coins:</b> every kill in a T{data.firstTier}+ zone pays the top damager (a pet's kill pays its owner). T{data.firstTier} pays {coinRate(pc.baseAtFirstTier)}, and each tier up pays {pct(pc.tierStep - 1)} more.
        {f.on && <> The pay slows down after <b>{num(f.start)} kills</b> in your coin hour, which starts at your first coin kill and lasts {num(pc.coinHourMinutes)} minutes.</>}</p>
      {lumRows.length > 0 ? (
        <>
          <p><b>Luminance:</b> kills in these zones pay luminance, set by tier and by the kind of monster. The number is the whole pot for one kill: everyone who damaged it gets a share of it, and your own bonuses apply on top.{data.features.tierDipXp ? <> Hunting below your tier cuts your share (the tier-dip table below).</> : null}</p>
          <Table head={['Zone tier', ...cols.map(k => names[k])]}
            rows={lumRows.map(t => [<b key="t">T{t.tier}</b>, ...cols.map(k => (t.killLum[k] ? num(t.killLum[k] as number) : '-'))])} />
        </>
      ) : (
        <p><b>Luminance:</b> T{data.firstTier}+ zone kills do not pay luminance right now.</p>
      )}
      {data.features.t10Dip && (
        <p>Thaelaryn Island (T10) pays T{data.firstTier}+ characters less kill XP and luminance: {data.t10Dip.table.filter(r => r.tier <= Math.max(data.firstTier, data.t10Dip.maxTier)).map(r => `T${r.tier} keeps ${pct(r.keep)}`).join(', ')}.</p>
      )}
      {data.features.tierDip && (
        <p>Hunting below your own tier pays {pct(data.tierDip.step)} less per tier in Prestige Coins, kill-task credit and bounty kills{data.features.tierDipXp ? ', XP and luminance' : ''}{data.tierDip.floor > 0 ? <>, down to {pct(data.tierDip.floor)}</> : null}.</p>
      )}
      {data.augs.gemsAsLoot && (
        <p><b>Aug gems:</b> your hunting augs drop as gems in the corpse. They only work for you. Use them, or type <Cmd>/usegems</Cmd>. This is not the same as a portal gem.</p>
      )}
    </Section>
  )
}
