import React, { useState } from 'react';
import {
  Activity,
  CheckCircle2,
  Cpu,
  Lock,
  Plus,
  Trash2,
  Wifi,
  WifiOff,
  HelpCircle,
} from 'lucide-react';
import { AgentAvatar } from '../components/AgentAvatar';
import { RegisterLocalRunnerModal } from '../components/RegisterLocalRunnerModal';
import { ConnectivityBadge } from '../components/StatusBadge';
import { RUNTIME_TYPE_LABELS } from '../data/seed';
import { useAppStore } from '../store/AppStore';

export const ExecutionEnvironmentsPage: React.FC = () => {
  const {
    agents,
    runtimes,
    appMode,
    providerStatus,
    registerLocalRunner,
    setRuntimeConnectivity,
    checkRuntimeHealth,
    deleteRuntime,
  } = useAppStore();

  const [showRegisterModal, setShowRegisterModal] = useState(false);
  const [registering, setRegistering] = useState(false);
  const [checkingId, setCheckingId] = useState<string | null>(null);
  const [notice, setNotice] = useState<{
    type: 'success' | 'danger' | 'info';
    text: string;
  } | null>(null);

  const mvpRuntimes = runtimes.filter((r) => r.isMvpSupported);
  const futureRuntimes = runtimes.filter((r) => !r.isMvpSupported);

  const addSimulator = async () => {
    setRegistering(true);
    try {
      await registerLocalRunner({ name: 'Hosted simulator', hostedSimulation: true });
    } catch (error) {
      setNotice({ type: 'danger', text: error instanceof Error ? error.message : 'Could not add simulator.' });
    } finally {
      setRegistering(false);
    }
  };

  const handleCheckHealth = async (runtimeId: string) => {
    setCheckingId(runtimeId);
    try {
      const res = await checkRuntimeHealth(runtimeId);
      if (res) {
        setNotice({
          type: res.check.ok ? 'success' : 'danger',
          text: res.check.summary,
        });
      }
    } catch (err) {
      setNotice({
        type: 'danger',
        text: err instanceof Error ? err.message : 'Health check failed.',
      });
    } finally {
      setCheckingId(null);
    }
  };

  const handleDeleteRuntime = async (runtimeId: string, name: string) => {
    const res = await deleteRuntime(runtimeId);
    if (!res.ok) {
      setNotice({ type: 'danger', text: res.error ?? `Could not unregister "${name}".` });
    } else {
      setNotice({ type: 'info', text: `Unregistered Local PC runner "${name}".` });
    }
  };

  if (appMode === 'remote' && providerStatus?.runnerExecutionMode === 'HostedSimulation') {
    return (
      <div className="page-content">
        <section className="card">
          <h2 className="card-title">Hosted simulation</h2>
          <p>
            Runs and artifacts are stored in Azure. No PC, Copilot CLI or local tools are connected.
            For real Copilot runs, start Agent Team in Local mode on your PC.
          </p>
          {notice && <p role="alert">{notice.text}</p>}
          {mvpRuntimes.length ? (
            <p role="status">Hosted simulator registered. You can onboard agents in Agent Roster.</p>
          ) : (
            <button type="button" className="btn btn-primary" disabled={registering} onClick={() => void addSimulator()}>
              {registering ? 'Adding simulator...' : 'Add hosted simulator'}
            </button>
          )}
        </section>
      </div>
    );
  }

  return (
    <div className="page-content">
      {notice && (
        <div
          className={`banner ${
            notice.type === 'danger'
              ? 'banner-danger'
              : notice.type === 'success'
              ? 'banner-success'
              : 'banner-info'
          }`}
          role="status"
        >
          <span>{notice.text}</span>
          <button
            type="button"
            className="btn btn-ghost btn-sm"
            onClick={() => setNotice(null)}
          >
            Dismiss
          </button>
        </div>
      )}

      <div className="banner banner-info">
        <div className="row">
          <Lock size={17} aria-hidden="true" />
          <div>
            <strong>Runtime-Type Pinning Policy:</strong> Once an agent is configured with a runtime
            type (e.g., Local PC), it remains pinned to that type until manually changed—never
            automatically switching across runtime types. Reassignment across multiple instances of
            the <em>same</em> runtime type is supported.
          </div>
        </div>
      </div>

      {/* MVP Supported: Local PC Runners */}
      <section className="card" aria-label="Local PC Runners">
        <div className="card-header">
          <div>
            <h2 className="card-title">Local PC Runners (MVP Supported)</h2>
            <p className="card-subtitle">
              Backed by <strong>Copilot CLI wrapped by Agency</strong> with full local PC access
              (subject to each agent's tool allowlist).
            </p>
          </div>
          <button
            type="button"
            className="btn btn-primary btn-sm"
            onClick={() => setShowRegisterModal(true)}
          >
            <Plus size={14} aria-hidden="true" /> Register Local Runner
          </button>
        </div>

        {mvpRuntimes.length === 0 ? (
          <div className="empty-state">
            <Cpu size={28} aria-hidden="true" />
            <h3>No Local PC runners registered yet</h3>
            <p>
              Register your PC’s <code>agency copilot</code> environment with a live pre-flight
              check to start onboarding agents and executing local tasks.
            </p>
            <button
              type="button"
              className="btn btn-primary"
              onClick={() => setShowRegisterModal(true)}
            >
              <Plus size={14} aria-hidden="true" /> Register Local Runner
            </button>
          </div>
        ) : (
          <div className="grid-cards">
            {mvpRuntimes.map((rt) => {
            const assignedTeammates = agents.filter((a) => a.defaultRuntimeId === rt.id);
            return (
              <article key={rt.id} className="workstation-card">
                <div className="card-header" style={{ marginBottom: 0 }}>
                  <div>
                    <h3 className="card-title">{rt.name}</h3>
                    <p className="card-subtitle">
                      {RUNTIME_TYPE_LABELS[rt.type]} · {rt.engine}
                    </p>
                  </div>
                  <ConnectivityBadge connectivity={rt.connectivity} />
                </div>

                <div className="runner-spec-grid">
                  <div className="runner-spec-cell">
                    <span className="roster-config-key">Connection</span>
                    <div className="roster-config-val">
                      {rt.connectionMode === 'local_bff' ? (
                        <span className="mono">{rt.endpoint}</span>
                      ) : (
                        rt.endpoint
                      )}
                    </div>
                    <div className="muted">
                      Heartbeat:{' '}
                      {rt.lastHeartbeatAt
                        ? new Date(rt.lastHeartbeatAt).toLocaleTimeString()
                        : 'Never'}
                    </div>
                  </div>

                  <div className="runner-spec-cell">
                    <span className="roster-config-key">CLI &amp; Protocol</span>
                    <div className="roster-config-val mono">
                      {rt.launcherCommand ?? 'agency copilot'}
                    </div>
                    <div className="muted">
                      {(rt.executionProtocol ?? 'jsonl').toUpperCase()} · model:{' '}
                      {rt.defaultModel ?? 'auto'}
                    </div>
                  </div>

                  <div className="runner-spec-cell">
                    <span className="roster-config-key">Workspace &amp; Scope</span>
                    <div className="roster-config-val mono" style={{ wordBreak: 'break-all' }}>
                      {rt.defaultWorkingDir ?? 'D:\\Workspace\\Code'}
                    </div>
                    <div className="muted">
                      {rt.filesystemScope}
                      {rt.sandboxShell ? ' · --sandbox' : ''}
                    </div>
                  </div>

                  <div className="runner-spec-cell">
                    <span className="roster-config-key">Policy &amp; Host</span>
                    <div className="roster-config-val">
                      Max {rt.maxConcurrentRuns ?? 2} · {rt.runTimeoutMinutes ?? 30}m
                    </div>
                    <div className="muted">
                      {rt.mcpPolicy === 'profile_only'
                        ? `--profile-only ${rt.agencyProfile ?? 'default'}`
                        : rt.mcpPolicy === 'base_config'
                        ? 'Base Agency config'
                        : '--no-default-mcps'}
                      {rt.disableAutoUpdate !== false ? ' · --no-auto-update' : ''}
                    </div>
                    {rt.hostMetadata && (
                      <div className="muted">
                        {rt.hostMetadata.hostname} · Agency {rt.hostMetadata.agencyVersion} ·
                        Copilot {rt.hostMetadata.copilotCliVersion}
                      </div>
                    )}
                  </div>
                </div>

                {rt.labels && rt.labels.length > 0 && (
                  <div className="chip-list">
                    {rt.labels.map((lbl) => (
                      <span key={lbl} className="tool-chip">
                        #{lbl}
                      </span>
                    ))}
                  </div>
                )}

                <div className="desk-bubble">
                  <div className="desk-bubble-label">
                    <span>Teammates stationed here ({assignedTeammates.length})</span>
                  </div>
                  {assignedTeammates.length === 0 ? (
                    <span className="muted">No teammates assigned to this instance yet.</span>
                  ) : (
                    <div className="row" style={{ gap: 10 }}>
                      {assignedTeammates.map((member) => (
                        <div key={member.id} className="row" style={{ gap: 6 }}>
                          <AgentAvatar
                            name={member.name}
                            initials={member.avatarInitials}
                            accentColor={member.accentColor}
                            avatarStyle={member.avatarStyle}
                            size={26}
                          />
                          <strong style={{ fontSize: 12.5 }}>{member.name}</strong>
                        </div>
                      ))}
                    </div>
                  )}
                </div>

                <div className="chip-list">
                  {rt.capabilities.map((cap) => (
                    <span key={cap} className="badge badge-success">
                      <CheckCircle2 size={11} aria-hidden="true" /> {cap}
                    </span>
                  ))}
                </div>

                <div
                  className="row-between"
                  style={{ paddingTop: 10, borderTop: '1px solid var(--border-subtle)' }}
                >
                  <div className="row">
                    <button
                      type="button"
                      className="btn btn-primary btn-sm"
                      disabled={checkingId === rt.id}
                      onClick={() => void handleCheckHealth(rt.id)}
                    >
                      <Activity size={12} aria-hidden="true" />{' '}
                      {checkingId === rt.id ? 'Checking…' : 'Check Health'}
                    </button>
                    <button
                      type="button"
                      className={`btn btn-sm ${rt.connectivity === 'online' ? '' : ''}`}
                      onClick={() => void setRuntimeConnectivity(rt.id, 'online')}
                    >
                      <Wifi size={12} aria-hidden="true" /> Online
                    </button>
                    <button
                      type="button"
                      className={`btn btn-sm ${rt.connectivity === 'offline' ? 'btn-danger' : ''}`}
                      onClick={() => void setRuntimeConnectivity(rt.id, 'offline')}
                    >
                      <WifiOff size={12} aria-hidden="true" /> Offline
                    </button>
                    <button
                      type="button"
                      className="btn btn-sm"
                      onClick={() => void setRuntimeConnectivity(rt.id, 'unknown')}
                    >
                      <HelpCircle size={12} aria-hidden="true" /> Unknown
                    </button>
                  </div>

                  <button
                    type="button"
                    className="btn btn-danger btn-sm"
                    title={`Unregister ${rt.name}`}
                    aria-label={`Unregister ${rt.name}`}
                    onClick={() => void handleDeleteRuntime(rt.id, rt.name)}
                  >
                    <Trash2 size={12} aria-hidden="true" />
                  </button>
                </div>
              </article>
            );
          })}
        </div>
        )}
      </section>

      {/* Post-MVP Adapter Targets */}
      <section className="card" aria-label="Future adapter targets">
        <div className="card-header">
          <div>
            <h2 className="card-title">Post-MVP Runtime Adapters (Not Connected)</h2>
            <p className="card-subtitle">
              MVP supports the Local PC runner only. These adapters are planned in sequence:
              DevBox next, followed by AgentHive and Microsoft Scout.
            </p>
          </div>
        </div>

        <div className="grid-cards">
          {futureRuntimes.map((rt) => (
            <article key={rt.id} className="adapter-blueprint">
              <div className="card-header">
                <div className="row">
                  <Cpu size={16} aria-hidden="true" />
                  <div>
                    <h3 className="card-title">{rt.name}</h3>
                    <p className="card-subtitle">{rt.availabilityLabel}</p>
                  </div>
                </div>
                <span className="badge badge-neutral">Not Connected</span>
              </div>

              <div style={{ fontSize: 12, color: 'var(--text-secondary)', marginBottom: 10 }}>
                <div>
                  <strong>Runtime Type:</strong> {RUNTIME_TYPE_LABELS[rt.type]}
                </div>
                <div style={{ marginTop: 4 }}>
                  <strong>Engine:</strong> {rt.engine}
                </div>
                <div style={{ marginTop: 4 }}>
                  <strong>Scope:</strong> {rt.filesystemScope}
                </div>
              </div>

              <div className="chip-list">
                {rt.unsupportedCapabilities.map((item) => (
                  <span key={item} className="tool-chip">
                    {item}
                  </span>
                ))}
              </div>
            </article>
          ))}
        </div>
      </section>

      {showRegisterModal && (
        <RegisterLocalRunnerModal
          onClose={() => setShowRegisterModal(false)}
          onRegistered={(runnerName) =>
            setNotice({
              type: 'success',
              text: `Registered "${runnerName}" as a verified Local PC runner.`,
            })
          }
        />
      )}
    </div>
  );
};
