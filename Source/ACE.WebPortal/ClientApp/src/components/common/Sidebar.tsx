import React, { useMemo } from 'react';
import { NavLink, useLocation } from 'react-router-dom';
import { User, LogOut } from 'lucide-react';
import { useAuthStore } from '../../store/useAuthStore';
import { getRoleName } from '../../utils/auth';
import { cn } from '../../utils/cn';
import { PORTAL_ROUTES, PortalRouteDefinition } from '../../portalRoutes';
import { MOD_PAGES_SECTION, ModPage, modPageIcon, modPagePath, useModPages } from '../../modPages';
import logo from '../../assets/logo.svg';

const Sidebar: React.FC = () => {
  const { user, logout, accessLevel, canAccessPage } = useAuthStore();
  const isStaff = accessLevel !== null && accessLevel > 0;

  const visibleRoutes = useMemo(
    () => PORTAL_ROUTES.filter(r => canAccessPage(r.key)),
    [canAccessPage, accessLevel]
  );

  const charactersRoute = visibleRoutes.find(r => r.key === 'characters');
  const leaderboardsRoute = visibleRoutes.find(r => r.key === 'leaderboards');
  const petGuideRoute = visibleRoutes.find(r => r.key === 'pet-guide');
  const dressingRoomRoute = visibleRoutes.find(r => r.key === 'dressing-room');
  const topLevelKeys = ['characters', 'leaderboards', 'pet-guide', 'dressing-room'];
  const adminRoutes = visibleRoutes.filter(r => !topLevelKeys.includes(r.key));

  // Pages added by server mods, grouped by the section each names (default "Community").
  const { pages: modPages } = useModPages();
  const modSections = useMemo(() => {
    const grouped = new Map<string, ModPage[]>();
    for (const page of modPages) {
      const section = page.section || MOD_PAGES_SECTION;
      if (!grouped.has(section)) grouped.set(section, []);
      grouped.get(section)!.push(page);
    }
    return Array.from(grouped.entries());
  }, [modPages]);

  const sections = useMemo(() => {
    const grouped = new Map<string, PortalRouteDefinition[]>();
    for (const route of adminRoutes) {
      const section = route.section ?? 'Other';
      if (!grouped.has(section)) grouped.set(section, []);
      grouped.get(section)!.push(route);
    }
    return Array.from(grouped.entries());
  }, [adminRoutes]);

  return (
    <div className="w-64 bg-neutral-950 border-r border-neutral-800 flex flex-col z-10 shadow-2xl">
      <div className="p-6 border-b border-neutral-800 flex items-center gap-3">
        <div className="w-8 h-8 rounded-lg flex items-center justify-center overflow-hidden">
          <img src={logo} alt="ACE Logo" className="w-full h-full object-contain" />
        </div>
        <h1 className="font-bold text-lg tracking-tight text-white">ILT Web Portal</h1>
      </div>
      
      <nav className="flex-1 p-4 space-y-2 overflow-y-auto custom-scrollbar">
        {charactersRoute && (
          <SidebarItem to={charactersRoute.path} icon={<User className="w-4 h-4" />} label={charactersRoute.label} />
        )}
        {leaderboardsRoute && (
          <SidebarItem to={leaderboardsRoute.path} icon={(() => {
            const Icon = leaderboardsRoute.icon;
            return Icon ? <Icon className="w-4 h-4" /> : null;
          })()} label={leaderboardsRoute.label} />
        )}
        {petGuideRoute && (
          <SidebarItem to={petGuideRoute.path} icon={(() => {
            const Icon = petGuideRoute.icon;
            return Icon ? <Icon className="w-4 h-4" /> : null;
          })()} label={petGuideRoute.label} />
        )}
        {dressingRoomRoute && (
          <SidebarItem to={dressingRoomRoute.path} icon={(() => {
            const Icon = dressingRoomRoute.icon;
            return Icon ? <Icon className="w-4 h-4" /> : null;
          })()} label={dressingRoomRoute.label} />
        )}

        {modSections.map(([section, pages]) => (
          <div key={`mod-${section}`}>
            <NavSection label={section} />
            <div className="space-y-1">
              {pages.map(page => {
                const Icon = modPageIcon(page.icon);
                return (
                  <SidebarItem
                    key={`${page.mod}/${page.key}`}
                    to={modPagePath(page)}
                    icon={<Icon className="w-4 h-4" />}
                    label={page.title}
                  />
                );
              })}
            </div>
          </div>
        ))}

        {sections.length > 0 && (
          <>
            <div className="h-px bg-neutral-800/50 my-6 mx-2" />
            <div className="mt-10 mb-4 px-4">
              <h2 className="text-[14px] font-black text-blue-400 uppercase tracking-[0.1em]">
                Admin Tools
              </h2>
            </div>

            {sections.map(([section, routes]) => (
              <div key={section}>
                <NavSection label={section} />
                <div className="space-y-1">
                  {routes.map(route => {
                    const Icon = route.icon;
                    return (
                      <SidebarItem
                        key={route.key}
                        to={route.path}
                        icon={Icon ? <Icon className="w-4 h-4" /> : null}
                        label={route.label}
                      />
                    );
                  })}
                </div>
              </div>
            ))}
          </>
        )}
      </nav>
      
      <div className="p-4 border-t border-neutral-800 space-y-5">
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

        <div className="space-y-3">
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
              className="w-full flex items-center gap-3 px-4 py-2.5 rounded-xl text-neutral-400 hover:bg-blue-600/20 hover:text-blue-400 transition-all duration-200 group"
            >
              <User className="w-4 h-4 group-hover:scale-110 transition-transform" />
              <span className="text-sm font-medium">Sign in</span>
            </NavLink>
          )}
          
          <div className="flex items-center gap-2 text-[10px] text-neutral-600 px-4 uppercase tracking-[0.2em] font-bold">
            <div className="w-1.5 h-1.5 rounded-full bg-green-500 shadow-[0_0_8px_rgba(34,197,94,0.5)]"></div>
            Server Status: <span className="text-green-500/80">Online</span>
          </div>
        </div>
      </div>
    </div>
  );
};

const pathMatches = (pathname: string, path: string) => pathname === path || pathname.startsWith(`${path}/`);

const SidebarItem: React.FC<{ to: string; icon: React.ReactNode; label: string }> = ({ to, icon, label }) => {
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
        </>
      )}
    </NavLink>
  );
};

const NavSection: React.FC<{ label: string; className?: string }> = ({ label, className }) => (
  <div className={cn("mt-8 mb-3 px-4 flex items-center gap-2", className)}>
    <h3 className="text-[10px] font-bold text-neutral-500 uppercase tracking-[0.2em] whitespace-nowrap">
      {label}
    </h3>
    <div className="h-px bg-neutral-800 flex-1 opacity-30" />
  </div>
);

export default Sidebar;
