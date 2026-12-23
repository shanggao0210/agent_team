import type { AgentDefinition, AgentLifecycle, RunRecord, RuntimeConnectivity, RuntimeInstance } from '../types/domain';

type ActiveRunState = 'queued' | 'running' | 'waiting' | 'cancelling';

export function isActiveRunState(state: RunRecord['state']): state is ActiveRunState {
  return (
    state === 'queued' ||
    state === 'running' ||
    state === 'waiting' ||
    state === 'cancelling'
  );
}

export function needsApproval(run: RunRecord) {
  const approval = run.dispatch?.approval;
  return run.state === 'waiting' && !!approval && !approval.consumed && approval.approved == null;
}

export function isRunnerReady(runtime?: RuntimeInstance) {
  if (!runtime?.isMvpSupported || runtime.connectivity !== 'online') return false;
  const { device } = runtime;
  return !device || (device.status === 'active' && !!device.profile?.ready && device.profile.shareReports);
}

export function canAssignTask(runtime?: RuntimeInstance) {
  // An approved paired device can accept queued work even while disconnected.
  if (!runtime?.isMvpSupported) return false;
  return runtime.device
    ? runtime.device.status === 'active' && !!runtime.device.profile?.shareReports
    : isRunnerReady(runtime);
}

export interface AgentStatus {
  lifecycle: AgentLifecycle;
  connectivity: RuntimeConnectivity;
  activity?: ActiveRunState | 'approval' | 'blocked' | 'available' | 'unready';
  lastIssue?: 'failed' | 'interrupted';
  activeRun?: RunRecord;
}

export function getAgentStatus(
  agent: Pick<AgentDefinition, 'lifecycle' | 'executionState'>,
  runtime?: RuntimeInstance,
  activeRun?: RunRecord,
  lastFinished?: RunRecord
): AgentStatus {
  const { lifecycle, executionState } = agent;
  const connectivity = runtime?.connectivity ?? 'unknown';
  const status: AgentStatus = { lifecycle, connectivity, activeRun };
  // A queued run can already be projected as running or waiting on the agent.
  if (activeRun && isActiveRunState(activeRun.state)) {
    status.activity = needsApproval(activeRun) ? 'approval' : activeRun.state;
  } else if (executionState === 'running' || executionState === 'waiting' || executionState === 'blocked') {
    status.activity = executionState;
  } else if (lifecycle === 'active' && connectivity === 'online') {
    status.activity = isRunnerReady(runtime) ? 'available' : 'unready';
  }
  const outcome = lastFinished?.state ?? executionState;
  if (outcome === 'failed' || outcome === 'interrupted') status.lastIssue = outcome;
  return status;
}

export function getTeamStatus(agents: AgentDefinition[], runtimes: RuntimeInstance[], runs: RunRecord[]) {
  const active = new Map<string, RunRecord>();
  const finished = new Map<string, RunRecord>();
  for (const run of runs) {
    const group = isActiveRunState(run.state) ? active : finished;
    const previous = group.get(run.agentId);
    if (previous) {
      // Prefer actionable work over a newer background run.
      if (needsApproval(previous) && !needsApproval(run)) continue;
      if (needsApproval(previous) === needsApproval(run) &&
          Date.parse(previous.endedAt ?? previous.startedAt) >= Date.parse(run.endedAt ?? run.startedAt)) continue;
    }
    group.set(run.agentId, run);
  }

  const agentStatuses: Record<string, AgentStatus> = {};
  const availableAgents: AgentDefinition[] = [];
  for (const agent of agents) {
    const run = active.get(agent.id);
    const runtimeId = run?.runtimeId ?? agent.defaultRuntimeId;
    const runtime = runtimes.find(rt => rt.id === runtimeId && rt.type === agent.runtimeType);
    const status = getAgentStatus(agent, runtime, run, finished.get(agent.id));
    agentStatuses[agent.id] = status;
    if (status.activity === 'available') availableAgents.push(agent);
  }
  return { agentStatuses, availableAgents };
}

export type PerformanceStanding =
  | 'top_performer'
  | 'reliable'
  | 'needs_coaching'
  | 'onboarding';

export interface AgentPerformance {
  totalRuns: number;
  completedRuns: number;
  failedRuns: number;
  cancelledRuns: number;
  activeRuns: number;
  deliveryRate: number | null; // 0-100, null when no terminal completed/failed runs
  avgDurationMs: number | null;
  artifactsDelivered: number;
  avgRating: number | null; // 1-5
  ratedRunCount: number;
  recentOutcomes: Array<{ runId: string; state: RunRecord['state']; startedAt: string }>;
  standing: PerformanceStanding;
  standingLabel: string;
  strengths: string[];
  watchouts: string[];
}

export function formatDuration(ms: number | null): string {
  if (ms === null || Number.isNaN(ms)) return '—';
  const totalSec = Math.max(1, Math.round(ms / 1000));
  if (totalSec < 60) return `${totalSec}s`;
  const mins = Math.floor(totalSec / 60);
  const secs = totalSec % 60;
  if (mins < 60) return secs > 0 ? `${mins}m ${secs}s` : `${mins}m`;
  const hrs = Math.floor(mins / 60);
  const remMins = mins % 60;
  return `${hrs}h ${remMins}m`;
}

export function computeAgentPerformance(
  agent: AgentDefinition,
  allRuns: RunRecord[]
): AgentPerformance {
  const agentRuns = allRuns
    .filter((r) => r.agentId === agent.id)
    .sort((a, b) => new Date(b.startedAt).getTime() - new Date(a.startedAt).getTime());

  const completed = agentRuns.filter((r) => r.state === 'completed');
  const failed = agentRuns.filter((r) => r.state === 'failed' || r.state === 'interrupted');
  const cancelled = agentRuns.filter((r) => r.state === 'cancelled');
  const active = agentRuns.filter(
    (r) => r.state === 'queued' || r.state === 'running' || r.state === 'waiting' || r.state === 'cancelling'
  );

  const decisiveCount = completed.length + failed.length;
  const deliveryRate =
    decisiveCount > 0 ? Math.round((completed.length / decisiveCount) * 100) : null;

  const durations = completed
    .filter((r) => r.endedAt)
    .map((r) => Math.max(1000, new Date(r.endedAt!).getTime() - new Date(r.startedAt).getTime()));
  const avgDurationMs =
    durations.length > 0
      ? Math.round(durations.reduce((acc, d) => acc + d, 0) / durations.length)
      : null;

  const artifactsDelivered = agentRuns.reduce((sum, r) => sum + r.artifacts.length, 0);

  const ratedRuns = agentRuns.filter((r) => typeof r.managerRating === 'number');
  const avgRating =
    ratedRuns.length > 0
      ? Number(
          (
            ratedRuns.reduce((sum, r) => sum + (r.managerRating ?? 0), 0) / ratedRuns.length
          ).toFixed(1)
        )
      : null;

  const recentOutcomes = agentRuns
    .slice(0, 7)
    .reverse()
    .map((r) => ({ runId: r.id, state: r.state, startedAt: r.startedAt }));

  let standing: PerformanceStanding = 'onboarding';
  let standingLabel = 'Onboarding';

  if (decisiveCount === 0) {
    standing = 'onboarding';
    standingLabel = 'Onboarding';
  } else if (
    (deliveryRate ?? 0) >= 90 &&
    completed.length >= 2 &&
    (avgRating === null || avgRating >= 4.2)
  ) {
    standing = 'top_performer';
    standingLabel = 'Exceeds Expectations';
  } else if ((deliveryRate ?? 0) >= 70 && (avgRating === null || avgRating >= 3.2)) {
    standing = 'reliable';
    standingLabel = 'Meets Expectations';
  } else {
    standing = 'needs_coaching';
    standingLabel = 'Needs Coaching';
  }

  const strengths: string[] = [];
  const watchouts: string[] = [];

  if (deliveryRate !== null && deliveryRate >= 90 && completed.length >= 2) {
    strengths.push(`High delivery reliability (${deliveryRate}% across ${decisiveCount} runs).`);
  }
  if (avgRating !== null && avgRating >= 4.5) {
    strengths.push(`Consistently rated ${avgRating}/5 on output quality.`);
  }
  if (artifactsDelivered >= 2) {
    strengths.push(`Produced ${artifactsDelivered} structured deliverables ready to share.`);
  }
  if (avgDurationMs !== null && avgDurationMs <= 120_000) {
    strengths.push(`Fast average turnaround (${formatDuration(avgDurationMs)} per task).`);
  }

  if (failed.length > 0) {
    watchouts.push(
      `${failed.length} failed run${failed.length > 1 ? 's' : ''} — inspect error logs or refine instructions/tool scope.`
    );
  }
  if (avgRating !== null && avgRating < 3.5) {
    watchouts.push(`Average quality rating is ${avgRating}/5 — consider updating system instructions.`);
  }
  if (decisiveCount === 0) {
    watchouts.push('No completed runs yet — assign a starter brief to establish a baseline.');
  }

  return {
    totalRuns: agentRuns.length,
    completedRuns: completed.length,
    failedRuns: failed.length,
    cancelledRuns: cancelled.length,
    activeRuns: active.length,
    deliveryRate,
    avgDurationMs,
    artifactsDelivered,
    avgRating,
    ratedRunCount: ratedRuns.length,
    recentOutcomes,
    standing,
    standingLabel,
    strengths,
    watchouts,
  };
}
