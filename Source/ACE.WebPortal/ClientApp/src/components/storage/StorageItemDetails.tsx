import { ReactNode, useEffect, useState } from 'react'
import { Activity } from 'lucide-react'
import { api } from '../../services/api'
import { ItemDetails, ItemDetailsRow } from '../../types'
import { getIconUrl, getPlainIconBgClass } from '../../utils/icon'
import { withRendLook } from '../../utils/imbues'
import { ListedItem } from './StorageItemRow'

interface StorageItemDetailsProps {
  item: ListedItem | null
  /** Where the details of the item are read. */
  url: string
  /** Shown when there is no item. */
  empty: string
}

function Rows({ rows }: { rows: ItemDetailsRow[] }) {
  return (
    <dl className="grid grid-cols-[auto_minmax(0,1fr)] gap-x-4 gap-y-1 text-[13px]">
      {rows.map(r => (
        <div key={r.label} className="contents">
          <dt className="text-neutral-400">{r.label}</dt>
          <dd className="text-neutral-200 break-words">{r.value}</dd>
        </div>
      ))}
    </dl>
  )
}

function Part({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section>
      <h3 className="text-[11px] font-bold text-neutral-400 mb-1">{title}</h3>
      {children}
    </section>
  )
}

const words = 'text-[13px] text-neutral-300 whitespace-pre-line break-words'

/** One item, as the game's examine window shows it. */
export default function StorageItemDetails({ item, url, empty }: StorageItemDetailsProps) {
  const [answer, setAnswer] = useState<{ url: string; details?: ItemDetails | null; error?: string } | null>(null)

  useEffect(() => {
    if (!item) return
    const controller = new AbortController()
    api.get<ItemDetails>(url, { signal: controller.signal })
      .then(details => setAnswer({ url, details }))
      .catch(err => {
        if (!controller.signal.aborted) setAnswer({ url, error: err instanceof Error ? err.message : 'The details could not be read.' })
      })
    return () => controller.abort()
  }, [item, url])

  if (!item) return <p className="p-6 text-center text-[13px] text-neutral-400">{empty}</p>

  const now = answer?.url === url ? answer : null   // never the last item's answer under this item's name
  const details = now?.details
  return (
    <div className="p-4 space-y-4">
      <div className="flex items-center gap-3">
        <span className={`p-1 shrink-0 ${getPlainIconBgClass(withRendLook(item))}`}>
          {item.iconId ? <img src={getIconUrl(withRendLook(item))} alt="" className="w-10 h-10 object-contain" /> : <span className="block w-10 h-10" />}
        </span>
        <div className="min-w-0">
          <h2 className="text-[15px] font-bold text-white leading-tight break-words">{details?.name ?? item.name}</h2>
          <p className="text-[11px] text-neutral-400">
            {item.kind}{item.stackSize > 1 && `, stack of ${item.stackSize.toLocaleString()}`}
          </p>
        </div>
      </div>

      {!now && <Activity className="w-5 h-5 mx-auto text-blue-500 animate-spin" />}
      {now?.error && <p className="text-[13px] text-red-400">{now.error}</p>}
      {details && (
        <>
          <Rows rows={details.rows} />
          {details.protections.length > 0 && <Part title="Protection"><Rows rows={details.protections} /></Part>}
          {details.spells.length > 0 && (
            <Part title="Spells">
              <ul className="space-y-1.5">
                {details.spells.map((s, n) => (
                  <li key={n} className="text-[13px] text-neutral-200">
                    {s.name}
                    {s.text && <span className="block text-[11px] text-neutral-400">{s.text}</span>}
                  </li>
                ))}
              </ul>
            </Part>
          )}
          {details.use && <Part title="Use"><p className={words}>{details.use}</p></Part>}
          {details.text && <Part title="Description"><p className={words}>{details.text}</p></Part>}
          {details.inscription && <Part title="Inscription"><p className={words}>{details.inscription}</p></Part>}
          {details.seenBy && <p className="text-[11px] text-neutral-400">As {details.seenBy} sees it in the game.</p>}
        </>
      )}
    </div>
  )
}
