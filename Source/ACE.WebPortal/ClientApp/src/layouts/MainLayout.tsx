import React, { ReactNode, useEffect, useState } from 'react';
import { Link, useLocation } from 'react-router-dom';
import { Dialog, DialogPanel } from '@headlessui/react';
import { Menu, X } from 'lucide-react';
import Sidebar from '../components/common/Sidebar';
import { PORTAL_ROUTES } from '../portalRoutes';
import { modPagePath, useModPages } from '../modPages';
import { useAuthStore } from '../store/useAuthStore';
import logo from '../assets/logo.svg';

interface MainLayoutProps {
  children: ReactNode;
}

/** The sidebar is always on screen from this width up; below it, it opens from the menu button. */
const WIDE_SCREEN = '(min-width: 1024px)';

const MainLayout: React.FC<MainLayoutProps> = ({ children }) => {
  const [menuOpen, setMenuOpen] = useState(false);
  const { pathname } = useLocation();
  const { pages: modPages } = useModPages();
  const isAuthenticated = useAuthStore(s => s.isAuthenticated);

  useEffect(() => setMenuOpen(false), [pathname]);

  // Rotating a tablet to landscape brings the sidebar back; the pop-out menu must not stay over it.
  useEffect(() => {
    const wide = window.matchMedia(WIDE_SCREEN);
    const onChange = () => { if (wide.matches) setMenuOpen(false); };
    wide.addEventListener('change', onChange);
    return () => wide.removeEventListener('change', onChange);
  }, []);

  // The longest matching path names the page (/audit/economy before /audit). Paths match in any case, like the routes.
  const path = pathname.toLowerCase();
  const title = PORTAL_ROUTES
    .filter(r => path === r.path.toLowerCase() || path.startsWith(`${r.path.toLowerCase()}/`))
    .sort((a, b) => b.path.length - a.path.length)[0]?.label
    ?? modPages.find(p => modPagePath(p).toLowerCase() === path)?.title
    ?? 'ILT Web Portal';

  return (
    <div className="flex h-screen supports-[height:100dvh]:h-dvh bg-neutral-900 text-neutral-100 font-sans">
      <div className="hidden lg:flex">
        <Sidebar />
      </div>

      <div className="flex-1 flex flex-col min-w-0">
        <header className="lg:hidden h-14 shrink-0 flex items-center gap-2 px-2 bg-neutral-950 border-b border-neutral-800">
          <button
            type="button"
            onClick={() => setMenuOpen(true)}
            aria-label="Open menu"
            aria-expanded={menuOpen}
            className="w-11 h-11 shrink-0 flex items-center justify-center rounded-lg text-neutral-300 hover:bg-neutral-800 cursor-pointer"
          >
            <Menu className="w-6 h-6" />
          </button>
          <img src={logo} alt="" className="w-6 h-6 object-contain" />
          <span className="font-bold text-white truncate">{title}</span>
          {!isAuthenticated && (
            <Link to="/characters" className="ml-auto shrink-0 px-3 py-2 rounded-lg bg-neutral-800 text-sm font-bold text-white">
              Sign in
            </Link>
          )}
        </header>

        <main className="flex-1 flex flex-col relative overflow-hidden min-h-0">
          {children}
        </main>
      </div>

      <Dialog aria-label="Menu" open={menuOpen} onClose={() => setMenuOpen(false)} className="relative z-[9000] lg:hidden">
        <div className="fixed inset-0 bg-black/70" aria-hidden="true" />
        <div className="fixed inset-0 flex">
          <DialogPanel className="flex h-full">
            <Sidebar onNavigate={() => setMenuOpen(false)} />
            <button
              type="button"
              onClick={() => setMenuOpen(false)}
              aria-label="Close menu"
              className="w-11 h-11 mt-1.5 ml-1 flex items-center justify-center rounded-lg text-white cursor-pointer"
            >
              <X className="w-6 h-6" />
            </button>
          </DialogPanel>
        </div>
      </Dialog>
    </div>
  );
};

export default MainLayout;
