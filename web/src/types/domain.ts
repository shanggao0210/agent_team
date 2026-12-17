export type AgentLifecycle = 'draft' | 'active' | 'paused' | 'archived';

export type RuntimeConnectivity = 'online' | 'offline' | 'unknown';

export type ExecutionState = 'idle' | 'running' | 'waiting' | 'blocked' | 'failed';

export type RunState =
  | 'queued'
  | 'running'
  | 'waiting'
  | 'cancelling'
  | 'completed'
  | 'failed'
  | 'cancelled';

export type RuntimeType = 'local_pc' | 'devbox' | 'agenthive' | 'scout';

export type AvatarStyle = 'analyst' | 'coordinator' | 'ops' | 'builder' | 'monogram';

export type TaskPriority = 'low' | 'normal' | 'high';

export type EventType =
  | 'queued'
  | 'started'
  | 'step_started'
  | 'message'
  | 'tool_called'
  | 'artifact_created'
  | 'blocked'
  | 'completed'
  | 'failed'
  | 'cancelled';

export interface ToolOption {
  id: string;
  name: string;
  category: 'filesystem' | 'git' | 'shell' | 'ado' | 'web';
  description: string;
  supportedInMvp: boolean;
}

export interface AgentVersion {
  version: number;
  createdAt: string;
  summary: string;
  name: string;
  role: string;
  instructions: string;
  allowedTools: string[];
  runtimeType: RuntimeType;
  defaultRuntimeId?: string;
}

export interface CoachingNote {
  id: string;
  createdAt: string;
  category: 'praise' | 'coaching' | 'goal';
  text: string;
}

export interface AgentDefinition {
  id: string;
  name: string;
  avatarInitials: string;
  avatarStyle?: AvatarStyle;
  accentColor: string;
  role: string;
  teamGroup?: string;
  tagline?: string;
  instructions: string;
  allowedTools: string[];
  runtimeType: RuntimeType;
  defaultRuntimeId: string;
  lifecycle: AgentLifecycle;
  executionState: ExecutionState;
  currentTaskId?: string;
  lastRunId?: string;
  lastActivityAt?: string;
  currentVersion: number;
  versions: AgentVersion[];
  coachingNotes?: CoachingNote[];
  createdAt: string;
  updatedAt: string;
}

export type RunnerConnectionMode = 'outbound_pairing' | 'local_bff';

export type RunnerExecutionProtocol = 'jsonl' | 'acp';

export type AgencyMcpPolicy = 'explicit_only' | 'base_config' | 'profile_only';

export interface RunnerHostMetadata {
  hostname: string;
  os: string;
  agencyVersion: string;
  copilotCliVersion: string;
  authStatus: 'authenticated' | 'unauthenticated';
}

export interface RuntimeInstance {
  id: string;
  name: string;
  type: RuntimeType;
  engine: string;
  isMvpSupported: boolean;
  availabilityLabel: string;
  connectivity: RuntimeConnectivity;
  endpoint: string;
  connectionMode?: RunnerConnectionMode;
  launcherCommand?: string;
  executionProtocol?: RunnerExecutionProtocol;
  defaultWorkingDir?: string;
  artifactDir?: string;
  defaultModel?: string;
  mcpPolicy?: AgencyMcpPolicy;
  agencyProfile?: string;
  disableAutoUpdate?: boolean;
  sandboxShell?: boolean;
  maxConcurrentRuns?: number;
  runTimeoutMinutes?: number;
  labels?: string[];
  hostMetadata?: RunnerHostMetadata;
  filesystemScope: string;
  capabilities: string[];
  unsupportedCapabilities: string[];
  lastHeartbeatAt?: string;
}

export interface RunEvent {
  id: string;
  runId: string;
  sequence: number;
  timestamp: string;
  type: EventType;
  actor: string;
  summary: string;
  rawPayload: Record<string, unknown>;
}

export interface ArtifactRecord {
  id: string;
  runId: string;
  name: string;
  mimeType: string;
  sizeBytes: number;
  createdAt: string;
  content: string;
}

export interface RunRecord {
  id: string;
  taskId: string;
  agentId: string;
  agentVersion: number;
  runtimeId: string;
  runtimeType: RuntimeType;
  state: RunState;
  startedAt: string;
  endedAt?: string;
  errorMessage?: string;
  output?: string;
  attentionNote?: string;
  logs: string[];
  events: RunEvent[];
  artifacts: ArtifactRecord[];
  cancelRequestedAt?: string;
  managerRating?: number; // 1-5 manager quality rating
  managerFeedback?: string;
}

export interface TaskRecord {
  id: string;
  objective: string;
  inputs: string;
  agentId: string;
  runtimeId: string;
  runtimeType: RuntimeType;
  priority: TaskPriority;
  scheduleId?: string;
  latestRunId: string;
  createdAt: string;
}

export type ScheduleFrequency = 'once' | 'daily' | 'weekly' | 'hourly';

export interface ScheduleRecord {
  id: string;
  name: string;
  objective: string;
  inputs: string;
  agentId: string;
  runtimeId: string;
  priority: TaskPriority;
  frequency: ScheduleFrequency;
  runAt: string;
  timezone: string;
  enabled: boolean;
  nextOccurrenceAt: string;
  lastRunId?: string;
  lastTriggeredAt?: string;
  createdAt: string;
}

export interface AuditEvent {
  id: string;
  timestamp: string;
  actor: string;
  action: string;
  targetType: 'agent' | 'task' | 'run' | 'schedule' | 'runtime';
  targetId: string;
  details: string;
}

export type NavScreen = 'team' | 'roster' | 'work' | 'environments';

export type WorkCenterTab = 'current' | 'historical' | 'future';

export type AppMode = 'simulate' | 'local' | 'remote';
