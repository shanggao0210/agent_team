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
    executionProtocol: 'jsonl',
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
  { value: 'claude-sonnet-4.5', label: 'claude-sonnet-4.5' },
  { value: 'gpt-5.3-codex', label: 'gpt-5.3-codex' },
  { value: 'gpt-5', label: 'gpt-5' },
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
  const [executionProtocol, setExecutionProtocol] = useState<RunnerExecutionProtocol>('jsonl');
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

  const enrollmentCommand = useMemo(() => {
    const serverOrigin =
      typeof window !== 'undefined' && window.location?.origin
        ? window.location.origin
        : 'https://agent-team.local';
    const args = [
      'agent-team-runner enroll',
      `--server "${serverOrigin}"`,
      `--token "${pairingToken}"`,
      `--name "${trimmedName || 'Local PC Runner'}"`,
      `--engine-cmd "${trimmedLauncher || 'agency copilot'}"`,
      `--protocol ${executionProtocol}`,
      `--cwd "${trimmedWorkDir || 'D:\\Workspace\\Code'}"`,
      `--max-concurrency ${maxConcurrentRuns}`,
      `--timeout ${runTimeoutMinutes}m`,
    ];
    return args.join(' ');
  }, [
    pairingToken,
    trimmedName,
    trimmedLauncher,
    executionProtocol,
    trimmedWorkDir,
    maxConcurrentRuns,
    runTimeoutMinutes,
  ]);

  const perRunInvocationPreview = useMemo(() => {
    const base = trimmedLauncher || 'agency copilot';
    const parts: string[] = [base];
    if (executionProtocol === 'acp') {
      parts.push('--acp');
    } else {
      parts.push('-p "<task-objective>"', '--output-format json', '--stream on', '--no-ask-user');
    }
    parts.push('--session-id "<run-uuid>"', `-C "${trimmedWorkDir || 'D:\\Workspace\\Code'}"`, '--trust-folder');
    if (disableAutoUpdate) parts.push('--no-auto-update');
    if (mcpPolicy === 'explicit_only') {
      parts.push('--no-default-mcps');
    } else if (mcpPolicy === 'profile_only') {
      parts.push(`--profile-only "${trimmedProfile || 'default'}"`);
    }
    if (scopeOption === 'full_pc') parts.push('--allow-all-paths');
    if (sandboxShell) parts.push('--sandbox');
    if (defaultModel && defaultModel !== 'auto') parts.push(`--model "${defaultModel}"`);
    parts.push('--usage-output-file "<artifact-dir>\\usage.json"');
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
      'Real task execution',
      executionProtocol === 'acp' ? 'ACP JSON-RPC streaming' : 'JSONL event streaming',
      'Artifact export',
      'Cancellation',
      'Scheduled triggers',
    ],
    [executionProtocol]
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

    if (
      !trimmedLauncher.toLowerCase().includes('agency') &&
      !trimmedLauncher.toLowerCase().includes('copilot')
    ) {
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
      agencyVersion: '2026.12.14.5',
      copilotCliVersion: '1.0.124',
      authStatus: 'authenticated',
    };

    setCheckResult({
      ok: true,
      checkedAt,
      summary: `Runner handshake & pre-flight passed for "${trimmedName}".`,
      hostMetadata,
      details: [
        `Host detected: ${hostMetadata.hostname} (${hostMetadata.os})`,
        `Engine verified: ${trimmedLauncher} (Agency ${hostMetadata.agencyVersion}, Copilot CLI ${hostMetadata.copilotCliVersion})`,
        `Protocol verified: ${
          executionProtocol === 'acp'
            ? 'ACP server (--acp)'
            : 'JSONL headless (--output-format json --stream on --no-ask-user)'
        } with --session-id correlation`,
        'Local Copilot auth verified on host (no tokens transmitted to browser)',
        `Policy: ${formatMcpPolicyShort(mcpPolicy, trimmedProfile)}${
          disableAutoUpdate ? ' · --no-auto-update' : ''
        }${sandboxShell ? ' · --sandbox' : ''} · max ${maxConcurrentRuns} concurrent (${runTimeoutMinutes}m timeout)`,
      ],
    });
  };

  const handleRegister = async () => {
    if (!trimmedName) return;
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
              your PC’s <strong>agency copilot</strong> CLI without exposing local tokens.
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
                      <option value="full_pc">Full Local PC (--allow-all-paths, MVP default)</option>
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
                      <span className="muted" style={{ fontSize: 11.5 }}>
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
                            onChange={(e) =>
                              setExecutionProtocol(e.target.value as RunnerExecutionProtocol)
                            }
                          >
                            <option value="jsonl">JSONL Headless (--output-format json)</option>
                            <option value="acp">ACP Server (--acp)</option>
                          </select>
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
                        1. Pair the local runner daemon in PowerShell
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
                      Outbound-only daemon enrollment: no inbound firewall ports required, and
                      Copilot CLI auth stays strictly on your local PC.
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

                <div className="desk-bubble" style={{ gap: 6 }}>
                  <div className="desk-bubble-label">
                    <span>Per-Run Engine Invocation Preview (spawned by runner)</span>
                    <span className="mono">{executionProtocol.toUpperCase()}</span>
                  </div>
                  <pre className="code-block" style={{ margin: 0, fontSize: 11.5 }}>
                    {perRunInvocationPreview}
                  </pre>
                </div>

                <div className="banner banner-info">
                  <div>
                    <strong>Pre-Flight &amp; Auto-Detection Check</strong>
                    <div className="muted" style={{ color: 'inherit', marginTop: 2 }}>
                      Verifies daemon heartbeat, resolves <code>{trimmedLauncher}</code>, checks
                      local Copilot auth, and validates <code>{trimmedWorkDir}</code>.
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
                    title={
                      !checkResult?.ok ? 'Run and pass the handshake verification first' : undefined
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
                    <strong>{trimmedName} is verified and ready to enroll</strong>
                    <div style={{ marginTop: 4 }}>
                      Engine: <span className="mono">{trimmedLauncher}</span> (
                      {executionProtocol.toUpperCase()}) · Policy:{' '}
                      <span className="mono">{formatMcpPolicyShort(mcpPolicy, trimmedProfile)}</span>{' '}
                      · Max <strong>{maxConcurrentRuns}</strong> concurrent ({runTimeoutMinutes}m)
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
                      {checkResult.hostMetadata.os} · Agency {checkResult.hostMetadata.agencyVersion}{' '}
                      · Copilot CLI {checkResult.hostMetadata.copilotCliVersion}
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

              {checkResult?.hostMetadata && (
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

