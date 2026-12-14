import { useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { AlertTriangle, Gem, Package, ScrollText, Shield, Sparkles, Swords } from 'lucide-react'
import { num, pct } from '../pet-guide/format'
import BagSandbox from './BagSandbox'
import { useGearGuide, type ArmorLine, type Bounty, type CardUnit, type GearData, type Seller, type WeaponCard } from './gearApi'

// "What can drop, charms and bounties" - the gear half of the T11+ guide. One tier picker drives every tab, so a player picks
// the tier they hunt and reads what drops there, what bounties it gives and how far charms work there.

type Tab = 'weapons' | 'armor' | 'salvage' | 'charms' | 'bounties'

const TABS: { key: Tab; label: string; icon: ReactNode }[] = [
  { key: 'weapons', label: 'Weapons', icon: <Swords className="w-4 h-4" /> },
  { key: 'armor', label: 'Armour & jewellery', icon: <Shield className="w-4 h-4" /> },
  { key: 'salvage', label: 'Salvage bags', icon: <Package className="w-4 h-4" /> },
  { key: 'charms', label: 'Charms', icon: <Sparkles className="w-4 h-4" /> },
  { key: 'bounties', label: 'Bounties', icon: <ScrollText className="w-4 h-4" /> },
]

const ON_LABEL: Record<WeaponCard['on'], string> = {
  all: 'Any weapon',
  melee: 'Melee',
  missile: 'Bows',
  'melee+missile': 'Melee and bows',
  caster: 'Wands',
}

/** One value of a weapon property, in the words a player reads on the item. */
function cardValue(unit: CardUnit, v: number): string {
  switch (unit) {
    case 'pct': return pct(v)
    case 'x': return `${+v.toFixed(2)}x`
    case 'vuln': return `${+(1 + v).toFixed(2)}x`
    case 'count': return `+${Math.round(v)}`
    default: return num(Math.round(v))
  }
}

function range(lo: string, hi: string): string {
  return lo === hi ? lo : `${lo} - ${hi}`
}

function chanceText(c: number | null | undefined): string {
  if (!c || c <= 0) return 'never'
  if (c >= 1) return 'always'
  return c < 0.0001 ? 'under 0.01%' : pct(c)
}

/** An armour line's band in its own format ("+{0}", "{0}% HP per hit"). */
function lineValue(format: string | null, v: number): string {
  return (format ?? '{0}').replace('{0}', num(v))
}

function sellers(list: Seller[]): ReactNode {
  if (list.length === 0) return <span className="text-neutral-500">not sold right now</span>
  return list.map((s, i) => (
    <span key={i}>{i > 0 && '; '}<b className="text-neutral-100">{s.vendor}</b> for {num(s.price)} {s.currency}</span>
  ))
}

export default function GearGuide({ firstTier }: { firstTier: number }) {
  const { data, error } = useGearGuide()
  const [tab, setTab] = useState<Tab>('weapons')
  const [tier, setTier] = useState<number>(() => {
    try {
      const saved = Number(localStorage.getItem('t11guide.gearTier'))
      return Number.isFinite(saved) && saved > 0 ? saved : firstTier
    } catch { return firstTier }
  })
  const pick = (t: number) => {
    setTier(t)
    try { localStorage.setItem('t11guide.gearTier', String(t)) } catch { /* storage denied */ }
  }

  return (
    <div className="space-y-4">
      <h2 className="text-lg font-black text-white flex items-center gap-2"><Gem className="w-5 h-5 text-amber-300" /> What drops, charms and bounties</h2>

      {error && (
        <div className="flex items-center gap-2 text-sm text-rose-300 bg-rose-500/10 border border-rose-500/30 rounded-xl px-4 py-3">
          <AlertTriangle className="w-4 h-4 shrink-0" /> Couldn't load the gear numbers ({error}).
        </div>
      )}
      {!data && !error && <div className="text-sm text-neutral-500">Loading the gear numbers...</div>}

      {data && (
        <div className="bg-neutral-900/70 border border-neutral-800 rounded-2xl p-4 md:p-5 space-y-4">
          <TierPicker tiers={data.weapons.tiers} tier={tier} onPick={pick} />
          <div className="flex flex-wrap gap-2">
            {TABS.map(t => (
              <button key={t.key} type="button" onClick={() => setTab(t.key)}
                className={`flex items-center gap-1.5 px-3 py-1.5 rounded-lg text-[13px] font-bold border transition-colors ${tab === t.key
                  ? 'bg-violet-500/20 border-violet-500/50 text-white' : 'border-neutral-800 text-neutral-400 hover:text-neutral-200'}`}>
                {t.icon}{t.label}
              </button>
            ))}
          </div>
          {tab === 'weapons' && <Weapons data={data} tier={tier} />}
          {tab === 'armor' && <Armor data={data} tier={tier} />}
          {tab === 'salvage' && <SalvageTabs data={data} tier={tier} />}
          {tab === 'charms' && <Charms data={data} tier={tier} />}
          {tab === 'bounties' && <Bounties data={data} tier={tier} />}
        </div>
      )}
    </div>
  )
}

function TierPicker({ tiers, tier, onPick }: { tiers: number[]; tier: number; onPick: (t: number) => void }) {
  return (
    <div className="flex flex-wrap items-center gap-1.5">
      <span className="text-[11px] font-bold uppercase tracking-wider text-neutral-500 mr-1">Tier you hunt</span>
      {tiers.map(t => (
        <button key={t} type="button" onClick={() => onPick(t)}
          className={`min-w-[2.75rem] px-2 py-1 rounded-md text-[12px] font-bold border ${t === tier
            ? 'bg-amber-500/20 border-amber-400/60 text-amber-100' : 'border-neutral-800 text-neutral-400 hover:text-neutral-200'}`}>
          T{t}
        </button>
      ))}
    </div>
  )
}

function Rows({ head, rows }: { head: ReactNode[]; rows: ReactNode[][] }) {
  return (
    <div className="overflow-x-auto rounded-xl border border-neutral-800">
      <table className="w-full text-[13px]">
        <thead className="bg-neutral-900/80 text-[10px] uppercase tracking-widest text-neutral-500">
          <tr>{head.map((h, i) => <th key={i} className="px-3 py-2 text-left font-bold whitespace-nowrap">{h}</th>)}</tr>
        </thead>
        <tbody>
          {rows.map((r, i) => (
            <tr key={i} className="border-t border-neutral-800/70 odd:bg-neutral-950/40 align-top">
              {r.map((c, j) => <td key={j} className="px-3 py-1.5 text-neutral-200">{c}</td>)}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

// ---- weapons ----------------------------------------------------------------------------------

function Weapons({ data, tier }: { data: GearData; tier: number }) {
  const w = data.weapons
  const i = w.tiers.indexOf(tier)
  const [allTiers, setAllTiers] = useState(false)
  if (i < 0) return <p className="text-sm text-neutral-400">T{tier} has no loot settings.</p>

  const cards = w.cards.filter(c => (c.chance[i] ?? 0) > 0)
  const cap = w.cap[i]
  const floor = w.floor[i]
  const g = w.groups[i]
  const groupText = g ? [
    ['one-handed melee', g.melee1H], ['two-handed melee', g.melee2H], ['bows, crossbows and atlatls', g.missile],
    ['War wands', g.war], ['Void wands', g.void],
  ].filter(([, s]) => (s as number) > 0).map(([n, s]) => `${n} ${pct(s as number)}`).join(', ') : ''

  return (
    <div className="space-y-3 text-[14px] text-neutral-300 leading-relaxed">
      <p>
        Each T{tier} weapon rolls every property below on its own.
        {cap != null && <> It keeps <b>at most {cap}</b>{floor != null && floor > 0 ? <> and always gets <b>at least {Math.min(floor, cap)}</b></> : null}; extra rolls are dropped at random.</>}
        {' '}"Chance" is each property's own roll, before that limit and which weapons can take it.
        {' '}Higher tiers roll better within each range, not just bigger ranges.
      </p>
      {groupText && <p className="text-neutral-400">Weapon types at T{tier}: {groupText}.</p>}
      {(w.attuned[i] || w.bonded[i]) && <p className="text-neutral-400">T{tier} weapons drop {[w.attuned[i] && 'attuned (no trading)', w.bonded[i] && 'bonded (kept on death)'].filter(Boolean).join(' and ')}.</p>}

      {cards.length === 0 ? <p className="text-neutral-400">No weapon properties roll at T{tier} right now.</p> : (
        <Rows head={['Property', 'On', 'Chance', `Range at T${tier}`, 'What it does']}
          rows={cards.map(c => [
            <b className="text-white whitespace-nowrap">{c.name}</b>,
            <span className="whitespace-nowrap text-neutral-400">{ON_LABEL[c.on]}</span>,
            chanceText(c.chance[i]),
            <span className="whitespace-nowrap">{c.min[i] != null && c.max[i] != null ? range(cardValue(c.unit, c.min[i]!), cardValue(c.unit, c.max[i]!)) : '-'}</span>,
            <span className="text-neutral-400">{c.whatByTier?.[i] ?? c.what}</span>,
          ])} />
      )}

      <button type="button" onClick={() => setAllTiers(s => !s)} className="text-[11px] font-bold uppercase tracking-wider text-violet-300 hover:text-violet-200">
        {allTiers ? 'Hide every tier' : 'Compare every tier'}
      </button>
      {allTiers && (
        <Rows head={['Property', ...w.tiers.map(t => `T${t}`)]}
          rows={[
            ['Most properties', ...w.tiers.map((_, k) => w.cap[k] ?? 'no limit')],
            ...w.cards.filter(c => c.chance.some(x => (x ?? 0) > 0)).map(c => [
              <b className="text-white whitespace-nowrap">{c.name}</b>,
              ...w.tiers.map((_, k) => (c.chance[k] ?? 0) > 0 && c.min[k] != null && c.max[k] != null
                ? <span className="whitespace-nowrap">{range(cardValue(c.unit, c.min[k]!), cardValue(c.unit, c.max[k]!))}<br /><span className="text-neutral-500">{chanceText(c.chance[k])}</span></span>
                : <span className="text-neutral-600">-</span>),
            ]),
          ]} />
      )}
    </div>
  )
}

// ---- armour -----------------------------------------------------------------------------------

function Armor({ data, tier }: { data: GearData; tier: number }) {
  const a = data.armor
  const i = a.tiers.indexOf(tier)
  if (i < 0) return <p className="text-sm text-neutral-400">T{tier} has no loot settings.</p>
  const live = (l: ArmorLine) => (l.chance[i] ?? 0) > 0
  const always = a.lines.filter(l => l.always && live(l))
  const rolled = a.lines.filter(l => !l.always && live(l))
  const cap = a.cap[i]
  const floor = a.floor[i]
  const row = (l: ArmorLine) => [
    <b className="text-white whitespace-nowrap">{l.name}</b>,
    <span className="text-neutral-400">{l.slots[i]}</span>,
    chanceText(l.chance[i]),
    <span className="whitespace-nowrap">{range(lineValue(l.format, l.min[i]), lineValue(l.format, l.max[i]))}</span>,
  ]

  return (
    <div className="space-y-3 text-[14px] text-neutral-300 leading-relaxed">
      <p>
        Armour, shields, jewellery, cloaks and clothing roll extra lines.
        {cap != null && <> A T{tier} piece keeps <b>at most {cap}</b> of the rolled lines{floor != null && floor > 0 ? <> and gets <b>at least {Math.min(floor, cap)}</b></> : null}.</>}
        {' '}"On" says which pieces a line can roll on. "Chance" is each line's own roll, before that limit.
      </p>
      {always.length > 0 && (
        <>
          <h3 className="text-[12px] font-bold uppercase tracking-wider text-neutral-400">Resist lines (roll on their own, don't count toward the limit)</h3>
          <Rows head={['Line', 'On', 'Chance', `Range at T${tier}`]} rows={always.map(row)} />
        </>
      )}
      <h3 className="text-[12px] font-bold uppercase tracking-wider text-neutral-400">Rolled lines</h3>
      {rolled.length === 0 ? <p className="text-neutral-400">None at T{tier} right now.</p> : <Rows head={['Line', 'On', 'Chance', `Range at T${tier}`]} rows={rolled.map(row)} />}
    </div>
  )
}

// ---- salvage bags -----------------------------------------------------------------------------

/** The salvage tab: how bags drop and what each does, or the sandbox to try them on an item. */
function SalvageTabs({ data, tier }: { data: GearData; tier: number }) {
  const [view, setView] = useState<'drops' | 'try'>('drops')
  return (
    <div className="space-y-4">
      <div className="inline-flex rounded-lg border border-neutral-800 p-0.5">
        {([['drops', 'How they drop'], ['try', 'Try a bag on an item']] as const).map(([k, label]) => (
          <button key={k} type="button" aria-pressed={view === k} onClick={() => setView(k)}
            className={`px-3 py-1 rounded-md text-[13px] font-bold transition-colors ${view === k ? 'bg-amber-500/20 text-amber-200' : 'text-neutral-400 hover:text-neutral-200'}`}>
            {label}
          </button>
        ))}
      </div>
      <p className="text-[13px] text-neutral-400">Signed in? Try bags on your own items in the <Link to="/bag-tester" className="font-semibold text-blue-400 hover:text-blue-300 underline underline-offset-2">Salvage Bag Tester</Link>.</p>
      {view === 'drops' ? <Salvage data={data} tier={tier} /> : <BagSandbox tier={tier} />}
    </div>
  )
}

function Salvage({ data, tier }: { data: GearData; tier: number }) {
  const all = data.salvage.tiers
  const at = all.find(x => x.tier === tier)
  if (!at || at.oneIn == null || at.tables.length === 0)
    return <p className="text-sm text-neutral-400">Salvage bags don't drop in T{tier} right now.</p>
  const good = at.traits.filter(t => !t.bane)
  const banes = at.traits.filter(t => t.bane)
  const dropping = all.filter(x => x.oneIn != null && x.tables.length > 0)

  // the key-property rule and its exceptions, naming only bags that drop at this tier
  const drops = (bag: string) => at.tables.some(t => t.bags.some(b => b.name === bag))
  const exceptions = [
    drops('Bag of Vengeance') && 'a Bag of Vengeance sets a Slayer',
    drops('Bag of Sundering') && "a Bag of Sundering adds a weapon's armor rend",
    drops('Bag of Madness') && 'a Bag of Madness can remove a Rending or a Slayer',
  ].filter(Boolean)
  // a Bag of Vengeance needs a monster with a creature type: without one the other bags take its place, and where it is
  // the only bag nothing drops (GearEssences.TryRollDrop)
  const onlyVengeance = at.tables.some(t => t.bags.length === 1 && t.bags[0].name === 'Bag of Vengeance')
  const mixedVengeance = at.tables.some(t => t.bags.length > 1 && t.bags.some(b => b.name === 'Bag of Vengeance'))
  const keyRules = 'Most bags never add or remove a key property (Rending, Slayer and the armor rends), though one that adds a property can put back a missing Rending.'
    + (exceptions.length > 0 ? ` Exceptions: ${exceptions.join('; ')}.` : '') + ' A locked property is skipped.'

  return (
    <div className="space-y-4 text-[14px] text-neutral-300 leading-relaxed">
      <p>
        Salvage bags drop from kills in T11+ zones and change the properties on T11+ gear: use a bag on the item. At <b>T{tier}</b>
        {' '}{at.byRank.length > 0
          ? at.byRank.map((r, i) => <span key={r.rank}>{i > 0 && (i === at.byRank.length - 1 ? ' and ' : ', ')}{r.rank.toLowerCase()} drop one about <b>1 kill in {num(r.oneIn)}</b></span>)
          : <>about <b>1 kill in {num(at.oneIn)}</b> drops one</>}
        {at.byRank.length > 0 && at.byRank.length < 4 && <>; other monsters drop none</>}. {keyRules}
        {mixedVengeance && ' A monster with no creature type never drops a Bag of Vengeance; the other bags take its place.'}
        {onlyVengeance && ' Where Vengeance is the only bag listed, only monsters with a creature type drop it.'}
      </p>

      {at.tables.map(table => (
        <div key={table.ranks.join()} className="space-y-2">
          {at.tables.length > 1 && <h3 className="text-[12px] font-bold uppercase tracking-wider text-neutral-400">{table.ranks.join(' and ')}</h3>}
          <Rows head={['Bag', 'Share of drops', 'What it does']}
            rows={table.bags.map(b => [<b className="text-white whitespace-nowrap">{b.name}</b>, b.share < 0.0001 ? 'under 0.01%' : pct(b.share), <span className="text-neutral-400">{b.what}</span>])} />
        </div>
      ))}

      {(good.length > 0 || banes.length > 0) && (
        <>
          <h3 className="text-[12px] font-bold uppercase tracking-wider text-neutral-400">Weapon traits that only bags add</h3>
          <p>
            A bag that adds a property to a weapon can add one of these.
            {banes.length > 0 && <> {pct(at.baneChance)} of the time it adds a <b className="text-rose-300">Jinx</b> instead, which works against you; another bag can remove it.</>}
          </p>
          <Rows head={['Trait', 'Effect']}
            rows={[...good, ...banes].map(t => [
              <b className={t.bane ? 'text-rose-300' : 'text-white'}>{t.name}{t.bane ? ' (Jinx)' : ''}</b>,
              <span className="text-neutral-400">{t.effect}</span>,
            ])} />
        </>
      )}

      {dropping.length > 1 && (
        <Rows head={['Tier', ...dropping.map(x => `T${x.tier}`)]}
          rows={[...new Set(dropping.flatMap(x => x.byRank.map(r => r.rank)))].map(rank =>
            [rank, ...dropping.map(x => { const r = x.byRank.find(y => y.rank === rank); return r ? `1 in ${num(r.oneIn)}` : 'none' })])} />
      )}
      {dropping.length > 1 && dropping.some(x => x.tables.some(t => t.bags.length === 1 && t.bags[0].name === 'Bag of Vengeance')) && (
        <p className="text-sm text-neutral-400">Where a Bag of Vengeance is the only bag a monster rank drops at a tier, those odds apply only to monsters with a creature type.</p>
      )}
    </div>
  )
}

// ---- charms -----------------------------------------------------------------------------------

function Charms({ data, tier }: { data: GearData; tier: number }) {
  const c = data.charms
  // player facing: a charm that is switched off, or a gem nobody sells, is not shown at all
  const charms = c.charms.filter(ch => ch.enabled)
  const gems = c.gems.filter(g => g.soldBy.length > 0)
  const cap = c.levelCaps.find(x => x.tier === tier)?.cap ?? null
  const shownLevels = charms[0]?.levels.map(l => l.level) ?? []
  const [level, setLevel] = useState<number>(shownLevels.includes(50) ? 50 : shownLevels[0] ?? 1)

  if (charms.length === 0) return <p className="text-sm text-neutral-400">No levelled charms are available right now.</p>

  return (
    <div className="space-y-4 text-[14px] text-neutral-300 leading-relaxed">
      <p>
        Levelled charms work in T{c.minTier}+ zones only, from level 1 to {c.maxLevel}. Raise a charm by putting Prestige Coins into it with
        Charm Infusion Gems: use a gem on the charm.{' '}
        {cap != null && cap < c.maxLevel
          ? <>At <b>T{tier}</b> a charm works at <b>level {cap} at most</b> by default, whatever its own level. A single zone can set its own limit.</>
          : <>At T{tier} charms work at their full level by default. A single zone can set its own limit.</>}
      </p>

      <div className="flex flex-wrap items-center gap-1.5">
        <span className="text-[11px] font-bold uppercase tracking-wider text-neutral-500 mr-1">Show level</span>
        {shownLevels.map(l => (
          <button key={l} type="button" onClick={() => setLevel(l)}
            className={`px-2 py-1 rounded-md text-[12px] font-bold border ${l === level ? 'bg-violet-500/20 border-violet-500/50 text-white' : 'border-neutral-800 text-neutral-400 hover:text-neutral-200'}`}>
            {l}
          </button>
        ))}
      </div>

      <div className="grid md:grid-cols-2 gap-3">
        {charms.map(ch => {
          const at = ch.levels.find(l => l.level === level) ?? ch.levels[0]
          return (
            <div key={ch.name} className="rounded-xl border border-neutral-800 bg-neutral-950/50 p-4 space-y-2">
              <div className="flex items-center justify-between gap-2">
                <b className="text-white">{ch.name}</b>
              </div>
              <p className="text-[13px] text-neutral-400">{ch.summary}</p>
              {at && <p className="text-[13px]"><span className="text-violet-300 font-bold">Level {at.level}:</span> {at.text}</p>}
              {at && <p className="text-[12px] text-neutral-500">{num(at.coins)} Prestige Coins to reach level {at.level} ({num(ch.maxCoins)} for level {c.maxLevel}).</p>}
              <p className="text-[12px] text-neutral-400">Sold by {sellers(ch.soldBy)}.</p>
            </div>
          )
        })}
      </div>

      <Rows head={['Tier', ...c.levelCaps.map(x => `T${x.tier}`)]}
        rows={[['Highest level that works (tier default)', ...c.levelCaps.map(x => x.cap == null || x.cap >= c.maxLevel ? 'full' : num(x.cap))]]} />

      {gems.length > 0 && (
        <>
          <h3 className="text-[12px] font-bold uppercase tracking-wider text-neutral-400">Charm Infusion Gems</h3>
          <Rows head={['Gem', 'Puts in', 'Where']}
            rows={gems.map(g => [<b className="text-white whitespace-nowrap">{g.name}</b>, `${num(g.coins)} coins`, <span className="text-neutral-400">{sellers(g.soldBy)}</span>])} />
        </>
      )}
    </div>
  )
}

// ---- bounties ---------------------------------------------------------------------------------

function bountyTask(b: Bounty, where: string): string {
  const what = b.target ?? 'creatures'
  if (b.kills != null) return `Kill ${num(b.kills)} ${what} in ${where}`
  const when = b.killsAtStart ? 'revealed when you start it' : 'set when it drops'
  if (b.killsMin && b.killsMax) {
    return b.killsMin === b.killsMax && !b.killsAtStart
      ? `Kill ${num(b.killsMin)} ${what} in ${where}`
      : `Kill ${num(b.killsMin)} - ${num(b.killsMax)} ${what} in ${where} (${when})`
  }
  return `Kill a hidden number of ${what} in ${where} (${when})`
}

function Bounties({ data, tier }: { data: GearData; tier: number }) {
  const b = data.bounties
  if (!b.enabled) return <p className="text-sm text-neutral-400">Bounties are switched off right now.</p>
  if (b.list.length === 0) return <p className="text-sm text-neutral-400">No bounty items are set up to drop right now.</p>
  const here = b.list.filter(x => x.tiers.includes(tier))
  const regional = b.list.filter(x => x.regions.length > 0)
  // a mystery pays from the place's own table first ("mystery.t15", "mystery.vod"), else the base one
  const tableFor = (name: string, key: string) => b.tables.find(t => t.name === `${name}.${key}`) ?? b.tables.find(t => t.name === name)

  const row = (x: Bounty, where: string, place: string, key: string) => {
    const table = x.rewardTable ? tableFor(x.rewardTable, key) : undefined
    return [
      <b className="text-white">{x.name}</b>,
      <span>{bountyTask(x, where)}</span>,
      x.reward ?? (table
        ? <details><summary className="cursor-pointer text-violet-300">A mystery, one of {table.items.length}</summary><span className="text-neutral-400">{table.items.join(', ')}</span></details>
        : <span className="text-neutral-400">A mystery reward</span>),
      <span className="text-neutral-400 whitespace-nowrap">{place}</span>,
    ]
  }

  return (
    <div className="space-y-3 text-[14px] text-neutral-300 leading-relaxed">
      <p>
        Bounty items drop from kills. {b.ledger ? 'Double-click one, then click your Bounty Ledger to start it.' : 'Double-click one twice to start it.'}
        {' '}Only your own kills count, and only in the bounty's tier or higher. The reward goes to your pack when it's done.
      </p>
      <h3 className="text-[12px] font-bold uppercase tracking-wider text-neutral-400">Bounties that drop in T{tier}</h3>
      {here.length === 0 ? <p className="text-neutral-400">None drop in T{tier} right now.</p> : (
        <Rows head={['Bounty', 'Task', 'Reward', 'Drops in']}
          rows={here.map(x => {
            // kills in the bounty's tier or any higher one count (T25 has none above)
            const t = x.tierOfDrop ? tier : x.tiers[0]
            return row(x, t >= 25 ? `T${t}` : `T${t} or higher`, tierSpan(x.tiers), `t${t}`)
          })} />
      )}
      {regional.length > 0 && (
        <>
          <h3 className="text-[12px] font-bold uppercase tracking-wider text-neutral-400">Region bounties</h3>
          <Rows head={['Bounty', 'Task', 'Reward', 'Drops in']} rows={regional.map(x => row(x, x.regions.join(', '), x.regions.join(', '), x.regionKey ?? ''))} />
        </>
      )}
    </div>
  )
}

/** [11,12,13,15] -> "T11-T13, T15". */
function tierSpan(tiers: number[]): string {
  const out: string[] = []
  for (let k = 0; k < tiers.length; k++) {
    const start = tiers[k]
    while (k + 1 < tiers.length && tiers[k + 1] === tiers[k] + 1) k++
    out.push(start === tiers[k] ? `T${start}` : `T${start}-T${tiers[k]}`)
  }
  return out.join(', ')
}
