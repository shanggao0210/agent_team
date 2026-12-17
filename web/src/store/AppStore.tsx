import React, { createContext, useContext, useEffect, useRef, useState } from 'react';
import {
  INITIAL_AGENTS,
  INITIAL_AUDIT_EVENTS,
  INITIAL_RUNS,
  INITIAL_RUNTIMES,
  INITIAL_SCHEDULES,
  INITIAL_TASKS,
  getInitials,
} from '../data/seed';
import { isActiveRunState } from '../utils/performance';
import type {
  AgencyMcpPolicy,
  AgentDefinition,
  AgentLifecycle,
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

const STORAGE_KEY = 'agent-team-mvp-state-v6';
const THEME_KEY = 'agent-team-mvp-theme';

interface PersistedState {
  agents: AgentDefinition[];
  runtimes: RuntimeInstance[];
  tasks: TaskRecord[];
  runs: RunRecord[];
  schedules: ScheduleRecord[];
  auditEvents: AuditEvent[];
}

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
  objective: string;
  inputs: string;
  agentId: string;
  runtimeId: string;
  priority: TaskPriority;
  scheduleId?: string;
}

export interface CreateScheduleInput {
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

export interface RegisterLocalRunnerInput {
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
  theme: 'light' | 'dark';
  navigate: (screen: NavScreen, options?: NavigateOptions) => void;
  setActiveWorkTab: (tab: WorkCenterTab) => void;
  setSelectedRunId: (runId: string | null) => void;
  openRunInWorkCenter: (runId: string) => void;
  openOnboardWizard: () => void;
  closeOnboardWizard: () => void;
  toggleTheme: () => void;
  createAgent: (input: CreateAgentInput) => AgentDefinition;
  updateAgent: (agentId: string, input: UpdateAgentInput) => void;
  rollbackAgentVersion: (agentId: string, targetVersion: number) => void;
  duplicateAgent: (agentId: string) => AgentDefinition | null;
  setAgentLifecycle: (agentId: string, lifecycle: AgentLifecycle) => void;
  testAgentConfig: (
    runtimeId: string,
    allowedTools: string[],
    agentName: string
  ) => TestAgentResult;
  startTask: (input: CreateTaskInput) => { ok: true; run: RunRecord } | { ok: false; error: string };
  cancelRun: (runId: string) => { ok: boolean; message: string };
  retryRun: (runId: string) => { ok: true; run: RunRecord } | { ok: false; error: string };
  createSchedule: (input: CreateScheduleInput) => ScheduleRecord;
  toggleScheduleEnabled: (scheduleId: string) => void;
  deleteSchedule: (scheduleId: string) => void;
  triggerScheduleNow: (
    scheduleId: string
  ) => { ok: true; run: RunRecord } | { ok: false; error: string };
  setRuntimeConnectivity: (runtimeId: string, connectivity: RuntimeConnectivity) => void;
  registerLocalRunner: (input: RegisterLocalRunnerInput) => RuntimeInstance;
  rateRun: (runId: string, rating: number) => void;
  addCoachingNote: (agentId: string, category: CoachingNote['category'], text: string) => void;
  resetDemoData: () => void;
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

function loadInitialState(): PersistedState {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    if (raw) {
      const parsed = JSON.parse(raw) as PersistedState;
      if (Array.isArray(parsed.agents) && Array.isArray(parsed.runtimes)) {
        return parsed;
      }
    }
  } catch {
    // Fall back to demo seed if storage is unavailable or corrupted
  }
  return {
    agents: INITIAL_AGENTS,
    runtimes: INITIAL_RUNTIMES,
    tasks: INITIAL_TASKS,
    runs: INITIAL_RUNS,
    schedules: INITIAL_SCHEDULES,
    auditEvents: INITIAL_AUDIT_EVENTS,
  };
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
  const [state, setState] = useState<PersistedState>(loadInitialState);
  const [activeScreen, setActiveScreen] = useState<NavScreen>('team');
  const [activeWorkTab, setActiveWorkTab] = useState<WorkCenterTab>('current');
  const [selectedRunId, setSelectedRunId] = useState<string | null>(() => {
    const initialRuns = loadInitialState().runs;
    const firstHistorical = initialRuns.find((r) => !isActiveRunState(r.state));
    return firstHistorical?.id ?? initialRuns[0]?.id ?? null;
  });
  const [isOnboardWizardOpen, setIsOnboardWizardOpen] = useState(false);
  const [theme, setTheme] = useState<'light' | 'dark'>(loadInitialTheme);

  const timersRef = useRef<Map<string, number[]>>(new Map());
  const cancelledRunsRef = useRef<Set<string>>(new Set());

  useEffect(() => {
    document.documentElement.setAttribute('data-theme', theme);
    try {
      localStorage.setItem(THEME_KEY, theme);
    } catch {
      // ignore
    }
  }, [theme]);

  useEffect(() => {
    try {
      localStorage.setItem(STORAGE_KEY, JSON.stringify(state));
    } catch {
      // ignore
    }
  }, [state]);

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

  const createAgent = (input: CreateAgentInput): AgentDefinition => {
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

  const updateAgent = (agentId: string, input: UpdateAgentInput) => {
    const nowIso = new Date().toISOString();
    setState((prev) => {
      const agents = prev.agents.map((a) => {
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
      });
      return {
        ...prev,
        agents,
        auditEvents: appendAudit(
          prev,
          'agent.updated',
          'agent',
          agentId,
          `Saved new version for ${input.name}`
        ),
      };
    });
  };

  const rollbackAgentVersion = (agentId: string, targetVersion: number) => {
    const nowIso = new Date().toISOString();
    setState((prev) => {
      const agents = prev.agents.map((a) => {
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
            {
              ...found,
              version: nextVersion,
              createdAt: nowIso,
              summary: `Rolled back to v${targetVersion}`,
            },
            ...a.versions,
          ],
        };
      });
      return {
        ...prev,
        agents,
        auditEvents: appendAudit(
          prev,
          'agent.rollback',
          'agent',
          agentId,
          `Rolled back agent to v${targetVersion}`
        ),
      };
    });
  };

  const duplicateAgent = (agentId: string): AgentDefinition | null => {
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

  const setAgentLifecycle = (agentId: string, lifecycle: AgentLifecycle) => {
    const nowIso = new Date().toISOString();
    setState((prev) => ({
      ...prev,
      agents: prev.agents.map((a) =>
        a.id === agentId ? { ...a, lifecycle, updatedAt: nowIso } : a
      ),
      auditEvents: appendAudit(
        prev,
        `agent.lifecycle.${lifecycle}`,
        'agent',
        agentId,
        `Changed agent lifecycle to ${lifecycle}`
      ),
    }));
  };

  const testAgentConfig = (
    runtimeId: string,
    allowedTools: string[],
    agentName: string
  ): TestAgentResult => {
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
    if (!runtime.isMvpSupported) {
      return {
        ok: false,
        checkedAt,
        runtimeName: runtime.name,
        summary: `${runtime.name} is not connected in the MVP.`,
        details: ['MVP supports the Local PC runner only (Copilot CLI wrapped by Agency).'],
      };
    }
    if (runtime.connectivity !== 'online') {
      return {
        ok: false,
        checkedAt,
        runtimeName: runtime.name,
        summary: `Runner "${runtime.name}" is currently ${runtime.connectivity}.`,
        details: [
          'Cannot validate or execute a test run while the Local PC runner is disconnected.',
          'Reconnect the runner in Execution Environments and retry.',
        ],
      };
    }
    return {
      ok: true,
      checkedAt,
      runtimeName: runtime.name,
      summary: `Dry-run passed for "${agentName || 'Draft Agent'}" on ${runtime.name}.`,
      details: [
        `Engine verified: ${runtime.engine}`,
        `Filesystem scope: ${runtime.filesystemScope}`,
        `Explicit tool allowlist (${allowedTools.length}): ${
          allowedTools.length > 0 ? allowedTools.join(', ') : 'none (prompt-only)'
        }`,
        'Runtime type pinned to Local PC; no automatic cross-type fallback permitted.',
      ],
    };
  };

  const scheduleRunExecution = (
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

    const appendEventAndLog = (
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
        if (!targetRun || targetRun.state === 'cancelled' || targetRun.state === 'cancelling') {
          return prev;
        }
        const nextSeq = targetRun.events.length + 1;
        const newEvent: RunEvent = {
          id: uid('evt'),
          runId,
          sequence: nextSeq,
          timestamp: ts,
          ...event,
        };
        const updatedRun: RunRecord = {
          ...targetRun,
          ...extraRunPatch,
          state: nextRunState ?? targetRun.state,
          events: [...targetRun.events, newEvent],
          logs: [...targetRun.logs, `[${ts}] ${logLine}`],
        };
        const updatedAgents = prev.agents.map((a) => {
          if (a.id !== agent.id) return a;
          return {
            ...a,
            executionState: nextAgentExecState ?? a.executionState,
            currentTaskId:
              nextAgentExecState === 'idle' || nextAgentExecState === 'failed'
                ? undefined
                : taskId,
            lastRunId: runId,
            lastActivityAt: ts,
          };
        });
        return {
          ...prev,
          runs: prev.runs.map((r) => (r.id === runId ? updatedRun : r)),
          agents: updatedAgents,
        };
      });
    };

    const t1 = window.setTimeout(() => {
      appendEventAndLog(
        {
          type: 'started',
          actor: runtime.id,
          summary: `Agency launched Copilot CLI for ${agent.name} v${agent.currentVersion}`,
          rawPayload: { engine: runtime.engine, runtimeId: runtime.id },
        },
        `[${runtime.id}] Agency started Copilot CLI session`,
        'running',
        undefined,
        'running'
      );
    }, 900);

    const t2 = window.setTimeout(() => {
      const toolUsed = agent.allowedTools[0] ?? 'prompt_only';
      appendEventAndLog(
        {
          type: 'tool_called',
          actor: agent.id,
          summary:
            toolUsed === 'prompt_only'
              ? 'Reasoning over task objective with no local tools enabled'
              : `Invoked allowlisted tool "${toolUsed}" on local PC`,
          rawPayload: { tool: toolUsed, inputs: inputs || '(none)' },
        },
        `[tool:${toolUsed}] Processing objective: ${objective}`
      );
    }, 2400);

    const t3 = window.setTimeout(() => {
      const ts = new Date().toISOString();
      const reportBody = `# Run Report — ${taskId}\n\n**Agent:** ${agent.name} (v${agent.currentVersion})  \n**Runtime:** ${runtime.name} (${runtime.engine})  \n**Completed:** ${ts}\n\n## Objective\n${objective}\n\n## Inputs\n${inputs || '_None provided_'}\n\n## Result Summary\nExecuted on the configured Local PC runner using allowlisted tools (${
        agent.allowedTools.join(', ') || 'none'
      }). All events and outputs are persisted locally.\n`;
      const artifactId = uid('art');
      const artifactName = `${taskId}-report.md`;

      appendEventAndLog(
        {
          type: 'artifact_created',
          actor: runtime.id,
          summary: `Generated artifact ${artifactName}`,
          rawPayload: { artifactId, name: artifactName, sizeBytes: reportBody.length },
        },
        `[artifact] Saved ${artifactName} (${reportBody.length} bytes)`,
        'running',
        {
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
        }
      );
    }, 4200);

    const t4 = window.setTimeout(() => {
      const ts = new Date().toISOString();
      appendEventAndLog(
        {
          type: 'completed',
          actor: runtime.id,
          summary: 'Run reached terminal state: completed',
          rawPayload: { exitCode: 0, runtimeId: runtime.id },
        },
        `[${runtime.id}] Run ${runId} completed cleanly`,
        'completed',
        {
          endedAt: ts,
          output: `Completed "${objective}" on ${runtime.name}. Output report attached as an artifact.`,
        },
        'idle'
      );
      clearRunTimers();
    }, 5600);

    timersRef.current.set(runId, [t1, t2, t3, t4]);
  };

  const startTask = (
    input: CreateTaskInput
  ): { ok: true; run: RunRecord } | { ok: false; error: string } => {
    const agent = state.agents.find((a) => a.id === input.agentId);
    if (!agent) {
      return { ok: false, error: 'Selected agent was not found.' };
    }
    if (agent.lifecycle !== 'active') {
      return {
        ok: false,
        error: `Agent "${agent.name}" is currently "${agent.lifecycle}". Activate it in Agent Roster before assigning tasks.`,
      };
    }

    const runtime = state.runtimes.find((r) => r.id === input.runtimeId);
    if (!runtime) {
      return { ok: false, error: 'Selected runtime instance was not found.' };
    }
    if (runtime.type !== agent.runtimeType) {
      return {
        ok: false,
        error: `Runtime-type pinning violation: "${agent.name}" is pinned to "${agent.runtimeType}" and cannot run on "${runtime.type}".`,
      };
    }
    if (runtime.connectivity !== 'online') {
      return {
        ok: false,
        error: `Runner "${runtime.name}" is ${runtime.connectivity}. Cannot start task and will not automatically fall back to another runtime type.`,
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
      logs: [
        `[${ts}] [orchestrator] Task ${taskId} created and queued on ${runtime.name} (pinned type: ${runtime.type})`,
      ],
      events: [
        {
          id: uid('evt'),
          runId,
          sequence: 1,
          timestamp: ts,
          type: 'queued',
          actor: 'orchestrator',
          summary: `Task queued for ${runtime.name}`,
          rawPayload: { taskId, runtimeId: runtime.id, priority: input.priority },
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
          ? {
              ...a,
              executionState: 'running',
              currentTaskId: taskId,
              lastRunId: runId,
              lastActivityAt: ts,
            }
          : a
      ),
      auditEvents: appendAudit(
        prev,
        'task.started',
        'run',
        runId,
        `Assigned "${newTask.objective}" to ${agent.name} on ${runtime.name}`
      ),
    }));

    setSelectedRunId(runId);
    scheduleRunExecution(runId, taskId, agent, runtime, newTask.objective, newTask.inputs);

    return { ok: true, run: newRun };
  };

  const cancelRun = (runId: string): { ok: boolean; message: string } => {
    const run = state.runs.find((r) => r.id === runId);
    if (!run) return { ok: false, message: 'Run not found.' };
    if (run.state === 'completed' || run.state === 'failed' || run.state === 'cancelled') {
      return { ok: false, message: `Run is already in terminal state "${run.state}".` };
    }
    if (run.state === 'cancelling') {
      return { ok: true, message: 'Cancellation already requested; awaiting runner acknowledgment.' };
    }

    const runtime = state.runtimes.find((r) => r.id === run.runtimeId);
    if (runtime && runtime.connectivity !== 'online') {
      return {
        ok: false,
        message: `Cannot confirm cancellation while "${runtime.name}" is ${runtime.connectivity}. Run state will not be marked cancelled without runner acknowledgment.`,
      };
    }

    cancelledRunsRef.current.add(runId);
    const existingTimers = timersRef.current.get(runId);
    if (existingTimers) {
      existingTimers.forEach((id) => window.clearTimeout(id));
      timersRef.current.delete(runId);
    }

    const reqTs = new Date().toISOString();
    setState((prev) => ({
      ...prev,
      runs: prev.runs.map((r) =>
        r.id === runId
          ? {
              ...r,
              state: 'cancelling',
              cancelRequestedAt: reqTs,
              logs: [
                ...r.logs,
                `[${reqTs}] [orchestrator] Cancellation signal sent to ${r.runtimeId}; awaiting confirmation`,
              ],
            }
          : r
      ),
      auditEvents: appendAudit(
        prev,
        'run.cancel_requested',
        'run',
        runId,
        'Cancellation requested; awaiting runner confirmation'
      ),
    }));

    // Honest cancellation: only transition to terminal `cancelled` after runner acknowledges
    window.setTimeout(() => {
      const ackTs = new Date().toISOString();
      setState((prev) => {
        const target = prev.runs.find((r) => r.id === runId);
        if (!target) return prev;
        const seq = target.events.length + 1;
        return {
          ...prev,
          runs: prev.runs.map((r) =>
            r.id === runId
              ? {
                  ...r,
                  state: 'cancelled',
                  endedAt: ackTs,
                  logs: [
                    ...r.logs,
                    `[${ackTs}] [${r.runtimeId}] Runner acknowledged cancellation; process terminated`,
                  ],
                  events: [
                    ...r.events,
                    {
                      id: uid('evt'),
                      runId,
                      sequence: seq,
                      timestamp: ackTs,
                      type: 'cancelled',
                      actor: r.runtimeId,
                      summary: 'Runner confirmed cancellation and stopped execution',
                      rawPayload: { acknowledgedBy: r.runtimeId },
                    },
                  ],
                }
              : r
          ),
          agents: prev.agents.map((a) =>
            a.id === target.agentId
              ? { ...a, executionState: 'idle', currentTaskId: undefined, lastActivityAt: ackTs }
              : a
          ),
          auditEvents: appendAudit(
            prev,
            'run.cancelled',
            'run',
            runId,
            'Runner confirmed cancellation'
          ),
        };
      });
    }, 1100);

    return { ok: true, message: 'Cancellation sent to local runner; awaiting confirmation.' };
  };

  const retryRun = (runId: string) => {
    const run = state.runs.find((r) => r.id === runId);
    if (!run) return { ok: false as const, error: 'Run not found.' };
    const task = state.tasks.find((t) => t.id === run.taskId);
    if (!task) return { ok: false as const, error: 'Original task not found.' };
    return startTask({
      objective: task.objective,
      inputs: task.inputs,
      agentId: task.agentId,
      runtimeId: task.runtimeId,
      priority: task.priority,
      scheduleId: task.scheduleId,
    });
  };

  const createSchedule = (input: CreateScheduleInput): ScheduleRecord => {
    const nowIso = new Date().toISOString();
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
      createdAt: nowIso,
    };

    setState((prev) => ({
      ...prev,
      schedules: [record, ...prev.schedules],
      auditEvents: appendAudit(
        prev,
        'schedule.created',
        'schedule',
        record.id,
        `Created ${record.frequency} schedule "${record.name}"`
      ),
    }));

    return record;
  };

  const toggleScheduleEnabled = (scheduleId: string) => {
    setState((prev) => ({
      ...prev,
      schedules: prev.schedules.map((s) =>
        s.id === scheduleId ? { ...s, enabled: !s.enabled } : s
      ),
      auditEvents: appendAudit(
        prev,
        'schedule.toggled',
        'schedule',
        scheduleId,
        'Toggled schedule enabled state'
      ),
    }));
  };

  const deleteSchedule = (scheduleId: string) => {
    setState((prev) => ({
      ...prev,
      schedules: prev.schedules.filter((s) => s.id !== scheduleId),
      auditEvents: appendAudit(
        prev,
        'schedule.deleted',
        'schedule',
        scheduleId,
        'Cancelled and removed schedule'
      ),
    }));
  };

  const triggerScheduleNow = (scheduleId: string) => {
    const sched = state.schedules.find((s) => s.id === scheduleId);
    if (!sched) return { ok: false as const, error: 'Schedule not found.' };
    const result = startTask({
      objective: sched.objective,
      inputs: sched.inputs,
      agentId: sched.agentId,
      runtimeId: sched.runtimeId,
      priority: sched.priority,
      scheduleId: sched.id,
    });
    if (result.ok) {
      const ts = new Date().toISOString();
      setState((prev) => ({
        ...prev,
        schedules: prev.schedules.map((s) =>
          s.id === scheduleId
            ? {
                ...s,
                lastRunId: result.run.id,
                lastTriggeredAt: ts,
                nextOccurrenceAt: computeNextOccurrence(s.frequency, s.runAt),
              }
            : s
        ),
      }));
    }
    return result;
  };

  const setRuntimeConnectivity = (runtimeId: string, connectivity: RuntimeConnectivity) => {
    const ts = new Date().toISOString();
    setState((prev) => ({
      ...prev,
      runtimes: prev.runtimes.map((r) =>
        r.id === runtimeId
          ? {
              ...r,
              connectivity,
              lastHeartbeatAt: connectivity === 'online' ? ts : r.lastHeartbeatAt,
            }
          : r
      ),
      auditEvents: appendAudit(
        prev,
        `runtime.connectivity.${connectivity}`,
        'runtime',
        runtimeId,
        `Runtime connectivity changed to ${connectivity}`
      ),
    }));
  };

  const registerLocalRunner = (input: RegisterLocalRunnerInput): RuntimeInstance => {
    const ts = new Date().toISOString();
    const endpoint =
      input.connectionMode === 'outbound_pairing'
        ? 'Outbound pairing (WebSocket / SSE)'
        : input.localBffUrl?.trim() || 'http://127.0.0.1:4173';
    const runner: RuntimeInstance = {
      id: uid('rt-local'),
      name: input.name.trim(),
      type: 'local_pc',
      engine: 'Copilot CLI wrapped by Agency',
      isMvpSupported: true,
      availabilityLabel: 'MVP Supported',
      connectivity: 'online',
      endpoint,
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
      labels: input.labels.map((l) => l.trim()).filter(Boolean),
      hostMetadata: input.hostMetadata,
      filesystemScope:
        input.filesystemScope.trim() || 'Anywhere on local PC (subject to agent tool allowlist)',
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
    setState((prev) => ({
      ...prev,
      runtimes: [runner, ...prev.runtimes],
      auditEvents: appendAudit(
        prev,
        'runtime.registered',
        'runtime',
        runner.id,
        `Registered Local PC runner "${runner.name}" (${runner.launcherCommand}, ${runner.executionProtocol}, ${runner.mcpPolicy})`
      ),
    }));
    return runner;
  };

  const rateRun = (runId: string, rating: number) => {
    const clamped = Math.min(5, Math.max(1, Math.round(rating)));
    setState((prev) => ({
      ...prev,
      runs: prev.runs.map((r) => (r.id === runId ? { ...r, managerRating: clamped } : r)),
      auditEvents: appendAudit(
        prev,
        'run.rated',
        'run',
        runId,
        `Manager rated deliverable ${clamped}/5`
      ),
    }));
  };

  const addCoachingNote = (
    agentId: string,
    category: CoachingNote['category'],
    text: string
  ) => {
    const trimmed = text.trim();
    if (!trimmed) return;
    const note: CoachingNote = {
      id: uid('cn'),
      createdAt: new Date().toISOString(),
      category,
      text: trimmed,
    };
    setState((prev) => ({
      ...prev,
      agents: prev.agents.map((a) =>
        a.id === agentId
          ? { ...a, coachingNotes: [note, ...(a.coachingNotes ?? [])] }
          : a
      ),
      auditEvents: appendAudit(
        prev,
        'agent.coaching_note_added',
        'agent',
        agentId,
        `Added ${category} note for 1-on-1 review`
      ),
    }));
  };

  const resetDemoData = () => {
    timersRef.current.forEach((ids) => ids.forEach((id) => window.clearTimeout(id)));
    timersRef.current.clear();
    cancelledRunsRef.current.clear();
    try {
      localStorage.removeItem(STORAGE_KEY);
    } catch {
      // ignore
    }
    const fresh: PersistedState = {
      agents: INITIAL_AGENTS,
      runtimes: INITIAL_RUNTIMES,
      tasks: INITIAL_TASKS,
      runs: INITIAL_RUNS,
      schedules: INITIAL_SCHEDULES,
      auditEvents: INITIAL_AUDIT_EVENTS,
    };
    setState(fresh);
    const firstHistorical = INITIAL_RUNS.find((r) => !isActiveRunState(r.state));
    setSelectedRunId(firstHistorical?.id ?? INITIAL_RUNS[0]?.id ?? null);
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
        registerLocalRunner,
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
