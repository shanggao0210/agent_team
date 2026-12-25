import { useEffect, useState } from 'react';
import { ArrowUpRight, BookOpen, Pin, Plus, RefreshCw, Send, Sparkles } from 'lucide-react';
import { useAppStore } from '../store/AppStore';
import type { AgentDefinition, AgentMemory, AgentNotebook, MemoryKind, NotebookChange } from '../types/domain';

const kinds: Record<MemoryKind, string> = {
  experience: 'Experience', semantic: 'Project knowledge', procedural: 'Lesson', preference: 'Preference',
};
type Draft = Omit<Extract<NotebookChange, { action: 'save' }>, 'action'>;
const blank: Draft = { text: '', kind: 'preference', pinned: false, project: '', sourceRunIds: [] };

export function AgentNotebookPanel({ agent, tab, onClose }: {
  agent: AgentDefinition; tab: 'Memory' | 'Ask Agent'; onClose: () => void;
}) {
  const { appMode, getNotebook, changeNotebook, openRunInWorkCenter, runtimes, runs } = useAppStore();
  const [book, setBook] = useState<AgentNotebook>();
  const [refresh, setRefresh] = useState(0);
  const [error, setError] = useState('');
  const [status, setStatus] = useState('');
  const [pending, setPending] = useState('');
  const [draft, setDraft] = useState<Draft>();
  const [search, setSearch] = useState('');
  const [kind, setKind] = useState('');
  const [project, setProject] = useState('');
  const [threadId, setThreadId] = useState<string>();
  const [question, setQuestion] = useState('');
  const runner = runtimes.find(rt => rt.id === agent.defaultRuntimeId);
  const canAsk = appMode !== 'simulate' && agent.lifecycle === 'active' && runner?.device?.status === 'active' &&
    runner.device.profile?.supportsMemory && runner.device.profile.ready && runner.connectivity === 'online';

  useEffect(() => {
    let current = true;
    getNotebook(agent.id).then(result => {
      if (current) setBook(result);
    }).catch((reason: unknown) => {
      if (current) setError(reason instanceof Error ? reason.message : 'Could not load agent memory.');
    });
    return () => { current = false; };
  }, [agent.id, getNotebook, refresh]);

  const change = async (request: NotebookChange) => {
    if (!book || pending) return;
    setPending(request.action);
    setError('');
    setStatus('');
    try {
      const result = await changeNotebook(agent.id, book.revision, request);
      setBook(result);
      if (request.action === 'ask') {
        setQuestion('');
        setThreadId(result.threads[0].id);
      }
      if (request.action === 'deleteThread') setThreadId(undefined);
      if (request.action === 'save') {
        setDraft(undefined);
        setStatus('Saved to memory.');
      }
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'Could not update agent memory.');
    } finally {
      setPending('');
    }
  };

  const entries = book?.entries ?? [];
  const usage = new Map<string, string[]>();
  for (const run of runs) {
    if (run.agentId !== agent.id) continue;
    for (const memory of run.memoryUsed ?? []) {
      const used = usage.get(memory.id) ?? [];
      used.push(run.id);
      usage.set(memory.id, used);
    }
  }
  const filtered = entries.filter(m => (!kind || m.kind === kind) && (!project || m.project === project) &&
    `${m.text} ${m.project} ${m.sourceRunIds.join(' ')}`.toLowerCase().includes(search.trim().toLowerCase()));
  const thread = threadId === undefined ? book?.threads[0] : book?.threads.find(t => t.id === threadId);
  const sources = (memory: Pick<AgentMemory, 'sourceRunIds'>) => memory.sourceRunIds.map((id, index) =>
    <button key={id} type="button" className="btn btn-ghost btn-sm" title={id}
      onClick={() => { onClose(); openRunInWorkCenter(id); }}>
      View run{memory.sourceRunIds.length > 1 ? ` ${index + 1}` : ''} <ArrowUpRight size={13} />
    </button>);
  const startEdit = (memory: AgentMemory) => setDraft({
    id: memory.id, text: memory.text, kind: memory.kind, project: memory.project,
    pinned: memory.pinned, sourceRunIds: memory.sourceRunIds,
  });
  const lessons = book?.lessons ?? [];
  const ratings = book?.threads.flatMap(t => t.turns).filter(turn => turn.accurate != null) ?? [];
  const reviewed = entries.filter(m => m.lessonId);

  return <div className="drawer-body notebook">
    <div className="row-between">
      <div>
        <h3 className="card-title">{tab === 'Memory' ? `${agent.name}’s memory` : `Ask ${agent.name}`}</h3>
        <div className="field-hint">{tab === 'Memory'
          ? 'Relevant memories inform future tasks. Run evidence stays scoped to its runner and workspace.'
          : 'Recorded evidence only. No live queries, tool calls, or new tasks.'}</div>
      </div>
      <button type="button" className="btn btn-sm" aria-label="Refresh memory and conversations" disabled={!!pending}
        onClick={() => { setError(''); setStatus(''); setBook(undefined); setDraft(undefined); setRefresh(n => n + 1); }}><RefreshCw size={14} /></button>
    </div>
    {error && <div className="banner banner-danger" role="alert">{error}</div>}
    {status && <div role="status" className="field-hint">{status}</div>}
    {!book && !error && <p role="status">Loading memory…</p>}
    {book && (draft ? (
      <form className="form-grid memory-card" onSubmit={e => {
        e.preventDefault();
        void change({ action: 'save', ...draft, text: draft.text.trim(), project: draft.project.trim() });
      }}>
        <h3 className="card-title">{draft.lessonId ? 'Review lesson' : draft.id ? 'Edit memory' : 'Add memory'}</h3>
        {draft.lessonId && <span className="field-hint">Check the wording before accepting. This lesson will be reviewed again in 90 days or after a conflicting outcome.</span>}
        <label className="field">Type
          <select className="select" value={draft.kind} disabled={draft.kind === 'experience'}
            onChange={e => setDraft({ ...draft, kind: e.target.value as MemoryKind })}>
            {Object.entries(kinds).map(([id, name]) =>
              <option key={id} value={id} disabled={id === 'experience'}>{name}</option>)}
          </select>
        </label>
        <label className="field">Project or initiative (optional)
          <input className="input" maxLength={80} value={draft.project}
            onChange={e => setDraft({ ...draft, project: e.target.value })} />
        </label>
        <label className="field">What should {agent.name} remember?
          <textarea className="textarea" required maxLength={1600} value={draft.text}
            onChange={e => setDraft({ ...draft, text: e.target.value })} />
          <span className="field-hint">{draft.text.length}/1600 characters · {draft.sourceRunIds.length} source runs</span>
        </label>
        <label className="row"><input type="checkbox" checked={draft.pinned}
          onChange={e => setDraft({ ...draft, pinned: e.target.checked })} /> Prioritize when in scope</label>
        <span className="field-hint">Saved in this workspace. Do not include secrets or local-only report contents.</span>
        <div className="row">
          <button className="btn btn-primary" disabled={!!pending || !draft.text.trim() || draft.text.length > 1600}>
            {draft.lessonId ? 'Accept lesson' : 'Save memory'}
          </button>
          <button className="btn" type="button" disabled={!!pending} onClick={() => setDraft(undefined)}>Cancel</button>
        </div>
      </form>
    ) : tab === 'Memory' ? <>
      {runner?.device && !runner.device.profile?.supportsMemory &&
        <div className="field-hint">Update the paired runner to V2.1 to use memory in tasks.</div>}
      {book.lessons && <section className="memory-card">
        <div className="row-between"><h3 className="card-title">Learning</h3>
          <span className="field-hint">{reviewed.length} accepted · {reviewed.filter(m => m.needsReview).length} need review</span>
        </div>
        <div className="field-hint">
          {lessons.filter(l => l.automatic).length} automatic · {lessons.filter(l => !l.automatic).length} suggested ·{' '}
          {ratings.length ? `${ratings.filter(t => t.accurate).length}/${ratings.length} answers rated accurate` : 'No answers rated'}
        </div>
        <div>Only repeated successes are used automatically, for matching tasks. Other suggestions wait for your review.</div>
        {lessons.length > 0 && <details>
          <summary>Review lessons ({lessons.length})</summary>
          {lessons.map(l => <article key={l.id} className="memory-evidence lesson">
            <div className="row">
              <span className={`badge ${l.automatic ? 'badge-success' : 'badge-info'}`}>{l.automatic ? 'Automatic' : 'Suggested'}</span>
              {l.origin} · {new Date(l.updatedAt).toLocaleDateString()} {l.project}
            </div>
            <div className="memory-text">{l.text}</div>
            <div className="row">
              <button className="btn btn-sm" disabled={!!pending} onClick={() => setDraft({
                ...blank, kind: l.origin === 'coaching' || l.origin === 'feedback' ? 'preference' : 'procedural',
                lessonId: l.id, text: l.text, project: l.project, sourceRunIds: l.sourceRunIds,
              })}>Review &amp; accept</button>
              <button className="btn btn-ghost btn-sm" disabled={!!pending} onClick={() => {
                if (window.confirm('Dismiss this lesson permanently? Its source history stays available.'))
                  void change({ action: 'dismiss', id: l.id });
              }}>Dismiss</button>
              {sources(l)}
            </div>
          </article>)}
        </details>}
      </section>}
      <div className="row memory-filters">
        <input type="search" className="input" aria-label="Search memory" placeholder="Search memories or run IDs"
          value={search} onChange={e => setSearch(e.target.value)} />
        <select className="select" aria-label="Memory type" value={kind} onChange={e => setKind(e.target.value)}>
          <option value="">All types</option>
          {Object.entries(kinds).map(([id, name]) => <option key={id} value={id}>{name}</option>)}
        </select>
        <select className="select" aria-label="Project" value={project} onChange={e => setProject(e.target.value)}>
          <option value="">All projects</option>
          {[...new Set(entries.map(m => m.project).filter(Boolean))].map(p => <option key={p}>{p}</option>)}
        </select>
        <button className="btn btn-primary btn-sm" disabled={!!pending} onClick={() => setDraft(blank)}>
          <Plus size={14} /> Add memory
        </button>
      </div>
      {!filtered.length && <div className="muted">{entries.length ? 'No matching memories.' :
        'Add a preference or lesson. Finished runs will appear as experiences.'}</div>}
      {filtered.map(m => <article className="memory-card" key={m.id}>
        <div className="row">
          <span className="badge badge-info">{m.pinned && <Pin size={12} />} {kinds[m.kind]}</span>
          {m.project && <strong>{m.project}</strong>}
          <span className="field-hint">{m.lessonId ? 'Accepted lesson' : m.kind === 'experience' && !m.revisions.length ? 'Recorded' : 'Manager'} · {new Date(m.updatedAt).toLocaleDateString()}</span>
        </div>
        {m.needsReview ? <span className="badge badge-warning">Paused · expired or conflicting evidence. Review and save to resume.</span> :
          m.reviewAfter && <span className="field-hint">Review by {new Date(m.reviewAfter).toLocaleDateString()}</span>}
        <div className="memory-text">{m.text}</div>
        {usage.has(m.id) && <details>
          <summary>Selected for {usage.get(m.id)?.length} runs</summary>
          {usage.get(m.id)?.map(id => <button key={id} className="btn btn-ghost btn-sm"
            onClick={() => { onClose(); openRunInWorkCenter(id); }}>{id} <ArrowUpRight size={13} /></button>)}
        </details>}
        {!!m.revisions.length && <details>
          <summary>Previous versions ({m.revisions.length})</summary>
          {m.revisions.map((r, i) => <p key={i}>{new Date(r.updatedAt).toLocaleString()} · {r.project} {r.text}</p>)}
        </details>}
        <div className="row">
          <button className="btn btn-sm" disabled={!!pending} onClick={() => startEdit(m)}>{m.needsReview ? 'Review' : 'Edit'}</button>
          <button className="btn btn-sm" disabled={!!pending}
            onClick={() => change({ action: 'pin', id: m.id, pinned: !m.pinned })}>{m.pinned ? 'Unpin' : 'Pin'}</button>
          <button className="btn btn-ghost btn-sm" disabled={!!pending} onClick={() => {
            if (window.confirm('Forget this memory and its corrections? Original runs remain in Work Center.'))
              void change({ action: 'forget', id: m.id });
          }}>Forget</button>
          {sources(m)}
        </div>
      </article>)}
    </> : <>
      <div className="row memory-filters">
        <select className="select" aria-label="Conversation" value={thread?.id ?? ''} disabled={!!pending}
          onChange={e => { setThreadId(e.target.value); setQuestion(''); }}>
          <option value="">New conversation</option>
          {book.threads.map(t => <option key={t.id} value={t.id}>{t.turns[0].question.slice(0, 70)}</option>)}
        </select>
        {thread && <button type="button" className="btn btn-sm" disabled={!!pending} onClick={() => {
          if (window.confirm('Delete this conversation? Saved memories will remain.'))
            void change({ action: 'deleteThread', id: thread.id });
        }}>Delete conversation</button>}
      </div>
      <form className="form-grid" onSubmit={e => {
        e.preventDefault();
        void change({ action: 'ask', id: thread?.id, text: question.trim() });
      }}>
        <label className="field">{thread ? 'Ask a follow-up' : 'Ask about past work'}
          <textarea className="textarea" maxLength={1000} value={question} required disabled={!!pending}
            placeholder="What happened during the last SDK upgrade?" onChange={e => setQuestion(e.target.value)} />
        </label>
        <div className="row">
          <button className="btn btn-primary" disabled={!!pending || !question.trim()}><Send size={14} /> Ask</button>
          <span className="field-hint">{canAsk ? `Optional read-only synthesis on ${runner.name}.` :
            'Copilot synthesis needs an active agent and online V2.1 paired runner.'}</span>
        </div>
      </form>
      {pending === 'synthesize' && <div role="status">Waiting for a read-only Copilot answer…</div>}
      {thread?.turns.slice().reverse().map(turn => {
        const evidence = turn.evidenceIds.map(id => entries.find(m => m.id === id)).filter(m => !!m);
        const links = [...new Set(evidence.flatMap(m => m.sourceRunIds))];
        const sameRunner = links.every(id => runs.some(run => run.id === id && run.runtimeId === runner?.id));
        return <article className="memory-card" key={turn.id}>
          <span className="field-hint">{new Date(turn.createdAt).toLocaleString()}</span>
          <strong className="memory-text">{turn.question}</strong>
          {turn.answer && <div className="memory-text"><strong>Copilot · historical answer</strong>{'\n'}{turn.answer}</div>}
          {turn.answer && book.lessons && <div className="row">
            Was the answer accurate?
            {[true, false].map(accurate => <button key={String(accurate)} className="btn btn-sm"
              aria-pressed={turn.accurate === accurate} disabled={!!pending || turn.accurate === accurate}
              onClick={() => change({ action: 'rateAnswer', id: turn.id, accurate })}>
              {accurate ? 'Yes' : 'No'}
            </button>)}
          </div>}
          {!evidence.length ? <div>I don’t have enough recorded evidence to answer this. Try a project name or run ID.</div> :
            <div className="field-hint">Matching records, not live status. They may not establish a cause.</div>}
          {evidence.map((m, i) => <div className="memory-evidence" key={m.id}>
            <div className="row">[{i + 1}] {kinds[m.kind]} · {new Date(m.updatedAt).toLocaleDateString()} {sources(m)}</div>
            <div className="memory-text">{m.text}</div>
          </div>)}
          <div className="row">
            {canAsk && !!evidence.length && !turn.answer && (sameRunner ?
              <button className="btn btn-sm" disabled={!!pending} onClick={() => change({ action: 'synthesize', id: turn.id })}>
                <Sparkles size={14} /> Synthesize with Copilot
              </button> : <span className="field-hint">Evidence from another runner stays here.</span>)}
            {links.length > 5 ? <span className="field-hint">Narrow your question to five source runs to save a memory.</span> :
            <button className="btn btn-sm" disabled={!!pending}
              onClick={() => setDraft({ ...blank, text: turn.answer ?? evidence[0]?.text ?? '',
                kind: 'procedural', sourceRunIds: links })}>
              <BookOpen size={14} /> Save as memory
            </button>}
          </div>
        </article>;
      })}
    </>)}
  </div>;
}
