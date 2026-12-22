import React, {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
} from 'react';
import { createApiClient } from '../api/client';
import { hosted } from '../api/hostedAccess';
import type {
  DeleteRuntimeApiResult,
  ProviderStatusDto,
  RuntimeHealthApiResult,
  VerifyLocalRunnerApiResult,
} from '../api/client';
import {
  INITIAL_AGENTS,
  INITIAL_AUDIT_EVENTS,
  INITIAL_RUNS,
  INITIAL_RUNTIMES,
  INITIAL_SCHEDULES,
  INITIAL_TASKS,
  RUNTIME_TYPE_LABELS,
  getInitials,
} from '../data/seed';
import type {
  AgencyMcpPolicy,
  AgentDefinition,
  AgentLifecycle,
  AppMode,
  AuditEvent,
  AvatarStyle,
  CoachingNote,
  NavScreen,
  RunEvent,
  RunRecord,
  RunnerConnectionMode,
  RunnerExecutionProtocol,
  RunnerHostMetadata,
  RuntimeConnectivity,
  RuntimeInstance,
  RuntimeType,
  ScheduleFrequency,
  ScheduleRecord,
  TaskPriority,
  TaskRecord,
  WorkCenterTab,
} from '../types/domain';
import { isActiveRunState } from '../utils/performance';

const SIMULATE_STORAGE_KEY = 'agent-team-simulate-state-v1';
const APP_MODE_KEY = 'agent-team-app-mode';
const LAST_ENV_MODE_KEY = 'agent-team-last-env-mode';
const REMOTE_API_URL_KEY = 'agent-team-remote-api-url';
const THEME_KEY = 'agent-team-mvp-theme';

interface PersistedState {
  agents: AgentDefinition[];
  runtimes: RuntimeInstance[];
  tasks: TaskRecord[];
  runs: RunRecord[];
  schedules: ScheduleRecord[];
  auditEvents: AuditEvent[];
}

const EMPTY_STATE: PersistedState = {
  agents: [],
  runtimes: [],
  tasks: [],
  runs: [],
  schedules: [],
  auditEvents: [],
};

export interface CreateAgentInput {
  name: string;
  role: string;
  tagline?: string;
  instructions: string;
  allowedTools: string[];
  runtimeType: RuntimeType;
  defaultRuntimeId: string;
  accentColor: string;
  avatarStyle?: AvatarStyle;
  lifecycle: 'draft' | 'active';
}

export interface UpdateAgentInput {
  name: string;
  role: string;
  instructions: string;
  allowedTools: string[];
  defaultRuntimeId: string;
  summary: string;
}

export interface CreateTaskInput {
  workspace?: string;
  repositories?: string[];
  objective: string;
  inputs: string;
  agentId: string;
  runtimeId: string;
  priority: TaskPriority;
  scheduleId?: string;
}

export interface CreateScheduleInput {
  workspace?: string;
  repositories?: string[];
  name: string;
  objective: string;
  inputs: string;
  agentId: string;
  runtimeId: string;
  priority: TaskPriority;
  frequency: ScheduleFrequency;
  runAt: string;
  timezone: string;
}

export interface TestAgentResult {
  ok: boolean;
  checkedAt: string;
  runtimeName: string;
  summary: string;
  details: string[];
}

export interface VerifyLocalRunnerInput {
  name: string;
  launcherCommand: string;
  executionProtocol: RunnerExecutionProtocol;
  defaultWorkingDir: string;
  mcpPolicy: AgencyMcpPolicy;
  agencyProfile?: string;
  disableAutoUpdate: boolean;
  sandboxShell: boolean;
  maxConcurrentRuns: number;
  runTimeoutMinutes: number;
}

export type RegisterLocalRunnerInput = { name: string; hostedSimulation: true } | {
  name: string;
  connectionMode: RunnerConnectionMode;
  localBffUrl?: string;
  launcherCommand: string;
  executionProtocol: RunnerExecutionProtocol;
  defaultWorkingDir: string;
  artifactDir: string;
  filesystemScope: string;
  defaultModel: string;
  mcpPolicy: AgencyMcpPolicy;
  agencyProfile?: string;
  disableAutoUpdate: boolean;
  sandboxShell: boolean;
  maxConcurrentRuns: number;
  runTimeoutMinutes: number;
  labels: string[];
  hostMetadata?: RunnerHostMetadata;
}

export interface NavigateOptions {
  runId?: string;
  workTab?: WorkCenterTab;
}

interface AppContextValue {
  agents: AgentDefinition[];
  runtimes: RuntimeInstance[];
  tasks: TaskRecord[];
  runs: RunRecord[];
  schedules: ScheduleRecord[];
  auditEvents: AuditEvent[];
  activeScreen: NavScreen;
  activeWorkTab: WorkCenterTab;
  selectedRunId: string | null;
  isOnboardWizardOpen: boolean;
  appMode: AppMode;
  setAppMode: (mode: AppMode) => void;
  remoteApiUrl: string;
  setRemoteApiUrl: (url: string) => void;
  backendConnected: boolean;
  connectionError: string | null;
  providerMismatch: string | null;
  providerStatus: ProviderStatusDto | null;
  isHostedBackend: boolean;
  runnerApi: Pick<ReturnType<typeof createApiClient>, 'inviteDevice' | 'manageDevice' | 'reviewRepository' | 'decideApproval' | 'baseUrl'>;
  refreshFromBackend: () => Promise<void>;
  runtimeTypeLabels: Record<RuntimeType, string>;
  retryConnection: () => void;
  getArtifactDownloadUrl: (runId: string, artifactId: string) => string;
  theme: 'light' | 'dark';
  navigate: (screen: NavScreen, options?: NavigateOptions) => void;
  setActiveWorkTab: (tab: WorkCenterTab) => void;
  setSelectedRunId: (runId: string | null) => void;
  openRunInWorkCenter: (runId: string) => void;
  openOnboardWizard: () => void;
  closeOnboardWizard: () => void;
  toggleTheme: () => void;
  createAgent: (input: CreateAgentInput) => Promise<AgentDefinition>;
  updateAgent: (agentId: string, input: UpdateAgentInput) => Promise<void>;
  rollbackAgentVersion: (agentId: string, targetVersion: number) => Promise<void>;
  duplicateAgent: (agentId: string) => Promise<AgentDefinition | null>;
  setAgentLifecycle: (agentId: string, lifecycle: AgentLifecycle) => Promise<void>;
  testAgentConfig: (
    runtimeId: string,
    allowedTools: string[],
    agentName: string
  ) => Promise<TestAgentResult>;
  startTask: (
    input: CreateTaskInput
  ) => Promise<{ ok: true; run: RunRecord } | { ok: false; error: string }>;
  cancelRun: (runId: string) => Promise<{ ok: boolean; message: string }>;
  retryRun: (
    runId: string
  ) => Promise<{ ok: true; run: RunRecord } | { ok: false; error: string }>;
  createSchedule: (input: CreateScheduleInput) => Promise<ScheduleRecord>;
  toggleScheduleEnabled: (scheduleId: string) => Promise<void>;
  deleteSchedule: (scheduleId: string) => Promise<void>;
  triggerScheduleNow: (
    scheduleId: string
  ) => Promise<{ ok: true; run: RunRecord } | { ok: false; error: string }>;
  setRuntimeConnectivity: (
    runtimeId: string,
    connectivity: RuntimeConnectivity
  ) => Promise<void>;
  verifyLocalRunner: (input: VerifyLocalRunnerInput) => Promise<VerifyLocalRunnerApiResult>;
  registerLocalRunner: (input: RegisterLocalRunnerInput) => Promise<RuntimeInstance>;
  checkRuntimeHealth: (runtimeId: string) => Promise<RuntimeHealthApiResult | null>;
  deleteRuntime: (runtimeId: string) => Promise<DeleteRuntimeApiResult>;
  rateRun: (runId: string, rating: number) => Promise<void>;
  addCoachingNote: (
    agentId: string,
    category: CoachingNote['category'],
    text: string
  ) => Promise<void>;
  resetDemoData: () => Promise<void>;
}

const AppContext = createContext<AppContextValue | null>(null);

function uid(prefix: string): string {
  return `${prefix}-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`;
}

function computeNextOccurrence(frequency: ScheduleFrequency, runAt: string): string {
  const now = new Date();
  if (frequency === 'once') {
    const parsed = new Date(runAt);
    return Number.isNaN(parsed.getTime())
      ? new Date(now.getTime() + 3_600_000).toISOString()
      : parsed.toISOString();
  }
  if (frequency === 'hourly') {
    return new Date(now.getTime() + 3_600_000).toISOString();
  }
  const [hhStr, mmStr] = runAt.split(':');
  const hh = Number(hhStr) || 9;
  const mm = Number(mmStr) || 0;
  const next = new Date(now);
  next.setHours(hh, mm, 0, 0);
  if (next <= now) {
    next.setDate(next.getDate() + (frequency === 'weekly' ? 7 : 1));
  }
  return next.toISOString();
}

function parseAppMode(raw?: string | null): AppMode | null {
  const v = raw?.trim().toLowerCase();
  if (v === 'simulate' || v === 'local' || v === 'remote') return v;
  return null;
}

function loadInitialAppMode(): AppMode {
  if (hosted) return 'remote';
  const envMode = parseAppMode(import.meta.env.VITE_APP_MODE);
  try {
    const lastEnvMode = parseAppMode(localStorage.getItem(LAST_ENV_MODE_KEY));
    if (envMode && envMode !== lastEnvMode) {
      localStorage.setItem(LAST_ENV_MODE_KEY, envMode);
      localStorage.setItem(APP_MODE_KEY, envMode);
      return envMode;
    }
    const stored = parseAppMode(localStorage.getItem(APP_MODE_KEY));
    if (stored) return stored;
  } catch {
    // ignore
  }
  return envMode ?? 'simulate';
}

function loadInitialRemoteUrl(): string {
  const envUrl = (import.meta.env.VITE_REMOTE_API_BASE_URL as string | undefined)?.trim();
  if (hosted) return envUrl || '';
  try {
    const stored = localStorage.getItem(REMOTE_API_URL_KEY)?.trim();
    if (stored) return stored;
  } catch {
    // ignore
  }
  return envUrl || '';
}

function createSimulateSeed(): PersistedState {
  return {
    agents: INITIAL_AGENTS,
    runtimes: INITIAL_RUNTIMES,
    tasks: INITIAL_TASKS,
    runs: INITIAL_RUNS,
    schedules: INITIAL_SCHEDULES,
    auditEvents: INITIAL_AUDIT_EVENTS,
  };
}

function loadSimulateState(): PersistedState {
  try {
    const raw = localStorage.getItem(SIMULATE_STORAGE_KEY);
    if (raw) {
      const parsed = JSON.parse(raw) as PersistedState;
      if (Array.isArray(parsed.agents) && Array.isArray(parsed.runtimes)) {
        return parsed;
      }
    }
  } catch {
    // fall back to demo seed
  }
  return createSimulateSeed();
}

function loadInitialTheme(): 'light' | 'dark' {
  try {
    const stored = localStorage.getItem(THEME_KEY);
    if (stored === 'light' || stored === 'dark') return stored;
  } catch {
    // ignore
  }
  if (typeof window !== 'undefined' && window.matchMedia?.('(prefers-color-scheme: dark)').matches) {
    return 'dark';
  }
  return 'light';
}

export const AppProvider: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const [appMode, setAppModeState] = useState<AppMode>(loadInitialAppMode);
  const [remoteApiUrl, setRemoteApiUrlState] = useState<string>(loadInitialRemoteUrl);
  const [connectNonce, setConnectNonce] = useState(0);

  const [state, setState] = useState<PersistedState>(() =>
    loadInitialAppMode() === 'simulate' ? loadSimulateState() : EMPTY_STATE
  );
  const [activeScreen, setActiveScreen] = useState<NavScreen>('team');
  const [activeWorkTab, setActiveWorkTab] = useState<WorkCenterTab>('current');
  const [selectedRunId, setSelectedRunId] = useState<string | null>(() => {
    if (loadInitialAppMode() !== 'simulate') return null;
    const initialRuns = loadSimulateState().runs;
    const firstHistorical = initialRuns.find((r) => !isActiveRunState(r.state));
    return firstHistorical?.id ?? initialRuns[0]?.id ?? null;
  });
  const [isOnboardWizardOpen, setIsOnboardWizardOpen] = useState(false);
  const [backendConnected, setBackendConnected] = useState(false);
  const [connectionError, setConnectionError] = useState<string | null>(null);
  const [providerMismatch, setProviderMismatch] = useState<string | null>(null);
  const [providerStatus, setProviderStatus] = useState<ProviderStatusDto | null>(null);
  const isHostedBackend =
    appMode === 'remote' && (providerStatus ? providerStatus.runnerExecutionMode === 'HostedSimulation' : hosted);
  const [theme, setTheme] = useState<'light' | 'dark'>(loadInitialTheme);

  const timersRef = useRef<Map<string, number[]>>(new Map());
  const cancelledRunsRef = useRef<Set<string>>(new Set());
  const refreshTimerRef = useRef<number | null>(null);

  const activeClient = useMemo(() => {
    if (appMode === 'remote' && remoteApiUrl.trim()) {
      return createApiClient(remoteApiUrl);
    }
    return createApiClient('/api');
  }, [appMode, remoteApiUrl]);

  const setAppMode = useCallback((nextMode: AppMode) => {
    try {
      localStorage.setItem(APP_MODE_KEY, nextMode);
    } catch {
      // ignore
    }
    setAppModeState(nextMode);
    if (nextMode === 'simulate') {
      const sim = loadSimulateState();
      setState(sim);
      setBackendConnected(false);
      setProviderStatus(null);
      setConnectionError(null);
      setProviderMismatch(null);
      const firstHistorical = sim.runs.find((r) => !isActiveRunState(r.state));
      setSelectedRunId(firstHistorical?.id ?? sim.runs[0]?.id ?? null);
    } else {
      setState(EMPTY_STATE);
      setSelectedRunId(null);
      setBackendConnected(false);
      setProviderStatus(null);
      setConnectionError(null);
      setProviderMismatch(null);
    }
  }, []);

  const setRemoteApiUrl = useCallback((url: string) => {
    const trimmed = url.trim();
    try {
      if (trimmed) {
        localStorage.setItem(REMOTE_API_URL_KEY, trimmed);
      } else {
        localStorage.removeItem(REMOTE_API_URL_KEY);
      }
    } catch {
      // ignore
    }
    setRemoteApiUrlState(trimmed);
    setConnectNonce((n) => n + 1);
  }, []);

  const retryConnection = useCallback(() => {
    setConnectNonce((n) => n + 1);
  }, []);

  const refreshFromBackend = useCallback(async () => {
    const snapshot = await activeClient.getState();
    setState(snapshot);
    setSelectedRunId((prev) => {
      if (prev && snapshot.runs.some((r) => r.id === prev)) return prev;
      const firstHistorical = snapshot.runs.find((r) => !isActiveRunState(r.state));
      return firstHistorical?.id ?? snapshot.runs[0]?.id ?? null;
    });
  }, [activeClient]);

  // Backend connection & SSE synchronization for Local and Remote modes
  useEffect(() => {
    if (appMode === 'simulate') return;

    let active = true;
    let eventSource: ReturnType<typeof activeClient.openEventStream> | null = null;

    const connect = async () => {
      try {
        const [providers, snapshot] = await Promise.all([
          activeClient.getProviders(),
          activeClient.getState(),
        ]);
        if (!active) return;

        const isAzureBackend =
          providers.defaultMode.toLowerCase() === 'azure' ||
          providers.database.toLowerCase().includes('azure');

        if (appMode === 'local' && isAzureBackend) {
          setProviderStatus(providers);
          setProviderMismatch(
            `Connected backend is running in Azure/Remote mode (${providers.database}). Restart backend in Local mode or switch the UI to Remote.`
          );
          setState(EMPTY_STATE);
          setBackendConnected(false);
          return;
        }
        if (appMode === 'remote' && !isAzureBackend) {
          setProviderStatus(providers);
          setProviderMismatch(
            `Connected backend is running in Local mode (${providers.database}). Point Remote mode to your Azure backend URL or start the backend with Resources__Mode=Azure.`
          );
          setState(EMPTY_STATE);
          setBackendConnected(false);
          return;
        }

        setProviderMismatch(null);

        setProviderStatus(providers);
        setState(snapshot);
        setBackendConnected(true);
        setConnectionError(null);
        setSelectedRunId((prev) => {
          if (prev && snapshot.runs.some((r) => r.id === prev)) return prev;
          const firstHistorical = snapshot.runs.find((r) => !isActiveRunState(r.state));
          return firstHistorical?.id ?? snapshot.runs[0]?.id ?? null;
        });

        eventSource = activeClient.openEventStream();
        const scheduleRefresh = () => {
          if (refreshTimerRef.current !== null) return;
          refreshTimerRef.current = window.setTimeout(() => {
            refreshTimerRef.current = null;
            void refreshFromBackend().catch(() => {
              // ignore transient refresh failure
            });
          }, 120);
        };
        eventSource.addEventListener('state_changed', scheduleRefresh);
        eventSource.addEventListener('run_updated', scheduleRefresh);
      } catch (err) {
        if (!active) return;
        setBackendConnected(false);
        setProviderStatus(null);
        const targetLabel =
          appMode === 'remote'
            ? remoteApiUrl.trim() || '/api (Azure backend)'
            : '/api (Local backend on http://localhost:5080)';
        setConnectionError(
          `Could not reach ${targetLabel}. ${
            err instanceof Error ? err.message : 'Ensure the backend is running.'
          }`
        );
      }
    };

    void connect();

    return () => {
      active = false;
      if (refreshTimerRef.current !== null) {
        window.clearTimeout(refreshTimerRef.current);
      }
      eventSource?.close();
    };
  }, [appMode, activeClient, remoteApiUrl, connectNonce, refreshFromBackend]);

  useEffect(() => {
    document.documentElement.setAttribute('data-theme', theme);
    try {
      localStorage.setItem(THEME_KEY, theme);
    } catch {
      // ignore
    }
  }, [theme]);

  // Persist browser cache ONLY in Simulate mode
  useEffect(() => {
    if (appMode !== 'simulate') return;
    try {
      localStorage.setItem(SIMULATE_STORAGE_KEY, JSON.stringify(state));
    } catch {
      // ignore
    }
  }, [state, appMode]);

  useEffect(() => {
    const timers = timersRef.current;
    return () => {
      timers.forEach((ids) => ids.forEach((id) => window.clearTimeout(id)));
      timers.clear();
    };
  }, []);

  const appendAudit = (
    prev: PersistedState,
    action: string,
    targetType: AuditEvent['targetType'],
    targetId: string,
    details: string
  ): AuditEvent[] => [
    {
      id: uid('aud'),
      timestamp: new Date().toISOString(),
      actor: 'local-user',
      action,
      targetType,
      targetId,
      details,
    },
    ...prev.auditEvents,
  ];

  const navigate = (screen: NavScreen, options?: NavigateOptions) => {
    if (options?.runId) setSelectedRunId(options.runId);
    if (options?.workTab) setActiveWorkTab(options.workTab);
    setActiveScreen(screen);
  };

  const openRunInWorkCenter = (runId: string) => {
    const target = state.runs.find((r) => r.id === runId);
    const targetTab: WorkCenterTab =
      target && isActiveRunState(target.state) ? 'current' : 'historical';
    setSelectedRunId(runId);
    setActiveWorkTab(targetTab);
    setActiveScreen('work');
  };

  const openOnboardWizard = () => setIsOnboardWizardOpen(true);
  const closeOnboardWizard = () => setIsOnboardWizardOpen(false);
  const toggleTheme = () => setTheme((t) => (t === 'light' ? 'dark' : 'light'));

  const getArtifactDownloadUrl = useCallback(
    (runId: string, artifactId: string) => activeClient.getArtifactDownloadUrl(runId, artifactId),
    [activeClient]
  );

  // ---------- Mutations ----------

  const createAgent = async (input: CreateAgentInput): Promise<AgentDefinition> => {
    if (appMode !== 'simulate') {
      const created = await activeClient.createAgent(input);
      await refreshFromBackend();
      return created;
    }

    const nowIso = new Date().toISOString();
    const id = uid('agent');
    const newAgent: AgentDefinition = {
      id,
      name: input.name.trim(),
      avatarInitials: getInitials(input.name),
      avatarStyle: input.avatarStyle ?? 'analyst',
      accentColor: input.accentColor,
      role: input.role.trim(),
      tagline: input.tagline?.trim(),
      instructions: input.instructions.trim(),
      allowedTools: [...input.allowedTools],
      runtimeType: input.runtimeType,
      defaultRuntimeId: input.defaultRuntimeId,
      lifecycle: input.lifecycle,
      executionState: 'idle',
      currentVersion: 1,
      versions: [
        {
          version: 1,
          createdAt: nowIso,
          summary:
            input.lifecycle === 'active'
              ? 'Created and activated via Agent Roster wizard'
              : 'Saved as draft via Agent Roster wizard',
          name: input.name.trim(),
          role: input.role.trim(),
          instructions: input.instructions.trim(),
          allowedTools: [...input.allowedTools],
          runtimeType: input.runtimeType,
          defaultRuntimeId: input.defaultRuntimeId,
        },
      ],
      createdAt: nowIso,
      updatedAt: nowIso,
    };

    setState((prev) => ({
      ...prev,
      agents: [newAgent, ...prev.agents],
      auditEvents: appendAudit(
        prev,
        input.lifecycle === 'active' ? 'agent.activated' : 'agent.draft_saved',
        'agent',
        id,
        `${newAgent.name} v1 (${input.lifecycle}) pinned to ${input.runtimeType}`
      ),
    }));
    return newAgent;
  };

  const updateAgent = async (agentId: string, input: UpdateAgentInput): Promise<void> => {
    if (appMode !== 'simulate') {
      await activeClient.updateAgent(agentId, input);
      await refreshFromBackend();
      return;
    }

    const nowIso = new Date().toISOString();
    setState((prev) => ({
      ...prev,
      agents: prev.agents.map((a) => {
        if (a.id !== agentId) return a;
        const nextVersion = a.currentVersion + 1;
        return {
          ...a,
          name: input.name.trim(),
          avatarInitials: getInitials(input.name),
          role: input.role.trim(),
          instructions: input.instructions.trim(),
          allowedTools: [...input.allowedTools],
          defaultRuntimeId: input.defaultRuntimeId,
          currentVersion: nextVersion,
          updatedAt: nowIso,
          versions: [
            {
              version: nextVersion,
              createdAt: nowIso,
              summary: input.summary.trim() || `Updated configuration (v${nextVersion})`,
              name: input.name.trim(),
              role: input.role.trim(),
              instructions: input.instructions.trim(),
              allowedTools: [...input.allowedTools],
              runtimeType: a.runtimeType,
              defaultRuntimeId: input.defaultRuntimeId,
            },
            ...a.versions,
          ],
        };
      }),
      auditEvents: appendAudit(prev, 'agent.updated', 'agent', agentId, `Saved new version for ${input.name}`),
    }));
  };

  const rollbackAgentVersion = async (agentId: string, targetVersion: number): Promise<void> => {
    if (appMode !== 'simulate') {
      await activeClient.rollbackAgentVersion(agentId, targetVersion);
      await refreshFromBackend();
      return;
    }

    const nowIso = new Date().toISOString();
    setState((prev) => ({
      ...prev,
      agents: prev.agents.map((a) => {
        if (a.id !== agentId) return a;
        const found = a.versions.find((v) => v.version === targetVersion);
        if (!found) return a;
        const nextVersion = a.currentVersion + 1;
        return {
          ...a,
          name: found.name,
          avatarInitials: getInitials(found.name),
          role: found.role,
          instructions: found.instructions,
          allowedTools: [...found.allowedTools],
          defaultRuntimeId: found.defaultRuntimeId ?? a.defaultRuntimeId,
          currentVersion: nextVersion,
          updatedAt: nowIso,
          versions: [
            { ...found, version: nextVersion, createdAt: nowIso, summary: `Rolled back to v${targetVersion}` },
            ...a.versions,
          ],
        };
      }),
      auditEvents: appendAudit(prev, 'agent.rollback', 'agent', agentId, `Rolled back agent to v${targetVersion}`),
    }));
  };

  const duplicateAgent = async (agentId: string): Promise<AgentDefinition | null> => {
    if (appMode !== 'simulate') {
      const cloned = await activeClient.duplicateAgent(agentId);
      await refreshFromBackend();
      return cloned;
    }

    const source = state.agents.find((a) => a.id === agentId);
    if (!source) return null;
    return createAgent({
      name: `${source.name} (Copy)`,
      role: source.role,
      tagline: source.tagline,
      instructions: source.instructions,
      allowedTools: source.allowedTools,
      runtimeType: source.runtimeType,
      defaultRuntimeId: source.defaultRuntimeId,
      accentColor: source.accentColor,
      avatarStyle: source.avatarStyle,
      lifecycle: 'draft',
    });
  };

  const setAgentLifecycle = async (agentId: string, lifecycle: AgentLifecycle): Promise<void> => {
    if (appMode !== 'simulate') {
      await activeClient.setAgentLifecycle(agentId, lifecycle);
      await refreshFromBackend();
      return;
    }

    const nowIso = new Date().toISOString();
    setState((prev) => ({
      ...prev,
      agents: prev.agents.map((a) => (a.id === agentId ? { ...a, lifecycle, updatedAt: nowIso } : a)),
      auditEvents: appendAudit(prev, `agent.lifecycle.${lifecycle}`, 'agent', agentId, `Changed lifecycle to ${lifecycle}`),
    }));
  };

  const testAgentConfig = async (
    runtimeId: string,
    allowedTools: string[],
    agentName: string
  ): Promise<TestAgentResult> => {
    if (appMode !== 'simulate') {
      return activeClient.testAgentConfig(runtimeId, allowedTools, agentName);
    }

    const checkedAt = new Date().toISOString();
    const runtime = state.runtimes.find((r) => r.id === runtimeId);
    if (!runtime) {
      return {
        ok: false,
        checkedAt,
        runtimeName: 'Unknown runtime',
        summary: 'Selected runtime instance was not found.',
        details: ['Select a registered Local PC runner before testing.'],
      };
    }
    if (!runtime.isMvpSupported || runtime.connectivity !== 'online') {
      return {
        ok: false,
        checkedAt,
        runtimeName: runtime.name,
        summary: `Runner "${runtime.name}" is ${runtime.connectivity}.`,
        details: ['Reconnect the Local PC runner in Execution Environments and retry.'],
      };
    }
    return {
      ok: true,
      checkedAt,
      runtimeName: runtime.name,
      summary: `Dry-run passed for "${agentName || 'Draft Agent'}" on ${runtime.name}.`,
      details: [
        `Engine verified: ${runtime.engine}`,
        `Explicit tool allowlist (${allowedTools.length}): ${allowedTools.join(', ') || 'none'}`,
      ],
    };
  };

  const scheduleSimulateRunExecution = (
    runId: string,
    taskId: string,
    agent: AgentDefinition,
    runtime: RuntimeInstance,
    objective: string,
    inputs: string
  ) => {
    const clearRunTimers = () => {
      const existing = timersRef.current.get(runId);
      if (existing) {
        existing.forEach((id) => window.clearTimeout(id));
        timersRef.current.delete(runId);
      }
    };

    const appendStep = (
      event: Omit<RunEvent, 'id' | 'runId' | 'sequence' | 'timestamp'>,
      logLine: string,
      nextRunState?: RunRecord['state'],
      extraRunPatch?: Partial<RunRecord>,
      nextAgentExecState?: AgentDefinition['executionState']
    ) => {
      if (cancelledRunsRef.current.has(runId)) return;
      const ts = new Date().toISOString();
      setState((prev) => {
        const targetRun = prev.runs.find((r) => r.id === runId);
        if (!targetRun || targetRun.state === 'cancelled' || targetRun.state === 'cancelling') return prev;
        const newEvent: RunEvent = {
          id: uid('evt'),
          runId,
          sequence: targetRun.events.length + 1,
          timestamp: ts,
          ...event,
        };
        return {
          ...prev,
          runs: prev.runs.map((r) =>
            r.id === runId
              ? {
                  ...r,
                  ...extraRunPatch,
                  state: nextRunState ?? r.state,
                  events: [...r.events, newEvent],
                  logs: [...r.logs, `[${ts}] ${logLine}`],
                }
              : r
          ),
          agents: prev.agents.map((a) =>
            a.id === agent.id
              ? {
                  ...a,
                  executionState: nextAgentExecState ?? a.executionState,
                  currentTaskId:
                    nextAgentExecState === 'idle' || nextAgentExecState === 'failed' ? undefined : taskId,
                  lastRunId: runId,
                  lastActivityAt: ts,
                }
              : a
          ),
        };
      });
    };

    const t1 = window.setTimeout(() => {
      appendStep(
        {
          type: 'started',
          actor: runtime.id,
          summary: `Agency launched Copilot CLI for ${agent.name} v${agent.currentVersion}`,
          rawPayload: { engine: runtime.engine },
        },
        `[${runtime.id}] Agency started Copilot CLI session`,
        'running',
        undefined,
        'running'
      );
    }, 900);

    const t2 = window.setTimeout(() => {
      const ts = new Date().toISOString();
      const reportBody = `# Run Report — ${taskId}\n\n**Objective:** ${objective}\n**Inputs:** ${inputs || 'None'}\n`;
      const artifactId = uid('art');
      const artifactName = `${taskId}-report.md`;
      appendStep(
        {
          type: 'completed',
          actor: runtime.id,
          summary: 'Run reached terminal state: completed',
          rawPayload: { exitCode: 0 },
        },
        `[${runtime.id}] Run ${runId} completed cleanly`,
        'completed',
        {
          endedAt: ts,
          output: `Completed "${objective}" on ${runtime.name}.`,
          artifacts: [
            {
              id: artifactId,
              runId,
              name: artifactName,
              mimeType: 'text/markdown',
              sizeBytes: reportBody.length,
              createdAt: ts,
              content: reportBody,
            },
          ],
        },
        'idle'
      );
      clearRunTimers();
    }, 3200);

    timersRef.current.set(runId, [t1, t2]);
  };

  const startTask = async (
    input: CreateTaskInput
  ): Promise<{ ok: true; run: RunRecord } | { ok: false; error: string }> => {
    if (appMode !== 'simulate') {
      const res = await activeClient.startTask(input);
      if (!res.ok || !res.run) {
        return { ok: false, error: res.error ?? 'Failed to start task.' };
      }
      setSelectedRunId(res.run.id);
      await refreshFromBackend();
      return { ok: true, run: res.run };
    }

    const agent = state.agents.find((a) => a.id === input.agentId);
    if (!agent) return { ok: false, error: 'Selected agent was not found.' };
    if (agent.lifecycle !== 'active') {
      return { ok: false, error: `Agent "${agent.name}" is "${agent.lifecycle}". Activate it first.` };
    }
    const runtime = state.runtimes.find((r) => r.id === input.runtimeId);
    if (!runtime) return { ok: false, error: 'Selected runtime instance was not found.' };
    if (runtime.type !== agent.runtimeType) {
      return {
        ok: false,
        error: `Runtime-type pinning violation: "${agent.name}" is pinned to "${agent.runtimeType}".`,
      };
    }
    if (runtime.connectivity !== 'online') {
      return {
        ok: false,
        error: `Runner "${runtime.name}" is ${runtime.connectivity}. Will not auto-fallback to another runtime type.`,
      };
    }

    const ts = new Date().toISOString();
    const taskId = uid('task');
    const runId = uid('run');
    const newTask: TaskRecord = {
      id: taskId,
      objective: input.objective.trim(),
      inputs: input.inputs.trim(),
      agentId: agent.id,
      runtimeId: runtime.id,
      runtimeType: runtime.type,
      priority: input.priority,
      scheduleId: input.scheduleId,
      latestRunId: runId,
      createdAt: ts,
    };
    const newRun: RunRecord = {
      id: runId,
      taskId,
      agentId: agent.id,
      agentVersion: agent.currentVersion,
      runtimeId: runtime.id,
      runtimeType: runtime.type,
      state: 'queued',
      startedAt: ts,
      logs: [`[${ts}] [orchestrator] Task ${taskId} queued on ${runtime.name}`],
      events: [
        {
          id: uid('evt'),
          runId,
          sequence: 1,
          timestamp: ts,
          type: 'queued',
          actor: 'orchestrator',
          summary: `Task queued for ${runtime.name}`,
          rawPayload: { taskId, runtimeId: runtime.id },
        },
      ],
      artifacts: [],
    };

    setState((prev) => ({
      ...prev,
      tasks: [newTask, ...prev.tasks],
      runs: [newRun, ...prev.runs],
      agents: prev.agents.map((a) =>
        a.id === agent.id
          ? { ...a, executionState: 'running', currentTaskId: taskId, lastRunId: runId, lastActivityAt: ts }
          : a
      ),
      auditEvents: appendAudit(prev, 'task.started', 'run', runId, `Assigned "${newTask.objective}"`),
    }));

    setSelectedRunId(runId);
    scheduleSimulateRunExecution(runId, taskId, agent, runtime, newTask.objective, newTask.inputs);
    return { ok: true, run: newRun };
  };

  const cancelRun = async (runId: string): Promise<{ ok: boolean; message: string }> => {
    if (appMode !== 'simulate') {
      const res = await activeClient.cancelRun(runId);
      await refreshFromBackend();
      return res;
    }

    const run = state.runs.find((r) => r.id === runId);
    if (!run) return { ok: false, message: 'Run not found.' };
    cancelledRunsRef.current.add(runId);
    timersRef.current.get(runId)?.forEach((id) => window.clearTimeout(id));
    timersRef.current.delete(runId);

    const ackTs = new Date().toISOString();
    setState((prev) => ({
      ...prev,
      runs: prev.runs.map((r) =>
        r.id === runId ? { ...r, state: 'cancelled', endedAt: ackTs } : r
      ),
      agents: prev.agents.map((a) =>
        a.id === run.agentId ? { ...a, executionState: 'idle', currentTaskId: undefined } : a
      ),
    }));
    return { ok: true, message: 'Runner confirmed cancellation.' };
  };

  const retryRun = async (
    runId: string
  ): Promise<{ ok: true; run: RunRecord } | { ok: false; error: string }> => {
    if (appMode !== 'simulate') {
      const res = await activeClient.retryRun(runId);
      if (!res.ok || !res.run) {
        return { ok: false, error: res.error ?? 'Failed to retry run.' };
      }
      setSelectedRunId(res.run.id);
      await refreshFromBackend();
      return { ok: true, run: res.run };
    }

    const run = state.runs.find((r) => r.id === runId);
    const task = run ? state.tasks.find((t) => t.id === run.taskId) : undefined;
    if (!task) return { ok: false, error: 'Original task not found.' };
    return startTask({
      objective: task.objective,
      inputs: task.inputs,
      agentId: task.agentId,
      runtimeId: task.runtimeId,
      priority: task.priority,
      scheduleId: task.scheduleId,
    });
  };

  const createSchedule = async (input: CreateScheduleInput): Promise<ScheduleRecord> => {
    if (appMode !== 'simulate') {
      const created = await activeClient.createSchedule(input);
      await refreshFromBackend();
      return created;
    }

    const record: ScheduleRecord = {
      id: uid('sched'),
      name: input.name.trim(),
      objective: input.objective.trim(),
      inputs: input.inputs.trim(),
      agentId: input.agentId,
      runtimeId: input.runtimeId,
      priority: input.priority,
      frequency: input.frequency,
      runAt: input.runAt,
      timezone: input.timezone,
      enabled: true,
      nextOccurrenceAt: computeNextOccurrence(input.frequency, input.runAt),
      createdAt: new Date().toISOString(),
    };
    setState((prev) => ({
      ...prev,
      schedules: [record, ...prev.schedules],
      auditEvents: appendAudit(prev, 'schedule.created', 'schedule', record.id, `Created "${record.name}"`),
    }));
    return record;
  };

  const toggleScheduleEnabled = async (scheduleId: string): Promise<void> => {
    if (appMode !== 'simulate') {
      await activeClient.toggleSchedule(scheduleId);
      await refreshFromBackend();
      return;
    }
    setState((prev) => ({
      ...prev,
      schedules: prev.schedules.map((s) => (s.id === scheduleId ? { ...s, enabled: !s.enabled } : s)),
    }));
  };

  const deleteSchedule = async (scheduleId: string): Promise<void> => {
    if (appMode !== 'simulate') {
      await activeClient.deleteSchedule(scheduleId);
      await refreshFromBackend();
      return;
    }
    setState((prev) => ({
      ...prev,
      schedules: prev.schedules.filter((s) => s.id !== scheduleId),
    }));
  };

  const triggerScheduleNow = async (
    scheduleId: string
  ): Promise<{ ok: true; run: RunRecord } | { ok: false; error: string }> => {
    if (appMode !== 'simulate') {
      const res = await activeClient.triggerScheduleNow(scheduleId);
      if (!res.ok || !res.run) {
        return { ok: false, error: res.error ?? 'Failed to trigger schedule.' };
      }
      setSelectedRunId(res.run.id);
      await refreshFromBackend();
      return { ok: true, run: res.run };
    }

    const sched = state.schedules.find((s) => s.id === scheduleId);
    if (!sched) return { ok: false, error: 'Schedule not found.' };
    return startTask({
      objective: sched.objective,
      inputs: sched.inputs,
      agentId: sched.agentId,
      runtimeId: sched.runtimeId,
      priority: sched.priority,
      scheduleId: sched.id,
    });
  };

  const setRuntimeConnectivity = async (
    runtimeId: string,
    connectivity: RuntimeConnectivity
  ): Promise<void> => {
    if (appMode !== 'simulate') {
      await activeClient.setRuntimeConnectivity(runtimeId, connectivity);
      await refreshFromBackend();
      return;
    }
    const ts = new Date().toISOString();
    setState((prev) => ({
      ...prev,
      runtimes: prev.runtimes.map((r) =>
        r.id === runtimeId
          ? { ...r, connectivity, lastHeartbeatAt: connectivity === 'online' ? ts : r.lastHeartbeatAt }
          : r
      ),
    }));
  };

  const verifyLocalRunner = async (
    input: VerifyLocalRunnerInput
  ): Promise<VerifyLocalRunnerApiResult> => {
    if (appMode !== 'simulate') {
      return activeClient.verifyLocalRunner(input);
    }

    const checkedAt = new Date().toISOString();
    const launcher = input.launcherCommand.trim();
    if (!launcher.toLowerCase().includes('agency') && !launcher.toLowerCase().includes('copilot')) {
      return {
        ok: false,
        checkedAt,
        summary: `Unrecognized CLI launcher "${launcher}".`,
        details: [
          'MVP Local PC runners require Copilot CLI wrapped by Agency (e.g., "agency copilot").',
        ],
      };
    }

    const hostMetadata: RunnerHostMetadata = {
      hostname: `SIM-PC-${Math.random().toString(36).slice(2, 5).toUpperCase()}`,
      os: 'Simulated Local PC (Browser Cache)',
      agencyVersion: '2026.12.14.5',
      copilotCliVersion: '1.0.124',
      authStatus: 'authenticated',
    };
    return {
      ok: true,
      checkedAt,
      summary: `Simulated pre-flight passed for "${input.name}".`,
      hostMetadata,
      details: [
        `Simulated host: ${hostMetadata.hostname}`,
        `Launcher: ${launcher} (${input.executionProtocol.toUpperCase()})`,
        `Working directory: ${input.defaultWorkingDir}`,
      ],
    };
  };

  const checkRuntimeHealth = async (runtimeId: string): Promise<RuntimeHealthApiResult | null> => {
    if (appMode !== 'simulate') {
      const result = await activeClient.checkRuntimeHealth(runtimeId);
      await refreshFromBackend();
      return result;
    }

    const rt = state.runtimes.find((r) => r.id === runtimeId);
    if (!rt) return null;
    const checkedAt = new Date().toISOString();
    const updated: RuntimeInstance = { ...rt, connectivity: 'online', lastHeartbeatAt: checkedAt };
    setState((prev) => ({
      ...prev,
      runtimes: prev.runtimes.map((r) => (r.id === runtimeId ? updated : r)),
    }));
    return {
      runtime: updated,
      check: {
        ok: true,
        checkedAt,
        summary: `Simulated health check passed for "${rt.name}".`,
        details: ['Simulate mode: runner marked online in browser cache.'],
        hostMetadata: rt.hostMetadata,
      },
    };
  };

  const deleteRuntime = async (runtimeId: string): Promise<DeleteRuntimeApiResult> => {
    if (appMode !== 'simulate') {
      const res = await activeClient.deleteRuntime(runtimeId);
      if (res.ok) await refreshFromBackend();
      return res;
    }

    const dependent = state.agents.filter(
      (a) => a.defaultRuntimeId === runtimeId && a.lifecycle !== 'archived'
    );
    if (dependent.length > 0) {
      return {
        ok: false,
        error: `Reassign or archive agent(s) using this runner first (${dependent
          .map((a) => a.name)
          .join(', ')}).`,
      };
    }
    setState((prev) => ({
      ...prev,
      runtimes: prev.runtimes.filter((r) => r.id !== runtimeId),
    }));
    return { ok: true };
  };

  const registerLocalRunner = async (input: RegisterLocalRunnerInput): Promise<RuntimeInstance> => {
    if (appMode !== 'simulate') {
      if ('hostedSimulation' in input && providerStatus?.runnerExecutionMode !== 'HostedSimulation') {
        throw new Error('A hosted simulator requires a FullStack backend.');
      }
      const created = await activeClient.registerLocalRunner(input);
      await refreshFromBackend();
      return created;
    }

    if ('hostedSimulation' in input) throw new Error('Hosted simulation is not available in browser mode.');
    const ts = new Date().toISOString();
    const runner: RuntimeInstance = {
      id: uid('rt-local'),
      name: input.name.trim(),
      type: 'local_pc',
      engine: 'Copilot CLI wrapped by Agency',
      isMvpSupported: true,
      availabilityLabel: 'MVP Supported',
      connectivity: 'online',
      endpoint:
        input.connectionMode === 'direct'
          ? 'Direct (API machine)'
          : input.localBffUrl?.trim() || 'http://127.0.0.1:4173',
      connectionMode: input.connectionMode,
      launcherCommand: input.launcherCommand.trim() || 'agency copilot',
      executionProtocol: input.executionProtocol,
      defaultWorkingDir: input.defaultWorkingDir.trim() || 'D:\\Workspace\\Code',
      artifactDir: input.artifactDir.trim() || '%LOCALAPPDATA%\\AgentTeam\\artifacts',
      defaultModel: input.defaultModel.trim() || 'auto',
      mcpPolicy: input.mcpPolicy,
      agencyProfile: input.agencyProfile?.trim() || undefined,
      disableAutoUpdate: input.disableAutoUpdate,
      sandboxShell: input.sandboxShell,
      maxConcurrentRuns: Math.max(1, Math.min(8, Math.round(input.maxConcurrentRuns))),
      runTimeoutMinutes: Math.max(1, Math.round(input.runTimeoutMinutes)),
      labels: input.labels,
      hostMetadata: input.hostMetadata,
      filesystemScope: input.filesystemScope.trim(),
      capabilities: [
        'Real task execution',
        input.executionProtocol === 'acp' ? 'ACP JSON-RPC streaming' : 'JSONL event streaming',
        'Artifact export',
        'Cancellation',
        'Scheduled triggers',
      ],
      unsupportedCapabilities: ['Cross-type automatic migration'],
      lastHeartbeatAt: ts,
    };
    setState((prev) => ({ ...prev, runtimes: [runner, ...prev.runtimes] }));
    return runner;
  };

  const rateRun = async (runId: string, rating: number): Promise<void> => {
    if (appMode !== 'simulate') {
      await activeClient.rateRun(runId, rating);
      await refreshFromBackend();
      return;
    }
    const clamped = Math.min(5, Math.max(1, Math.round(rating)));
    setState((prev) => ({
      ...prev,
      runs: prev.runs.map((r) => (r.id === runId ? { ...r, managerRating: clamped } : r)),
    }));
  };

  const addCoachingNote = async (
    agentId: string,
    category: CoachingNote['category'],
    text: string
  ): Promise<void> => {
    if (!text.trim()) return;
    if (appMode !== 'simulate') {
      await activeClient.addCoachingNote(agentId, category, text);
      await refreshFromBackend();
      return;
    }
    const note: CoachingNote = {
      id: uid('cn'),
      createdAt: new Date().toISOString(),
      category,
      text: text.trim(),
    };
    setState((prev) => ({
      ...prev,
      agents: prev.agents.map((a) =>
        a.id === agentId ? { ...a, coachingNotes: [note, ...(a.coachingNotes ?? [])] } : a
      ),
    }));
  };

  const resetDemoData = async (): Promise<void> => {
    if (appMode !== 'simulate') {
      const fresh = await activeClient.resetWorkspace(false);
      setState(fresh);
      setSelectedRunId(null);
      setActiveWorkTab('current');
      setIsOnboardWizardOpen(false);
      setActiveScreen('team');
      return;
    }

    timersRef.current.forEach((ids) => ids.forEach((id) => window.clearTimeout(id)));
    timersRef.current.clear();
    cancelledRunsRef.current.clear();
    try {
      localStorage.removeItem(SIMULATE_STORAGE_KEY);
    } catch {
      // ignore
    }
    const fresh = createSimulateSeed();
    setState(fresh);
    const firstHistorical = fresh.runs.find((r) => !isActiveRunState(r.state));
    setSelectedRunId(firstHistorical?.id ?? fresh.runs[0]?.id ?? null);
    setActiveWorkTab('current');
    setIsOnboardWizardOpen(false);
    setActiveScreen('team');
  };

  return (
    <AppContext.Provider
      value={{
        ...state,
        activeScreen,
        activeWorkTab,
        selectedRunId,
        isOnboardWizardOpen,
        appMode,
        setAppMode,
        remoteApiUrl,
        setRemoteApiUrl,
        backendConnected,
        connectionError,
        providerMismatch,
        providerStatus,
        isHostedBackend,
        runnerApi: activeClient,
        refreshFromBackend,
        runtimeTypeLabels: RUNTIME_TYPE_LABELS,
        retryConnection,
        getArtifactDownloadUrl,
        theme,
        navigate,
        setActiveWorkTab,
        setSelectedRunId,
        openRunInWorkCenter,
        openOnboardWizard,
        closeOnboardWizard,
        toggleTheme,
        createAgent,
        updateAgent,
        rollbackAgentVersion,
        duplicateAgent,
        setAgentLifecycle,
        testAgentConfig,
        startTask,
        cancelRun,
        retryRun,
        createSchedule,
        toggleScheduleEnabled,
        deleteSchedule,
        triggerScheduleNow,
        setRuntimeConnectivity,
        verifyLocalRunner,
        registerLocalRunner,
        checkRuntimeHealth,
        deleteRuntime,
        rateRun,
        addCoachingNote,
        resetDemoData,
      }}
    >
      {children}
    </AppContext.Provider>
  );
};

export function useAppStore(): AppContextValue {
  const ctx = useContext(AppContext);
  if (!ctx) {
    throw new Error('useAppStore must be used inside AppProvider');
  }
  return ctx;
}
