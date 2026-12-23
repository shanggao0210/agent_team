import { useEffect, useState } from 'react';
import type { NavScreen, RunRecord, WorkCenterTab } from '../types/domain';
import { isActiveRunState } from '../utils/performance.ts';

const defaultFilters = {
  historyAgent: 'all',
  outcome: 'all',
  search: '',
  grouped: true,
  scheduleAgent: 'all',
  scheduleType: 'all',
};

type Filters = typeof defaultFilters;

export function parseNavigation(query: URLSearchParams) {
  const view = query.get('view');
  const tab = query.get('tab');
  const screen: NavScreen = view === 'work' || view === 'roster' || view === 'environments' ? view : 'team';
  const workTab: WorkCenterTab = tab === 'history' || tab === 'scheduled' ? tab : 'active';
  const runId = screen === 'work' ? query.get('run') || null : null;
  return { screen, workTab, runId };
}

function readLocation() {
  const filters: Filters = { ...defaultFilters, ...history.state?.workFilters };
  return { ...parseNavigation(new URLSearchParams(location.search)), filters };
}

function navigationUrl(screen: NavScreen, workTab: WorkCenterTab, runId: string | null) {
  const url = new URL(location.href);
  for (const key of ['view', 'tab', 'run']) url.searchParams.delete(key);
  if (screen !== 'team') url.searchParams.set('view', screen);
  if (screen === 'work') {
    if (runId) url.searchParams.set('run', runId);
    else url.searchParams.set('tab', workTab);
  }
  return url;
}

export function runLink(runId: string, current: Pick<Location, 'origin' | 'pathname'> = location) {
  const url = new URL(current.origin);
  url.pathname = current.pathname;
  url.searchParams.set('view', 'work');
  url.searchParams.set('run', runId);
  return url.href;
}

export function useNavigation(runs: RunRecord[]) {
  const [route, setRoute] = useState(readLocation);
  useEffect(() => {
    const restore = () => setRoute(readLocation());
    window.addEventListener('popstate', restore);
    return () => window.removeEventListener('popstate', restore);
  }, []);

  // A shared active run may have finished since its link was copied.
  const selected = route.runId && runs.find(run => run.id === route.runId);
  const activeWorkTab: WorkCenterTab = selected
    ? isActiveRunState(selected.state) ? 'active' : 'history'
    : route.workTab;

  function visit(screen: NavScreen, workTab: WorkCenterTab, runId: string | null, filters: Filters, replace = false) {
    const url = navigationUrl(screen, workTab, runId);
    // Filters may contain private search text. Keep them in the browser entry, never in shared URLs.
    const state = { ...history.state, workFilters: filters };
    if (replace || url.href === location.href) history.replaceState(state, '', url);
    else history.pushState(state, '', url);
    setRoute({ screen, workTab, runId, filters });
  }

  return {
    activeScreen: route.screen,
    activeWorkTab,
    workRoute: route,
    setWorkFilters: (patch: Partial<Filters>) => {
      const keepRun = Object.keys(patch).every(key => key === 'grouped');
      visit('work', activeWorkTab, keepRun ? route.runId : null, { ...route.filters, ...patch }, true);
    },
    navigate: (screen: NavScreen, options?: { workTab?: WorkCenterTab; runId?: string }) => {
      if (screen === route.screen && !options) return;
      visit(screen, options?.workTab ?? activeWorkTab, options?.runId ?? null, route.filters);
    },
    setActiveWorkTab: (tab: WorkCenterTab) => {
      if (tab !== activeWorkTab) visit('work', tab, null, route.filters);
    },
    setSelectedRunId: (id: string | null) => visit('work', activeWorkTab, id, route.filters),
    showRun: (id: string) => visit('work', 'active', id, {
      ...route.filters, historyAgent: 'all', outcome: 'all', search: '',
    }),
    resetNavigation: (screen: NavScreen) => visit(screen, 'active', null, defaultFilters, true),
  };
}
