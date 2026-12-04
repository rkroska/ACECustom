import { ReactNode, useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import {
  Activity, AlertTriangle, ArrowDown, ArrowUp, ExternalLink, Eye, EyeOff, FileUp, Link2, Pencil, Plus, RotateCcw, Save,
  ShieldAlert, ShieldCheck, Star, Trash2, Wrench, X,
} from 'lucide-react'
import PageHeader from '../common/PageHeader'
import Modal from '../common/Modal'
import { api } from '../../services/api'
import { cn } from '../../utils/cn'
import {
  ID_PATTERN, LEVELS, MANAGE_ENDPOINT, ManageResponse, ManagedTool, RESERVED_IDS, TOOL_ICON_NAMES, ToolChange,
  audience, fileSize, idFromTitle, reloadPlayerTools, safeHref, toolIcon,
} from './playerToolsApi'

type AddedKind = 'page' | 'link'

/** The editor's form: a new tool, or a change to one already listed. */
interface Draft {
  isNew: boolean
  id: string
  /** A new tool's id follows its title until someone edits the id. */
  idEdited: boolean
  source: ManagedTool['source']
  kind: ManagedTool['kind']
  revision: number
  title: string
  description: string
  category: string
  icon: string
  minAccess: number
  newTab: boolean
  trusted: boolean
  hidden: boolean
  featured: boolean
  url: string
  savedFile: string | null
  savedFileSize: number
  fileName: string | null
  /** A page picked in this editor, not saved yet, and its size. */
  html: string | null
  fileBytes: number
  /** A picked file is still being read. */
  fileReading: boolean
  fileError: string | null
  own: ManagedTool['own']
  /** Where a built-in or mod tool opens (not editable). */
  opens: string
}

const SOURCE_LABEL: Record<ManagedTool['source'], string> = { 'built-in': 'Built in', admin: 'Added here', mod: 'Mod' }

const buttonClass =
  'inline-flex items-center gap-1.5 px-3 py-2 rounded-xl text-xs font-bold uppercase tracking-widest border border-neutral-700 bg-neutral-800 hover:bg-neutral-700 disabled:opacity-40 disabled:cursor-not-allowed transition-all'
const primaryClass = `${buttonClass} !bg-blue-600 !border-blue-500 hover:!bg-blue-500 text-white`
const iconButton = 'p-2 rounded-lg text-neutral-400 hover:text-white hover:bg-neutral-800 disabled:opacity-30 disabled:cursor-not-allowed transition-colors'
const inputClass =
  'w-full bg-neutral-950 border border-neutral-800 rounded-xl px-3 py-2 text-sm text-neutral-100 placeholder:text-neutral-600 focus:outline-none focus:border-blue-500/60'
const labelClass = 'block text-[10px] font-black uppercase tracking-[0.15em] text-neutral-500 mb-1.5'

const draftFor = (tool: ManagedTool): Draft => ({
  isNew: false,
  id: tool.id,
  idEdited: true,
  source: tool.source,
  kind: tool.kind,
  revision: tool.revision,
  title: tool.title,
  description: tool.description,
  category: tool.category,
  icon: tool.icon ?? '',
  minAccess: tool.minAccess,
  newTab: tool.newTab,
  trusted: tool.kind === 'page' && !tool.sandboxed,
  hidden: tool.hidden,
  featured: tool.featured,
  url: tool.link ?? (tool.kind === 'link' ? tool.url : ''),
  savedFile: tool.fileName ?? null,
  savedFileSize: tool.fileSize,
  fileName: null,
  html: null,
  fileBytes: 0,
  fileReading: false,
  fileError: null,
  own: tool.own ?? null,
  opens: tool.url,
})

const newDraft = (kind: AddedKind): Draft => ({
  isNew: true,
  id: '',
  idEdited: false,
  source: 'admin',
  kind,
  revision: 0,
  title: '',
  description: '',
  category: '',
  icon: kind === 'link' ? 'compass' : 'wrench',
  minAccess: -1,
  newTab: false,
  trusted: false,
  hidden: false,
  featured: false,
  url: '',
  savedFile: null,
  savedFileSize: 0,
  fileName: null,
  html: null,
  fileBytes: 0,
  fileReading: false,
  fileError: null,
  own: null,
  opens: '',
})

/** What to send: an added tool's whole setup, or the fields that can change on a built-in or mod tool. */
function changeFrom(d: Draft, order?: number): ToolChange {
  const common: ToolChange = {
    revision: d.revision,
    title: d.title.trim(),
    description: d.description.trim(),
    category: d.category.trim(),
    icon: d.icon || null,
    minAccess: d.minAccess,
    hidden: d.hidden,
    featured: d.featured,
  }
  if (d.source !== 'admin') return { ...common, newTab: d.newTab }
  const kind: AddedKind = d.kind === 'link' ? 'link' : 'page'
  return {
    ...common,
    id: d.isNew ? d.id : undefined,
    kind,
    url: kind === 'link' ? d.url.trim() : undefined,
    newTab: kind === 'link' ? d.newTab : undefined,
    trusted: kind === 'page' ? d.trusted : undefined,
    order: d.isNew ? order : undefined,
    fileName: kind === 'page' && d.html !== null ? d.fileName ?? undefined : undefined,
    html: kind === 'page' && d.html !== null ? d.html : undefined,
  }
}

function problem(d: Draft, takenIds: Set<string>, canTrust: boolean): string | null {
  if (!d.title.trim()) return 'Give the tool a title.'
  if (d.isNew) {
    if (!ID_PATTERN.test(d.id)) return 'The id is 1 to 48 lower case letters, digits and dashes, starting with a letter or digit.'
    if (RESERVED_IDS.includes(d.id)) return `"${d.id}" is a word the portal uses. Pick another id.`
    if (takenIds.has(d.id)) return 'A tool with that id already exists.'
  }
  // The upload checks are for a page an admin adds or edits: a picked file means nothing once the tool is a link.
  const uploading = d.source === 'admin' && d.kind === 'page'
  if (uploading && d.fileReading) return 'Wait for the file to finish loading.'
  if (uploading && d.fileError) return d.fileError
  if (d.source === 'admin' && d.kind === 'link' && !d.url.trim()) return 'Give the link the tool opens.'
  if (d.source === 'admin' && d.kind === 'page' && d.html === null && !d.savedFile) return 'Choose the HTML page to upload.'
  if (d.source === 'admin' && d.kind === 'page' && d.trusted && !canTrust && (d.isNew || d.html !== null))
    return 'Only an Admin account can trust a new page. Turn Trusted off, or ask an Admin to upload it.'
  return null
}

/**
 * Manage Player Tools (#/tools/manage): add a tool (upload an HTML page or give a link), change any tool's title,
 * heading, icon and who sees it, hide or feature it, and put the tools in order. Built-in and mod tools can be changed
 * and reset; only added tools can be deleted.
 */
export default function PlayerToolsManage() {
  const navigate = useNavigate()
  const [data, setData] = useState<ManageResponse | null>(null)
  const [isLoading, setIsLoading] = useState(true)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  /** What is wrong with the tool in the editor, shown in the editor (the page's banner can be out of view). */
  const [formError, setFormError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [draft, setDraft] = useState<Draft | null>(null)
  /** Goes up each time the editor opens, so it scrolls into view then and not on every keystroke. */
  const [opened, setOpened] = useState(0)
  const [order, setOrder] = useState<string[] | null>(null)
  const [removing, setRemoving] = useState<{ id: string; title: string; revision: number; added: boolean } | null>(null)
  const [removeOpen, setRemoveOpen] = useState(false)
  const editorRef = useRef<HTMLFieldSetElement>(null)
  const fileRef = useRef<HTMLInputElement>(null)
  /** Each load or change gets a number; an answer is shown only if nothing newer started after it. */
  const latest = useRef(0)
  /** Goes up when the editor opens on a tool, and with every file picked, so a slow read lands only where it began. */
  const editorToken = useRef(0)
  const fileToken = useRef(0)
  /** True while a call is under way, at once (the busy state only changes with the next render). */
  const busyRef = useRef(false)

  const load = useCallback(async () => {
    const mine = ++latest.current
    setIsLoading(true)
    setError(null)
    try {
      const result = await api.get<ManageResponse>(MANAGE_ENDPOINT)
      if (result && mine === latest.current) setData(result)
    } catch (err) {
      if (mine === latest.current) setError(err instanceof Error ? err.message : 'The tools could not be loaded.')
    } finally {
      setIsLoading(false)
    }
  }, [])

  useEffect(() => { load() }, [load])

  useEffect(() => {
    if (opened > 0) editorRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' })
  }, [opened])

  const openEditor = (d: Draft) => {
    editorToken.current++
    setError(null)
    setFormError(null)
    setNotice(null)
    setDraft(d)
    setOpened(n => n + 1)
  }

  const ordered = useMemo(() => {
    if (!data) return []
    if (!order) return data.tools
    const byId = new Map(data.tools.map(t => [t.id, t]))
    const listed = order.map(id => byId.get(id)).filter((t): t is ManagedTool => !!t)
    // A tool that appeared since (a mod loaded) goes at the end.
    return [...listed, ...data.tools.filter(t => !order.includes(t.id))]
  }, [data, order])

  const takenIds = useMemo(() => new Set((data?.tools ?? []).map(t => t.id)), [data])

  /** Runs a call that answers with the new list, and shows how it went (in the editor when it saves the editor's tool). */
  const run = async (call: () => Promise<ManageResponse | null>, done: string, after?: () => void, inEditor = false) => {
    const mine = ++latest.current
    busyRef.current = true
    setBusy(true)
    setError(null)
    setFormError(null)
    setNotice(null)
    try {
      const result = await call()
      if (result && mine === latest.current) setData(result)
      after?.()
      reloadPlayerTools()
      setNotice(done)
    } catch (err) {
      const message = err instanceof Error ? err.message : 'That did not work.'
      if (inEditor) setFormError(message)
      else setError(message)
    } finally {
      busyRef.current = false
      setBusy(false)
    }
  }

  const edit = (change: (d: Draft) => Draft) => setDraft(d => (d ? change(d) : d))

  const confirmRemove = (target: { id: string; title: string; revision: number; added: boolean }) => {
    setRemoving(target)
    setRemoveOpen(true)
  }

  const save = () => {
    if (!draft || !data) return
    const wrong = problem(draft, takenIds, data.canTrust)
    if (wrong) {
      setFormError(wrong)
      return
    }
    const lastOrder = Math.max(0, ...data.tools.map(t => t.order))
    const change = changeFrom(draft, Math.min(100000, lastOrder + 10))
    const title = draft.title.trim()
    run(
      () => draft.isNew
        ? api.post<ManageResponse>(MANAGE_ENDPOINT, change)
        : api.put<ManageResponse>(`${MANAGE_ENDPOINT}/${encodeURIComponent(draft.id)}`, change),
      draft.isNew ? `Added "${title}". Players see it on the Player Tools page now.` : `Saved "${title}".`,
      () => setDraft(null),
      true,
    )
  }

  const toggle = (tool: ManagedTool, field: 'hidden' | 'featured') => {
    const d = draftFor(tool)
    d[field] = !tool[field]
    run(
      () => api.put<ManageResponse>(`${MANAGE_ENDPOINT}/${encodeURIComponent(tool.id)}`, changeFrom(d)),
      field === 'hidden' ? (tool.hidden ? `"${tool.title}" is shown again.` : `"${tool.title}" is hidden from players.`)
        : (tool.featured ? `"${tool.title}" is no longer featured.` : `"${tool.title}" is featured.`),
    )
  }

  const move = (index: number, by: -1 | 1) => {
    const ids = ordered.map(t => t.id)
    const other = index + by
    if (other < 0 || other >= ids.length) return
    ;[ids[index], ids[other]] = [ids[other], ids[index]]
    setNotice(null)
    setOrder(ids)
  }

  const readFile = (file: File | undefined) => {
    if (!file || !data) return
    // A save under way sends the draft as it was and closes the editor when it is done: a file picked now would be
    // dropped without a word. (The picker can open just before the save starts.)
    if (busyRef.current) {
      edit(d => ({ ...d, fileError: 'Wait until the save is done, then choose the file again.' }))
      return
    }
    // Only the newest file picked in this same editor may land in it.
    const token = ++fileToken.current
    const editor = editorToken.current
    const current = () => token === fileToken.current && editor === editorToken.current
    if (file.size > data.maxHtmlBytes) {
      edit(d => ({ ...d, html: null, fileName: null, fileReading: false, fileError: `That file is ${fileSize(file.size)}; a page can be at most ${fileSize(data.maxHtmlBytes)}.` }))
      return
    }
    edit(d => ({ ...d, html: null, fileName: file.name, fileReading: true, fileError: null }))
    const reader = new FileReader()
    reader.onload = () => {
      if (!current()) return
      const text = String(reader.result ?? '')
      edit(d => ({ ...d, html: text, fileName: file.name, fileBytes: file.size, fileReading: false, fileError: text.trim() ? null : 'That file is empty.' }))
    }
    reader.onerror = () => {
      if (current()) edit(d => ({ ...d, html: null, fileName: null, fileReading: false, fileError: 'The file could not be read. Choose it again.' }))
    }
    reader.readAsText(file)
  }

  if (isLoading && !data) {
    return (
      <div className="flex-1 flex items-center justify-center min-h-[400px] bg-neutral-900">
        <Activity className="w-8 h-8 text-blue-500 animate-spin" />
      </div>
    )
  }

  return (
    <div className="flex-1 overflow-y-auto custom-scrollbar bg-neutral-900 text-neutral-100 p-8">
      <div className="max-w-5xl mx-auto space-y-6">
        <PageHeader title="Manage Player Tools" icon={Wrench}>
          <button type="button" className={buttonClass} onClick={load} disabled={busy || isLoading}>
            Reload
          </button>
          <button type="button" className={buttonClass} onClick={() => navigate('/tools')}>
            View the page
          </button>
          <button
            type="button"
            className={primaryClass}
            onClick={() => openEditor(newDraft('page'))}
            disabled={!data || busy}
          >
            <Plus className="w-3.5 h-3.5" /> Add a tool
          </button>
        </PageHeader>

        <div className="grid gap-3 md:grid-cols-3 text-[13px] text-neutral-400 leading-relaxed">
          <Explainer title="Built in">Tools that ship with the server, like the Aug Planner. You can rename, re-group, hide or re-order them, and reset them.</Explainer>
          <Explainer title="Added here">Upload a single HTML page, or link to a portal page, a mod&apos;s page or another website.</Explainer>
          <Explainer title="From mods">Mods add tools with <code className="text-neutral-300">ModWeb.RegisterTool</code>. They are listed while the mod runs, and you can change them like built-in ones.</Explainer>
        </div>

        <div className="flex items-start gap-3 text-[13px] text-amber-200/90 bg-amber-500/10 border border-amber-500/30 rounded-xl px-4 py-3">
          <ShieldAlert className="w-4 h-4 shrink-0 mt-0.5" />
          <span>
            An uploaded page runs in a sandbox: it cannot use the portal login or save anything in the browser. Mark a page
            <strong> Trusted </strong> only if you wrote it or read its code: a trusted page runs as whoever opens it, admins included.
          </span>
        </div>

        {error && (
          <div className="flex items-center gap-2 text-sm text-rose-300 bg-rose-500/10 border border-rose-500/30 rounded-xl px-4 py-3">
            <AlertTriangle className="w-4 h-4 shrink-0" /> {error}
          </div>
        )}
        {notice && (
          <div className="text-sm text-emerald-300 bg-emerald-500/10 border border-emerald-500/30 rounded-xl px-4 py-3">{notice}</div>
        )}

        {draft && data && (
          // A fieldset, so that while a save is under way nothing in the editor can change: the save sends the draft as it
          // was and closes the editor when it is done, so an edit made meanwhile would be lost without a word.
          <fieldset ref={editorRef} disabled={busy} aria-busy={busy} className="min-w-0 bg-neutral-950/60 border border-blue-500/30 rounded-2xl p-6 space-y-5 shadow-xl scroll-mt-6">
            <div className="flex items-center justify-between gap-4">
              <h2 className="text-lg font-black text-white tracking-tight">
                {draft.isNew ? 'Add a tool' : `Edit "${draft.title || draft.id}"`}
                {!draft.isNew && <span className="ml-2 text-[10px] font-black uppercase tracking-widest text-neutral-500">{SOURCE_LABEL[draft.source]}</span>}
              </h2>
              <button type="button" className={iconButton} onClick={() => { setDraft(null); setFormError(null) }} aria-label="Close the editor">
                <X className="w-4 h-4" />
              </button>
            </div>

            {draft.isNew && (
              <div className="flex flex-wrap gap-2" role="radiogroup" aria-label="Kind of tool">
                {([['page', 'Upload a page', FileUp], ['link', 'Link', Link2]] as const).map(([kind, label, KindIcon]) => (
                  <button
                    key={kind}
                    type="button"
                    role="radio"
                    aria-checked={draft.kind === kind}
                    onClick={() => edit(d => ({ ...d, kind, icon: d.icon === 'wrench' || d.icon === 'compass' ? (kind === 'link' ? 'compass' : 'wrench') : d.icon }))}
                    className={cn(
                      'inline-flex items-center gap-2 px-4 py-2 rounded-xl text-sm font-bold border transition-all',
                      draft.kind === kind ? 'bg-blue-600 border-blue-500 text-white' : 'bg-neutral-900 border-neutral-800 text-neutral-400 hover:text-white'
                    )}
                  >
                    <KindIcon className="w-4 h-4" /> {label}
                  </button>
                ))}
              </div>
            )}

            <div className="grid gap-4 md:grid-cols-2">
              <label className="block">
                <span className={labelClass}>Title</span>
                <input
                  className={inputClass}
                  value={draft.title}
                  maxLength={80}
                  placeholder={draft.own?.title ?? 'Salvage Calculator'}
                  onChange={e => {
                    const title = e.target.value
                    edit(d => ({ ...d, title, id: d.isNew && !d.idEdited ? idFromTitle(title) : d.id }))
                  }}
                />
              </label>
              {draft.isNew ? (
                <label className="block">
                  <span className={labelClass}>Id</span>
                  <input
                    className={inputClass}
                    value={draft.id}
                    maxLength={48}
                    placeholder="salvage-calculator"
                    onChange={e => {
                      const id = e.target.value.toLowerCase()
                      edit(d => ({ ...d, id, idEdited: true }))
                    }}
                  />
                  <span className="block text-xs text-neutral-500 mt-1.5">Its address: #/tools/{draft.id || '...'} (cannot be changed later)</span>
                </label>
              ) : (
                <div>
                  <span className={labelClass}>Opens</span>
                  <div className="text-sm text-neutral-400 py-2 break-all">{draft.source === 'admin' ? `#/tools/${draft.id}` : draft.opens}</div>
                </div>
              )}

              <label className="block md:col-span-2">
                <span className={labelClass}>Description ({draft.description.length}/400)</span>
                <textarea
                  className={cn(inputClass, 'min-h-[72px] resize-y')}
                  value={draft.description}
                  maxLength={400}
                  placeholder="One or two sentences: what it does and who it is for."
                  onChange={e => { const description = e.target.value; edit(d => ({ ...d, description })) }}
                />
              </label>

              <label className="block">
                <span className={labelClass}>Heading</span>
                <input
                  className={inputClass}
                  value={draft.category}
                  maxLength={40}
                  list="player-tool-headings"
                  placeholder="General"
                  onChange={e => { const category = e.target.value; edit(d => ({ ...d, category })) }}
                />
                <datalist id="player-tool-headings">
                  {data.categories.map(c => <option key={c} value={c} />)}
                </datalist>
              </label>

              <label className="block">
                <span className={labelClass}>Who can see it</span>
                <select
                  className={inputClass}
                  value={draft.minAccess}
                  onChange={e => { const minAccess = Number(e.target.value); edit(d => ({ ...d, minAccess })) }}
                >
                  {LEVELS.map(level => <option key={level.value} value={level.value}>{level.label}</option>)}
                </select>
              </label>

              <div className="md:col-span-2">
                <span className={labelClass}>Icon</span>
                <div className="flex flex-wrap gap-1.5">
                  {TOOL_ICON_NAMES.map(name => {
                    const IconChoice = toolIcon(name)
                    return (
                      <button
                        key={name}
                        type="button"
                        title={name}
                        aria-label={`Icon: ${name}`}
                        aria-pressed={draft.icon === name}
                        onClick={() => edit(d => ({ ...d, icon: name }))}
                        className={cn(
                          'w-9 h-9 rounded-lg border flex items-center justify-center transition-all',
                          draft.icon === name ? 'bg-blue-600 border-blue-500 text-white' : 'bg-neutral-900 border-neutral-800 text-neutral-400 hover:text-white'
                        )}
                      >
                        <IconChoice className="w-4 h-4" />
                      </button>
                    )
                  })}
                </div>
              </div>

              {draft.source === 'admin' && draft.kind === 'page' && (
                <div className="md:col-span-2 space-y-3">
                  <span className={labelClass}>Page</span>
                  <div className="flex flex-wrap items-center gap-3">
                    <button type="button" className={buttonClass} onClick={() => fileRef.current?.click()} disabled={busy}>
                      <FileUp className="w-3.5 h-3.5" /> {draft.savedFile || draft.html !== null ? 'Replace the page' : 'Choose an HTML file'}
                    </button>
                    <input
                      ref={fileRef}
                      type="file"
                      accept=".html,.htm,text/html"
                      className="hidden"
                      disabled={busy}
                      onChange={e => { readFile(e.target.files?.[0]); e.target.value = '' }}
                    />
                    <span className="text-sm text-neutral-400">
                      {draft.fileReading
                        ? `Reading ${draft.fileName ?? 'the file'}...`
                        : draft.html !== null && draft.fileName
                        ? `${draft.fileName} (${fileSize(draft.fileBytes)}, not saved yet)`
                        : draft.savedFile
                          ? `${draft.savedFile} (${fileSize(draft.savedFileSize)})`
                          : `One self-contained .html file, up to ${fileSize(data.maxHtmlBytes)}.`}
                    </span>
                  </div>
                  <label className={cn('flex items-start gap-3 text-sm', data.canTrust || draft.trusted ? 'text-neutral-300' : 'text-neutral-600')}>
                    <input
                      type="checkbox"
                      className="mt-1"
                      checked={draft.trusted}
                      // Anyone who manages tools can take trust away; only an Admin gives it.
                      disabled={!data.canTrust && !draft.trusted}
                      onChange={e => { const trusted = e.target.checked; edit(d => ({ ...d, trusted })) }}
                    />
                    <span>
                      <span className="inline-flex items-center gap-1 font-bold">
                        {draft.trusted ? <ShieldCheck className="w-4 h-4 text-amber-300" /> : <ShieldAlert className="w-4 h-4" />} Trusted
                      </span>{' '}
                      Let the page use the portal login and save in the browser (needed by tools that remember plans, like the
                      Aug Planner). {data.canTrust ? 'Only for HTML you wrote or reviewed.' : 'Only an Admin account can turn this on.'}
                    </span>
                  </label>
                </div>
              )}

              {draft.source === 'admin' && draft.kind === 'link' && (
                <div className="md:col-span-2 space-y-3">
                  <label className="block">
                    <span className={labelClass}>Link</span>
                    <input
                      className={inputClass}
                      value={draft.url}
                      maxLength={500}
                      placeholder="https://example.com/guide, #/pets/breeding or /mods/mymod/"
                      onChange={e => { const url = e.target.value; edit(d => ({ ...d, url })) }}
                    />
                  </label>
                  <p className="text-xs text-neutral-500">
                    A web address opens in a new tab. A portal page (#/...) opens in the portal, and a mod&apos;s file (/mods/...) opens framed like a mod page.
                  </p>
                </div>
              )}

              <div className="md:col-span-2 flex flex-wrap gap-x-6 gap-y-2 text-sm text-neutral-300">
                {(draft.source !== 'admin' || draft.kind === 'link') && (
                  <label className="flex items-center gap-2">
                    <input type="checkbox" checked={draft.newTab} onChange={e => { const newTab = e.target.checked; edit(d => ({ ...d, newTab })) }} />
                    Open in a new tab
                  </label>
                )}
                <label className="flex items-center gap-2">
                  <input type="checkbox" checked={draft.featured} onChange={e => { const featured = e.target.checked; edit(d => ({ ...d, featured })) }} />
                  Featured (shown first)
                </label>
                <label className="flex items-center gap-2">
                  <input type="checkbox" checked={draft.hidden} onChange={e => { const hidden = e.target.checked; edit(d => ({ ...d, hidden })) }} />
                  Hidden from players
                </label>
              </div>
            </div>

            {formError && (
              <div role="alert" className="flex items-center gap-2 text-sm text-rose-300 bg-rose-500/10 border border-rose-500/30 rounded-xl px-4 py-3">
                <AlertTriangle className="w-4 h-4 shrink-0" /> {formError}
              </div>
            )}

            <div className="flex flex-wrap items-center justify-between gap-3 pt-2 border-t border-neutral-800">
              <div className="text-xs text-neutral-500">
                {draft.own && `Comes as "${draft.own.title}" under ${draft.own.category}, for ${audience(draft.own.minAccess)}.`}
              </div>
              <div className="flex gap-2">
                <button type="button" className={buttonClass} onClick={() => { setDraft(null); setFormError(null) }} disabled={busy}>Cancel</button>
                <button type="button" className={primaryClass} onClick={save} disabled={busy || (draft.kind === 'page' && draft.fileReading)}>
                  <Save className="w-3.5 h-3.5" /> {draft.isNew ? 'Add the tool' : 'Save'}
                </button>
              </div>
            </div>
          </fieldset>
        )}

        {data && (
          <div className="bg-neutral-950/40 border border-neutral-800 rounded-2xl overflow-hidden">
            <div className="flex items-center justify-between gap-3 px-5 py-3 border-b border-neutral-800">
              <h2 className="text-xs font-black uppercase tracking-[0.2em] text-neutral-400">Tools, in page order</h2>
              {order && (
                <div className="flex gap-2">
                  <button type="button" className={buttonClass} onClick={() => setOrder(null)} disabled={busy}>Discard order</button>
                  <button
                    type="button"
                    className={primaryClass}
                    onClick={() => run(
                      () => api.put<ManageResponse>(`${MANAGE_ENDPOINT}/order`, {
                        // What is on screen, tools added since included, and the revision of each as this page saw it.
                        ids: ordered.map(t => t.id),
                        revisions: Object.fromEntries(ordered.map(t => [t.id, t.revision])),
                      }),
                      'Order saved.',
                      () => setOrder(null),
                    )}
                    disabled={busy}
                  >
                    <Save className="w-3.5 h-3.5" /> Save order
                  </button>
                </div>
              )}
            </div>

            {ordered.length === 0 && <p className="px-5 py-10 text-center text-sm text-neutral-500">No tools yet. Add the first one.</p>}

            <ul className="divide-y divide-neutral-800/80">
              {ordered.map((tool, index) => {
                const ToolIcon = toolIcon(tool.icon)
                return (
                  <li key={tool.id} className={cn('flex items-center gap-3 px-4 py-3', tool.hidden && 'opacity-60')}>
                    <div className="flex flex-col">
                      <button type="button" className={iconButton} onClick={() => move(index, -1)} disabled={busy || index === 0} aria-label={`Move ${tool.title} up`}>
                        <ArrowUp className="w-3.5 h-3.5" />
                      </button>
                      <button type="button" className={iconButton} onClick={() => move(index, 1)} disabled={busy || index === ordered.length - 1} aria-label={`Move ${tool.title} down`}>
                        <ArrowDown className="w-3.5 h-3.5" />
                      </button>
                    </div>
                    <div className="w-10 h-10 rounded-xl bg-neutral-900 border border-neutral-800 flex items-center justify-center text-sky-300 shrink-0">
                      <ToolIcon className="w-5 h-5" />
                    </div>
                    <div className="min-w-0 flex-1">
                      <div className="flex items-center gap-2 flex-wrap">
                        <span className="font-bold text-white truncate">{tool.title}</span>
                        <Tag>{tool.source === 'mod' && tool.mod ? `Mod: ${tool.mod}` : SOURCE_LABEL[tool.source]}</Tag>
                        {tool.hidden && <Tag tone="muted">Hidden</Tag>}
                        {tool.featured && <Tag tone="amber">Featured</Tag>}
                        {tool.kind === 'page' && tool.source === 'admin' && (tool.sandboxed ? <Tag tone="muted">Sandboxed</Tag> : <Tag tone="amber">Trusted</Tag>)}
                        {tool.customized && tool.source !== 'admin' && <Tag tone="blue">Changed</Tag>}
                      </div>
                      <div className="text-xs text-neutral-500 mt-0.5 truncate">
                        {tool.category} &middot; {audience(tool.minAccess)}
                        {tool.kind === 'link' && <> &middot; {tool.link ?? tool.url}</>}
                        {tool.fileName && <> &middot; {tool.fileName} ({fileSize(tool.fileSize)})</>}
                        {tool.updatedBy && <> &middot; changed by {tool.updatedBy}</>}
                      </div>
                    </div>
                    <div className="flex items-center gap-0.5 shrink-0">
                      <button type="button" className={iconButton} onClick={() => toggle(tool, 'featured')} disabled={busy} aria-label={tool.featured ? 'Stop featuring' : 'Feature'} title={tool.featured ? 'Stop featuring' : 'Feature'}>
                        <Star className={cn('w-4 h-4', tool.featured && 'text-amber-300 fill-amber-300/30')} />
                      </button>
                      <button type="button" className={iconButton} onClick={() => toggle(tool, 'hidden')} disabled={busy} aria-label={tool.hidden ? 'Show to players' : 'Hide from players'} title={tool.hidden ? 'Show to players' : 'Hide from players'}>
                        {tool.hidden ? <EyeOff className="w-4 h-4" /> : <Eye className="w-4 h-4" />}
                      </button>
                      <a className={iconButton} href={tool.kind === 'link' && tool.url.startsWith('#/') ? tool.url : safeHref(tool.url)} target="_blank" rel="noreferrer" aria-label={`Open ${tool.title}`} title="Open">
                        <ExternalLink className="w-4 h-4" />
                      </a>
                      <button type="button" className={iconButton} onClick={() => openEditor(draftFor(tool))} disabled={busy} aria-label={`Edit ${tool.title}`} title="Edit">
                        <Pencil className="w-4 h-4" />
                      </button>
                      {tool.source === 'admin' ? (
                        <button type="button" className={cn(iconButton, 'hover:text-rose-300')} onClick={() => confirmRemove({ id: tool.id, title: tool.title, revision: tool.revision, added: true })} disabled={busy} aria-label={`Delete ${tool.title}`} title="Delete">
                          <Trash2 className="w-4 h-4" />
                        </button>
                      ) : (
                        <button type="button" className={iconButton} onClick={() => confirmRemove({ id: tool.id, title: tool.title, revision: tool.revision, added: false })} disabled={busy || !tool.customized} aria-label={`Reset ${tool.title}`} title="Reset to how it comes">
                          <RotateCcw className="w-4 h-4" />
                        </button>
                      )}
                    </div>
                  </li>
                )
              })}
            </ul>
          </div>
        )}

        {data && data.notLoaded.length > 0 && (
          <div className="bg-neutral-950/40 border border-neutral-800 rounded-2xl p-5 space-y-3">
            <h2 className="text-xs font-black uppercase tracking-[0.2em] text-neutral-400">Changes kept for mods that are not running</h2>
            <p className="text-sm text-neutral-500">They apply again when the mod is back. Reset one to forget it.</p>
            <ul className="space-y-2">
              {data.notLoaded.map(row => (
                <li key={row.id} className="flex items-center justify-between gap-3 text-sm">
                  <span className="text-neutral-300">{row.id}{row.updatedBy && <span className="text-neutral-500"> &middot; changed by {row.updatedBy}</span>}</span>
                  <button type="button" className={buttonClass} onClick={() => confirmRemove({ id: row.id, title: row.id, revision: row.revision, added: false })} disabled={busy}>
                    <RotateCcw className="w-3.5 h-3.5" /> Reset
                  </button>
                </li>
              ))}
            </ul>
          </div>
        )}
      </div>

      <Modal
        isOpen={removeOpen}
        onClose={() => setRemoveOpen(false)}
        type="confirm"
        title={removing?.added ? `Delete "${removing.title}"?` : `Reset "${removing?.title ?? ''}"?`}
        description={removing?.added
          ? 'Players lose the tool and its uploaded page is deleted. This cannot be undone.'
          : 'Your changes to its title, heading, icon, order and who sees it go, and it shows the way it comes.'}
        confirmLabel={removing?.added ? 'Delete' : 'Reset'}
        onConfirm={async () => {
          if (!removing) return
          const target = removing
          await run(
            () => api.delete<ManageResponse>(`${MANAGE_ENDPOINT}/${encodeURIComponent(target.id)}?revision=${target.revision}`),
            target.added ? `Deleted "${target.title}".` : `Reset "${target.title}".`,
            () => setDraft(d => (d?.id === target.id ? null : d)),
          )
        }}
      />
    </div>
  )
}

function Explainer({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div className="bg-neutral-950/40 border border-neutral-800 rounded-xl p-4">
      <div className="text-[10px] font-black uppercase tracking-[0.15em] text-neutral-300 mb-1">{title}</div>
      {children}
    </div>
  )
}

function Tag({ children, tone = 'neutral' }: { children: ReactNode; tone?: 'neutral' | 'muted' | 'amber' | 'blue' }) {
  const look = {
    neutral: 'bg-neutral-800 border-neutral-700 text-neutral-300',
    muted: 'bg-neutral-900 border-neutral-800 text-neutral-500',
    amber: 'bg-amber-500/10 border-amber-500/30 text-amber-300',
    blue: 'bg-blue-500/10 border-blue-500/30 text-blue-300',
  }[tone]
  return <span className={cn('text-[10px] font-black uppercase tracking-wider px-1.5 py-0.5 rounded-md border', look)}>{children}</span>
}
