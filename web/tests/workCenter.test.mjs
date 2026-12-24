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
import { changeDemoNotebook, demoNotebook, demoRecall } from '../src/utils/notebook.ts';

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

test('assignments default to scratch without native grants and schedule edits preserve the sharing choice', async t => {
  const vite = await createServer({
    root: fileURLToPath(new URL('..', import.meta.url)), configFile: false,
    server: { middlewareMode: true, hmr: false, watch: null }, optimizeDeps: { noDiscovery: true },
  });
  t.after(() => vite.close());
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
