import assert from 'node:assert/strict';
import test from 'node:test';
import { agentIndicators } from '../src/components/agentIndicators.ts';
import { canAssignTask, computeAgentPerformance, formatRelative, getTeamStatus, isRunnerReady, needsApproval, needsInput, standupActivity } from '../src/utils/performance.ts';

const agent = { id: 'a', lifecycle: 'active', executionState: 'idle', runtimeType: 'local_pc', defaultRuntimeId: 'pc' };
const runner = { id: 'pc', type: 'local_pc', connectivity: 'online', isMvpSupported: true };
const failed = { agentId: 'a', runtimeId: 'pc', state: 'failed', endedAt: '2026-04-01T09:00:00Z' };

test('watching unlocks only the current Standup activity and never hides a final result', () => {
  const run = { state: 'running', events: [{ id: 'start', type: 'started' }] };
  const first = standupActivity(run);
  assert.equal(first.canRead, false);
  assert.equal(standupActivity(run, first.update).canRead, true);
  const read = { ...run, standupActivityRead: first.update };
  assert.equal(standupActivity({ ...read, revision: 'renewed' }).read, true);
  const progress = { ...read, events: [...run.events, { id: 'progress', type: 'message' }] };
  assert.equal(standupActivity(progress, first.update).read, false);
  assert.equal(standupActivity(progress, first.update).canRead, false);
  assert.equal(standupActivity({ ...read, state: 'completed' }), undefined);
});

test('a Stop attempt alone does not unlock the update; an accepted cancellation request does', () => {
  const attempt = { state: 'cancelling', cancelRequestedAt: '2026-04-01T10:00:00Z',
    events: [{ id: 'start', type: 'started' }], standupActivityRead: 'running:start' };
  assert.equal(standupActivity(attempt).read, false);
  assert.equal(standupActivity(attempt).canRead, false);
  const accepted = { ...attempt, events: [...attempt.events, { id: 'stop', type: 'cancel_requested' }] };
  assert.equal(standupActivity(accepted).canRead, true);
  assert.equal(standupActivity({ ...accepted, events: [...accepted.events, { id: 'next', type: 'message' }] }).canRead, false);
});

test('pending decisions cannot be cleared by watching, but approval and rejection unlock their updates', () => {
  const waiting = { state: 'waiting', events: [{ id: 'request', type: 'approval_requested' }],
    dispatch: { approval: { consumed: false, approved: null } } };
  assert.equal(standupActivity(waiting, 'waiting:request'), undefined);
  for (const approved of [true, false]) {
    const decided = { ...waiting, dispatch: { approval: { consumed: false, approved } },
      events: [...waiting.events, { id: 'decision', type: approved ? 'approval_approved' : 'approval_rejected' }] };
    const activity = standupActivity(decided);
    assert.equal(activity.canRead, true);
    assert.equal(activity.decision, approved);
    assert.equal(standupActivity({ ...decided, events: [...decided.events, { id: 'later', type: 'message' }] }).canRead, false);
    const resumed = { ...decided, state: 'running', dispatch: { approval: { consumed: true, approved } },
      standupActivityRead: activity.update, events: [...decided.events, { id: 'ack', type: 'approval_consumed' }] };
    assert.equal(standupActivity(resumed).canRead, true);
    assert.equal(standupActivity({ ...resumed, events: [...resumed.events, { id: 'next', type: 'message' }] }).canRead, false);
    assert.equal(standupActivity({ ...waiting, standupActivityRead: activity.update }), undefined);
  }
});

test('only the outstanding question requires input, takes priority and stays in standup until answered', () => {
  const older = { answered: true, answer: 'All', consumed: true };
  const current = { answer: null, consumed: false };
  const run = { agentId: 'a', runtimeId: 'pc', state: 'waiting', startedAt: '2026-04-01T10:00:00Z',
    events: [{ id: 'q', type: 'clarification_requested' }],
    dispatch: { approval: { approved: true, consumed: true }, clarifications: [older, current] } };
  const newer = { ...run, state: 'running', startedAt: '2026-04-01T10:01:00Z' };
  assert.equal(needsInput(run), true);
  assert.equal(needsApproval(run), false);
  assert.equal(standupActivity(run, 'waiting:q'), undefined);
  for (const runs of [[newer, run], [run, newer]]) {
    assert.equal(getTeamStatus([agent], [runner], runs).agentStatuses.a.activity, 'clarification');
  }
  assert.equal(needsInput({ ...run, state: 'blocked' }), false);
  assert.equal(needsInput({ ...run, state: 'cancelling' }), false);
  current.answer = 'Summary';
  assert.equal(needsInput(run), false);
  assert.equal(getTeamStatus([agent], [runner], [run, newer]).agentStatuses.a.activeRun, newer);
  assert.equal(standupActivity(run, 'waiting:q').canRead, true);
});

test('performance distinguishes delivery issues from poorly rated successful runs', () => {
  const completed = { ...failed, state: 'completed', managerRating: 3, artifacts: [] };
  const interrupted = { ...completed, state: 'interrupted' };
  const delivery = computeAgentPerformance(agent, [completed, interrupted]);
  assert.equal(delivery.standingLabel, 'Low success rate');
  assert.equal(delivery.deliveryRate, 50);
  const quality = computeAgentPerformance(agent, [completed, { ...completed, state: 'cancelled' }]);
  assert.equal(quality.standingLabel, 'Low average rating');
  assert.equal(quality.deliveryRate, 100);
});

test('relative times tolerate clock skew and distinguish a recent heartbeat from a missed minute', () => {
  const last = Date.parse(failed.endedAt);
  assert.equal(formatRelative(failed.endedAt, last - 1000), '0s ago');
  assert.equal(formatRelative(failed.endedAt, last + 59000), '59s ago');
  assert.equal(formatRelative(failed.endedAt, last + 60000), '1m ago');
});

test('a failure is historical, even when the agent is idle or the runner is offline', () => {
  const online = getTeamStatus([agent], [runner], [failed]);
  assert.deepEqual(online.availableAgents, [agent]);
  assert.deepEqual(agentIndicators(online.agentStatuses.a, true), ['available', 'failed']);

  const offline = getTeamStatus([agent], [{ ...runner, connectivity: 'offline' }], [failed]);
  assert.deepEqual(offline.availableAgents, []);
  assert.deepEqual(agentIndicators(offline.agentStatuses.a, true), ['offline', 'failed']);
});

test('a blocked run counts as undelivered, not a failure or an occupied agent', () => {
  const blocked = { ...failed, state: 'blocked', artifacts: [] };
  const team = getTeamStatus([agent], [runner], [blocked]);
  assert.deepEqual(team.availableAgents, [agent]);
  assert.deepEqual(agentIndicators(team.agentStatuses.a, true), ['available', 'last_blocked']);
  const perf = computeAgentPerformance(agent, [blocked, { ...blocked, state: 'completed' }]);
  assert.equal(perf.deliveryRate, 50);
  assert.equal(perf.blockedRuns, 1);
  assert.equal(perf.failedRuns, 0);
  assert.equal(perf.activeRuns, 0);
});

test('the latest finished run supersedes stale failure state regardless of snapshot order', () => {
  const completed = { ...failed, state: 'completed', startedAt: '2026-04-01T08:00:00Z', endedAt: '2026-04-01T09:15:00Z' };
  const stale = { ...agent, executionState: 'failed' };
  const team = getTeamStatus([stale], [runner], [completed, { ...failed, startedAt: '2026-04-01T08:50:00Z' }]);
  assert.equal(team.agentStatuses.a.lastFinished, completed);
  assert.deepEqual(agentIndicators(team.agentStatuses.a, true), ['available']);
});

test('private delegated runners are ready without weakening managed readiness checks', () => {
  for (const delegated of [false, true]) {
    const pc = { ...runner, device: { status: 'active', profile: { ready: true, shareReports: false, delegated } } };
    assert.equal(canAssignTask(pc), delegated);
    assert.equal(isRunnerReady(pc), delegated);
    pc.device.status = 'disabled';
    assert.equal(canAssignTask(pc), false);
    assert.equal(isRunnerReady(pc), false);
  }
});

test('queued work on an offline paired runner is not running or available', () => {
  const paired = {
    ...runner, connectivity: 'offline', device: { status: 'active', profile: { shareReports: true } },
  };
  const queued = { agentId: 'a', runtimeId: 'pc', state: 'queued' };
  const team = getTeamStatus([{ ...agent, executionState: 'running' }], [paired], [queued]);
  assert.equal(canAssignTask(paired), true);
  assert.deepEqual(team.availableAgents, []);
  assert.deepEqual(agentIndicators(team.agentStatuses.a, true), ['offline', 'queued']);
});

test('a pending decision takes priority over newer work, but acknowledged decisions do not', () => {
  const waiting = { agentId: 'a', runtimeId: 'pc', state: 'waiting', startedAt: '2026-04-01T10:00:00Z' };
  const pending = { ...waiting, dispatch: { approval: { approved: null, consumed: false } } };
  const newer = { ...waiting, state: 'running', startedAt: '2026-04-01T10:01:00Z' };
  for (const runs of [[pending, newer], [newer, pending]]) {
    const team = getTeamStatus([agent], [runner], runs);
    assert.equal(team.agentStatuses.a.activity, 'approval');
    assert.equal(team.agentStatuses.a.activeRun, pending);
  }
  const approved = { ...waiting, dispatch: { approval: { approved: true } } };
  assert.equal(getTeamStatus([agent], [runner], [approved]).agentStatuses.a.activity, 'waiting');
});
