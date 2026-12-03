import { useEffect, useRef, useState } from 'react'
import { Sparkles, Target } from 'lucide-react'
import PageHeader from './common/PageHeader'

interface PublicBonus { name: string; kind: string; endUtc: string; rewards: { label: string; mult: number; isFlag: boolean }[] }
interface PublicGoal { name: string; description?: string | null; howTo?: string | null; state: string; progress: number; target: number; activeUntilUtc?: string | null; reward?: string | null }
interface PublicData { bonuses: PublicBonus[]; goals: PublicGoal[] }

const left = (s: string, now: number) => {
  const ms = new Date(s).getTime() - now
  if (ms <= 0) return 'ending now'
  const h = Math.floor(ms / 3600000), m = Math.floor((ms % 3600000) / 60000)
  return h >= 24 ? `${Math.floor(h / 24)}d ${h % 24}h left` : `${h}h ${m}m left`
}

/** Public page (#/active-bonuses): bonuses running now and community goals. Data from /api/bonuses/public (no login). */
export default function BonusesPublic() {
  const [data, setData] = useState<PublicData | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [now, setNow] = useState(Date.now())
  const seq = useRef(0)

  useEffect(() => {
    // only the newest request may update the page: a slow older poll that finishes later is ignored
    const load = () => {
      const mine = ++seq.current
      fetch('/api/bonuses/public')
        .then(r => (r.ok ? r.json() : Promise.reject(new Error(`HTTP ${r.status}`))))
        .then(d => { if (mine === seq.current) { setData(d); setError(null) } })
        .catch(e => { if (mine === seq.current) setError(e instanceof Error ? e.message : 'Failed to load.') })
    }
    load()
    const t = setInterval(load, 60000)
    const c = setInterval(() => setNow(Date.now()), 10000)
    return () => { clearInterval(t); clearInterval(c) }
  }, [])

  // a bonus that ended since the last poll leaves the list at once
  const bonuses = data ? data.bonuses.filter(b => new Date(b.endUtc).getTime() > now) : []

  const card = 'bg-neutral-900/40 border border-neutral-800/60 rounded-2xl p-5'
  return (
    <div className="flex flex-col h-full bg-neutral-950 p-8 overflow-y-auto custom-scrollbar">
      <PageHeader title="Active Bonuses" icon={Sparkles} />
      {error && <div className="text-red-400 text-sm mb-4">Could not load bonuses ({error}).</div>}
      {!data && !error && <div className="text-neutral-500 text-sm">Loading...</div>}
      {data && (
        <div className="flex flex-col gap-4 max-w-4xl">
          {bonuses.length === 0 && <div className={`${card} text-neutral-400 text-sm`}>No bonuses are running right now. Bonus weeks start without warning - check back, or type /bonuses in game.</div>}
          {bonuses.map((b, i) => (
            <div key={i} className={`${card} border-blue-500/30`}>
              <div className="flex items-center gap-3 mb-3">
                <span className="text-lg font-bold text-white">{b.name}</span>
                <span className="text-xs text-blue-300 ml-auto">{left(b.endUtc, now)}</span>
              </div>
              <ul className="text-sm text-neutral-300 flex flex-col gap-1">
                {b.rewards.map((r, j) => (
                  <li key={j}><span className="font-bold text-blue-300 mr-2">{r.isFlag ? 'ON' : `x${Number(r.mult.toFixed(2))}`}</span>{r.label}</li>
                ))}
              </ul>
            </div>
          ))}
          {data.goals.length > 0 && <div className="text-[10px] font-bold uppercase tracking-widest text-neutral-500 mt-4">Community goals</div>}
          {data.goals.map((g, i) => (
            <div key={i} className={card}>
              <div className="flex items-center gap-3">
                <Target className="w-4 h-4 text-amber-300" />
                <span className="font-bold text-white">{g.name}</span>
                <span className="text-xs text-neutral-400 ml-auto">
                  {g.state === 'active' && g.activeUntilUtc ? `Reached! Bonus ${left(g.activeUntilUtc, now)}` : g.state === 'waiting' ? 'Reached! Bonus starting soon' : `${g.progress.toLocaleString()} / ${g.target.toLocaleString()}`}
                </span>
              </div>
              {g.description && <div className="text-sm text-neutral-300 mt-2">{g.description}</div>}
              {g.howTo && g.state !== 'waiting' && g.state !== 'active' && <div className="text-xs text-neutral-500 mt-1">How to help: {g.howTo}</div>}
              {g.reward && <div className="text-xs text-amber-200/80 mt-1">Unlocks: {g.reward}</div>}
              <div className="w-full h-2 bg-neutral-800 rounded-full mt-3 overflow-hidden">
                <div className="h-full bg-amber-400" style={{ width: `${Math.min(100, (g.progress / Math.max(1, g.target)) * 100)}%` }} />
              </div>
            </div>
          ))}
        </div>
      )}
    </div>
  )
}
