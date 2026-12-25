import { useEffect, useState } from 'react'
import type { ReactNode } from 'react'
import { fmtNum } from './marketUtil'
import { itemIconUrl } from './marketUtil'

/** Re-renders the caller once a minute, so "ends in" times count down while the page is open. */
export function useMinuteTick(): void {
  const [, setTick] = useState(0)
  useEffect(() => {
    const t = setInterval(() => setTick(x => x + 1), 60_000)
    return () => clearInterval(t)
  }, [])
}

export const inputCls = 'w-full bg-neutral-900 border border-neutral-800 rounded-lg px-3 py-2 text-sm text-neutral-100 placeholder:text-neutral-600 focus:outline-none focus:border-blue-500'
export const btnCls = 'px-4 py-2 rounded-lg bg-blue-600 hover:bg-blue-500 text-white text-xs font-bold uppercase tracking-widest disabled:opacity-40 disabled:pointer-events-none transition-colors'
export const ghostCls = 'px-4 py-2 rounded-lg border border-neutral-700 text-neutral-300 hover:bg-neutral-800 text-xs font-bold uppercase tracking-widest disabled:opacity-40 disabled:pointer-events-none transition-colors'
export const cardCls = 'bg-neutral-950 border border-neutral-800 rounded-xl p-4'
export const thCls = 'px-3 py-2 text-left text-[10px] font-bold text-neutral-500 uppercase tracking-wider whitespace-nowrap'
export const tdCls = 'px-3 py-2 text-sm text-neutral-200 whitespace-nowrap'

export type Msg = { kind: 'ok' | 'bad' | 'warn'; text: string }

interface IconSource {
  icon: number
  iconUnderlay?: number
  iconOverlay?: number
  iconOverlaySecondary?: number
  uiEffects?: number
}

export function ItemIcon({ item, size = 36 }: { item: IconSource; size?: number }) {
  const url = item.icon ? itemIconUrl(item) : ''
  return (
    <div className="shrink-0 rounded-md bg-neutral-900 border border-neutral-800 overflow-hidden flex items-center justify-center" style={{ width: size, height: size }}>
      {url ? <img src={url} alt="" width={size} height={size} loading="lazy" /> : null}
    </div>
  )
}

export function Price({ value, cur }: { value: number; cur: string }) {
  return <span className="font-mono tabular-nums text-amber-300">{fmtNum(value)}<span className="text-neutral-500 text-xs ml-1">{cur}</span></span>
}

export function Notice({ kind, children }: { kind: 'ok' | 'bad' | 'warn'; children: ReactNode }) {
  const c = kind === 'ok' ? 'border-emerald-800 bg-emerald-950/40 text-emerald-300'
    : kind === 'warn' ? 'border-amber-800 bg-amber-950/40 text-amber-300' : 'border-red-900 bg-red-950/40 text-red-300'
  return <div className={`border rounded-lg px-3 py-2 text-sm ${c}`}>{children}</div>
}

export function ItemName({ name, stack }: { name: string; stack: number }) {
  return <span className="font-semibold text-neutral-100">{name}{stack > 1 ? <span className="text-neutral-500 font-normal"> x{fmtNum(stack)}</span> : null}</span>
}
