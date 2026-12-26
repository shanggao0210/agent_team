import assert from 'node:assert/strict';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { createServer } from 'vite';
import { readApiResponse } from '../src/api/response.ts';
import { parseNavigation, runLink } from '../src/store/useNavigation.ts';
import { nextOccurrence, scheduleWeekday } from '../src/utils/schedule.ts';
import { getToolLabel, missingPrerequisite, toggleTool, toolOptions } from '../src/data/seed.ts';
import { workspaceLabel } from '../src/utils/workspace.ts';
import { changeDemoNotebook, demoNotebook, demoRecall, learningMetrics } from '../src/utils/notebook.ts';

test('automatic lessons require consecutive matching outcomes, not retries or another checkout', () => {
  const agent = { id: 'alex', currentVersion: 1 };
  const tasks = ['a', 'b', 'c'].map(id => ({ id, agentId: agent.id, runtimeId: 'local', objective: 'Prepare release',
    inputs: '', workspace: 'demo', repositories: ['app'], repositoryBinding: 'checkout-1' }));
  const runs = tasks.map((task, index) => ({
    ...task, id: `run-${task.id}`, taskId: task.id, state: 'completed', agentVersion: 1, artifacts: [],
    output: 'Not a trusted procedure.', endedAt: new Date(Date.now() - (3 - index) * 1000).toISOString(),
  }));
  const prior = runs.slice(0, 2);
  const recall = (history, changes = {}) => demoRecall(agent, history, tasks, { ...tasks[2], ...changes })
    .filter(m => m.id.startsWith('pattern:'));
  assert.equal(recall(prior).length, 1);
  assert.deepEqual(recall(prior)[0].sourceRunIds, ['run-b', 'run-a']);
  assert.doesNotMatch(demoNotebook(agent, prior, tasks).lessons[0].text, /Not a trusted/);
  for (const changes of [{ repositoryBinding: 'other' }, { objective: 'Release notes' }, { runtimeId: 'other' }])
    assert.deepEqual(recall(prior, changes), []);
  for (const changes of [{ state: 'failed' }, { state: 'blocked' }, { retryOf: 'run-a' }, { managerRating: 2 }, { agentVersion: 2 },
    { passedChecks: ['run_lint'] }, { managerFeedback: 'Wrong version' }])
    assert.deepEqual(recall([...prior, { ...runs[2], ...changes }]), []);
  const view = demoNotebook(agent, prior, tasks);
  agent.demoNotebook = changeDemoNotebook(agent, view, { action: 'dismiss', id: view.lessons[0].id }, () => 'revision');
  assert.deepEqual(recall(runs), []);
});

test('reviewed lessons retain provenance, pause after a contradiction and resume only after revalidation', () => {
  const agent = { id: 'alex', currentVersion: 1 };
  const task = { id: 'one', agentId: agent.id, runtimeId: 'pc', objective: 'Plan sprint', inputs: '' };
  const tasks = [task, { ...task, id: 'two' }];
  const run = { id: '1', taskId: task.id, agentId: agent.id, runtimeId: 'pc', agentVersion: 1,
    endedAt: new Date(Date.now() - 10000).toISOString(), state: 'completed', artifacts: [], managerRating: 2 };
  const runs = [run];
  const view = () => demoNotebook(agent, runs, tasks);
  const recalls = () => demoRecall(agent, runs, tasks, task).some(m => m.id === 'mem');
  assert.deepEqual(view().lessons, []);
  run.managerFeedback = 'Cite the work items.';
  const lesson = view().lessons[0];
  assert.equal(lesson.automatic, false);
  assert.equal(recalls(), false);
  const save = { action: 'save', kind: 'preference', project: '', pinned: true, sourceRunIds: ['1'], text: 'Link work items.' };
  const apply = change => { agent.demoNotebook = changeDemoNotebook(agent, view(), change, prefix => prefix); };
  assert.throws(() => apply({ ...save, lessonId: lesson.id, sourceRunIds: [] }), /evidence/);
  apply({ ...save, lessonId: lesson.id });
  assert.deepEqual(view().lessons, []);
  assert.equal(recalls(), true);
  const entry = agent.demoNotebook.entries[0];
  entry.updatedAt = new Date(Date.now() - 5000).toISOString();
  runs.push({ ...run, id: '2', taskId: 'two', endedAt: new Date(Date.now() - 1000).toISOString(), state: 'failed' });
  assert.equal(recalls(), false);
  apply({ ...save, id: 'mem', text: 'Check the links.' });
  assert.equal(recalls(), true);
  assert.deepEqual(agent.demoNotebook.entries[0].sourceRunIds, ['1']);
  agent.demoNotebook.entries[0].reviewAfter = '2001-01-01T00:00:00Z';
  assert.equal(recalls(), false);
});

test('learning metrics separate retries and only compare failures within a matching scope', () => {
  const task = { agentId: 'alex', runtimeId: 'pc', objective: 'Review', workspace: 'a' };
  const tasks = [task, { ...task, workspace: 'b' }, task, task].map((t, i) => ({ ...t, id: String(i) }));
  const runs = tasks.map((t, i) => ({ ...t, taskId: t.id, state: i === 3 ? 'completed' : 'failed',
    startedAt: new Date(1000 * i).toISOString(), retryOf: i === 3 ? '2' : undefined }));
  runs[2].managerRating = 2;
  runs[3].memoryUsed = [{ id: 'lesson' }];
  assert.deepEqual(learningMetrics(runs, tasks), {
    first: '0% (0/3)', repeated: '50% (1/2)', recall: '25% (1/4)', corrections: '100% (1/1)',
  });
});

test('asking about a failed run keeps follow-ups cited, and forgetting survives Browser Demo reload', () => {
  const agent = { id: 'alex' };
  const task = { id: 't', agentId: agent.id, runtimeId: 'pc', objective: 'Review Juniper', inputs: '' };
  const run = { ...task, taskId: task.id, id: 'r', startedAt: '2026-05-04T10:00:00Z', state: 'failed',
    errorMessage: 'Queue exceeded quota.', artifacts: [] };
  const view = () => demoNotebook(agent, [run, { ...run, id: 'borrowed', agentId: 'sam' }], [task]);
  let n = 0;
  function apply(change) {
    agent.demoNotebook = JSON.parse(JSON.stringify(changeDemoNotebook(agent, view(), change, prefix => `${prefix}-${++n}`)));
  }
  apply({ action: 'ask', text: 'Why did Juniper fail?' });
  const thread = view().threads[0].id;
  apply({ action: 'ask', id: thread, text: 'What happened then?' });
  assert.deepEqual(view().threads[0].turns.map(t => t.evidenceIds), [['run:r'], ['run:r']]);
  assert.match(view().entries[0].text, /exceeded quota/);
  apply({ action: 'forget', id: 'run:r' });
  assert.deepEqual(view().entries, []);
  assert.deepEqual(view().threads[0].turns[1].evidenceIds, []);
  apply({ action: 'ask', text: 'Why did Juniper fail?' });
  assert.deepEqual(view().threads[0].turns[0].evidenceIds, []);
  assert.equal(run.state, 'failed');
});

test('Browser Demo keeps scratch reports private and scopes even pinned experience to the same runner', () => {
  const agent = { id: 'alex' };
  const task = { id: 't', agentId: agent.id, runtimeId: 'pc', workspace: '@scratch', objective: 'Review Juniper', inputs: '' };
  const run = { ...task, taskId: task.id, id: 'r', startedAt: '2026-05-04T10:00:00Z', state: 'completed',
    output: 'PRIVATE output', artifacts: [{ runId: 'r', mimeType: 'text/markdown', content: 'PRIVATE report' }] };
  const view = demoNotebook(agent, [run], [task]);
  assert.doesNotMatch(view.entries[0].text, /PRIVATE/);
  const registered = demoNotebook(agent, [{ ...run, dispatch: { localReportOnly: true } }], [{ ...task, workspace: 'demo' }]);
  assert.doesNotMatch(registered.entries[0].text, /PRIVATE/);
  const shared = { ...task, delegatedReport: 'shared' };
  assert.match(demoNotebook(agent, [run], [shared]).entries[0].text, /PRIVATE report/);
  assert.doesNotMatch(demoNotebook(agent, [{ ...run, dispatch: { localReportOnly: true } }], [shared]).entries[0].text, /PRIVATE/);
  agent.demoNotebook = changeDemoNotebook(agent, view, { action: 'pin', id: 'run:r', pinned: true }, () => 'rev');
  const recall = overrides => demoRecall(agent, [run], [task], { ...task, ...overrides });
  assert.deepEqual(recall({}).map(m => m.id), ['run:r']);
  assert.deepEqual(recall({ runtimeId: 'box' }), []);
  assert.deepEqual(recall({ workspace: 'engineering' }), []);
});

test('managed grants survive removing native access and display their access levels', () => {
  const read = `mcp:boards:lookup:read:${'A'.repeat(64)}`;
  const write = `mcp:boards:update:approve:${'B'.repeat(64)}`;
  const skill = `skill:coordinator:${'C'.repeat(64)}`;
  const managedTools = [read, write, skill];
  const runtime = { device: { profile: { managedTools, allowRead: false } } };
  assert.deepEqual(toolOptions(runtime).map(t => t.id), managedTools);
  assert.equal(getToolLabel(read), 'boards / lookup · Read only');
  assert.equal(getToolLabel(write), 'boards / update · Approval required');
  assert.equal(getToolLabel(skill), 'Skill: coordinator');
  assert.ok(managedTools.every(id => !missingPrerequisite(id, [])));
  assert.deepEqual(toggleTool([...managedTools, 'fs_read', 'fs_write', 'git_commit'], 'fs_read', true), managedTools);
  assert.match(workspaceLabel({ workspace: '@scratch' }), /local report only/);
});

async function componentServer(t) {
  const vite = await createServer({
    root: fileURLToPath(new URL('..', import.meta.url)), configFile: false,
    server: { middlewareMode: true, hmr: false, watch: null }, optimizeDeps: { noDiscovery: true },
  });
  t.after(() => vite.close());
  return vite;
}

test('runner headers distinguish device type from status and only offer removal after expiry or revocation', async t => {
  const vite = await componentServer(t);
  const { PairedRunnerHeader } = await vite.ssrLoadModule('/src/components/PairedRunners.tsx');
  const header = (status, type, busy = false) => renderToStaticMarkup(createElement(PairedRunnerHeader, {
    runtime: { name: 'Engineering', type, device: { status }, connectivity: 'offline' },
    busyCount: 0, busy, onRemove() {},
  }));
  const expired = header('expired', 'local_pc');
  assert.match(expired, /Local PC/);
  assert.match(expired, /Expired/);
  assert.match(expired, /aria-label="Remove Engineering \(Local PC\)"/);
  assert.doesNotMatch(expired, /Last heartbeat/);
  const revoked = header('revoked', 'devbox', true);
  assert.match(revoked, /Dev Box/);
  assert.match(revoked, /Revoked/);
  assert.match(revoked, /<button[^>]*disabled/);
  for (const status of ['invited', 'pending', 'active', 'disabled']) {
    assert.doesNotMatch(header(status, 'devbox'), /Remove/);
  }
});

test('Work Center shows a blocked outcome and retains it as non-successful history', async t => {
  const vite = await componentServer(t);
  const { RunStateBadge } = await vite.ssrLoadModule('/src/components/StatusBadge.tsx');
  const task = { id: 't', agentId: 'a', runtimeId: 'pc', objective: 'Prepare release' };
  const run = { ...task, id: 'r', taskId: task.id, state: 'blocked', errorMessage: 'Missing access', artifacts: [] };
  const markup = renderToStaticMarkup(createElement(RunStateBadge, { run }));
  assert.match(markup, /Blocked/);
  assert.doesNotMatch(markup, /Failed|Completed/);
  assert.match(demoNotebook({ id: 'a' }, [run], [task]).entries[0].text, /blocked: Prepare release\nMissing access/);
  assert.equal(learningMetrics([run], [task]).first, '0% (0/1)');
});

test('clarification presents editable suggestions, acknowledgement, expiry and a distinct blocked retry', async t => {
  const vite = await componentServer(t);
  const { ClarificationForm } = await vite.ssrLoadModule('/src/components/ClarificationForm.tsx');
  const { RunStateBadge } = await vite.ssrLoadModule('/src/components/StatusBadge.tsx');
  const request = { question: 'Which scope?', choices: ['All', 'One <example>'], expiresAt: '2100-01-01T00:00:00Z' };
  const pending = { request, consumed: false };
  const render = (clarification, retry = false) => renderToStaticMarkup(createElement(ClarificationForm, {
    clarification, retry, onRespond() {},
  }));
  const run = { state: 'waiting', dispatch: { clarifications: [pending] } };
  assert.match(renderToStaticMarkup(createElement(RunStateBadge, { run })), /Waiting for your input/);
  const form = render(pending);
  assert.match(form, /Which scope\?.*All.*One &lt;example&gt;.*<textarea/);
  assert.match(form, /not permission.*private reports/);
  assert.match(form, /<button type="submit"[^>]*disabled.*Respond and continue/);
  const answered = render({ ...pending, answer: 'All' });
  assert.match(answered, /Answer sent/);
  assert.doesNotMatch(answered, /<textarea|<button/);
  const expired = { ...pending, request: { ...request, expiresAt: '2000-01-01T00:00:00Z' } };
  assert.doesNotMatch(render(expired), /<textarea|Respond and continue/);
  assert.match(render(expired, true), /Which scope\?.*Additional context.*Start linked retry/);
  assert.match(render(undefined, true), /original task.*<textarea.*Start linked retry/);
});

test('Work Center binds owner replies to the attempt and question and leaves ordinary retry bodyless', async t => {
  const vite = await componentServer(t);
  const { createApiClient } = await vite.ssrLoadModule('/src/api/client.ts');
  const api = createApiClient('/api');
  const calls = [];
  t.mock.method(globalThis, 'fetch', async (url, { method, body }) => {
    calls.push([method, url, body && JSON.parse(body)]);
    return new Response(null, { status: 204 });
  });
  const attempt = { runId: 'run-1', attemptId: 'attempt-1' };
  await api.answerClarification({ attempt, number: 2, question: 'Which scope?' }, 'All');
  await api.retryRun('run-1', 'Only active items');
  await api.retryRun('run-1');
  assert.deepEqual(calls, [
    ['POST', '/api/runs/run-1/clarification', { attempt, number: 2, answer: 'All' }],
    ['POST', '/api/runs/run-1/clarify-and-retry', { answer: 'Only active items' }],
    ['POST', '/api/runs/run-1/retry', undefined],
  ]);
});

test('Work Center shows the redacted operation in place and keeps classic verification for older requests', async t => {
  const vite = await componentServer(t);
  const { ApprovalReview } = await vite.ssrLoadModule('/src/pages/WorkCenterPage.tsx');
  const render = details => renderToStaticMarkup(createElement(ApprovalReview, { busy: false, onDecide() {}, approval: {
    request: { number: 1, tool: 'copilot_permission', description: 'Run a command', details, digest: 'abc' },
    expiresAt: '2026-12-26T10:00:00Z',
  } }));
  const preview = render('git push origin <topic>');
  assert.match(preview, /Run a command.*git push origin &lt;topic&gt;/);
  assert.match(preview, /<details>.*SHA-256: abc.*<\/details>/);
  assert.doesNotMatch(preview, /Verify the operation.*device/);
  assert.match(render(), /Verify the operation.*device/);
});

test('a submitted approval or rejection stays locked while the workspace still reports it pending', async t => {
  const vite = await componentServer(t);
  const { ApprovalReview } = await vite.ssrLoadModule('/src/pages/WorkCenterPage.tsx');
  const approval = {
    request: { number: 3, tool: 'copilot_permission', description: 'Read', digest: 'abc' },
    approved: null, expiresAt: '2100-01-01T00:00:00Z',
  };
  const render = (submitted, busy = false) => renderToStaticMarkup(createElement(ApprovalReview, {
    approval, submitted, busy, onDecide() {},
  }));
  assert.match(render(), /Reject #3.*Approve once · #3/);
  assert.equal(render(undefined, true).match(/<button[^>]+disabled/g)?.length, 2);
  for (const decision of [true, false]) {
    const receipt = render(decision);
    assert.match(receipt, decision ? /Approved #3/ : /Rejected #3/);
    assert.doesNotMatch(receipt, /<button|Expires|Verify the operation/);
  }
});

test('Work Center shares scratch by default with consent and preserves an explicitly private schedule', async t => {
  const vite = await componentServer(t);
  const { WorkspacePicker } = await vite.ssrLoadModule('/src/components/WorkspacePicker.tsx');
  const profile = { workspaces: ['team'], executionProfile: 'copilot:work-center', delegated: true, workCenter: true, shareReports: true };
  const render = (grants, schedule) => renderToStaticMarkup(createElement(WorkspacePicker, {
    runtime: { id: 'pc', name: 'PC', connectivity: 'online', device: { profile } }, grants, schedule,
  }));
  const consent = ['share_report'];
  const assigned = render(consent);
  assert.match(assigned, /name="workspace" value="@scratch"/);
  assert.match(assigned, /name="delegatedReport" value="shared"/);
  assert.match(assigned, /full redacted report/);
  assert.doesNotMatch(assigned, /Reports stay on the device/);
  assert.match(render([]), /name="delegatedReport" value="local"/);
  const saved = { id: 'daily', runtimeId: 'pc', workspace: 'team', delegatedReport: 'local', repositoryBinding: profile.executionProfile };
  assert.match(render(consent, saved), /name="delegatedReport" value="local"/);
  assert.match(render(consent, { ...saved, repositoryBinding: 'copilot:delegated' }), /type="checkbox" required/);
});

test('delegated workspaces ignore old grants and disclose report sharing before scheduling', async t => {
  const vite = await componentServer(t);
  const { WorkspacePicker } = await vite.ssrLoadModule('/src/components/WorkspacePicker.tsx');
  const { DelegatedPermissions } = await vite.ssrLoadModule('/src/components/DelegatedPermissions.tsx');
  const render = (shareReports, grants, schedule) => renderToStaticMarkup(createElement(WorkspacePicker, {
    runtime: { id: 'pc', name: 'PC', connectivity: 'online', device: {
      profile: { workspaces: ['team'], delegated: true, shareReports, managedTools: [] },
    } }, grants, schedule,
  }));
  const saved = { id: 'daily', runtimeId: 'pc', workspace: 'team', delegatedReport: 'local' };
  assert.match(render(false, ['fs_read', 'git_read']), /name="workspace" value="@scratch"/);
  assert.match(render(true, ['share_report']), /name="delegatedReport" value="local"/);
  assert.match(render(false, ['share_report'], saved), /name="delegatedReport" value="local"/);
  assert.match(render(true, [], saved), /name="delegatedReport" value="local"/);
  const shared = render(true, ['share_report'], saved);
  assert.match(shared, /name="delegatedReport" value="shared"/);
  assert.match(shared, /type="checkbox" required/);
  assert.doesNotMatch(shared, /repositories|Update and restart/);
  for (const canShare of [false, true]) {
    const panel = renderToStaticMarkup(createElement(DelegatedPermissions, { canShare, grants: [], onChange() {} }));
    assert.match(panel, /Delegated to local Copilot/);
    assert.equal(panel.includes('type="checkbox"'), canShare);
    assert.doesNotMatch(panel, /checked|Prompt-only/);
  }
});

test('assignments default to scratch without native grants and schedule edits preserve the sharing choice', async t => {
  const vite = await componentServer(t);
  const { WorkspacePicker } = await vite.ssrLoadModule('/src/components/WorkspacePicker.tsx');
  const read = `mcp:boards:lookup:read:${'A'.repeat(64)}`;
  const runtime = managedTools => ({
    id: 'pc', name: 'PC', connectivity: 'online',
    device: {
      trustedRepositories: ['trusted'],
      profile: {
        workspaces: ['engineering'], managedTools, allowRead: true, shareReports: true,
        discoverRepositories: true, repositories: [
          { alias: 'api', identity: 'trusted', provider: 'github' },
          { alias: 'unreviewed', identity: 'other', provider: 'github' },
        ],
      },
    },
  });
  const render = (grants, schedule, managedTools = [read]) =>
    renderToStaticMarkup(createElement(WorkspacePicker, { runtime: runtime(managedTools), grants, schedule }));
  assert.match(render([], undefined, []), /name="workspace" value="@scratch"/);
  assert.doesNotMatch(render([], undefined, null), /@scratch/);
  const scratch = render([read]);
  assert.match(scratch, /name="workspace" value="@scratch"/);
  assert.doesNotMatch(scratch, /name="repositories"/);
  const native = render([read, 'fs_read']);
  assert.match(native, /name="workspace" value="engineering"/);
  assert.match(native, /name="repositories"[^>]*required/);
  assert.doesNotMatch(native, /@scratch|unreviewed/);

  const saved = { id: 'weekly', runtimeId: 'pc', workspace: 'engineering', repositories: ['api'] };
  assert.match(render([read], saved), /value="api" selected/);
  const incompatible = render(['fs_read'], { id: 'weekly', runtimeId: 'pc', workspace: '@scratch' });
  assert.match(incompatible, /role="alert"/);
  assert.match(incompatible, /name="workspace" value="@scratch"/);
  assert.doesNotMatch(incompatible, /name="repositories"/);
});

test('unreadable API responses do not expose proxy content or parser diagnostics', async () => {
  await assert.rejects(readApiResponse(new Response('{"agents":[')), /unreadable response/i);
  for (const status of [200, 401, 502]) {
    const response = new Response('<html>internal proxy details</html>', { status });
    await assert.rejects(readApiResponse(response), error => {
      assert.doesNotMatch(error.message, /html|proxy|JSON|Unexpected token/i);
      assert.match(error.message, status === 401 ? /sign-in/ : status === 502 ? /502/ : /refresh/i);
      return true;
    });
  }
});

test('structured action failures and empty successful deletes retain their API contracts', async () => {
  const success = { ok: true, run: { id: 'new-run' } };
  assert.deepEqual(await readApiResponse(Response.json(success)), success);
  const failure = { ok: false, error: 'Runner is offline.' };
  assert.deepEqual(await readApiResponse(Response.json(failure, { status: 409 })), failure);
  await assert.rejects(readApiResponse(Response.json({ error: 'Schedule changed.' }, { status: 400 })), /Schedule changed/);
  assert.equal(await readApiResponse(new Response(null, { status: 204 })), undefined);
  assert.equal(await readApiResponse(new Response(null, { status: 200 })), undefined);
});

test('a run link round trips its ID without sharing search text, workspace options or a fragment', () => {
  const page = new URL('https://example.org/team/?view=work&tab=history&search=private#details');
  const id = 'id:1/2+3 & 4';
  const shared = new URL(runLink(id, page));
  assert.equal(shared.origin + shared.pathname, 'https://example.org/team/');
  assert.deepEqual([...shared.searchParams.keys()], ['view', 'run']);
  assert.equal(shared.hash, '');
  const route = parseNavigation(shared.searchParams);
  assert.equal(route.screen, 'work');
  assert.equal(route.runId, id);
  assert.equal(parseNavigation(new URLSearchParams('view=roster&run=x')).runId, null);
});

test('weekly previews use the saved zone and roll forward at the exact target minute', () => {
  const next = (from, weekday) => nextOccurrence('weekly', '09:00', new Date(from), weekday, 'America/New_York')?.toISOString();
  assert.equal(next('2026-04-01T12:59:59Z', 3), '2026-04-01T13:00:00.000Z');
  assert.equal(next('2026-04-01T13:00:00Z', 3), '2026-04-08T13:00:00.000Z');
  assert.equal(next('2026-04-05T02:00:00Z', 0), '2026-04-05T13:00:00.000Z');
  assert.equal(next('2026-03-06T12:00:00Z', 1), '2026-03-09T13:00:00.000Z');
  assert.equal(next('2026-04-01T13:00:00Z', 7), undefined);
  assert.equal(scheduleWeekday({ timezone: 'Asia/Tokyo', nextOccurrenceAt: '2026-04-04T18:00:00Z' }), 0);
});

test('preview honors skipped and repeated local hours and fractional offsets', () => {
  const zone = 'America/New_York';
  const gap = nextOccurrence('weekly', '02:30', new Date('2026-03-06T12:00:00Z'), 0, zone);
  assert.equal(gap.toISOString(), '2026-03-08T07:00:00.000Z');
  const repeat = nextOccurrence('hourly', '00:15', new Date('2026-11-01T05:45:23Z'), undefined, zone);
  assert.equal(repeat.toISOString(), '2026-11-01T06:15:00.000Z');
  const quarter = nextOccurrence('hourly', '00:15', new Date('2026-04-01T12:22:15Z'), undefined, 'Asia/Kathmandu');
  assert.equal(quarter.toISOString(), '2026-04-01T12:30:00.000Z');
});
