import React from 'react';
import { OnboardAgentWizardModal } from './components/OnboardAgentWizardModal';
import { Sidebar } from './components/Sidebar';
import { AgentRosterPage } from './pages/AgentRosterPage';
import { ExecutionEnvironmentsPage } from './pages/ExecutionEnvironmentsPage';
import { TeamDashboardPage } from './pages/TeamDashboardPage';
import { WorkCenterPage } from './pages/WorkCenterPage';
import { AppProvider, useAppStore } from './store/AppStore';
import type { NavScreen } from './types/domain';

const SCREEN_META: Record<NavScreen, { title: string; subtitle: string }> = {
  team: {
    title: 'My Agent Team',
    subtitle: 'Team structure, high-level squad performance metrics, and per-agent standup updates.',
  },
  roster: {
    title: 'Agent Roster',
    subtitle: 'Inspect individual agent performance, configurations, versions, and lifecycle actions.',
  },
  work: {
    title: 'Work Center',
    subtitle: 'Track current work, inspect historical runs with timelines, logs & artifacts, and manage future tasks.',
  },
  environments: {
    title: 'Execution Environments',
    subtitle: 'Manage Local PC workstations (Copilot CLI via Agency) and view post-MVP adapters.',
  },
};

const Shell: React.FC = () => {
  const {
    activeScreen,
    isOnboardWizardOpen,
    openOnboardWizard,
    closeOnboardWizard,
  } = useAppStore();
  const meta = SCREEN_META[activeScreen];

  return (
    <div className="app-shell">
      <Sidebar />
      <div className="main-area">
        <header className="topbar">
          <div className="topbar-title-group">
            <h1>{meta.title}</h1>
            <p>{meta.subtitle}</p>
          </div>
          <div className="topbar-actions">
            {activeScreen === 'environments' && (
              <button
                type="button"
                className="btn btn-primary btn-sm"
                onClick={openOnboardWizard}
              >
                + Onboard Agent
              </button>
            )}
          </div>
        </header>

        <main aria-label={meta.title}>
          {activeScreen === 'team' && <TeamDashboardPage />}
          {activeScreen === 'roster' && <AgentRosterPage />}
          {activeScreen === 'work' && <WorkCenterPage />}
          {activeScreen === 'environments' && <ExecutionEnvironmentsPage />}
        </main>
      </div>

      {isOnboardWizardOpen && (
        <OnboardAgentWizardModal onClose={closeOnboardWizard} />
      )}
    </div>
  );
};

export function App() {
  return (
    <AppProvider>
      <Shell />
    </AppProvider>
  );
}

export default App;
