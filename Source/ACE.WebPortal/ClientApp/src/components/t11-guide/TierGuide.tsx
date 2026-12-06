import { useEffect, useState, type ReactNode } from 'react'
import { Activity, AlertTriangle, ChevronDown, Crosshair, Gem, HelpCircle, Mountain, Swords, Trophy } from 'lucide-react'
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

// ---- how it works -----------------------------------------------------------------------------

function HowItWorks({ data }: { data: TierGuideData }) {
  const firstEnl = data.tiers.find(t => t.enlightenment > 0)
  const steps: { icon: ReactNode; title: string; text: ReactNode }[] = [
    { icon: <Swords className="w-5 h-5" />, title: data.features.hitGate ? 'Augs let you fight' : 'Augs set your tier', text: data.features.hitGate ? "Creature, Item and Life augs decide which tiers you can hit. Below a tier's numbers, every attack misses." : "Creature, Item and Life augs set which tier you've reached. They aren't needed to hit monsters right now." },
    { icon: <Trophy className="w-5 h-5" />, title: 'Enlightenment sets your pay', text: <>You're paid as the highest tier where you also have its Enlightenment{firstEnl ? <> ({num(firstEnl.enlightenment)} from T{firstEnl.tier})</> : null}.</> },
    { icon: <Mountain className="w-5 h-5" />, title: 'Hunt your own tier', text: <>{data.features.tierDip ? <>Lower tiers pay less ({pct(data.tierDip.step)} less per tier), and only</> : <>Only</>} your own tier gives hunting augs.</> },
    { icon: <Gem className="w-5 h-5" />, title: 'Earn your way up', text: <>Kills pay Prestige Coins and grow your augs until you reach the next tier.</> },
  ]
  return (
    <div className="grid grid-cols-1 sm:grid-cols-2 md:grid-cols-4 gap-3">
      {steps.map((s, i) => (
        <div key={i} className="bg-neutral-900/70 border border-neutral-800 rounded-2xl p-4 space-y-2">
          <div className="flex items-center gap-2 text-violet-300">
            <span className="w-6 h-6 rounded-full bg-violet-500/20 border border-violet-500/40 text-[11px] font-black flex items-center justify-center">{i + 1}</span>
            {s.icon}
          </div>
          <div className="font-black text-white text-sm">{s.title}</div>
          <div className="text-[13px] text-neutral-400 leading-snug">{s.text}</div>
        </div>
      ))}
    </div>
  )
}

// ---- the guide --------------------------------------------------------------------------------

function Guide({ data }: { data: TierGuideData }) {
  const firstEnl = data.tiers.find(t => t.enlightenment > 0)
  const pc = data.prestigeCoins
  const f = pc.falloff

  return (
    <>
      <TierChecker data={data} />
      <HowItWorks data={data} />

      <div className="space-y-3">
        <h2 className="text-lg font-black text-white flex items-center gap-2"><HelpCircle className="w-5 h-5 text-violet-300" /> Common questions</h2>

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

        <Question q="How do I get augs past T10?" numbers={<AugTable data={data} />}>
          <AugAnswer data={data} />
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

