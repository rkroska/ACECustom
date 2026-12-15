import { KeyboardEvent, useEffect, useRef, useState } from 'react'
import { StorageBox } from '../../types'

const MAX = 24   // VaultManager.MaxLabel

/** "Strongbox (#3)", "Strongbox (personal #1)": what a strongbox without a name is called. */
const plainName = (box: StorageBox) => `Strongbox (${box.bound ? 'personal ' : ''}#${box.number})`

/** The server checks the same (VaultManager.WhyNotLabel). */
function whyNot(name: string): string | null {
  if (name.length > MAX) return `Up to ${MAX} letters.`
  if (/[^ -}]|[|";=]/.test(name)) return 'Plain letters, digits and spaces only.'
  if (/^([pba]?\d+|((personal|bound) )?strongbox \d+)$/i.test(name)) return 'That is the number of a strongbox.'
  if (/\(\s*(personal\s*)?#\s*\d+\s*\)$/i.test(name)) return 'The number is shown after the name by itself.'
  return null
}

interface StorageNameFieldProps {
  box: StorageBox
  /** Saves the name. A text = why it was refused; the field then stays open. */
  onSave: (name: string) => Promise<string | null>
  /** step: 1 = Tab, on to the next strongbox; -1 = Shift+Tab; 0 = done */
  onDone: (step: -1 | 0 | 1) => void
}

/** The name of a strongbox in the list on the left, being typed. Enter saves, Tab saves and goes to the next one, Esc goes back. */
export default function StorageNameField({ box, onSave, onDone }: StorageNameFieldProps) {
  const [name, setName] = useState(box.label ?? '')
  const [refused, setRefused] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const field = useRef<HTMLInputElement>(null)

  useEffect(() => { field.current?.select() }, [])

  const wrong = whyNot(name.trim())
  const save = async (step: -1 | 0 | 1) => {
    if (saving || wrong) return
    if (name.trim() !== (box.label ?? '')) {
      setSaving(true)
      const why = await onSave(name.trim())
      setSaving(false)
      if (why) {
        setRefused(why)
        field.current?.focus()
        return
      }
    }
    onDone(step)
  }
  const onKeyDown = (e: KeyboardEvent) => {
    if (e.key === 'Escape' && !saving) onDone(0)
    else if (e.key === 'Enter' || e.key === 'Tab') {
      e.preventDefault()
      save(e.key === 'Enter' ? 0 : e.shiftKey ? -1 : 1)
    }
  }
  const why = refused ?? wrong
  return (
    <span className="flex-1 min-w-0">
      <span className="flex items-center gap-1">
        <input
          ref={field}
          autoFocus
          value={name}
          onChange={e => { setName(e.target.value); setRefused(null) }}
          onKeyDown={onKeyDown}
          readOnly={saving}
          placeholder={plainName(box)}
          aria-label={`Name of ${plainName(box)}`}
          aria-invalid={!!why}
          className={`flex-1 min-w-0 bg-neutral-950 border rounded-md px-2 py-1 text-[13px] font-semibold text-white placeholder-neutral-500 focus:outline-none ${why ? 'border-red-500' : 'border-blue-500'}`}
        />
        <button type="button" onClick={() => save(0)} disabled={saving || !!wrong} className="shrink-0 px-2 py-1 rounded-md bg-blue-600 hover:bg-blue-500 disabled:bg-neutral-800 disabled:text-neutral-500 text-[12px] font-bold text-white">Save</button>
      </span>
      <span className={`block mt-0.5 text-[11px] ${why ? 'text-red-400' : 'text-neutral-400'}`}>{why ?? (name.trim() ? 'Enter saves, Esc goes back' : `No name = ${plainName(box)}`)}</span>
    </span>
  )
}
