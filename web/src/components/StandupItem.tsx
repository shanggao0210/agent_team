import { useId, useLayoutEffect, useRef, useState } from 'react';
import { ArrowUpRight, CheckCheck, FileText, RefreshCw } from 'lucide-react';
import { useAppStore } from '../store/AppStore';
import type { StandupReadItem } from '../types/domain';
import { formatRelative } from '../utils/performance';

export interface StandupEntry {
  id: string;
  tone: 'ok' | 'live' | 'warn' | 'danger';
  title: string;
  detail: string;
  timestamp?: string;
  artifactNames?: string[];
  runId?: string;
  readItem?: StandupReadItem;
  canRetry?: boolean;
  needsInput?: boolean;
}

export function StandupItem({ item }: { item: StandupEntry }) {
  const { connectionError, markStandupRead, openRunInWorkCenter, retryRun } = useAppStore();
  const { runId, readItem, title, detail, artifactNames, tone } = item;
  const contentId = useId();
  const content = useRef<HTMLDivElement>(null);
  const [expanded, setExpanded] = useState(false);
  const [clipped, setClipped] = useState(false);
  const [pending, setPending] = useState<'read' | 'retry' | null>(null);
  const [error, setError] = useState('');

  useLayoutEffect(() => {
    const node = content.current;
    if (!node || expanded) return;
    const measure = () => setClipped(Array.from(node.children).some(child => child.scrollHeight > child.clientHeight));
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(node);
    return () => observer.disconnect();
  }, [expanded, title, detail, artifactNames]);

  const act = async (action: 'read' | 'retry') => {
    if (!runId || pending) return;
    setPending(action);
    setError('');
    try {
      if (action === 'retry') {
        const result = await retryRun(runId);
        if (result.ok) openRunInWorkCenter(result.run);
        else setError(result.error);
      } else if (readItem) {
        await markStandupRead(runId, readItem);
      }
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not update this standup item. Try again.');
    } finally {
      setPending(null);
    }
  };

  return (
    <li className={`standup-item standup-item-${tone}`}>
      <div id={contentId} ref={content} className={`standup-item-main${expanded ? '' : ' collapsed'}`}>
        <div className="standup-item-title">{title}</div>
        <div className="standup-item-detail">{detail}</div>
        {!!artifactNames?.length && (
          <div className="chip-list standup-files">
            {artifactNames.map((name, index) => (
              <span key={index} className="tool-chip"><FileText size={11} aria-hidden="true" /> {name}</span>
            ))}
          </div>
        )}
      </div>
      <div className="row standup-actions">
        {item.timestamp && <time className="muted" dateTime={item.timestamp}>{formatRelative(item.timestamp)}</time>}
        {(clipped || expanded) && (
          <button type="button" className="btn btn-sm btn-ghost standup-toggle" aria-expanded={expanded}
            aria-controls={contentId} onClick={() => setExpanded(!expanded)}>
            {expanded ? 'Show less' : 'Show more'}
          </button>
        )}
        {item.canRetry && (
          <button type="button" className="btn btn-sm" disabled={!!pending || !!connectionError} onClick={() => act('retry')}>
            <RefreshCw size={11} aria-hidden="true" /> {pending === 'retry' ? 'Retrying…' : 'Retry'}
          </button>
        )}
        {runId && (
          <button type="button" className="btn btn-ghost btn-sm" onClick={() => openRunInWorkCenter(runId)}>
            {item.needsInput ? 'Respond' : tone === 'live' ? 'Watch' : tone === 'ok' ? 'Details' : 'Inspect'}
            <ArrowUpRight size={12} aria-hidden="true" />
          </button>
        )}
        {readItem && (
          <button type="button" className="btn btn-sm" disabled={!!pending || !!connectionError}
            title="Hide this update from Team Standup. The run stays in Work Center." onClick={() => act('read')}>
            <CheckCheck size={14} aria-hidden="true" /> {pending === 'read' ? 'Saving…' : 'Mark as read'}
          </button>
        )}
      </div>
      {error && <div role="alert" className="standup-error">{error}</div>}
    </li>
  );
}
