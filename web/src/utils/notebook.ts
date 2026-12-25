import type { AgentDefinition, AgentMemory, AgentNotebook, Lesson, NotebookChange, RunRecord, TaskRecord } from '../types/domain';
import { isPrivateReport } from './workspace.ts';

const lifetime = 90 * 86400000;

export function lessonScope(task: TaskRecord) {
  return JSON.stringify([task.runtimeId, task.workspace, task.repositoryBinding, task.repositories,
    task.objective.trim().replace(/\s+/g, ' ').toUpperCase()]);
}

function successful(run: RunRecord) {
  return run.state === 'completed' && (run.managerRating ?? 5) >= 4 && !run.managerFeedback?.trim() && !run.attentionNote?.trim();
}

export function learningMetrics(runs: RunRecord[], tasks: TaskRecord[]) {
  const completed = runs.filter(r => r.state === 'completed' || r.state === 'failed' || r.state === 'blocked')
    .sort((a, b) => Date.parse(a.startedAt) - Date.parse(b.startedAt));
  const first = completed.filter(r => !r.retryOf);
  const rated = completed.filter(r => r.managerRating != null);
  const work = new Map(tasks.map(t => [t.id, t]));
  const failed = new Set<string>();
  let repeats = 0;
  let comparisons = 0;
  for (const run of completed) {
    const task = work.get(run.taskId);
    if (!task || task.agentId !== run.agentId || task.runtimeId !== run.runtimeId) continue;
    const key = JSON.stringify([run.agentId, run.agentVersion, lessonScope(task)]);
    if (run.state !== 'blocked' && failed.has(key)) {
      comparisons++;
      if (run.state === 'failed') repeats++;
    }
    if (run.state === 'failed') failed.add(key);
    else failed.delete(key);
  }
  const rate = (n: number, total: number) => total ? `${Math.round(n / total * 100)}% (${n}/${total})` : 'No baseline';
  return {
    first: rate(first.filter(r => r.state === 'completed').length, first.length),
    repeated: rate(repeats, comparisons),
    recall: rate(completed.filter(r => r.memoryUsed?.length).length, completed.length),
    corrections: rate(rated.filter(r => r.managerRating! <= 3).length, rated.length),
  };
}

function reflect(agent: AgentDefinition, runs: RunRecord[], owned: Map<string, TaskRecord>, forgotten: string[]) {
  const lessons = new Map<string, Lesson>();
  const conflicts = new Map<string, number>();
  const groups = new Map<string, RunRecord[]>();
  const now = Date.now();
  function add(lesson: Lesson) {
    if (!forgotten.includes(lesson.id) && !lessons.has(lesson.id)) lessons.set(lesson.id, lesson);
  }
  for (const note of agent.coachingNotes ?? []) {
    if (note.category === 'praise' || !note.text.trim()) continue;
    add({ id: `coach:${note.id}`, origin: 'coaching', text: note.text.trim().slice(0, 1600), project: '',
      sourceRunIds: [], updatedAt: note.createdAt, automatic: false });
  }
  for (const run of runs) {
    const task = owned.get(run.taskId);
    if (!task || run.agentId !== agent.id || task.runtimeId !== run.runtimeId || !run.endedAt ||
        !['completed', 'blocked', 'failed', 'cancelled', 'interrupted'].includes(run.state) || forgotten.includes(`run:${run.id}`)) continue;
    const key = lessonScope(task);
    if (!successful(run)) conflicts.set(key, Math.max(conflicts.get(key) ?? 0, Date.parse(run.reviewedAt ?? run.endedAt)));
    const age = now - Date.parse(run.endedAt);
    if (!(age >= 0 && age <= lifetime)) continue;
    const group = groups.get(key) ?? [];
    group.push(run);
    groups.set(key, group);
  }
  for (const [key, group] of groups) {
    group.sort((a, b) => Date.parse(b.endedAt!) - Date.parse(a.endedAt!));
    const latest = group[0];
    const task = owned.get(latest.taskId)!;
    const project = task.repositories?.join(', ').slice(0, 80) ?? '';
    const objective = task.objective.slice(0, 300);
    for (const run of group) {
      if (run.managerFeedback?.trim()) add({ id: `feedback:${run.id}`, origin: 'feedback', project,
        text: run.managerFeedback.trim().slice(0, 1600), sourceRunIds: [run.id], updatedAt: run.endedAt!, automatic: false });
    }
    if (latest.state === 'failed') add({ id: `failure:${key}`, origin: 'failure', project,
      text: `Before repeating "${objective}", review the previous failure and verify its cause is resolved.`,
      sourceRunIds: [latest.id], updatedAt: latest.endedAt!, automatic: false });
    const matches = new Map<string, string>();
    for (const run of group) {
      if (!successful(run) || run.retryOf || run.agentVersion !== latest.agentVersion ||
          JSON.stringify(run.passedChecks ?? []) !== JSON.stringify(latest.passedChecks ?? [])) break;
      if (!matches.has(run.taskId)) matches.set(run.taskId, run.id);
      if (matches.size === 5) break;
    }
    if (matches.size >= 2) add({ id: `pattern:${key}`, origin: 'repeated success', project, automatic: true,
      text: `For "${objective}": compare the previous successful runs and verify current requirements before reusing their approach.`,
      sourceRunIds: [...matches.values()], updatedAt: latest.endedAt! });
  }
  return { lessons: [...lessons.values()].sort((a, b) => b.updatedAt.localeCompare(a.updatedAt)), conflicts };
}

export function demoNotebook(agent: AgentDefinition, runs: RunRecord[], tasks: TaskRecord[]): AgentNotebook {
  const { entries = [], forgotten = [], revision = '', threads = [] } = agent.demoNotebook ?? {};
  const retained = new Set([...entries.map(entry => entry.id), ...forgotten]);
  const owned = new Map(tasks.filter(t => t.agentId === agent.id).map(t => [t.id, t]));
  const { lessons, conflicts } = reflect(agent, runs, owned, forgotten);
  const runTasks = new Map(runs.map(r => [r.id, owned.get(r.taskId)]));
  const memories = entries.map(m => !m.lessonId ? m : { ...m, needsReview:
    !m.reviewAfter || Date.parse(m.reviewAfter) <= Date.now() || m.sourceRunIds.some(id => {
      const source = runTasks.get(id);
      return !source || (conflicts.get(lessonScope(source)) ?? 0) > Date.parse(m.updatedAt);
    }) });
  for (const run of runs) {
    const task = owned.get(run.taskId);
    const id = `run:${run.id}`;
    if (!task || run.agentId !== agent.id || task.runtimeId !== run.runtimeId || retained.has(id) ||
        !['completed', 'blocked', 'failed', 'cancelled', 'interrupted'].includes(run.state)) continue;
    const privateReport = isPrivateReport(task, run.dispatch?.localReportOnly);
    const details = privateReport ? 'Local-only run. Report contents are unavailable.' :
      [run.errorMessage, run.attentionNote, run.managerFeedback, run.output,
        run.artifacts.find(a => a.runId === run.id && !/(transcript\.md|usage\.json)$/i.test(a.name) &&
          a.mimeType.startsWith('text/'))?.content].filter(Boolean).join('\n');
    memories.push({
      id, kind: 'experience', sourceRunIds: [run.id], project: task.repositories?.join(', ') ?? '',
      text: `${run.state}: ${task.objective.slice(0, 300)}\n${details.slice(0, 1200)}`.trim(),
      updatedAt: run.endedAt ?? run.startedAt, revisions: [], pinned: false,
    });
  }
  memories.sort((a, b) => Number(b.pinned) - Number(a.pinned) || b.updatedAt.localeCompare(a.updatedAt));
  return { entries: memories, revision, threads, lessons };
}

function words(text: string) {
  const ignore = new Set('an the and or of for at with by on it in to my me you your do did does is was were have has can could how why what which when who where about that this these those we our tell please show give from work task tasks run runs time first last latest recent previous again then happened they their them need needed'.split(' '));
  return new Set((text.toLowerCase().match(/[\p{L}\p{N}_]+/gu) ?? []).filter(w => w.length > 1 && !ignore.has(w))
    .map(w => ['fail', 'fails', 'failure', 'failures'].includes(w) ? 'failed' :
      ['succeeded', 'successful', 'success', 'finished', 'accomplish', 'accomplished'].includes(w) ? 'completed' : w));
}

function select(entries: AgentMemory[], query: string, forTask: boolean, previous: string[] = []) {
  const period = !forTask && query.match(/\b(last week|this week|today|yesterday)\b/i);
  if (period) {
    const day = 86400000;
    const today = Math.floor(Date.now() / day) * day;
    const monday = today - (new Date(today).getUTCDay() + 6) % 7 * day;
    const range = period[0].toLowerCase();
    const start = range === 'last week' ? monday - 7 * day : range === 'this week' ? monday :
      range === 'yesterday' ? today - day : today;
    const end = range === 'last week' ? monday : range === 'yesterday' ? today : today + day;
    entries = entries.filter(m => Date.parse(m.updatedAt) >= start && Date.parse(m.updatedAt) < end);
    query = query.replace(period[0], '');
    previous = [];
  }
  const terms = words(query);
  const oldest = !forTask && /\b(first|oldest|earliest)\b/i.test(query);
  const followUp = !terms.size || /\b(it|this|that|those|then|next|again|them|same|afterwards)\b/i.test(query);
  return entries.map(entry => {
    const project = [...words(entry.project)];
    const match = project.length > 0 && project.every(word => terms.has(word));
    let score = [...words(entry.text)].filter(word => terms.has(word)).length * 3 + (match ? 6 : 0);
    if (entry.sourceRunIds.some(id => query.includes(id))) score += 100;
    if (forTask) {
      if (entry.kind !== 'experience' && entry.project && !match) score = 0;
      else if (entry.pinned) score += 100;
      else if (entry.kind === 'preference') score++;
    } else if (previous.includes(entry.id) && (score || followUp)) score += 2;
    else if (!terms.size && !previous.length && entry.kind === 'experience' &&
        (!query.trim() || /\b(tasks?|runs?|work|recent|latest|previous|first|last|happened)\b/i.test(query))) score++;
    return { entry, score };
  }).filter(x => x.score).sort((a, b) => b.score - a.score ||
    Number(b.entry.pinned) - Number(a.entry.pinned) ||
    (oldest ? 1 : -1) * a.entry.updatedAt.localeCompare(b.entry.updatedAt)).slice(0, 5).map(x => x.entry);
}

export function demoRecall(agent: AgentDefinition, runs: RunRecord[], tasks: TaskRecord[], task: TaskRecord) {
  const allowed = new Set(tasks.filter(t => t.agentId === agent.id && t.runtimeId === task.runtimeId &&
    t.workspace === task.workspace && t.repositoryBinding === task.repositoryBinding &&
    JSON.stringify(t.repositories) === JSON.stringify(task.repositories)).map(t => t.id));
  const scope = new Set(runs.filter(r => allowed.has(r.taskId) && r.agentId === agent.id).map(r => r.id));
  const view = demoNotebook(agent, runs, tasks);
  const entries = view.entries.filter(m => !m.needsReview && m.sourceRunIds.every(id => scope.has(id)));
  const selected = select(entries, `${task.objective} ${task.inputs} ${task.repositories?.join(' ') ?? ''}`, true);
  const usage = selected.map(({ id, kind, sourceRunIds }) => ({ id, kind, sourceRunIds }));
  const lesson = view.lessons?.find(l => l.automatic && l.id === `pattern:${lessonScope(task)}` &&
    runs.find(r => r.id === l.sourceRunIds[0])?.agentVersion === agent.currentVersion);
  if (lesson) {
    const index = selected.findIndex(m => !m.pinned && m.kind !== 'preference');
    usage.splice(index < 0 ? usage.length : index, 0, { id: lesson.id, kind: 'procedural', sourceRunIds: lesson.sourceRunIds });
  }
  return usage.slice(0, 5);
}

export function changeDemoNotebook(agent: AgentDefinition, view: AgentNotebook, change: NotebookChange,
  uid: (prefix: string) => string): NonNullable<AgentDefinition['demoNotebook']> {
  const book = structuredClone(agent.demoNotebook ?? { entries: [], threads: [], forgotten: [], revision: '' });
  const now = new Date().toISOString();
  const current = view.entries.find(m => m.id === change.id);
  if (change.action === 'ask') {
    const thread = change.id ? book.threads.find(t => t.id === change.id) : { id: uid('chat'), turns: [] };
    if (!thread) throw new Error('Conversation not found.');
    const selected = select(view.entries.filter(m => !m.needsReview), change.text, false, thread.turns.at(-1)?.evidenceIds);
    thread.turns.push({ id: uid('turn'), question: change.text, createdAt: now, evidenceIds: selected.map(m => m.id) });
    book.threads = [thread, ...book.threads.filter(t => t.id !== thread.id)];
  } else if (change.action === 'deleteThread') {
    book.threads = book.threads.filter(t => t.id !== change.id);
  } else if (change.action === 'synthesize') {
    throw new Error('A paired runner is required for Copilot synthesis.');
  } else if (change.action === 'dismiss') {
    if (!view.lessons?.some(l => l.id === change.id)) throw new Error('Lesson changed. Refresh and try again.');
    book.forgotten.push(change.id);
  } else if (change.action === 'rateAnswer') {
    const turn = book.threads.flatMap(t => t.turns).find(t => t.id === change.id);
    if (!turn?.answer) throw new Error('Historical answer not found.');
    turn.accurate = change.accurate;
  } else {
    if (change.id && !current) throw new Error('Memory not found.');
    book.entries = book.entries.filter(m => m.id !== change.id);
    if (change.action === 'save') {
      const lesson = view.lessons?.find(l => l.id === change.lessonId);
      if (change.lessonId && (!lesson || current || JSON.stringify(lesson.sourceRunIds) !== JSON.stringify(change.sourceRunIds)))
        throw new Error('Lesson changed. Refresh and review the evidence.');
      if (lesson) book.forgotten.push(lesson.id);
      const lessonId = current?.lessonId ?? lesson?.id;
      const revisions = current ? [{ text: current.text, kind: current.kind, project: current.project,
        updatedAt: current.updatedAt }, ...current.revisions.slice(0, 9)] : [];
      book.entries.push({ id: current?.id ?? uid('mem'), kind: change.kind, text: change.text, project: change.project,
        pinned: change.pinned, sourceRunIds: current?.sourceRunIds ?? change.sourceRunIds, updatedAt: now, revisions,
        lessonId, reviewAfter: lessonId ? new Date(Date.now() + lifetime).toISOString() : undefined });
    } else if (change.action === 'pin' && current) {
      book.entries.push({ ...current, pinned: change.pinned });
    } else if (change.action === 'forget') {
      if (current?.kind === 'experience') book.forgotten.push(change.id);
      for (const thread of book.threads)
        for (const turn of thread.turns) turn.evidenceIds = turn.evidenceIds.filter(id => id !== change.id);
    }
  }
  book.revision = uid('rev');
  return book;
}
