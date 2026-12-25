import React, { useEffect, useMemo, useState } from 'react';
import {
  CheckCircle2,
  ChevronDown,
  ChevronRight,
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
  AgencyMcpPolicy,
  RunnerConnectionMode,
  RunnerExecutionProtocol,
  RunnerHostMetadata,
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
  executionProtocol: RunnerExecutionProtocol;
  mcpPolicy: AgencyMcpPolicy;
  agencyProfile?: string;
  disableAutoUpdate: boolean;
  sandboxShell: boolean;
  maxConcurrentRuns: number;
  runTimeoutMinutes: number;
  scope: FilesystemScopeOption;
  labels: string;
}

const RUNNER_PRESETS: RunnerPreset[] = [
  {
    id: 'dev-laptop',
    label: 'Primary Dev Laptop',
    name: 'Local PC — Dev Workstation',
    workingDir: 'D:\\Workspace\\Code',
    launcherCommand: 'agency copilot',
    executionProtocol: 'acp',
    mcpPolicy: 'explicit_only',
    disableAutoUpdate: true,
    sandboxShell: false,
    maxConcurrentRuns: 2,
    runTimeoutMinutes: 30,
    scope: 'full_pc',
    labels: 'windows, dev, primary',
  },
  {
    id: 'build-desk',
    label: 'Sandboxed Build Desk',
    name: 'Local PC — Sandboxed Build Desk',
    workingDir: 'D:\\Workspace\\Builds',
    launcherCommand: 'agency copilot',
    executionProtocol: 'jsonl',
    mcpPolicy: 'profile_only',
    agencyProfile: 'build-ci',
    disableAutoUpdate: true,
    sandboxShell: true,
    maxConcurrentRuns: 1,
    runTimeoutMinutes: 60,
    scope: 'working_dir_only',
    labels: 'windows, build, sandbox',
  },
  {
    id: 'ops-desk',
    label: 'Ops & Diagnostics',
    name: 'Local PC — Ops Diagnostics',
    workingDir: 'D:\\Workspace\\Logs',
    launcherCommand: 'agency copilot',
    executionProtocol: 'jsonl',
    mcpPolicy: 'base_config',
    disableAutoUpdate: true,
    sandboxShell: false,
    maxConcurrentRuns: 2,
    runTimeoutMinutes: 15,
    scope: 'full_pc',
    labels: 'windows, ops, triage',
  },
];

const MODEL_OPTIONS: Array<{ value: string; label: string }> = [
  { value: 'auto', label: 'auto (Copilot default)' },
  { value: 'gpt-6.3-astra', label: 'gpt-6.3-astra — GPT-6.3 Astra' },
  { value: 'gpt-6.2-sol', label: 'gpt-6.2-sol — GPT-6.2 Sol' },
  { value: 'gpt-6.2-astra', label: 'gpt-6.2-astra — GPT-6.2 Astra' },
  { value: 'gpt-6.1-sol', label: 'gpt-6.1-sol — GPT-6.1 Sol' },
  { value: 'gpt-6.1-terra', label: 'gpt-6.1-terra — GPT-6.1 Terra' },
  { value: 'gemini-4-neon', label: 'gemini-4-neon — Gemini 4 Neon' },
  { value: 'grok-4.7', label: 'grok-4.7 — Grok 4.7' },
];

function formatMcpPolicyShort(policy: AgencyMcpPolicy, profile?: string): string {
  if (policy === 'explicit_only') return '--no-default-mcps';
  if (policy === 'profile_only') return `--profile-only ${profile?.trim() || '<name>'}`;
  return 'Base Agency config';
}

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

export const RegisterLocalRunnerModal: React.FC<RegisterLocalRunnerModalProps> = ({
  onClose,
  onRegistered,
}) => {
  const { registerLocalRunner, verifyLocalRunner, appMode, providerStatus } = useAppStore();
  const demo = appMode === 'simulate';
  const simulated = demo || providerStatus?.runnerExecutionMode === 'Simulated';

  const [step, setStep] = useState<RunnerWizardStep>(1);
  const [name, setName] = useState('');
  const [connectionMode, setConnectionMode] = useState<RunnerConnectionMode>('direct');
  const [localBffUrl, setLocalBffUrl] = useState('http://127.0.0.1:4173');
  const [launcherCommand, setLauncherCommand] = useState('agency copilot');
  const [executionProtocol, setExecutionProtocol] = useState<RunnerExecutionProtocol>('acp');
  const [defaultWorkingDir, setDefaultWorkingDir] = useState('D:\\Workspace\\Code');
  const [artifactDir, setArtifactDir] = useState('%LOCALAPPDATA%\\AgentTeam\\artifacts');
  const [scopeOption, setScopeOption] = useState<FilesystemScopeOption>('full_pc');
  const [mcpPolicy, setMcpPolicy] = useState<AgencyMcpPolicy>('explicit_only');
  const [agencyProfile, setAgencyProfile] = useState('');
  const [disableAutoUpdate, setDisableAutoUpdate] = useState(true);
  const [sandboxShell, setSandboxShell] = useState(false);
  const [defaultModel, setDefaultModel] = useState('auto');
  const [maxConcurrentRuns, setMaxConcurrentRuns] = useState(2);
  const [runTimeoutMinutes, setRunTimeoutMinutes] = useState(30);
  const [labelsInput, setLabelsInput] = useState('windows, local-pc');

  const [showAdvanced, setShowAdvanced] = useState(false);
  const [checking, setChecking] = useState(false);
  const [registering, setRegistering] = useState(false);
  const [checkResult, setCheckResult] = useState<PreflightCheckResult | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  useEffect(() => {
    if (registering) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [onClose, registering]);

  const trimmedName = name.trim();
  const trimmedLauncher = launcherCommand.trim();
  const trimmedWorkDir = defaultWorkingDir.trim();
  const trimmedBffUrl = localBffUrl.trim();
  const trimmedProfile = agencyProfile.trim();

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
      ? 'Anywhere on local PC (--allow-all-paths, tool-allowlisted)'
      : `Restricted to ${trimmedWorkDir || 'working directory'} (-C)`;

  const perRunInvocationPreview = useMemo(() => {
    const base = trimmedLauncher || 'agency copilot';
    const parts: string[] = [base];
    if (executionProtocol === 'acp') {
      parts.push('--acp', '--no-ask-user', '--sync-session=off');
    } else {
      parts.push('-p "<task-objective>"', '--output-format json', '--stream on', '--no-ask-user');
      parts.push('--session-id "<run-uuid>"', `-C "${trimmedWorkDir || 'D:\\Workspace\\Code'}"`);
    }
    if (disableAutoUpdate) parts.push('--no-auto-update');
    if (mcpPolicy === 'explicit_only') {
      parts.push('--no-default-mcps');
    } else if (mcpPolicy === 'profile_only') {
      parts.push(`--profile-only "${trimmedProfile || 'default'}"`);
    }
    if (scopeOption === 'full_pc') parts.push('--allow-all-paths');
    if (sandboxShell) parts.push('--sandbox');
    if (defaultModel && defaultModel !== 'auto') parts.push(`--model "${defaultModel}"`);
    if (executionProtocol === 'jsonl') parts.push('--usage-output-file "<artifact-dir>\\usage.json"');
    return parts.join(' ');
  }, [
    trimmedLauncher,
    executionProtocol,
    trimmedWorkDir,
    disableAutoUpdate,
    mcpPolicy,
    trimmedProfile,
    scopeOption,
    sandboxShell,
    defaultModel,
  ]);

  const capabilities = useMemo(
    () => [
      simulated ? 'Simulated tasks' : 'Real task execution',
      executionProtocol === 'acp' ? 'ACP JSON-RPC streaming' : 'JSONL event streaming',
      'Artifact export',
      'Cancellation',
      'Scheduled triggers',
    ],
    [executionProtocol, simulated]
  );

  const handleApplyPreset = (preset: RunnerPreset) => {
    setName(preset.name);
    setDefaultWorkingDir(preset.workingDir);
    setLauncherCommand(preset.launcherCommand);
    setExecutionProtocol(preset.executionProtocol);
    setMcpPolicy(preset.mcpPolicy);
    setAgencyProfile(preset.agencyProfile ?? '');
    setDisableAutoUpdate(preset.disableAutoUpdate);
    setSandboxShell(preset.sandboxShell);
    setMaxConcurrentRuns(preset.maxConcurrentRuns);
    setRunTimeoutMinutes(preset.runTimeoutMinutes);
    setScopeOption(preset.scope);
    setLabelsInput(preset.labels);
    setNotice(null);
  };

  const handleContinueToVerify = () => {
    if (!trimmedName) {
      setNotice('Please enter a runner name before continuing.');
      return;
    }
    if (!trimmedLauncher) {
      setNotice('Please specify the Agency / Copilot CLI launcher command.');
      return;
    }
    if (!trimmedWorkDir) {
      setNotice('Please specify a default working directory.');
      return;
    }
    if (mcpPolicy === 'profile_only' && !trimmedProfile) {
      setNotice('Specify an Agency profile name when using --profile-only.');
      setShowAdvanced(true);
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

  const handleRunPreflight = async () => {
    setCheckResult(null);
    setNotice(null);
    setChecking(true);
    try {
      const result = await verifyLocalRunner({
        name: trimmedName || 'Local PC Runner',
        launcherCommand: trimmedLauncher,
        executionProtocol,
        defaultWorkingDir: trimmedWorkDir,
        mcpPolicy,
        agencyProfile: mcpPolicy === 'profile_only' ? trimmedProfile : undefined,
        disableAutoUpdate,
        sandboxShell,
        maxConcurrentRuns,
        runTimeoutMinutes,
      });
      setCheckResult(result);
    } catch (err) {
      setCheckResult({
        ok: false,
        checkedAt: new Date().toISOString(),
        summary: 'Could not reach backend to run live pre-flight verification.',
        details: [
          err instanceof Error ? err.message : 'Ensure the backend API is running and retry.',
        ],
      });
    } finally {
      setChecking(false);
    }
  };

  const handleRegister = async () => {
    if (registering || !checkResult?.ok) return;
    setNotice(null);
    setRegistering(true);
    try {
      const created = await registerLocalRunner({
        name: trimmedName,
        connectionMode,
        localBffUrl: connectionMode === 'local_bff' ? trimmedBffUrl : undefined,
        launcherCommand: trimmedLauncher,
        executionProtocol,
        defaultWorkingDir: trimmedWorkDir,
        artifactDir,
        filesystemScope: filesystemScopeText,
        defaultModel,
        mcpPolicy,
        agencyProfile: mcpPolicy === 'profile_only' ? trimmedProfile : undefined,
        disableAutoUpdate,
        sandboxShell,
        maxConcurrentRuns,
        runTimeoutMinutes,
        labels: parsedLabels,
        hostMetadata: checkResult.hostMetadata,
      });
      onRegistered?.(created.name);
      onClose();
    } catch (error) {
      setNotice(error instanceof Error ? error.message : 'Could not register the runner.');
    } finally {
      setRegistering(false);
    }
  };

  return (
    <div
      className="modal-backdrop"
      role="dialog"
      aria-modal="true"
      aria-labelledby="register-runner-title"
      onClick={registering ? undefined : onClose}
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
              {demo ? 'Browser demo only. This won’t check your PC, credentials or Copilot installation.'
                : 'Local mode checks the API machine. To pair another PC or Dev Box, use the hosted application.'}
            </p>
          </div>
          <button
            type="button"
            className="btn btn-ghost btn-sm"
            aria-label="Close register runner dialog"
            disabled={registering}
            onClick={onClose}
          >
            <X size={18} aria-hidden="true" />
          </button>
        </div>

        <div className="stepper stepper-3" role="list" aria-label="Runner registration steps">
          {[
            { num: 1, label: '1. Configure' },
            { num: 2, label: '2. Verify' },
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
                          style={{ padding: '4px 9px', fontSize: 12 }}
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
                        <option value="direct">Direct (API machine)</option>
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
                      <Terminal size={13} aria-hidden="true" /> Workspace &amp; Agency Copilot CLI
                    </span>
                  </div>

                  <div className="grid-two">
                    <div className="field">
                      <label htmlFor="runner-modal-cwd">Default Working Dir (-C)</label>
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
                      <option value="full_pc">Full Local PC (--allow-all-paths)</option>
                      <option value="working_dir_only">Working Directory Only (-C)</option>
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
                      Advanced Settings (Protocol, Agency MCP &amp; Guardrails)
                    </span>
                    <span className="row" style={{ gap: 6 }}>
                      <span className="muted">
                        {executionProtocol.toUpperCase()} · {formatMcpPolicyShort(mcpPolicy, trimmedProfile)} ·{' '}
                        {maxConcurrentRuns}×{runTimeoutMinutes}m
                      </span>
                      {showAdvanced ? (
                        <ChevronDown size={15} aria-hidden="true" />
                      ) : (
                        <ChevronRight size={15} aria-hidden="true" />
                      )}
                    </span>
                  </button>

                  {showAdvanced && (
                    <div
                      className="form-grid"
                      style={{ paddingTop: 10, borderTop: '1px solid var(--border-subtle)' }}
                    >
                      <div className="grid-two">
                        <div className="field">
                          <label htmlFor="runner-modal-proto">Execution Protocol</label>
                          <select
                            id="runner-modal-proto"
                            className="select"
                            value={executionProtocol}
                            onChange={(e) => {
                              setExecutionProtocol(e.target.value as RunnerExecutionProtocol);
                              if (e.target.value === 'acp') setMcpPolicy('explicit_only');
                            }}
                          >
                            <option value="acp">ACP session (--acp)</option>
                            <option value="jsonl">JSONL compatibility (--output-format json)</option>
                          </select>
                          {executionProtocol === 'acp' && <span className="field-hint">Direct ACP supports filesystem and shell grants. Use a paired runner for managed tools and approvals.</span>}
                        </div>

                        <div className="field">
                          <label htmlFor="runner-modal-model">Default Model (--model)</label>
                          <select
                            id="runner-modal-model"
                            className="select"
                            value={defaultModel}
                            onChange={(e) => setDefaultModel(e.target.value)}
                          >
                            {MODEL_OPTIONS.map((m) => (
                              <option key={m.value} value={m.value}>
                                {m.label}
                              </option>
                            ))}
                          </select>
                        </div>
                      </div>

                      <div className="grid-two">
                        <div className="field">
                          <label htmlFor="runner-modal-mcp">Agency MCP &amp; Config Policy</label>
                          <select
                            id="runner-modal-mcp"
                            className="select"
                            value={mcpPolicy}
                            disabled={executionProtocol === 'acp'}
                            onChange={(e) => setMcpPolicy(e.target.value as AgencyMcpPolicy)}
                          >
                            <option value="explicit_only">
                              Explicit allowlist only (--no-default-mcps)
                            </option>
                            <option value="base_config">Base Agency config (default MCPs)</option>
                            <option value="profile_only">Named profile only (--profile-only)</option>
                          </select>
                        </div>

                        {mcpPolicy === 'profile_only' ? (
                          <div className="field">
                            <label htmlFor="runner-modal-profile-name">Agency Profile Name</label>
                            <input
                              id="runner-modal-profile-name"
                              className="input mono"
                              placeholder="e.g., build-ci"
                              value={agencyProfile}
                              onChange={(e) => setAgencyProfile(e.target.value)}
                            />
                          </div>
                        ) : (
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
                        )}
                      </div>

                      {mcpPolicy === 'profile_only' && (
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
                      )}

                      <div className="grid-two">
                        <label
                          style={{
                            display: 'flex',
                            alignItems: 'flex-start',
                            gap: 8,
                            padding: '9px 11px',
                            borderRadius: 9,
                            border: '1px solid var(--border-subtle)',
                            background: 'var(--bg-surface)',
                            cursor: 'pointer',
                            fontSize: 12.5,
                            fontWeight: 600,
                          }}
                        >
                          <input
                            type="checkbox"
                            checked={disableAutoUpdate}
                            onChange={(e) => setDisableAutoUpdate(e.target.checked)}
                          />
                          <span>
                            Disable CLI auto-update (<code className="mono">--no-auto-update</code>)
                            <div className="muted" style={{ fontWeight: 400, marginTop: 2 }}>
                              Prevents unattended runs from stalling on download retries.
                            </div>
                          </span>
                        </label>

                        <label
                          style={{
                            display: 'flex',
                            alignItems: 'flex-start',
                            gap: 8,
                            padding: '9px 11px',
                            borderRadius: 9,
                            border: '1px solid var(--border-subtle)',
                            background: 'var(--bg-surface)',
                            cursor: 'pointer',
                            fontSize: 12.5,
                            fontWeight: 600,
                          }}
                        >
                          <input
                            type="checkbox"
                            checked={sandboxShell}
                            onChange={(e) => setSandboxShell(e.target.checked)}
                          />
                          <span>
                            OS shell sandbox (<code className="mono">--sandbox</code>)
                            <div className="muted" style={{ fontWeight: 400, marginTop: 2 }}>
                              Isolates shell commands inside Copilot CLI’s OS-level sandbox.
                            </div>
                          </span>
                        </label>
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

                      <div className="field">
                        <label htmlFor="runner-modal-artifacts">Artifact Staging Directory</label>
                        <input
                          id="runner-modal-artifacts"
                          className="input mono"
                          value={artifactDir}
                          onChange={(e) => setArtifactDir(e.target.value)}
                        />
                        <span className="field-hint">
                          Captures <code>--share</code> reports, <code>--usage-output-file</code>{' '}
                          metrics, and generated deliverables.
                        </span>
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
                    Continue to Verify
                  </button>
                </div>
              </div>
            )}

            {step === 2 && (
              <div className="form-grid">
                {connectionMode === 'local_bff' && (
                  <div className="banner banner-info">
                    <div>
                      <strong>Local BFF Handshake Target:</strong>{' '}
                      <span className="mono">{trimmedBffUrl}</span>
                    </div>
                  </div>
                )}

                <div className="desk-bubble" style={{ gap: 6 }}>
                  <div className="desk-bubble-label">
                    <span>{simulated ? 'Example only' : 'Command preview'}</span>
                    <span className="mono">{executionProtocol.toUpperCase()}</span>
                  </div>
                  <pre className="code-block" style={{ margin: 0, fontSize: 12 }}>
                    {perRunInvocationPreview}
                  </pre>
                </div>

                <div className="banner banner-info">
                  <div>
                    <strong>{demo ? 'Simulated check' : 'Pre-flight check'}</strong>
                    <div className="muted" style={{ color: 'inherit', marginTop: 2 }}>
                      {demo ? 'Checks the launcher text and returns sample host data.'
                        : <>Checks <code>{trimmedLauncher}</code>, local Copilot configuration
                          and <code>{trimmedWorkDir}</code> on the API machine.</>}
                    </div>
                  </div>
                  <button
                    type="button"
                    className="btn btn-primary btn-sm"
                    disabled={checking}
                    onClick={() => void handleRunPreflight()}
                  >
                    <Wrench size={14} aria-hidden="true" />{' '}
                    {checking ? 'Checking…' : demo ? 'Run simulated check' : 'Verify on API machine'}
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
                        Checked at {new Date(checkResult.checkedAt).toLocaleTimeString()}
                      </div>
                    </div>
                  </div>
                )}

                <div className="row-between">
                  <button type="button" className="btn" disabled={checking} onClick={() => setStep(1)}>
                    Back to Configure
                  </button>
                  <button
                    type="button"
                    className="btn btn-primary"
                    disabled={!checkResult?.ok}
                    title={
                      !checkResult?.ok ? 'Run and pass verification first' : undefined
                    }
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
                    <strong>{trimmedName} is ready to register{demo && ' in the browser demo'}</strong>
                    <div style={{ marginTop: 4 }}>
                      Engine: <span className="mono">{trimmedLauncher}</span> (
                      {executionProtocol.toUpperCase()}) · Policy:{' '}
                      <span className="mono">{formatMcpPolicyShort(mcpPolicy, trimmedProfile)}</span>{' '}
                      · Max <strong>{maxConcurrentRuns}</strong> concurrent ({runTimeoutMinutes}m)
                    </div>
                  </div>
                </div>

                {!demo && checkResult?.hostMetadata && (
                  <div className="desk-bubble">
                    <div className="desk-bubble-label">
                      <span>Auto-Detected Host Telemetry</span>
                      <span className="badge badge-success">
                        <ShieldCheck size={11} aria-hidden="true" /> Auth OK
                      </span>
                    </div>
                    <div className="muted" style={{ color: 'var(--text-secondary)' }}>
                      <strong>{checkResult.hostMetadata.hostname}</strong> ·{' '}
                      {checkResult.hostMetadata.os} · Agency {checkResult.hostMetadata.agencyVersion}{' '}
                      · Copilot CLI {checkResult.hostMetadata.copilotCliVersion}
                    </div>
                  </div>
                )}

                <div className="row-between">
                  <button type="button" className="btn" disabled={registering} onClick={() => setStep(2)}>
                    Back
                  </button>
                  <button type="button" className="btn btn-primary" disabled={registering} onClick={handleRegister}>
                    <Plus size={15} aria-hidden="true" /> {registering ? 'Registering…' : 'Register Local Runner'}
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
                fontSize: 12,
              }}
            >
              Runner Preview
            </div>
            <div className="workstation-card">
              <div className="card-header" style={{ marginBottom: 0 }}>
                <div className="row" style={{ gap: 10, flexWrap: 'nowrap' }}>
                  <div className="section-icon-badge" aria-hidden="true">
                    <Cpu size={18} />
                  </div>
                  <div>
                    <h3 className="card-title">{trimmedName || 'New Local Runner'}</h3>
                    <p className="card-subtitle">{simulated ? 'Simulated tasks' : 'Local PC · Copilot CLI wrapped by Agency'}</p>
                  </div>
                </div>
                {checkResult?.ok ? (
                  <ConnectivityBadge connectivity="online" />
                ) : (
                  <span className="badge badge-neutral">
                    <Wifi size={11} aria-hidden="true" /> Pending verification
                  </span>
                )}
              </div>

              <div className="runner-spec-grid">
                <div className="runner-spec-cell">
                  <span className="roster-config-key">Connection</span>
                  <div className="roster-config-val">
                    {connectionMode === 'direct' ? 'Direct (API machine)' : trimmedBffUrl}
                  </div>
                </div>

                <div className="runner-spec-cell">
                  <span className="roster-config-key">CLI &amp; Protocol</span>
                  <div className="roster-config-val mono">
                    {trimmedLauncher || 'agency copilot'}
                  </div>
                  <div className="muted">
                    {executionProtocol === 'acp' ? 'ACP (--acp)' : 'JSONL'} · model:{' '}
                    {defaultModel}
                  </div>
                </div>

                <div className="runner-spec-cell">
                  <span className="roster-config-key">
                    <FolderOpen
                      size={10}
                      aria-hidden="true"
                      style={{ verticalAlign: '-1px', marginRight: 3 }}
                    />
                    Workspace (-C)
                  </span>
                  <div className="roster-config-val mono" style={{ wordBreak: 'break-all' }}>
                    {trimmedWorkDir || 'D:\\Workspace\\Code'}
                  </div>
                  <div className="muted">
                    {scopeOption === 'full_pc' ? '--allow-all-paths' : 'Dir only'}
                    {sandboxShell ? ' · --sandbox' : ''}
                  </div>
                </div>

                <div className="runner-spec-cell">
                  <span className="roster-config-key">
                    <Settings2
                      size={10}
                      aria-hidden="true"
                      style={{ verticalAlign: '-1px', marginRight: 3 }}
                    />
                    Policy &amp; Limits
                  </span>
                  <div className="roster-config-val">
                    Max {maxConcurrentRuns} · {runTimeoutMinutes}m
                  </div>
                  <div className="muted mono" style={{ fontSize: 11 }}>
                    {formatMcpPolicyShort(mcpPolicy, trimmedProfile)}
                    {disableAutoUpdate ? ' · no-auto-update' : ''}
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

              {!demo && checkResult?.hostMetadata && (
                <div className="desk-bubble" style={{ padding: '8px 10px' }}>
                  <div className="desk-bubble-label">
                    <span>Detected Host</span>
                    <span>Auth verified</span>
                  </div>
                  <div style={{ fontSize: 12 }}>
                    <strong>{checkResult.hostMetadata.hostname}</strong> · Agency{' '}
                    {checkResult.hostMetadata.agencyVersion} · Copilot{' '}
                    {checkResult.hostMetadata.copilotCliVersion}
                  </div>
                </div>
              )}

              <div className="chip-list">
                {capabilities.map((cap) => (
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

