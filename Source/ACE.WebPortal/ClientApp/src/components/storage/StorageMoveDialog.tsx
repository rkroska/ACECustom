import { useState } from 'react'
import { Package } from 'lucide-react'
import { StorageOverview } from '../../types'
import { PickedItem, Place } from '../../services/storageMoves'
import { getIconUrl } from '../../utils/icon'
import Modal from '../common/Modal'

interface StorageMoveDialogProps {
  open: boolean
  items: PickedItem[]
  overview: StorageOverview
  onPick: (to: Place) => void
  onClose: () => void
}

/** "Move to...": every place, with how much room it has. One that cannot take any of the items says why. */
export default function StorageMoveDialog({ open, items, overview, onPick, onClose }: StorageMoveDialogProps) {
  const [words, setWords] = useState('')
  const owner = (at: Place) => at.startsWith('c') ? Number(at.slice(1)) : overview.boxes.find(b => `b${b.id}` === at)?.ownerGuid ?? 0
  const places = [
    ...overview.boxes.map(b => {
      const at: Place = `b${b.id}`
      const go = items.filter(i => i.at !== at)   // what moveItems sends: the ones already here stay out of it
      const why = go.length === 0 ? 'here now' : b.count >= b.maxItems ? 'full'
        : go.every(i => i.attuned && !(b.bound && b.ownerGuid === owner(i.at))) ? 'not for attuned' : null
      return { at, name: b.name, under: [b.ownerName, b.rule && `sort: ${b.rule}`].filter(Boolean).join(', '), picture: getIconUrl(b), why, room: `${b.maxItems - b.count} free` }
    }),
    ...overview.characters.map(c => {
      const at: Place = `c${c.guid}`
      const go = items.filter(i => i.at !== at)
      const why = go.length === 0 ? 'here now' : !c.isOnline ? 'logged out' : go.some(i => i.at.startsWith('c')) ? 'not from packs'
        : go.every(i => i.attuned && owner(i.at) !== c.guid) ? 'not for attuned' : null
      return { at, name: c.name, under: 'packs', picture: null, why, room: 'in the game' }
    }),
  ]
  const asked = words.trim().toLowerCase()
  const shown = places.filter(p => !asked || `${p.name} ${p.under}`.toLowerCase().includes(asked))
  const first = shown.find(p => !p.why)
  const pick = (to: Place) => {
    setWords('')
    onPick(to)
  }
  return (
    <Modal isOpen={open} onClose={onClose} title={items.length === 1 ? `Move ${items[0].name} to` : `Move ${items.length} items to`} maxWidth="lg">
      <form onSubmit={e => { e.preventDefault(); if (first) pick(first.at) }}>
        <input
          autoFocus
          value={words}
          onChange={e => setWords(e.target.value)}
          placeholder="Find a strongbox"
          aria-label="Find a strongbox"
          className="w-full bg-neutral-950 border border-neutral-800 rounded-lg px-3 py-2 text-[13px] text-white placeholder-neutral-500 focus:outline-none focus:border-blue-500/50"
        />
      </form>
      <div className="mt-3 h-[45vh] overflow-y-auto custom-scrollbar rounded-lg border border-neutral-800 bg-neutral-950/50">
        {shown.map(p => (
          <button
            key={p.at}
            type="button"
            disabled={!!p.why}
            onClick={() => pick(p.at)}
            className="w-full flex items-center gap-2.5 px-3 py-1.5 text-left enabled:hover:bg-blue-600/20 disabled:cursor-default"
          >
            {p.picture ? <img src={p.picture} alt="" className={`w-6 h-6 object-contain shrink-0 ${p.why ? 'opacity-40' : ''}`} loading="lazy" /> : <Package className={`w-5 h-5 mx-0.5 shrink-0 ${p.why ? 'text-neutral-700' : 'text-green-500'}`} />}
            <span className={`flex-1 min-w-0 truncate text-[13px] font-semibold ${p.why ? 'text-neutral-500' : 'text-neutral-200'}`} title={p.name}>
              {p.name}
              {p.under && <span className="ml-2 text-[11px] font-normal text-neutral-400">{p.under}</span>}
            </span>
            <span className={`shrink-0 text-[11px] ${p.why ? 'text-amber-400' : 'text-neutral-400'}`}>{p.why ?? p.room}</span>
          </button>
        ))}
        {shown.length === 0 && <p className="p-8 text-center text-[13px] text-neutral-400">No strongbox with that name.</p>}
      </div>
    </Modal>
  )
}
