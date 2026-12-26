import React from 'react';
import {
  Bell,
  Bot,
  Cloud,
  Cpu,
  HardDrive,
  ListChecks,
  Moon,
  PanelLeftClose,
  PanelLeftOpen,
  Settings,
  Sparkles,
  Sun,
  Users,
} from 'lucide-react';
import { useAppStore } from '../store/AppStore';
import { hosted, signOut } from '../api/hostedAccess';
import type { NavScreen } from '../types/domain';
import { isActiveRunState, needsApproval, needsInput } from '../utils/performance';
import { AgentAvatar } from './AgentAvatar';
import { AgentStatusBadges } from './StatusBadge';

const modeOptions = [
  { id: 'simulate', label: 'Simulate', Icon: Sparkles },
  { id: 'local', label: 'Local', Icon: HardDrive },
  { id: 'remote', label: 'Remote', Icon: Cloud },
] as const;

function WorkspaceSettings() {
  const { appMode, setAppMode, syncStatus, resetDemoData, theme, toggleTheme, remoteApiUrl,
    setRemoteApiUrl, providerStatus, lastSyncedAt, runtimes, providerMismatch, connectionError, hasSnapshot, isStale } = useAppStore();
  const dialog = React.useRef<HTMLDialogElement>(null);
  const [url, setUrl] = React.useState(remoteApiUrl);
  const [confirmed, setConfirmed] = React.useState(false);
  const [pending, setPending] = React.useState(false);
  const [error, setError] = React.useState<string | null>(null);
  const demo = appMode === 'simulate';
  const workspace = demo ? 'Simulate (this browser)' : appMode === 'remote' ? 'Remote (Azure)' : 'Local';
  const connectionSummary = providerMismatch ?? connectionError ?? (providerStatus
    ? `${providerStatus.database} · ${providerStatus.runnerExecutionMode}` : 'Checking connection…');
  const canReset = demo || (!providerMismatch && syncStatus === 'live' && (appMode !== 'remote' || url.trim() === remoteApiUrl));
  const runners = runtimes.filter(r => r.isMvpSupported);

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
        className="nav-item settings-trigger"
        title="Settings"
        aria-label="Settings"
        aria-haspopup="dialog"
        onClick={() => {
          setConfirmed(false);
          setUrl(remoteApiUrl);
          setError(null);
          dialog.current?.showModal();
        }}
      >
        <Settings size={17} aria-hidden="true" /><span>Settings</span>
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
        <div className="row-between">
          <h2 id="workspace-settings-title" className="card-title">Settings</h2>
          <button className="btn btn-sm" disabled={pending} onClick={() => dialog.current?.close()}>Done</button>
        </div>
        <h3>Environment</h3>
        <div className="mode-switcher" role="group" aria-label="Data storage mode">
          {modeOptions.filter(opt => !hosted || opt.id !== 'local').map(({ id, label, Icon }) => (
            <button key={id} type="button" disabled={pending}
              className={`mode-btn ${appMode === id ? 'active' : ''}`} aria-pressed={appMode === id}
              onClick={() => {
                if (appMode === id) return;
                setConfirmed(false);
                setError(null);
                setUrl(remoteApiUrl);
                setAppMode(id);
              }}>
              <Icon size={14} aria-hidden="true" /> {label}
            </button>
          ))}
        </div>
        <p className="muted">{demo ? 'Browser demo. No real runner or repository access.' : `${workspace} · ${connectionSummary}`}
          {!demo && lastSyncedAt && ` · Last synced ${lastSyncedAt.toLocaleTimeString()}`}
        </p>
        {appMode === 'remote' && !hosted && (
          <form className="field" onSubmit={event => {
            event.preventDefault();
            setConfirmed(false);
            setRemoteApiUrl(url);
          }}>
            <label htmlFor="remote-api">Remote Azure API base URL</label>
            <input id="remote-api" className="input" disabled={pending} value={url} placeholder="https://…/api"
              onChange={event => { setUrl(event.target.value); setConfirmed(false); }} />
            <button className="btn btn-sm" disabled={pending}>Connect URL</button>
          </form>
        )}
        <details>
          <summary>Connection details{hasSnapshot &&
            ` · ${runners.filter(r => r.connectivity === 'online').length}/${runners.length} runners online${isStale ? ' at last sync' : ''}`}</summary>
          {providerStatus && <p className="muted">Storage: {providerStatus.storage} · Secrets: {providerStatus.secrets} · Events: {providerStatus.eventBus}</p>}
          {runners.map(r => <p className="muted" key={r.id}>{r.name} · {r.connectivity}</p>)}
        </details>
        <div className="row-between">
          <strong>Appearance</strong>
          <button type="button" className="btn btn-sm" onClick={toggleTheme}>
            {theme === 'light' ? <><Moon size={14} aria-hidden="true" /> Use dark theme</>
              : <><Sun size={14} aria-hidden="true" /> Use light theme</>}
          </button>
        </div>
        {hosted && <button className="btn" type="button" disabled={pending} onClick={() => void signOut()}>Sign out</button>}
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
    appMode,
    backendConnected,
    syncStatus,
    hasSnapshot,
    isStale,
    connectionError,
    providerMismatch,
  } = useAppStore();
  const [collapsed, setCollapsed] = React.useState(false);
  const status = appMode === 'simulate' ? 'Browser cache'
    : providerMismatch ? 'Mismatch'
    : connectionError ? (hasSnapshot ? 'Stale' : 'Offline')
    : syncStatus === 'connecting' ? 'Connecting'
    : syncStatus === 'reconnecting' ? 'Reconnecting'
    : backendConnected ? 'Connected' : 'Offline';
  const environment = `${appMode === 'simulate' ? 'Demo' : appMode === 'remote' ? 'Azure' : 'Local'} · ${status}`;

  const activeAgents = agents.filter((a) => a.lifecycle === 'active');
  const runningCount = runs.filter((r) => isActiveRunState(r.state)).length;
  const approvals = runs.filter(needsApproval);
  const questions = runs.filter(needsInput);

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
      count: hasSnapshot ? activeAgents.length : undefined,
    },
    {
      id: 'roster',
      label: 'Agent Roster',
      icon: <Bot size={17} aria-hidden="true" />,
      count: hasSnapshot ? agents.length : undefined,
    },
    {
      id: 'work',
      label: 'Work Center',
      icon: <ListChecks size={17} aria-hidden="true" />,
      count: hasSnapshot ? runningCount : undefined,
    },
    {
      id: 'environments',
      label: 'Execution Environments',
      icon: <Cpu size={17} aria-hidden="true" />,
    },
  ];

  return (
    <aside className={`sidebar${collapsed ? ' collapsed' : ''}`} aria-label="Primary navigation">
      <div className="sidebar-brand">
        <div className="brand-mark" aria-hidden="true">
          AT
        </div>
        <div className="brand-copy">
          <div className="brand-title">Agent Team</div>
          <div className="brand-sub">Your Personal AI Squad</div>
        </div>
        <button className="collapse-sidebar" type="button" aria-label={collapsed ? 'Expand sidebar' : 'Collapse sidebar'}
          title={collapsed ? 'Expand sidebar' : 'Collapse sidebar'} onClick={() => setCollapsed(!collapsed)}>
          {collapsed ? <PanelLeftOpen size={18} /> : <PanelLeftClose size={18} />}
        </button>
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
                title={item.label}
                aria-label={item.count == null ? item.label : `${item.label} ${item.count}`}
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
          {questions.length > 0 && (
            <button type="button" className="nav-item nav-approvals" title="Needs your input"
              aria-label={`Needs your input ${questions.length}`} onClick={() => openRunInWorkCenter(questions[0])}>
              <span className="nav-item-left"><Bell size={17} /><span>Needs your input</span></span>
              <span className="nav-count">{questions.length}</span>
            </button>
          )}
          {approvals.length > 0 && (
            <button type="button" className="nav-item nav-approvals" title="Pending approvals"
              aria-label={`Pending approvals ${approvals.length}`} onClick={() => openRunInWorkCenter(approvals[0])}>
              <span className="nav-item-left"><Bell size={17} /><span>Pending approvals</span></span>
              <span className="nav-count">{approvals.length}</span>
            </button>
          )}
        </nav>
      </div>

      {hasSnapshot && <div className="sidebar-squad" aria-label="Active teammates">
        <div className="sidebar-section-label">
          Your Squad ({activeAgents.length}){isStale && ' · Last sync'}
        </div>
        {activeAgents.length === 0 ? (
          <div style={{ padding: '4px 12px', fontSize: 12, color: 'var(--text-sidebar-muted)' }}>
            {isStale ? 'No active teammates at last sync.' : 'No active teammates yet.'}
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
        {agents.length > 5 && (
          <button className="nav-item" type="button" onClick={() => navigate('roster')}>View all agents ({agents.length})</button>
        )}
      </div>}

      <div className="sidebar-footer">
        <div className="environment-status" role="status" title={environment} aria-label={environment}>
          {appMode === 'simulate' ? <Sparkles size={15} /> : appMode === 'remote' ? <Cloud size={15} /> : <HardDrive size={15} />}
          <span>{environment}</span>
        </div>
        <WorkspaceSettings />
      </div>
    </aside>
  );
};
