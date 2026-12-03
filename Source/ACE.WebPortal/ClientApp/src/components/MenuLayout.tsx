import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { Activity, ArrowDown, ArrowUp, LayoutList, RotateCcw, Save } from 'lucide-react';
import PageHeader from './common/PageHeader';
import { api } from '../services/api';
import { getRoleName } from '../utils/auth';
import { ModMenuArea, modPageIcon, reloadModPages } from '../modPages';
import { builtInAdminHeading } from '../portalRoutes';
import {
  Draft, LayoutPage, LayoutResponse, MAX_HEADING_LENGTH, arrange, canShiftHeading, changeFrom, draftFrom,
  headingChoices, movePage, resetEverything, resetPage, shiftHeading, shiftPage,
} from '../menuLayout';

const ENDPOINT = '/api/mod-menu-layout';

const AREAS: { area: ModMenuArea; label: string }[] = [
  { area: 'player', label: 'Player menu' },
  { area: 'admin', label: 'Admin Tools' },
];

const audience = (minAccess: number | null) => {
  if (minAccess === null) return 'Everyone, including guests';
  if (minAccess <= 0) return 'Any signed-in player';
  return minAccess >= 5 ? 'Admin only' : `${getRoleName(minAccess)} and higher`;
};

const buttonClass =
  'inline-flex items-center gap-1.5 px-3 py-2 rounded-xl text-xs font-bold uppercase tracking-widest border border-neutral-700 bg-neutral-800 hover:bg-neutral-700 disabled:opacity-40 disabled:cursor-not-allowed transition-all';

const MenuLayout: React.FC = () => {
  const [saved, setSaved] = useState<LayoutResponse | null>(null);
  const [draft, setDraft] = useState<Draft | null>(null);
  const [isLoading, setIsLoading] = useState(true);
  const [isSaving, setIsSaving] = useState(false);
  // A failed reload leaves the draft on screen, but it can't be edited until a load succeeds.
  const [loadFailed, setLoadFailed] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const apply = useCallback((data: LayoutResponse) => {
    setSaved(data);
    setDraft(draftFrom(data));
  }, []);

  const load = useCallback(async () => {
    setIsLoading(true);
    setError(null);
    setNotice(null);
    try {
      const data = await api.get<LayoutResponse>(ENDPOINT);
      if (data) apply(data);
      setLoadFailed(false);
    } catch (err) {
      setLoadFailed(true);
      setError(err instanceof Error ? err.message : 'Failed to load the menu layout.');
    } finally {
      setIsLoading(false);
    }
  }, [apply]);

  useEffect(() => { load(); }, [load]);

  const change = useMemo(() => (saved && draft ? changeFrom(saved, draft) : null), [saved, draft]);

  useEffect(() => {
    if (!change) return;
    const warn = (e: BeforeUnloadEvent) => e.preventDefault();
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [change]);

  const save = async () => {
    if (!change) return;
    setIsSaving(true);
    setError(null);
    setNotice(null);
    try {
      const data = await api.put<LayoutResponse>(ENDPOINT, change);
      if (data) apply(data);
      reloadModPages();
      setNotice('Saved. Other open browsers see it after a refresh.');
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to save the menu layout.');
    } finally {
      setIsSaving(false);
    }
  };

  const edit = (next: (d: Draft) => Draft) => {
    setNotice(null);
    setDraft(d => (d ? next(d) : d));
  };

  if (isLoading) {
    return (
      <div className="flex-1 flex items-center justify-center min-h-[400px] bg-neutral-900">
        <Activity className="w-8 h-8 text-blue-500 animate-spin" />
      </div>
    );
  }

  return (
    <div className="flex-1 overflow-y-auto custom-scrollbar bg-neutral-900 text-neutral-100 p-8">
      <div className="max-w-4xl mx-auto">
        <PageHeader title="Menu Layout" icon={LayoutList}>
          <button type="button" className={buttonClass} onClick={load} disabled={isSaving}>
            {change && !loadFailed ? 'Discard changes' : 'Reload'}
          </button>
          <button
            type="button"
            className={buttonClass}
            onClick={() => edit(resetEverything)}
            disabled={!draft || isSaving || loadFailed}
          >
            <RotateCcw className="w-3.5 h-3.5" /> Reset all
          </button>
          <button
            type="button"
            className={`${buttonClass} !bg-blue-600 !border-blue-500 hover:!bg-blue-500`}
            onClick={save}
            disabled={!change || isSaving || loadFailed}
          >
            <Save className="w-3.5 h-3.5" /> {isSaving ? 'Saving...' : 'Save'}
          </button>
        </PageHeader>

        <p className="text-sm text-neutral-400 mb-4">
          Choose where the pages added by server mods appear in the menu. Moving a page never changes who can see or use
          it: that is set by its mod.
        </p>

        {error && (
          <div role="alert" className="mb-4 rounded-xl border border-red-500/30 bg-red-500/10 px-4 py-3 text-sm text-red-300">
            {error}
          </div>
        )}
        {notice && (
          <div role="status" className="mb-4 rounded-xl border border-green-500/30 bg-green-500/10 px-4 py-3 text-sm text-green-300">
            {notice}
          </div>
        )}
        {change && !error && (
          <p className="mb-4 text-xs font-bold uppercase tracking-widest text-amber-400">Unsaved changes</p>
        )}
        {draft?.resetAll && (
          <p className="mb-4 text-sm text-amber-300">
            Reset all: saving also forgets the saved places of pages whose mod is not running.
          </p>
        )}
        {saved && saved.notLoaded > 0 && !draft?.resetAll && (
          <p className="mb-4 text-sm text-neutral-500">
            {saved.notLoaded} saved {saved.notLoaded === 1 ? 'place belongs to a page' : 'places belong to pages'} whose
            mod is not running. {saved.notLoaded === 1 ? 'It is' : 'They are'} kept for when the mod is back.
          </p>
        )}
        {draft && draft.pages.length === 0 && (
          <p className="text-sm text-neutral-500">No running mod has added a menu page.</p>
        )}

        {/* No edits while a save is on its way: its answer replaces the draft. */}
        <fieldset disabled={isSaving || loadFailed} className="min-w-0">
        {draft && draft.pages.length > 0 && AREAS.map(({ area, label }) => {
          const headings = arrange(draft, area);
          return (
            <section key={area} className="mb-8" aria-label={label}>
              <h2 className="text-sm font-black text-blue-400 uppercase tracking-[0.1em] mb-3">{label}</h2>
              {headings.length === 0 && <p className="text-sm text-neutral-600">No mod pages here.</p>}
              {headings.map(([name, pages]) => {
                const builtIn = area === 'admin' && !!builtInAdminHeading(name);
                return (
                  <div key={name.toLowerCase()} className="mb-3 rounded-2xl border border-neutral-800 bg-neutral-950/50">
                    <div className="flex items-center justify-between gap-3 px-4 py-2 border-b border-neutral-800">
                      <h3 className="text-[11px] font-bold text-neutral-300 uppercase tracking-[0.2em]">{name}</h3>
                      {builtIn ? (
                        <span className="text-xs text-neutral-600">Portal heading: stays in place, mod pages go last</span>
                      ) : (
                        <div className="flex gap-1">
                          <ArrowButton
                            up
                            label={`Move heading ${name} up`}
                            disabled={!canShiftHeading(draft, area, name, -1)}
                            onClick={() => edit(d => shiftHeading(d, area, name, -1))}
                          />
                          <ArrowButton
                            label={`Move heading ${name} down`}
                            disabled={!canShiftHeading(draft, area, name, 1)}
                            onClick={() => edit(d => shiftHeading(d, area, name, 1))}
                          />
                        </div>
                      )}
                    </div>
                    <ul className="divide-y divide-neutral-800/70">
                      {pages.map((page, i) => (
                        <PageRow
                          key={page.id}
                          page={page}
                          draft={draft}
                          first={i === 0}
                          last={i === pages.length - 1}
                          edit={edit}
                        />
                      ))}
                    </ul>
                  </div>
                );
              })}
            </section>
          );
        })}
        </fieldset>
      </div>
    </div>
  );
};

const ArrowButton: React.FC<{ up?: boolean; label: string; disabled: boolean; onClick: () => void }> = (
  { up, label, disabled, onClick },
) => {
  const Icon = up ? ArrowUp : ArrowDown;
  return (
    <button
      type="button"
      aria-label={label}
      title={label}
      disabled={disabled}
      onClick={onClick}
      className="p-1.5 rounded-lg border border-neutral-800 bg-neutral-900 text-neutral-400 hover:text-white hover:bg-neutral-800 disabled:opacity-30 disabled:cursor-not-allowed"
    >
      <Icon className="w-3.5 h-3.5" />
    </button>
  );
};

const inputClass =
  'rounded-lg border border-neutral-700 bg-neutral-900 px-2 py-1.5 text-sm text-neutral-200 focus:outline-none focus:border-blue-500';

const PageRow: React.FC<{
  page: LayoutPage;
  draft: Draft;
  first: boolean;
  last: boolean;
  edit: (next: (d: Draft) => Draft) => void;
}> = ({ page, draft, first, last, edit }) => {
  const Icon = modPageIcon(page.icon);
  // The heading is applied on Enter or on leaving the box, so the row does not jump while a name is being typed.
  const [typed, setTyped] = useState(page.heading);
  useEffect(() => setTyped(page.heading), [page.heading]);

  const commit = () => {
    const name = typed.trim();
    if (name) edit(d => movePage(d, page.id, page.area, name));
    // Blank, or the same heading in other letters: show the heading as it is.
    if (!name || name.toLowerCase() === page.heading.toLowerCase()) setTyped(page.heading);
  };

  const listId = `headings-${page.id}`;
  const openToPlayers = page.minAccess === null || page.minAccess <= 0;

  return (
    <li className="flex flex-wrap items-center gap-x-4 gap-y-2 px-4 py-3">
      <div className="flex gap-1">
        <ArrowButton up label={`Move ${page.title} up`} disabled={first} onClick={() => edit(d => shiftPage(d, page.id, -1))} />
        <ArrowButton label={`Move ${page.title} down`} disabled={last} onClick={() => edit(d => shiftPage(d, page.id, 1))} />
      </div>
      <div className="flex-1 min-w-[12rem]">
        <div className="flex items-center gap-2 text-sm font-semibold text-white">
          <Icon className="w-4 h-4 text-neutral-500" />
          <span>{page.title}</span>
          {page.placedOrder !== null && (
            <span className="text-[10px] font-bold uppercase tracking-wider text-blue-400">Placed here</span>
          )}
        </div>
        <div className="text-xs text-neutral-500">
          {page.id} - seen by: {audience(page.minAccess)}
        </div>
        {page.area === 'admin' && openToPlayers && (
          <div className="text-xs text-amber-400 mt-1">
            Moving it here does not hide it: {page.minAccess === null ? 'guests' : 'players'} still see it, under an
            Admin Tools title.
          </div>
        )}
      </div>
      <label className="flex flex-col gap-1 text-[10px] font-bold uppercase tracking-wider text-neutral-500">
        Area
        <select
          className={inputClass}
          value={page.area}
          aria-label={`Area of ${page.title}`}
          onChange={e => edit(d => movePage(d, page.id, e.target.value as ModMenuArea, page.heading))}
        >
          {AREAS.map(a => <option key={a.area} value={a.area}>{a.label}</option>)}
        </select>
      </label>
      <label className="flex flex-col gap-1 text-[10px] font-bold uppercase tracking-wider text-neutral-500">
        Heading (pick or type)
        <input
          className={inputClass}
          list={listId}
          value={typed}
          maxLength={MAX_HEADING_LENGTH}
          aria-label={`Heading of ${page.title}`}
          onChange={e => setTyped(e.target.value)}
          onBlur={commit}
          onKeyDown={e => { if (e.key === 'Enter') commit(); }}
        />
        <datalist id={listId}>
          {headingChoices(draft, page.area).map(h => <option key={h} value={h} />)}
        </datalist>
      </label>
      <button
        type="button"
        className={buttonClass}
        disabled={page.placedOrder === null}
        onClick={() => edit(d => resetPage(d, page.id))}
        title={`Back to the mod's place: Player menu, ${page.modHeading}`}
      >
        Reset to mod default
      </button>
    </li>
  );
};

export default MenuLayout;
