import React, { useEffect, useState } from 'react';
import {
  AlertCircle,
  ArrowUpRight,
  Award,
  CheckCircle2,
  Clock,
  FileText,
  MessageSquarePlus,
  Send,
  Star,
  Target,
  TrendingUp,
  X,
} from 'lucide-react';
import { useAppStore } from '../store/AppStore';
import { getToolLabel } from '../data/seed';
import type { AgentDefinition, CoachingNote } from '../types/domain';
import { computeAgentPerformance, formatDuration } from '../utils/performance';
import { learningMetrics } from '../utils/notebook';
import { AgentAvatar } from './AgentAvatar';
import { AgentStatusBadges, RunStateBadge } from './StatusBadge';
import { AgentNotebookPanel } from './AgentNotebookPanel';

interface AgentPerformanceDrawerProps {
  agent: AgentDefinition;
  initialTab?: 'Overview' | 'Ask Agent';
  onClose: () => void;
  onAssignTask: (agent: AgentDefinition) => void;
}

export const AgentPerformanceDrawer: React.FC<AgentPerformanceDrawerProps> = ({
  agent,
  initialTab = 'Overview',
  onClose,
  onAssignTask,
}) => {
  const { runs, tasks, runtimes, agentStatuses, rateRun, addCoachingNote, navigate, openRunInWorkCenter, appMode, runnerApi } =
    useAppStore();
  const [noteCategory, setNoteCategory] = useState<CoachingNote['category']>('coaching');
  const [noteText, setNoteText] = useState('');
  const [feedbackStatus, setFeedbackStatus] = useState<{ run: string; error?: string; saving?: boolean }>();
  const [tab, setTab] = useState<'Overview' | 'Memory' | 'Ask Agent'>(initialTab);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [onClose]);

  const perf = computeAgentPerformance(agent, runs);
  const runner = runtimes.find(rt => rt.id === agent.defaultRuntimeId);
  const status = agentStatuses[agent.id];
  const agentRuns = runs
    .filter((r) => r.agentId === agent.id)
    .sort((a, b) => new Date(b.startedAt).getTime() - new Date(a.startedAt).getTime());
  const learning = learningMetrics(agentRuns, tasks);

  const standingBadgeClass =
    perf.standing === 'top_performer'
      ? 'badge-success'
      : perf.standing === 'reliable'
      ? 'badge-info'
      : perf.standing === 'low_score'
      ? 'badge-warning'
      : 'badge-neutral';

  const handleAddNote = (e: React.FormEvent) => {
    e.preventDefault();
    if (!noteText.trim()) return;
    addCoachingNote(agent.id, noteCategory, noteText);
    setNoteText('');
  };

  return (
    <div
      className="drawer-backdrop"
      role="dialog"
      aria-modal="true"
      aria-labelledby="perf-drawer-title"
      onClick={onClose}
    >
      <div className="drawer-panel" onClick={(e) => e.stopPropagation()}>
        {/* Header */}
        <div className="drawer-header">
          <div className="row" style={{ gap: 14, flexWrap: 'nowrap' }}>
            <AgentAvatar
              name={agent.name}
              initials={agent.avatarInitials}
              accentColor={agent.accentColor}
              avatarStyle={agent.avatarStyle}
              size={56}
              status={status}
              decorative
            />
            <div>
              <div className="row" style={{ marginBottom: 4 }}>
                <h2 id="perf-drawer-title" style={{ margin: 0, fontSize: 19, fontWeight: 800 }}>
                  {agent.name} — Agent details
                </h2>
              </div>
              <div className="row">
                <span className="muted" style={{ fontSize: 13 }}>
                  {agent.role} · v{agent.currentVersion}
                </span>
                <span className={`badge ${standingBadgeClass}`}>
                  <Award size={12} aria-hidden="true" /> {perf.standingLabel}
                </span>
                <AgentStatusBadges status={status} />
              </div>
            </div>
          </div>

          <button
            type="button"
            className="btn btn-ghost btn-sm"
            aria-label="Close agent details"
            autoFocus
            onClick={onClose}
          >
            <X size={18} aria-hidden="true" />
          </button>
        </div>

        <div className="tabs agent-tabs" role="group" aria-label="Agent details">
          {(['Overview', 'Memory', 'Ask Agent'] as const).map(name =>
            <button key={name} type="button" className={`tab-btn${tab === name ? ' active' : ''}`}
              aria-pressed={tab === name} onClick={() => setTab(name)}>{name}</button>)}
        </div>
        {tab !== 'Overview' ? (
          <AgentNotebookPanel key={`${appMode}:${runnerApi.baseUrl}:${agent.id}:${tab}`} agent={agent} tab={tab} onClose={onClose} />
        ) : <div className="drawer-body">
          <section className="agent-configuration">
            <h3 className="card-title">Configuration</h3>
            {agent.tagline && <p>{agent.tagline}</p>}
            <p><strong>Default runner:</strong> {runner?.name ?? agent.defaultRuntimeId}</p>
            <p><strong>{agent.runtimeType === 'hosted_simulator' ? 'Simulated tools' : 'Tool permissions'}:</strong>{' '}
              {runner?.device?.profile?.delegated
                ? `Delegated to local Copilot · ${runner.device.profile.shareReports && agent.allowedTools.includes('share_report')
                  ? (runner.device.profile.workCenter ? 'Redacted reports including scratch' : 'Redacted workspace reports shared') : 'Local reports only'}`
                : agent.allowedTools.map(getToolLabel).join(', ') || 'Prompt-only'}</p>
            <details>
              <summary>Working instructions · v{agent.currentVersion}</summary>
              <p className="task-objective">{agent.instructions}</p>
              <span className="muted">Updated {new Date(agent.updatedAt).toLocaleString()}</span>
            </details>
          </section>
          {/* Core KPI Grid */}
          <div className="perf-kpi-grid">
            <div className="perf-kpi">
              <div className="perf-kpi-label">
                <CheckCircle2 size={13} aria-hidden="true" /> Delivery Reliability
              </div>
              <div className="perf-kpi-value">
                {perf.deliveryRate !== null ? `${perf.deliveryRate}%` : 'No baseline'}
              </div>
              <div className="muted">
                {perf.completedRuns} completed · {perf.blockedRuns} blocked · {perf.failedRuns} failed or interrupted
              </div>
            </div>

            <div className="perf-kpi">
              <div className="perf-kpi-label">
                <Clock size={13} aria-hidden="true" /> Avg Turnaround
              </div>
              <div className="perf-kpi-value">{formatDuration(perf.avgDurationMs)}</div>
              <div className="muted">Across completed tasks</div>
            </div>

            <div className="perf-kpi">
              <div className="perf-kpi-label">
                <FileText size={13} aria-hidden="true" /> Deliverables Shipped
              </div>
              <div className="perf-kpi-value">{perf.completedRuns}</div>
              <div className="muted">{perf.artifactsDelivered} artifacts exported</div>
            </div>

            <div className="perf-kpi">
              <div className="perf-kpi-label">
                <Star size={13} aria-hidden="true" /> Manager Quality Score
              </div>
              <div className="perf-kpi-value">
                {perf.avgRating !== null ? `${perf.avgRating} / 5` : 'Unrated'}
              </div>
              <div className="muted">
                {perf.ratedRunCount > 0
                  ? `From ${perf.ratedRunCount} reviewed run${perf.ratedRunCount > 1 ? 's' : ''}`
                  : 'Rate deliverables below'}
              </div>
            </div>
          </div>

          <section className="memory-card">
            <div className="row-between">
              <h3 className="card-title">Learning signals</h3>
              <button className="btn btn-sm" onClick={() => setTab('Memory')}>Review lessons</button>
            </div>
            <div className="grid-two">
              <span>First-attempt success: <strong>{learning.first}</strong></span>
              <span>Repeated failures: <strong>{learning.repeated}</strong></span>
              <span>Memory used: <strong>{learning.recall}</strong></span>
              <span>Low ratings: <strong>{learning.corrections}</strong></span>
            </div>
            <span className="field-hint">Repeat failures compare the same objective, workspace and agent version after a failure. Low ratings are 1–3 stars among rated runs.</span>
          </section>

          {/* Strengths & Coaching Signals */}
          <div className="grid-two">
            <div className="desk-bubble">
              <div className="desk-bubble-label">
                <span className="row" style={{ gap: 5, color: 'var(--success)' }}>
                  <TrendingUp size={12} aria-hidden="true" /> Observed Strengths
                </span>
              </div>
              {perf.strengths.length > 0 ? (
                <ul style={{ margin: '4px 0 0', paddingLeft: 16 }}>
                  {perf.strengths.map((s, i) => (
                    <li key={i} style={{ marginBottom: 4 }}>
                      {s}
                    </li>
                  ))}
                </ul>
              ) : (
                <span className="muted">Complete more tasks to surface strength patterns.</span>
              )}
            </div>

            <div className="desk-bubble">
              <div className="desk-bubble-label">
                <span className="row" style={{ gap: 5, color: 'var(--warning)' }}>
                  <AlertCircle size={12} aria-hidden="true" /> Areas to review
                </span>
              </div>
              {perf.watchouts.length > 0 ? (
                <ul style={{ margin: '4px 0 0', paddingLeft: 16 }}>
                  {perf.watchouts.map((w, i) => (
                    <li key={i} style={{ marginBottom: 4 }}>
                      {w}
                    </li>
                  ))}
                </ul>
              ) : (
                <span className="muted">No active blockers or failure trends detected.</span>
              )}
            </div>
          </div>

          {/* Deliverables & Manager Quality Rating */}
          <section>
            <div className="row-between" style={{ marginBottom: 10 }}>
              <h3 className="card-title">Recent Deliverables & Quality Review</h3>
              <span className="muted">Click stars to rate {agent.name}’s output quality</span>
            </div>

            {agentRuns.length === 0 ? (
              <div className="empty-state" style={{ padding: 24 }}>
                <p style={{ margin: 0 }}>No runs yet. Assign a first task to evaluate performance.</p>
              </div>
            ) : (
              <div className="form-grid" style={{ gap: 10 }}>
                {agentRuns.map((run) => {
                  const task = tasks.find((t) => t.id === run.taskId);
                  const duration = run.endedAt
                    ? formatDuration(
                        new Date(run.endedAt).getTime() - new Date(run.startedAt).getTime()
                      )
                    : null;

                  return (
                    <div
                      key={run.id}
                      style={{
                        padding: '12px 14px',
                        borderRadius: 12,
                        border: '1px solid var(--border-subtle)',
                        background: 'var(--bg-surface-muted)',
                      }}
                    >
                      <div className="row-between">
                        <div className="row">
                          <RunStateBadge run={run} />
                          <strong>{task?.objective ?? run.taskId}</strong>
                        </div>
                        <button
                          type="button"
                          className="btn btn-ghost btn-sm"
                          onClick={() => {
                            onClose();
                            openRunInWorkCenter(run.id);
                          }}
                        >
                          Inspect <ArrowUpRight size={12} aria-hidden="true" />
                        </button>
                      </div>

                      {run.errorMessage && (
                        <div
                          style={{
                            marginTop: 6,
                            fontSize: 12.5,
                            color: 'var(--danger)',
                          }}
                        >
                          {run.errorMessage}
                        </div>
                      )}

                      <div className="row-between" style={{ marginTop: 8 }}>
                        <span className="muted">
                          {duration && <>Turnaround: <strong>{duration}</strong> · </>}{run.artifacts.length}{' '}
                          artifact{run.artifacts.length === 1 ? '' : 's'} ·{' '}
                          {new Date(run.startedAt).toLocaleTimeString()}
                        </span>

                        <div
                          className="star-row"
                          role="group"
                          aria-label={`Rate run ${run.id} quality`}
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
                                disabled={!!feedbackStatus?.saving}
                                onClick={() => {
                                  setFeedbackStatus({ run: run.id, saving: true });
                                  rateRun(run.id, star).then(() => setFeedbackStatus(undefined))
                                    .catch((reason: unknown) => setFeedbackStatus({ run: run.id,
                                      error: reason instanceof Error ? reason.message : 'Rating could not be saved.' }));
                                }}
                              >
                                <Star
                                  size={14}
                                  fill={filled ? 'currentColor' : 'none'}
                                  aria-hidden="true"
                                />
                              </button>
                            );
                          })}
                        </div>
                      </div>
                      {run.managerRating && run.endedAt && <form className="row" onSubmit={e => {
                        e.preventDefault();
                        const feedback = String(new FormData(e.currentTarget).get('feedback') ?? '').trim();
                        setFeedbackStatus({ run: run.id, saving: true });
                        rateRun(run.id, run.managerRating!, feedback).then(() => setFeedbackStatus({ run: run.id }))
                          .catch((reason: unknown) => setFeedbackStatus({ run: run.id,
                            error: reason instanceof Error ? reason.message : 'Feedback could not be saved.' }));
                      }}>
                        <input className="input feedback-input" name="feedback" aria-label="Run feedback"
                          placeholder="What should change next time?" defaultValue={run.managerFeedback} maxLength={1600} />
                        <button className="btn btn-sm" disabled={!!feedbackStatus?.saving}>Save feedback</button>
                      </form>}
                      {feedbackStatus?.run === run.id && <span role="status" className="field-hint">
                        {feedbackStatus.error ?? (feedbackStatus.saving ? 'Saving…' : 'Feedback saved.')}
                      </span>}
                    </div>
                  );
                })}
              </div>
            )}
          </section>

          {/* 1-on-1 Coaching Notes */}
          <section>
            <div className="row-between" style={{ marginBottom: 10 }}>
              <h3 className="card-title">Manager 1-on-1 Coaching Notes</h3>
              <button
                type="button"
                className="btn btn-sm"
                onClick={() => {
                  onClose();
                  navigate('roster');
                }}
              >
                <Target size={12} aria-hidden="true" /> Tune Instructions in Roster
              </button>
            </div>

            <form
              onSubmit={handleAddNote}
              style={{
                display: 'flex',
                gap: 8,
                marginBottom: 12,
                flexWrap: 'wrap',
              }}
            >
              <select
                className="select"
                style={{ width: 'auto' }}
                aria-label="Feedback category"
                value={noteCategory}
                onChange={(e) => setNoteCategory(e.target.value as CoachingNote['category'])}
              >
                <option value="praise">Praise</option>
                <option value="coaching">Coaching</option>
                <option value="goal">Growth Goal</option>
              </select>
              <input
                className="input"
                style={{ flex: 1, minWidth: 200 }}
                placeholder={`Record feedback or a next-sprint goal for ${agent.name}…`}
                value={noteText}
                onChange={(e) => setNoteText(e.target.value)}
              />
              <button type="submit" className="btn btn-primary btn-sm" disabled={!noteText.trim()}>
                <MessageSquarePlus size={13} aria-hidden="true" /> Add Note
              </button>
            </form>

            {(agent.coachingNotes ?? []).length === 0 ? (
              <p className="muted">No 1-on-1 notes recorded yet.</p>
            ) : (
              <div className="form-grid" style={{ gap: 8 }}>
                {(agent.coachingNotes ?? []).map((note) => (
                  <div
                    key={note.id}
                    style={{
                      padding: '10px 13px',
                      borderRadius: 10,
                      border: '1px solid var(--border-subtle)',
                      background: 'var(--bg-surface)',
                    }}
                  >
                    <div className="row-between" style={{ marginBottom: 4 }}>
                      <span
                        className={`badge ${
                          note.category === 'praise'
                            ? 'badge-success'
                            : note.category === 'coaching'
                            ? 'badge-warning'
                            : 'badge-info'
                        }`}
                      >
                        {note.category === 'praise'
                          ? 'Praise'
                          : note.category === 'coaching'
                          ? 'Coaching'
                          : 'Growth Goal'}
                      </span>
                      <span className="muted">{new Date(note.createdAt).toLocaleString()}</span>
                    </div>
                    <div style={{ fontSize: 13 }}>{note.text}</div>
                  </div>
                ))}
              </div>
            )}
          </section>
        </div>}

        {/* Footer */}
        <div className="drawer-footer">
          <button type="button" className="btn" onClick={onClose}>
            Close
          </button>
          <button
            type="button"
            className="btn btn-primary"
            disabled={agent.lifecycle !== 'active'}
            onClick={() => {
              onClose();
              onAssignTask(agent);
            }}
          >
            <Send size={13} aria-hidden="true" /> Assign Task
          </button>
        </div>
      </div>
    </div>
  );
};
