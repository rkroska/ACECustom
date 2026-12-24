import { DragEvent, useState } from 'react'

interface Row {
  id: number
  name: string
  /** A row goes only among the rows of its own group. */
  group: string
  /** False = it stays where it is. */
  can: boolean
  onDrop: (id: number, onto: number, after: boolean) => void
}

const lowerHalf = (e: DragEvent) => {
  const at = e.currentTarget.getBoundingClientRect()
  return e.clientY > at.top + at.height / 2
}

/** Rows of a list that are dragged to another place in it: what it gives back is spread on the row. */
export function useRowDrag() {
  const [drag, setDrag] = useState<{ id: number; group: string; over: number; after: boolean } | null>(null)
  return ({ id, name, group, can, onDrop }: Row) => {
    const takes = drag?.group === group
    const over = (e: DragEvent) => {
      if (!drag || !takes) return
      e.preventDefault()
      const after = lowerHalf(e)
      if (drag.over !== id || drag.after !== after) setDrag({ ...drag, over: id, after })
    }
    const line = !drag || !takes || drag.over !== id || drag.id === id ? '' : drag.after ? 'shadow-[inset_0_-2px_0_#3b82f6]' : 'shadow-[inset_0_2px_0_#3b82f6]'
    return {
      draggable: can,
      className: `${line} ${takes && drag?.id === id ? 'opacity-40' : ''}`,
      onDragStart: (e: DragEvent) => {
        if (!can) return
        e.dataTransfer.effectAllowed = 'move'
        e.dataTransfer.setData('text/plain', name)
        setDrag({ id, group, over: id, after: false })
      },
      onDragEnter: over,
      onDragOver: over,
      onDrop: (e: DragEvent) => {
        e.preventDefault()
        setDrag(null)
        if (drag && takes && drag.id !== id) onDrop(drag.id, id, lowerHalf(e))   // where it was let go, not what was drawn last
      },
      onDragEnd: () => setDrag(null),
    }
  }
}

export type RowDrag = ReturnType<ReturnType<typeof useRowDrag>>

/** The list with one entry right before or after another one; null = that changes nothing. */
export function reorder<T>(list: T[], idOf: (entry: T) => number, id: number, onto: number, after: boolean): T[] | null {
  const entry = list.find(x => idOf(x) === id)
  const rest = list.filter(x => x !== entry)
  const at = rest.findIndex(x => idOf(x) === onto)
  if (!entry || at < 0) return null
  rest.splice(at + (after ? 1 : 0), 0, entry)
  return rest.some((x, n) => x !== list[n]) ? rest : null
}
