import type {
  AgentDefinition,
  AuditEvent,
  AvatarStyle,
  RunRecord,
  RuntimeInstance,
  RuntimeType,
  ScheduleRecord,
  TaskRecord,
  ToolOption,
} from '../types/domain';

export const LOCAL_TASK_PATH = 'D:\\Workspace\\Code\\agent_team';
export const HOSTED_TASK_EXAMPLE = {
  objective: 'e.g., Summarize the sample results in a report',
  context: 'e.g., 3 items completed, 1 blocked',
};

export const RUNTIME_TYPE_LABELS: Record<RuntimeType, string> = {
  hosted_simulator: 'Hosted simulator',
  local_pc: 'Local PC',
  devbox: 'Dev Box',
  agenthive: 'AgentHive',
  scout: 'Microsoft Scout',
};

export const AVATAR_STYLE_OPTIONS: Array<{ id: AvatarStyle; label: string }> = [
  { id: 'analyst', label: 'Analyst' },
  { id: 'coordinator', label: 'Coordinator' },
  { id: 'builder', label: 'Builder' },
  { id: 'ops', label: 'Ops Specialist' },
  { id: 'monogram', label: 'Monogram' },
];

export const ACCENT_COLORS = [
  { hex: '#0d9488', label: 'Teal' },
  { hex: '#2563eb', label: 'Cobalt' },
  { hex: '#7c3aed', label: 'Violet' },
  { hex: '#d97706', label: 'Amber' },
  { hex: '#db2777', label: 'Rose' },
  { hex: '#059669', label: 'Emerald' },
];

export const AVAILABLE_TOOLS: ToolOption[] = [
  {
    id: 'fs_read',
    name: 'Filesystem Read',
    category: 'filesystem',
    description: 'Read and search files anywhere on the local PC.',
    supportedInMvp: true,
  },
  {
    id: 'fs_write',
    name: 'Filesystem Write',
    category: 'filesystem',
    description: 'Create and edit files on the local PC.',
    supportedInMvp: true,
  },
  {
    id: 'git_read',
    name: 'Git Inspect',
    category: 'git',
    description: 'Run read-only git status, log, diff, and branch queries.',
    supportedInMvp: true,
  },
  {
    id: 'shell_exec',
    name: 'Local Shell (PowerShell)',
    category: 'shell',
    description: 'Execute local CLI commands via Copilot CLI wrapped by Agency.',
    supportedInMvp: true,
  },
  {
    id: 'ado_read',
    name: 'Azure DevOps Read',
    category: 'ado',
    description: 'Query ADO work items, sprints, and pull requests.',
    supportedInMvp: true,
  },
  {
    id: 'ado_write',
    name: 'Azure DevOps Write',
    category: 'ado',
    description: 'Create or update ADO work items and comments.',
    supportedInMvp: true,
  },
  {
    id: 'web_fetch',
    name: 'Web Fetch',
    category: 'web',
    description: 'Retrieve documentation and web pages.',
    supportedInMvp: true,
  },
];

const pairedLabels: Record<string, string> = {
  copilot_permission: 'Local Copilot permission', share_report: 'Share redacted workspace reports',
  build_project: 'Build project', run_tests: 'Run tests', run_lint: 'Run lint',
  git_commit: 'Commit edits', git_push: 'Publish branch', create_pr: 'Open pull request',
  deploy: 'Request GitHub deployment',
};

export function getToolLabel(toolId: string): string {
  const [kind, alias, name, access] = toolId.split(':');
  if (kind === 'skill') return `Skill: ${alias}`;
  if (kind === 'mcp') return `${alias} / ${name} · ${access === 'read' ? 'Read only' : 'Approval required'}`;
  if (toolId.startsWith('script:')) return `Script: ${toolId.slice(7)}`;
  return AVAILABLE_TOOLS.find((t) => t.id === toolId)?.name ?? pairedLabels[toolId] ?? toolId;
}

export function toolOptions(runtime?: RuntimeInstance): ToolOption[] {
  if (!runtime?.device) return AVAILABLE_TOOLS;
  const profile = runtime.device.profile;
  if (!profile) return [];
  const ids = [
    ...(profile.managedTools ?? []),
    ...(profile.allowRead ? ['fs_read', ...(profile.allowWrite ? ['fs_write'] : []), ...(profile.actions ?? [])] : []),
  ];
  return ids.map((id) => ({
    id, name: getToolLabel(id), supportedInMvp: true,
    category: id.startsWith('skill:') ? 'skill' : id.startsWith('mcp:') ? 'mcp'
      : id.startsWith('fs_') ? 'filesystem' : id.startsWith('git_') ? 'git' : 'shell',
    description: id.startsWith('skill:') ? 'Load local SKILL.md instructions only. No scripts or extra tool access.'
      : id.startsWith('mcp:') ? (id.split(':')[3] === 'read' ? 'MCP read using the runner account.'
        : 'MCP call requires one-time owner approval. Review arguments on the runner.')
      : id === 'fs_read' ? 'Read and search the selected workspace.'
      : id === 'fs_write' ? 'Create and edit text files in the workspace without prompting.'
      : id === 'git_read' ? 'Inspect local Git status and change statistics.'
      : ['build_project', 'run_tests', 'run_lint'].includes(id) ? 'Automatically run project code in the checkout with the runner user’s Windows permissions.'
      : id.startsWith('script:') ? 'Run a fixed native command in the task checkout after one-time owner approval.'
      : id === 'git_commit' ? 'Use a temporary checkout of committed HEAD, ignoring local edits. Only approved commits persist.'
      : 'Requires one-time owner approval in Work Center.',
  }));
}

const prerequisites: Record<string, string> = {
  git_commit: 'fs_write', git_push: 'git_commit', create_pr: 'git_push',
};

export function missingPrerequisite(id: string, grants: string[]) {
  return !isManagedTool(id) && id !== 'fs_read' && !grants.includes(prerequisites[id] ?? 'fs_read');
}

export function isManagedTool(id: string) {
  return id.startsWith('skill:') || id.startsWith('mcp:');
}

export function toggleTool(grants: string[], id: string, paired: boolean) {
  if (!grants.includes(id)) return [...grants, id];
  const remaining = grants.filter(t => t !== id);
  if (!paired) return remaining;
  return remaining.filter(t => {
    if (isManagedTool(t)) return true;
    while (t !== 'fs_read') {
      t = prerequisites[t] ?? 'fs_read';
      if (!remaining.includes(t)) return false;
    }
    return true;
  });
}

export const AGENT_TEMPLATES = [
  {
    id: 'tpl-repo-analyst',
    label: 'Repository Analyst',
    simulationPrompt: 'Simulate a repository review using sample code and commit history. Summarize the architecture and recent changes.',
    prompt:
      'Create a Repository Analyst agent that inspects local repositories, summarizes architecture and recent changes, and exports markdown reports.',
  },
  {
    id: 'tpl-ado-manager',
    label: 'ADO Manager',
    simulationPrompt: 'Simulate an Azure DevOps sprint review using sample work items. Flag blockers and summarize progress.',
    prompt:
      'Create an ADO Manager agent that reviews Azure DevOps sprint work items, flags blocked tasks, and prepares daily status updates.',
  },
  {
    id: 'tpl-ops-triage',
    label: 'Ops & Log Investigator',
    simulationPrompt: 'Simulate an incident investigation using sample logs. Summarize the timeline and suggest next steps.',
    prompt:
      'Create an Ops Investigator agent that scans local log files and command outputs to identify root causes and remediation steps.',
  },
];

export interface GeneratedAgentDraft {
  name: string;
  role: string;
  tagline: string;
  instructions: string;
  suggestedTools: string[];
  runtimeType: RuntimeType;
  accentColor: string;
  avatarStyle: AvatarStyle;
}

export function generateAgentDraftFromPrompt(prompt: string): GeneratedAgentDraft {
  const lower = prompt.toLowerCase();

  if (lower.includes('ado') || lower.includes('devops') || lower.includes('sprint')) {
    return {
      name: 'Alex · ADO Manager',
      role: 'Azure DevOps Sprint & Backlog Coordinator',
      tagline: 'Keeps sprints unblocked and prepares crisp daily status briefs.',
      instructions:
        'Review assigned Azure DevOps iterations, work items, and pull requests. Summarize blockers, stale items, and ownership gaps clearly with direct links and evidence. Never fabricate status or modify work items unless explicitly instructed.',
      suggestedTools: ['ado_read', 'fs_read'],
      runtimeType: 'local_pc',
      accentColor: '#2563eb',
      avatarStyle: 'coordinator',
    };
  }

  if (lower.includes('repo') || lower.includes('code') || lower.includes('git') || lower.includes('architecture')) {
    return {
      name: 'Nora · Repo Analyst',
      role: 'Codebase & Architecture Investigator',
      tagline: 'Maps repositories, traces changes, and writes clear technical briefs.',
      instructions:
        'Inspect local repositories on the PC using read-only filesystem and git tools. Summarize repository structure, key components, recent commits, and potential risks. Produce a structured Markdown report artifact.',
      suggestedTools: ['fs_read', 'git_read'],
      runtimeType: 'local_pc',
      accentColor: '#0d9488',
      avatarStyle: 'analyst',
    };
  }

  if (lower.includes('log') || lower.includes('ops') || lower.includes('incident') || lower.includes('triage')) {
    return {
      name: 'Sam · Ops Investigator',
      role: 'Diagnostics & Log Analysis Specialist',
      tagline: 'Turns noisy logs into root-cause timelines and concrete next steps.',
      instructions:
        'Examine local logs and diagnostic outputs to correlate errors, identify root causes, and list concrete verification steps. Preserve exact timestamps and file paths.',
      suggestedTools: ['fs_read', 'shell_exec'],
      runtimeType: 'local_pc',
      accentColor: '#d97706',
      avatarStyle: 'ops',
    };
  }

  const trimmed = prompt.trim();
  const shortTitle = trimmed
    ? trimmed
        .replace(/^(create|build|make)\s+(an?|the)\s+/i, '')
        .split(/[.!?\n]/)[0]
        .slice(0, 32)
        .trim()
    : 'Custom Teammate';

  return {
    name: shortTitle || 'Custom Teammate',
    role: 'General Engineering Teammate',
    tagline: 'Helps with research, workspace synthesis, and recurring checks.',
    instructions: trimmed
      ? `${trimmed}\n\nAlways verify facts directly from local files or tools, report truthful progress milestones, and link outputs as artifacts.`
      : 'Assist with engineering research, documentation, and local workspace analysis using only explicitly allowed tools.',
    suggestedTools: ['fs_read', 'git_read'],
    runtimeType: 'local_pc',
    accentColor: '#7c3aed',
    avatarStyle: 'builder',
  };
}

export function getInitials(name: string): string {
  const parts = name
    .trim()
    .split(/\s+/)
    .filter(Boolean);
  if (parts.length === 0) return 'AG';
  if (parts.length === 1) return parts[0].slice(0, 2).toUpperCase();
  return `${parts[0][0]}${parts[1][0]}`.toUpperCase();
}

const now = Date.now();
const minsAgo = (m: number) => new Date(now - m * 60_000).toISOString();
const hoursAhead = (h: number) => new Date(now + h * 3_600_000).toISOString();

export const INITIAL_RUNTIMES: RuntimeInstance[] = [
  {
    id: 'rt-local-primary',
    name: 'Local PC — Primary Runner',
    type: 'local_pc',
    engine: 'Copilot CLI wrapped by Agency',
    isMvpSupported: true,
    availabilityLabel: 'Browser simulation',
    connectivity: 'online',
    endpoint: 'Outbound pairing (WebSocket / SSE)',
    connectionMode: 'outbound_pairing',
    launcherCommand: 'agency copilot',
    executionProtocol: 'jsonl',
    defaultWorkingDir: 'D:\\Workspace\\Code',
    artifactDir: '%LOCALAPPDATA%\\AgentTeam\\artifacts',
    defaultModel: 'auto',
    mcpPolicy: 'explicit_only',
    disableAutoUpdate: true,
    sandboxShell: false,
    maxConcurrentRuns: 2,
    runTimeoutMinutes: 30,
    labels: ['windows', 'primary'],
    hostMetadata: {
      hostname: 'WORKSTATION-PC01',
      os: 'Windows 11 (arm64)',
      agencyVersion: '2026.12.14.5',
      copilotCliVersion: '1.0.124',
      authStatus: 'authenticated',
    },
    filesystemScope: 'Anywhere on local PC (subject to agent tool allowlist)',
    capabilities: [
      'Simulated tasks',
      'Event streaming',
      'Artifact export',
      'Cancellation',
      'Scheduled triggers',
    ],
    unsupportedCapabilities: ['Cross-type automatic migration'],
    lastHeartbeatAt: minsAgo(1),
  },
  {
    id: 'rt-devbox-future',
    name: 'DevBox Adapter',
    type: 'devbox',
    engine: 'Enrolled DevBox Runner',
    isMvpSupported: false,
    availabilityLabel: 'Post-MVP — Next Adapter Target',
    connectivity: 'offline',
    endpoint: 'Not connected',
    filesystemScope: 'Enrolled DevBox workspace (planned)',
    capabilities: ['Same-type multi-instance assignment (planned)'],
    unsupportedCapabilities: ['Not connected in MVP'],
  },
  {
    id: 'rt-agenthive-future',
    name: 'AgentHive Adapter',
    type: 'agenthive',
    engine: 'AgentHive Remote Runtime',
    isMvpSupported: false,
    availabilityLabel: 'Post-MVP — Later Target',
    connectivity: 'offline',
    endpoint: 'Not connected',
    filesystemScope: 'Remote repository sandbox (planned)',
    capabilities: ['Remote repository investigation (planned)'],
    unsupportedCapabilities: ['Not connected in MVP'],
  },
  {
    id: 'rt-scout-future',
    name: 'Microsoft Scout Adapter',
    type: 'scout',
    engine: 'Microsoft Scout Runtime',
    isMvpSupported: false,
    availabilityLabel: 'Post-MVP — Later Target',
    connectivity: 'offline',
    endpoint: 'Not connected',
    filesystemScope: 'Pending API & authorization discovery',
    capabilities: ['Discovery spike required'],
    unsupportedCapabilities: ['Not connected in MVP'],
  },
];

export const INITIAL_AGENTS: AgentDefinition[] = [
  {
    id: 'agent-repo-analyst',
    name: 'Maya',
    avatarInitials: 'MY',
    avatarStyle: 'analyst',
    accentColor: '#0d9488',
    role: 'Repo Analyst',
    teamGroup: 'Architecture & Code',
    tagline: 'Maps local codebases, tracks git history, and drafts crisp architecture briefs.',
    instructions:
      'Analyze local repositories, summarize key design documents and code structure, and produce a concise Markdown report artifact.',
    allowedTools: ['fs_read', 'git_read'],
    runtimeType: 'local_pc',
    defaultRuntimeId: 'rt-local-primary',
    lifecycle: 'active',
    executionState: 'idle',
    lastRunId: 'run-demo-001',
    lastActivityAt: minsAgo(18),
    currentVersion: 1,
    coachingNotes: [
      {
        id: 'cn-maya-1',
        createdAt: minsAgo(15),
        category: 'praise',
        text: 'Crisp, well-structured repository summary with accurate file links and zero fluff.',
      },
    ],
    versions: [
      {
        version: 1,
        createdAt: minsAgo(120),
        summary: 'Joined the squad after passing Local PC dry-run',
        name: 'Maya',
        role: 'Repo Analyst',
        instructions:
          'Analyze local repositories, summarize key design documents and code structure, and produce a concise Markdown report artifact.',
        allowedTools: ['fs_read', 'git_read'],
        runtimeType: 'local_pc',
        defaultRuntimeId: 'rt-local-primary',
      },
    ],
    createdAt: minsAgo(120),
    updatedAt: minsAgo(120),
  },
  {
    id: 'agent-ado-coord',
    name: 'Liam',
    avatarInitials: 'LM',
    avatarStyle: 'coordinator',
    accentColor: '#2563eb',
    role: 'ADO Sprint Coordinator',
    teamGroup: 'Sprint & Delivery',
    tagline: 'Keeps sprint backlogs organized, flags blockers, and prepares morning digests.',
    instructions:
      'Inspect Azure DevOps sprint items and local notes to prepare clear daily standup summaries and highlight unassigned or blocked tasks.',
    allowedTools: ['ado_read', 'fs_read'],
    runtimeType: 'local_pc',
    defaultRuntimeId: 'rt-local-primary',
    lifecycle: 'active',
    executionState: 'idle',
    lastRunId: 'run-liam-003',
    lastActivityAt: minsAgo(42),
    currentVersion: 1,
    coachingNotes: [
      {
        id: 'cn-liam-1',
        createdAt: minsAgo(35),
        category: 'coaching',
        text: 'Hit an ADO rate-limit failure on the previous sprint pull; add retry guidance and prioritize P0 blockers first.',
      },
    ],
    versions: [
      {
        version: 1,
        createdAt: minsAgo(90),
        summary: 'Joined the squad on Local PC runner',
        name: 'Liam',
        role: 'ADO Sprint Coordinator',
        instructions:
          'Inspect Azure DevOps sprint items and local notes to prepare clear daily standup summaries and highlight unassigned or blocked tasks.',
        allowedTools: ['ado_read', 'fs_read'],
        runtimeType: 'local_pc',
        defaultRuntimeId: 'rt-local-primary',
      },
    ],
    createdAt: minsAgo(90),
    updatedAt: minsAgo(90),
  },
  {
    id: 'agent-ops-investigator',
    name: 'Sam',
    avatarInitials: 'SM',
    avatarStyle: 'ops',
    accentColor: '#d97706',
    role: 'Ops & Log Investigator',
    teamGroup: 'Ops & Diagnostics',
    tagline: 'Scans local runner logs, correlates latency spikes, and builds root-cause timelines.',
    instructions:
      'Examine local runner diagnostics and Agency CLI logs to identify error spikes, correlate timestamps, and recommend concrete threshold or retry adjustments.',
    allowedTools: ['fs_read', 'shell_exec'],
    runtimeType: 'local_pc',
    defaultRuntimeId: 'rt-local-primary',
    lifecycle: 'active',
    executionState: 'running',
    currentTaskId: 'task-sam-002',
    lastRunId: 'run-sam-002',
    lastActivityAt: minsAgo(2),
    currentVersion: 1,
    coachingNotes: [
      {
        id: 'cn-sam-1',
        createdAt: minsAgo(55),
        category: 'goal',
        text: 'Baseline Agency runner retry latencies across daily batch runs and flag any timeout drift.',
      },
    ],
    versions: [
      {
        version: 1,
        createdAt: minsAgo(160),
        summary: 'Onboarded on Local PC with read-only log & shell diagnostics',
        name: 'Sam',
        role: 'Ops & Log Investigator',
        instructions:
          'Examine local runner diagnostics and Agency CLI logs to identify error spikes, correlate timestamps, and recommend concrete threshold or retry adjustments.',
        allowedTools: ['fs_read', 'shell_exec'],
        runtimeType: 'local_pc',
        defaultRuntimeId: 'rt-local-primary',
      },
    ],
    createdAt: minsAgo(160),
    updatedAt: minsAgo(160),
  },
];

const sampleReportContent = `# Local Repository Summary — agent_team

**Scanned Path:** \`D:\\Workspace\\Code\\agent_team\`  
**Runtime:** Local PC — Primary Runner (Copilot CLI wrapped by Agency)

## Key Documents Found
1. \`doc/Requirements.md\` — Product vision, P0–P2 requirements, browser-first UX, mandatory per-agent Teams identities.
2. \`doc/Technical Design.md\` — BFF + Orchestrator + Runtime Adapter architecture, runtime-type pinning policy, DevBox before AgentHive sequence.
3. \`doc/MVP Specification.md\` — Hosted web app MVP, no auth required, local runner only (Copilot CLI via Agency), full PC filesystem access.

## Repository Status
- Branch: \`main\` (clean working tree)
- Next milestone: Clickable UI prototype for the five primary MVP screens.
`;

const sampleDiagReport = `# Local Runner Diagnostics — Agency Gateway

**Scanned Path:** \`%LOCALAPPDATA%\\Agency\\logs\`  
**Runtime:** Local PC — Primary Runner

## Findings
- Analyzed 480 log entries from the past 2 hours.
- **14 transient HTTP 429 / retry backoff warnings** observed during batch ADO queries.
- Average Copilot CLI startup latency: **1.8s** (healthy).

## Recommended Action
Confirm whether exponential backoff max-wait should be raised from 4s to 10s for large sprint queries.
`;

export const INITIAL_TASKS: TaskRecord[] = [
  {
    id: 'task-sam-002',
    objective: 'Monitor active Copilot CLI gateway session and collect latency trace for retry tuning',
    inputs: 'Log stream: %LOCALAPPDATA%\\Agency\\logs\\runner-live.log',
    agentId: 'agent-ops-investigator',
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    priority: 'high',
    latestRunId: 'run-sam-002',
    createdAt: minsAgo(4),
  },
  {
    id: 'task-demo-001',
    objective: 'Summarize the local agent_team repository and list key specification documents',
    inputs: 'Target path: D:\\Workspace\\Code\\agent_team (read-only)',
    agentId: 'agent-repo-analyst',
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    priority: 'normal',
    latestRunId: 'run-demo-001',
    createdAt: minsAgo(20),
  },
  {
    id: 'task-sam-001',
    objective: 'Analyze Agency local runner logs for recent timeout spikes and summarize root causes',
    inputs: 'Log directory: %LOCALAPPDATA%\\Agency\\logs',
    agentId: 'agent-ops-investigator',
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    priority: 'normal',
    latestRunId: 'run-sam-001',
    createdAt: minsAgo(62),
  },
  {
    id: 'task-maya-002',
    objective: 'Check git commit history and document recent MVP scope decisions',
    inputs: 'Target path: D:\\Workspace\\Code\\agent_team\\doc',
    agentId: 'agent-repo-analyst',
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    priority: 'normal',
    latestRunId: 'run-maya-002',
    createdAt: minsAgo(95),
  },
  {
    id: 'task-maya-003',
    objective: 'Audit Technical Design adapter contracts against Product Requirements',
    inputs: 'Target path: D:\\Workspace\\Code\\agent_team\\doc',
    agentId: 'agent-repo-analyst',
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    priority: 'high',
    latestRunId: 'run-maya-003',
    createdAt: minsAgo(180),
  },
  {
    id: 'task-liam-001',
    objective: 'Draft morning standup summary of active sprint work items and unassigned bugs',
    inputs: 'Iteration: Current Sprint · Read-only ADO query',
    agentId: 'agent-ado-coord',
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    priority: 'normal',
    latestRunId: 'run-liam-001',
    createdAt: minsAgo(150),
  },
  {
    id: 'task-liam-002',
    objective: 'Compile weekly horizontal NPE buildout completion roll-up',
    inputs: 'Area path: IC3\\NPE Buildout',
    agentId: 'agent-ado-coord',
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    priority: 'high',
    latestRunId: 'run-liam-002',
    createdAt: minsAgo(85),
  },
  {
    id: 'task-liam-003',
    objective: 'Pull full cross-team dependency backlog across 18 ADO queries',
    inputs: 'Iteration: Sprint 42 · Broad query batch',
    agentId: 'agent-ado-coord',
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    priority: 'normal',
    latestRunId: 'run-liam-003',
    createdAt: minsAgo(45),
  },
];

export const INITIAL_RUNS: RunRecord[] = [
  {
    id: 'run-sam-002',
    taskId: 'task-sam-002',
    agentId: 'agent-ops-investigator',
    agentVersion: 1,
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    state: 'running',
    startedAt: minsAgo(4),
    logs: [
      `[${minsAgo(4)}] [orchestrator] Task task-sam-002 accepted; pinned runtime type: local_pc`,
      `[${minsAgo(4)}] [rt-local-primary] Agency launcher started Copilot CLI session for Sam v1`,
      `[${minsAgo(3)}] [tool:fs_read] Attached to %LOCALAPPDATA%\\Agency\\logs\\runner-live.log`,
      `[${minsAgo(2)}] [tool:shell_exec] Sampling gateway response latencies across active worker slots…`,
    ],
    events: [
      {
        id: 'evt-s2-1',
        runId: 'run-sam-002',
        sequence: 1,
        timestamp: minsAgo(4),
        type: 'queued',
        actor: 'orchestrator',
        summary: 'Task queued for Local PC — Primary Runner',
        rawPayload: { taskId: 'task-sam-002', priority: 'high' },
      },
      {
        id: 'evt-s2-2',
        runId: 'run-sam-002',
        sequence: 2,
        timestamp: minsAgo(4),
        type: 'started',
        actor: 'rt-local-primary',
        summary: 'Agency started Copilot CLI live diagnostic session',
        rawPayload: { engine: 'copilot-cli-via-agency', agentVersion: 1 },
      },
      {
        id: 'evt-s2-3',
        runId: 'run-sam-002',
        sequence: 3,
        timestamp: minsAgo(2),
        type: 'tool_called',
        actor: 'agent-ops-investigator',
        summary: 'Streaming runner latency telemetry and correlating HTTP 429 retry intervals',
        rawPayload: { tool: 'shell_exec', samplesCollected: 28 },
      },
    ],
    artifacts: [],
  },
  {
    id: 'run-demo-001',
    taskId: 'task-demo-001',
    agentId: 'agent-repo-analyst',
    agentVersion: 1,
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    state: 'completed',
    startedAt: minsAgo(20),
    endedAt: minsAgo(18),
    managerRating: 5,
    managerFeedback: 'Accurate, well-organized summary with a ready-to-share markdown report.',
    output:
      'Completed read-only summary of D:\\Workspace\\Code\\agent_team. Found 3 specification documents (Requirements, Technical Design, MVP Specification) and exported repo-summary.md.',
    logs: [
      `[${minsAgo(20)}] [orchestrator] Task task-demo-001 accepted; pinned runtime type: local_pc`,
      `[${minsAgo(20)}] [rt-local-primary] Agency launcher started Copilot CLI session`,
      `[${minsAgo(19)}] [tool:fs_read] Listed D:\\Workspace\\Code\\agent_team\\doc (3 files)`,
      `[${minsAgo(19)}] [tool:git_read] Checked git status and latest commit on main`,
      `[${minsAgo(18)}] [artifact] Saved repo-summary.md (${sampleReportContent.length} bytes)`,
      `[${minsAgo(18)}] [rt-local-primary] Run run-demo-001 reached terminal state: completed`,
    ],
    events: [
      {
        id: 'evt-001',
        runId: 'run-demo-001',
        sequence: 1,
        timestamp: minsAgo(20),
        type: 'queued',
        actor: 'orchestrator',
        summary: 'Task queued for Local PC — Primary Runner',
        rawPayload: { runtimeId: 'rt-local-primary', runtimeType: 'local_pc' },
      },
      {
        id: 'evt-002',
        runId: 'run-demo-001',
        sequence: 2,
        timestamp: minsAgo(20),
        type: 'started',
        actor: 'rt-local-primary',
        summary: 'Agency started Copilot CLI execution',
        rawPayload: { engine: 'copilot-cli-via-agency', agentVersion: 1 },
      },
      {
        id: 'evt-003',
        runId: 'run-demo-001',
        sequence: 3,
        timestamp: minsAgo(19),
        type: 'tool_called',
        actor: 'agent-repo-analyst',
        summary: 'Called fs_read on D:\\Workspace\\Code\\agent_team\\doc',
        rawPayload: { tool: 'fs_read', filesMatched: 3 },
      },
      {
        id: 'evt-004',
        runId: 'run-demo-001',
        sequence: 4,
        timestamp: minsAgo(19),
        type: 'tool_called',
        actor: 'agent-repo-analyst',
        summary: 'Called git_read to verify branch and HEAD status',
        rawPayload: { tool: 'git_read', branch: 'main', clean: true },
      },
      {
        id: 'evt-005',
        runId: 'run-demo-001',
        sequence: 5,
        timestamp: minsAgo(18),
        type: 'artifact_created',
        actor: 'rt-local-primary',
        summary: 'Created artifact repo-summary.md',
        rawPayload: { artifactId: 'art-demo-001', name: 'repo-summary.md' },
      },
      {
        id: 'evt-006',
        runId: 'run-demo-001',
        sequence: 6,
        timestamp: minsAgo(18),
        type: 'completed',
        actor: 'rt-local-primary',
        summary: 'Run completed successfully with 1 artifact',
        rawPayload: { exitCode: 0, artifacts: 1 },
      },
    ],
    artifacts: [
      {
        id: 'art-demo-001',
        runId: 'run-demo-001',
        name: 'repo-summary.md',
        mimeType: 'text/markdown',
        sizeBytes: sampleReportContent.length,
        createdAt: minsAgo(18),
        content: sampleReportContent,
      },
    ],
  },
  {
    id: 'run-liam-003',
    taskId: 'task-liam-003',
    agentId: 'agent-ado-coord',
    agentVersion: 1,
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    state: 'failed',
    startedAt: minsAgo(45),
    endedAt: minsAgo(42),
    managerRating: 3,
    errorMessage: 'Azure DevOps query batch exceeded rate limit on query 14/18 (HTTP 429).',
    logs: [
      `[${minsAgo(45)}] [rt-local-primary] Started ADO backlog scan for Sprint 42`,
      `[${minsAgo(43)}] [tool:ado_read] Completed 13/18 queries`,
      `[${minsAgo(42)}] [error] HTTP 429 Too Many Requests from ADO API; run stopped cleanly`,
    ],
    events: [
      {
        id: 'evt-l3-1',
        runId: 'run-liam-003',
        sequence: 1,
        timestamp: minsAgo(45),
        type: 'started',
        actor: 'rt-local-primary',
        summary: 'Started Sprint 42 cross-team dependency pull',
        rawPayload: { queriesPlanned: 18 },
      },
      {
        id: 'evt-l3-2',
        runId: 'run-liam-003',
        sequence: 2,
        timestamp: minsAgo(42),
        type: 'failed',
        actor: 'rt-local-primary',
        summary: 'Failed on query 14/18 due to Azure DevOps HTTP 429 rate limit',
        rawPayload: { status: 429, completedQueries: 13 },
      },
    ],
    artifacts: [],
  },
  {
    id: 'run-sam-001',
    taskId: 'task-sam-001',
    agentId: 'agent-ops-investigator',
    agentVersion: 1,
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    state: 'completed',
    startedAt: minsAgo(62),
    endedAt: minsAgo(59),
    managerRating: 4,
    output:
      'Analyzed 480 local Agency log entries and exported runner-diagnostics.md with root-cause timestamps.',
    attentionNote:
      '14 transient retry backoff warnings detected during batch ADO calls — confirm raising max-wait threshold from 4s to 10s.',
    logs: [
      `[${minsAgo(62)}] [rt-local-primary] Started Agency log scan`,
      `[${minsAgo(61)}] [tool:fs_read] Parsed 480 entries in %LOCALAPPDATA%\\Agency\\logs`,
      `[${minsAgo(60)}] [tool:shell_exec] Aggregated p50/p95 startup latencies (p50=1.8s, p95=3.4s)`,
      `[${minsAgo(59)}] [artifact] Saved runner-diagnostics.md (${sampleDiagReport.length} bytes)`,
      `[${minsAgo(59)}] [rt-local-primary] Run run-sam-001 completed cleanly`,
    ],
    events: [
      {
        id: 'evt-s1-1',
        runId: 'run-sam-001',
        sequence: 1,
        timestamp: minsAgo(62),
        type: 'started',
        actor: 'rt-local-primary',
        summary: 'Started local runner log inspection',
        rawPayload: { directory: '%LOCALAPPDATA%\\Agency\\logs' },
      },
      {
        id: 'evt-s1-2',
        runId: 'run-sam-001',
        sequence: 2,
        timestamp: minsAgo(61),
        type: 'tool_called',
        actor: 'agent-ops-investigator',
        summary: 'Parsed 480 log entries and isolated 14 retry warnings',
        rawPayload: { tool: 'fs_read', entriesParsed: 480, warnings: 14 },
      },
      {
        id: 'evt-s1-3',
        runId: 'run-sam-001',
        sequence: 3,
        timestamp: minsAgo(59),
        type: 'artifact_created',
        actor: 'rt-local-primary',
        summary: 'Created artifact runner-diagnostics.md',
        rawPayload: { artifactId: 'art-sam-001', name: 'runner-diagnostics.md' },
      },
      {
        id: 'evt-s1-4',
        runId: 'run-sam-001',
        sequence: 4,
        timestamp: minsAgo(59),
        type: 'completed',
        actor: 'rt-local-primary',
        summary: 'Completed log diagnostics with 1 threshold confirmation recommendation',
        rawPayload: { exitCode: 0, artifacts: 1 },
      },
    ],
    artifacts: [
      {
        id: 'art-sam-001',
        runId: 'run-sam-001',
        name: 'runner-diagnostics.md',
        mimeType: 'text/markdown',
        sizeBytes: sampleDiagReport.length,
        createdAt: minsAgo(59),
        content: sampleDiagReport,
      },
    ],
  },
  {
    id: 'run-liam-002',
    taskId: 'task-liam-002',
    agentId: 'agent-ado-coord',
    agentVersion: 1,
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    state: 'completed',
    startedAt: minsAgo(85),
    endedAt: minsAgo(82),
    managerRating: 4,
    output: 'Compiled weekly NPE horizontal roll-up across 24 services and flagged 3 stalled owners.',
    attentionNote: '3 NPE buildout services are stalled awaiting owner handoff approval.',
    logs: [
      `[${minsAgo(85)}] [rt-local-primary] Started NPE roll-up`,
      `[${minsAgo(82)}] [rt-local-primary] Exported npe-rollup.md`,
    ],
    events: [
      {
        id: 'evt-l2-1',
        runId: 'run-liam-002',
        sequence: 1,
        timestamp: minsAgo(82),
        type: 'completed',
        actor: 'rt-local-primary',
        summary: 'Shipped weekly NPE buildout roll-up report',
        rawPayload: { servicesScanned: 24 },
      },
    ],
    artifacts: [
      {
        id: 'art-liam-002',
        runId: 'run-liam-002',
        name: 'npe-rollup.md',
        mimeType: 'text/markdown',
        sizeBytes: 184,
        createdAt: minsAgo(82),
        content: '# Weekly NPE Buildout Roll-up\n\n- 21/24 services on track\n- 3 services awaiting owner handoff\n',
      },
    ],
  },
  {
    id: 'run-maya-002',
    taskId: 'task-maya-002',
    agentId: 'agent-repo-analyst',
    agentVersion: 1,
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    state: 'completed',
    startedAt: minsAgo(95),
    endedAt: minsAgo(94),
    managerRating: 5,
    output: 'Documented all 4 finalized MVP scope decisions from recent git commits.',
    logs: [`[${minsAgo(94)}] [rt-local-primary] Run run-maya-002 completed cleanly`],
    events: [
      {
        id: 'evt-m2-1',
        runId: 'run-maya-002',
        sequence: 1,
        timestamp: minsAgo(94),
        type: 'completed',
        actor: 'rt-local-primary',
        summary: 'Summarized recent git commits and MVP decisions',
        rawPayload: { commitsReviewed: 2 },
      },
    ],
    artifacts: [
      {
        id: 'art-maya-002',
        runId: 'run-maya-002',
        name: 'mvp-decisions.md',
        mimeType: 'text/markdown',
        sizeBytes: 162,
        createdAt: minsAgo(94),
        content: '# Finalized MVP Decisions\n\n- Hosted web app\n- No auth in MVP\n- Local PC runner only (Copilot CLI via Agency)\n',
      },
    ],
  },
  {
    id: 'run-liam-001',
    taskId: 'task-liam-001',
    agentId: 'agent-ado-coord',
    agentVersion: 1,
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    state: 'completed',
    startedAt: minsAgo(150),
    endedAt: minsAgo(148),
    managerRating: 4,
    output: 'Prepared morning standup brief covering 11 active work items and 2 unassigned P1 bugs.',
    attentionNote: '2 unassigned P1 bugs in the current sprint need an owner before tomorrow’s triage.',
    logs: [`[${minsAgo(148)}] [rt-local-primary] Run run-liam-001 completed cleanly`],
    events: [
      {
        id: 'evt-l1-1',
        runId: 'run-liam-001',
        sequence: 1,
        timestamp: minsAgo(148),
        type: 'completed',
        actor: 'rt-local-primary',
        summary: 'Delivered morning sprint standup brief',
        rawPayload: { itemsReviewed: 11 },
      },
    ],
    artifacts: [
      {
        id: 'art-liam-001',
        runId: 'run-liam-001',
        name: 'standup-brief.md',
        mimeType: 'text/markdown',
        sizeBytes: 148,
        createdAt: minsAgo(148),
        content: '# Morning Sprint Standup\n\n- 11 active items\n- 2 unassigned P1 bugs flagged for triage\n',
      },
    ],
  },
  {
    id: 'run-maya-003',
    taskId: 'task-maya-003',
    agentId: 'agent-repo-analyst',
    agentVersion: 1,
    runtimeId: 'rt-local-primary',
    runtimeType: 'local_pc',
    state: 'completed',
    startedAt: minsAgo(180),
    endedAt: minsAgo(178),
    managerRating: 4,
    output: 'Cross-checked Technical Design runtime contracts against Requirements; all P0 items aligned.',
    logs: [`[${minsAgo(178)}] [rt-local-primary] Run run-maya-003 completed cleanly`],
    events: [
      {
        id: 'evt-m3-1',
        runId: 'run-maya-003',
        sequence: 1,
        timestamp: minsAgo(178),
        type: 'completed',
        actor: 'rt-local-primary',
        summary: 'Completed design-vs-requirements alignment audit',
        rawPayload: { docsCompared: 2 },
      },
    ],
    artifacts: [],
  },
];

export const INITIAL_SCHEDULES: ScheduleRecord[] = [
  {
    id: 'sched-maya-once-001',
    name: 'Architecture Review Brief for Next Milestone',
    objective: 'Compile updated component boundaries and open design risks ahead of the architecture review',
    inputs: 'Path: D:\\Workspace\\Code\\agent_team\\doc',
    agentId: 'agent-repo-analyst',
    runtimeId: 'rt-local-primary',
    priority: 'high',
    frequency: 'once',
    runAt: hoursAhead(5).slice(0, 16),
    timezone: Intl.DateTimeFormat().resolvedOptions().timeZone || 'Local',
    enabled: true,
    nextOccurrenceAt: hoursAhead(5),
    createdAt: minsAgo(50),
  },
  {
    id: 'sched-liam-001',
    name: 'Morning Sprint Blocker & Unassigned Bug Sweep',
    objective: 'Query active sprint work items in smaller batches and highlight unassigned P0/P1 bugs',
    inputs: 'Iteration: Current Sprint · Batched ADO query',
    agentId: 'agent-ado-coord',
    runtimeId: 'rt-local-primary',
    priority: 'high',
    frequency: 'daily',
    runAt: '08:30',
    timezone: Intl.DateTimeFormat().resolvedOptions().timeZone || 'Local',
    enabled: true,
    nextOccurrenceAt: hoursAhead(13),
    lastRunId: 'run-liam-001',
    lastTriggeredAt: minsAgo(150),
    createdAt: minsAgo(130),
  },
  {
    id: 'sched-demo-001',
    name: 'Daily Morning Repo Check',
    objective: 'Inspect local agent_team repository for uncommitted changes and summarize recent commits',
    inputs: 'Path: D:\\Workspace\\Code\\agent_team',
    agentId: 'agent-repo-analyst',
    runtimeId: 'rt-local-primary',
    priority: 'normal',
    frequency: 'daily',
    runAt: '09:00',
    timezone: Intl.DateTimeFormat().resolvedOptions().timeZone || 'Local',
    enabled: true,
    nextOccurrenceAt: hoursAhead(14),
    lastRunId: 'run-demo-001',
    lastTriggeredAt: minsAgo(20),
    createdAt: minsAgo(110),
  },
  {
    id: 'sched-sam-001',
    name: 'Weekly Runner Health & Log Rotation Audit',
    objective: 'Audit Agency CLI log sizes, retry frequencies, and p95 startup timings across the week',
    inputs: 'Log directory: %LOCALAPPDATA%\\Agency\\logs',
    agentId: 'agent-ops-investigator',
    runtimeId: 'rt-local-primary',
    priority: 'normal',
    frequency: 'weekly',
    runAt: '18:00',
    timezone: Intl.DateTimeFormat().resolvedOptions().timeZone || 'Local',
    enabled: false,
    nextOccurrenceAt: hoursAhead(30),
    lastRunId: 'run-sam-001',
    lastTriggeredAt: minsAgo(62),
    createdAt: minsAgo(140),
  },
];

export const INITIAL_AUDIT_EVENTS: AuditEvent[] = [
  {
    id: 'aud-001',
    timestamp: minsAgo(120),
    actor: 'local-user',
    action: 'agent.activated',
    targetType: 'agent',
    targetId: 'agent-repo-analyst',
    details: 'Activated Repo Analyst v1 on Local PC (tools: fs_read, git_read)',
  },
  {
    id: 'aud-002',
    timestamp: minsAgo(20),
    actor: 'local-user',
    action: 'task.started',
    targetType: 'run',
    targetId: 'run-demo-001',
    details: 'Started task-demo-001 on rt-local-primary',
  },
];
