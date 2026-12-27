import { useEffect, useRef, useState } from 'react'
import { api } from '../../../services/api'
import { StorageOrder, StorageSortPreview } from '../../../types'

const QUIET = 250   // ms without another click before it is asked

/**
 * What a sort with the rules on the screen would do, worked out by the server with the sort's own plan. The last answer stays until the next is there.
 * @param show the strongbox whose items are wanted, 0 = none
 * @param version one more each time the strongboxes were read: the server then reads the items again too
 */
export function useSortPreview(order: StorageOrder | null, rules: Record<number, string>, show: number, version: number, off: boolean) {
  const [answer, setAnswer] = useState<{ preview: StorageSortPreview; show: number } | null>(null)
  const [error, setError] = useState<string | null>(null)
  const readFor = useRef(-1)
  const asked = JSON.stringify({ order, rules, show })

  useEffect(() => {
    if (off) return
    const controller = new AbortController()
    const timer = window.setTimeout(() => {
      const body = JSON.parse(asked) as { show: number }
      api.post<StorageSortPreview>('/api/storage/sort/preview', { ...body, fresh: readFor.current !== version }, { signal: controller.signal })
        .then(preview => {
          if (!preview || controller.signal.aborted) return
          readFor.current = version
          setAnswer({ preview, show: body.show })
          setError(null)
        })
        .catch(err => { if (!controller.signal.aborted) setError(err instanceof Error ? err.message : 'What the sort would do could not be read.') })
    }, QUIET)
    return () => { window.clearTimeout(timer); controller.abort() }
  }, [asked, version, off])

  return { preview: answer?.preview ?? null, items: answer && answer.show === show ? answer.preview.items ?? null : null, error }
}
