import React from 'react';
import { AlertTriangle, RefreshCw, Sparkles, WifiOff } from 'lucide-react';
import { hosted } from './api/hostedAccess';
import { OnboardAgentWizardModal } from './components/OnboardAgentWizardModal';
import { Sidebar } from './components/Sidebar';
import { AgentRosterPage } from './pages/AgentRosterPage';
import { ExecutionEnvironmentsPage } from './pages/ExecutionEnvironmentsPage';
import { TeamDashboardPage } from './pages/TeamDashboardPage';
import { WorkCenterPage } from './pages/WorkCenterPage';
import { AppProvider, useAppStore } from './store/AppStore';
import type { NavScreen } from './types/domain';
import { formatRelative, needsApproval, needsInput } from './utils/performance';

const SCREEN_META: Record<NavScreen, { title: string; subtitle: string }> = {
  team: {
    title: 'My Agent Team',
    subtitle: 'Team activity and daily updates.',
  },
  roster: {
    title: 'Agent Roster',
    subtitle: 'Assign work and manage your agents.',
  },
  work: {
    title: 'Work Center',
    subtitle: 'Track active tasks, review run history, and manage scheduled work.',
  },
  environments: {
    title: 'Execution Environments',
    subtitle: 'Connect a runner and check its status.',
  },
};

function WorkspaceNotice() {
  const {
    appMode, setAppMode, syncStatus, lastSyncedAt, hasSnapshot, connectionError,
    providerMismatch, retryConnection,
  } = useAppStore();
  const [now, setNow] = React.useState(Date.now);
  React.useEffect(() => {
    if (!lastSyncedAt) return;
    const timer = window.setInterval(() => setNow(Date.now()), 10_000);
    return () => window.clearInterval(timer);
  }, [lastSyncedAt]);

  const loading = !hasSnapshot && !connectionError && !providerMismatch;
  const title = providerMismatch ? 'Workspace settings don’t match'
    : connectionError ?? (loading ? 'Connecting to your workspace…'
      : syncStatus === 'connecting' ? 'Connecting to live updates…' : 'Reconnecting to live updates…');

  return (
    <section className={`workspace-notice ${hasSnapshot ? 'banner banner-warning' : 'card'}`}>
      <div role={connectionError || providerMismatch ? 'alert' : 'status'}>
        <h2 className="card-title">
          {loading ? <RefreshCw size={18} aria-hidden="true" /> : <WifiOff size={18} aria-hidden="true" />}
          {title}
        </h2>
        {!loading && <p>
          {lastSyncedAt ? 'Showing data from your last sync. It may be stale.'
            : 'Your team and tasks are temporarily unavailable.'}
        </p>}
        {providerMismatch && <p>{providerMismatch}</p>}
      </div>
      {lastSyncedAt && (
        <p>Last successful sync: <time dateTime={lastSyncedAt.toISOString()} title={lastSyncedAt.toLocaleString()}>
          {formatRelative(lastSyncedAt.toISOString(), now)}
        </time></p>
      )}
      <div className="row">
        <button type="button" className="btn btn-primary btn-sm" onClick={retryConnection}>
          <RefreshCw size={14} aria-hidden="true" /> Retry connection
        </button>
        <details>
          <summary>Troubleshoot</summary>
          <ul>
            <li>Check your network connection and any required VPN.</li>
            {appMode === 'local' ? (
              <li>Make sure the local API is running and the frontend is connected to it.</li>
            ) : (
              <>
                <li>Make sure you’re signed in with an account that has access to this workspace.</li>
                {!hosted && <li>In Settings → Environment, check the Remote Azure API base URL.</li>}
              </>
            )}
            <li>Retry the connection. If the problem continues, contact your workspace administrator.</li>
          </ul>
          <button type="button" className="btn btn-sm" onClick={() => setAppMode('simulate')}>
            <Sparkles size={14} aria-hidden="true" /> Switch to Simulate
          </button>
        </details>
      </div>
    </section>
  );
}

const Shell: React.FC = () => {
  const {
    activeScreen,
    runs,
    openRunInWorkCenter,
    appMode,
    hasSnapshot,
    isStale,
    connectionError,
    onboarding,
    openOnboardWizard,
    closeOnboardWizard,
  } = useAppStore();
  const meta = SCREEN_META[activeScreen];
  const pending = runs.filter(needsApproval);
  const questions = runs.filter(needsInput);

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
            {questions.length > 0 && (
              <button className="btn btn-sm" onClick={() => openRunInWorkCenter(questions[0].id)} aria-live="polite">
                <AlertTriangle size={15} aria-hidden="true" />
                Needs your input ({questions.length})
              </button>
            )}
            {pending.length > 0 && (
              <button className="btn btn-sm" onClick={() => openRunInWorkCenter(pending[0].id)} aria-live="polite">
                <AlertTriangle size={15} aria-hidden="true" />
                Review approvals ({pending.length})
              </button>
            )}
            {(activeScreen === 'environments' || onboarding === 'setup') && hasSnapshot && !connectionError && (
              <button
                type="button"
                className="btn btn-primary btn-sm"
                onClick={openOnboardWizard}
              >
                {onboarding === 'setup' ? 'Resume onboarding' : '+ Onboard Agent'}
              </button>
            )}
          </div>
        </header>

        <main aria-label={meta.title}>
          {(!hasSnapshot || isStale) && <WorkspaceNotice />}
          {hasSnapshot && (
            <>
              {activeScreen === 'team' && <TeamDashboardPage />}
              {activeScreen === 'roster' && <AgentRosterPage />}
              {activeScreen === 'work' && <WorkCenterPage key={appMode} />}
              {activeScreen === 'environments' && <ExecutionEnvironmentsPage />}
            </>
          )}
        </main>
      </div>

      {onboarding !== 'closed' && (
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
