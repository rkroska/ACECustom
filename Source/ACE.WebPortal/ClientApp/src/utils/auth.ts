/**
 * Shared authentication utilities for role mapping and access levels.
 */
export const getRoleName = (level: number): string => {
  switch (level) {
    case 1: return 'Advocate';
    case 2: return 'Sentinel';
    case 3: return 'Envoy';
    case 4: return 'Developer';
    case 5: return 'Admin';
    default: return 'Player';
  }
};

/** Matches PortalAccessManager.DefaultRestrictedPageMinLevel on the server. */
export const DEFAULT_RESTRICTED_PAGE_MIN_LEVEL = 4;

export const canAccessPage = (userLevel: number | null, pageAccess: Record<string, boolean> | null, pageKey: string): boolean => {
  // Player Tools is open to everyone; the server lists only the tools each login may see (PlayerToolsController).
  if (pageKey === 'how-to-play' || pageKey === 'map' || pageKey === 'pet-breeding' || pageKey === 'pet-guide' || pageKey === 'player-tools' || pageKey === 'dressing-room' || pageKey === 'active-bonuses' || pageKey === 'beyond-retail' || pageKey === 't11-guide' || pageKey === 'recipes' || pageKey === 'patch-notes' || pageKey === 'market') return true;
  if (userLevel === null) return false;
  // Every signed-in visitor has a dashboard; each card checks its own page.
  if (pageKey === 'dashboard') return true;
  // Anyone signed in can report a bug and see their own reports.
  if (pageKey === 'feedback') return true;
  // Admins only, whatever Portal Security says: the server fixes it too (ModMenuLayoutController).
  if (pageKey === 'menu-layout') return userLevel === 5;
  if (pageAccess && pageKey in pageAccess) return pageAccess[pageKey];
  // Fallback when server has not sent pageAccess (older build)
  if (pageKey === 'characters' || pageKey === 'leaderboards' || pageKey === 'bag-tester') return true;
  if (pageKey === 'patch-notes-admin') return userLevel >= DEFAULT_RESTRICTED_PAGE_MIN_LEVEL;
  return userLevel >= DEFAULT_RESTRICTED_PAGE_MIN_LEVEL;
};
