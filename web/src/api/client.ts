import { EventSource as AuthorizedEventSource } from 'eventsource';
import { apiFetch, hosted } from './hostedAccess';
import { readApiResponse } from './response';
import type {
  ActionRequest,
  AgentDefinition,
  AgentNotebook,
  AgentLifecycle,
  AuditEvent,
  CoachingNote,
  DeviceAction,
  NotebookChange,
  PairInvitation,
  PairRequest,
  RunClarification,
  RunRecord,
  RunnerHostMetadata,
  RuntimeConnectivity,
  RuntimeInstance,
  ScheduleRecord,
  StandupReadItem,
  TaskRecord,
} from '../types/domain';
import type {
  CreateAgentInput,
  CreateScheduleInput,
  CreateTaskInput,
  RegisterLocalRunnerInput,
  TestAgentResult,
  UpdateAgentInput,
  VerifyLocalRunnerInput,
} from '../store/AppStore';

export interface VerifyLocalRunnerApiResult {
  ok: boolean;
  checkedAt: string;
  summary: string;
  details: string[];
  hostMetadata?: RunnerHostMetadata;
}

export interface RuntimeHealthApiResult {
  runtime: RuntimeInstance;
  check: VerifyLocalRunnerApiResult;
}

export interface DeleteRuntimeApiResult {
  ok: boolean;
  error?: string;
}

export interface WorkspaceSnapshotDto {
  agents: AgentDefinition[];
  runtimes: RuntimeInstance[];
  tasks: TaskRecord[];
  runs: RunRecord[];
  schedules: ScheduleRecord[];
  auditEvents: AuditEvent[];
}

export interface ProviderStatusDto {
  defaultMode: string;
  database: string;
  storage: string;
  secrets: string;
  eventBus: string;
  runnerExecutionMode: string;
}

export interface StartTaskApiResult {
  ok: boolean;
  run?: RunRecord;
  task?: TaskRecord;
  error?: string;
}

export interface CancelRunApiResult {
  ok: boolean;
  message: string;
}

const DEFAULT_API_BASE = import.meta.env.VITE_API_BASE_URL || '/api';

function normalizeBaseUrl(baseUrl: string): string {
  const trimmed = baseUrl.trim().replace(/\/+$/, '');
  if (!trimmed) return DEFAULT_API_BASE;
  if (trimmed.endsWith('/api')) return trimmed;
  if (trimmed.startsWith('http://') || trimmed.startsWith('https://')) {
    return `${trimmed}/api`;
  }
  return trimmed;
}

export function createApiClient(baseUrl: string = DEFAULT_API_BASE) {
  const apiBase = normalizeBaseUrl(baseUrl);

  async function requestJson<T>(path: string, init?: RequestInit): Promise<T> {
    const res = await apiFetch(`${apiBase}${path}`, {
      ...init,
      headers: {
        'Content-Type': 'application/json',
        ...(init?.headers ?? {}),
      },
    });

    return await readApiResponse(res) as T;
  }

  async function requestWorkspace(path: string, init?: RequestInit) {
    const data = await requestJson<WorkspaceSnapshotDto>(path, init);
    if (!data || typeof data !== 'object' || ('ok' in data && data.ok === false) ||
        ![data.agents, data.runtimes, data.tasks, data.runs, data.schedules, data.auditEvents].every(Array.isArray)) {
      throw new Error('The API did not return a complete workspace. Refresh before trying again.');
    }
    return data;
  }

  return {
    baseUrl: apiBase,
    decideApproval: (request: ActionRequest, approve: boolean) =>
      requestJson<void>(`/runs/${encodeURIComponent(request.attempt.runId)}/approval`, {
        method: 'POST', body: JSON.stringify({ request, approve }),
      }),
    answerClarification: ({ attempt, number }: RunClarification['request'], answer: string) =>
      requestJson<void>(`/runs/${encodeURIComponent(attempt.runId)}/clarification`, {
        method: 'POST', body: JSON.stringify({ attempt, number, answer }),
      }),
    inviteDevice: (input: PairRequest) =>
      requestJson<PairInvitation>('/runners/invitations', { method: 'POST', body: JSON.stringify(input) }),
    manageDevice: (id: string, action: DeviceAction, fingerprint?: string) =>
      requestJson<RuntimeInstance>(`/runners/${encodeURIComponent(id)}/manage`, {
        method: 'POST', body: JSON.stringify({ action, fingerprint }),
      }),
    reviewRepository: (id: string, alias: string, identity: string, trust: boolean) =>
      requestJson<void>(`/runners/${encodeURIComponent(id)}/repositories`, {
        method: 'POST', body: JSON.stringify({ alias, identity, trust }),
      }),
    getProviders: () => requestJson<ProviderStatusDto>('/providers'),
    getState: () => requestWorkspace('/state'),
    getNotebook: (id: string) => requestJson<AgentNotebook>(`/agents/${encodeURIComponent(id)}/notebook`, { cache: 'no-store' }),
    changeNotebook: (id: string, revision: string, change: NotebookChange) =>
      requestJson<AgentNotebook>(`/agents/${encodeURIComponent(id)}/notebook`, {
        method: 'POST', body: JSON.stringify({ ...change, revision }),
      }),
    resetWorkspace: (seedDemo = false) =>
      requestWorkspace(`/reset?seedDemo=${seedDemo ? 'true' : 'false'}`, {
        method: 'POST',
      }),

    createAgent: (input: CreateAgentInput) =>
      requestJson<AgentDefinition>('/agents', {
        method: 'POST',
        body: JSON.stringify(input),
      }),

    updateAgent: (agentId: string, input: UpdateAgentInput) =>
      requestJson<AgentDefinition>(`/agents/${encodeURIComponent(agentId)}`, {
        method: 'PUT',
        body: JSON.stringify(input),
      }),

    rollbackAgentVersion: (agentId: string, targetVersion: number) =>
      requestJson<AgentDefinition>(`/agents/${encodeURIComponent(agentId)}/rollback`, {
        method: 'POST',
        body: JSON.stringify({ targetVersion }),
      }),

    duplicateAgent: (agentId: string) =>
      requestJson<AgentDefinition>(`/agents/${encodeURIComponent(agentId)}/duplicate`, {
        method: 'POST',
      }),

    setAgentLifecycle: (agentId: string, lifecycle: AgentLifecycle) =>
      requestJson<AgentDefinition>(`/agents/${encodeURIComponent(agentId)}/lifecycle`, {
        method: 'PATCH',
        body: JSON.stringify({ lifecycle }),
      }),

    deleteAgent: (agentId: string) =>
      requestJson<void>(`/agents/${encodeURIComponent(agentId)}`, { method: 'DELETE' }),

    addCoachingNote: (agentId: string, category: CoachingNote['category'], text: string) =>
      requestJson<AgentDefinition>(`/agents/${encodeURIComponent(agentId)}/coaching-notes`, {
        method: 'POST',
        body: JSON.stringify({ category, text }),
      }),

    testAgentConfig: (runtimeId: string, allowedTools: string[], agentName: string) =>
      requestJson<TestAgentResult>('/agents/test', {
        method: 'POST',
        body: JSON.stringify({ runtimeId, allowedTools, agentName }),
      }),

    startTask: (input: CreateTaskInput) =>
      requestJson<StartTaskApiResult>('/tasks', {
        method: 'POST',
        body: JSON.stringify(input),
      }),

    cancelRun: (runId: string) =>
      requestJson<CancelRunApiResult>(`/runs/${encodeURIComponent(runId)}/cancel`, {
        method: 'POST',
      }),

    retryRun: (runId: string, answer?: string) =>
      requestJson<StartTaskApiResult>(`/runs/${encodeURIComponent(runId)}/${answer === undefined ? 'retry' : 'clarify-and-retry'}`, {
        method: 'POST',
        body: answer === undefined ? undefined : JSON.stringify({ answer }),
      }),

    markStandupRead: (runId: string, item: StandupReadItem) => {
      const path = typeof item === 'string' ? `${item}/read` : `activity/read?update=${encodeURIComponent(item.activity)}`;
      return requestJson<void>(`/runs/${encodeURIComponent(runId)}/standup/${path}`, { method: 'PUT' });
    },

    rateRun: (runId: string, rating: number, feedback?: string) =>
      requestJson<RunRecord>(`/runs/${encodeURIComponent(runId)}/rating`, {
        method: 'PUT',
        body: JSON.stringify({ rating, feedback }),
      }),

    saveSchedule: (input: CreateScheduleInput, scheduleId?: string) =>
      requestJson<ScheduleRecord>(scheduleId ? `/schedules/${encodeURIComponent(scheduleId)}` : '/schedules', {
        method: scheduleId ? 'PUT' : 'POST',
        body: JSON.stringify(input),
      }),

    toggleSchedule: (scheduleId: string) =>
      requestJson<ScheduleRecord>(`/schedules/${encodeURIComponent(scheduleId)}/toggle`, {
        method: 'POST',
      }),

    deleteSchedule: (scheduleId: string) =>
      requestJson<void>(`/schedules/${encodeURIComponent(scheduleId)}`, {
        method: 'DELETE',
      }),

    triggerScheduleNow: (scheduleId: string) =>
      requestJson<StartTaskApiResult>(`/schedules/${encodeURIComponent(scheduleId)}/trigger`, {
        method: 'POST',
      }),

    setRuntimeConnectivity: (runtimeId: string, connectivity: RuntimeConnectivity) =>
      requestJson<RuntimeInstance>(`/runtimes/${encodeURIComponent(runtimeId)}/connectivity`, {
        method: 'PATCH',
        body: JSON.stringify({ connectivity }),
      }),

    verifyLocalRunner: (input: VerifyLocalRunnerInput) =>
      requestJson<VerifyLocalRunnerApiResult>('/runtimes/local/verify', {
        method: 'POST',
        body: JSON.stringify(input),
      }),

    registerLocalRunner: (input: RegisterLocalRunnerInput) =>
      requestJson<RuntimeInstance>('/runtimes/local', {
        method: 'POST',
        body: JSON.stringify(input),
      }),

    checkRuntimeHealth: (runtimeId: string) =>
      requestJson<RuntimeHealthApiResult>(`/runtimes/${encodeURIComponent(runtimeId)}/health`, {
        method: 'POST',
      }),

    deleteRuntime: (runtimeId: string) =>
      requestJson<DeleteRuntimeApiResult>(`/runtimes/${encodeURIComponent(runtimeId)}`, {
        method: 'DELETE',
      }),

    getArtifactDownloadUrl: (runId: string, artifactId: string) =>
      `${apiBase}/runs/${encodeURIComponent(runId)}/artifacts/${encodeURIComponent(artifactId)}/download`,

    openEventStream: () => hosted
      ? new AuthorizedEventSource(`${apiBase}/events/stream`, { fetch: apiFetch })
      : new EventSource(`${apiBase}/events/stream`),
  };
}

export const apiClient = createApiClient();
