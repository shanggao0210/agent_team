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
  AgentNotebook,
  AgentLifecycle,
  AppMode,
  AuditEvent,
  AvatarStyle,
  CoachingNote,
  NavScreen,
  NotebookChange,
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
  StandupReadItem,
  TaskPriority,
  TaskRecord,
  WorkCenterTab,
} from '../types/domain';
import { getTeamStatus, standupActivity, type AgentStatus } from '../utils/performance';
import { nextOccurrence, scheduleWeekday } from '../utils/schedule';
import { changeDemoNotebook, demoNotebook, demoRecall } from '../utils/notebook';
import { useNavigation } from './useNavigation';

const SIMULATE_STORAGE_KEY = 'agent-team-simulate-state-v1';
const APP_MODE_KEY = 'agent-team-app-mode';
const LAST_ENV_MODE_KEY = 'agent-team-last-env-mode';
const REMOTE_API_URL_KEY = 'agent-team-remote-api-url';
const THEME_KEY = 'agent-team-mvp-theme';

interface WorkspaceConnection {
  client: ReturnType<typeof createApiClient>;
  active: boolean;
  version: number;
  stream?: ReturnType<WorkspaceConnection['client']['openEventStream']>;
}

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
  delegatedReport?: 'local' | 'shared';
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
  delegatedReport?: 'local' | 'shared';
  workspace?: string;
  repositories?: string[];
  name: string;
  objective: string;
  inputs: string;
  agentId: string;
  runtimeId: string;
  priority: TaskPriority;
  frequency: ScheduleFrequency;
  dayOfWeek?: number;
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
  agentStatuses: Record<string, AgentStatus>;
  availableAgents: AgentDefinition[];
  agents: AgentDefinition[];
  runtimes: RuntimeInstance[];
  tasks: TaskRecord[];
  runs: RunRecord[];
  schedules: ScheduleRecord[];
  auditEvents: AuditEvent[];
  activeScreen: NavScreen;
  activeWorkTab: WorkCenterTab;
  workRoute: ReturnType<typeof useNavigation>['workRoute'];
  setWorkFilters: ReturnType<typeof useNavigation>['setWorkFilters'];
  onboarding: 'closed' | 'open' | 'setup';
  setupOnboardingRunner: () => void;
  appMode: AppMode;
  setAppMode: (mode: AppMode) => void;
  remoteApiUrl: string;
  setRemoteApiUrl: (url: string) => void;
  backendConnected: boolean;
  syncStatus: 'connecting' | 'live' | 'reconnecting' | 'stale';
  lastSyncedAt: Date | null;
  hasSnapshot: boolean;
  isStale: boolean;
  connectionError: string | null;
  providerMismatch: string | null;
  providerStatus: ProviderStatusDto | null;
  isHostedBackend: boolean;
  runnerApi: Pick<ReturnType<typeof createApiClient>, 'inviteDevice' | 'manageDevice' | 'reviewRepository' | 'decideApproval' | 'answerClarification' | 'baseUrl'>;
  refreshFromBackend: () => Promise<PersistedState | undefined>;
  runtimeTypeLabels: Record<RuntimeType, string>;
  retryConnection: () => void;
  getArtifactDownloadUrl: (runId: string, artifactId: string) => string;
  theme: 'light' | 'dark';
  navigate: (screen: NavScreen, options?: NavigateOptions) => void;
  setActiveWorkTab: (tab: WorkCenterTab) => void;
  setSelectedRunId: (runId: string | null) => void;
  openRunInWorkCenter: (run: string | RunRecord) => void;
  openOnboardWizard: () => void;
  closeOnboardWizard: () => void;
  toggleTheme: () => void;
  createAgent: (input: CreateAgentInput) => Promise<AgentDefinition>;
  updateAgent: (agentId: string, input: UpdateAgentInput) => Promise<void>;
  rollbackAgentVersion: (agentId: string, targetVersion: number) => Promise<void>;
  duplicateAgent: (agentId: string) => Promise<AgentDefinition | null>;
  setAgentLifecycle: (agentId: string, lifecycle: AgentLifecycle) => Promise<void>;
  deleteAgent: (agentId: string) => Promise<void>;
  getNotebook: (id: string) => Promise<AgentNotebook>;
  changeNotebook: (id: string, revision: string, change: NotebookChange) => Promise<AgentNotebook>;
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
    runId: string, clarification?: string
  ) => Promise<{ ok: true; run: RunRecord } | { ok: false; error: string }>;
  saveSchedule: (input: CreateScheduleInput, scheduleId?: string) => Promise<ScheduleRecord>;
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
  watchedUpdates: Readonly<Record<string, string>>;
  watchRun: (run: RunRecord) => void;
  markStandupRead: (runId: string, item: StandupReadItem) => Promise<void>;
  rateRun: (runId: string, rating: number, feedback?: string) => Promise<void>;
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
  const { showRun, resetNavigation, ...navigation } = useNavigation(state.runs);
  const [watchedUpdates, setWatchedUpdates] = useState<Record<string, string>>({});
  const watchRun = useCallback((run: RunRecord) => {
    const activity = standupActivity(run);
    if (!activity || activity.read || activity.canRead) return;
    setWatchedUpdates(prev => prev[run.id] === activity.update ? prev : { ...prev, [run.id]: activity.update });
  }, []);
  const [onboarding, setOnboarding] = useState<AppContextValue['onboarding']>('closed');
  const [backendConnected, setBackendConnected] = useState(false);
  const [syncStatus, setSyncStatus] = useState<AppContextValue['syncStatus']>('connecting');
  const [lastSyncedAt, setLastSyncedAt] = useState<Date | null>(null);
  const [connectionError, setConnectionError] = useState<string | null>(null);
  const [providerMismatch, setProviderMismatch] = useState<string | null>(null);
  const [providerStatus, setProviderStatus] = useState<ProviderStatusDto | null>(null);
  const hasSnapshot = appMode === 'simulate' || lastSyncedAt !== null;
  const isStale = lastSyncedAt !== null && syncStatus !== 'live';
  const isHostedBackend =
    appMode === 'remote' && (providerStatus ? providerStatus.runnerExecutionMode === 'HostedSimulation' : hosted);
  const [theme, setTheme] = useState<'light' | 'dark'>(loadInitialTheme);

  const timersRef = useRef<Map<string, number[]>>(new Map());
  const cancelledRunsRef = useRef<Set<string>>(new Set());
  const teamStatus = useMemo(
    () => getTeamStatus(state.agents, state.runtimes, state.runs),
    [state.agents, state.runtimes, state.runs]
  );

  const activeClient = useMemo(() => {
    if (appMode === 'remote' && remoteApiUrl.trim()) {
      return createApiClient(remoteApiUrl);
    }
    return createApiClient('/api');
  }, [appMode, remoteApiUrl]);

  const connectionRef = useRef<WorkspaceConnection | null>(null);

  const setAppMode = (nextMode: AppMode) => {
    if (nextMode === appMode) return;
    setWatchedUpdates({});
    setOnboarding('closed');
    resetNavigation(navigation.activeScreen);
    setLastSyncedAt(null);
    setSyncStatus('connecting');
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
    } else {
      setState(EMPTY_STATE);
      setBackendConnected(false);
      setProviderStatus(null);
      setConnectionError(null);
      setProviderMismatch(null);
    }
  };

  const setRemoteApiUrl = useCallback((url: string) => {
    const trimmed = url.trim();
    if (trimmed !== remoteApiUrl) {
      setWatchedUpdates({});
      setOnboarding('closed');
      setState(EMPTY_STATE);
      setLastSyncedAt(null);
      setBackendConnected(false);
      setProviderStatus(null);
      setConnectionError(null);
      setProviderMismatch(null);
    }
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
    setSyncStatus('connecting');
    setConnectNonce((n) => n + 1);
  }, [remoteApiUrl]);

  const retryConnection = useCallback(() => {
    setSyncStatus('connecting');
    setConnectNonce((n) => n + 1);
  }, []);

  const applySnapshot = useCallback((snapshot: PersistedState) => {
    setState(snapshot);
    setLastSyncedAt(new Date());
    setConnectionError(null);
  }, []);

  const refreshFromBackend = useCallback(async () => {
    const connection = connectionRef.current;
    // A reconnect must validate the provider before a background refresh can replace the snapshot.
    if (!connection?.active || !connection.stream || connection.client !== activeClient) return;
    const version = ++connection.version;
    try {
      const snapshot = await activeClient.getState();
      if (!connection.active || version !== connection.version) return;
      applySnapshot(snapshot);
      if (connection.stream.readyState === connection.stream.OPEN) setSyncStatus('live');
      return snapshot;
    } catch (error) {
      if (connection.active && version === connection.version) {
        console.error('Workspace refresh failed', error);
        setConnectionError('The latest workspace update could not be loaded.');
        setSyncStatus('stale');
      }
    }
  }, [activeClient, applySnapshot]);

  useEffect(() => {
    if (appMode === 'simulate' || (syncStatus !== 'reconnecting' && syncStatus !== 'stale')) return;
    const timer = window.setTimeout(retryConnection, 5000);
    return () => window.clearTimeout(timer);
  }, [appMode, syncStatus, retryConnection]);

  // Both EventSource implementations can close permanently on HTTP errors.
  // Reconnect through the same provider checks and catch up on missed events.
  useEffect(() => {
    if (appMode === 'simulate') {
      connectionRef.current = null;
      return;
    }

    const connection: WorkspaceConnection = { client: activeClient, active: true, version: 0 };
    connectionRef.current = connection;
    let refreshTimer: number | undefined;
    const connect = async () => {
      try {
        const [providers, snapshot] = await Promise.all([
          activeClient.getProviders(),
          activeClient.getState(),
        ]);
        if (!connection.active) return;

        const isAzureBackend =
          providers.defaultMode.toLowerCase() === 'azure' ||
          providers.database.toLowerCase().includes('azure');
        setConnectionError(null);
        setProviderStatus(providers);
        if ((appMode === 'remote') !== isAzureBackend) {
          setProviderMismatch(isAzureBackend
            ? 'Local mode reached an Azure workspace. Switch to Remote in Settings or start the local API in Local mode.'
            : 'Remote mode reached a local workspace. Check that the API address points to the Azure workspace.');
          setWatchedUpdates({});
          setState(EMPTY_STATE);
          setLastSyncedAt(null);
          setOnboarding('closed');
          setBackendConnected(false);
          return;
        }

        setProviderMismatch(null);
        setBackendConnected(true);
        applySnapshot(snapshot);
        const stream = activeClient.openEventStream();
        connection.stream = stream;
        stream.addEventListener('open', () => { if (connection.active) void refreshFromBackend(); });
        stream.addEventListener('error', () => {
          if (!connection.active) return;
          stream.close();
          window.clearTimeout(refreshTimer);
          setSyncStatus('reconnecting');
        });
        const scheduleRefresh = () => {
          if (!connection.active || refreshTimer !== undefined) return;
          refreshTimer = window.setTimeout(() => {
            refreshTimer = undefined;
            void refreshFromBackend();
          }, 120);
        };
        stream.addEventListener('state_changed', scheduleRefresh);
        stream.addEventListener('run_updated', scheduleRefresh);
      } catch (error) {
        if (!connection.active) return;
        console.error('Workspace connection failed', error);
        setBackendConnected(false);
        setProviderMismatch(null);
        setConnectionError('Unable to connect to your workspace');
        setSyncStatus('stale');
      }
    };

    void connect();
    return () => {
      connection.active = false;
      window.clearTimeout(refreshTimer);
      connection.stream?.close();
    };
  }, [appMode, activeClient, connectNonce, applySnapshot, refreshFromBackend]);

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

  const openRunInWorkCenter = (run: string | RunRecord) => {
    if (appMode !== 'simulate' && connectionRef.current?.client !== activeClient) return;
    showRun(typeof run === 'string' ? run : run.id);
  };

  const openOnboardWizard = () => setOnboarding('open');
  const closeOnboardWizard = () => setOnboarding('closed');
  const setupOnboardingRunner = () => {
    setOnboarding('setup');
    navigation.navigate('environments');
  };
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
      allowedTools: source.allowedTools.filter(t => t !== 'share_report'),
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

  const deleteAgent = async (agentId: string): Promise<void> => {
    if (appMode !== 'simulate') {
      await activeClient.deleteAgent(agentId);
      await refreshFromBackend();
      return;
    }

    const status = teamStatus.agentStatuses[agentId];
    if (!status) throw new Error('Agent not found.');
    if (status.activeRun) throw new Error('Finish or cancel all queued and active runs before deleting this agent.');

    const ownedIds = (items: { id: string; agentId: string }[]) =>
      new Set(items.filter(item => item.agentId === agentId).map(item => item.id));
    const removed = {
      agent: new Set([agentId]),
      task: ownedIds(state.tasks),
      run: ownedIds(state.runs),
      schedule: ownedIds(state.schedules),
    };
    const next = {
      ...state,
      agents: state.agents.filter(a => a.id !== agentId),
      tasks: state.tasks.filter(t => t.agentId !== agentId),
      runs: state.runs.filter(r => r.agentId !== agentId),
      schedules: state.schedules.filter(s => s.agentId !== agentId).map(s =>
        s.lastRunId && removed.run.has(s.lastRunId) ? { ...s, lastRunId: undefined } : s),
      auditEvents: state.auditEvents.filter(e => e.targetType === 'runtime' || !removed[e.targetType].has(e.targetId)),
    };
    next.auditEvents = appendAudit(next, 'agent.deleted', 'agent', agentId, 'Deleted agent, schedules and work history');
    localStorage.setItem(SIMULATE_STORAGE_KEY, JSON.stringify(next));
    setState(next);
  };

  const getDemoNotebook = useCallback(async (id: string) => {
    const agent = state.agents.find(a => a.id === id);
    if (!agent) throw new Error('Agent not found.');
    return demoNotebook(agent, state.runs, state.tasks);
  }, [state.agents, state.runs, state.tasks]);

  const changeNotebook = async (id: string, revision: string, change: NotebookChange) => {
    if (appMode !== 'simulate') return activeClient.changeNotebook(id, revision, change);
    const agent = state.agents.find(a => a.id === id);
    if (!agent) throw new Error('Agent not found.');
    const view = demoNotebook(agent, state.runs, state.tasks);
    if (view.revision !== revision) throw new Error('Memory changed. Refresh and try again.');
    const updated = { ...agent, demoNotebook: changeDemoNotebook(agent, view, change, uid) };
    const next = { ...state, agents: state.agents.map(a => a.id === id ? updated : a) };
    localStorage.setItem(SIMULATE_STORAGE_KEY, JSON.stringify(next));
    setState(next);
    return demoNotebook(updated, next.runs, next.tasks);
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
      summary: `Simulated check passed for "${agentName || 'Draft Agent'}" on ${runtime.name}.`,
      details: [
        'Browser demo only. No device, Copilot installation or credentials were checked.',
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

  const refreshStartedRun = async (run: RunRecord, task?: TaskRecord) => {
    const snapshot = await refreshFromBackend();
    const latest = snapshot?.runs.find(r => r.id === run.id);
    if (latest) return latest;
    // The start succeeded even if a subsequent workspace read failed or lagged behind.
    if (connectionRef.current?.active && connectionRef.current.client === activeClient) {
      setState(prev => prev.runs.some(r => r.id === run.id) ? prev : {
        ...prev,
        runs: [run, ...prev.runs],
        tasks: task && !prev.tasks.some(t => t.id === task.id) ? [task, ...prev.tasks] : prev.tasks,
      });
    }
    return run;
  };

  const startTask = async (
    input: CreateTaskInput, retryOf?: string
  ): Promise<{ ok: true; run: RunRecord } | { ok: false; error: string }> => {
    if (appMode !== 'simulate') {
      const res = await activeClient.startTask(input);
      if (!res.ok || !res.run) {
        return { ok: false, error: res.error ?? 'Failed to start task.' };
      }
      return { ok: true, run: await refreshStartedRun(res.run, res.task) };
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
      workspace: input.workspace,
      repositories: input.repositories,
      delegatedReport: input.delegatedReport,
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
      retryOf,
      memoryUsed: demoRecall(agent, state.runs, state.tasks, newTask),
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
    runId: string, clarification?: string
  ): Promise<{ ok: true; run: RunRecord } | { ok: false; error: string }> => {
    if (appMode !== 'simulate') {
      const res = await activeClient.retryRun(runId, clarification);
      if (!res.ok || !res.run) {
        return { ok: false, error: res.error ?? 'Failed to retry run.' };
      }
      return { ok: true, run: await refreshStartedRun(res.run, res.task) };
    }

    const run = state.runs.find((r) => r.id === runId);
    const task = run ? state.tasks.find((t) => t.id === run.taskId) : undefined;
    if (!task) return { ok: false, error: 'Original task not found.' };
    if (clarification !== undefined && (run?.state !== 'blocked' || !clarification.trim() || clarification.length > 4000)) {
      return { ok: false, error: 'Provide 1–4000 characters of clarification for a blocked run.' };
    }
    return startTask({
      objective: task.objective,
      inputs: clarification === undefined ? task.inputs : `${task.inputs}\n\nOwner clarification: ${clarification.trim()}`.trimStart(),
      workspace: task.workspace,
      delegatedReport: task.delegatedReport,
      repositories: task.repositories,
      agentId: task.agentId,
      runtimeId: task.runtimeId,
      priority: task.priority,
      scheduleId: task.scheduleId,
    }, runId);
  };

  const saveSchedule = async (input: CreateScheduleInput, scheduleId?: string): Promise<ScheduleRecord> => {
    if (appMode !== 'simulate') {
      const saved = await activeClient.saveSchedule(input, scheduleId);
      await refreshFromBackend();
      return saved;
    }

    const previous = state.schedules.find(s => s.id === scheduleId);
    if (scheduleId && !previous) throw new Error('Schedule no longer exists.');
    const next = nextOccurrence(input.frequency, input.runAt, new Date(), input.dayOfWeek, input.timezone);
    if (!next) throw new Error('Choose a valid future time.');
    const record: ScheduleRecord = {
      ...previous,
      ...input,
      id: previous?.id ?? uid('sched'),
      name: input.name.trim(),
      objective: input.objective.trim(),
      inputs: input.inputs.trim(),
      enabled: previous?.enabled ?? true,
      nextOccurrenceAt: next.toISOString(),
      createdAt: previous?.createdAt ?? new Date().toISOString(),
    };
    setState((prev) => ({
      ...prev,
      schedules: previous ? prev.schedules.map(s => s.id === record.id ? record : s) : [record, ...prev.schedules],
      auditEvents: appendAudit(prev, previous ? 'schedule.updated' : 'schedule.created', 'schedule', record.id,
        `${previous ? 'Updated' : 'Created'} "${record.name}"`),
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
      return { ok: true, run: await refreshStartedRun(res.run, res.task) };
    }

    const sched = state.schedules.find((s) => s.id === scheduleId);
    if (!sched) return { ok: false, error: 'Schedule not found.' };
    const dayOfWeek = sched.frequency === 'weekly' ? scheduleWeekday(sched) : undefined;
    const next = nextOccurrence(sched.frequency, sched.runAt, new Date(), dayOfWeek, sched.timezone);
    if (sched.frequency !== 'once' && !next) return { ok: false, error: 'Invalid schedule time.' };
    const result = await startTask({
      objective: sched.objective,
      inputs: sched.inputs,
      workspace: sched.workspace,
      repositories: sched.repositories,
      agentId: sched.agentId,
      runtimeId: sched.runtimeId,
      priority: sched.priority,
      scheduleId: sched.id,
    });
    if (result.ok) {
      const lastTriggeredAt = new Date().toISOString();
      setState(prev => ({
        ...prev,
        schedules: prev.schedules.map(s => s.id !== scheduleId ? s : {
          ...s, dayOfWeek, lastTriggeredAt, lastRunId: result.run.id, enabled: s.enabled && s.frequency !== 'once',
          nextOccurrenceAt: next?.toISOString() ?? s.nextOccurrenceAt,
        }),
      }));
    }
    return result;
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
          'Local PC runners require Copilot CLI wrapped by Agency (e.g., "agency copilot").',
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
      availabilityLabel: 'Browser simulation',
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
        'Simulated tasks',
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

  const markStandupRead = async (runId: string, item: StandupReadItem) => {
    if (typeof item !== 'string') {
      const run = state.runs.find(r => r.id === runId);
      const activity = run && standupActivity(run, watchedUpdates[runId]);
      if (!activity?.canRead || activity.update !== item.activity) {
        throw new Error('Watch the latest task update or respond to the pending request first.');
      }
    }
    if (appMode !== 'simulate') {
      await activeClient.markStandupRead(runId, item);
      if (!connectionRef.current?.active || connectionRef.current.client !== activeClient) return;
    }
    const patch = item === 'result' ? { standupResultRead: true }
      : item === 'follow-up' ? { standupFollowUpRead: true } : { standupActivityRead: item.activity };
    setState(prev => ({
      ...prev,
      runs: prev.runs.map(run => {
        if (run.id !== runId) return run;
        if (typeof item !== 'string' && standupActivity(run)?.update !== item.activity) return run;
        return { ...run, ...patch };
      }),
    }));
    if (appMode !== 'simulate') await refreshFromBackend();
  };

  const rateRun = async (runId: string, rating: number, feedback?: string): Promise<void> => {
    if (appMode !== 'simulate') {
      await activeClient.rateRun(runId, rating, feedback);
      await refreshFromBackend();
      return;
    }
    const clamped = Math.min(5, Math.max(1, Math.round(rating)));
    setState((prev) => ({
      ...prev,
      runs: prev.runs.map((r) => (r.id === runId ? { ...r, managerRating: clamped,
        managerFeedback: feedback ?? r.managerFeedback, reviewedAt: new Date().toISOString() } : r)),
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
      if (!backendConnected || providerMismatch || syncStatus !== 'live') {
        throw new Error('Reconnect to the workspace before clearing data.');
      }
      const fresh = await activeClient.resetWorkspace(false);
      const connection = connectionRef.current;
      if (!connection?.active || connection.client !== activeClient) return;
      connection.version++;
      setWatchedUpdates({});
      applySnapshot(fresh);
      closeOnboardWizard();
      resetNavigation('team');
      return;
    }

    const fresh = createSimulateSeed();
    localStorage.setItem(SIMULATE_STORAGE_KEY, JSON.stringify(fresh));
    timersRef.current.forEach((ids) => ids.forEach((id) => window.clearTimeout(id)));
    timersRef.current.clear();
    cancelledRunsRef.current.clear();
    setWatchedUpdates({});
    setState(fresh);
    closeOnboardWizard();
    resetNavigation('team');
  };

  return (
    <AppContext.Provider
      value={{
        ...state,
        ...teamStatus,
        ...navigation,
        onboarding,
        setupOnboardingRunner,
        appMode,
        setAppMode,
        remoteApiUrl,
        setRemoteApiUrl,
        backendConnected,
        syncStatus,
        lastSyncedAt,
        hasSnapshot,
        isStale,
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
        openRunInWorkCenter,
        openOnboardWizard,
        closeOnboardWizard,
        toggleTheme,
        createAgent,
        updateAgent,
        rollbackAgentVersion,
        duplicateAgent,
        setAgentLifecycle,
        deleteAgent,
        getNotebook: appMode === 'simulate' ? getDemoNotebook : activeClient.getNotebook,
        changeNotebook,
        testAgentConfig,
        startTask,
        cancelRun,
        retryRun,
        saveSchedule,
        toggleScheduleEnabled,
        deleteSchedule,
        triggerScheduleNow,
        setRuntimeConnectivity,
        verifyLocalRunner,
        registerLocalRunner,
        checkRuntimeHealth,
        deleteRuntime,
        watchedUpdates,
        watchRun,
        markStandupRead,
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
