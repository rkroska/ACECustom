import { X } from 'lucide-react'
import { MoveResult } from '../../services/storageMoves'

export interface StorageNews {
  text: string
  /** A move; without one it is only the text. */
  result?: MoveResult
  undo: boolean
}

const MOST_REASONS = 4

/** What a change did. A move: how many went, what stayed and why, and the way back. It stays until it is closed or the next move. */
export default function StorageResult({ news, onUndo, onClose }: { news: StorageNews; onUndo: () => void; onClose: () => void }) {
  const { stayed = [], stopped } = news.result ?? {}
  return (
    <div role="status" className="fixed bottom-6 left-1/2 -translate-x-1/2 z-50 w-[min(34rem,calc(100vw-2rem))] px-4 py-3 rounded-xl border border-neutral-700 bg-neutral-900 shadow-2xl text-[13px]">
      <div className="flex items-center gap-3">
        <p className="flex-1 min-w-0 font-semibold text-white">{news.text}</p>
        {news.undo && <button type="button" onClick={onUndo} className="shrink-0 px-3 py-1 rounded-lg border border-neutral-600 font-bold text-white hover:bg-neutral-800">Undo</button>}
        <button type="button" onClick={onClose} aria-label="Close" className="shrink-0 p-1 text-neutral-400 hover:text-white"><X className="w-4 h-4" /></button>
      </div>
      {stopped && <p className="mt-1 text-red-400">{stopped}</p>}
      {stayed.length > 0 && (
        <div className="mt-1 text-amber-400">
          <p>{stayed.length.toLocaleString()} stayed:</p>
          {stayed.slice(0, MOST_REASONS).map((s, n) => <p key={n} className="break-words">{s.why.includes(s.name) ? s.why : `${s.name}: ${s.why}`}</p>)}
          {stayed.length > MOST_REASONS && <p>and {(stayed.length - MOST_REASONS).toLocaleString()} more.</p>}
        </div>
      )}
    </div>
  )
}
