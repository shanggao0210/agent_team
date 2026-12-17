import type {
  AgentDefinition,
  AgentLifecycle,
  AuditEvent,
  CoachingNote,
  RunRecord,
  RuntimeConnectivity,
  RuntimeInstance,
  ScheduleRecord,
  TaskRecord,
} from '../types/domain';
import type {
  CreateAgentInput,
  CreateScheduleInput,
  CreateTaskInput,
  RegisterLocalRunnerInput,
  TestAgentResult,
  UpdateAgentInput,
} from '../store/AppStore';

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

const API_BASE = import.meta.env.VITE_API_BASE_URL || '/api';

async function requestJson<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(`${API_BASE}${path}`, {
    ...init,
    headers: {
      'Content-Type': 'application/json',
      ...(init?.headers ?? {}),
    },
  });

  const text = await res.text();
  const data = text ? JSON.parse(text) : undefined;
  if (!res.ok) {
    if (data && typeof data === 'object' && 'ok' in data) {
      return data as T;
    }
    throw new Error(
      (data && typeof data === 'object' && 'error' in data && String(data.error)) ||
        `HTTP ${res.status} calling ${path}`
    );
  }
  return data as T;
}

export const apiClient = {
  getProviders: () => requestJson<ProviderStatusDto>('/providers'),
  getState: () => requestJson<WorkspaceSnapshotDto>('/state'),
  resetDemoData: () => requestJson<WorkspaceSnapshotDto>('/reset', { method: 'POST' }),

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

  retryRun: (runId: string) =>
    requestJson<StartTaskApiResult>(`/runs/${encodeURIComponent(runId)}/retry`, {
      method: 'POST',
    }),

  rateRun: (runId: string, rating: number) =>
    requestJson<RunRecord>(`/runs/${encodeURIComponent(runId)}/rating`, {
      method: 'PUT',
      body: JSON.stringify({ rating }),
    }),

  createSchedule: (input: CreateScheduleInput) =>
    requestJson<ScheduleRecord>('/schedules', {
      method: 'POST',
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

  registerLocalRunner: (input: RegisterLocalRunnerInput) =>
    requestJson<RuntimeInstance>('/runtimes/local', {
      method: 'POST',
      body: JSON.stringify(input),
    }),

  getArtifactDownloadUrl: (runId: string, artifactId: string) =>
    `${API_BASE}/runs/${encodeURIComponent(runId)}/artifacts/${encodeURIComponent(artifactId)}/download`,

  getEventStreamUrl: () => `${API_BASE}/events/stream`,
};
