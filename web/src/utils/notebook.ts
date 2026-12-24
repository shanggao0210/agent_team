import type { AgentDefinition, AgentMemory, AgentNotebook, NotebookChange, RunRecord, TaskRecord } from '../types/domain';

export function demoNotebook(agent: AgentDefinition, runs: RunRecord[], tasks: TaskRecord[]): AgentNotebook {
  const { entries = [], forgotten = [], revision = '', threads = [] } = agent.demoNotebook ?? {};
  const retained = new Set([...entries.map(entry => entry.id), ...forgotten]);
  const owned = new Map(tasks.filter(t => t.agentId === agent.id).map(t => [t.id, t]));
  const memories = [...entries];
  for (const run of runs) {
    const task = owned.get(run.taskId);
    const id = `run:${run.id}`;
    if (!task || run.agentId !== agent.id || task.runtimeId !== run.runtimeId || retained.has(id) ||
        !['completed', 'failed', 'cancelled', 'interrupted'].includes(run.state)) continue;
    const details = task.workspace === '@scratch' ? 'Local-only run. Report contents are unavailable.' :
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
  return { entries: memories, revision, threads };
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
    t.workspace === task.workspace && JSON.stringify(t.repositories) === JSON.stringify(task.repositories)).map(t => t.id));
  const scope = new Set(runs.filter(r => allowed.has(r.taskId) && r.agentId === agent.id).map(r => r.id));
  const entries = demoNotebook(agent, runs, tasks).entries.filter(m => m.sourceRunIds.every(id => scope.has(id)));
  return select(entries, `${task.objective} ${task.inputs} ${task.repositories?.join(' ') ?? ''}`, true)
    .map(({ id, kind, sourceRunIds }) => ({ id, kind, sourceRunIds }));
}

export function changeDemoNotebook(agent: AgentDefinition, view: AgentNotebook, change: NotebookChange,
  uid: (prefix: string) => string): NonNullable<AgentDefinition['demoNotebook']> {
  const book = structuredClone(agent.demoNotebook ?? { entries: [], threads: [], forgotten: [], revision: '' });
  const now = new Date().toISOString();
  const current = view.entries.find(m => m.id === change.id);
  if (change.action === 'ask') {
    const thread = change.id ? book.threads.find(t => t.id === change.id) : { id: uid('chat'), turns: [] };
    if (!thread) throw new Error('Conversation not found.');
    const selected = select(view.entries, change.text, false, thread.turns.at(-1)?.evidenceIds);
    thread.turns.push({ id: uid('turn'), question: change.text, createdAt: now, evidenceIds: selected.map(m => m.id) });
    book.threads = [thread, ...book.threads.filter(t => t.id !== thread.id)];
  } else if (change.action === 'deleteThread') {
    book.threads = book.threads.filter(t => t.id !== change.id);
  } else if (change.action === 'synthesize') {
    throw new Error('A paired runner is required for Copilot synthesis.');
  } else {
    if (change.id && !current) throw new Error('Memory not found.');
    book.entries = book.entries.filter(m => m.id !== change.id);
    if (change.action === 'save') {
      const revisions = current ? [{ text: current.text, kind: current.kind, project: current.project,
        updatedAt: current.updatedAt }, ...current.revisions.slice(0, 9)] : [];
      book.entries.push({ id: current?.id ?? uid('mem'), kind: change.kind, text: change.text, project: change.project,
        pinned: change.pinned, sourceRunIds: current?.sourceRunIds ?? change.sourceRunIds, updatedAt: now, revisions });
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
