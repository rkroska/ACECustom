import { Link, Navigate, useParams } from 'react-router-dom'
import { Activity, ArrowLeft, ExternalLink, Puzzle } from 'lucide-react'
import { useAuthStore } from '../../store/useAuthStore'
import { SANDBOX, openTarget, safeHref, toolIcon, toolRoute, usePlayerTools } from './playerToolsApi'

/**
 * One tool from the Player Tools page shown inside the portal (#/tools/<id>): a page the server keeps, a mod's file, or
 * a link to a mod's file. Same origin, so a trusted page has the portal login; an untrusted upload is framed in a
 * sandbox (the server also sends it with a sandbox header).
 */
export default function PlayerToolView() {
  const { id } = useParams()
  const { list, error } = usePlayerTools()
  const isAuthenticated = useAuthStore(s => s.isAuthenticated)
  const tool = list?.tools.find(t => t.id === id)

  if (!tool) {
    return (
      <div className="flex-1 flex items-center justify-center p-8 text-center bg-neutral-950">
        {list || error ? (
          <div className="max-w-md">
            <Puzzle className="w-10 h-10 text-neutral-600 mx-auto mb-4" />
            <h2 className="text-white font-bold mb-2">Tool not available</h2>
            <p className="text-neutral-500 text-sm">
              {error
                ? `The tools could not be loaded (${error}).`
                : isAuthenticated
                  ? 'It was removed or hidden, its mod is not running, or your login cannot see it.'
                  : 'It was removed or hidden, or it is only for players who are signed in.'}
            </p>
            {!isAuthenticated && !error && (
              <Link to="/characters" className="inline-flex items-center gap-1.5 mt-4 mr-6 text-xs font-black uppercase tracking-widest text-emerald-300 hover:text-white">
                Sign in
              </Link>
            )}
            <Link to="/tools" className="inline-flex items-center gap-1.5 mt-6 text-xs font-black uppercase tracking-widest text-sky-300 hover:text-white">
              <ArrowLeft className="w-4 h-4" /> All tools
            </Link>
          </div>
        ) : (
          <Activity className="w-8 h-8 text-sky-500 animate-spin opacity-50" />
        )}
      </div>
    )
  }

  const Icon = toolIcon(tool.icon)
  const target = openTarget(tool)
  // A link to another portal page, reached by its own address: go there (unless it links to itself).
  if ('route' in target && target.route !== toolRoute(tool.id)) return <Navigate to={target.route} replace />

  return (
    <div className="flex-1 flex flex-col min-h-0">
      <div className="flex items-center justify-between gap-4 px-6 py-3 border-b border-neutral-800 bg-neutral-950/60">
        <div className="flex items-center gap-3 min-w-0">
          <Link to="/tools" className="flex items-center gap-1 text-xs font-bold text-neutral-500 hover:text-neutral-300 whitespace-nowrap">
            <ArrowLeft className="w-3.5 h-3.5" /> Tools
          </Link>
          <Icon className="w-4 h-4 text-sky-400 shrink-0" />
          <h1 className="text-sm font-bold text-white tracking-tight truncate">{tool.title}</h1>
        </div>
        <a
          href={safeHref(tool.url)}
          target="_blank"
          rel="noreferrer"
          className="flex items-center gap-1.5 text-xs text-neutral-500 hover:text-neutral-300 whitespace-nowrap"
        >
          Open on its own <ExternalLink className="w-3.5 h-3.5" />
        </a>
      </div>
      {'frame' in target ? (
        <iframe
          key={target.frame}
          src={target.frame}
          title={tool.title}
          className="flex-1 w-full border-0 bg-neutral-900"
          // The portal is dark: framed pages that follow prefers-color-scheme render dark too.
          style={{ colorScheme: 'dark' }}
          sandbox={tool.sandboxed ? SANDBOX : undefined}
        />
      ) : 'tab' in target ? (
        // A tool that opens in a new tab (another website), reached by its own address.
        <div className="flex-1 flex items-center justify-center p-8 text-center">
          <a
            href={target.tab}
            target="_blank"
            rel="noreferrer"
            className="inline-flex items-center gap-2 px-4 py-2 rounded-xl bg-sky-600 hover:bg-sky-500 text-white text-sm font-bold"
          >
            Open {tool.title} <ExternalLink className="w-4 h-4" />
          </a>
        </div>
      ) : (
        <div className="flex-1 flex items-center justify-center p-8 text-center text-sm text-neutral-500">
          This tool links to its own page, so there is nothing to show. Its link can be changed on Manage Player Tools.
        </div>
      )}
    </div>
  )
}
