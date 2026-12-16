import { InventoryItem } from '../../types'
import { getIconUrl, getPlainIconBgClass } from '../../utils/icon'
import { imbueMarks, rendIsTile, withRendLook } from '../../utils/imbues'
import { RowDrag } from './useRowDrag'

/** What a row draws: both a stored item and one a character carries have it. */
export type ListedItem = Pick<InventoryItem, 'guid' | 'name' | 'stackSize' | 'iconId' | 'iconUnderlayId' | 'iconOverlayId' | 'iconOverlaySecondaryId' | 'itemType' | 'uiEffects' | 'kind' | 'attuned' | 'imbues' | 'slayer'>

interface TickBoxProps {
  ticked: boolean
  label: string
  onClick: () => void
}

function TickBox({ ticked, label, onClick }: TickBoxProps) {
  return (
    <button type="button" role="checkbox" aria-checked={ticked} aria-label={label} title={label} onClick={onClick} className="w-8 h-9 -mr-1 shrink-0 grid place-items-center group">
      <span className={`w-4 h-4 rounded border grid place-items-center ${ticked ? 'bg-blue-600 border-blue-600' : 'bg-neutral-950 border-neutral-600 group-hover:border-neutral-400'}`}>
        {ticked && <svg viewBox="0 0 16 16" className="w-3.5 h-3.5" fill="none" stroke="white" strokeWidth="2.4" aria-hidden><path d="M3.5 8.5l3 3 6-7" /></svg>}
      </span>
    </button>
  )
}

interface StorageItemRowProps {
  item: ListedItem
  selected: boolean
  onClick: () => void
  /** Shown in place of the kind (a search result says where the item is). */
  note?: string
  /** Picked for a move. */
  ticked?: boolean
  /** Undefined = this one cannot be picked. */
  onTick?: () => void
  /** The list has tick boxes: a row without one keeps the space. */
  ticks?: boolean
  /** It can be dragged to another place in the list. */
  drag?: RowDrag
}

export default function StorageItemRow({ item, selected, onClick, note, ticked, onTick, ticks, drag }: StorageItemRowProps) {
  // the first rend is the tile behind the icon, as in the game; a second one sits beside the name
  const marks = imbueMarks(item.imbues)
  const look = withRendLook(item)
  return (
    <div {...drag} className={`${drag?.className ?? ''} flex items-center border-b border-white/[0.03] transition-colors ${ticked ? 'bg-blue-600/25' : selected ? 'bg-blue-600/15' : 'hover:bg-white/[0.04]'}`}>
      {ticks && (onTick ? <TickBox ticked={!!ticked} label={`Pick ${item.name}`} onClick={onTick} /> : <span className="w-8 -mr-1 shrink-0" />)}
      <button type="button" onClick={onClick} aria-current={selected} className="flex-1 min-w-0 flex items-center gap-2.5 px-3 py-1 text-left">
        <span className={`p-0.5 shrink-0 ${getPlainIconBgClass(look)}`} title={marks.map(m => m.name).join(', ') || undefined}>
          {item.iconId ? <img src={getIconUrl(look)} alt={marks.map(m => m.name).join(', ')} draggable={false} className="w-7 h-7 object-contain" loading="lazy" /> : <span className="block w-7 h-7" />}
        </span>
        <span className="flex-1 min-w-0 truncate text-[13px] text-neutral-200" title={item.name}>
          {item.name}
          {item.stackSize > 1 && <span className="ml-2 text-[11px] text-blue-400 font-bold">x{item.stackSize.toLocaleString()}</span>}
        </span>
        {marks.slice(rendIsTile(item) ? 1 : 0).map(m => (   // the first is the icon's tile; a rare or an item with no icon shows them all
          <img key={m.icon} src={`/api/icon/${m.icon}`} alt={m.name} title={m.name} draggable={false} className="shrink-0 w-4 h-4 rounded-sm" loading="lazy" />
        ))}
        {item.slayer && <span className="shrink-0 text-[11px] text-red-400">{item.slayer}</span>}
        {item.attuned && <span className="shrink-0 text-[11px] text-amber-400">Attuned</span>}
        <span className={`shrink-0 truncate text-[11px] text-neutral-400 ${note ? 'max-w-[45%]' : 'w-24'}`} title={note}>{note ?? item.kind}</span>
      </button>
    </div>
  )
}
