import React from 'react';
import {
  Bot,
  Cloud,
  Cpu,
  HardDrive,
  ListChecks,
  Moon,
  RotateCcw,
  Sparkles,
  Sun,
  Users,
} from 'lucide-react';
import { useAppStore } from '../store/AppStore';
import { hosted, signOut } from '../api/hostedAccess';
import type { AppMode, NavScreen } from '../types/domain';
import { isActiveRunState } from '../utils/performance';
import { AgentAvatar } from './AgentAvatar';
import { ConnectivityBadge } from './StatusBadge';

export const Sidebar: React.FC = () => {
  const {
    activeScreen,
    navigate,
    openRunInWorkCenter,
    agents,
    runs,
    runtimes,
    appMode,
    setAppMode,
    backendConnected,
    providerStatus,
    isHostedBackend,
    providerMismatch,
    theme,
    toggleTheme,
    resetDemoData,
  } = useAppStore();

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
        <div className="sidebar-section-label">Your Squad ({activeAgents.length})</div>
        {activeAgents.length === 0 ? (
          <div style={{ padding: '4px 12px', fontSize: 12, color: 'var(--text-sidebar-muted)' }}>
            No active teammates yet.
          </div>
        ) : (
          activeAgents.slice(0, 5).map((member) => {
            const rt = runtimes.find((r) => r.id === member.defaultRuntimeId);
            return (
              <button
                key={member.id}
                type="button"
                className="sidebar-member-btn"
                onClick={() =>
                  member.lastRunId
                    ? openRunInWorkCenter(member.lastRunId)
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
                  lifecycle={member.lifecycle}
                  connectivity={rt?.connectivity}
                  executionState={member.executionState}
                  showPresence
                />
                <div style={{ minWidth: 0 }}>
                  <div className="sidebar-member-name">{member.name}</div>
                  <div className="sidebar-member-role">{member.role}</div>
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
              : 'Backend unreachable'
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
                : 'Backend offline'}
            </div>
          </div>
          <span
            className={`badge ${
              appMode === 'simulate'
                ? 'badge-info'
                : !backendConnected
                ? 'badge-danger'
                : providerMismatch
                ? 'badge-warning'
                : 'badge-success'
            }`}
          >
            {appMode === 'simulate'
              ? 'Demo'
              : !backendConnected
              ? 'Offline'
              : providerMismatch
              ? 'Check'
              : 'Live'}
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
          <button
            type="button"
            className="btn btn-sm"
            title={
              appMode === 'simulate'
                ? 'Reset demo squad (browser cache)'
                : `Clear ${appMode} workspace to empty team`
            }
            aria-label={appMode === 'simulate' ? 'Reset demo data' : 'Clear workspace data'}
            style={{
              background: 'rgba(148,163,184,0.12)',
              color: '#e2e8f0',
              borderColor: 'rgba(148,163,184,0.2)',
            }}
            onClick={() => void resetDemoData()}
          >
            <RotateCcw size={14} aria-hidden="true" />
          </button>
        </div>
      </div>
    </aside>
  );
};
