import React from 'react';
import {
  Bot,
  Cloud,
  Cpu,
  HardDrive,
  ListChecks,
  Moon,
  Settings,
  Sparkles,
  Sun,
  Users,
} from 'lucide-react';
import { useAppStore } from '../store/AppStore';
import { hosted, signOut } from '../api/hostedAccess';
import type { AppMode, NavScreen } from '../types/domain';
import { isActiveRunState } from '../utils/performance';
import { AgentAvatar } from './AgentAvatar';
import { AgentStatusBadges, ConnectivityBadge } from './StatusBadge';

function WorkspaceSettings() {
  const { appMode, syncStatus, resetDemoData } = useAppStore();
  const dialog = React.useRef<HTMLDialogElement>(null);
  const [confirmed, setConfirmed] = React.useState(false);
  const [pending, setPending] = React.useState(false);
  const [error, setError] = React.useState<string | null>(null);
  const demo = appMode === 'simulate';
  const workspace = demo ? 'Simulate (this browser)' : appMode === 'remote' ? 'Remote (Azure)' : 'Local';
  const canReset = demo || syncStatus === 'live';

  const reset = async () => {
    if (!confirmed || !canReset || pending) return;
    setPending(true);
    setError(null);
    try {
      await resetDemoData();
      dialog.current?.close();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Workspace reset failed. Check the connection and retry.');
      setConfirmed(false);
    } finally {
      setPending(false);
    }
  };

  return (
    <>
      <button
        type="button"
        className="btn btn-sm"
        title="Settings"
        aria-label="Settings"
        aria-haspopup="dialog"
        onClick={() => {
          setConfirmed(false);
          setError(null);
          dialog.current?.showModal();
        }}
      >
        <Settings size={14} aria-hidden="true" />
      </button>
      <dialog
        ref={dialog}
        className="modal-panel workspace-settings"
        aria-labelledby="workspace-settings-title"
        onCancel={event => { if (pending) event.preventDefault(); }}
        onKeyDown={event => {
          if (event.key !== 'Escape') return;
          event.preventDefault();
          if (!pending) event.currentTarget.close();
        }}
      >
        <h2 id="workspace-settings-title">Settings</h2>
        <div className="danger-zone">
          <h3>Danger Zone</h3>
          <p>
            {demo ? 'Restore the original demo squad in ' : 'Permanently clear the workspace in '}
            <strong>{workspace}</strong>. This removes agents, runner registrations, tasks, run history, schedules and audit events.
            This cannot be undone.
          </p>
          {canReset ? (
            <label className="row">
              <input type="checkbox" checked={confirmed} disabled={pending}
                onChange={event => setConfirmed(event.target.checked)} />
              I understand that my {workspace} data will be lost.
            </label>
          ) : <p role="status">Reconnect to live updates before clearing this workspace.</p>}
          {error && <p role="alert">{error}</p>}
          <div className="row-between">
            <button type="button" className="btn" disabled={pending} onClick={() => dialog.current?.close()}>
              Cancel
            </button>
            <button type="button" className="btn btn-danger" disabled={!confirmed || !canReset || pending}
              onClick={() => void reset()}>
              {pending ? 'Resetting…' : demo ? 'Reset demo data' : 'Clear workspace data'}
            </button>
          </div>
        </div>
      </dialog>
    </>
  );
}

export const Sidebar: React.FC = () => {
  const {
    activeScreen,
    navigate,
    openRunInWorkCenter,
    agents,
    agentStatuses,
    runs,
    runtimes,
    appMode,
    setAppMode,
    backendConnected,
    syncStatus,
    lastSyncedAt,
    providerStatus,
    isHostedBackend,
    providerMismatch,
    theme,
    toggleTheme,
  } = useAppStore();
  const status = appMode === 'simulate' ? 'Demo'
    : providerMismatch ? 'Check'
    : syncStatus === 'connecting' ? 'Connecting'
    : syncStatus === 'reconnecting' ? 'Reconnecting'
    : syncStatus === 'stale' ? (lastSyncedAt ? 'Stale' : 'Offline')
    : 'Live';

  const modeOptions: Array<{ id: AppMode; label: string; icon: React.ReactNode; title: string }> = [
    {
      id: 'simulate',
      label: 'Simulate',
      icon: <Sparkles size={12} aria-hidden="true" />,
      title: 'Demo agents and data stored in browser cache (localStorage)',
    },
    {
      id: 'local',
      label: 'Local',
      icon: <HardDrive size={12} aria-hidden="true" />,
      title: 'Real local SQLite & filesystem resources via local backend',
    },
    {
      id: 'remote',
      label: 'Remote',
      icon: <Cloud size={12} aria-hidden="true" />,
      title: 'Azure resources (PostgreSQL, Blob Storage, Key Vault, Service Bus)',
    },
  ];

  const activeAgents = agents.filter((a) => a.lifecycle === 'active');
  const runningCount = runs.filter((r) => isActiveRunState(r.state)).length;
  const runners = runtimes.filter(r => r.isMvpSupported);
  const primaryLocal = runners[0];

  const navItems: Array<{
    id: NavScreen;
    label: string;
    icon: React.ReactNode;
    count?: number;
  }> = [
    {
      id: 'team',
      label: 'My Agent Team',
      icon: <Users size={17} aria-hidden="true" />,
      count: activeAgents.length,
    },
    {
      id: 'roster',
      label: 'Agent Roster',
      icon: <Bot size={17} aria-hidden="true" />,
      count: agents.length,
    },
    {
      id: 'work',
      label: 'Work Center',
      icon: <ListChecks size={17} aria-hidden="true" />,
      count: runningCount > 0 ? runningCount : runs.length,
    },
    {
      id: 'environments',
      label: 'Execution Environments',
      icon: <Cpu size={17} aria-hidden="true" />,
    },
  ];

  return (
    <aside className="sidebar" aria-label="Primary navigation">
      <div className="sidebar-brand">
        <div className="brand-mark" aria-hidden="true">
          AT
        </div>
        <div>
          <div className="brand-title">Agent Team</div>
          <div className="brand-sub">Your Personal AI Squad</div>
        </div>
      </div>

      <div>
        <div className="sidebar-section-label">Workspace</div>
        <nav className="nav-list">
          {navItems.map((item) => {
            const isActive = activeScreen === item.id;
            return (
              <button
                key={item.id}
                type="button"
                className={`nav-item ${isActive ? 'active' : ''}`}
                aria-current={isActive ? 'page' : undefined}
                onClick={() => navigate(item.id)}
              >
                <span className="nav-item-left">
                  {item.icon}
                  <span>{item.label}</span>
                </span>
                {typeof item.count === 'number' && (
                  <span className="nav-count">{item.count}</span>
                )}
              </button>
            );
          })}
        </nav>
      </div>

      <div className="sidebar-squad" aria-label="Active teammates">
        <div className="sidebar-section-label">
          Your Squad {appMode === 'simulate' || lastSyncedAt ? `(${activeAgents.length})` : ''}
        </div>
        {appMode !== 'simulate' && !lastSyncedAt ? (
          <div className="sidebar-section-label">Workspace data unavailable</div>
        ) : activeAgents.length === 0 ? (
          <div style={{ padding: '4px 12px', fontSize: 12, color: 'var(--text-sidebar-muted)' }}>
            No active teammates yet.
          </div>
        ) : (
          activeAgents.slice(0, 5).map((member) => {
            const memberStatus = agentStatuses[member.id];
            const runId = memberStatus.activeRun?.id ?? member.lastRunId;
            return (
              <button
                key={member.id}
                type="button"
                className="sidebar-member-btn"
                onClick={() =>
                  runId
                    ? openRunInWorkCenter(runId)
                    : navigate('roster')
                }
                title={`View ${member.name} — ${member.role}`}
              >
                <AgentAvatar
                  name={member.name}
                  initials={member.avatarInitials}
                  accentColor={member.accentColor}
                  avatarStyle={member.avatarStyle}
                  size={30}
                  status={memberStatus}
                  decorative
                />
                <div style={{ minWidth: 0 }}>
                  <div className="sidebar-member-name">{member.name}</div>
                  <div className="sidebar-member-role">{member.role}</div>
                  <div className="sidebar-member-status">
                    <AgentStatusBadges status={memberStatus} compact />
                  </div>
                </div>
              </button>
            );
          })
        )}
      </div>

      <div className="sidebar-footer">
        <div className="mode-switcher" role="group" aria-label="Data storage mode">
          {modeOptions.filter((opt) => !hosted || opt.id !== 'local').map((opt) => (
            <button
              key={opt.id}
              type="button"
              className={`mode-btn ${appMode === opt.id ? 'active' : ''}`}
              aria-pressed={appMode === opt.id}
              title={opt.title}
              onClick={() => setAppMode(opt.id)}
            >
              {opt.icon}
              <span>{opt.label}</span>
            </button>
          ))}
        </div>

        {hosted && <button className="btn btn-sm" type="button" onClick={() => void signOut()}>Sign out</button>}
        <div
          className="runner-pill"
          aria-label="Data mode and provider status"
          title={
            appMode === 'simulate'
              ? 'Simulate mode: demo data persisted in browser localStorage'
              : providerStatus
              ? `DB: ${providerStatus.database}\nStorage: ${providerStatus.storage}\nSecrets: ${providerStatus.secrets}\nEventBus: ${providerStatus.eventBus}\nRunner: ${providerStatus.runnerExecutionMode}`
              : status
          }
        >
          <div>
            <div style={{ fontWeight: 700 }}>
              {appMode === 'simulate'
                ? 'Simulate Mode'
                : appMode === 'local'
                ? 'Local Resources'
                : 'Remote (Azure)'}
            </div>
            <div style={{ color: 'var(--text-sidebar-muted)', fontSize: 11 }}>
              {appMode === 'simulate'
                ? 'Demo data · Browser cache'
                : backendConnected
                ? `${providerStatus?.database.includes('Azure') ? 'Azure PG' : 'SQLite'} · ${
                    isHostedBackend ? 'Hosted API' : providerStatus?.runnerExecutionMode ?? 'Simulated'
                  }`
                : providerMismatch ? 'Provider mismatch' : syncStatus === 'connecting' ? 'Checking backend' : 'Backend offline'}
              {lastSyncedAt && appMode !== 'simulate' && (
                <div title={lastSyncedAt.toLocaleString()}>Last synced {lastSyncedAt.toLocaleTimeString()}</div>
              )}
            </div>
          </div>
          <span
            className={`badge ${
              status === 'Demo'
                ? 'badge-info'
                : status === 'Offline'
                ? 'badge-danger'
                : status === 'Live'
                ? 'badge-success'
                : 'badge-warning'
            }`}
          >
            {status}
          </span>
        </div>

        {runners.length > 1 ? (
          <div className="runner-pill" aria-label="Runtime status">
            <strong>Runtimes</strong>
            <span>{runners.filter(r => r.connectivity === 'online').length}/{runners.length} online</span>
          </div>
        ) : primaryLocal && (
          <div className="runner-pill" aria-label="Runtime status">
            <div>
              <div style={{ fontWeight: 700 }}>{primaryLocal.name}</div>
              <div style={{ color: 'var(--text-sidebar-muted)', fontSize: 11 }}>
                {primaryLocal.type === 'hosted_simulator' ? primaryLocal.availabilityLabel : primaryLocal.engine}
              </div>
            </div>
            <ConnectivityBadge connectivity={primaryLocal.connectivity} />
          </div>
        )}

        <div className="row">
          <button
            type="button"
            className="btn btn-sm"
            style={{
              flex: 1,
              background: 'rgba(148,163,184,0.12)',
              color: '#e2e8f0',
              borderColor: 'rgba(148,163,184,0.2)',
            }}
            onClick={toggleTheme}
          >
            {theme === 'light' ? (
              <>
                <Moon size={14} aria-hidden="true" /> Dark
              </>
            ) : (
              <>
                <Sun size={14} aria-hidden="true" /> Light
              </>
            )}
          </button>
          <WorkspaceSettings key={appMode} />
        </div>
      </div>
    </aside>
  );
};
