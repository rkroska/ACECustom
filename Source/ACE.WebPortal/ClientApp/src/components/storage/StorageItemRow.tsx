import { InventoryItem } from '../../types'
import { getIconUrl, getIconBgClass } from '../../utils/icon'

/** What a row draws: both a stored item and one a character carries have it. */
export type ListedItem = Pick<InventoryItem, 'guid' | 'name' | 'stackSize' | 'iconId' | 'iconUnderlayId' | 'iconOverlayId' | 'iconOverlaySecondaryId' | 'itemType' | 'uiEffects' | 'kind' | 'attuned'>

interface StorageItemRowProps {
  item: ListedItem
  selected: boolean
  onClick: () => void
  /** Shown in place of the kind (a search result says where the item is). */
  note?: string
}

export default function StorageItemRow({ item, selected, onClick, note }: StorageItemRowProps) {
  return (
    <button
      type="button"
      onClick={onClick}
      aria-current={selected}
      className={`w-full flex items-center gap-2.5 px-3 py-1 text-left border-b border-white/[0.03] transition-colors ${selected ? 'bg-blue-600/20' : 'hover:bg-white/[0.04]'}`}
    >
      <span className={`p-0.5 shrink-0 ${getIconBgClass(item)}`}>
        {item.iconId ? <img src={getIconUrl(item)} alt="" className="w-7 h-7 object-contain" loading="lazy" /> : <span className="block w-7 h-7" />}
      </span>
      <span className="flex-1 min-w-0 truncate text-[13px] text-neutral-200" title={item.name}>
        {item.name}
        {item.stackSize > 1 && <span className="ml-2 text-[11px] text-blue-400 font-bold">x{item.stackSize.toLocaleString()}</span>}
      </span>
      {item.attuned && <span className="shrink-0 text-[11px] text-amber-400">Attuned</span>}
      <span className={`shrink-0 truncate text-[11px] text-neutral-400 ${note ? 'max-w-[45%]' : 'w-24'}`} title={note}>{note ?? item.kind}</span>
    </button>
  )
}
