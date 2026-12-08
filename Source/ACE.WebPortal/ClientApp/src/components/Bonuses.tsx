import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Sparkles, Plus, Trash2, Save, Power, RefreshCw, Play, Square, Clock } from 'lucide-react'
import { api } from '../services/api'
import PageHeader from './common/PageHeader'
import { GoalExample, GAUNTLET_EXAMPLE, freeExampleId } from './BonusGoalExample'

// ---------------------------------------------------------------- types (api/bonuses/overview)

interface Rule { reward: string; mult: number }
interface RewardMeta { key: string; label: string; minTier: number; isFlag: boolean; isAmount: boolean }
interface Week { id: string; name: string; description?: string; rules: Rule[]; enabled: boolean; weight: number; rare: boolean }
interface Rotation { enabled: boolean; startDow: number; startHourUtc: number; durationHours: number; noRepeat: boolean; nextPickId?: string | null; lastWeekId?: string | null; lastBoundaryUtc?: string | null }
interface BonusEvent { id: string; name: string; source: string; sourceId?: string; rules: Rule[]; startUtc: string; endUtc: string; endedEarly: boolean; startedBy?: string }
interface Store {
  enabled: boolean; cap: number; accountCaps: Record<string, number>; rotation: Rotation; weeks: Week[]; events: BonusEvent[]
  announce: { inGame: boolean; discordChannelId: number; goalPercents: number[] }
  exclusions: { addNpcs: number[]; allowNpcs: number[]; bountyTokenWcids: number[]; itemBountyTokens?: boolean }
}
interface EffectiveRow { reward: string; label: string; effective: number; parts: { key: string; name: string; kind: string; mult: number; endUtc: string }[] }
interface Paid { eventKey: string; reward: string; total: number; accounts: number; topAccountId: number; topExtra: number }
interface GoalBonus { reward: string; mult: number }
interface GoalSetting { key: string; value: string }
interface Goal {
  id: string; name: string; kind: string; wcids: number[]; quest?: string | null; target: number; maxPerAccount: number
  durationHours: number; cooldownHours: number; windowHours: number; settings: GoalSetting[]; bonuses: GoalBonus[]; npcWcids: number[]
  description?: string | null; rewardCurrency?: string | null; rewardAmount: number
  state: string; progress: number; contributors: number; activeUntilUtc?: string | null; completions: number
}
interface Overview {
  canEdit: boolean; loadFailed: boolean; nowUtc: string; store: Store; rewards: RewardMeta[]; effective: EffectiveRow[]
  nextBoundaryUtc: string; paid: Paid[]; converter: { computedUtc?: string | null; lastError?: string | null; count: number }
  goals: Goal[]; goalsLoadFailed: boolean; discordChannelText: string; goalCurrencies: { key: string; label: string }[]; maxCap: number
}
interface Change { changedAtUtc?: string; whenUtc?: string; when?: string; actor: string; action: string; detail: string }

const TABS = ['Live', 'Rotation', 'Events', 'Goals', 'Settings', 'History'] as const
type Tab = typeof TABS[number]
const DAYS = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday']

// ---------------------------------------------------------------- small UI pieces

const card = 'bg-neutral-900/40 border border-neutral-800/60 rounded-2xl p-5'
const input = 'bg-neutral-900 border border-neutral-800 rounded-lg px-3 py-1.5 text-sm text-white focus:outline-none focus:ring-2 focus:ring-blue-600/50 disabled:opacity-50'
const btn = 'inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg text-xs font-bold uppercase tracking-wider border transition-colors disabled:opacity-40 disabled:cursor-not-allowed'
const btnBlue = `${btn} bg-blue-600/20 border-blue-500/40 text-blue-300 hover:bg-blue-600/30`
const btnGray = `${btn} bg-neutral-800/60 border-neutral-700 text-neutral-300 hover:bg-neutral-700/60`
const btnRed = `${btn} bg-red-600/20 border-red-500/40 text-red-300 hover:bg-red-600/30`
const label = 'text-[10px] font-bold uppercase tracking-widest text-neutral-500'

const fmtMult = (m: number) => `x${Number(m.toFixed(3))}`
const fmtDate = (s?: string | null) => (s ? new Date(s).toLocaleString() : '-')
const left = (s: string, now: number) => {
  const ms = new Date(s).getTime() - now
  if (ms <= 0) return 'ended'
  const h = Math.floor(ms / 3600000), m = Math.floor((ms % 3600000) / 60000)
  return h >= 24 ? `${Math.floor(h / 24)}d ${h % 24}h` : `${h}h ${m}m`
}
const idTokens = (s: string) => s.split(/[\s,]+/).filter(t => t.length > 0)
const parseIds = (s: string) => idTokens(s).map(x => Number(x)).filter(x => Number.isSafeInteger(x) && x > 0)
/** The first token in these lists that is not a whole positive number ("123oops"), as an error line; null when all are fine. */
const badIds = (...lists: string[]) => {
  for (const l of lists) {
    const t = idTokens(l).find(x => !/^\d+$/.test(x) || !(Number(x) > 0) || !Number.isSafeInteger(Number(x)))
    if (t !== undefined) return `"${t}" is not a valid number. Use whole numbers separated by commas or spaces.`
  }
  return null
}

function RuleEditor({ rules, onChange, rewards, disabled, cap }: { rules: Rule[]; onChange: (r: Rule[]) => void; rewards: RewardMeta[]; disabled: boolean; cap: number }) {
  const unused = rewards.filter(r => !rules.some(x => x.reward === r.key))
  return (
    <div className="flex flex-col gap-1.5">
      {rules.map((r, i) => {
        const meta = rewards.find(x => x.key === r.reward)
        return (
          <div key={i} className="flex items-center gap-2">
            <select className={`${input} flex-1`} value={r.reward} disabled={disabled} aria-label={`Reward ${i + 1}`}
              onChange={e => {
                const next = rewards.find(x => x.key === e.target.value)
                // a flag (Luck) at x1 does nothing: switching to one turns it on
                onChange(rules.map((x, j) => (j === i ? { ...x, reward: e.target.value, mult: next?.isFlag && x.mult <= 1 ? Math.min(2, Math.max(cap, 1)) : x.mult } : x)))
              }}>
              {rewards.filter(x => x.key === r.reward || !rules.some(y => y.reward === x.key)).map(x => <option key={x.key} value={x.key}>{x.label}</option>)}
            </select>
            {meta?.isFlag ? <span className="text-xs text-neutral-500 w-24">{r.mult > 1 ? 'on (extra roll)' : 'off (x1)'}</span> : (
              <input type="number" step="0.05" min={1} max={cap} className={`${input} w-24`} value={r.mult} disabled={disabled} aria-label={`Multiplier for ${meta?.label ?? r.reward}`}
                onChange={e => onChange(rules.map((x, j) => (j === i ? { ...x, mult: parseFloat(e.target.value) || 1 } : x)))} />
            )}
            <button className={btnGray} disabled={disabled} onClick={() => onChange(rules.filter((_, j) => j !== i))} title="Remove"><Trash2 className="w-3 h-3" /></button>
          </div>
        )
      })}
      {!disabled && unused.length > 0 && (
        <button className={`${btnGray} self-start`} onClick={() => onChange([...rules, { reward: unused[0].key, mult: unused[0].isFlag ? 2 : 1.5 }])}>
          <Plus className="w-3 h-3" /> Add reward
        </button>
      )}
    </div>
  )
}

// ---------------------------------------------------------------- page

export default function Bonuses() {
  const [data, setData] = useState<Overview | null>(null)
  const [tab, setTab] = useState<Tab>('Live')
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [now, setNow] = useState(Date.now())

  // overlapping loads (Refresh while a write reloads): only the newest one may publish its overview or error
  const loadSeq = useRef(0)
  const load = useCallback(async () => {
    const seq = ++loadSeq.current
    try {
      setError(null)
      const overview = await api.get<Overview>('/api/bonuses/overview')
      if (seq === loadSeq.current) setData(overview)
    } catch (e) {
      if (seq === loadSeq.current) setError(e instanceof Error ? e.message : 'Failed to load bonuses.')
    }
  }, [])

  useEffect(() => { load() }, [load])
  useEffect(() => { const t = setInterval(() => setNow(Date.now()), 30000); return () => clearInterval(t) }, [])

  /** Every write: POST, show the server's message on refusal, reload on success. */
  const send = async (url: string, body?: unknown, done = 'Saved.', method: 'post' | 'delete' = 'post') => {
    setBusy(true); setError(null); setNotice(null)
    try {
      if (method === 'delete') await api.delete(url)
      else await api.post(url, body ?? {})
      setNotice(done)
      await load()
      return true
    } catch (e) {
      setError(e instanceof Error ? e.message : 'The change was refused.')
      return false
    } finally {
      setBusy(false)
    }
  }

  if (!data) {
    return (
      <div className="flex flex-col h-full bg-neutral-950 p-8">
        <PageHeader title="Bonuses" icon={Sparkles} />
        {error
          ? <div className="flex items-center gap-3"><span className="text-red-400 text-sm">{error}</span><button className={btnGray} onClick={() => load()}><RefreshCw className="w-3 h-3" /> Retry</button></div>
          : <div className="text-neutral-500 text-sm">Loading...</div>}
      </div>
    )
  }

  const ro = !data.canEdit || busy
  return (
    <div className="flex flex-col h-full bg-neutral-950 p-8 overflow-hidden">
      <PageHeader title="Bonuses" icon={Sparkles} className="shrink-0">
        <span className={`text-xs font-bold px-3 py-1 rounded-full border ${data.store.enabled && !data.loadFailed ? 'border-green-500/40 text-green-300 bg-green-600/10' : 'border-red-500/40 text-red-300 bg-red-600/10'}`}>
          Engine {data.loadFailed ? 'UNREADABLE (all x1)' : data.store.enabled ? 'on' : 'off'}
        </span>
        <button className={btnGray} onClick={load} disabled={busy}><RefreshCw className="w-3 h-3" /> Refresh</button>
      </PageHeader>

      <div className="flex gap-2 mb-4 shrink-0">
        {TABS.map(t => (
          <button key={t} onClick={() => setTab(t)}
            className={`px-4 py-2 rounded-xl text-[11px] font-bold uppercase tracking-widest border ${tab === t ? 'bg-blue-600/20 border-blue-500/40 text-blue-200' : 'bg-neutral-900 border-neutral-800 text-neutral-500 hover:text-neutral-300'}`}>
            {t}
          </button>
        ))}
      </div>

      {!data.canEdit && <div className="mb-3 text-xs text-amber-300">Read only: changing bonuses needs Developer access or higher.</div>}
      {error && <div className="mb-3 text-sm text-red-300 bg-red-600/10 border border-red-500/30 rounded-lg px-3 py-2">{error}</div>}
      {notice && !error && <div className="mb-3 text-sm text-green-300">{notice}</div>}

      <div className="flex-1 overflow-y-auto custom-scrollbar pr-2 flex flex-col gap-4">
        {tab === 'Live' && <LiveTab data={data} now={now} ro={ro} send={send} />}
        {tab === 'Rotation' && <RotationTab data={data} ro={ro} send={send} />}
        {tab === 'Events' && <EventsTab data={data} now={now} ro={ro} send={send} />}
        {tab === 'Goals' && <GoalsTab data={data} ro={ro} send={send} />}
        {tab === 'Settings' && <SettingsTab key={JSON.stringify(data.store) + data.discordChannelText} data={data} ro={ro} send={send} />}
        {tab === 'History' && <HistoryTab />}
      </div>
    </div>
  )
}

type Send = (url: string, body?: unknown, done?: string, method?: 'post' | 'delete') => Promise<boolean>
interface TabProps { data: Overview; ro: boolean; send: Send; now?: number }

// ---------------------------------------------------------------- Live

function LiveTab({ data, now = Date.now(), ro, send }: TabProps) {
  const live = data.effective.filter(r => r.parts.length > 0)
  return (
    <>
      <div className={card}>
        <div className="flex items-center justify-between mb-3">
          <div className={label}>Effective multipliers right now (T11+ for kill rewards, capped at {fmtMult(data.store.cap)})</div>
          <button className={btnRed} disabled={ro} onClick={() => confirm('End EVERY running bonus now?') && send('/api/bonuses/endall', {}, 'All bonuses ended.')}>
            <Power className="w-3 h-3" /> End all bonuses
          </button>
        </div>
        {live.length === 0 ? <div className="text-sm text-neutral-500">Nothing is boosted right now.</div> : (
          <table className="w-full text-sm">
            <thead><tr className={label}><th className="text-left py-1">Reward</th><th className="text-left">Effective</th><th className="text-left">From</th></tr></thead>
            <tbody>
              {live.map(r => (
                <tr key={r.reward} className="border-t border-neutral-800/60">
                  <td className="py-2 text-white">{r.label}</td>
                  <td className="font-bold text-blue-300">{fmtMult(r.effective)}</td>
                  <td className="text-neutral-400">{r.parts.map(p => `${p.name} ${fmtMult(p.mult)} (${left(p.endUtc, now)} left)`).join(' * ')}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
      <div className={card}>
        <div className={`${label} mb-2`}>Rotation</div>
        <div className="text-sm text-neutral-300">
          {data.store.rotation.enabled ? 'On' : 'Off'} - last week: <b>{data.store.rotation.lastWeekId ?? '-'}</b>, next change {fmtDate(data.nextBoundaryUtc)}, next pick: <b>{data.store.rotation.nextPickId ?? 'random'}</b> (staff only - players never see it in advance).
        </div>
      </div>
      <div className={card}>
        <div className={`${label} mb-2`}>Extra paid by bonuses (per event, per reward)</div>
        {data.paid.length === 0 ? <div className="text-sm text-neutral-500">Nothing paid yet.</div> : (
          <table className="w-full text-sm">
            <thead><tr className={label}><th className="text-left py-1">Event</th><th className="text-left">Reward</th><th className="text-right">Total extra</th><th className="text-right">Accounts</th><th className="text-right">Top account</th></tr></thead>
            <tbody>{data.paid.map(p => (
              <tr key={p.eventKey + p.reward} className="border-t border-neutral-800/60 text-neutral-300">
                <td className="py-1.5">{p.eventKey}</td><td>{p.reward}</td><td className="text-right">{p.total.toLocaleString()}</td>
                <td className="text-right">{p.accounts}</td><td className="text-right">{p.topAccountId}: {p.topExtra.toLocaleString()}</td>
              </tr>))}</tbody>
          </table>
        )}
      </div>
    </>
  )
}

// ---------------------------------------------------------------- Rotation

function RotationTab({ data, ro, send }: TabProps) {
  const [rot, setRot] = useState<Rotation>(data.store.rotation)
  const [weeks, setWeeks] = useState<Week[]>(data.store.weeks)
  useEffect(() => { setRot(data.store.rotation); setWeeks(data.store.weeks) }, [data])
  const totalWeight = useMemo(() => weeks.filter(w => w.enabled && w.rules.length > 0).reduce((a, w) => a + w.weight, 0), [weeks])
  const upd = (i: number, w: Partial<Week>) => setWeeks(weeks.map((x, j) => (j === i ? { ...x, ...w } : x)))
  const save = () => send('/api/bonuses/rotation', { ...rot, nextPickId: rot.nextPickId || null, weeks }, 'Rotation saved.')

  return (
    <>
      <div className={card}>
        <div className="flex flex-wrap items-end gap-4">
          <label className="flex items-center gap-2 text-sm text-white">
            <input type="checkbox" checked={rot.enabled} disabled={ro} onChange={e => setRot({ ...rot, enabled: e.target.checked })} /> Rotation on
          </label>
          <div><div className={label}>Starts (UTC)</div>
            <select className={input} value={rot.startDow} disabled={ro} onChange={e => setRot({ ...rot, startDow: +e.target.value })}>
              {DAYS.map((d, i) => <option key={d} value={i}>{d}</option>)}
            </select>
            <input type="number" min={0} max={23} className={`${input} w-16 ml-1`} value={rot.startHourUtc} disabled={ro} onChange={e => setRot({ ...rot, startHourUtc: +e.target.value })} />:00
          </div>
          <div><div className={label}>Length (hours)</div>
            <input type="number" min={1} max={168} className={`${input} w-24`} value={rot.durationHours} disabled={ro} onChange={e => setRot({ ...rot, durationHours: +e.target.value })} />
          </div>
          <label className="flex items-center gap-2 text-sm text-white">
            <input type="checkbox" checked={rot.noRepeat} disabled={ro} onChange={e => setRot({ ...rot, noRepeat: e.target.checked })} /> Never the same week twice in a row
          </label>
          <div><div className={label}>Force next pick</div>
            <select className={input} value={rot.nextPickId ?? ''} disabled={ro} onChange={e => setRot({ ...rot, nextPickId: e.target.value || null })}>
              <option value="">Random</option>
              {weeks.map(w => <option key={w.id} value={w.id}>{w.name}</option>)}
            </select>
          </div>
          <button className={btnBlue} disabled={ro} onClick={save}><Save className="w-3 h-3" /> Save rotation</button>
        </div>
        <div className="text-xs text-neutral-500 mt-3">Editing a week changes future weeks. A week that is already running keeps its own copy - change it on the Events tab.</div>
      </div>

      {weeks.map((w, i) => (
        <div key={i} className={`${card} ${w.enabled ? '' : 'opacity-60'}`}>
          <div className="grid grid-cols-1 lg:grid-cols-[1fr_1.4fr] gap-4">
            <div className="flex flex-col gap-2">
              <div className="flex gap-2">
                <input className={`${input} w-36`} value={w.id} disabled={ro} onChange={e => upd(i, { id: e.target.value })} title="id" />
                <input className={`${input} flex-1`} value={w.name} disabled={ro} onChange={e => upd(i, { name: e.target.value })} />
              </div>
              <input className={input} value={w.description ?? ''} placeholder="Announcement text" disabled={ro} onChange={e => upd(i, { description: e.target.value })} />
              <div className="flex items-center gap-4 text-sm text-neutral-300">
                <label className="flex items-center gap-1.5"><input type="checkbox" checked={w.enabled} disabled={ro} onChange={e => upd(i, { enabled: e.target.checked })} /> In rotation</label>
                <label className="flex items-center gap-1.5"><input type="checkbox" checked={w.rare} disabled={ro} onChange={e => upd(i, { rare: e.target.checked })} /> Rare</label>
                <span>Weight <input type="number" step="0.05" min={0} className={`${input} w-20`} value={w.weight} disabled={ro} onChange={e => upd(i, { weight: parseFloat(e.target.value) || 0 })} /></span>
                <span className="text-xs text-neutral-500">{w.enabled && totalWeight > 0 ? `${((w.weight / totalWeight) * 100).toFixed(1)}% of picks` : 'never picked'}</span>
                <button className={`${btnGray} ml-auto`} disabled={ro} onClick={() => setWeeks(weeks.filter((_, j) => j !== i))}><Trash2 className="w-3 h-3" /></button>
              </div>
            </div>
            <RuleEditor rules={w.rules} rewards={data.rewards} disabled={ro} cap={data.store.cap} onChange={r => upd(i, { rules: r })} />
          </div>
        </div>
      ))}
      <div className="flex gap-2">
        <button className={btnGray} disabled={ro} onClick={() => setWeeks([...weeks, { id: `week-${weeks.length + 1}`, name: 'New Week', description: '', rules: [], enabled: false, weight: 1, rare: false }])}><Plus className="w-3 h-3" /> Add week</button>
        <button className={btnBlue} disabled={ro} onClick={save}><Save className="w-3 h-3" /> Save rotation</button>
      </div>
    </>
  )
}

// ---------------------------------------------------------------- Events

function EventsTab({ data, now = Date.now(), ro, send }: TabProps) {
  const [name, setName] = useState('Weekend Bonus')
  const [hours, setHours] = useState(48)
  const [rules, setRules] = useState<Rule[]>([{ reward: 'KillLum', mult: 2 }])
  const [edits, setEdits] = useState<Record<string, Rule[]>>({})
  const [extend, setExtend] = useState<Record<string, number>>({})
  const events = [...data.store.events].sort((a, b) => b.startUtc.localeCompare(a.startUtc))
  const isLive = (e: BonusEvent) => new Date(e.endUtc).getTime() > now

  return (
    <>
      <div className={card}>
        <div className={`${label} mb-2`}>Start a bonus now</div>
        <div className="grid grid-cols-1 lg:grid-cols-[1fr_1.4fr] gap-4">
          <div className="flex flex-col gap-2">
            <input className={input} value={name} disabled={ro} onChange={e => setName(e.target.value)} placeholder="Name players see" />
            <span className="text-sm text-neutral-300">For <input type="number" min={1} max={720} className={`${input} w-24`} value={hours} disabled={ro} onChange={e => setHours(+e.target.value)} /> hours</span>
            <button className={`${btnBlue} self-start`} disabled={ro || rules.length === 0} onClick={() => send('/api/bonuses/events', { name, hours, rules }, 'Bonus started and announced.')}>
              <Play className="w-3 h-3" /> Start
            </button>
          </div>
          <RuleEditor rules={rules} rewards={data.rewards} disabled={ro} cap={data.store.cap} onChange={setRules} />
        </div>
      </div>
      {events.length === 0 && <div className="text-sm text-neutral-500">No events yet.</div>}
      {events.map(e => {
        const liveNow = isLive(e)
        const r = edits[e.id] ?? e.rules
        return (
          <div key={e.id} className={`${card} ${liveNow ? 'border-blue-500/40' : 'opacity-70'}`}>
            <div className="flex flex-wrap items-center gap-3 mb-3">
              <span className="text-white font-bold">{e.name}</span>
              <span className="text-[10px] uppercase tracking-widest text-neutral-500">{e.source}{e.startedBy ? ` by ${e.startedBy}` : ''}</span>
              <span className="text-xs text-neutral-400"><Clock className="w-3 h-3 inline" /> {fmtDate(e.startUtc)} - {fmtDate(e.endUtc)} {liveNow ? `(${left(e.endUtc, now)} left)` : e.endedEarly ? '(ended early)' : '(over)'}</span>
              {liveNow && (
                <div className="ml-auto flex items-center gap-2">
                  <input type="number" className={`${input} w-20`} value={extend[e.id] ?? 24} disabled={ro} onChange={x => setExtend({ ...extend, [e.id]: +x.target.value })} />
                  <button className={btnGray} disabled={ro} onClick={() => send(`/api/bonuses/events/${e.id}/extend`, { hours: extend[e.id] ?? 24 }, 'Extended.')}>+ hours</button>
                  <button className={btnRed} disabled={ro} onClick={() => confirm(`End ${e.name} now?`) && send(`/api/bonuses/events/${e.id}/end`, {}, 'Ended.')}><Square className="w-3 h-3" /> End</button>
                </div>
              )}
            </div>
            <RuleEditor rules={r} rewards={data.rewards} disabled={ro || !liveNow} cap={data.store.cap} onChange={x => setEdits({ ...edits, [e.id]: x })} />
            {liveNow && edits[e.id] && (
              <button className={`${btnBlue} mt-2`} disabled={ro} onClick={async () => { if (await send(`/api/bonuses/events/${e.id}/rules`, edits[e.id], 'Multipliers changed.')) setEdits({ ...edits, [e.id]: undefined as unknown as Rule[] }) }}>
                <Save className="w-3 h-3" /> Save multipliers
              </button>
            )}
          </div>
        )
      })}
    </>
  )
}

// ---------------------------------------------------------------- Goals

const emptyGoal = (): Goal => ({
  id: '', name: '', kind: 'quest', wcids: [], quest: '', target: 100, maxPerAccount: 1, durationHours: 24, cooldownHours: 0, windowHours: 0,
  settings: [], bonuses: [{ reward: 'KillLum', mult: 2 }], npcWcids: [], description: '', rewardCurrency: null, rewardAmount: 0,
  state: 'off', progress: 0, contributors: 0, completions: 0,
})

function GoalsTab({ data, ro, send }: TabProps) {
  const [editing, setEditing] = useState<Goal | null>(null)
  const [isNew, setIsNew] = useState(false)
  const [formSeq, setFormSeq] = useState(0)
  const [progress, setProgress] = useState<Record<string, number>>({})

  return (
    <>
      {data.goalsLoadFailed && <div className="text-sm text-red-300">The stored goals could not be read. Nothing can be changed until that is fixed.</div>}
      <div className="flex gap-2">
        <button className={btnBlue} disabled={ro} onClick={() => { setEditing(emptyGoal()); setIsNew(true); setFormSeq(n => n + 1) }}><Plus className="w-3 h-3" /> New goal</button>
        <span className="text-xs text-neutral-500 self-center">Goal bonuses stack with the rotation and events, capped at {fmtMult(data.store.cap)} in total. Milestones post at {data.store.announce.goalPercents.join('/')}%.</span>
      </div>
      <GoalExample ro={ro} onLoad={() => {
        // fills a New goal form only; saving stays a staff click
        setEditing({ ...emptyGoal(), ...GAUNTLET_EXAMPLE, bonuses: GAUNTLET_EXAMPLE.bonuses.map(b => ({ ...b })), id: freeExampleId(data.goals.map(x => x.id)) })
        setIsNew(true); setFormSeq(n => n + 1)
      }} />
      {editing && <GoalEditor key={isNew ? `new-${formSeq}` : `edit-${editing.id}`} goal={editing} isNew={isNew} data={data} ro={ro}
        onCancel={() => setEditing(null)}
        onSave={async g => { if (await send(`/api/bonuses/goals/${encodeURIComponent(g.id)}`, { ...g, create: isNew }, 'Goal saved.')) setEditing(null) }} />}
      {data.goals.map(g => (
        <div key={g.id} className={card}>
          <div className="flex flex-wrap items-center gap-3">
            <span className="text-white font-bold">{g.name}</span>
            <span className="text-[10px] uppercase tracking-widest text-neutral-500">{g.id} - {g.kind} - {g.state}</span>
            <span className="text-sm text-neutral-300">{g.progress.toLocaleString()} / {g.target.toLocaleString()} ({g.contributors} accounts, reached {g.completions}x)</span>
            <div className="ml-auto flex gap-2">
              <button className={btnGray} disabled={ro} onClick={() => { setEditing(g); setIsNew(false) }}>Edit</button>
              {(g.state === 'off' || g.state === 'cooldown') && <button className={btnBlue} disabled={ro} onClick={() => send(`/api/bonuses/goals/${g.id}/start`, {}, 'Goal started and announced.')}><Play className="w-3 h-3" /> Start</button>}
              {g.state !== 'off' && <button className={btnGray} disabled={ro} onClick={() => confirm(`Stop ${g.name}? It stops counting (and a bonus that is on ends).`) && send(`/api/bonuses/goals/${g.id}/stop`, {}, 'Stopped.')}><Square className="w-3 h-3" /> Stop</button>}
              {g.state === 'active' && <button className={btnRed} disabled={ro} onClick={() => confirm('End the goal\'s bonus now?') && send(`/api/bonuses/goals/${g.id}/endnow`, {}, 'Ended.')}>End bonus</button>}
              {g.state === 'off' && <button className={btnRed} disabled={ro} onClick={() => confirm(`Delete ${g.name}?`) && send(`/api/bonuses/goals/${g.id}`, undefined, 'Deleted.', 'delete')}><Trash2 className="w-3 h-3" /></button>}
            </div>
          </div>
          <div className="w-full h-2 bg-neutral-800 rounded-full mt-3 overflow-hidden">
            <div className="h-full bg-blue-500" style={{ width: `${Math.min(100, (g.progress / Math.max(1, g.target)) * 100)}%` }} />
          </div>
          <div className="flex flex-wrap items-center gap-3 mt-3 text-xs text-neutral-400">
            <span>Unlocks: {g.bonuses.length ? g.bonuses.map(b => `${data.rewards.find(r => r.key === b.reward)?.label ?? b.reward} ${fmtMult(b.mult)}`).join(', ') : 'no bonus'} for {g.durationHours}h{g.rewardCurrency ? `, ${g.rewardAmount} ${g.rewardCurrency} each` : ''}</span>
            {g.state === 'collecting' && (
              <span className="ml-auto flex items-center gap-1">
                Set progress <input type="number" className={`${input} w-28`} value={progress[g.id] ?? g.progress} disabled={ro} onChange={e => setProgress({ ...progress, [g.id]: +e.target.value })} />
                <button className={btnGray} disabled={ro} onClick={async () => { if (await send(`/api/bonuses/goals/${g.id}/progress`, { progress: progress[g.id] ?? g.progress }, 'Progress set.')) setProgress(p => { const n = { ...p }; delete n[g.id]; return n }) }}>Set</button>
              </span>
            )}
          </div>
        </div>
      ))}
    </>
  )
}

function GoalEditor({ goal, isNew, data, ro, onCancel, onSave }: { goal: Goal; isNew: boolean; data: Overview; ro: boolean; onCancel: () => void; onSave: (g: Goal) => void }) {
  const [g, setG] = useState<Goal>(goal)
  const [wcids, setWcids] = useState(goal.wcids.join(', '))
  const [npcs, setNpcs] = useState(goal.npcWcids.join(', '))
  const [idError, setIdError] = useState<string | null>(null)
  const set = (p: Partial<Goal>) => setG({ ...g, ...p })
  const num = (k: keyof Goal) => (e: React.ChangeEvent<HTMLInputElement>) => set({ [k]: parseFloat(e.target.value) || 0 } as Partial<Goal>)

  return (
    <div className={`${card} border-blue-500/40`}>
      <div className={`${label} mb-3`}>{isNew ? 'New community goal' : `Edit ${goal.id}`}</div>
      <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
        <div className="flex flex-col gap-2 text-sm text-neutral-300">
          <div className="flex gap-2">
            <input className={`${input} w-40`} placeholder="id (e.g. gauntlet-50)" value={g.id} disabled={!isNew || ro} onChange={e => set({ id: e.target.value })} />
            <input className={`${input} flex-1`} placeholder="Name players see" value={g.name} disabled={ro} onChange={e => set({ name: e.target.value })} />
          </div>
          <input className={input} placeholder="Description for players (website, /goals)" value={g.description ?? ''} disabled={ro} onChange={e => set({ description: e.target.value })} />
          <div className="flex items-center gap-2">
            Requirement
            <select className={input} value={g.kind} disabled={ro} onChange={e => set({ kind: e.target.value, maxPerAccount: e.target.value === 'quest' ? 1 : 0 })}>
              <option value="quest">Quest completions (quest flag)</option>
              <option value="item">Items handed in (wcids)</option>
            </select>
          </div>
          {g.kind === 'quest'
            ? <input className={input} placeholder="Quest flag name, e.g. GauntletWin" value={g.quest ?? ''} disabled={ro} onChange={e => set({ quest: e.target.value })} />
            : <input className={input} placeholder="Item wcids, comma separated" value={wcids} disabled={ro} onChange={e => setWcids(e.target.value)} />}
          <input className={input} placeholder="Hand-in NPC wcids (optional), comma separated" value={npcs} disabled={ro} onChange={e => setNpcs(e.target.value)} />
          <div className="grid grid-cols-2 gap-2">
            <span>Target <input type="number" className={`${input} w-full`} value={g.target} disabled={ro} onChange={num('target')} /></span>
            <span>Max per account (0 = none) <input type="number" className={`${input} w-full`} value={g.maxPerAccount} disabled={ro} onChange={num('maxPerAccount')} /></span>
            <span>Bonus length (hours) <input type="number" className={`${input} w-full`} value={g.durationHours} disabled={ro} onChange={num('durationHours')} /></span>
            <span>Cooldown after (hours) <input type="number" className={`${input} w-full`} value={g.cooldownHours} disabled={ro} onChange={num('cooldownHours')} /></span>
            <span>Time limit to reach it (hours, 0 = none) <input type="number" className={`${input} w-full`} value={g.windowHours} disabled={ro} onChange={num('windowHours')} /></span>
          </div>
          <div className="flex items-center gap-2">
            Reward each contributor
            <select className={input} value={g.rewardCurrency ?? ''} disabled={ro} onChange={e => set({ rewardCurrency: e.target.value || null })}>
              <option value="">None</option>
              {data.goalCurrencies.map(c => <option key={c.key} value={c.key}>{c.label}</option>)}
            </select>
            {g.rewardCurrency && <input type="number" className={`${input} w-28`} value={g.rewardAmount} disabled={ro} onChange={num('rewardAmount')} />}
          </div>
        </div>
        <div>
          <div className={`${label} mb-2`}>Bonus unlocked for everyone when reached</div>
          <RuleEditor rules={g.bonuses} rewards={data.rewards} disabled={ro} cap={data.store.cap} onChange={r => set({ bonuses: r })} />
          {g.settings.length > 0 && <div className="text-xs text-neutral-500 mt-3">Also sets: {g.settings.map(s => `${s.key}=${s.value}`).join(', ')} (edit with @goal)</div>}
        </div>
      </div>
      <div className="flex gap-2 mt-4">
        <button className={btnBlue} disabled={ro} onClick={() => {
          const bad = badIds(wcids, npcs)
          setIdError(bad)
          if (!bad) onSave({ ...g, id: g.id.trim().toLowerCase(), wcids: parseIds(wcids), npcWcids: parseIds(npcs) })
        }}><Save className="w-3 h-3" /> Save goal</button>
        <button className={btnGray} onClick={onCancel}>Cancel</button>
        {idError && <span className="text-xs text-red-400 self-center">{idError}</span>}
      </div>
    </div>
  )
}

// ---------------------------------------------------------------- Settings

function SettingsTab({ data, ro, send }: TabProps) {
  const s = data.store
  const [enabled, setEnabled] = useState(s.enabled)
  const [cap, setCap] = useState(s.cap)
  const [caps, setCaps] = useState<Record<string, number>>(s.accountCaps ?? {})
  const [inGame, setInGame] = useState(s.announce.inGame)
  const [channel, setChannel] = useState(data.discordChannelText && data.discordChannelText !== '0' ? data.discordChannelText : '')
  const [pct, setPct] = useState(s.announce.goalPercents.join(', '))
  const [idError, setIdError] = useState<string | null>(null)
  const [test, setTest] = useState('Bonus announcements are wired up.')
  const [add, setAdd] = useState(s.exclusions.addNpcs.join(', '))
  const [allow, setAllow] = useState(s.exclusions.allowNpcs.join(', '))
  const [tokens, setTokens] = useState(s.exclusions.bountyTokenWcids.join(', '))
  const [itemTokens, setItemTokens] = useState(s.exclusions.itemBountyTokens !== false)
  const [why, setWhy] = useState('')
  const [whyResult, setWhyResult] = useState<string | null>(null)
  // bumped on every lookup and input change: only the newest lookup may write its answer
  const whySeq = useRef(0)

  const lookup = async () => {
    const seq = ++whySeq.current
    const t = why.trim()
    const wcid = Number(t)
    if (!/^\d+$/.test(t) || !Number.isSafeInteger(wcid) || wcid <= 0) { setWhyResult('Enter an NPC wcid (a whole number above 0).'); return }
    try {
      const r = await api.get<{ reason?: string | null }>(`/api/bonuses/why/${wcid}`)
      if (seq !== whySeq.current) return
      setWhyResult(r?.reason ? `Not boosted: ${r.reason}` : 'Quest bonuses apply to this NPC (if it is a non-attackable NPC).')
    } catch (e) { if (seq === whySeq.current) setWhyResult(e instanceof Error ? e.message : 'Lookup failed.') }
  }

  return (
    <>
      <div className={card}>
        <div className={`${label} mb-3`}>Engine</div>
        <div className="flex flex-wrap items-end gap-4 text-sm text-neutral-300">
          <label className="flex items-center gap-2 text-white"><input type="checkbox" checked={enabled} disabled={ro} onChange={e => setEnabled(e.target.checked)} /> Bonuses on (off = everything x1, nothing deleted)</label>
          <span>Total cap <input type="number" step="0.25" min={1} max={data.maxCap} className={`${input} w-20`} value={cap} disabled={ro} onChange={e => setCap(parseFloat(e.target.value) || 1)} /></span>
        </div>
        <div className={`${label} mt-4 mb-2`}>Per-account cap on the EXTRA paid per event (0 = none)</div>
        <div className="grid grid-cols-2 lg:grid-cols-4 gap-2 text-xs text-neutral-400">
          {data.rewards.filter(r => r.isAmount).map(r => (
            <span key={r.key}>{r.label}<input type="number" min={0} className={`${input} w-full`} value={caps[r.key] ?? 0} disabled={ro} onChange={e => setCaps({ ...caps, [r.key]: parseInt(e.target.value, 10) || 0 })} /></span>
          ))}
        </div>
        <button className={`${btnBlue} mt-3`} disabled={ro} onClick={() => send('/api/bonuses/settings', { enabled, cap, accountCaps: caps })}><Save className="w-3 h-3" /> Save engine</button>
      </div>

      <div className={card}>
        <div className={`${label} mb-3`}>Announcements</div>
        <div className="flex flex-wrap items-end gap-4 text-sm text-neutral-300">
          <label className="flex items-center gap-2"><input type="checkbox" checked={inGame} disabled={ro} onChange={e => setInGame(e.target.checked)} /> In game</label>
          <span>Discord channel id <input className={`${input} w-56`} value={channel} disabled={ro} onChange={e => setChannel(e.target.value)} placeholder="empty = no Discord" /></span>
          <span>Goal milestones (%) <input className={`${input} w-32`} value={pct} disabled={ro} onChange={e => setPct(e.target.value)} /></span>
          <button className={btnBlue} disabled={ro} onClick={() => { const bad = badIds(pct); setIdError(bad); if (!bad) send('/api/bonuses/announce', { inGame, discordChannelId: channel, goalPercents: parseIds(pct) }) }}><Save className="w-3 h-3" /> Save</button>
          {idError && <span className="text-xs text-red-400">{idError}</span>}
        </div>
        <div className="flex items-center gap-2 mt-3">
          <input className={`${input} flex-1`} value={test} disabled={ro} onChange={e => setTest(e.target.value)} />
          <button className={btnGray} disabled={ro} onClick={() => send('/api/bonuses/announce/test', { message: test }, 'Test posted to Discord.')}>Send test post</button>
        </div>
      </div>

      <div className={card}>
        <div className={`${label} mb-2`}>Quest bonus exclusions</div>
        <div className="text-xs text-neutral-500 mb-3">
          Quest bonuses skip NPCs that convert one currency or tradeable item into another (found automatically: {data.converter.count} NPCs, checked {fmtDate(data.converter.computedUtc)}{data.converter.lastError ? `, last error: ${data.converter.lastError}` : ''}).
        </div>
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-3 text-xs text-neutral-400">
          <span>Also exclude (NPC wcids)<textarea className={`${input} w-full h-20`} value={add} disabled={ro} onChange={e => setAdd(e.target.value)} /></span>
          <span>Always allow (NPC wcids)<textarea className={`${input} w-full h-20`} value={allow} disabled={ro} onChange={e => setAllow(e.target.value)} /></span>
          <span>Bounty token wcids (Bounty Reward bonus)<textarea className={`${input} w-full h-20`} value={tokens} disabled={ro} onChange={e => setTokens(e.target.value)} /></span>
        </div>
        <label className="flex items-center gap-2 mt-3 text-xs text-neutral-400">
          <input type="checkbox" checked={itemTokens} disabled={ro} onChange={e => setItemTokens(e.target.checked)} />
          Bounty Reward bonus also multiplies tokens from completed item bounties (off = item bounties always pay x1)
        </label>
        <div className="flex flex-wrap gap-2 mt-3">
          <button className={btnBlue} disabled={ro} onClick={() => { const bad = badIds(add, allow, tokens); setIdError(bad); if (!bad) send('/api/bonuses/exclusions', { addNpcs: parseIds(add), allowNpcs: parseIds(allow), bountyTokenWcids: parseIds(tokens), itemBountyTokens: itemTokens }) }}><Save className="w-3 h-3" /> Save exclusions</button>
          {idError && <span className="text-xs text-red-400 self-center">{idError}</span>}
          <button className={btnGray} disabled={ro} onClick={() => send('/api/bonuses/recompute', {}, 'Converter check re-run.')}><RefreshCw className="w-3 h-3" /> Re-check NPCs</button>
          <span className="flex items-center gap-1 ml-auto">
            <input className={`${input} w-32`} value={why} placeholder="NPC wcid" onChange={e => { whySeq.current++; setWhy(e.target.value) }} />
            <button className={btnGray} onClick={lookup}>Why?</button>
          </span>
        </div>
        {whyResult && <div className="text-sm text-neutral-300 mt-2">{whyResult}</div>}
      </div>

      <div className={card}>
        <button className={btnGray} disabled={ro} onClick={() => send('/api/bonuses/reload', {}, 'Reloaded from the database.')}><RefreshCw className="w-3 h-3" /> Reload from database</button>
      </div>
    </>
  )
}

// ---------------------------------------------------------------- History

function HistoryTab() {
  const [rows, setRows] = useState<Change[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  useEffect(() => {
    api.get<Change[]>('/api/bonuses/changes?limit=200').then(r => setRows(r ?? [])).catch(e => setError(e instanceof Error ? e.message : 'Failed.'))
  }, [])
  if (error) return <div className="text-red-300 text-sm">{error}</div>
  if (!rows) return <div className="text-neutral-500 text-sm">Loading...</div>
  return (
    <div className={card}>
      <table className="w-full text-sm">
        <thead><tr className={label}><th className="text-left py-1">When</th><th className="text-left">Who</th><th className="text-left">What</th><th className="text-left">Detail</th></tr></thead>
        <tbody>{rows.map((r, i) => (
          <tr key={i} className="border-t border-neutral-800/60 text-neutral-300">
            <td className="py-1.5 whitespace-nowrap pr-3">{fmtDate(r.changedAtUtc ?? r.whenUtc ?? r.when)}</td><td className="pr-3">{r.actor}</td><td className="pr-3">{r.action}</td><td>{r.detail}</td>
          </tr>))}</tbody>
      </table>
    </div>
  )
}
