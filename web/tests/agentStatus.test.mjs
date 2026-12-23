import assert from 'node:assert/strict';
import test from 'node:test';
import { agentIndicators } from '../src/components/agentIndicators.ts';
import { canAssignTask, getTeamStatus } from '../src/utils/performance.ts';

const agent = { id: 'a', lifecycle: 'active', executionState: 'idle', runtimeType: 'local_pc', defaultRuntimeId: 'pc' };
const runner = { id: 'pc', type: 'local_pc', connectivity: 'online', isMvpSupported: true };
const failed = { agentId: 'a', runtimeId: 'pc', state: 'failed', endedAt: '2026-04-01T09:00:00Z' };

test('a failure is historical, even when the agent is idle or the runner is offline', () => {
  const online = getTeamStatus([agent], [runner], [failed]);
  assert.deepEqual(online.availableAgents, [agent]);
  assert.deepEqual(agentIndicators(online.agentStatuses.a, true), ['available', 'failed']);

  const offline = getTeamStatus([agent], [{ ...runner, connectivity: 'offline' }], [failed]);
  assert.deepEqual(offline.availableAgents, []);
  assert.deepEqual(agentIndicators(offline.agentStatuses.a, true), ['offline', 'failed']);
});

test('the latest finished run supersedes stale failure state regardless of snapshot order', () => {
  const completed = { ...failed, state: 'completed', endedAt: '2026-04-01T09:15:00Z' };
  const stale = { ...agent, executionState: 'failed' };
  const team = getTeamStatus([stale], [runner], [completed, failed]);
  assert.deepEqual(agentIndicators(team.agentStatuses.a, true), ['available']);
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
