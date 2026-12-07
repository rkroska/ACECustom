import { useCallback, useEffect, useRef, useState } from 'react'
import { Download, RefreshCw } from 'lucide-react'
import { api } from '../services/api'

// The downloadable connection check inside the "What's going on" card: get a one-time link, and show the report the
// program sent back (only when the player chose to send it).

interface CheckStatus {
  available: boolean
  sha256: string | null
  report: { utc: string; text: string } | null
}

const SOURCE_URL = 'https://github.com/Schneebs/LeaftideConnectionCheck'

export default function ConnectionCheckPanel() {
  const [status, setStatus] = useState<CheckStatus | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [loadFailed, setLoadFailed] = useState(false)
  const alive = useRef(true)
  // each status request gets a number; a slower earlier one that finishes late is ignored
  const requestId = useRef(0)

  const load = useCallback(() => {
    const id = ++requestId.current
    const current = () => alive.current && id === requestId.current
    setLoadFailed(false)
    api.get<CheckStatus>('/api/connectioncheck/status')
      .then(res => { if (current() && res) setStatus(res) })
      // keep what we already have: a passing network error must not take the buttons or the report away
      .catch(() => { if (current()) setLoadFailed(true) })
  }, [])

  useEffect(() => {
    alive.current = true
    load()
    return () => { alive.current = false }
  }, [load])

  const download = () => {
    setBusy(true)
    setError(null)
    api.post<{ download: string }>('/api/connectioncheck/link')
      .then(res => { if (alive.current && res?.download) window.location.assign(res.download) })
      .catch(err => { if (alive.current) setError(err instanceof Error ? err.message : 'Could not start the download.') })
      .finally(() => { if (alive.current) setBusy(false) })
  }

  const source = (
    <a href={SOURCE_URL} target="_blank" rel="noopener noreferrer" className="text-sky-400 hover:text-sky-300 underline">
      see its source code
    </a>
  )

  if (!status && loadFailed) {
    return (
      <p className="text-xs text-neutral-500 border-t border-neutral-800 pt-3">
        Could not load the connection check.{' '}
        <button onClick={load} className="text-sky-400 hover:text-sky-300 underline">Try again</button>
      </p>
    )
  }

  // not known yet: say so, rather than claiming it isn't released
  if (!status) {
    return <p className="text-xs text-neutral-500 border-t border-neutral-800 pt-3">Loading the connection check...</p>
  }

  if (!status.available && !status.report) {
    return (
      <p className="text-xs text-neutral-500 border-t border-neutral-800 pt-3">
        Our downloadable connection check (coming soon) is open source: {source}.
      </p>
    )
  }

  return (
    <div className="border-t border-neutral-800 pt-3 space-y-2">
      <div className="text-sm font-semibold text-neutral-200">Check from your computer</div>
      <p className="text-sm text-neutral-400">
        A small program that checks what the website can't: whether the server's answers reach your computer, VPN, Wi-Fi
        and frozen game windows. It shows you the report and sends it here only if you say yes, then deletes itself.
      </p>
      <div className="flex flex-wrap gap-2">
        {status.available && (
          <button
            onClick={download}
            disabled={busy}
            className="inline-flex items-center gap-1.5 text-xs font-semibold px-3 py-1.5 rounded-lg bg-sky-600 hover:bg-sky-500 text-white disabled:opacity-50"
          >
            <Download className="w-3.5 h-3.5" />
            Download connection check
          </button>
        )}
        <button
          onClick={load}
          className="inline-flex items-center gap-1.5 text-xs font-semibold px-3 py-1.5 rounded-lg border border-neutral-800 text-neutral-300 hover:text-white hover:border-neutral-600"
        >
          <RefreshCw className="w-3.5 h-3.5" />
          Show my report
        </button>
      </div>
      {error && <p className="text-sm text-red-400">{error}</p>}
      {loadFailed && <p className="text-sm text-red-400">Could not refresh. Try again in a moment.</p>}
      {status.report && (
        <div>
          <div className="text-xs text-neutral-500">
            Your report, sent {new Date(status.report.utc).toLocaleString()}. Only you can see it here; copy it to staff if you want help.
          </div>
          <pre className="mt-1 text-xs text-neutral-300 bg-neutral-900/60 border border-neutral-800 rounded-lg p-3 whitespace-pre-wrap break-words">{status.report.text}</pre>
        </div>
      )}
      <p className="text-xs text-neutral-500">
        Open source: {source}.
        {status.sha256 && <span className="block break-all">SHA-256: {status.sha256}</span>}
      </p>
    </div>
  )
}
