import React, { useEffect, useMemo } from 'react';
import { create } from 'zustand';
import { NavLink, useLocation } from 'react-router-dom';
import { User, LogOut, ChevronDown, MessageCircle, Bug } from 'lucide-react';
import { useAuthStore } from '../../store/useAuthStore';
import { getRoleName } from '../../utils/auth';
import { cn } from '../../utils/cn';
import { ADMIN_HEADINGS, PLAYER_MENUS, PORTAL_ROUTES, PortalRouteDefinition, builtInAdminHeading } from '../../portalRoutes';
import { SERVER_LINKS } from '../beyond-retail/links';
import { ModPage, groupByHeading, headingKey, modPageIcon, modPagePath, useModPages } from '../../modPages';
import logo from '../../assets/logo.svg';
import { startFeedbackPolling, useNewFeedbackCount, useUnreadReplies } from '../feedback/shared';

const OPEN_PANELS_KEY = 'portal.menuPanels';
const STAFF_PANEL = 'staff';
/** Open until the visitor closes it, so a first visit is not a column of closed headings. */
const OPEN_AT_FIRST = 'player:' + headingKey(PLAYER_MENUS[0].label);

// Browsers that block site storage throw on access; the menu must still render, it just forgets the choice.
const readPanels = (): Record<string, boolean> => {
  try {
    const saved: unknown = JSON.parse(localStorage.getItem(OPEN_PANELS_KEY) ?? '{}');
    return saved && typeof saved === 'object' ? (saved as Record<string, boolean>) : {};
  } catch {
    return {};
  }
};

// Shared, because the fixed sidebar and the pop-out menu are separate copies of this component.
const useMenuPanels = create<{ panels: Record<string, boolean>; setPanel: (id: string, open: boolean) => void }>(set => ({
  panels: readPanels(),
  setPanel: (id, open) => set(state => {
    const panels = { ...state.panels, [id]: open };
    try { localStorage.setItem(OPEN_PANELS_KEY, JSON.stringify(panels)); } catch { /* not saved */ }
    return { panels };
  }),
}));

const Sidebar: React.FC<{ onNavigate?: () => void }> = ({ onNavigate }) => {
  const { user, logout, accessLevel, canAccessPage } = useAuthStore();
  const isStaff = accessLevel !== null && accessLevel > 0;
  const { pathname } = useLocation();

  const visibleRoutes = useMemo(
    () => PORTAL_ROUTES.filter(r => canAccessPage(r.key)),
    [canAccessPage, accessLevel]
  );

  const adminRoutes = visibleRoutes.filter(r => !r.menu);

  // New bug reports waiting for staff, checked again as they move around the portal.
  const staffReports = canAccessPage('feedback-admin');
  const { count: newReports, refresh: refreshReports } = useNewFeedbackCount();
  useEffect(() => {
    if (staffReports) refreshReports();
  }, [staffReports, pathname, refreshReports]);
  const reportBadge = staffReports ? newReports : 0;

  // Staff replies to the player's own reports that they have not opened.
  const { count: unreadReplies, refresh: refreshReplies } = useUnreadReplies();
  useEffect(() => {
    if (user) refreshReplies();
  }, [user, pathname, refreshReplies]);
  // Also while the visitor stays on one page.
  useEffect(startFeedbackPolling, []);

  // Pages added by server mods, already placed and ordered by the server (mod's registration, or Menu Layout).
  const { pages: modPages } = useModPages();
  const modSections = useMemo(
    () => groupByHeading(modPages.filter(p => p.area !== 'admin'), p => p.section),
    [modPages]
  );

  // The dashboard stands on its own above the panels.
  const dashboard = visibleRoutes.find(r => r.key === 'dashboard');

  // The player menu: the portal's groups, each followed by mod pages under the same heading, then the mods' own headings.
  const playerGroups = [
    ...PLAYER_MENUS.map(menu => ({
      label: menu.label,
      routes: visibleRoutes.filter(r => r.menu === menu.id && r !== dashboard),
      mods: modSections.find(([heading]) => headingKey(heading) === headingKey(menu.label))?.[1] ?? [],
    })),
    ...modSections
      .filter(([heading]) => !PLAYER_MENUS.some(m => headingKey(m.label) === headingKey(heading)))
      .map(([heading, pages]) => ({ label: heading, routes: [] as PortalRouteDefinition[], mods: pages })),
  ].filter(g => g.routes.length > 0 || g.mods.length > 0);

  // Staff Tools: each heading's built-in pages, then the mod pages placed there.
  const sections = useMemo(() => {
    const grouped = new Map<string, { routes: PortalRouteDefinition[]; mods: ModPage[] }>();
    const group = (name: string) => {
      if (!grouped.has(name)) grouped.set(name, { routes: [], mods: [] });
      return grouped.get(name)!;
    };
    for (const route of adminRoutes) group(route.section ?? 'Other').routes.push(route);
    for (const [heading, pages] of groupByHeading(modPages.filter(p => p.area === 'admin'), p => p.section)) {
      group(builtInAdminHeading(heading) ?? heading).mods.push(...pages);
    }
    // The portal's headings keep their places, even one that only a mod page is under here; added ones follow in order.
    const place = (name: string) => {
      const at = ADMIN_HEADINGS.indexOf(name);
      return at < 0 ? ADMIN_HEADINGS.length : at;
    };
    return Array.from(grouped.entries()).sort((a, b) => place(a[0]) - place(b[0]));
  }, [adminRoutes, modPages]);

  const holdsCurrentPage = (routes: PortalRouteDefinition[], mods: ModPage[]) =>
    routes.some(r => ownsPath(pathname, r.path)) || mods.some(p => pathname === modPagePath(p));

  // The panel holding the page you are on is always open; the others are as you left them.
  const { panels, setPanel } = useMenuPanels();
  const panelState = (id: string, current: boolean) => ({
    open: current || (panels[id] ?? id === OPEN_AT_FIRST),
    locked: current,
    onToggle: (open: boolean) => setPanel(id, open),
  });

  const onStaffPage = sections.some(([, { routes, mods }]) => holdsCurrentPage(routes, mods));
  const staff = panelState(STAFF_PANEL, onStaffPage);

  return (
    <div className="w-64 h-full bg-neutral-950 border-r border-neutral-800 flex flex-col z-10 shadow-2xl">
      <div className="h-14 lg:h-auto shrink-0 px-6 lg:py-6 border-b border-neutral-800 flex items-center gap-3">
        <div className="w-8 h-8 rounded-lg flex items-center justify-center overflow-hidden">
          <img src={logo} alt="ACE Logo" className="w-full h-full object-contain" />
        </div>
        <h1 className="font-bold text-lg tracking-tight text-white">ILT Web Portal</h1>
      </div>
      
      {/* Choosing the page you are already on does not change the route, so the pop-out menu closes on the click itself. */}
      <nav
        className="flex-1 min-h-0 p-3 overflow-y-auto custom-scrollbar"
        onClick={e => { if ((e.target as HTMLElement).closest('a')) onNavigate?.(); }}
      >
        {dashboard && (
          <div className="pb-3">
            <RouteItem route={dashboard} />
          </div>
        )}
        {playerGroups.map(group => (
          <NavPanel
            key={group.label}
            label={group.label}
            {...panelState('player:' + headingKey(group.label), holdsCurrentPage(group.routes, group.mods))}
          >
            {group.routes.map(route => <RouteItem key={route.key} route={route} />)}
            {group.mods.map(page => <ModPageItem key={`${page.mod}/${page.key}`} page={page} />)}
          </NavPanel>
        ))}

        {sections.length > 0 && (
          <>
            <div className="h-px bg-neutral-800 my-3 mx-2" />
            <button
              type="button"
              onClick={() => staff.onToggle(!staff.open)}
              disabled={staff.locked}
              aria-expanded={staff.open}
              className="w-full flex items-center justify-between px-4 py-2.5 rounded-xl text-[13px] font-black text-blue-400 uppercase tracking-[0.1em] hover:bg-neutral-900 disabled:hover:bg-transparent cursor-pointer disabled:cursor-default"
            >
              <span className="flex items-center gap-2">
                Staff Tools
                {!staff.open && <CountBadge count={reportBadge} />}
              </span>
              <ChevronDown className={cn('w-4 h-4 transition-transform', staff.open && 'rotate-180', staff.locked && 'opacity-30')} />
            </button>

            {staff.open && (
              <div className="pl-2">
                {sections.map(([section, { routes, mods }]) => (
                  <NavPanel
                    key={section}
                    label={section}
                    {...panelState('admin:' + headingKey(section), holdsCurrentPage(routes, mods))}
                    badge={routes.some(r => r.key === 'feedback-admin') ? reportBadge : 0}
                  >
                    {routes.map(route => (
                      <RouteItem key={route.key} route={route} badge={route.key === 'feedback-admin' ? reportBadge : 0} />
                    ))}
                    {mods.map(page => <ModPageItem key={`${page.mod}/${page.key}`} page={page} />)}
                  </NavPanel>
                ))}
              </div>
            )}
          </>
        )}
      </nav>

      <div className="shrink-0 p-3 border-t border-neutral-800 space-y-2">
        {user ? (
          <div className="flex items-center gap-3 px-2 py-1">
            <div className="w-10 h-10 rounded-full bg-blue-600/20 border border-blue-500/30 flex items-center justify-center text-blue-400 font-bold text-sm tracking-tighter">
              {user.substring(0, 2).toUpperCase()}
            </div>
            <div className="flex flex-col min-w-0">
              <span className="text-sm font-semibold text-white truncate leading-tight">{user}</span>
              {isStaff && (
                <span className="text-[10px] text-blue-400/80 font-bold uppercase tracking-wider">
                  {getRoleName(accessLevel!)}
                </span>
              )}
            </div>
          </div>
        ) : (
          <div className="flex items-center gap-3 px-2 py-1">
            <div className="w-10 h-10 rounded-full bg-neutral-800 border border-neutral-700 flex items-center justify-center text-neutral-400 font-bold text-sm">
              <User className="w-4 h-4" />
            </div>
            <div className="flex flex-col min-w-0">
              <span className="text-sm font-semibold text-neutral-300 truncate leading-tight">Guest</span>
              <span className="text-[10px] text-neutral-500 font-bold uppercase tracking-wider">Public Access</span>
            </div>
          </div>
        )}

        <div className="space-y-1">
          {user && (
            <NavLink
              to="/feedback"
              end
              // The report form fills in the page you came from.
              state={pathname.startsWith('/feedback') ? undefined : { from: pathname }}
              onClick={onNavigate}
              className={({ isActive }) => cn(
                'w-full flex items-center gap-3 px-4 py-2.5 rounded-xl',
                isActive ? 'bg-blue-600 text-white' : 'text-neutral-400 hover:bg-neutral-800 hover:text-neutral-200'
              )}
            >
              <Bug className="w-4 h-4" />
              <span className="text-sm font-medium">Report a bug</span>
              <span className="ml-auto"><CountBadge count={unreadReplies} label="Unread replies" /></span>
            </NavLink>
          )}
          <a
            href={SERVER_LINKS.discordUrl}
            target="_blank"
            rel="noopener noreferrer"
            className="w-full flex items-center gap-3 px-4 py-2.5 rounded-xl text-neutral-400 hover:bg-neutral-800 hover:text-neutral-200"
          >
            <MessageCircle className="w-4 h-4" />
            <span className="text-sm font-medium">Discord</span>
          </a>
          {user ? (
            <button 
              onClick={() => logout()}
              className="w-full flex items-center gap-3 px-4 py-2.5 rounded-xl text-neutral-500 hover:bg-red-500/10 hover:text-red-500 transition-all duration-200 group"
            >
              <LogOut className="w-4 h-4 group-hover:scale-110 transition-transform" />
              <span className="text-sm font-medium">Log out</span>
            </button>
          ) : (
            <NavLink 
              to="/characters"
              onClick={onNavigate}
              className="w-full flex items-center gap-3 px-4 py-2.5 rounded-xl text-neutral-400 hover:bg-blue-600/20 hover:text-blue-400 transition-all duration-200 group"
            >
              <User className="w-4 h-4 group-hover:scale-110 transition-transform" />
              <span className="text-sm font-medium">Sign in</span>
            </NavLink>
          )}
        </div>
      </div>
    </div>
  );
};

const pathMatches = (pathname: string, path: string) => pathname === path || pathname.startsWith(`${path}/`);

/** A nested portal route (e.g. /audit/pyreals under /audit) belongs to itself, not to its parent's panel. */
const ownsPath = (pathname: string, path: string) =>
  pathMatches(pathname, path)
  && !PORTAL_ROUTES.some(r => r.path !== path && r.path.startsWith(`${path}/`) && pathMatches(pathname, r.path));

const CountBadge: React.FC<{ count: number; label?: string }> = ({ count, label = 'New reports' }) =>
  count > 0 ? (
    <span className="px-1.5 min-w-[1.25rem] text-center rounded-full bg-amber-500 text-neutral-950 text-[10px] font-black leading-5 tracking-normal">
      <span className="sr-only">{label}: </span>
      {count > 99 ? '99+' : count}
    </span>
  ) : null;

const SidebarItem: React.FC<{ to: string; icon: React.ReactNode; label: string; badge?: number }> = ({ to, icon, label, badge = 0 }) => {
  const { pathname } = useLocation();
  // A nested portal route (e.g. /audit/pyreals under /audit) owns the highlight; the parent item stays inactive.
  const nestedRouteActive = PORTAL_ROUTES.some(
    r => r.path !== to && r.path.startsWith(`${to}/`) && pathMatches(pathname, r.path)
  );

  return (
    <NavLink
      to={to}
      className={({ isActive }) => cn(
        "w-full flex items-center gap-3 px-4 py-2.5 rounded-xl transition-all duration-200",
        isActive && !nestedRouteActive
          ? "bg-blue-600 text-white shadow-lg shadow-blue-600/20"
          : "text-neutral-400 hover:bg-neutral-800 hover:text-neutral-200"
      )}
    >
      {({ isActive }) => (
        <>
          <div className={cn(isActive && !nestedRouteActive ? 'text-white' : 'text-neutral-500')}>
            {icon}
          </div>
          <span className="text-sm font-medium">{label}</span>
          {badge > 0 && <span className="ml-auto"><CountBadge count={badge} /></span>}
        </>
      )}
    </NavLink>
  );
};

const RouteItem: React.FC<{ route: PortalRouteDefinition; badge?: number }> = ({ route, badge }) => {
  const Icon = route.icon;
  return <SidebarItem to={route.path} icon={Icon ? <Icon className="w-4 h-4" /> : null} label={route.label} badge={badge} />;
};

const ModPageItem: React.FC<{ page: ModPage }> = ({ page }) => {
  const Icon = modPageIcon(page.icon);
  return <SidebarItem to={modPagePath(page)} icon={<Icon className="w-4 h-4" />} label={page.title} />;
};

const NavPanel: React.FC<{
  label: string;
  open: boolean;
  locked: boolean;
  onToggle: (open: boolean) => void;
  badge?: number;
  children: React.ReactNode;
}> = ({ label, open, locked, onToggle, badge = 0, children }) => (
  <div>
    <button
      type="button"
      onClick={() => onToggle(!open)}
      disabled={locked}
      aria-expanded={open}
      className="w-full flex items-center justify-between gap-2 px-4 py-2.5 rounded-xl text-[11px] font-bold text-neutral-400 uppercase tracking-[0.15em] text-left hover:bg-neutral-900 hover:text-neutral-200 disabled:hover:bg-transparent disabled:text-white cursor-pointer disabled:cursor-default"
    >
      <span className="min-w-0 truncate">{label}</span>
      {!open && <span className="ml-auto"><CountBadge count={badge} /></span>}
      <ChevronDown className={cn('w-4 h-4 shrink-0 transition-transform', open && 'rotate-180', locked && 'opacity-30')} />
    </button>
    {open && <div className="space-y-0.5 pb-2">{children}</div>}
  </div>
);

export default Sidebar;
