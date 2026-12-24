import { FormEvent, useEffect, useState } from 'react'
import { ChevronLeft, ChevronRight, Search } from 'lucide-react'
import { api } from '../../services/api'
import { StorageBox, StorageIcons } from '../../types'
import Modal from '../common/Modal'

interface StoragePicturePickerProps {
  box: StorageBox | null
  onClose: () => void
  /** Sets the picture (null = the Storage Pack's own again); an error's text, or null when it is done. */
  onPick: (box: StorageBox, icon: number | null) => Promise<string | null>
}

const errorText = (err: unknown) => err instanceof Error ? err.message : 'Something went wrong. Try again.'

/** Every picture a strongbox can have (owner 12-15), the Storage Packs' first, found by the names of the items that wear them. */
export default function StoragePicturePicker({ box, onClose, onPick }: StoragePicturePickerProps) {
  const [typed, setTyped] = useState('')
  const [words, setWords] = useState('')
  const [page, setPage] = useState(1)
  const [icons, setIcons] = useState<StorageIcons | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {   // a new strongbox starts at the first page of everything
    setTyped(''); setWords(''); setPage(1); setError(null)
  }, [box?.id])

  const boxId = box?.id
  const [tries, setTries] = useState(0)   // Find always reads again, also after a failed read of the same words
  useEffect(() => {
    if (boxId === undefined) return
    const controller = new AbortController()
    setIcons(null)
    setError(null)
    api.get<StorageIcons>(`/api/storage/icons?q=${encodeURIComponent(words)}&page=${page}`, { signal: controller.signal })
      .then(answer => { if (!controller.signal.aborted) setIcons(answer) })
      .catch(err => { if (!controller.signal.aborted) setError(errorText(err)) })
    return () => controller.abort()
  }, [boxId, words, page, tries])

  const find = (e: FormEvent) => {
    e.preventDefault()
    setWords(typed.trim())
    setPage(1)
    setTries(n => n + 1)
  }
  const pick = async (icon: number | null) => {
    if (!box || busy) return
    setBusy(true)
    setError(null)
    const why = await onPick(box, icon).catch(errorText)
    setBusy(false)
    if (why) setError(why)
    else onClose()
  }

  return (
    <Modal isOpen={box !== null} onClose={() => { if (!busy) onClose() }} title={box ? `A picture for ${box.name}` : ''} maxWidth="2xl">
      <form onSubmit={find} className="flex gap-2 mb-3">
        <div className="relative flex-1">
          <Search className="absolute left-2.5 top-1/2 -translate-y-1/2 w-4 h-4 text-neutral-500" />
          <input value={typed} onChange={e => setTyped(e.target.value)} maxLength={60} placeholder="Find by an item's name - bow, gem, chest..." aria-label="Find a picture by an item's name"
            className="w-full pl-8 pr-3 py-2 rounded-lg bg-neutral-950 border border-neutral-700 text-[13px] text-white placeholder-neutral-500 focus:outline-none focus:border-blue-600" />
        </div>
        <button type="submit" className="px-3 py-2 rounded-lg bg-blue-600 hover:bg-blue-500 text-[13px] font-semibold text-white">Find</button>
        <button type="button" onClick={() => pick(null)} disabled={busy} title="Back to its Storage Pack's own picture" className="px-3 py-2 rounded-lg border border-neutral-700 text-[13px] text-neutral-300 hover:text-white disabled:opacity-50">Reset</button>
      </form>
      {error && <p className="mb-2 text-[13px] text-amber-400">{error}</p>}
      <div className="h-[360px] overflow-y-auto rounded-lg border border-neutral-800 bg-neutral-950/60 p-2">
        {!icons && !error && <p className="p-8 text-center text-[13px] text-neutral-400">Loading the pictures...</p>}
        {icons?.total === 0 && <p className="p-8 text-center text-[13px] text-neutral-400">No item with that name has a picture.</p>}
        <div className="grid grid-cols-[repeat(auto-fill,minmax(44px,1fr))] gap-1">
          {icons?.icons.map(i => (
            <button key={i.icon} type="button" onClick={() => pick(i.icon)} disabled={busy} title={i.name || `Picture ${i.icon}`} aria-label={i.name || `Picture ${i.icon}`}
              className={`grid place-items-center h-11 rounded-md border hover:border-blue-500 hover:bg-blue-600/15 disabled:opacity-50 ${i.icon === box?.iconId && !box?.iconOverlayId && !box?.iconUnderlayId ? 'border-blue-600 bg-blue-600/15' : 'border-transparent'}`}>
              <img src={`/api/icon/${i.icon}`} alt="" className="w-8 h-8 object-contain" loading="lazy" />
            </button>
          ))}
        </div>
      </div>
      {icons && icons.pages > 1 && (
        <div className="flex items-center justify-between mt-2 text-[12px] text-neutral-400">
          <span>{icons.total.toLocaleString()} pictures</span>
          <span className="flex items-center gap-1">
            <button type="button" onClick={() => setPage(p => Math.max(1, p - 1))} disabled={icons.page <= 1} aria-label="Previous page" className="p-1.5 rounded-md hover:text-white disabled:opacity-30"><ChevronLeft className="w-4 h-4" /></button>
            Page {icons.page} of {icons.pages}
            <button type="button" onClick={() => setPage(p => Math.min(icons.pages, p + 1))} disabled={icons.page >= icons.pages} aria-label="Next page" className="p-1.5 rounded-md hover:text-white disabled:opacity-30"><ChevronRight className="w-4 h-4" /></button>
          </span>
        </div>
      )}
    </Modal>
  )
}
