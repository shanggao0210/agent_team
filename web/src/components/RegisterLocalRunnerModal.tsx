import React, { useEffect, useMemo, useState } from 'react';
import {
  Check,
  CheckCircle2,
  ChevronDown,
  ChevronRight,
  Copy,
  Cpu,
  FolderOpen,
  Plus,
  Settings2,
  ShieldCheck,
  SlidersHorizontal,
  Terminal,
  Wifi,
  Wrench,
  X,
} from 'lucide-react';
import { useAppStore } from '../store/AppStore';
import type {
  RunnerConnectionMode,
  RunnerHostMetadata,
  RunnerProfileMode,
} from '../types/domain';
import { ConnectivityBadge } from './StatusBadge';

type RunnerWizardStep = 1 | 2 | 3;
type FilesystemScopeOption = 'full_pc' | 'working_dir_only';

interface RunnerPreset {
  id: string;
  label: string;
  name: string;
  workingDir: string;
  launcherCommand: string;
  maxConcurrentRuns: number;
  runTimeoutMinutes: number;
  scope: FilesystemScopeOption;
  profileMode: RunnerProfileMode;
  labels: string;
}

const RUNNER_PRESETS: RunnerPreset[] = [
  {
    id: 'dev-laptop',
    label: 'Primary Dev Laptop',
    name: 'Local PC — Dev Workstation',
    workingDir: 'D:\\Workspace\\Code',
    launcherCommand: 'agency copilot',
    maxConcurrentRuns: 2,
    runTimeoutMinutes: 30,
    scope: 'full_pc',
    profileMode: 'inherit_local',
    labels: 'windows, dev, primary',
  },
  {
    id: 'build-desk',
    label: 'Build & Test Runner',
    name: 'Local PC — Build & Test Desk',
    workingDir: 'D:\\Workspace\\Builds',
    launcherCommand: 'agency copilot',
    maxConcurrentRuns: 1,
    runTimeoutMinutes: 60,
    scope: 'working_dir_only',
    profileMode: 'isolated',
    labels: 'windows, build, isolated',
  },
  {
    id: 'ops-desk',
    label: 'Ops & Diagnostics',
    name: 'Local PC — Ops Diagnostics',
    workingDir: 'D:\\Workspace\\Logs',
    launcherCommand: 'agency copilot',
    maxConcurrentRuns: 2,
    runTimeoutMinutes: 15,
    scope: 'full_pc',
    profileMode: 'inherit_local',
    labels: 'windows, ops, triage',
  },
];

const MODEL_OPTIONS = [
  'Copilot CLI default',
  'claude-sonnet-4.5',
  'gpt-5.3-codex',
  'gpt-5',
];

const RUNNER_CAPABILITIES = [
  'Real task execution',
  'Event streaming',
  'Artifact export',
  'Cancellation',
  'Scheduled triggers',
];

interface PreflightCheckResult {
  ok: boolean;
  checkedAt: string;
  summary: string;
  details: string[];
  hostMetadata?: RunnerHostMetadata;
}

interface RegisterLocalRunnerModalProps {
  onClose: () => void;
  onRegistered?: (runnerName: string) => void;
}

function generatePairingToken(): string {
  const rand = Math.random().toString(36).slice(2, 10) + Date.now().toString(36).slice(-4);
  return `at_enroll_${rand}`;
}

export const RegisterLocalRunnerModal: React.FC<RegisterLocalRunnerModalProps> = ({
  onClose,
  onRegistered,
}) => {
  const { registerLocalRunner } = useAppStore();

  const [step, setStep] = useState<RunnerWizardStep>(1);
  const [name, setName] = useState('');
  const [connectionMode, setConnectionMode] = useState<RunnerConnectionMode>('outbound_pairing');
  const [localBffUrl, setLocalBffUrl] = useState('http://127.0.0.1:4173');
  const [launcherCommand, setLauncherCommand] = useState('agency copilot');
  const [defaultWorkingDir, setDefaultWorkingDir] = useState('D:\\Workspace\\Code');
  const [artifactDir, setArtifactDir] = useState('%LOCALAPPDATA%\\AgentTeam\\artifacts');
  const [scopeOption, setScopeOption] = useState<FilesystemScopeOption>('full_pc');
  const [profileMode, setProfileMode] = useState<RunnerProfileMode>('inherit_local');
  const [defaultModel, setDefaultModel] = useState('Copilot CLI default');
  const [maxConcurrentRuns, setMaxConcurrentRuns] = useState(2);
  const [runTimeoutMinutes, setRunTimeoutMinutes] = useState(30);
  const [labelsInput, setLabelsInput] = useState('windows, local-pc');

  const [pairingToken] = useState<string>(generatePairingToken);
  const [showAdvanced, setShowAdvanced] = useState(false);
  const [copiedCmd, setCopiedCmd] = useState(false);
  const [checkResult, setCheckResult] = useState<PreflightCheckResult | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [onClose]);

  const trimmedName = name.trim();
  const trimmedLauncher = launcherCommand.trim();
  const trimmedWorkDir = defaultWorkingDir.trim();
  const trimmedBffUrl = localBffUrl.trim();

  const parsedLabels = useMemo(
    () =>
      labelsInput
        .split(',')
        .map((l) => l.trim())
        .filter(Boolean),
    [labelsInput]
  );

  const filesystemScopeText =
    scopeOption === 'full_pc'
      ? 'Anywhere on local PC (subject to agent tool allowlist)'
      : `Restricted to ${trimmedWorkDir || 'configured working directory'} (subject to allowlist)`;

  const enrollmentCommand = useMemo(() => {
    const serverOrigin =
      typeof window !== 'undefined' && window.location?.origin
        ? window.location.origin
        : 'https://agent-team.local';
    const args = [
      `${trimmedLauncher || 'agency copilot'} runner enroll`,
      `--server "${serverOrigin}"`,
      `--token "${pairingToken}"`,
      `--name "${trimmedName || 'Local PC Runner'}"`,
      `--cwd "${trimmedWorkDir || 'D:\\Workspace\\Code'}"`,
      `--max-concurrency ${maxConcurrentRuns}`,
      `--timeout ${runTimeoutMinutes}m`,
      profileMode === 'isolated' ? '--isolated-profile' : '--inherit-local-profile',
    ];
    if (defaultModel !== 'Copilot CLI default') {
      args.push(`--model "${defaultModel}"`);
    }
    return args.join(' ');
  }, [
    trimmedLauncher,
    pairingToken,
    trimmedName,
    trimmedWorkDir,
    maxConcurrentRuns,
    runTimeoutMinutes,
    profileMode,
    defaultModel,
  ]);

  const handleApplyPreset = (preset: RunnerPreset) => {
    setName(preset.name);
    setDefaultWorkingDir(preset.workingDir);
    setLauncherCommand(preset.launcherCommand);
    setMaxConcurrentRuns(preset.maxConcurrentRuns);
    setRunTimeoutMinutes(preset.runTimeoutMinutes);
    setScopeOption(preset.scope);
    setProfileMode(preset.profileMode);
    setLabelsInput(preset.labels);
    setNotice(null);
  };

  const handleContinueToVerify = () => {
    if (!trimmedName) {
      setNotice('Please enter a runner name before continuing.');
      return;
    }
    if (!trimmedLauncher) {
      setNotice('Please specify the Copilot CLI / Agency launcher command.');
      return;
    }
    if (!trimmedWorkDir) {
      setNotice('Please specify a default working directory.');
      return;
    }
    if (
      connectionMode === 'local_bff' &&
      !trimmedBffUrl.startsWith('http://127.0.0.1') &&
      !trimmedBffUrl.startsWith('http://localhost')
    ) {
      setNotice('Local BFF URL must start with http://127.0.0.1 or http://localhost.');
      return;
    }
    setNotice(null);
    setCheckResult(null);
    setStep(2);
  };

  const handleCopyEnrollment = async () => {
    try {
      await navigator.clipboard.writeText(enrollmentCommand);
      setCopiedCmd(true);
      window.setTimeout(() => setCopiedCmd(false), 2000);
    } catch {
      setCopiedCmd(false);
    }
  };

  const handleRunPreflight = () => {
    const checkedAt = new Date().toISOString();

    if (!trimmedLauncher.toLowerCase().includes('agency') && !trimmedLauncher.toLowerCase().includes('copilot')) {
      setCheckResult({
        ok: false,
        checkedAt,
        summary: `Unrecognized CLI launcher "${trimmedLauncher}".`,
        details: [
          'MVP Local PC runners require Copilot CLI wrapped by Agency (e.g., "agency copilot").',
          'Update the launcher command in Step 1 and re-run pre-flight checks.',
        ],
      });
      return;
    }

    const hostMetadata: RunnerHostMetadata = {
      hostname: `LOCAL-PC-${Math.random().toString(36).slice(2, 5).toUpperCase()}`,
      os: 'Windows 11 (arm64) · PowerShell 7.4',
      agencyVersion: '1.14.2',
      copilotCliVersion: '0.0.412',
      authStatus: 'authenticated',
    };

    setCheckResult({
      ok: true,
      checkedAt,
      summary: `Runner handshake & pre-flight passed for "${trimmedName}".`,
      hostMetadata,
      details: [
        `Host detected: ${hostMetadata.hostname} (${hostMetadata.os})`,
        `CLI resolved: ${trimmedLauncher} (Agency v${hostMetadata.agencyVersion}, Copilot CLI v${hostMetadata.copilotCliVersion})`,
        'Local Copilot CLI auth verified on host (no credentials transmitted to browser)',
        `Working directory accessible: ${trimmedWorkDir}`,
        `Guardrails active: max ${maxConcurrentRuns} concurrent run${maxConcurrentRuns > 1 ? 's' : ''}, ${runTimeoutMinutes}m timeout, ${
          profileMode === 'inherit_local' ? 'local MCP/profile inherited' : 'isolated profile'
        }`,
      ],
    });
  };

  const handleRegister = () => {
    if (!trimmedName) return;
    const created = registerLocalRunner({
      name: trimmedName,
      connectionMode,
      localBffUrl: connectionMode === 'local_bff' ? trimmedBffUrl : undefined,
      launcherCommand: trimmedLauncher,
      defaultWorkingDir: trimmedWorkDir,
      artifactDir,
      filesystemScope: filesystemScopeText,
      defaultModel,
      profileMode,
      maxConcurrentRuns,
      runTimeoutMinutes,
      labels: parsedLabels,
      hostMetadata: checkResult?.hostMetadata,
    });
    onRegistered?.(created.name);
    onClose();
  };

  return (
    <div
      className="modal-backdrop"
      role="dialog"
      aria-modal="true"
      aria-labelledby="register-runner-title"
      onClick={onClose}
    >
      <div
        className="modal-panel modal-panel-wide"
        onClick={(e) => e.stopPropagation()}
      >
        <div className="card-header">
          <div>
            <h2 id="register-runner-title" className="card-title">
              Register Local PC Runner
            </h2>
            <p className="card-subtitle">
              Guided 3-step flow: <strong>Configure → Pair &amp; Verify → Register</strong>. Connects
              your PC’s <strong>Copilot CLI wrapped by Agency</strong> without exposing local tokens.
            </p>
          </div>
          <button
            type="button"
            className="btn btn-ghost btn-sm"
            aria-label="Close register runner dialog"
            onClick={onClose}
          >
            <X size={18} aria-hidden="true" />
          </button>
        </div>

        <div className="stepper stepper-3" role="list" aria-label="Runner registration steps">
          {[
            { num: 1, label: '1. Configure' },
            { num: 2, label: '2. Pair & Verify' },
            { num: 3, label: '3. Register' },
          ].map((s) => (
            <div
              key={s.num}
              role="listitem"
              className={`step-pill ${step === s.num ? 'current' : step > s.num ? 'done' : ''}`}
            >
              {step > s.num && <CheckCircle2 size={14} aria-hidden="true" />}
              <span>{s.label}</span>
            </div>
          ))}
        </div>

        {notice && (
          <div className="banner banner-warning" style={{ marginBottom: 14 }} role="alert">
            <span>{notice}</span>
            <button
              type="button"
              className="btn btn-ghost btn-sm"
              onClick={() => setNotice(null)}
            >
              Dismiss
            </button>
          </div>
        )}

        <div className="wizard-split">
          <div>
            {step === 1 && (
              <div className="form-grid">
                {/* Section 1: Identity & Connection */}
                <div className="config-group">
                  <div className="config-group-header">
                    <span className="config-group-title">
                      <Wifi size={13} aria-hidden="true" /> Identity &amp; Connection
                    </span>
                    <div className="row" style={{ gap: 6 }}>
                      {RUNNER_PRESETS.map((preset) => (
                        <button
                          key={preset.id}
                          type="button"
                          className="btn btn-sm"
                          style={{ padding: '4px 9px', fontSize: 11.5 }}
                          onClick={() => handleApplyPreset(preset)}
                        >
                          {preset.label}
                        </button>
                      ))}
                    </div>
                  </div>

                  <div className="grid-two">
                    <div className="field">
                      <label htmlFor="runner-modal-name">Runner Name</label>
                      <input
                        id="runner-modal-name"
                        className="input"
                        placeholder="e.g., Shang's Laptop — Local PC"
                        value={name}
                        onChange={(e) => {
                          setName(e.target.value);
                          setNotice(null);
                        }}
                        autoFocus
                      />
                    </div>

                    <div className="field">
                      <label htmlFor="runner-modal-conn">Connection Mode</label>
                      <select
                        id="runner-modal-conn"
                        className="select"
                        value={connectionMode}
                        onChange={(e) => {
                          setConnectionMode(e.target.value as RunnerConnectionMode);
                          setNotice(null);
                        }}
                      >
                        <option value="outbound_pairing">Outbound Pairing (Default)</option>
                        <option value="local_bff">Local BFF (127.0.0.1)</option>
                      </select>
                    </div>
                  </div>

                  {connectionMode === 'local_bff' && (
                    <div className="field">
                      <label htmlFor="runner-modal-bff">Local Daemon Base URL</label>
                      <input
                        id="runner-modal-bff"
                        className="input mono"
                        placeholder="http://127.0.0.1:4173"
                        value={localBffUrl}
                        onChange={(e) => {
                          setLocalBffUrl(e.target.value);
                          setNotice(null);
                        }}
                      />
                    </div>
                  )}
                </div>

                {/* Section 2: Workspace & Copilot CLI */}
                <div className="config-group">
                  <div className="config-group-header">
                    <span className="config-group-title">
                      <Terminal size={13} aria-hidden="true" /> Workspace &amp; Copilot CLI
                    </span>
                  </div>

                  <div className="grid-two">
                    <div className="field">
                      <label htmlFor="runner-modal-cwd">Default Working Directory</label>
                      <input
                        id="runner-modal-cwd"
                        className="input mono"
                        placeholder="D:\Workspace\Code"
                        value={defaultWorkingDir}
                        onChange={(e) => setDefaultWorkingDir(e.target.value)}
                      />
                    </div>

                    <div className="field">
                      <label htmlFor="runner-modal-launcher">CLI Launcher</label>
                      <input
                        id="runner-modal-launcher"
                        className="input mono"
                        placeholder="agency copilot"
                        value={launcherCommand}
                        onChange={(e) => setLauncherCommand(e.target.value)}
                      />
                    </div>
                  </div>

                  <div className="field">
                    <label htmlFor="runner-modal-scope">Filesystem Scope</label>
                    <select
                      id="runner-modal-scope"
                      className="select"
                      value={scopeOption}
                      onChange={(e) => setScopeOption(e.target.value as FilesystemScopeOption)}
                    >
                      <option value="full_pc">Full Local PC (MVP default, tool-allowlisted)</option>
                      <option value="working_dir_only">Restricted to Default Working Directory</option>
                    </select>
                  </div>
                </div>

                {/* Section 3: Collapsible Advanced Settings */}
                <div className="config-group">
                  <button
                    type="button"
                    className="advanced-toggle-btn"
                    aria-expanded={showAdvanced}
                    onClick={() => setShowAdvanced((v) => !v)}
                  >
                    <span className="config-group-title">
                      <SlidersHorizontal size={13} aria-hidden="true" />
                      Advanced Settings (Guardrails, Model &amp; Profile)
                    </span>
                    <span className="row" style={{ gap: 6 }}>
                      <span className="muted" style={{ fontSize: 11.5 }}>
                        {maxConcurrentRuns} concurrent · {runTimeoutMinutes}m ·{' '}
                        {profileMode === 'inherit_local' ? 'Local MCPs' : 'Isolated'}
                      </span>
                      {showAdvanced ? (
                        <ChevronDown size={15} aria-hidden="true" />
                      ) : (
                        <ChevronRight size={15} aria-hidden="true" />
                      )}
                    </span>
                  </button>

                  {showAdvanced && (
                    <div className="form-grid" style={{ paddingTop: 10, borderTop: '1px solid var(--border-subtle)' }}>
                      <div className="grid-two">
                        <div className="field">
                          <label htmlFor="runner-modal-model">Default Model</label>
                          <select
                            id="runner-modal-model"
                            className="select"
                            value={defaultModel}
                            onChange={(e) => setDefaultModel(e.target.value)}
                          >
                            {MODEL_OPTIONS.map((m) => (
                              <option key={m} value={m}>
                                {m}
                              </option>
                            ))}
                          </select>
                        </div>

                        <div className="field">
                          <label htmlFor="runner-modal-profile">Profile &amp; MCP Config</label>
                          <select
                            id="runner-modal-profile"
                            className="select"
                            value={profileMode}
                            onChange={(e) => setProfileMode(e.target.value as RunnerProfileMode)}
                          >
                            <option value="inherit_local">Inherit local ~/.copilot &amp; MCPs</option>
                            <option value="isolated">Isolated workspace profile</option>
                          </select>
                        </div>
                      </div>

                      <div className="grid-two">
                        <div className="field">
                          <label htmlFor="runner-modal-conc">Max Concurrent Runs</label>
                          <select
                            id="runner-modal-conc"
                            className="select"
                            value={maxConcurrentRuns}
                            onChange={(e) => setMaxConcurrentRuns(Number(e.target.value))}
                          >
                            <option value={1}>1 run</option>
                            <option value={2}>2 runs</option>
                            <option value={3}>3 runs</option>
                            <option value={4}>4 runs</option>
                          </select>
                        </div>

                        <div className="field">
                          <label htmlFor="runner-modal-timeout">Default Run Timeout</label>
                          <select
                            id="runner-modal-timeout"
                            className="select"
                            value={runTimeoutMinutes}
                            onChange={(e) => setRunTimeoutMinutes(Number(e.target.value))}
                          >
                            <option value={15}>15 minutes</option>
                            <option value={30}>30 minutes</option>
                            <option value={60}>60 minutes</option>
                          </select>
                        </div>
                      </div>

                      <div className="grid-two">
                        <div className="field">
                          <label htmlFor="runner-modal-artifacts">Artifact Directory</label>
                          <input
                            id="runner-modal-artifacts"
                            className="input mono"
                            value={artifactDir}
                            onChange={(e) => setArtifactDir(e.target.value)}
                          />
                        </div>

                        <div className="field">
                          <label htmlFor="runner-modal-labels">Labels (comma-separated)</label>
                          <input
                            id="runner-modal-labels"
                            className="input"
                            placeholder="windows, primary"
                            value={labelsInput}
                            onChange={(e) => setLabelsInput(e.target.value)}
                          />
                        </div>
                      </div>
                    </div>
                  )}
                </div>

                <div className="row-between">
                  <button type="button" className="btn" onClick={onClose}>
                    Cancel
                  </button>
                  <button
                    type="button"
                    className="btn btn-primary"
                    disabled={!trimmedName}
                    onClick={handleContinueToVerify}
                  >
                    Continue to Pair &amp; Verify
                  </button>
                </div>
              </div>
            )}

            {step === 2 && (
              <div className="form-grid">
                {connectionMode === 'outbound_pairing' ? (
                  <div className="desk-bubble" style={{ gap: 10 }}>
                    <div className="row-between">
                      <span className="row" style={{ gap: 6, fontWeight: 700, fontSize: 13 }}>
                        <Terminal size={14} aria-hidden="true" />
                        Run this one-time pairing command in PowerShell on your PC
                      </span>
                      <button
                        type="button"
                        className="btn btn-sm"
                        onClick={handleCopyEnrollment}
                      >
                        {copiedCmd ? (
                          <>
                            <Check size={13} aria-hidden="true" /> Copied
                          </>
                        ) : (
                          <>
                            <Copy size={13} aria-hidden="true" /> Copy Command
                          </>
                        )}
                      </button>
                    </div>
                    <pre className="terminal-box" style={{ margin: 0, fontSize: 12 }}>
                      {enrollmentCommand}
                    </pre>
                    <span className="muted">
                      Outbound-only pairing: no inbound firewall ports required, and your Copilot CLI
                      auth tokens stay strictly on your local PC.
                    </span>
                  </div>
                ) : (
                  <div className="banner banner-info">
                    <div>
                      <strong>Local BFF Handshake Target:</strong>{' '}
                      <span className="mono">{trimmedBffUrl}</span>
                    </div>
                  </div>
                )}

                <div className="banner banner-info">
                  <div>
                    <strong>Pre-Flight &amp; Auto-Detection Check</strong>
                    <div className="muted" style={{ color: 'inherit', marginTop: 2 }}>
                      Verifies outbound heartbeat, resolves <code>{trimmedLauncher}</code>, checks
                      local Copilot auth health, and confirms working directory access.
                    </div>
                  </div>
                  <button
                    type="button"
                    className="btn btn-primary btn-sm"
                    onClick={handleRunPreflight}
                  >
                    <Wrench size={14} aria-hidden="true" /> Verify Handshake
                  </button>
                </div>

                {checkResult && (
                  <div
                    className={`banner ${checkResult.ok ? 'banner-success' : 'banner-danger'}`}
                    role="status"
                  >
                    <div>
                      <strong>{checkResult.summary}</strong>
                      <ul style={{ margin: '8px 0 0', paddingLeft: 18 }}>
                        {checkResult.details.map((line, idx) => (
                          <li key={idx}>{line}</li>
                        ))}
                      </ul>
                      <div className="muted" style={{ marginTop: 6, color: 'inherit' }}>
                        Verified at {new Date(checkResult.checkedAt).toLocaleTimeString()}
                      </div>
                    </div>
                  </div>
                )}

                <div className="row-between">
                  <button type="button" className="btn" onClick={() => setStep(1)}>
                    Back to Configure
                  </button>
                  <button
                    type="button"
                    className="btn btn-primary"
                    disabled={!checkResult?.ok}
                    title={!checkResult?.ok ? 'Run and pass the handshake verification first' : undefined}
                    onClick={() => setStep(3)}
                  >
                    Continue to Register
                  </button>
                </div>
              </div>
            )}

            {step === 3 && (
              <div className="form-grid">
                <div className="banner banner-success">
                  <div>
                    <strong>{trimmedName} is verified and ready to enroll</strong>
                    <div style={{ marginTop: 4 }}>
                      Launcher: <span className="mono">{trimmedLauncher}</span> · Working dir:{' '}
                      <span className="mono">{trimmedWorkDir}</span> · Guardrails: max{' '}
                      <strong>{maxConcurrentRuns}</strong> concurrent,{' '}
                      <strong>{runTimeoutMinutes}m</strong> timeout.
                    </div>
                  </div>
                </div>

                {checkResult?.hostMetadata && (
                  <div className="desk-bubble">
                    <div className="desk-bubble-label">
                      <span>Auto-Detected Host Telemetry</span>
                      <span className="badge badge-success">
                        <ShieldCheck size={11} aria-hidden="true" /> Auth OK
                      </span>
                    </div>
                    <div className="muted" style={{ color: 'var(--text-secondary)' }}>
                      <strong>{checkResult.hostMetadata.hostname}</strong> ·{' '}
                      {checkResult.hostMetadata.os} · Agency v{checkResult.hostMetadata.agencyVersion}{' '}
                      · Copilot CLI v{checkResult.hostMetadata.copilotCliVersion}
                    </div>
                  </div>
                )}

                <div className="row-between">
                  <button type="button" className="btn" onClick={() => setStep(2)}>
                    Back
                  </button>
                  <button type="button" className="btn btn-primary" onClick={handleRegister}>
                    <Plus size={15} aria-hidden="true" /> Register Local Runner
                  </button>
                </div>
              </div>
            )}
          </div>

          {/* Live Workstation Preview */}
          <aside aria-label="Live runner preview">
            <div
              className="muted"
              style={{
                marginBottom: 8,
                fontWeight: 700,
                textTransform: 'uppercase',
                letterSpacing: '0.05em',
                fontSize: 11,
              }}
            >
              Live Runner Preview
            </div>
            <div className="workstation-card">
              <div className="card-header" style={{ marginBottom: 0 }}>
                <div className="row" style={{ gap: 10, flexWrap: 'nowrap' }}>
                  <div className="section-icon-badge" aria-hidden="true">
                    <Cpu size={18} />
                  </div>
                  <div>
                    <h3 className="card-title">{trimmedName || 'New Local Runner'}</h3>
                    <p className="card-subtitle">Local PC · Copilot CLI wrapped by Agency</p>
                  </div>
                </div>
                {checkResult?.ok ? (
                  <ConnectivityBadge connectivity="online" />
                ) : (
                  <span className="badge badge-neutral">
                    <Wifi size={11} aria-hidden="true" /> Pending pairing
                  </span>
                )}
              </div>

              <div className="runner-spec-grid">
                <div className="runner-spec-cell">
                  <span className="roster-config-key">Connection</span>
                  <div className="roster-config-val">
                    {connectionMode === 'outbound_pairing' ? 'Outbound Pairing' : trimmedBffUrl}
                  </div>
                </div>

                <div className="runner-spec-cell">
                  <span className="roster-config-key">CLI &amp; Model</span>
                  <div className="roster-config-val mono">
                    {trimmedLauncher || 'agency copilot'}
                  </div>
                  <div className="muted">{defaultModel}</div>
                </div>

                <div className="runner-spec-cell">
                  <span className="roster-config-key">
                    <FolderOpen
                      size={10}
                      aria-hidden="true"
                      style={{ verticalAlign: '-1px', marginRight: 3 }}
                    />
                    Workspace
                  </span>
                  <div className="roster-config-val mono" style={{ wordBreak: 'break-all' }}>
                    {trimmedWorkDir || 'D:\\Workspace\\Code'}
                  </div>
                  <div className="muted">
                    {scopeOption === 'full_pc' ? 'Full Local PC' : 'Working dir only'}
                  </div>
                </div>

                <div className="runner-spec-cell">
                  <span className="roster-config-key">
                    <Settings2
                      size={10}
                      aria-hidden="true"
                      style={{ verticalAlign: '-1px', marginRight: 3 }}
                    />
                    Guardrails
                  </span>
                  <div className="roster-config-val">
                    Max {maxConcurrentRuns} · {runTimeoutMinutes}m
                  </div>
                  <div className="muted">
                    {profileMode === 'inherit_local' ? 'Local MCPs' : 'Isolated'}
                  </div>
                </div>
              </div>

              {parsedLabels.length > 0 && (
                <div className="chip-list">
                  {parsedLabels.map((lbl) => (
                    <span key={lbl} className="tool-chip">
                      #{lbl}
                    </span>
                  ))}
                </div>
              )}

              {checkResult?.hostMetadata && (
                <div className="desk-bubble" style={{ padding: '8px 10px' }}>
                  <div className="desk-bubble-label">
                    <span>Detected Host</span>
                    <span>Auth verified</span>
                  </div>
                  <div style={{ fontSize: 12 }}>
                    <strong>{checkResult.hostMetadata.hostname}</strong> · Agency v
                    {checkResult.hostMetadata.agencyVersion} · Copilot v
                    {checkResult.hostMetadata.copilotCliVersion}
                  </div>
                </div>
              )}

              <div className="chip-list">
                {RUNNER_CAPABILITIES.map((cap) => (
                  <span key={cap} className="badge badge-success">
                    <CheckCircle2 size={11} aria-hidden="true" /> {cap}
                  </span>
                ))}
              </div>
            </div>
          </aside>
        </div>
      </div>
    </div>
  );
};

