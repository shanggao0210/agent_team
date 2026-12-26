import React, { lazy, Suspense, useMemo, useState } from 'react';
import {
  AlertTriangle,
  Check,
  ChevronDown,
  ChevronRight,
  Clock,
  Copy,
  Download,
  FileCheck2,
  FileText,
  RefreshCw,
  Star,
  Terminal,
} from 'lucide-react';
import { apiFetch, hosted } from '../api/hostedAccess';
import { useAppStore } from '../store/AppStore';
import type { ArtifactRecord, RunRecord } from '../types/domain';
import { formatDuration } from '../utils/performance';
import { isPrivateReport, workspaceLabel } from '../utils/workspace';
import { AgentAvatar } from './AgentAvatar';
import { ClarificationForm } from './ClarificationForm';
import { CopyRunLink, RunLogs } from './RunTools';
import { ConnectivityBadge, LifecycleBadge, RunStateBadge } from './StatusBadge';

const MarkdownReport = lazy(() => import('./MarkdownReport'));

function ArtifactPreview({ artifact }: { artifact: ArtifactRecord }) {
  const [raw, setRaw] = useState(false);
  const markdown = /\.(md|markdown)$/i.test(artifact.name) || /^text\/(x-)?markdown\b/i.test(artifact.mimeType);
  return <>
    {markdown && (
      <div className="row preview-modes" role="group" aria-label={`View ${artifact.name}`}>
        <button type="button" className={`btn btn-sm ${!raw ? 'btn-primary' : ''}`}
          aria-pressed={!raw} onClick={() => setRaw(false)}>Preview</button>
        <button type="button" className={`btn btn-sm ${raw ? 'btn-primary' : ''}`}
          aria-pressed={raw} onClick={() => setRaw(true)}>Raw</button>
      </div>
    )}
    {markdown && !raw
      ? <Suspense fallback={<p role="status">Loading preview…</p>}><MarkdownReport content={artifact.content} /></Suspense>
      : <pre className="code-block artifact-preview-box">{artifact.content}</pre>}
  </>;
}

function nextStep(run: RunRecord, offline: boolean) {
  if (run.state === 'blocked') return 'Add missing information below or resolve the blocker before retrying.';
  if (run.state === 'interrupted') return 'Check the device for partial changes before retrying. The previous attempt may have executed.';
  if (offline) return 'Reconnect the runner in Execution Environments and check its status before retrying.';
  if (/rate limit|429|too many requests/i.test(run.errorMessage ?? '')) return 'Wait for the service rate limit to reset, then retry. Reduce the batch size if it happens again.';
  if (/workspace|checkout|repository/i.test(run.errorMessage ?? '')) return 'Verify the selected workspace and repository permissions in Execution Environments before retrying.';
  return 'Check the last timeline event and logs, correct any input or runner issue, then retry.';
}

function isDiagnosticArtifact(art: ArtifactRecord): boolean {
  const lower = art.name.toLowerCase();
  return lower.endsWith('-transcript.md') || lower.endsWith('-usage.json') || lower === 'transcript.md' || lower === 'usage.json';
}

function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  const kb = bytes / 1024;
  if (kb < 1024) return `${kb.toFixed(1)} KB`;
  return `${(kb / 1024).toFixed(2)} MB`;
}

async function downloadArtifact(
  artifact: ArtifactRecord,
  useBackendDownload: boolean,
  getDownloadUrl: (runId: string, artifactId: string) => string
) {
  let url: string;
  if (useBackendDownload && !hosted) {
    url = getDownloadUrl(artifact.runId, artifact.id);
  } else if (useBackendDownload) {
    const response = await apiFetch(getDownloadUrl(artifact.runId, artifact.id));
    if (!response.ok) throw new Error(`Download failed (HTTP ${response.status}).`);
    url = URL.createObjectURL(await response.blob());
  } else {
    url = URL.createObjectURL(new Blob([artifact.content], { type: artifact.mimeType }));
  }
  const a = document.createElement('a');
  a.href = url;
  a.download = artifact.name;
  document.body.appendChild(a);
  a.click();
  document.body.removeChild(a);
  if (url.startsWith('blob:')) URL.revokeObjectURL(url);
}

interface RunDetailPanelProps {
  run: RunRecord;
  onRetryStarted?: (run: RunRecord) => void;
  onFeedback?: (msg: { type: 'info' | 'danger' | 'success'; text: string }) => void;
}

export const RunDetailPanel: React.FC<RunDetailPanelProps> = ({
  run,
  onRetryStarted,
  onFeedback,
}) => {
  const {
    tasks,
    agents,
    agentStatuses,
    runtimes,
    isHostedBackend,
    runtimeTypeLabels,
    openRunInWorkCenter,
    retryRun,
    rateRun,
    appMode,
    getArtifactDownloadUrl,
  } = useAppStore();
  const [activeTab, setActiveTab] = useState<'artifacts' | 'timeline' | 'logs'>('artifacts');
  const [timelineFilter, setTimelineFilter] = useState<'milestones' | 'tools' | 'all'>('milestones');
  const [expandedEventId, setExpandedEventId] = useState<string | null>(null);
  const [expandedDiagnosticIds, setExpandedDiagnosticIds] = useState<Record<string, boolean>>({});
  const [copiedArtId, setCopiedArtId] = useState<string | null>(null);
  const [retrying, setRetrying] = useState(false);
  const [retryError, setRetryError] = useState('');
  const blocked = run.state === 'blocked';
  const originalRunId = run.retryOf;
  const clarifications = run.dispatch?.clarifications;
  const lastQuestion = clarifications?.at(-1);
  const needsRetry = blocked || run.state === 'failed' || run.state === 'interrupted';

  const task = tasks.find((t) => t.id === run.taskId);
  const privateReport = isPrivateReport(task, run.dispatch?.localReportOnly);
  const agent = agents.find((a) => a.id === run.agentId);
  const runtime = runtimes.find((r) => r.id === run.runtimeId);

  const handleDownload = (artifact: ArtifactRecord) =>
    downloadArtifact(artifact, appMode !== 'simulate', getArtifactDownloadUrl)
      .catch((error: unknown) => onFeedback?.({
        type: 'danger',
        text: error instanceof Error ? error.message : 'Artifact download failed.',
      }));

  const { deliverableArtifacts, diagnosticArtifacts } = useMemo(() => {
    const deliverables: ArtifactRecord[] = [];
    const diagnostics: ArtifactRecord[] = [];
    for (const art of run.artifacts) {
      if (isDiagnosticArtifact(art)) diagnostics.push(art);
      else deliverables.push(art);
    }
    return { deliverableArtifacts: deliverables, diagnosticArtifacts: diagnostics };
  }, [run.artifacts]);

  const { milestoneEvents, toolEvents, visibleEvents } = useMemo(() => {
    const milestones = run.events.filter((ev) => ev.type !== 'tool_called');
    const tools = run.events.filter((ev) => ev.type === 'tool_called');
    const visible =
      timelineFilter === 'milestones'
        ? milestones
        : timelineFilter === 'tools'
        ? tools
        : run.events;
    return { milestoneEvents: milestones, toolEvents: tools, visibleEvents: visible };
  }, [run.events, timelineFilter]);

  const handleCopyArtifact = async (art: ArtifactRecord) => {
    try {
      await navigator.clipboard.writeText(art.content);
      setCopiedArtId(art.id);
      window.setTimeout(() => setCopiedArtId(null), 1800);
    } catch {
      onFeedback?.({ type: 'danger', text: 'Clipboard unavailable. Download the original file instead.' });
    }
  };

  const durationMs = run.endedAt
    ? Math.max(1000, new Date(run.endedAt).getTime() - new Date(run.startedAt).getTime())
    : null;

  const handleRetry = async (clarification?: string) => {
    if (run.state === 'interrupted' && !window.confirm('The previous attempt may have executed. Check the device before starting another run. Continue?')) return;
    setRetrying(true);
    setRetryError('');
    try {
      const res = await retryRun(run.id, clarification);
      if (!res.ok) setRetryError(res.error);
      else onRetryStarted?.(res.run);
    } catch (error) {
      setRetryError(error instanceof Error ? error.message : 'Could not start another run.');
    } finally {
      setRetrying(false);
    }
  };

  const retryButton = (
    <button type="button" className={`btn ${needsRetry ? 'btn-primary' : 'btn-sm'}`} onClick={() => void handleRetry()} disabled={retrying}>
      <RefreshCw size={13} aria-hidden="true" /> {retrying ? 'Starting…' : needsRetry ? 'Retry' : 'Re-run'}
    </button>
  );

  return (
    <div className="run-detail-panel" aria-label={`Run detail for ${run.id}`}>
      {/* Overview Header */}
      <div className="card">
        <div className="card-header">
          <div className="row" style={{ gap: 14, alignItems: 'flex-start', flexWrap: 'nowrap' }}>
            {agent && (
              <AgentAvatar
                name={agent.name}
                initials={agent.avatarInitials}
                accentColor={agent.accentColor}
                avatarStyle={agent.avatarStyle}
                size={48}
                status={agentStatuses[agent.id]}
              />
            )}
            <div style={{ minWidth: 0 }}>
              <div className="row" style={{ marginBottom: 6 }}>
                <span className="mono muted">{run.id}</span>
                <RunStateBadge run={run} />
                {agent && <LifecycleBadge lifecycle={agent.lifecycle} />}
                {runtime && <ConnectivityBadge connectivity={runtime.connectivity} />}
              </div>
              <h3 className="card-title task-objective" style={{ lineHeight: 1.35 }}>
                {task?.objective ?? run.taskId}
              </h3>
              {task?.inputs && (
                <p className="card-subtitle">
                  <strong>{isHostedBackend ? 'Task Context:' : 'Inputs / Path:'}</strong> {task.inputs}
                </p>
              )}
              {task?.workspace && <p className="card-subtitle" style={{ overflowWrap: 'anywhere' }}>Workspace: {workspaceLabel(task)}</p>}
            </div>
          </div>

          <div className="row">
            <CopyRunLink runId={run.id} />
            {originalRunId && <button type="button" className="btn btn-sm" onClick={() => openRunInWorkCenter(originalRunId)}>
              View original run
            </button>}
            {!needsRetry && retryButton}
            {deliverableArtifacts.length === 1 && (
              <button type="button" className="btn btn-primary" onClick={() => void handleDownload(deliverableArtifacts[0])}>
                <Download size={15} aria-hidden="true" /> Download {/\.(md|markdown)$/i.test(deliverableArtifacts[0].name) ? 'report' : 'output'}
              </button>
            )}
          </div>
        </div>

        {!!run.memoryUsed?.length && (
          <details className="memory-usage">
            <summary>Memory selected for this run ({run.memoryUsed.length})</summary>
            {run.memoryUsed.map(entry => <div className="row" key={entry.id}>
              <span>{entry.id.startsWith('pattern:') ? 'Automatic lesson · repeated success' : `${entry.kind} · ${entry.id}`}</span>
              {entry.sourceRunIds.map(id => <button type="button" key={id} className="btn btn-sm"
                onClick={() => openRunInWorkCenter(id)}>View source run</button>)}
            </div>)}
          </details>
        )}

        {/* Metadata & Quality Rating */}
        <div className="run-meta-grid">
          <div className="stat-card">
            <div className="stat-label">Agent</div>
            <div style={{ fontWeight: 700, marginTop: 4, fontSize: 13.5 }}>
              {agent?.name ?? run.agentId}{' '}
              <span className="muted mono">v{run.agentVersion}</span>
            </div>
          </div>

          <div className="stat-card">
            <div className="stat-label">Pinned Runtime</div>
            <div style={{ fontWeight: 600, marginTop: 4, fontSize: 13 }}>
              {runtime?.name ?? runtimeTypeLabels[run.runtimeType]}
            </div>
          </div>

          <div className="stat-card">
            <div className="stat-label">Timing</div>
            <div style={{ fontWeight: 600, marginTop: 4, fontSize: 13 }}>
              <Clock size={12} aria-hidden="true" style={{ verticalAlign: '-1px', marginRight: 4 }} />
              {formatDuration(durationMs)}
            </div>
            <div className="muted" style={{ marginTop: 2 }}>
              {new Date(run.startedAt).toLocaleString()}
            </div>
          </div>

          <div className="stat-card">
            <div className="stat-label">Quality Rating</div>
            <div
              className="star-row"
              role="group"
              aria-label={`Rate run ${run.id} quality`}
              style={{ marginTop: 4 }}
            >
              {[1, 2, 3, 4, 5].map((star) => {
                const filled = (run.managerRating ?? 0) >= star;
                return (
                  <button
                    key={star}
                    type="button"
                    className={`star-btn ${filled ? 'filled' : ''}`}
                    title={`Rate ${star} out of 5`}
                    aria-label={`Rate ${star} out of 5`}
                    onClick={() => rateRun(run.id, star)}
                  >
                    <Star
                      size={15}
                      fill={filled ? 'currentColor' : 'none'}
                      aria-hidden="true"
                    />
                  </button>
                );
              })}
            </div>
            <div className="muted" style={{ marginTop: 2 }}>
              {run.managerRating ? `${run.managerRating}/5 rated` : 'Click to rate'}
            </div>
          </div>
        </div>

        {(needsRetry || run.errorMessage) && (
          <div className={`banner ${blocked ? 'banner-warning' : 'banner-danger'} run-failure`} role="alert">
            <div>
              <strong>{blocked ? 'Blocked' : run.state === 'interrupted' ? 'Interrupted' : 'Failure cause'}:</strong>{' '}
              {run.errorMessage || 'No error message was recorded.'}
              {needsRetry && <p><strong>Next steps:</strong> {nextStep(run, runtime?.connectivity === 'offline')}</p>}
            </div>
            <div className="row">
              {blocked && deliverableArtifacts.length > 0
                ? <button type="button" className="btn btn-sm" onClick={() => setActiveTab('artifacts')}>View report</button>
                : <button type="button" className="btn btn-sm" onClick={() => setActiveTab('logs')}>View logs</button>}
              {needsRetry && retryButton}
            </div>
          </div>
        )}
        {!!clarifications?.length && (
          <details className="memory-usage" open={blocked && !lastQuestion?.consumed}>
            <summary>Clarifications ({clarifications.length})</summary>
            {clarifications.map(({ request, answer, consumed }) => (
              <div className="clarification-history" key={request.number}>
                <strong>{request.question}</strong>
                <div>{answer ?? 'No answer received.'}</div>
                {answer && !consumed && <span className="field-hint">The runner did not acknowledge this answer.</span>}
              </div>
            ))}
          </details>
        )}
        {blocked && (
          <details className="clarified-retry">
            <summary className="btn btn-sm">Provide clarification &amp; retry</summary>
            <ClarificationForm retry clarification={lastQuestion?.consumed ? undefined : lastQuestion}
              disabled={retrying} onRespond={handleRetry} />
          </details>
        )}
        {retryError && <p className="banner banner-danger" role="alert">{retryError}</p>}

        {run.attentionNote && (
          <div className="banner banner-warning" style={{ marginTop: 12 }}>
            <div className="row" style={{ gap: 8 }}>
              <AlertTriangle size={15} aria-hidden="true" />
              <span>
                <strong>Attention Flagged:</strong> {run.attentionNote}
              </span>
            </div>
          </div>
        )}

        {run.output && (
          <div className={`banner ${needsRetry ? 'banner-info' : 'banner-success'}`} style={{ marginTop: 12 }}>
            <div style={{ flex: 1 }}>
              <strong>Output Summary</strong>
              <div style={{ marginTop: 4, whiteSpace: 'pre-wrap' }}>{run.output}</div>
            </div>
            {deliverableArtifacts.length > 0 && activeTab !== 'artifacts' && (
              <button
                type="button"
                className="btn btn-sm"
                onClick={() => setActiveTab('artifacts')}
              >
                <FileCheck2 size={13} aria-hidden="true" /> View Standalone Output
              </button>
            )}
          </div>
        )}
      </div>

      {/* Sub-tabs: Deliverables & Artifacts, Event Timeline, Logs */}
      <div className="card">
        <div className="tabs" role="tablist" aria-label="Run inspection details">
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'artifacts'}
            className={`tab-btn ${activeTab === 'artifacts' ? 'active' : ''}`}
            onClick={() => setActiveTab('artifacts')}
          >
            <FileCheck2 size={13} aria-hidden="true" />
            Outputs &amp; Artifacts ({deliverableArtifacts.length} output
            {deliverableArtifacts.length === 1 ? '' : 's'}
            {diagnosticArtifacts.length > 0 ? ` · ${diagnosticArtifacts.length} diag` : ''})
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'timeline'}
            className={`tab-btn ${activeTab === 'timeline' ? 'active' : ''}`}
            onClick={() => setActiveTab('timeline')}
          >
            Event Timeline ({milestoneEvents.length}
            {toolEvents.length > 0 ? ` + ${toolEvents.length} tools` : ''})
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'logs'}
            className={`tab-btn ${activeTab === 'logs' ? 'active' : ''}`}
            onClick={() => setActiveTab('logs')}
          >
            <Terminal size={13} aria-hidden="true" />
            Logs ({run.logs.length})
          </button>
        </div>

        <div style={{ marginTop: 16 }}>
          {activeTab === 'artifacts' && (
            <>
              {run.artifacts.length === 0 ? (
                <div className="empty-state" style={{ padding: 28 }}>
                  <h3>{privateReport ? 'Local report only' : 'No artifacts produced'}</h3>
                  <p style={{ marginBottom: 0 }}>
                    {privateReport
                      ? <>Private reports are not uploaded. If saved, find this report on the runner at <code style={{ overflowWrap: 'anywhere' }}>{`%LOCALAPPDATA%\\AgentTeam\\Runner\\ScratchReports\\${run.id}.md`}</code> until local cleanup.</>
                      : 'This run did not export file artifacts. Check Event Timeline or Logs for details.'}
                  </p>
                </div>
              ) : (
                <div className="form-grid" style={{ gap: 18 }}>
                  {/* 1. Primary Standalone Deliverable Outputs */}
                  <div>
                    <div className="row-between" style={{ marginBottom: 10 }}>
                      <span className="stat-label" style={{ color: 'var(--success)' }}>
                        Primary Deliverable Outputs ({deliverableArtifacts.length})
                      </span>
                      <span className="muted">Standalone agent deliverables separate from raw transcript</span>
                    </div>

                    {deliverableArtifacts.length === 0 ? (
                      <div className="banner banner-info">
                        <span>
                          No standalone deliverable artifact was captured for this older run. Re-run
                          the task to automatically generate a standalone <code>-output.md</code>{' '}
                          artifact alongside transcript &amp; usage.
                        </span>
                      </div>
                    ) : (
                      <div className="form-grid">
                        {deliverableArtifacts.map((art) => (
                          <div key={art.id} className="artifact-card artifact-card-primary">
                            <div className="row-between" style={{ marginBottom: 10 }}>
                              <div>
                                <div className="row" style={{ gap: 8 }}>
                                  <span className="badge badge-success">
                                    <FileCheck2 size={11} aria-hidden="true" /> Primary Output
                                  </span>
                                  <strong className="mono">{art.name}</strong>
                                </div>
                                <div className="muted" style={{ marginTop: 3 }}>
                                  {art.mimeType} · {formatBytes(art.sizeBytes)} ·{' '}
                                  {new Date(art.createdAt).toLocaleString()}
                                </div>
                              </div>
                              <div className="row">
                                <button
                                  type="button"
                                  className="btn btn-sm"
                                  onClick={() => void handleCopyArtifact(art)}
                                >
                                  {copiedArtId === art.id ? (
                                    <>
                                      <Check size={13} aria-hidden="true" /> Copied
                                    </>
                                  ) : (
                                    <>
                                      <Copy size={13} aria-hidden="true" /> Copy
                                    </>
                                  )}
                                </button>
                                <button
                                  type="button"
                                  className="btn btn-primary"
                                  onClick={() => void handleDownload(art)}
                                >
                                  <Download size={15} aria-hidden="true" /> Download
                                </button>
                              </div>
                            </div>
                            <ArtifactPreview artifact={art} />
                          </div>
                        ))}
                      </div>
                    )}
                  </div>

                  {/* 2. Diagnostics: Transcript & Usage (collapsed by default) */}
                  {diagnosticArtifacts.length > 0 && (
                    <div>
                      <div className="row-between" style={{ marginBottom: 10 }}>
                        <span className="stat-label">
                          Run Diagnostics — Transcript &amp; Usage ({diagnosticArtifacts.length})
                        </span>
                        <span className="muted">Collapsed by default for readability</span>
                      </div>
                      <div className="form-grid" style={{ gap: 10 }}>
                        {diagnosticArtifacts.map((art) => {
                          const isExpanded = !!expandedDiagnosticIds[art.id];
                          const isTranscript = art.name.toLowerCase().includes('transcript');
                          return (
                            <div key={art.id} className="artifact-card artifact-card-diagnostic">
                              <div className="row-between">
                                <div className="row" style={{ gap: 8 }}>
                                  <button
                                    type="button"
                                    className="btn btn-ghost btn-sm"
                                    style={{ padding: '4px 6px' }}
                                    aria-expanded={isExpanded}
                                    onClick={() =>
                                      setExpandedDiagnosticIds((prev) => ({
                                        ...prev,
                                        [art.id]: !prev[art.id],
                                      }))
                                    }
                                  >
                                    {isExpanded ? (
                                      <ChevronDown size={14} aria-hidden="true" />
                                    ) : (
                                      <ChevronRight size={14} aria-hidden="true" />
                                    )}
                                  </button>
                                  <div>
                                    <div className="row" style={{ gap: 8 }}>
                                      <span className="badge badge-neutral">
                                        <FileText size={11} aria-hidden="true" />
                                        {isTranscript ? 'Transcript' : 'Usage Telemetry'}
                                      </span>
                                      <strong className="mono" style={{ fontSize: 13 }}>
                                        {art.name}
                                      </strong>
                                    </div>
                                    <div className="muted" style={{ marginTop: 2 }}>
                                      {art.mimeType} · {formatBytes(art.sizeBytes)}
                                    </div>
                                  </div>
                                </div>
                                <div className="row">
                                  <button
                                    type="button"
                                    className="btn btn-sm"
                                    onClick={() =>
                                      setExpandedDiagnosticIds((prev) => ({
                                        ...prev,
                                        [art.id]: !prev[art.id],
                                      }))
                                    }
                                  >
                                    {isExpanded ? 'Hide Preview' : 'Preview'}
                                  </button>
                                  <button
                                    type="button"
                                    className="btn btn-sm"
                                    onClick={() => void handleDownload(art)}
                                  >
                                    <Download size={13} aria-hidden="true" /> Download
                                  </button>
                                </div>
                              </div>
                              {isExpanded && (
                                <pre
                                  className="code-block artifact-preview-box"
                                  style={{ marginTop: 10 }}
                                >
                                  {art.content.length > 25_000
                                    ? `${art.content.slice(0, 25_000)}\n\n… (Preview truncated at 25 KB of ${formatBytes(art.sizeBytes)} — click Download for full file)`
                                    : art.content}
                                </pre>
                              )}
                            </div>
                          );
                        })}
                      </div>
                    </div>
                  )}
                </div>
              )}
            </>
          )}

          {activeTab === 'timeline' && (
            <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
              <div className="row-between">
                <div className="row" style={{ gap: 6 }}>
                  <button
                    type="button"
                    className={`btn btn-sm ${timelineFilter === 'milestones' ? 'btn-primary' : ''}`}
                    onClick={() => setTimelineFilter('milestones')}
                  >
                    Key Milestones ({milestoneEvents.length})
                  </button>
                  <button
                    type="button"
                    className={`btn btn-sm ${timelineFilter === 'tools' ? 'btn-primary' : ''}`}
                    onClick={() => setTimelineFilter('tools')}
                  >
                    Tool Calls ({toolEvents.length})
                  </button>
                  <button
                    type="button"
                    className={`btn btn-sm ${timelineFilter === 'all' ? 'btn-primary' : ''}`}
                    onClick={() => setTimelineFilter('all')}
                  >
                    All Events ({run.events.length})
                  </button>
                </div>

                {timelineFilter === 'milestones' && toolEvents.length > 0 && (
                  <span className="muted">
                    {toolEvents.length} tool call{toolEvents.length === 1 ? '' : 's'} collapsed
                  </span>
                )}
              </div>

              <div className="scrollable-timeline scrollable-timeline-lg">
                <div className="rail-timeline rail-timeline-compact">
                  {visibleEvents.map((ev) => {
                    const isExpanded = expandedEventId === ev.id;
                    const isTerminal = ev.type === 'completed';
                    return (
                      <div key={ev.id} className="rail-item">
                        <div className={`rail-dot ${isTerminal ? 'done' : ''}`}>{ev.sequence}</div>
                        <div className="rail-card compact-rail-card">
                          <div className="row-between">
                            <div className="row" style={{ gap: 8, minWidth: 0, flex: 1 }}>
                              <span className="tool-chip">{ev.type}</span>
                              <strong style={{ fontSize: 13, wordBreak: 'break-word' }}>
                                {ev.summary}
                              </strong>
                            </div>
                            <div className="row" style={{ flexShrink: 0 }}>
                              <span className="mono muted">
                                {new Date(ev.timestamp).toLocaleTimeString()}
                              </span>
                              <button
                                type="button"
                                className="btn btn-ghost btn-sm"
                                style={{ padding: '2px 6px', fontSize: 11.5 }}
                                onClick={() => setExpandedEventId(isExpanded ? null : ev.id)}
                              >
                                {isExpanded ? 'Hide' : 'Payload'}
                              </button>
                            </div>
                          </div>
                          {isExpanded && (
                            <pre className="code-block" style={{ marginTop: 8 }}>
                              {JSON.stringify(ev.rawPayload, null, 2)}
                            </pre>
                          )}
                        </div>
                      </div>
                    );
                  })}
                </div>
              </div>
            </div>
          )}

          {activeTab === 'logs' && <RunLogs logs={run.logs} />}
        </div>
      </div>
    </div>
  );
};
