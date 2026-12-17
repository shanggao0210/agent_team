import React, { useState } from 'react';
import {
  AlertTriangle,
  Clock,
  Download,
  FileText,
  RefreshCw,
  Star,
  Terminal,
} from 'lucide-react';
import { RUNTIME_TYPE_LABELS } from '../data/seed';
import { useAppStore } from '../store/AppStore';
import type { ArtifactRecord, RunRecord } from '../types/domain';
import { formatDuration } from '../utils/performance';
import { AgentAvatar } from './AgentAvatar';
import { ConnectivityBadge, LifecycleBadge, RunStateBadge } from './StatusBadge';

function downloadArtifact(
  artifact: ArtifactRecord,
  useBackendDownload: boolean,
  getDownloadUrl: (runId: string, artifactId: string) => string
) {
  if (useBackendDownload) {
    const a = document.createElement('a');
    a.href = getDownloadUrl(artifact.runId, artifact.id);
    a.download = artifact.name;
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
    return;
  }
  const blob = new Blob([artifact.content], { type: artifact.mimeType });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = artifact.name;
  document.body.appendChild(a);
  a.click();
  document.body.removeChild(a);
  URL.revokeObjectURL(url);
}

interface RunDetailPanelProps {
  run: RunRecord;
  onRetryStarted?: (newRunId: string) => void;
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
    runtimes,
    retryRun,
    rateRun,
    appMode,
    backendConnected,
    getArtifactDownloadUrl,
  } = useAppStore();
  const [activeTab, setActiveTab] = useState<'timeline' | 'logs' | 'artifacts'>('timeline');
  const [expandedEventId, setExpandedEventId] = useState<string | null>(null);

  const task = tasks.find((t) => t.id === run.taskId);
  const agent = agents.find((a) => a.id === run.agentId);
  const runtime = runtimes.find((r) => r.id === run.runtimeId);

  const durationMs = run.endedAt
    ? Math.max(1000, new Date(run.endedAt).getTime() - new Date(run.startedAt).getTime())
    : null;

  const handleRetry = async () => {
    const res = await retryRun(run.id);
    if (!res.ok) {
      onFeedback?.({ type: 'danger', text: res.error });
    } else {
      onFeedback?.({
        type: 'success',
        text: `Retried task on ${runtime?.name ?? run.runtimeId}. Switched to Current view.`,
      });
      onRetryStarted?.(res.run.id);
    }
  };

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
                lifecycle={agent.lifecycle}
                connectivity={runtime?.connectivity}
                executionState={agent.executionState}
                showPresence
              />
            )}
            <div style={{ minWidth: 0 }}>
              <div className="row" style={{ marginBottom: 6 }}>
                <span className="mono muted">{run.id}</span>
                <RunStateBadge state={run.state} />
                {agent && <LifecycleBadge lifecycle={agent.lifecycle} />}
                {runtime && <ConnectivityBadge connectivity={runtime.connectivity} />}
              </div>
              <h3 className="card-title" style={{ lineHeight: 1.35 }}>
                {task?.objective ?? run.taskId}
              </h3>
              {task?.inputs && (
                <p className="card-subtitle">
                  <strong>Inputs / Path:</strong> {task.inputs}
                </p>
              )}
            </div>
          </div>

          <button
            type="button"
            className="btn btn-primary btn-sm"
            onClick={handleRetry}
          >
            <RefreshCw size={13} aria-hidden="true" /> Re-run Safely
          </button>
        </div>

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
              {runtime?.name ?? RUNTIME_TYPE_LABELS[run.runtimeType]}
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

        {run.errorMessage && (
          <div className="banner banner-danger" style={{ marginTop: 14 }} role="alert">
            <span>
              <strong>Error:</strong> {run.errorMessage}
            </span>
          </div>
        )}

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
          <div className="banner banner-success" style={{ marginTop: 12 }}>
            <div>
              <strong>Output Summary</strong>
              <div style={{ marginTop: 4 }}>{run.output}</div>
            </div>
          </div>
        )}
      </div>

      {/* Sub-tabs: Event Timeline, Logs, Artifacts */}
      <div className="card">
        <div className="tabs" role="tablist" aria-label="Run inspection details">
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'timeline'}
            className={`tab-btn ${activeTab === 'timeline' ? 'active' : ''}`}
            onClick={() => setActiveTab('timeline')}
          >
            Event Timeline ({run.events.length})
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
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'artifacts'}
            className={`tab-btn ${activeTab === 'artifacts' ? 'active' : ''}`}
            onClick={() => setActiveTab('artifacts')}
          >
            <FileText size={13} aria-hidden="true" />
            Artifacts ({run.artifacts.length})
          </button>
        </div>

        <div style={{ marginTop: 16 }}>
          {activeTab === 'timeline' && (
            <div className="rail-timeline">
              {run.events.map((ev) => {
                const isExpanded = expandedEventId === ev.id;
                const isTerminal = ev.type === 'completed';
                return (
                  <div key={ev.id} className="rail-item">
                    <div className={`rail-dot ${isTerminal ? 'done' : ''}`}>{ev.sequence}</div>
                    <div className="rail-card">
                      <div className="row-between">
                        <div className="row">
                          <span className="tool-chip">{ev.type}</span>
                          <strong>{ev.summary}</strong>
                        </div>
                        <span className="mono muted">
                          {new Date(ev.timestamp).toLocaleTimeString()}
                        </span>
                      </div>
                      <div className="row-between" style={{ marginTop: 6 }}>
                        <span className="muted">Actor: {ev.actor}</span>
                        <button
                          type="button"
                          className="btn btn-ghost btn-sm"
                          onClick={() => setExpandedEventId(isExpanded ? null : ev.id)}
                        >
                          {isExpanded ? 'Hide Raw Payload' : 'Inspect Payload'}
                        </button>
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
          )}

          {activeTab === 'logs' && (
            <pre className="terminal-box" aria-label="Execution logs">
              {run.logs.length > 0 ? run.logs.join('\n') : 'No console logs captured for this run.'}
            </pre>
          )}

          {activeTab === 'artifacts' && (
            <>
              {run.artifacts.length === 0 ? (
                <div className="empty-state" style={{ padding: 28 }}>
                  <h3>No artifacts produced</h3>
                  <p style={{ marginBottom: 0 }}>
                    This run did not export file artifacts. Check Event Timeline or Logs for details.
                  </p>
                </div>
              ) : (
                <div className="form-grid">
                  {run.artifacts.map((art) => (
                    <div
                      key={art.id}
                      style={{
                        border: '1px solid var(--border-subtle)',
                        borderRadius: 10,
                        padding: 14,
                      }}
                    >
                      <div className="row-between" style={{ marginBottom: 10 }}>
                        <div>
                          <strong className="mono">{art.name}</strong>
                          <div className="muted">
                            {art.mimeType} · {art.sizeBytes} bytes ·{' '}
                            {new Date(art.createdAt).toLocaleString()}
                          </div>
                        </div>
                        <button
                          type="button"
                          className="btn btn-primary btn-sm"
                          onClick={() =>
                            downloadArtifact(
                              art,
                              appMode !== 'simulate' && backendConnected,
                              getArtifactDownloadUrl
                            )
                          }
                        >
                          <Download size={13} aria-hidden="true" /> Download
                        </button>
                      </div>
                      <pre className="code-block">{art.content}</pre>
                    </div>
                  ))}
                </div>
              )}
            </>
          )}
        </div>
      </div>
    </div>
  );
};
