import React from 'react'
import { useParams } from 'react-router-dom'
import { Activity, ExternalLink, Puzzle } from 'lucide-react'
import { useModPages } from '../../modPages'

/**
 * A mod's page (ACE.Server.Web.ModWeb) shown inside the portal. The page is the mod's own file at /mods/<mod>/...,
 * framed under the portal's menu. Same origin, so it carries the portal login cookie to the mod's /api/mods calls.
 */
const ModPageFrame: React.FC = () => {
  const { mod, key } = useParams()
  const { pages, loaded, failed } = useModPages()
  const page = pages.find(p => p.mod === mod && p.key === key)

  if (!page) {
    return (
      <div className="flex-1 flex items-center justify-center p-8 text-center">
        {/* While a refresh is failing, a missing page may only be missing from the old list. */}
        {loaded && !failed ? (
          <div className="max-w-md">
            <Puzzle className="w-10 h-10 text-neutral-600 mx-auto mb-4" />
            <h2 className="text-white font-bold mb-2">Page not available</h2>
            <p className="text-neutral-500 text-sm">This page comes from a server mod that is not running right now, or your login cannot see it.</p>
          </div>
        ) : (
          <div>
            <Activity className="w-8 h-8 text-blue-500 animate-spin opacity-50 mx-auto" />
            {failed && <p className="text-neutral-500 text-sm mt-4">Could not load the page list. Trying again...</p>}
          </div>
        )}
      </div>
    )
  }

  return (
    <div className="flex-1 flex flex-col min-h-0">
      <div className="flex items-center justify-between gap-4 px-6 py-3 border-b border-neutral-800 bg-neutral-950/60">
        <h1 className="text-sm font-bold text-white tracking-tight truncate">{page.title}</h1>
        <a
          href={page.url}
          target="_blank"
          rel="noreferrer"
          className="flex items-center gap-1.5 text-xs text-neutral-500 hover:text-neutral-300 whitespace-nowrap"
        >
          Open on its own <ExternalLink className="w-3.5 h-3.5" />
        </a>
      </div>
      <iframe
        key={page.url}
        src={page.url}
        title={page.title}
        className="flex-1 w-full border-0 bg-neutral-900"
        // The portal is dark: framed pages that follow prefers-color-scheme render dark too.
        style={{ colorScheme: 'dark' }}
      />
    </div>
  )
}

export default ModPageFrame
