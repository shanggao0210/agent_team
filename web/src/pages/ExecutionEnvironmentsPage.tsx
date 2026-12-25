import React, { useState } from 'react';
import {
  Activity,
  Cloud,
  Cpu,
  Plus,
  Trash2,
  Wifi,
  WifiOff,
  HelpCircle,
} from 'lucide-react';
import { AgentAvatar } from '../components/AgentAvatar';
import { RegisterLocalRunnerModal } from '../components/RegisterLocalRunnerModal';
import { Heartbeat, PairedRunners, RunnerTypeBadge } from '../components/PairedRunners';
import { ConnectivityBadge } from '../components/StatusBadge';
import { useAppStore } from '../store/AppStore';

export const ExecutionEnvironmentsPage: React.FC = () => {
  const {
    agents,
    runtimes,
    appMode,
    providerStatus,
    connectionError,
    isStale,
    onboarding,
    openOnboardWizard,
    isHostedBackend,
    registerLocalRunner,
    setRuntimeConnectivity,
    checkRuntimeHealth,
    deleteRuntime,
  } = useAppStore();

  const [showRegisterModal, setShowRegisterModal] = useState(false);
  const [pairing, setPairing] = useState(false);
  const [registering, setRegistering] = useState(false);
  const [checkingId, setCheckingId] = useState<string | null>(null);
  const [notice, setNotice] = useState<{
    type: 'success' | 'danger' | 'info';
    text: string;
  } | null>(null);

  const registered = runtimes.filter((r) => r.isMvpSupported);
  const simulated = appMode === 'simulate' || providerStatus?.runnerExecutionMode === 'Simulated';
  const resume = onboarding === 'setup';

  const addSimulator = async () => {
    setRegistering(true);
    setNotice(null);
    try {
      await registerLocalRunner({ name: 'Hosted simulator', hostedSimulation: true });
      if (resume) openOnboardWizard();
    } catch (error) {
      setNotice({ type: 'danger', text: error instanceof Error ? error.message : 'Could not add simulator.' });
    } finally {
      setRegistering(false);
    }
  };

  const reportRunnerError = (error: unknown) => {
    setNotice({ type: 'danger', text: error instanceof Error ? error.message : 'Could not update this runner.' });
  };

  const handleCheckHealth = async (runtimeId: string) => {
    setCheckingId(runtimeId);
    try {
      const res = await checkRuntimeHealth(runtimeId);
      setNotice(res
        ? { type: res.check.ok ? 'success' : 'danger', text: res.check.summary }
        : { type: 'danger', text: 'This runner is no longer registered.' });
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

  if (isHostedBackend) {
    return (
      <div className="page-content environments">
        {resume && !connectionError && <div className="banner banner-info">Your onboarding draft is waiting. Finish setup or resume it from the header.</div>}
        <div className="grid-two">
          <section className="card runner-choice">
            <h2 className="card-title"><Cpu size={18} /> Run on my device</h2>
            <p>Use Copilot on a paired Windows PC or Dev Box with delegated account access or managed tool grants.</p>
            <button className="btn btn-primary" disabled={!!connectionError} onClick={() => setPairing(true)}>
              <Plus size={15} /> Pair runner
            </button>
          </section>
          <section className="card runner-choice">
            <h2 className="card-title"><Cloud size={18} /> Try hosted simulation</h2>
            <p>No installation. Use sample data stored in Azure, without Copilot or real repository access.</p>
            {notice && <p role="alert">{notice.text}</p>}
            {registered.some(r => r.type === 'hosted_simulator') ? (
              <div className="row">
                <RunnerTypeBadge type="hosted_simulator" />
                <span role="status">{isStale ? 'Registered at last sync' : 'Registered'}</span>
                {!connectionError && <button className="btn" onClick={openOnboardWizard}>{resume ? 'Resume onboarding' : 'Onboard Agent'}</button>}
              </div>
            ) : (
              <button type="button" className="btn" disabled={registering || !!connectionError} onClick={addSimulator}>
                {registering ? 'Adding simulator…' : 'Add hosted simulator'}
              </button>
            )}
          </section>
        </div>
        <PairedRunners open={pairing} onClose={() => setPairing(false)} />
      </div>
    );
  }

  return (
    <div className="page-content environments">
      {resume && !connectionError && <div className="banner banner-info">Your draft is waiting. Register or reconnect a runner, then resume onboarding.</div>}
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

      <section className="card" aria-label="Registered runners">
        <div className="card-header">
          <div>
            <h2 className="card-title">Registered runners</h2>
            <p className="card-subtitle">
              {simulated ? 'Simulated tasks only. No real Copilot execution.'
                : 'Copilot runs through Agency on the API machine, using each agent’s allowed tools.'}
            </p>
          </div>
          {registered.length > 0 && !connectionError && (
            <button className="btn btn-primary btn-sm" onClick={() => setShowRegisterModal(true)}>
              <Plus size={14} aria-hidden="true" /> Register Local Runner
            </button>
          )}
        </div>

        {registered.length === 0 ? (
          <div className="empty-state">
            <Cpu size={28} aria-hidden="true" />
            <h3>{isStale ? 'No Local PC runners at last sync' : 'No Local PC runners registered yet'}</h3>
            {!connectionError && (
              <>
                <p>
                  {appMode === 'simulate' ? 'Register a demo runner to try onboarding.'
                    : 'Register your PC and check the Agency installation before onboarding.'}
                </p>
                <button type="button" className="btn btn-primary" onClick={() => setShowRegisterModal(true)}>
                  <Plus size={14} aria-hidden="true" /> Register Local Runner
                </button>
              </>
            )}
          </div>
        ) : (
          <div className="grid-cards">
            {registered.map((rt) => {
            const assignedTeammates = agents.filter((a) => a.defaultRuntimeId === rt.id);
            return (
              <article key={rt.id} className="workstation-card">
                <div className="card-header" style={{ marginBottom: 0 }}>
                  <div>
                    <div className="row">
                      <RunnerTypeBadge type={rt.type} />
                      <h3 className="card-title">{rt.name}</h3>
                    </div>
                    <p className="card-subtitle">{simulated ? 'Simulated tasks' : rt.engine}</p>
                  </div>
                  <ConnectivityBadge connectivity={rt.connectivity} />
                </div>

                <Heartbeat runtime={rt} />
                <details>
                  <summary>Advanced configuration and capabilities</summary>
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

                  {!simulated && <p className="muted">{rt.capabilities.join(' · ')}</p>}
                  <p className="field-hint">Agents can switch between runners of the same type. They never switch types automatically.</p>
                </details>
                <div>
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

                <div
                  className="row-between"
                  style={{ paddingTop: 10, borderTop: '1px solid var(--border-subtle)' }}
                >
                  <div className="row">
                    <button
                      type="button"
                      className="btn btn-primary btn-sm"
                      disabled={checkingId !== null}
                      onClick={() => void handleCheckHealth(rt.id)}
                    >
                      <Activity size={12} aria-hidden="true" />{' '}
                      {checkingId === rt.id ? 'Checking…' : rt.connectivity === 'online' ? 'Check Health' : 'Reconnect runner'}
                    </button>
                    <details>
                      <summary>Troubleshooting</summary>
                      <p className="field-hint">{appMode === 'simulate' ? 'Simulate connectivity changes.'
                        : 'Check Agency sign-in and the working directory, then run a health check. Manual status changes do not start a runner.'}</p>
                      <div className="row">
                        <button className="btn btn-sm" onClick={() => setRuntimeConnectivity(rt.id, 'online').catch(reportRunnerError)}>
                          <Wifi size={12} aria-hidden="true" /> Online
                        </button>
                        <button className="btn btn-sm" onClick={() => setRuntimeConnectivity(rt.id, 'offline').catch(reportRunnerError)}>
                          <WifiOff size={12} aria-hidden="true" /> Offline
                        </button>
                        <button className="btn btn-sm" onClick={() => setRuntimeConnectivity(rt.id, 'unknown').catch(reportRunnerError)}>
                          <HelpCircle size={12} aria-hidden="true" /> Unknown
                        </button>
                      </div>
                    </details>
                  </div>

                  <button
                    type="button"
                    className="btn btn-danger btn-sm"
                    title={`Unregister ${rt.name}`}
                    aria-label={`Unregister ${rt.name}`}
                    onClick={() => handleDeleteRuntime(rt.id, rt.name).catch(reportRunnerError)}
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

      {showRegisterModal && (
        <RegisterLocalRunnerModal
          onClose={() => setShowRegisterModal(false)}
          onRegistered={(runnerName) => {
            setNotice({
              type: 'success',
              text: `Registered "${runnerName}"${appMode === 'simulate' ? ' in the browser demo' : ''}.`,
            });
            if (resume) openOnboardWizard();
          }}
        />
      )}
    </div>
  );
};
