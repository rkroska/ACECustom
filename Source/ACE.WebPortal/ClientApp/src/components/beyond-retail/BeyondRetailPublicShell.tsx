import { ReactNode } from 'react'
import { Link } from 'react-router-dom'
import logo from '../../assets/logo.svg'
import { SERVER_LINKS } from './links'

/**
 * Frame for guests on #/beyond-retail. It is the page we link from adverts, so it gets the whole screen and a slim
 * top bar to the pages a newcomer wants next.
 */
export default function BeyondRetailPublicShell({ children }: { children: ReactNode }) {
  return (
    <div className="h-screen supports-[height:100dvh]:h-dvh flex flex-col bg-neutral-950 text-neutral-100 font-sans">
      <header className="h-14 shrink-0 border-b border-neutral-800 bg-neutral-950/90 backdrop-blur flex items-center gap-4 px-4 md:px-8 z-20">
        <Link to="/beyond-retail" aria-label={SERVER_LINKS.serverName} className="flex items-center gap-2 min-w-0">
          <img src={logo} alt="" className="w-7 h-7 object-contain" />
          <span className="font-black tracking-tight text-white truncate hidden min-[480px]:inline">{SERVER_LINKS.serverName}</span>
        </Link>
        <nav className="ml-auto flex items-center gap-1 text-xs font-black whitespace-nowrap">
          <Link to="/how-to-play" className="px-2.5 py-1.5 rounded-lg text-violet-300 hover:text-white hover:bg-neutral-800">How to Play</Link>
          <Link to="/pets" className="px-2.5 py-1.5 rounded-lg text-neutral-400 hover:text-white hover:bg-neutral-800 hidden sm:inline">Pet Guide</Link>
          <Link to="/dressing-room" className="px-2.5 py-1.5 rounded-lg text-neutral-400 hover:text-white hover:bg-neutral-800 hidden sm:inline">Dressing Room</Link>
          <Link to="/recipes" className="px-2.5 py-1.5 rounded-lg text-neutral-400 hover:text-white hover:bg-neutral-800 hidden sm:inline">Recipes</Link>
          <Link to="/patch-notes" className="px-2.5 py-1.5 rounded-lg text-neutral-400 hover:text-white hover:bg-neutral-800">Patch Notes</Link>
          <Link to="/" className="px-3 py-1.5 rounded-lg bg-neutral-800 text-white hover:bg-neutral-700">Sign in</Link>
        </nav>
      </header>
      <main className="flex-1 relative overflow-hidden">{children}</main>
    </div>
  )
}
