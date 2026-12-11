export function isPublicPatchNotesPath(pathname: string): boolean {
  if (pathname === '/patch-notes') return true
  if (!pathname.startsWith('/patch-notes/')) return false
  // Only the manage page itself is staff-only; a note whose slug starts with "manage" stays public.
  return pathname !== '/patch-notes/manage' && !pathname.startsWith('/patch-notes/manage/')
}
