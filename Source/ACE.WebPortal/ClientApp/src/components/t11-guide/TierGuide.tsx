import type { ReactNode } from 'react'
import { Activity, AlertTriangle, Coins, Crosshair, Gem, Layers, Mountain, Package, ScrollText, Sparkles, Terminal, TrendingDown, Trophy } from 'lucide-react'
import { Card, Cmd, Disabled, Section, Stat, Steps, Tip } from '../pet-guide/ui'
import { num, pct } from '../pet-guide/format'
import { useTierGuide, type AugTier, type TierGuideData, type TierRow } from './tierGuideApi'

/** Public player guide to T11 and above (#/t11). Every number comes from /api/t11-guide. */
export default function TierGuide() {
  const { data, error } = useTierGuide()

  return (
    <div className="absolute inset-0 bg-neutral-950 text-neutral-200 overflow-y-auto p-4 md:p-8 font-sans selection:bg-violet-500/30">
      <div className="absolute top-[-10%] left-[-10%] w-[50%] h-[50%] rounded-full bg-violet-500/10 blur-[120px] pointer-events-none" />
      <div className="absolute bottom-[-10%] right-[-10%] w-[50%] h-[50%] rounded-full bg-amber-500/10 blur-[120px] pointer-events-none" />

      <div className="max-w-6xl mx-auto space-y-10 relative z-10">
        <div className="flex items-center gap-4 border-b border-neutral-800/80 pb-5">
          <div className="w-12 h-12 rounded-xl bg-gradient-to-tr from-violet-600 to-amber-500 flex items-center justify-center shadow-lg shadow-violet-500/20">
            <Mountain className="w-6 h-6 text-white" />
          </div>
          <div>
            <h1 className="text-2xl md:text-3xl font-extrabold tracking-tight text-white">T11+ Guide</h1>
            <p className="text-xs md:text-sm text-neutral-400 font-medium">How the tiers past T10 work, and what you need for the next one. Numbers are live from the server.</p>
          </div>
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

// ---- helpers ----------------------------------------------------------------------------------

const NAV: { id: string; label: string }[] = [
  { id: 'start', label: 'Start here' },
  { id: 'tiers', label: 'Tier table' },
  { id: 'your-tier', label: 'Your tier' },
  { id: 'dip', label: 'Hunting below' },
  { id: 'coins', label: 'Prestige Coins' },
  { id: 'augs', label: 'Augs' },
  { id: 'enlightenment', label: 'Enlightenment' },
  { id: 'bounties', label: 'Bounties' },
  { id: 'loot', label: 'Loot' },
  { id: 'commands', label: 'Commands' },
]

/** 0.05 -> "1 per 20 kills"; 0.6 -> "0.6 per kill". */
function coinRate(perKill: number): string {
  if (!(perKill > 0)) return 'none'
  if (perKill >= 1) return `${+perKill.toFixed(2)} per kill`
  return `1 per ${num(Math.round(1 / perKill))} kills`
}

const odds = (n: number | undefined) => (n && n >= 1 ? `1 in ${num(Math.round(n))}` : '-')
const weeks = (w: number | undefined) => (w && w > 0 ? `${+w.toFixed(1)} wk` : '-')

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

// ---- the guide --------------------------------------------------------------------------------

function Guide({ data }: { data: TierGuideData }) {
  const first = data.tiers[0]
  const top = data.tiers[data.tiers.length - 1]
  const firstEnlTier = data.tiers.find(t => t.enlightenment > 0)

  return (
    <>
      <nav className="flex flex-wrap gap-2">
        {NAV.map(n => (
          <a key={n.id} href={`#/t11`} onClick={e => { e.preventDefault(); document.getElementById(n.id)?.scrollIntoView({ behavior: 'smooth' }) }}
            className="text-[11px] font-bold uppercase tracking-wider text-neutral-300 bg-neutral-900/70 border border-neutral-800 hover:border-violet-500/50 rounded-lg px-2.5 py-1">
            {n.label}
          </a>
        ))}
      </nav>

      <Section id="start" title="Start here" icon={<Sparkles className="w-5 h-5" />}
        lead={<>T11 to T{data.maxTier} are endgame hunting zones. Each tier asks for more augmentations, and you earn most of what moves you forward by hunting at your own tier.</>}>
        <Card accent="violet">
          <Steps steps={[
            <>To <b>hit</b> a tier's monsters you need its Creature, Item and Life augmentation counts. Your attack skills are not checked.{first && <> T{first.tier} asks {num(first.creature)} / {num(first.item)} / {num(first.life)}.</>}</>,
            <>Your <b>reward tier</b> also needs that tier's Enlightenment{firstEnlTier && <> (from T{firstEnlTier.tier}: {num(firstEnlTier.enlightenment)})</>}. Coins, kill tasks, bounties and hunting augs pay by your reward tier.</>,
            <>Hunt <b>at</b> your own tier. Kills below it pay less{data.features.tierDip && <> ({pct(data.tierDip.step)} less per tier)</>}, and hunting augs only come from your own tier.</>,
            <>Augs past T10 come from hunting your own tier, a little each week. See <a className="text-violet-300 underline" href="#/t11" onClick={e => { e.preventDefault(); document.getElementById('augs')?.scrollIntoView({ behavior: 'smooth' }) }}>Augs</a>.</>,
            <>In game, <Cmd>/tierdip</Cmd> tells you your tiers and what you earn where you stand, and <Cmd>/aug</Cmd> shows your augs and this week's hunting progress.</>,
          ]} />
        </Card>
      </Section>

      <Section id="tiers" title="Tier table" icon={<Layers className="w-5 h-5" />}
        lead="What each tier asks. You must meet every tier below a tier to count as that tier; you can't skip one.">
        <Disabled when={!data.features.hitGate} what="The tier hit gate" />
        <Table
          head={['Tier', 'Creature augs', 'Item augs', 'Life augs', 'Enlightenment (reward tier)', 'Zone open', 'Prestige Coins']}
          rows={data.tiers.map((t: TierRow) => [
            <b key="t">T{t.tier}</b>,
            num(t.creature),
            num(t.item),
            num(t.life),
            t.enlightenment > 0 ? num(t.enlightenment) : 'none',
            t.hasZone ? 'yes' : <span key="z" className="text-neutral-500">not yet</span>,
            coinRate(t.coinsPerKill),
          ])}
        />
        <Tip>Your augmentation counts above a tier's numbers carry on into the next tier: the numbers for T{first ? first.tier + 1 : ''} are the goal while you hunt T{first?.tier}.</Tip>
      </Section>

      <Section id="your-tier" title="Your tier: hit tier and reward tier" icon={<Crosshair className="w-5 h-5" />}
        lead="Two different numbers, and most of the confusion comes from mixing them up.">
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
          <Card title="Hit tier" accent="blue">
            <p>The highest tier whose monsters you can land hits on: Creature, Item and Life only. Melee, missile and spells all miss a monster above your hit tier, and the game tells you which count is short on every miss.</p>
          </Card>
          <Card title="Reward tier" accent="amber">
            <p>The highest tier where you meet the augs <b>and</b> that tier's Enlightenment. It is never above your hit tier. Prestige Coins, kill tasks, bounties, hunting augs and rares all count you at this tier.</p>
            <p>If only some tiers have open zones, your <b>own tier</b> for rewards is the highest open tier at or below your reward tier.</p>
          </Card>
        </div>
        {firstEnlTier && (
          <Tip>Example: with enough augs for T{firstEnlTier.tier} but under {num(firstEnlTier.enlightenment)} Enlightenment, you can fight T{firstEnlTier.tier} but you are paid as T{firstEnlTier.tier - 1}, so hunting T{firstEnlTier.tier} gives no hunting augs. Enlighten first.</Tip>
        )}
      </Section>

      <Section id="dip" title="Hunting below your tier" icon={<TrendingDown className="w-5 h-5" />}
        lead="Kills in a zone below your own tier still count, but for less.">
        <Disabled when={!data.features.tierDip} what="The tier dip" />
        {data.features.tierDip && (
          <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
            <Table
              head={['Tiers below yours', 'Credit per kill']}
              rows={data.tierDip.table.map(r => [r.tiersBelow === 0 ? 'Your own tier' : `${r.tiersBelow}`, pct(r.credit)])}
            />
            <Card title="What it cuts">
              <p>Prestige Coins, kill-task credit and bounty kills.{data.features.tierDipXp ? ' XP and luminance from those kills too.' : ' Not XP, luminance or loot.'}</p>
              <p>Hunting augs are different: they only come from kills at your own tier.</p>
              {data.features.t10Dip && (
                <p>Kill XP and luminance on Thaelaryn Island (T10) are also cut for T11+ characters: {data.t10Dip.table.filter(r => r.tier <= Math.max(11, data.t10Dip.maxTier)).map(r => `T${r.tier} keeps ${pct(r.keep)}`).join(', ')}.</p>
              )}
            </Card>
          </div>
        )}
      </Section>

      <CoinsSection data={data} />
      <AugsSection data={data} />

      <Section id="enlightenment" title="Enlightenment gates" icon={<Trophy className="w-5 h-5" />}
        lead="Two Enlightenment gates ask for a finished Paragon. You can pay a fee to pass the gate instead.">
        <Disabled when={!data.features.enlightenmentGateFee} what="The gate fee" />
        <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
          {data.enlightenmentGates.map(g => (
            <Card key={g.enlightenment} title={`Past ${g.enlightenment} Enlightenment`} accent="amber">
              <p>Needs the {g.skippedBy}, or this fee:</p>
              <div className="grid grid-cols-3 gap-2">
                <Stat label="Pyreals" value={num(g.pyreals)} />
                <Stat label="Enlightened Coins" value={num(g.enlightenedCoins)} />
                <Stat label="Prestige Coins" value={num(g.prestigeCoins)} />
              </div>
              <p className="text-neutral-400">You are offered the fee when the gate refuses you. Pyreals come from your pack (coins and trade notes) first, then your bank. Paying does not enlighten you; enlighten again afterwards.</p>
            </Card>
          ))}
        </div>
      </Section>

      <Section id="bounties" title="Bounties and kill tasks" icon={<ScrollText className="w-5 h-5" />}>
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
          <Card title="Item bounties">
            <Disabled when={!data.features.itemBounties} what="Item bounties" />
            <p>Use a bounty item on your Bounty Ledger to start it. Only your own kills in the bounty's tier count{data.features.tierDip ? ', reduced by the tier dip' : ''}, and the reward is paid when it completes.</p>
            <p>You start with {num(data.bounties.startingSlots)} bounty slots.{data.bounties.ledgerGrowth.length > 0 && <> The Projection of Silas grows your ledger by one slot at a time, up to {num(data.bounties.startingSlots + data.bounties.ledgerGrowth.length)}: {data.bounties.ledgerGrowth.map(n => num(n)).join(', ')} more completed bounties for each slot in turn.</>}</p>
          </Card>
          <Card title="Kill tasks">
            {data.features.killTaskDecimals ? (
              <p>T11+ zone monsters give decimal kill-task credit: full credit if you damaged it (your pet counts for you), the fellowship share if a fellow or Zone Share member killed it, all times your tier-dip credit.</p>
            ) : (
              <p>Kill tasks use the normal rules.</p>
            )}
          </Card>
        </div>
      </Section>

      <Section id="loot" title="Loot" icon={<Package className="w-5 h-5" />}>
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
          <Card title="On every T11+ kill">
            <p>Dropped armour has a {pct(data.loot.setPieceChance)} chance to be a set piece.</p>
            <p>Extras: {pct(data.loot.essenceChance)} chance of an essence, {pct(data.loot.mundaneChance)} chance of a mundane item{data.loot.aetheria ? ', and Aetheria can drop' : ''}.</p>
          </Card>
          <Card title="Rares">
            {data.features.rares ? (
              <>
                <p>A kill can upgrade one dropped item to a rare.{data.loot.rares.pristine && ' Pristine: the best rolls for the tier it dropped in.'}{data.loot.rares.ascendant && ` Ascendant (rarer): the best rolls for ${data.loot.rares.ascendantTierBonus} tier${data.loot.rares.ascendantTierBonus === 1 ? '' : 's'} higher, with the wield requirements of the tier it dropped in.`}</p>
                <p>Odds are full at your own tier, {pct(data.loot.rares.oneTierBelowShare)} of that one tier below, {pct(data.loot.rares.twoTiersBelowShare)} two tiers below, and none further down.</p>
              </>
            ) : (
              <p className="text-neutral-400">T11+ rares are not dropping on this server yet.</p>
            )}
          </Card>
          {(data.features.weaponZoneLock || data.features.armorZoneLock) && (
            <Card title="Zone-locked gear" accent="rose" className="lg:col-span-2">
              <p>T11+ {data.features.weaponZoneLock && data.features.armorZoneLock ? 'weapons and armour' : data.features.weaponZoneLock ? 'weapons' : 'armour'} only give their full power inside T11+ zones. Outside, they count as top T10 gear.</p>
            </Card>
          )}
        </div>
      </Section>

      <Section id="commands" title="Commands" icon={<Terminal className="w-5 h-5" />}>
        <Card>
          <ul className="space-y-1.5">
            <li><Cmd>/tierdip</Cmd> your hit tier, reward tier, the zone's tier, your credit here and your coin hour.</li>
            <li><Cmd>/aug</Cmd> your augmentation counts and this week's hunting rewards.</li>
            {data.augs.gemsAsLoot && <li><Cmd>/usegems</Cmd> use all your augmentation gems at once, after a Yes / No.</li>}
            <li><Cmd>/bounty</Cmd> the bounties where you stand, and your slots.</li>
            <li><Cmd>/top pcoins</Cmd> and <Cmd>/top augs</Cmd> leaderboards.</li>
          </ul>
        </Card>
        {top && <p className="text-[11px] text-neutral-500">Tiers listed: T{first?.tier} to T{top.tier}. Numbers as of {new Date(data.generatedUtc).toLocaleString()}.</p>}
      </Section>
    </>
  )
}

function CoinsSection({ data }: { data: TierGuideData }) {
  const pc = data.prestigeCoins
  const f = pc.falloff
  return (
    <Section id="coins" title="Prestige Coins" icon={<Coins className="w-5 h-5" />}
      lead={<>Every T11+ zone kill pays Prestige Coins to the top damager (a pet's kill pays its owner). T{data.firstTier} pays {coinRate(pc.baseAtFirstTier)}, and each tier up pays {pct(pc.tierStep - 1)} more. Fractions carry over between kills.</>}>
      <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
        <Card title="Coins per kill by tier">
          <Table head={['Tier', 'At your own tier']} rows={data.tiers.map(t => [`T${t.tier}`, coinRate(t.coinsPerKill)])} />
        </Card>
        <Card title="The coin hour" accent="amber">
          {f.on ? (
            <>
              <p>Your coin hour starts at your first coin kill and lasts {num(pc.coinHourMinutes)} minutes. The first {num(f.start)} kills in it pay in full; after that, the pay drops{f.interval > 0 ? ` every ${num(f.interval)} kills` : ''}{f.max > 0 ? `, and stops at ${num(f.max)} kills` : ''}.</p>
              <Table
                head={['Kills in the hour', 'Pay']}
                rows={f.bands.slice(0, 6).map((b, i, all) => {
                  const from = i === 0 ? 1 : (all[i - 1].upTo ?? 0) + 1
                  return [b.upTo == null ? `${num(from)}+` : `${num(from)} - ${num(b.upTo)}`, pct(b.share)]
                })}
              />
              <p className="text-neutral-400">Only Prestige Coins slow down. XP, loot, kill tasks and bounties are not affected. Some zones have their own limits; <Cmd>/tierdip</Cmd> shows the one where you stand.</p>
            </>
          ) : (
            <p>There is no hourly coin limit right now.</p>
          )}
        </Card>
      </div>
    </Section>
  )
}

function augModeText(a: AugTier): string {
  switch (a.mode) {
    case 'roll':
      return a.weeklyBands
        ? `Kill roll ${odds(a.rollOdds)}${a.rollOdds2 ? `, then ${odds(a.rollOdds2)}` : ''}`
        : `Kill roll ${odds(a.rollOdds)}, no weekly limit`
    case 'pool':
      return 'Aug pool (weekly)'
    case 'bands':
      return 'Weekly rewards'
    case 'gems':
      return 'School gems only'
    default:
      return 'Off'
  }
}

function AugsSection({ data }: { data: TierGuideData }) {
  const a = data.augs
  const reset = a.weekReset
  const anyRoll = data.tiers.some(t => t.augs.mode === 'roll')
  const anyPool = data.tiers.some(t => t.augs.mode === 'pool')
  const anyBands = data.tiers.some(t => t.augs.mode === 'bands' || t.augs.mode === 'gems' || (t.augs.mode === 'roll' && t.augs.weeklyBands))
  const attackEach = a.attackShare / 4
  const cilEach = (1 - a.attackShare) / 3

  return (
    <Section id="augs" title="Getting augs past T10" icon={<Gem className="w-5 h-5" />}
      lead="Past T10, augs mostly come from hunting at your own tier. Luminance purchases still work and shorten the climb straight away.">
      <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
        {anyRoll && (
          <Card title="The kill roll" accent="violet">
            <p>Each kill at your own tier (you as top damager) has a chance to give +1 to one of your seven augs. The pick favours the attack skills: War, Void, Melee and Missile each get {pct(attackEach)}, Creature, Item and Life each get {pct(cilEach)}.</p>
            <p>An aug that has reached the end of your tier (the next tier's number) is skipped and the roll picks another. When all seven are there, your tier is done.</p>
          </Card>
        )}
        {anyPool && (
          <Card title="The aug pool" accent="violet">
            <p>Each kill at your own tier adds value to all seven augs at once, split so they all reach the next tier's numbers on the same day.</p>
          </Card>
        )}
        {anyBands && (
          <Card title="Weekly pace">
            <p>Most tiers pay at a weekly pace: the first band of kills each week pays at the normal rate, the second band slower, and after that rewards stop for the week{a.skillsStopWeekly ? '' : ' (from T15, the attack skills keep their slower chance)'}.</p>
            <p>The week resets {reset.day} at {String(reset.hour).padStart(2, '0')}:00 {reset.timeZone}. Next reset: {new Date(reset.nextUtc).toLocaleString()}.</p>
          </Card>
        )}
        {a.gemsAsLoot && (
          <Card title="Aug gems" accent="emerald">
            <p>Every hunting aug drops as a gem in the corpse instead of going straight onto your aug. A gem is yours only: it works for you while that aug is under the end of the tier it dropped at, and anyone else's gem crumbles.</p>
            <p>Gems that can't reach the corpse go to your pack, and if you're offline you get them at your next login. Use one, or <Cmd>/usegems</Cmd> for all, and the Yes / No tells you how much luminance and how many Enlightened Coins it saves.</p>
          </Card>
        )}
      </div>

      <Table
        head={['Tier', 'How augs come', 'Kills / week (band 1)', 'Band 2', 'Fastest', 'At the low pace']}
        rows={data.tiers.map(t => {
          const g = t.augs
          const banded = g.mode !== 'off' && g.weeklyBands !== false
          return [
            <b key="t">T{t.tier}</b>,
            augModeText(g) + (g.cilOwnPace ? ' (Creature/Item/Life weekly)' : ''),
            banded && g.band1Kills ? num(Math.round(g.band1Kills)) : '-',
            banded && g.band2Kills ? `+${num(Math.round(g.band2Kills))}` : '-',
            banded ? `${weeks(g.fastWeeks)} at ${num(g.ceilingKph ?? 0)}/hr` : '-',
            banded ? `${weeks(g.slowWeeks)} at ${num(g.floorKph ?? 0)}/hr` : '-',
          ]
        })}
      />
      <p className="text-[11px] text-neutral-500">Fastest and low pace are for hunting around the clock at that many kills an hour. Most players take longer.</p>
    </Section>
  )
}
