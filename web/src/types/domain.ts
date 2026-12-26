export type AgentLifecycle = 'draft' | 'active' | 'paused' | 'archived';

export type RuntimeConnectivity = 'online' | 'offline' | 'unknown';

export type ExecutionState = 'idle' | 'running' | 'waiting' | 'blocked' | 'failed';

export type RunState =
  | 'queued'
  | 'running'
  | 'waiting'
  | 'cancelling'
  | 'completed'
  | 'blocked'
  | 'interrupted'
  | 'failed'
  | 'cancelled';

export type RuntimeType = 'local_pc' | 'devbox' | 'hosted_simulator' | 'agenthive' | 'scout';

export interface PairRequest {
  type: 'local_pc' | 'devbox';
  name: string;
  maxConcurrentRuns: number;
  runTimeoutMinutes: number;
}

export interface PairInvitation {
  runtimeId: string;
  code: string;
  expiresAt: string;
}

export type DeviceAction = 'approve' | 'enable' | 'disable' | 'revoke' | 'delegate' | 'delegate-shared' | 'work-center';

export interface RunnerDevice {
  status: 'invited' | 'pending' | 'active' | 'disabled' | 'revoked' | 'expired';
  pairUntil: string;
  fingerprint?: string;
  trustedRepositories?: string[];
  profile?: {
    workspaces: string[];
    allowRead: boolean;
    allowWrite?: boolean;
    executionProfile?: string;
    delegated?: boolean;
    workCenter?: boolean;
    actions?: string[];
    managedTools?: string[] | null;
    supportsMemory?: boolean;
    executionProtocol?: RunnerExecutionProtocol;
    scratchReportDays?: number;
    dependencies?: { name: 'dotnet' | 'node' | 'npm' | 'pwsh' | 'powershell' | 'gh' | 'git' | 'az'; status: 'found' | 'missing' }[];
    discoverRepositories?: boolean;
    repositories?: {
      alias: string;
      provider: 'github' | 'azure_devops';
      actions: string[];
      identity?: string;
      baseBranch?: string;
      hasOverride?: boolean;
    }[];
    shareReports: boolean;
    platform: string;
    agencyVersion: string;
    ready: boolean;
  };
}

export type AvatarStyle = 'analyst' | 'coordinator' | 'ops' | 'builder' | 'monogram';

export type TaskPriority = 'low' | 'normal' | 'high';

export type EventType =
  | 'queued'
  | 'started'
  | 'step_started'
  | 'message'
  | 'tool_called'
  | 'artifact_created'
  | 'cancel_requested'
  | 'approval_requested'
  | 'approval_approved'
  | 'approval_rejected'
  | 'approval_consumed'
  | 'clarification_requested'
  | 'clarification_answered'
  | 'clarification_consumed'
  | 'interrupted'
  | 'blocked'
  | 'completed'
  | 'failed'
  | 'cancelled';

export interface ToolOption {
  id: string;
  name: string;
  category: 'filesystem' | 'git' | 'shell' | 'ado' | 'web' | 'skill' | 'mcp';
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

export type MemoryKind = 'experience' | 'semantic' | 'procedural' | 'preference';
export interface MemoryRevision {
  text: string;
  kind: MemoryKind;
  project: string;
  updatedAt: string;
}
export interface AgentMemory extends MemoryRevision {
  id: string;
  pinned: boolean;
  sourceRunIds: string[];
  revisions: MemoryRevision[];
  lessonId?: string;
  reviewAfter?: string;
  needsReview?: boolean;
}
export interface Lesson {
  id: string;
  origin: 'coaching' | 'feedback' | 'failure' | 'repeated success';
  text: string;
  project: string;
  updatedAt: string;
  sourceRunIds: string[];
  automatic: boolean;
}
export interface ConversationTurn {
  id: string;
  question: string;
  createdAt: string;
  evidenceIds: string[];
  answer?: string;
  accurate?: boolean;
}
export interface AgentNotebook {
  revision: string;
  entries: AgentMemory[];
  threads: { id: string; turns: ConversationTurn[] }[];
  lessons?: Lesson[];
}
export type NotebookChange =
  | { action: 'save'; id?: string; lessonId?: string; text: string; kind: MemoryKind; project: string; pinned: boolean; sourceRunIds: string[] }
  | { action: 'pin'; id: string; pinned: boolean }
  | { action: 'forget' | 'deleteThread' | 'synthesize' | 'dismiss'; id: string }
  | { action: 'rateAnswer'; id: string; accurate: boolean }
  | { action: 'ask'; id?: string; text: string };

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
  demoNotebook?: AgentNotebook & { forgotten: string[] };
  createdAt: string;
  updatedAt: string;
}

export type RunnerConnectionMode = 'direct' | 'outbound_pairing' | 'local_bff';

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
  device?: RunnerDevice;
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

export interface ActionRequest {
  repository?: string;
  attempt: { runId: string; attemptId: string };
  number: number;
  tool: string;
  description: string;
  details?: string;
  digest: string;
}

export interface RunApproval {
  request: ActionRequest;
  expiresAt: string;
  approved?: boolean | null;
  consumed: boolean;
}

export interface RunClarification {
  request: {
    attempt: ActionRequest['attempt'];
    number: number;
    question: string;
    choices: string[];
    expiresAt: string;
  };
  answer?: string | null;
  consumed: boolean;
}

export type StandupReadItem = 'result' | 'follow-up' | { activity: string };

export interface RunRecord {
  id: string;
  dispatch?: {
    queueUntil: string;
    attemptId?: string;
    leaseUntil?: string;
    sequence: number;
    approval?: RunApproval;
    clarifications?: RunClarification[];
    localReportOnly?: boolean;
    delegated?: boolean;
  };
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
  standupResultRead?: boolean;
  standupFollowUpRead?: boolean;
  standupActivityRead?: string;
  logs: string[];
  events: RunEvent[];
  artifacts: ArtifactRecord[];
  cancelRequestedAt?: string;
  managerRating?: number; // 1-5 manager quality rating
  managerFeedback?: string;
  reviewedAt?: string;
  retryOf?: string;
  passedChecks?: string[];
  memoryUsed?: Pick<AgentMemory, 'id' | 'kind' | 'sourceRunIds'>[];
}

export interface TaskRecord {
  id: string;
  repositoryBinding?: string;
  delegatedReport?: 'local' | 'shared';
  workspace?: string;
  repositories?: string[];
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
  repositoryBinding?: string;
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

export type WorkCenterTab = 'active' | 'history' | 'scheduled';

export type AppMode = 'simulate' | 'local' | 'remote';
