/**
 * HashRouter navigation helper.
 *
 * We use `HashRouter` in `main.tsx`, so navigation is driven by `location.hash`.
 * This utility normalizes input paths to the `#/path` format expected by React Router.
 */
let returnAfterLogin: string | null = null

/** Where the next sign-in should land instead of the character list (a portal path such as /mod/x/y). */
export function setLoginReturn(path: string | null) {
  returnAfterLogin = path && path.startsWith('/') && !path.startsWith('//') ? path : null
}

/** The path set by setLoginReturn, once; null when none was set. */
export function takeLoginReturn(): string | null {
  const path = returnAfterLogin
  returnAfterLogin = null
  return path
}

export function resetPortalHash(path: string) {
  const trimmed = (path ?? '').trim();
  const withoutHash = trimmed.startsWith('#') ? trimmed.slice(1) : trimmed;
  const normalizedPath = withoutHash.startsWith('/') ? withoutHash : `/${withoutHash}`;
  (globalThis as any).location.hash = `#${normalizedPath}`;
}
