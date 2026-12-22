import React, { useState } from 'react';
import { AlertTriangle, Cloud, RefreshCw, Sparkles, WifiOff } from 'lucide-react';
import { hosted } from './api/hostedAccess';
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
    runs,
    openRunInWorkCenter,
    appMode,
    setAppMode,
    remoteApiUrl,
    setRemoteApiUrl,
    backendConnected,
    connectionError,
    providerMismatch,
    isHostedBackend,
    retryConnection,
    isOnboardWizardOpen,
    openOnboardWizard,
    closeOnboardWizard,
  } = useAppStore();
  const meta = SCREEN_META[activeScreen];
  const pending = runs.filter(r => r.state === 'waiting' && r.dispatch?.approval && r.dispatch.approval.approved == null);
  const [draftRemoteUrl, setDraftRemoteUrl] = useState(remoteApiUrl);

  const showModeBanner =
    appMode !== 'simulate' && (Boolean(connectionError) || Boolean(providerMismatch));

  return (
    <div className="app-shell">
      <Sidebar />
      <div className="main-area">
        <header className="topbar">
          <div className="topbar-title-group">
            <h1>{meta.title}</h1>
            <p>
              {activeScreen === 'environments' && isHostedBackend
                ? 'Manage your hosted simulator, Windows PCs and Dev Boxes.'
                : meta.subtitle}
            </p>
          </div>
          <div className="topbar-actions">
            {pending.length > 0 && (
              <button className="btn btn-sm" onClick={() => openRunInWorkCenter(pending[0].id)} aria-live="polite">
                <AlertTriangle size={15} aria-hidden="true" />
                Review approvals ({pending.length})
              </button>
            )}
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
          {showModeBanner && (
            <div style={{ padding: '18px 32px 0', maxWidth: 1420 }}>
              <div
                className={`banner ${!backendConnected ? 'banner-danger' : 'banner-warning'}`}
                role="alert"
              >
                <div className="row" style={{ gap: 10, alignItems: 'flex-start', flex: 1 }}>
                  {!backendConnected ? (
                    <WifiOff size={18} aria-hidden="true" style={{ flexShrink: 0, marginTop: 2 }} />
                  ) : (
                    <AlertTriangle
                      size={18}
                      aria-hidden="true"
                      style={{ flexShrink: 0, marginTop: 2 }}
                    />
                  )}
                  <div style={{ flex: 1 }}>
                    <strong>
                      {appMode === 'remote'
                        ? !backendConnected
                          ? 'Remote (Azure) backend not connected'
                          : 'Remote (Azure) provider mismatch'
                        : !backendConnected
                        ? 'Local backend not connected'
                        : 'Local provider mismatch'}
                    </strong>
                    <div style={{ marginTop: 3, fontSize: 13 }}>
                      {connectionError ?? providerMismatch}
                    </div>

                    {appMode === 'remote' && !hosted && (
                      <form
                        className="row"
                        style={{ marginTop: 10, gap: 8 }}
                        onSubmit={(e) => {
                          e.preventDefault();
                          setRemoteApiUrl(draftRemoteUrl);
                        }}
                      >
                        <Cloud size={14} aria-hidden="true" />
                        <input
                          className="input mono"
                          style={{ maxWidth: 420, padding: '6px 10px', fontSize: 12.5 }}
                          placeholder="https://<your-azure-api>.azurecontainerapps.io/api (optional)"
                          value={draftRemoteUrl}
                          onChange={(e) => setDraftRemoteUrl(e.target.value)}
                          aria-label="Remote Azure API base URL"
                        />
                        <button type="submit" className="btn btn-primary btn-sm">
                          Connect URL
                        </button>
                      </form>
                    )}
                  </div>
                </div>

                <div className="row">
                  <button type="button" className="btn btn-sm" onClick={retryConnection}>
                    <RefreshCw size={12} aria-hidden="true" /> Retry
                  </button>
                  <button
                    type="button"
                    className="btn btn-sm"
                    onClick={() => setAppMode('simulate')}
                  >
                    <Sparkles size={12} aria-hidden="true" /> Switch to Simulate
                  </button>
                </div>
              </div>
            </div>
          )}

          {activeScreen === 'team' && <TeamDashboardPage />}
          {activeScreen === 'roster' && <AgentRosterPage />}
          {activeScreen === 'work' && <WorkCenterPage key={appMode} />}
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
