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

export function currentClarification(run: RunRecord) {
  const last = run.dispatch?.clarifications?.at(-1);
  return run.state === 'waiting' && last && !last.consumed ? last : undefined;
}

export function needsInput(run: RunRecord) {
  const current = currentClarification(run);
  return !!current && current.answer == null;
}

function needsResponse(run: RunRecord) {
  return needsApproval(run) || needsInput(run);
}

export function standupActivity(run: RunRecord, watched?: string) {
  if (!isActiveRunState(run.state) || needsResponse(run)) return;
  const latest = run.events.at(-1);
  // Heartbeats change the dispatch revision but not the update shown in Standup.
  const update = `${run.state}:${latest?.id ?? ''}`;
  const decision = run.dispatch?.approval?.approved;
  const decided = decision != null && (latest?.type === 'approval_approved' ||
    latest?.type === 'approval_rejected' || latest?.type === 'approval_consumed');
  // Local adapters enter cancelling before they confirm Stop. Only paired runners
  // record an accepted request separately from the final cancellation result.
  const stopping = run.state === 'cancelling' && latest?.type === 'cancel_requested';
  return {
    update,
    read: run.standupActivityRead === update,
    canRead: watched === update || decided || stopping,
    decision: decided ? decision : undefined,
  };
}

export function isRunnerReady(runtime?: RuntimeInstance) {
  if (!runtime?.isMvpSupported || runtime.connectivity !== 'online') return false;
  const { device } = runtime;
  return !device || (device.status === 'active' && !!device.profile?.ready && (device.profile.shareReports || !!device.profile.delegated));
}

export function canAssignTask(runtime?: RuntimeInstance) {
  // An approved paired device can accept queued work even while disconnected.
  if (!runtime?.isMvpSupported) return false;
  return runtime.device
    ? runtime.device.status === 'active' && !!(runtime.device.profile?.shareReports || runtime.device.profile?.delegated)
    : isRunnerReady(runtime);
}

export interface AgentStatus {
  lifecycle: AgentLifecycle;
  connectivity: RuntimeConnectivity;
  activity?: ActiveRunState | 'approval' | 'clarification' | 'blocked' | 'available' | 'unready';
  lastIssue?: 'failed' | 'interrupted' | 'last_blocked';
  activeRun?: RunRecord;
  lastFinished?: RunRecord;
}

export function getAgentStatus(
  agent: Pick<AgentDefinition, 'lifecycle' | 'executionState'>,
  runtime?: RuntimeInstance,
  activeRun?: RunRecord,
  lastFinished?: RunRecord
): AgentStatus {
  const { lifecycle, executionState } = agent;
  const connectivity = runtime?.connectivity ?? 'unknown';
  const status: AgentStatus = { lifecycle, connectivity, activeRun, lastFinished };
  // A queued run can already be projected as running or waiting on the agent.
  if (activeRun && isActiveRunState(activeRun.state)) {
    status.activity = needsInput(activeRun) ? 'clarification' : needsApproval(activeRun) ? 'approval' : activeRun.state;
  } else if (executionState === 'running' || executionState === 'waiting' || executionState === 'blocked') {
    status.activity = executionState;
  } else if (lifecycle === 'active' && connectivity === 'online') {
    status.activity = isRunnerReady(runtime) ? 'available' : 'unready';
  }
  const outcome = lastFinished?.state ?? executionState;
  if (outcome === 'failed' || outcome === 'interrupted') status.lastIssue = outcome;
  if (lastFinished?.state === 'blocked') status.lastIssue = 'last_blocked';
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
      if (needsResponse(previous) && !needsResponse(run)) continue;
      if (needsResponse(previous) === needsResponse(run) &&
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
  | 'low_score'
  | 'onboarding';

export interface AgentPerformance {
  totalRuns: number;
  completedRuns: number;
  blockedRuns: number;
  failedRuns: number;
  cancelledRuns: number;
  activeRuns: number;
  deliveryRate: number | null; // 0-100, excluding active and cancelled runs
  avgDurationMs: number | null;
  artifactsDelivered: number;
  avgRating: number | null; // 1-5
  ratedRunCount: number;
  standing: PerformanceStanding;
  standingLabel: string;
  strengths: string[];
  watchouts: string[];
}

export function formatRelative(iso?: string, now = Date.now()): string {
  if (!iso) return 'Just joined';
  const seconds = Math.max(0, Math.floor((now - Date.parse(iso)) / 1000));
  if (seconds < 60) return `${seconds}s ago`;
  if (seconds < 3600) return `${Math.floor(seconds / 60)}m ago`;
  if (seconds < 86400) return `${Math.floor(seconds / 3600)}h ago`;
  return new Date(iso).toLocaleDateString();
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
  const agentRuns = allRuns.filter(r => r.agentId === agent.id);

  const completed = agentRuns.filter((r) => r.state === 'completed');
  const blocked = agentRuns.filter((r) => r.state === 'blocked');
  const failed = agentRuns.filter((r) => r.state === 'failed' || r.state === 'interrupted');
  const cancelled = agentRuns.filter((r) => r.state === 'cancelled');
  const active = agentRuns.filter(
    (r) => r.state === 'queued' || r.state === 'running' || r.state === 'waiting' || r.state === 'cancelling'
  );

  const decisiveCount = completed.length + blocked.length + failed.length;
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
    standing = 'low_score';
    standingLabel = (deliveryRate ?? 0) < 70 ? 'Low success rate' : 'Low average rating';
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

  if (blocked.length > 0) {
    watchouts.push(`${blocked.length} blocked run${blocked.length > 1 ? 's' : ''} — review the reports before retrying.`);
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
    blockedRuns: blocked.length,
    failedRuns: failed.length,
    cancelledRuns: cancelled.length,
    activeRuns: active.length,
    deliveryRate,
    avgDurationMs,
    artifactsDelivered,
    avgRating,
    ratedRunCount: ratedRuns.length,
    standing,
    standingLabel,
    strengths,
    watchouts,
  };
}
