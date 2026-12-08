import React, { useState } from 'react';
import { Link } from 'react-router-dom';
import { SERVER_LINKS } from './beyond-retail/links';
import { useAuthStore } from '../store/useAuthStore';
import { X } from 'lucide-react';
import logo from '../assets/logo.svg';

/** `siteLinks` is off in the sign-in overlay on a mod page, where leaving would lose the way back. */
const LoginPage: React.FC<{ siteLinks?: boolean }> = ({ siteLinks = true }) => {
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const { login, isLoading, error, clearError } = useAuthStore();

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (username.trim() && password.trim()) {
      await login(username, password);
    }
  };

  return (
    <div className="h-screen supports-[height:100dvh]:h-dvh overflow-y-auto bg-neutral-950 flex flex-col items-center p-4 font-sans text-neutral-100">
      <div className="w-full max-w-md my-auto">
        {/* Logo and Header */}
        <div className="flex flex-col items-center mb-6 sm:mb-12">
          <div className="w-28 h-28 sm:w-48 sm:h-48 relative">
            <img src={logo} alt="ACE Logo" className="w-full h-full object-contain" />
          </div>
        </div>

        {/* Login Card */}
        <div className="bg-neutral-900/50 backdrop-blur-xl border border-neutral-800 p-6 sm:p-8 rounded-3xl shadow-2xl">
          <form onSubmit={handleSubmit} className="space-y-6">
            {error && (
              <div 
                role="alert"
                className="bg-red-500/10 border border-red-500/50 text-red-500 px-4 py-3 rounded-xl text-sm font-medium animate-in fade-in slide-in-from-top-1 duration-200 flex items-center justify-between gap-2"
              >
                <span className="flex-1">{error}</span>
                <button
                  type="button"
                  onClick={clearError}
                  aria-label="Dismiss error"
                  className="shrink-0 p-1 hover:bg-red-500/20 rounded-lg transition-colors focus:outline-none focus:ring-2 focus:ring-red-500/40"
                >
                  <X className="w-4 h-4" />
                </button>
              </div>
            )}

            <div>
              <label 
                htmlFor="username"
                className="block text-xs font-semibold uppercase tracking-wider text-neutral-500 mb-2 ml-1"
              >
                Username
              </label>
              <input
                id="username"
                type="text"
                value={username}
                onChange={(e) => setUsername(e.target.value)}
                disabled={isLoading}
                autoComplete="username"
                className="w-full bg-neutral-950 border border-neutral-800 rounded-xl px-4 py-3 text-neutral-100 focus:outline-none focus:ring-2 focus:ring-blue-600/50 focus:border-blue-600 transition-all font-medium disabled:opacity-50"
                placeholder="Enter username"
                required
              />
            </div>

            <div>
              <label 
                htmlFor="password"
                className="block text-xs font-semibold uppercase tracking-wider text-neutral-500 mb-2 ml-1"
              >
                Password
              </label>
              <input
                id="password"
                type="password"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
                disabled={isLoading}
                autoComplete="current-password"
                className="w-full bg-neutral-950 border border-neutral-800 rounded-xl px-4 py-3 text-neutral-100 focus:outline-none focus:ring-2 focus:ring-blue-600/50 focus:border-blue-600 transition-all font-medium disabled:opacity-50"
                placeholder="••••••••"
                required
              />
            </div>


            <button
              type="submit"
              disabled={isLoading}
              className="w-full bg-blue-600 hover:bg-blue-500 text-white font-bold py-4 rounded-xl shadow-lg shadow-blue-900/20 active:scale-[0.98] transition-all duration-200 disabled:bg-neutral-800 disabled:text-neutral-500 disabled:shadow-none relative overflow-hidden"
            >
              {isLoading ? (
                <div className="flex items-center justify-center gap-2">
                  <div className="w-4 h-4 border-2 border-neutral-500 border-t-white rounded-full animate-spin" />
                  <span>Authenticating...</span>
                </div>
              ) : (
                'Sign In'
              )}
            </button>
          </form>
        </div>

        {siteLinks && (
          <div className="mt-6 text-center space-y-3">
            <Link to="/how-to-play" className="block w-full bg-violet-600 hover:bg-violet-500 text-white font-bold py-3 rounded-xl">
              New here? How to play
            </Link>
            <nav className="flex flex-wrap justify-center gap-x-5 gap-y-1 text-sm font-semibold text-neutral-400">
              <Link to="/beyond-retail" className="py-2 hover:text-white">What is different</Link>
              <Link to="/patch-notes" className="py-2 hover:text-white">Patch notes</Link>
              <a href={SERVER_LINKS.discordUrl} target="_blank" rel="noopener noreferrer" className="py-2 hover:text-white">Discord</a>
            </nav>
          </div>
        )}
      </div>
    </div>
  );
};

export default LoginPage;
