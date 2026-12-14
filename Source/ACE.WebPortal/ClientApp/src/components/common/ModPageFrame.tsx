import React, { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useParams } from 'react-router-dom'
import { Activity, ExternalLink, LogIn, Puzzle, RefreshCw } from 'lucide-react'
import { retryModPages, useModPages } from '../../modPages'
import { useAuthStore } from '../../store/useAuthStore'
import { setLoginReturn } from '../../utils/portalNavigation'
import LoginPage from '../LoginPage'

/** Failed requests in a row (with no list yet) after which the spinner gives way to an error and a Retry button. */
const SPIN_LIMIT = 3

/**
 * A mod's page (ACE.Server.Web.ModWeb) shown inside the portal. The page is the mod's own file at /mods/<mod>/...,
 * framed under the portal's menu. Same origin, so it carries the portal login cookie to the mod's /api/mods calls.
 */
const ModPageFrame: React.FC = () => {
  const { mod, key } = useParams()
  const { pages, loaded, failed, failures, gaveUp } = useModPages()
  const isAuthenticated = useAuthStore(s => s.isAuthenticated)
  const [signingIn, setSigningIn] = useState(false)
  const loginPending = useAuthStore(s => s.isLoading)
  const page = pages.find(p => p.mod === mod && p.key === key)

  // Another mod page in the same frame (Back from one to the other) closes a sign-in opened for the old one.
  const route = `${mod}/${key}`
  const [seenRoute, setSeenRoute] = useState(route)
  if (route !== seenRoute) {
    setSeenRoute(route)
    setSigningIn(false)
  }

  // Leaving the page any way at all (Back, a link, another mod page) drops the sign-in return path and a stale login error.
  useEffect(() => () => {
    setLoginReturn(null)
    useAuthStore.getState().clearError()
  }, [mod, key])

  // Sign in over the page; the sign-in lands back here (setLoginReturn), where the list is fetched for the new login. The
  // page stays mounted underneath, so the button that opened the form is still there to take focus back when it closes.
  // It stays up, whatever the page list does meanwhile, until it is dismissed or the sign-in succeeds.
  const dismissSignIn = () => { setLoginReturn(null); useAuthStore.getState().clearError(); setSigningIn(false) }
  const overlay = signingIn && !isAuthenticated && (
    <SignInOverlay onDismiss={loginPending ? undefined : dismissSignIn}>
      <LoginPage siteLinks={false} />
      <button
        onClick={dismissSignIn}
        // leaving while a sign-in is on its way would drop the return path and land it on the character list
        disabled={loginPending}
        className="fixed top-4 right-4 px-3 py-1.5 rounded-lg text-xs font-bold text-neutral-400 hover:text-white bg-neutral-900 border border-neutral-800 cursor-pointer disabled:opacity-50 disabled:cursor-default"
      >
        Back to the page
      </button>
    </SignInOverlay>
  )

  if (!page) {
    const signIn = () => { setLoginReturn(`/mod/${mod}/${key}`); setSigningIn(true) }
    const retry = (
      <button onClick={retryModPages} className="inline-flex items-center gap-1.5 mt-4 px-3 py-1.5 rounded-lg text-xs font-bold text-white bg-neutral-800 hover:bg-neutral-700 cursor-pointer">
        <RefreshCw className="w-3.5 h-3.5" /> Retry
      </button>
    )

    let body: React.ReactNode
    if (loaded) {
      // A list was loaded for this login and the page is not on it. A refresh that failed since does not change that.
      body = (
        <div className="max-w-md">
          <Puzzle className="w-10 h-10 text-neutral-600 mx-auto mb-4" />
          <h2 className="text-white font-bold mb-2">Page not available</h2>
          <p className="text-neutral-500 text-sm">
            {isAuthenticated
              ? 'This page comes from a server mod that is not running right now, or your login cannot see it.'
              : 'This page comes from a server mod that is not running right now, or it needs you to sign in.'}
          </p>
          {!isAuthenticated && (
            <button onClick={signIn} className="inline-flex items-center gap-1.5 mt-4 px-3 py-1.5 rounded-lg text-xs font-bold text-white bg-blue-600 hover:bg-blue-500 cursor-pointer">
              <LogIn className="w-3.5 h-3.5" /> Sign in to view this page
            </button>
          )}
          {failed && <div>{retry}</div>}
        </div>
      )
    } else if (failed && (gaveUp || failures >= SPIN_LIMIT)) {
      body = (
        <div className="max-w-md">
          <Puzzle className="w-10 h-10 text-neutral-600 mx-auto mb-4" />
          <h2 className="text-white font-bold mb-2">Could not load mod pages</h2>
          <p className="text-neutral-500 text-sm">
            {gaveUp ? 'This server does not offer mod pages.' : 'The server did not answer. It may be restarting.'}
          </p>
          {retry}
        </div>
      )
    } else {
      body = (
        <div>
          <Activity className="w-8 h-8 text-blue-500 animate-spin opacity-50 mx-auto" />
          {failed && <p className="text-neutral-500 text-sm mt-4">Could not load the page list. Trying again...</p>}
        </div>
      )
    }

    return <><div className="flex-1 flex items-center justify-center p-8 text-center">{body}</div>{overlay}</>
  }

  // Same shape as the return above (content, then overlay), so a page turning up mid sign-in keeps the form as it is.
  return (
    <>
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
      {overlay}
    </>
  )
}

/**
 * The sign-in form over the page, as a modal: drawn outside the app root, which goes inert while it is open (so Tab can't
 * reach the menu behind it), with focus moved to the form and given back to what had it when it closes.
 */
const SignInOverlay: React.FC<{ children: React.ReactNode; onDismiss?: () => void }> = ({ children, onDismiss }) => {
  const ref = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const opener = document.activeElement as HTMLElement | null
    const root = document.getElementById('root')
    root?.setAttribute('inert', '')
    ref.current?.querySelector<HTMLElement>('input, button')?.focus()
    return () => {
      root?.removeAttribute('inert')
      if (opener?.isConnected) opener.focus()
    }
  }, [])
  // Tab past the last control comes back to the first, and Shift+Tab before the first goes to the last, instead of
  // leaving for the browser's own toolbar.
  // Escape closes it like "Back to the page" does, except while a sign-in is on its way (onDismiss is unset then).
  const wrapTab = (e: React.KeyboardEvent) => {
    if (e.key === 'Escape' && onDismiss) { e.preventDefault(); onDismiss(); return }
    if (e.key !== 'Tab' || !ref.current) return
    const items = Array.from(ref.current.querySelectorAll<HTMLElement>(
      'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])',
    ))
    if (items.length === 0) return
    const first = items[0], last = items[items.length - 1]
    if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus() }
    else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus() }
  }
  return createPortal(
    <div ref={ref} role="dialog" aria-modal="true" aria-label="Sign in" onKeyDown={wrapTab} className="fixed inset-0 z-50 overflow-y-auto">
      {children}
    </div>,
    document.body,
  )
}

export default ModPageFrame
