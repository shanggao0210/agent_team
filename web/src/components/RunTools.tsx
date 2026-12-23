import { useState } from 'react';
import { Link2 } from 'lucide-react';
import { runLink } from '../store/useNavigation';

export function CopyRunLink({ runId }: { runId: string }) {
  const [status, setStatus] = useState<'copied' | 'manual'>();
  const link = runLink(runId);
  async function copy() {
    try {
      await navigator.clipboard.writeText(link);
      setStatus('copied');
      window.setTimeout(() => setStatus(undefined), 1800);
    } catch {
      setStatus('manual');
    }
  }
  return <>
    <button type="button" className="btn btn-sm" onClick={copy}>
      <Link2 size={13} aria-hidden="true" /> {status === 'copied' ? 'Link copied' : 'Copy run link'}
    </button>
    {status === 'manual' && (
      <label className="field">Clipboard unavailable. Copy this link:
        <input className="input" readOnly value={link} onFocus={event => event.target.select()} />
      </label>
    )}
  </>;
}

export function RunLogs({ logs }: { logs: string[] }) {
  const [search, setSearch] = useState('');
  const query = search.trim().toLowerCase();
  const lines = logs.flatMap(entry => entry.split(/\r?\n/));
  const matches = query ? lines.filter(line => line.toLowerCase().includes(query)) : lines;
  return <>
    <div className="row log-search">
      <input type="search" className="input" aria-label="Search logs" placeholder="Search logs…"
        value={search} onChange={event => setSearch(event.target.value)} />
      {search && <button type="button" className="btn btn-sm" onClick={() => setSearch('')}>Clear</button>}
      <span role="status" className="muted">{matches.length} of {lines.length} lines</span>
    </div>
    <pre className="terminal-box live-console-box" aria-label="Execution logs">
      {!logs.length ? 'No console logs captured for this run.' : !matches.length ? 'No matching lines.' : matches.join('\n')}
    </pre>
  </>;
}
