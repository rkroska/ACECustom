import { useMemo, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { Activity, AlertTriangle, ExternalLink, Lock, Puzzle, Search, Settings2, Star, Wrench } from 'lucide-react'
import { cn } from '../../utils/cn'
import { PlayerTool, audience, openTarget, toolIcon, toolRoute, usePlayerTools } from './playerToolsApi'

/**
 * The public Player Tools page (#/tools): calculators, planners and guides. Some ship with the server, admins add more
 * on Manage Player Tools, and mods add their own (ModWeb.RegisterTool). Each opens inside the portal at #/tools/<id>
 * unless it is set to open in a new tab.
 */
export default function PlayerTools() {
  const navigate = useNavigate()
  const { list, error, retry } = usePlayerTools()
  const [query, setQuery] = useState('')
  const [category, setCategory] = useState<string | null>(null)

  const q = query.trim().toLowerCase()
  // A heading that went away (its last tool was hidden) stops filtering.
  const activeCategory = category !== null && list?.categories.includes(category) ? category : null
  const matches = useMemo(
    () => (list?.tools ?? []).filter(t =>
      (activeCategory === null || t.category === activeCategory) &&
      (!q || `${t.title} ${t.description} ${t.category} ${t.mod ?? ''}`.toLowerCase().includes(q))),
    [list, activeCategory, q],
  )
  // Page order (set on Manage Player Tools), featured tools first.
  const shown = useMemo(() => [...matches.filter(t => t.featured), ...matches.filter(t => !t.featured)], [matches])

  const open = (tool: PlayerTool) => {
    const target = openTarget(tool)
    if ('frame' in target) navigate(toolRoute(tool.id))
    else if ('route' in target) navigate(target.route)
    else window.open(target.tab, '_blank', 'noopener,noreferrer')
  }

  return (
    <div className="absolute inset-0 bg-neutral-950 text-neutral-200 overflow-y-auto overflow-x-hidden p-4 md:p-8 font-sans selection:bg-sky-500/30">
      <div className="absolute top-[-10%] left-[-10%] w-[50%] h-[50%] rounded-full bg-sky-500/10 blur-[120px] pointer-events-none" />
      <div className="absolute bottom-[-10%] right-[-10%] w-[50%] h-[50%] rounded-full bg-emerald-500/10 blur-[120px] pointer-events-none" />

      <div className="max-w-6xl mx-auto space-y-6 relative z-10">
        <div className="flex items-center justify-between border-b border-neutral-800/80 pb-5 flex-wrap gap-4">
          <div className="flex items-center gap-4">
            <div className="w-12 h-12 rounded-xl bg-gradient-to-tr from-sky-600 to-emerald-500 flex items-center justify-center shadow-lg shadow-sky-500/20">
              <Wrench className="w-6 h-6 text-white" />
            </div>
            <div>
              <h1 className="text-2xl md:text-3xl font-extrabold tracking-tight text-white">Player Tools</h1>
              <p className="text-xs md:text-sm text-neutral-400 font-medium">Calculators, planners and guides for Infinite Leaftide</p>
            </div>
          </div>

          <div className="flex items-center gap-2 flex-wrap">
            <label className="relative">
              <span className="sr-only">Search the tools</span>
              <Search className="w-4 h-4 text-neutral-500 absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none" />
              <input
                type="search"
                value={query}
                onChange={e => setQuery(e.target.value)}
                placeholder="Search tools"
                className="w-56 bg-neutral-900 border border-neutral-800 rounded-xl pl-9 pr-3 py-2 text-sm text-neutral-100 placeholder:text-neutral-600 focus:outline-none focus:border-sky-500/60"
              />
            </label>
            {list?.canManage && (
              <button
                type="button"
                onClick={() => navigate('/tools/manage')}
                className="inline-flex items-center gap-1.5 px-3 py-2 rounded-xl text-xs font-black uppercase tracking-widest border border-neutral-700 bg-neutral-800 hover:bg-neutral-700 text-neutral-200 cursor-pointer"
              >
                <Settings2 className="w-3.5 h-3.5" /> Manage tools
              </button>
            )}
          </div>
        </div>

        {error && (
          <div className="flex items-center gap-3 text-sm text-rose-300 bg-rose-500/10 border border-rose-500/30 rounded-xl px-4 py-3">
            <AlertTriangle className="w-4 h-4 shrink-0" />
            <span className="flex-1">The tools could not be loaded ({error}).</span>
            <button type="button" onClick={retry} className="text-xs font-black uppercase tracking-widest text-rose-200 hover:text-white cursor-pointer">
              Try again
            </button>
          </div>
        )}

        {!list && !error && (
          <div className="flex flex-col items-center justify-center py-24 gap-4 text-neutral-500">
            <Activity className="w-8 h-8 animate-spin opacity-50" />
            <div className="text-[10px] font-black uppercase tracking-[0.2em]">Loading the tools</div>
          </div>
        )}

        {list && list.categories.length > 1 && (
          <nav className="flex flex-wrap items-center gap-1.5" aria-label="Tool categories">
            {[null, ...list.categories].map(c => (
              <button
                key={c === null ? 'all' : `heading-${c}`}
                type="button"
                onClick={() => setCategory(c)}
                aria-pressed={c === activeCategory}
                className={cn(
                  'px-3 py-1.5 rounded-lg text-xs font-black transition-all cursor-pointer border',
                  c === activeCategory
                    ? 'bg-sky-600 border-sky-500 text-white shadow'
                    : 'bg-neutral-900 border-neutral-800 text-neutral-400 hover:text-neutral-200 hover:bg-neutral-800/60'
                )}
              >
                {c ?? 'All tools'}
              </button>
            ))}
          </nav>
        )}

        {list && list.tools.length === 0 && (
          <div className="flex flex-col items-center text-center py-20 gap-3 text-neutral-500">
            <Puzzle className="w-10 h-10 opacity-60" />
            <p className="text-sm">No tools here yet.</p>
            {list.canManage && (
              <button type="button" onClick={() => navigate('/tools/manage')} className="text-xs font-black uppercase tracking-widest text-sky-300 hover:text-white cursor-pointer">
                Add the first one
              </button>
            )}
          </div>
        )}

        {list && list.tools.length > 0 && matches.length === 0 && (
          <p className="text-sm text-neutral-500 py-10 text-center">No tool matches "{query.trim()}".</p>
        )}

        {shown.length > 0 && (
          <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-3">
            {shown.map(tool => <ToolCard key={tool.id} tool={tool} onOpen={open} />)}
          </div>
        )}
      </div>
    </div>
  )
}

function ToolCard({ tool, onOpen }: { tool: PlayerTool; onOpen: (tool: PlayerTool) => void }) {
  const Icon = toolIcon(tool.icon)
  const newTab = 'tab' in openTarget(tool)
  return (
    <button
      type="button"
      onClick={() => onOpen(tool)}
      className={cn(
        'group text-left bg-neutral-900/70 backdrop-blur-md rounded-2xl border p-5 shadow-xl transition-all flex flex-col gap-3 cursor-pointer',
        'hover:border-sky-500/50 hover:bg-neutral-900 focus:outline-none focus-visible:ring-2 focus-visible:ring-sky-500/60',
        tool.featured ? 'border-amber-500/40' : 'border-neutral-800'
      )}
    >
      <div className="flex items-start gap-3">
        <div className="w-11 h-11 rounded-xl bg-gradient-to-tr from-sky-600/30 to-emerald-500/30 border border-sky-500/30 flex items-center justify-center text-sky-300 shrink-0">
          <Icon className="w-5 h-5" />
        </div>
        <div className="min-w-0 flex-1">
          <h3 className="text-base font-black text-white leading-tight group-hover:text-sky-200 transition-colors">{tool.title}</h3>
          <div className="text-[11px] font-bold uppercase tracking-wider text-neutral-500 mt-1">{tool.category}</div>
        </div>
        {newTab && <ExternalLink className="w-4 h-4 text-neutral-500 shrink-0" aria-label="Opens in a new tab" />}
      </div>
      {tool.description && <p className="text-[13px] text-neutral-300 leading-relaxed line-clamp-3">{tool.description}</p>}
      {(tool.featured || tool.source === 'mod' || tool.minAccess !== null) && (
        <div className="mt-auto flex flex-wrap gap-1.5">
          {tool.featured && (
            <span className="inline-flex items-center gap-1 text-[10px] font-black uppercase tracking-wider px-2 py-0.5 rounded-md bg-amber-500/10 border border-amber-500/30 text-amber-300">
              <Star className="w-3 h-3" /> Featured
            </span>
          )}
          {tool.source === 'mod' && (
            <span className="text-[10px] font-black uppercase tracking-wider px-2 py-0.5 rounded-md bg-violet-500/10 border border-violet-500/30 text-violet-300">
              Mod{tool.mod ? `: ${tool.mod}` : ''}
            </span>
          )}
          {tool.minAccess !== null && (
            <span className="inline-flex items-center gap-1 text-[10px] font-black uppercase tracking-wider px-2 py-0.5 rounded-md bg-neutral-800 border border-neutral-700 text-neutral-400">
              <Lock className="w-3 h-3" /> {audience(tool.minAccess)}
            </span>
          )}
        </div>
      )}
    </button>
  )
}
