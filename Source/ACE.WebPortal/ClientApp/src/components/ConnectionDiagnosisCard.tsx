import { useCallback, useEffect, useRef, useState } from 'react'
import { Stethoscope, Loader, RefreshCw, CheckCircle2, AlertTriangle, Activity } from 'lucide-react'
import { api } from '../services/api'

// The "What's going on" card at the top of Connection History. The server does the diagnosis (ConnectionDiagnosis.cs:
// a cause is named only when its evidence clearly matches, with the evidence shown); this card shows it, plus a small
// browser check that game-style (UDP) traffic gets out of the player's network. Nothing here changes anything.

interface Finding {
  code: string
  title: string
  explanation: string
  side: 'connection' | 'game' | 'account' | 'server' | 'unknown'
  steps: string[]
  evidence: string[]
  lastSeen: string | null
  stillHappening: boolean
}

interface DiagnosisResponse {
  enabled: boolean
  hours?: number
  yourIp?: string | null
  gameIps?: string[]
  status: string[]
  problemCount?: number
  findings: Finding[]
  stun: { enabled: boolean; host: string; port: number }
}

type UdpResult = { state: 'ok'; publicIp: string | null } | { state: 'noanswer' } | { state: 'inconclusive' } | { state: 'unsupported' }

const SIDE_STYLE: Record<Finding['side'], string> = {
  connection: 'border-amber-500/30 bg-amber-500/5',
  game: 'border-sky-500/30 bg-sky-500/5',
  account: 'border-violet-500/30 bg-violet-500/5',
  server: 'border-red-500/30 bg-red-500/5',
  unknown: 'border-neutral-700 bg-neutral-900/40',
}

const SIDE_LABEL: Record<Finding['side'], string> = {
  connection: 'Your connection',
  game: 'Your game',
  account: 'Your account',
  server: 'Server',
  unknown: 'Not sure yet',
}

// One STUN request to our own server through the browser's WebRTC stack: a reply ("server reflexive" candidate) means
// UDP gets out and back. Silence is NOT proof of a block: privacy add-ons and some VPNs turn this off in the browser only.
function udpCheck(host: string, port: number, timeoutMs = 6000): Promise<UdpResult> {
  if (typeof RTCPeerConnection === 'undefined') return Promise.resolve({ state: 'unsupported' })
  return new Promise(resolve => {
    let settled = false
    let pc: RTCPeerConnection
    try {
      // an IPv6 address needs brackets in a stun: address
      const stunHost = host.includes(':') && !host.startsWith('[') ? `[${host}]` : host
      pc = new RTCPeerConnection({ iceServers: [{ urls: `stun:${stunHost}:${port}` }] })
    } catch {
      resolve({ state: 'unsupported' })
      return
    }
    const finish = (r: UdpResult) => {
      if (settled) return
      settled = true
      clearTimeout(timer)
      try { pc.close() } catch { /* already closed */ }
      resolve(r)
    }
    const timer = setTimeout(() => finish({ state: 'noanswer' }), timeoutMs)
    pc.onicecandidate = e => {
      const c = e.candidate
      if (c && c.type === 'srflx') finish({ state: 'ok', publicIp: c.address ?? null })
      // gathering finished without a reflexive address: a browser leaves it out when it equals the computer's own (public)
      // address, so this does not prove the reply never came. Only the timeout means no answer.
      else if (!c) finish({ state: 'inconclusive' })
    }
    pc.createDataChannel('check')
    pc.createOffer().then(o => pc.setLocalDescription(o)).catch(() => finish({ state: 'unsupported' }))
  })
}

const isIpv4 = (ip: string | null | undefined) => !!ip && /^\d{1,3}(\.\d{1,3}){3}$/.test(ip)

export default function ConnectionDiagnosisCard() {
  const [data, setData] = useState<DiagnosisResponse | null>(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [udp, setUdp] = useState<UdpResult | 'running' | null>(null)
  // each check gets a number; a slower earlier check that finishes late is ignored
  const checkId = useRef(0)

  const load = useCallback(() => {
    const id = ++checkId.current
    const stale = () => id !== checkId.current
    setLoading(true)
    setError(null)
    setUdp(null)
    api.get<DiagnosisResponse>('/api/connectionhistory/diagnosis')
      .then(res => {
        if (stale() || !res) return
        setData(res)
        if (res.stun?.enabled && res.stun.host && res.stun.port) {
          setUdp('running')
          udpCheck(res.stun.host, res.stun.port).then(r => { if (!stale()) setUdp(r) })
        }
      })
      .catch(err => {
        if (stale()) return
        // never show an older result next to the error as if it were current
        setData(null)
        setError(err instanceof Error ? err.message : 'Could not check your connection.')
      })
      .finally(() => { if (!stale()) setLoading(false) })
  }, [])

  // leaving the page invalidates whatever check is still running
  useEffect(() => {
    load()
    return () => { checkId.current++ }
  }, [load])

  if (data && !data.enabled) return null

  const hours = data?.hours ?? 3
  const findings = data?.findings ?? []

  return (
    <section className="rounded-2xl border border-sky-500/20 bg-neutral-950/60 p-4 sm:p-5 space-y-4">
      <div className="flex items-center justify-between gap-3">
        <h2 className="text-lg font-bold text-white flex items-center gap-2">
          <Stethoscope className="w-5 h-5 text-sky-400" />
          What's going on
        </h2>
        <button
          onClick={() => load()}
          disabled={loading}
          className="inline-flex items-center gap-1.5 text-xs font-semibold px-3 py-1.5 rounded-lg border border-neutral-800 text-neutral-300 hover:text-white hover:border-neutral-600 disabled:opacity-50"
        >
          <RefreshCw className={`w-3.5 h-3.5 ${loading ? 'animate-spin' : ''}`} />
          Check again
        </button>
      </div>

      {loading && !data && (
        <div className="flex items-center gap-2 text-sm text-neutral-400">
          <Loader className="w-4 h-4 animate-spin text-sky-400" />
          Checking your connection...
        </div>
      )}

      {error && (
        <div className="flex items-center gap-2 text-sm text-red-400">
          <AlertTriangle className="w-4 h-4 flex-shrink-0" />
          {error}
        </div>
      )}

      {data && (
        <>
          {data.status.length > 0 && (
            <ul className="space-y-1 text-sm text-neutral-300">
              {data.status.map((s, i) => <li key={i}>{s}</li>)}
            </ul>
          )}

          {findings.length === 0 ? (
            <div className="flex items-center gap-2 text-sm text-emerald-300">
              <CheckCircle2 className="w-4 h-4" />
              {(data.problemCount ?? 0) > 0
                ? `${data.problemCount} connection problem${data.problemCount === 1 ? '' : 's'} in the last ${hours} hours, not enough to show a pattern. One-off drops are normal; each one is explained in the list below.`
                : `No connection problems in the last ${hours} hours.`}
            </div>
          ) : (
            <div className="space-y-3">
              {findings.map(f => (
                <div key={f.code} className={`rounded-xl border p-4 ${SIDE_STYLE[f.side] ?? SIDE_STYLE.unknown}`}>
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="text-[11px] font-semibold uppercase tracking-wider text-neutral-400">{SIDE_LABEL[f.side] ?? SIDE_LABEL.unknown}</span>
                    {f.stillHappening && (
                      <span className="text-[11px] font-semibold uppercase tracking-wider px-2 py-0.5 rounded-full bg-amber-500/15 text-amber-300">Still happening</span>
                    )}
                  </div>
                  <h3 className="text-base font-semibold text-neutral-100 mt-1">{f.title}</h3>
                  <p className="text-sm text-neutral-300 mt-1">{f.explanation}</p>
                  {f.steps.length > 0 && (
                    <div className="mt-3">
                      <div className="text-xs font-semibold uppercase tracking-wider text-emerald-300/90">What to try</div>
                      <ol className="list-decimal list-inside text-sm text-neutral-200 mt-1 space-y-0.5">
                        {f.steps.map((s, i) => <li key={i}>{s}</li>)}
                      </ol>
                    </div>
                  )}
                  {f.evidence.length > 0 && (
                    <div className="mt-3">
                      <div className="text-xs font-semibold uppercase tracking-wider text-neutral-500">Why we think so</div>
                      <ul className="list-disc list-inside text-xs text-neutral-400 mt-1 space-y-0.5">
                        {f.evidence.map((s, i) => <li key={i}>{s}</li>)}
                      </ul>
                    </div>
                  )}
                </div>
              ))}
            </div>
          )}

          {udp && (
            <div className="flex items-start gap-2 text-sm border-t border-neutral-800 pt-3">
              <Activity className="w-4 h-4 mt-0.5 flex-shrink-0 text-sky-400" />
              <div className="text-neutral-300">
                <span className="font-semibold text-neutral-200">Network test: </span>
                {udp === 'running' && 'checking that game-style traffic gets out of your network...'}
                {udp !== 'running' && udp.state === 'ok' && (
                  <>
                    game-style traffic gets out of your network and back.
                    {isIpv4(udp.publicIp) && (data.gameIps?.length ?? 0) > 0 && !data.gameIps!.includes(udp.publicIp!) && (
                      <span className="block text-neutral-400 mt-1">
                        Your browser reached us from {udp.publicIp}, but your game connects from {data.gameIps!.join(', ')}. If a VPN or proxy is on for only one of them, that can explain why they behave differently.
                      </span>
                    )}
                  </>
                )}
                {udp !== 'running' && udp.state === 'noanswer' && (
                  <>
                    no answer. That can mean your network blocks game-style traffic, or only that your browser blocks this kind of test (some privacy add-ons and VPNs do), or that our test server was too busy to answer. If your game connects at least sometimes, it is probably just the browser.
                  </>
                )}
                {udp !== 'running' && udp.state === 'inconclusive' && 'no clear result. Your browser finished the test without saying whether the reply came back, so this says nothing either way.'}
                {udp !== 'running' && udp.state === 'unsupported' && 'your browser cannot run this test.'}
              </div>
            </div>
          )}
        </>
      )}

      <p className="text-xs text-neutral-500 border-t border-neutral-800 pt-3">
        Our downloadable connection check (coming soon) is open source:{' '}
        <a
          href="https://github.com/Schneebs/LeaftideConnectionCheck"
          target="_blank"
          rel="noopener noreferrer"
          className="text-sky-400 hover:text-sky-300 underline"
        >
          see its source code
        </a>
        .
      </p>
    </section>
  )
}
