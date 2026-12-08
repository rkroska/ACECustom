import { useCallback, useEffect, useState, type ReactNode } from 'react'
import { Save, Swords } from 'lucide-react'
import { api } from '../services/api'
import PageHeader from './common/PageHeader'
import AdminToast, { AdminToastVariant } from './common/AdminToast'

interface Setting {
  key: string
  value: string
  defaultValue: string
}

interface Settings {
  canEdit: boolean
  firstRoom: number
  lastRoom: number
  runMinutes: number
  minTier: number
  maxTier: number
  settings: Setting[]
}

const ENABLED = 'tiered_dungeons_enabled'
const TIERS = 'tiered_dungeon_tiers'
const DAMAGE = 'tiered_dungeon_damage_mult'
const DAMAGE_RAMP = 'tiered_dungeon_room_damage_ramp'
const HEALTH_RAMP = 'tiered_dungeon_room_health_ramp'
const SHARE = 'tiered_dungeon_min_room_tag_share'
const REWARD = 'tiered_dungeon_reward_wcid'
const PAY_TABLE = 'tiered_dungeon_pay_table'
const PERCENTS = 'tiered_dungeon_pay_percents'
const CHARGES = 'tiered_dungeon_reward_charges'
const REFILL = 'tiered_dungeon_reward_refill_hours'

const QB_STIPEND = '867530128'
const PRESTIGE_COINS = '0'

// The server keeps the credit share as 0-1; the page shows it as a percent.
// trims floating point noise only: rounding to fixed decimals would turn a tiny share into 0
const tidy = (n: number) => String(Number(n.toPrecision(12)))
const toForm = (key: string, value: string) => key === SHARE && value !== '' ? tidy(Number(value) * 100) : value
const toServer = (key: string, text: string) => {
  if (key !== SHARE) return text
  const n = Number(text)
  return text.trim() === '' || !Number.isFinite(n) ? '' : tidy(n / 100)
}

// the server's tier range; it also clamps, so a huge typed range cannot hang the page
const MIN_TIER = 11
const MAX_TIER = 25

const parseTiers = (text: string) => {
  const tiers = new Set<number>()
  for (const part of text.split(',')) {
    const [from, to] = part.split('-').map(p => Number(p.trim()))
    if (!from) continue
    for (let tier = Math.max(Math.ceil(from), MIN_TIER); tier <= Math.min(to || from, MAX_TIER); tier++) tiers.add(tier)
  }
  return tiers
}
const formatTiers = (tiers: Set<number>) => [...tiers].sort((a, b) => a - b).join(',')

const parsePayTable = (text: string) => {
  const table = new Map<number, string>()
  for (const part of text.split(',')) {
    const [room, count] = part.split(':')
    if (count !== undefined) table.set(Number(room), count.trim())
  }
  return table
}
const formatPayTable = (table: Map<number, string>) =>
  [...table].filter(([, count]) => count !== '0').sort((a, b) => a[0] - b[0]).map(([room, count]) => `${room}:${count}`).join(',')

/** So that two spellings of the same value ("11-13" and "11,12,13") don't count as a change. */
const canonical = (key: string, text: string) => {
  if (key === TIERS) return formatTiers(parseTiers(text))
  if (key === PAY_TABLE) return formatPayTable(parsePayTable(text))
  if (key === PERCENTS) return text.split(',').map(p => p.trim()).join(',')
  return text.trim()
}

/** "9:1,10:1,11:2" -> "rooms 9-10: 1, room 11: 2" */
const describePayTable = (text: string) => {
  const runs: { from: number, to: number, count: string }[] = []
  for (const [room, count] of [...parsePayTable(text)].sort((a, b) => a[0] - b[0])) {
    const last = runs[runs.length - 1]
    if (last && last.to === room - 1 && last.count === count) last.to = room
    else runs.push({ from: room, to: room, count })
  }
  return runs.map(r => `${r.from === r.to ? `room ${r.from}` : `rooms ${r.from}-${r.to}`}: ${r.count}`).join(', ')
}

const times = (n: number) => String(Math.round(n * 100) / 100)

const input = 'rounded-lg bg-neutral-900 border border-neutral-700 px-3 py-2 text-sm text-white disabled:opacity-60'
const chip = (on: boolean) =>
  `px-3 py-1.5 rounded-lg border text-sm disabled:opacity-60 ${on ? 'border-blue-500 bg-blue-600/20 text-blue-300' : 'border-neutral-700 text-neutral-400'}`

function Group({ title, children }: { title: string, children: ReactNode }) {
  return (
    <section className="mb-6">
      <h2 className="text-base font-bold text-white mb-2">{title}</h2>
      <div className="rounded-xl border border-neutral-800 divide-y divide-neutral-800">{children}</div>
    </section>
  )
}

interface RowProps {
  title: string
  help: string
  changed: boolean
  defaultText: string
  onDefault?: () => void
  example?: string
  warning?: string
  children: ReactNode
}

function Row({ title, help, changed, defaultText, onDefault, example, warning, children }: RowProps) {
  return (
    <div className="p-4">
      <h3 className="text-sm font-semibold text-white">
        {title}
        {changed && <span className="ml-2 text-xs font-normal text-blue-400">Not saved yet</span>}
        {warning && <span className="ml-2 text-xs font-normal text-amber-400">{warning}</span>}
      </h3>
      <p className="text-xs text-neutral-400 mt-1 mb-2 max-w-2xl">{help}</p>
      {children}
      {example && <p className="text-xs text-neutral-200 mt-2 rounded-lg bg-neutral-900 px-3 py-2">{example}</p>}
      <p className="text-xs text-neutral-500 mt-1">
        Default: {defaultText}
        {onDefault && <button type="button" className="ml-3 underline hover:text-white" onClick={onDefault}>Use default</button>}
      </p>
    </div>
  )
}

export default function TieredColosseum() {
  const [data, setData] = useState<Settings | null>(null)
  const [edits, setEdits] = useState<Record<string, string>>({})
  const [busy, setBusy] = useState(false)
  const [loadError, setLoadError] = useState('')
  const [toast, setToast] = useState<{ message: string, variant: AdminToastVariant } | null>(null)
  const dismissToast = useCallback(() => setToast(null), [])

  const load = useCallback(async () => {
    try {
      setData(await api.get<Settings>('/api/tiered-colosseum/settings'))
      setLoadError('')
    } catch (error) {
      setLoadError(error instanceof Error ? error.message : 'Could not load the settings.')
    }
  }, [])

  useEffect(() => { load() }, [load])

  const stored = (key: string) => data?.settings.find(s => s.key === key)
  const saved = (key: string) => toForm(key, stored(key)?.value ?? '')
  const fallback = (key: string) => toForm(key, stored(key)?.defaultValue ?? '')
  const value = (key: string) => edits[key] ?? saved(key)
  const same = (key: string, a: string, b: string) => canonical(key, a) === canonical(key, b)

  // nothing changes while a save is in flight: the response replaces the edits
  const set = (key: string, next: string) => {
    if (busy) return
    setEdits(current => {
      const copy = { ...current }
      if (same(key, next, saved(key))) delete copy[key]
      else copy[key] = next
      return copy
    })
  }

  const rowState = (key: string, defaultText = fallback(key) || '(none)') => ({
    changed: key in edits,
    defaultText,
    onDefault: data?.canEdit && !same(key, value(key), fallback(key)) ? () => set(key, fallback(key)) : undefined,
  })

  const changed = Object.keys(edits).length

  const save = async () => {
    // a blank percent box would shift every later percent down a place
    if (PERCENTS in edits && edits[PERCENTS].split(',').some(p => p.trim() === '')) {
      setToast({ message: 'Fill in every percent box, or remove the empty tier.', variant: 'error' })
      return
    }
    // the server's own message would talk about 0-1, not percent
    if (SHARE in edits) {
      const percent = toServer(SHARE, edits[SHARE])
      if (percent === '' || Number(percent) < 0 || Number(percent) > 1) {
        setToast({ message: 'The percent needed for room credit must be from 0 to 100.', variant: 'error' })
        return
      }
    }
    setBusy(true)
    try {
      const changes = Object.fromEntries(Object.entries(edits).map(([key, text]) => [key, toServer(key, text)]))
      setData(await api.post<Settings>('/api/tiered-colosseum/settings', { changes }))
      setEdits({})
      setToast({ message: 'Saved. Changes are live.', variant: 'success' })
    } catch (error) {
      setToast({ message: error instanceof Error ? error.message : 'Could not save.', variant: 'error' })
    } finally {
      setBusy(false)
    }
  }

  const header = (
    <PageHeader title="Tiered Colosseum" icon={Swords}>
      {data && !data.canEdit && <span className="text-xs text-amber-400">Read only: editing needs Admin access</span>}
      {changed > 0 && (
        <button type="button" className="text-xs text-neutral-400 hover:text-white" disabled={busy} onClick={() => setEdits({})}>
          Discard
        </button>
      )}
      {data?.canEdit && (
        <button
          type="button"
          disabled={busy || changed === 0}
          onClick={save}
          className="px-4 py-2 rounded-lg bg-blue-600 text-white text-sm font-bold disabled:opacity-40"
        >
          <Save className="w-4 h-4 inline mr-1 -mt-0.5" aria-hidden />
          Save changes{changed > 0 ? ` (${changed})` : ''}
        </button>
      )}
    </PageHeader>
  )

  if (!data) {
    return (
      <div className="p-4 md:p-8 max-w-4xl">
        {header}
        {loadError
          ? <p className="text-sm text-red-400">{loadError}</p>
          : <p className="text-sm text-neutral-500">Loading...</p>}
      </div>
    )
  }

  const locked = !data.canEdit || busy
  const { firstRoom, lastRoom } = data
  const middleRoom = Math.round((firstRoom + lastRoom) / 2)
  const between = (end: number) => 1 + (end - 1) * (middleRoom - firstRoom) / (lastRoom - firstRoom)

  const enabled = value(ENABLED) === 'true'
  const tiers = parseTiers(value(TIERS))
  const allTiers = Array.from({ length: data.maxTier - data.minTier + 1 }, (_, i) => data.minTier + i)

  const damage = Number(value(DAMAGE))
  const damageRamp = Number(value(DAMAGE_RAMP))
  const healthRamp = Number(value(HEALTH_RAMP))
  const share = Number(value(SHARE))

  const reward = value(REWARD)
  const rewardChoice = reward === QB_STIPEND || reward === PRESTIGE_COINS ? reward : 'other'

  const payTable = parsePayTable(value(PAY_TABLE))
  const rooms = Array.from({ length: lastRoom - firstRoom + 1 }, (_, i) => firstRoom + i)
  const pays = (room: number) => payTable.get(room) || '0'
  const setPay = (room: number, count: string) => {
    const next = new Map(payTable)
    next.set(room, count === '' ? '0' : count)
    set(PAY_TABLE, formatPayTable(next))
  }
  const payExample = [firstRoom + 2, middleRoom, lastRoom].map(room => `up to room ${room} pays ${pays(room)}`).join(', ')

  const percents = value(PERCENTS).split(',').map(p => p.trim())
  const setPercents = (next: string[]) => set(PERCENTS, next.join(','))

  const charges = Number(value(CHARGES))
  const refill = Number(value(REFILL))

  const number = (key: string, label: string, width = 'w-28') => (
    <input
      aria-label={label}
      className={`${input} ${width}`}
      inputMode="decimal"
      value={value(key)}
      disabled={locked}
      onChange={e => set(key, e.target.value)}
    />
  )

  // the portal's content area does not scroll, so the page has to
  return (
    <div className="h-full min-h-0 overflow-y-auto custom-scrollbar">
      <div className="p-4 md:p-8 max-w-4xl">
        {header}

        <p className="text-sm text-neutral-300 rounded-xl bg-neutral-900 px-4 py-3 mb-6">
          A Colosseum copy exists for each open tier. Players enter through that tier's portal and clear rooms {firstRoom} to {lastRoom} in
          order, within {data.runMinutes} minutes. Then they talk to the Arena Arbitrator to claim a reward. Runs are unlimited; reward
          claims are not.
        </p>

        <Group title="Who can play">
          <Row
            title="Colosseum is open"
            help="Master switch. Off stops entry to every tier copy. The original Colosseum is never affected."
            {...rowState(ENABLED, fallback(ENABLED) === 'true' ? 'On' : 'Off')}
          >
            <button type="button" aria-pressed={enabled} disabled={locked} className={chip(enabled)} onClick={() => set(ENABLED, String(!enabled))}>
              {enabled ? 'On' : 'Off'}
            </button>
          </Row>
          <Row
            title="Which tiers are open"
            help="Click a tier to open or close its copy. A tier also needs its Zone Control zone and entry portal set up first."
            {...rowState(TIERS)}
          >
            <div className="flex flex-wrap gap-1.5">
              {allTiers.map(tier => (
                <button
                  key={tier}
                  type="button"
                  aria-pressed={tiers.has(tier)}
                  disabled={locked}
                  className={chip(tiers.has(tier))}
                  onClick={() => {
                    const next = new Set(tiers)
                    if (!next.delete(tier)) next.add(tier)
                    set(TIERS, formatTiers(next))
                  }}
                >
                  T{tier}
                </button>
              ))}
            </div>
          </Row>
        </Group>

        <Group title="How hard it is">
          <Row
            title={`Monster damage in the first room (room ${firstRoom})`}
            help="Times the normal damage of monsters at the same tier. 1 means no harder than outside. 0.1 to 10."
            {...rowState(DAMAGE)}
          >
            {number(DAMAGE, 'Monster damage multiplier')} <span className="text-xs text-neutral-500">times normal</span>
          </Row>
          <Row
            title="Damage growth by the last room"
            help={`Damage climbs evenly from room ${firstRoom} to room ${lastRoom}. 2 means room ${lastRoom} hits twice as hard as room ${firstRoom}. 1 turns growth off.`}
            example={damage > 0 && damageRamp > 0
              ? `Result: room ${firstRoom} hits ${times(damage)}x normal, room ${middleRoom} hits ${times(damage * between(damageRamp))}x, room ${lastRoom} hits ${times(damage * damageRamp)}x.`
              : undefined}
            {...rowState(DAMAGE_RAMP)}
          >
            {number(DAMAGE_RAMP, 'Damage growth')}
          </Row>
          <Row
            title="Monster health growth by the last room"
            help="Same idea, for health. Applies to monsters that spawn after you save."
            example={healthRamp > 0
              ? `Result: room ${middleRoom} monsters have ${times(between(healthRamp))}x the health of room ${firstRoom}, room ${lastRoom} has ${times(healthRamp)}x.`
              : undefined}
            {...rowState(HEALTH_RAMP)}
          >
            {number(HEALTH_RAMP, 'Health growth')}
          </Row>
          <Row
            title="How much a player must help to get credit for a room"
            help="Percent of the room's kills a player must have had a part in: damaging a monster (their pet counts), or healing another player. Stops people standing around for rewards."
            example={share > 0 && share <= 100
              ? `Example: in a room with 20 monsters, a player needs to help with ${Math.ceil(20 * share / 100 - 1e-9)}.`
              : value(SHARE) === '0' ? 'Result: just being in the room is enough.' : undefined}
            {...rowState(SHARE, `${fallback(SHARE)} percent`)}
          >
            {number(SHARE, 'Percent of kills needed')} <span className="text-xs text-neutral-500">percent</span>
          </Row>
        </Group>

        <Group title="Rewards">
          <Row
            title="What players get"
            help="The item the Arena Arbitrator hands out."
            {...rowState(REWARD, fallback(REWARD) === QB_STIPEND ? 'QB Stipend' : fallback(REWARD))}
          >
            <div className="flex flex-wrap gap-2">
              <select
                aria-label="Reward"
                className={input}
                value={rewardChoice}
                disabled={locked}
                onChange={e => set(REWARD, e.target.value === 'other' ? '' : e.target.value)}
              >
                <option value={QB_STIPEND}>QB Stipend</option>
                <option value={PRESTIGE_COINS}>Prestige Coins (more on higher tiers)</option>
                <option value="other">Another item (enter its ID)</option>
              </select>
              {rewardChoice === 'other' && number(REWARD, 'Item ID (wcid)', 'w-40')}
            </div>
          </Row>
          <Row
            title="How many, based on the last room cleared"
            help={`One claim pays only the number under the furthest room reached; rooms are not added together. 0 pays nothing.${reward === PRESTIGE_COINS ? ' These are T11 coin amounts; higher tiers pay more.' : ''}`}
            example={`Example: ${payExample}.`}
            {...rowState(PAY_TABLE, describePayTable(fallback(PAY_TABLE)))}
          >
            <div className="flex flex-wrap gap-1.5">
              {rooms.map(room => (
                <label key={room} className="flex flex-col items-center gap-1 text-xs text-neutral-500">
                  Room {room}
                  <input
                    className={`${input} w-14 px-1 text-center`}
                    inputMode="numeric"
                    value={pays(room)}
                    disabled={locked}
                    onFocus={e => e.target.select()}
                    onChange={e => setPay(room, e.target.value.replace(/\D/g, '').replace(/^0+(?=\d)/, ''))}
                  />
                </label>
              ))}
            </div>
          </Row>
          <Row
            title="Players above the Colosseum's tier"
            warning={same(PERCENTS, value(PERCENTS), fallback(PERCENTS)) ? undefined : `Not the launch value (${fallback(PERCENTS)})`}
            help="Percent of the reward a stronger player gets for running a lower copy. Tiers not listed get nothing. Amounts round down, so with a reward of 1, anything under 100 pays nothing. A stronger helper in the group can also lower everyone's share."
            {...rowState(PERCENTS)}
          >
            <div className="flex flex-wrap items-end gap-1.5">
              {percents.map((percent, i) => (
                <label key={i} className="flex flex-col items-center gap-1 text-xs text-neutral-500">
                  {i === 0 ? 'Own tier' : `${i} above`}
                  <input
                    className={`${input} w-16 px-1 text-center`}
                    inputMode="numeric"
                    value={percent}
                    disabled={locked}
                    onChange={e => setPercents(percents.map((p, j) => j === i ? e.target.value.replace(/\D/g, '') : p))}
                  />
                </label>
              ))}
              {!locked && percents.length < allTiers.length && (
                <button type="button" className={chip(false)} onClick={() => setPercents([...percents, '0'])}>Add tier</button>
              )}
              {!locked && percents.length > 1 && (
                <button type="button" className={chip(false)} onClick={() => setPercents(percents.slice(0, -1))}>Remove last</button>
              )}
            </div>
          </Row>
          <Row
            title="Most reward claims an account can hold"
            help="Shared by all characters on the account and all tiers. One claim uses one. 1 to 20."
            {...rowState(CHARGES)}
          >
            {number(CHARGES, 'Reward claims per account')}
          </Row>
          <Row
            title="Hours to get one claim back"
            help="Claims return one at a time."
            example={charges > 0 && refill > 0
              ? `Example: after using all ${times(charges)}, an account waits ${times(refill)} hours for the next one, and ${times(charges * refill)} hours to refill completely.`
              : undefined}
            {...rowState(REFILL)}
          >
            {number(REFILL, 'Hours per claim')}
          </Row>
        </Group>

        {toast && <AdminToast message={toast.message} variant={toast.variant} onDismiss={dismissToast} />}
      </div>
    </div>
  )
}
