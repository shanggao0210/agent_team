import React, { useEffect, useMemo, useRef, useState } from 'react';
import {
  Activity,
  ArrowUpRight,
  CalendarClock,
  ChevronDown,
  ChevronUp,
  Clock,
  FileText,
  History,
  Layers,
  ListFilter,
  Pause,
  Pencil,
  Play,
  Plus,
  Search,
  Send,
  Square,
  Star,
  Terminal,
  Trash2,
  X,
} from 'lucide-react';
import { AgentAvatar } from '../components/AgentAvatar';
import { AssignTaskModal } from '../components/AssignTaskModal';
import { ClarificationForm } from '../components/ClarificationForm';
import { WorkspacePicker } from '../components/WorkspacePicker';
import { readWorkspace, workspaceLabel } from '../utils/workspace';
import { RunDetailPanel } from '../components/RunDetailPanel';
import { CopyRunLink, RunLogs } from '../components/RunTools';
import { AgentStatusBadges, ConnectivityBadge, RunStateBadge } from '../components/StatusBadge';
import { getToolLabel, HOSTED_TASK_EXAMPLE, LOCAL_TASK_PATH } from '../data/seed';
import { useAppStore } from '../store/AppStore';
import type {
  AgentDefinition,
  RunRecord,
  RunApproval,
  ScheduleFrequency,
  ScheduleRecord,
  TaskPriority,
} from '../types/domain';
import { currentClarification, formatDuration, getAgentStatus, isActiveRunState } from '../utils/performance';
import { nextOccurrence, scheduleWeekday, weekdays } from '../utils/schedule';

function defaultScheduleTime(next = new Date(Date.now() + 3_600_000)) {
  return new Date(next.getTime() - next.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
}

function RunDuration({ startedAt }: { startedAt: string }) {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(timer);
  }, []);
  const elapsed = now - Date.parse(startedAt);
  return <span title={`Started ${new Date(startedAt).toLocaleString()}`}>
    <Clock size={13} aria-hidden="true" /> Elapsed <strong>{elapsed < 1000 ? '<1s' : formatDuration(elapsed)}</strong>
  </span>;
}

function formatCountdown(iso: string): string {
  const diffMs = new Date(iso).getTime() - Date.now();
  if (diffMs <= 0) return 'Due soon';
  const mins = Math.round(diffMs / 60_000);
  if (mins < 60) return `In ${mins}m`;
  const hrs = Math.floor(mins / 60);
  const remMins = mins % 60;
  if (hrs < 24) return remMins > 0 ? `In ${hrs}h ${remMins}m` : `In ${hrs}h`;
  const days = Math.floor(hrs / 24);
  const remHrs = hrs % 24;
  return remHrs > 0 ? `In ${days}d ${remHrs}h` : `In ${days}d`;
}

function formatFrequencyLabel(freq: ScheduleFrequency): string {
  switch (freq) {
    case 'once':
      return 'One-time';
    case 'hourly':
      return 'Hourly';
    case 'daily':
      return 'Daily';
    case 'weekly':
      return 'Weekly';
  }
}

export function ApprovalReview({ approval, busy, submitted, onDecide }: {
  approval: RunApproval;
  busy: boolean;
  submitted?: boolean;
  onDecide: (allow: boolean) => void;
}) {
  const { request } = approval;
  const approved = approval.approved ?? submitted;
  const preview = request.tool === 'copilot_permission' && request.details;
  return <>
    <strong>{request.repository && `${request.repository} · `}{getToolLabel(request.tool)} · Approval #{request.number}</strong>
    <div>{request.description}</div>
    {preview ? <>
      <code dir="ltr" style={{ whiteSpace: 'pre-wrap' }}>{preview}</code>
      <span>Redacted preview, not the full input. Approve only this operation. Reject if the target or effect is unclear.</span>
      <details>
        <summary>Verification details</summary>
        <code>SHA-256: {request.digest}</code>
      </details>
    </> : <>
      <code>SHA-256: {request.digest}</code>
      {approved == null && <span>Verify the operation and digest on the device. Reject if you cannot verify them.</span>}
    </>}
    {approved == null ? <>
      <span>Expires {new Date(approval.expiresAt).toLocaleString()}.</span>
      <div className="row">
        <button className="btn btn-sm" disabled={busy} onClick={() => onDecide(false)}>Reject #{request.number}</button>
        <button className="btn btn-primary btn-sm" disabled={busy} onClick={() => onDecide(true)}>Approve once · #{request.number}</button>
      </div>
    </> : <span role="status">{approved ? 'Approved' : 'Rejected'} #{request.number} · Waiting for runner acknowledgement</span>}
  </>;
}

function ApprovalPanel({ approval }: { approval: RunApproval }) {
  const { runnerApi, refreshFromBackend } = useAppStore();
  const [busy, setBusy] = useState(false);
  const [submitted, setSubmitted] = useState<boolean>();
  const [error, setError] = useState('');
  const { request, approved } = approval;
  const decide = async (allow: boolean) => {
    if (busy || submitted != null || approved != null) return;
    setBusy(true);
    setError('');
    try {
      await runnerApi.decideApproval(request, allow);
      // A concurrent live update can supersede the refresh while the old request is still visible.
      setSubmitted(allow);
      void refreshFromBackend();
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Unable to confirm approval. Refresh to check the run.');
    } finally { setBusy(false); }
  };
  return (
    <section className="banner banner-warning" style={{ marginTop: 12 }} aria-label="Action approval">
      <div className="form-grid" style={{ minWidth: 0, overflowWrap: 'anywhere' }}>
        <ApprovalReview approval={approval} busy={busy} submitted={submitted} onDecide={decide} />
        {error && <div role="alert">{error}</div>}
      </div>
    </section>
  );
}

export const WorkCenterPage: React.FC = () => {
  const {
    agents,
    isStale,
    connectionError,
    agentStatuses,
    availableAgents,
    runtimes,
    isHostedBackend,
    runtimeTypeLabels,
    tasks,
    runs,
    schedules,
    activeWorkTab,
    setActiveWorkTab,
    workRoute,
    setSelectedRunId,
    setWorkFilters,
    openRunInWorkCenter,
    watchRun,
    cancelRun,
    runnerApi,
    refreshFromBackend,
    saveSchedule,
    toggleScheduleEnabled,
    deleteSchedule,
    triggerScheduleNow,
    navigate,
  } = useAppStore();

  const activeAgents = agents.filter((a) => a.lifecycle === 'active');
  const { runId: selectedRunId, filters: workFilters } = workRoute;

  const [feedback, setFeedback] = useState<{
    type: 'info' | 'danger' | 'success';
    text: string;
  } | null>(null);

  const [liveTraceMode, setLiveTraceMode] = useState<'split' | 'console' | 'milestones'>('split');
  const [showAllLiveEvents, setShowAllLiveEvents] = useState(false);
  const [openTraces, setOpenTraces] = useState<string[]>([]);
  const [assignment, setAssignment] = useState<AgentDefinition | null>(null);
  const {
    historyAgent, outcome: histStateFilter, search: histSearch, grouped: histGroupByAgent,
    scheduleAgent: scheduledAgentId, scheduleType: futureTypeFilter,
  } = workFilters;
  const histAgentFilter = agents.some(a => a.id === historyAgent) ? historyAgent : 'all';
  const futureAgentFilter = agents.some(a => a.id === scheduledAgentId) ? scheduledAgentId : 'all';

  const [showScheduleModal, setShowScheduleModal] = useState(false);
  const [editing, setEditing] = useState<ScheduleRecord>();
  const [deleting, setDeleting] = useState<ScheduleRecord>();
  const [pending, setPending] = useState(false);
  const deleteDialog = useRef<HTMLDialogElement>(null);
  const [schedName, setSchedName] = useState('');
  const [schedObjective, setSchedObjective] = useState('');
  const [schedInputs, setSchedInputs] = useState('');
  const [schedAgentId, setSchedAgentId] = useState(activeAgents[0]?.id ?? '');
  const scheduleAgent = activeAgents.find(a => a.id === schedAgentId);
  const runtimeId = editing && editing.agentId === schedAgentId ? editing.runtimeId : scheduleAgent?.defaultRuntimeId;
  const scheduleRuntime = runtimes.find(r => r.isMvpSupported && r.id === runtimeId && r.type === scheduleAgent?.runtimeType);
  const [schedPriority, setSchedPriority] = useState<TaskPriority>('normal');
  const [schedFrequency, setSchedFrequency] = useState<ScheduleFrequency>('once');
  const [weekday, setWeekday] = useState(0);
  const [schedRunAt, setSchedRunAt] = useState(defaultScheduleTime);
  const [previewTime, setPreviewTime] = useState(() => new Date());
  const timezone = Intl.DateTimeFormat().resolvedOptions().timeZone;
  const scheduleZone = editing?.timezone && editing.timezone !== 'Local' ? editing.timezone : timezone;
  const displayZone = schedFrequency === 'once' ? timezone : scheduleZone;
  const dayOfWeek = schedFrequency === 'weekly' ? weekday : undefined;
  const nextRun = useMemo(() => showScheduleModal
    ? nextOccurrence(schedFrequency, schedRunAt, previewTime, dayOfWeek, scheduleZone) : null,
    [showScheduleModal, schedFrequency, schedRunAt, previewTime, dayOfWeek, scheduleZone]);

  useEffect(() => {
    if (!showScheduleModal) return;
    const timer = window.setTimeout(() => setPreviewTime(new Date()), 60_000 - Date.now() % 60_000);
    return () => window.clearTimeout(timer);
  }, [showScheduleModal, previewTime]);

  const openSchedule = (schedule?: ScheduleRecord) => {
    setEditing(schedule);
    setSchedName(schedule?.name ?? '');
    setSchedObjective(schedule?.objective ?? '');
    setSchedInputs(schedule?.inputs ?? '');
    setSchedPriority(schedule?.priority ?? 'normal');
    setSchedAgentId(schedule?.agentId ?? activeAgents[0]?.id ?? '');
    setSchedFrequency(schedule?.frequency ?? 'once');
    setWeekday(schedule ? scheduleWeekday(schedule) : new Date().getDay());
    setSchedRunAt(!schedule ? defaultScheduleTime()
      : schedule.frequency === 'once' ? defaultScheduleTime(new Date(schedule.nextOccurrenceAt))
      : schedule.frequency === 'hourly' ? `00:${schedule.runAt.slice(-2)}` : schedule.runAt);
    setPreviewTime(new Date());
    setFeedback(null);
    setShowScheduleModal(true);
  };

  const currentRuns = useMemo(
    () =>
      runs
        .filter((r) => isActiveRunState(r.state))
        .sort((a, b) => new Date(b.startedAt).getTime() - new Date(a.startedAt).getTime()),
    [runs]
  );

  const historicalRuns = useMemo(
    () =>
      runs
        .filter((r) => !isActiveRunState(r.state))
        .sort((a, b) => new Date(b.startedAt).getTime() - new Date(a.startedAt).getTime()),
    [runs]
  );

  const selectedCard = useRef<HTMLElement>(null);
  const selectedCurrentId = currentRuns.find(run => run.id === selectedRunId)?.id;
  useEffect(() => {
    if (activeWorkTab !== 'active') return;
    for (const run of currentRuns) {
      if (run.id === selectedCurrentId || openTraces.includes(run.id)) watchRun(run);
    }
  }, [activeWorkTab, currentRuns, selectedCurrentId, openTraces, watchRun]);

  useEffect(() => {
    if (activeWorkTab !== 'active' || !selectedCurrentId) return;
    selectedCard.current?.focus({ preventScroll: true });
    selectedCard.current?.scrollIntoView({ block: 'start' });
  }, [activeWorkTab, selectedCurrentId, workRoute]);

  // Filtered historical runs
  const filteredHistoricalRuns = useMemo(() => {
    const q = histSearch.trim().toLowerCase();
    return historicalRuns.filter((run) => {
      if (histAgentFilter !== 'all' && run.agentId !== histAgentFilter) return false;
      if (histStateFilter !== 'all' && run.state !== histStateFilter) return false;
      if (!q) return true;
      const task = tasks.find((t) => t.id === run.taskId);
      const agent = agents.find((a) => a.id === run.agentId);
      return (
        run.id.toLowerCase().includes(q) ||
        (task?.objective ?? '').toLowerCase().includes(q) ||
        (run.output ?? '').toLowerCase().includes(q) ||
        (run.errorMessage ?? '').toLowerCase().includes(q) ||
        (agent?.name ?? '').toLowerCase().includes(q)
      );
    });
  }, [historicalRuns, histAgentFilter, histStateFilter, histSearch, tasks, agents]);

  const historicalGroupedByAgent = useMemo(() => {
    const groups: Array<{ agent: AgentDefinition | undefined; agentId: string; runs: RunRecord[] }> =
      [];
    const byId = new Map<string, RunRecord[]>();
    filteredHistoricalRuns.forEach((run) => {
      const list = byId.get(run.agentId) ?? [];
      list.push(run);
      byId.set(run.agentId, list);
    });
    byId.forEach((agentRuns, id) => {
      groups.push({
        agent: agents.find((a) => a.id === id),
        agentId: id,
        runs: agentRuns,
      });
    });
    return groups;
  }, [filteredHistoricalRuns, agents]);

  const selectedHistoricalRun = selectedRunId
    ? historicalRuns.find(run => run.id === selectedRunId) : filteredHistoricalRuns[0];
  const selectedOutsideFilter = selectedHistoricalRun && !filteredHistoricalRuns.includes(selectedHistoricalRun);

  // Filtered future tasks sorted chronologically
  const filteredFutureSchedules = useMemo(() => {
    return [...schedules]
      .filter((sc) => {
        if (futureAgentFilter !== 'all' && sc.agentId !== futureAgentFilter) return false;
        if (futureTypeFilter === 'once' && sc.frequency !== 'once') return false;
        if (futureTypeFilter === 'recurring' && sc.frequency === 'once') return false;
        if (futureTypeFilter === 'paused' && sc.enabled) return false;
        return true;
      })
      .sort(
        (a, b) =>
          new Date(a.nextOccurrenceAt).getTime() - new Date(b.nextOccurrenceAt).getTime()
      );
  }, [schedules, futureAgentFilter, futureTypeFilter]);

  const canCreateTask = activeAgents.length > 0 && !connectionError;
  const showToolbarAction = activeWorkTab === 'history' ||
    (activeWorkTab === 'scheduled' ? schedules.length > 0 : currentRuns.length > 0);

  const openAssignment = () => {
    setFeedback(null);
    setAssignment(availableAgents[0] ?? activeAgents[0]);
  };

  const handleSaveSchedule = async (e: React.FormEvent<HTMLFormElement>) => {
    e.preventDefault();
    if (pending) return;
    if (!schedName.trim() || !schedObjective.trim() || !scheduleAgent || !scheduleRuntime) {
      setFeedback({
        type: 'danger',
        text: 'Provide a task title, objective, and assigned agent.',
      });
      return;
    }
    const next = nextOccurrence(schedFrequency, schedRunAt, new Date(), dayOfWeek, scheduleZone);
    if (!next) {
      setFeedback({ type: 'danger', text: 'Choose a valid future time.' });
      return;
    }
    setPending(true);
    const saved = await saveSchedule({
      name: schedName,
      objective: schedObjective,
      inputs: schedInputs,
      ...readWorkspace(e.currentTarget),
      agentId: scheduleAgent.id,
      runtimeId: scheduleRuntime.id,
      priority: schedPriority,
      frequency: schedFrequency,
      dayOfWeek,
      runAt: schedFrequency === 'once' ? next.toISOString() : schedRunAt,
      timezone: scheduleZone,
    }, editing?.id).catch((e: unknown) => {
      setFeedback({ type: 'danger', text: e instanceof Error ? e.message : 'Could not schedule task.' });
      return null;
    });
    setPending(false);
    if (!saved) return;
    setShowScheduleModal(false);
    setFeedback({
      type: 'success',
      text: `${editing ? 'Updated' : 'Scheduled'} "${saved.name}" for ${scheduleAgent.name}.${saved.enabled ? '' : ' Schedule remains paused.'}`,
    });
  };

  const confirmDelete = async () => {
    if (!deleting || pending) return;
    setPending(true);
    try {
      await deleteSchedule(deleting.id);
      deleteDialog.current?.close();
      setFeedback({ type: 'success', text: `Deleted "${deleting.name}".` });
    } catch (error) {
      setFeedback({ type: 'danger', text: error instanceof Error ? error.message : 'Could not delete schedule.' });
    } finally {
      setPending(false);
    }
  };

  const renderHistoricalRunItem = (run: RunRecord, showAgentAvatar: boolean) => {
    const task = tasks.find((t) => t.id === run.taskId);
    const agent = agents.find((a) => a.id === run.agentId);
    const isSelected = selectedHistoricalRun?.id === run.id;
    const durationMs = run.endedAt
      ? Math.max(1000, new Date(run.endedAt).getTime() - new Date(run.startedAt).getTime())
      : null;

    return (
      <button
        key={run.id}
        type="button"
        className={`history-run-item ${isSelected ? 'selected' : ''}`}
        aria-current={isSelected ? 'true' : undefined}
        onClick={() => setSelectedRunId(run.id)}
      >
        <div className="row-between" style={{ gap: 8, width: '100%' }}>
          <div className="row" style={{ gap: 8, minWidth: 0 }}>
            {showAgentAvatar && agent && (
              <AgentAvatar
                name={agent.name}
                initials={agent.avatarInitials}
                accentColor={agent.accentColor}
                avatarStyle={agent.avatarStyle}
                size={26}
              />
            )}
            <RunStateBadge run={run} />
            {showAgentAvatar && (
              <strong style={{ fontSize: 12.5 }}>{agent?.name ?? run.agentId}</strong>
            )}
          </div>
          <span className="muted" style={{ fontSize: 11.5, flexShrink: 0 }}>
            {new Date(run.startedAt).toLocaleTimeString([], {
              hour: '2-digit',
              minute: '2-digit',
            })}
          </span>
        </div>

        <div className="history-run-title task-objective">{task?.objective ?? run.taskId}</div>

        <div className="row" style={{ gap: 10, fontSize: 11.5, color: 'var(--text-muted)' }}>
          <span>
            <Clock size={11} aria-hidden="true" style={{ verticalAlign: '-1px', marginRight: 3 }} />
            {formatDuration(durationMs)}
          </span>
          {run.artifacts.length > 0 && (
            <span>
              <FileText
                size={11}
                aria-hidden="true"
                style={{ verticalAlign: '-1px', marginRight: 3 }}
              />
              {run.artifacts.length} artifact{run.artifacts.length === 1 ? '' : 's'}
            </span>
          )}
          {typeof run.managerRating === 'number' && (
            <span style={{ color: '#f59e0b', fontWeight: 700 }}>
              <Star
                size={11}
                fill="#f59e0b"
                color="#f59e0b"
                aria-hidden="true"
                style={{ verticalAlign: '-1px', marginRight: 2 }}
              />
              {run.managerRating}
            </span>
          )}
        </div>
      </button>
    );
  };

  return (
    <div className="page-content work-center">
      {feedback && !showScheduleModal && !deleting && (
        <div
          className={`banner ${
            feedback.type === 'danger'
              ? 'banner-danger'
              : feedback.type === 'success'
              ? 'banner-success'
              : 'banner-info'
          }`}
          role="status"
        >
          <span>{feedback.text}</span>
          <button
            type="button"
            className="btn btn-ghost btn-sm"
            onClick={() => setFeedback(null)}
          >
            Dismiss
          </button>
        </div>
      )}

      {selectedRunId && !runs.some(run => run.id === selectedRunId) && (
        <div role="alert" className="banner banner-warning">
          {isStale ? 'This run was not in the last sync. Reconnect to check again.'
            : 'This run was not found in this workspace.'}
          <button className="btn btn-sm" onClick={() => setSelectedRunId(null)}>Dismiss</button>
        </div>
      )}

      <div className="row-between">
        <div className="tabs" role="tablist" aria-label="Work Center views">
          <button
            type="button"
            role="tab"
            aria-selected={activeWorkTab === 'active'}
            className={`tab-btn ${activeWorkTab === 'active' ? 'active' : ''}`}
            onClick={() => setActiveWorkTab('active')}
          >
            <Activity size={14} aria-hidden="true" />
            Active ({currentRuns.length})
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={activeWorkTab === 'history'}
            className={`tab-btn ${activeWorkTab === 'history' ? 'active' : ''}`}
            onClick={() => setActiveWorkTab('history')}
          >
            <History size={14} aria-hidden="true" />
            History ({historicalRuns.length})
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={activeWorkTab === 'scheduled'}
            className={`tab-btn ${activeWorkTab === 'scheduled' ? 'active' : ''}`}
            onClick={() => setActiveWorkTab('scheduled')}
          >
            <CalendarClock size={14} aria-hidden="true" />
            Scheduled ({schedules.length})
          </button>
        </div>

        {canCreateTask && showToolbarAction && <div className="row">
          {activeWorkTab === 'scheduled' ? (
            <button
              type="button"
              className="btn btn-primary btn-sm"
              onClick={() => openSchedule()}
            >
              <Plus size={14} aria-hidden="true" /> Schedule Task
            </button>
          ) : (
            <button
              type="button"
              className="btn btn-primary btn-sm"
              onClick={openAssignment}
            >
              <Send size={13} aria-hidden="true" /> Assign Task
            </button>
          )}
        </div>}
      </div>

      {activeWorkTab === 'active' && (
        <>
          <section className="card" aria-label="Active tasks currently running">
            <div className="card-header">
              <div>
                <h2 className="card-title">
                  Active Tasks ({currentRuns.length})
                </h2>
                <p className="card-subtitle">
                  Open a live trace to follow milestones and search console output.
                </p>
              </div>
              {historicalRuns.length > 0 && (
                <button
                  type="button"
                  className="btn btn-sm"
                  onClick={() => setActiveWorkTab('history')}
                >
                  View Completed Runs <ArrowUpRight size={12} aria-hidden="true" />
                </button>
              )}
            </div>

            {currentRuns.length === 0 ? (
              <div className="empty-state">
                <h3>{isStale ? 'No active tasks at last sync' : 'No tasks running right now'}</h3>
                <p>
                  {isStale ? 'Reconnect to check current activity.' : availableAgents.length > 0
                    ? 'Assign a new task or trigger a scheduled routine.'
                    : activeAgents.length ? 'No agents are ready to start a task immediately.'
                    : agents.length ? 'Activate an agent in Agent Roster to start a task.'
                    : 'Onboard your first agent in Agent Roster to start a task.'}
                </p>
                <div className="row" style={{ justifyContent: 'center' }}>
                  {canCreateTask && (
                    <button type="button" className="btn btn-primary" onClick={openAssignment}>
                      <Send size={14} aria-hidden="true" /> Assign Task
                    </button>
                  )}
                  <button
                    type="button"
                    className="btn"
                    onClick={() => setActiveWorkTab('scheduled')}
                  >
                    Browse Scheduled Tasks
                  </button>
                </div>
              </div>
            ) : (
              <div className="form-grid">
                {currentRuns.map((run) => {
                  const task = tasks.find((t) => t.id === run.taskId);
                  const agent = agents.find((a) => a.id === run.agentId);
                  const runtime = runtimes.find((r) => r.id === run.runtimeId);
                  const latestEvent = run.events[run.events.length - 1];
                  const isSelected = selectedCurrentId === run.id;
                  const isExpanded = isSelected || openTraces.includes(run.id);
                  const clarification = currentClarification(run);
                  const approval = run.dispatch?.approval;
                  const canCancel =
                    run.state === 'queued' ||
                    run.state === 'running' ||
                    run.state === 'waiting';

                  return (
                    <article
                      key={run.id}
                      ref={isSelected ? selectedCard : undefined}
                      tabIndex={-1}
                      className={`current-task-card${isSelected ? ' selected' : ''}`}
                      aria-label={`Active task for ${agent?.name ?? run.agentId}`}
                    >
                      <div className="row-between" style={{ alignItems: 'flex-start' }}>
                        <div className="row" style={{ gap: 14, alignItems: 'flex-start', flexWrap: 'nowrap' }}>
                          {agent && (
                            <AgentAvatar
                              name={agent.name}
                              initials={agent.avatarInitials}
                              accentColor={agent.accentColor}
                              avatarStyle={agent.avatarStyle}
                              size={48}
                              status={getAgentStatus(agent, runtime, run)}
                            />
                          )}
                          <div>
                            <div className="row" style={{ gap: 8, marginBottom: 4 }}>
                              <strong style={{ fontSize: 15 }}>
                                {agent?.name ?? run.agentId}
                              </strong>
                              {agent && <span className="muted">{agent.role}</span>}
                              <RunStateBadge run={run} />
                              {task?.priority === 'high' && (
                                <span className="badge badge-danger">High Priority</span>
                              )}
                            </div>
                            <h3 className="card-title task-objective" style={{ fontSize: 15.5 }}>
                              {task?.objective ?? run.taskId}
                            </h3>
                            {task?.inputs && (
                              <div className="muted" style={{ marginTop: 3 }}>
                                Context: {task.inputs}
                              </div>
                            )}
                          </div>
                        </div>

                        <div className="row">
                          <button
                            type="button"
                            className="btn btn-sm"
                            aria-expanded={isExpanded}
                            onClick={() => {
                              if (isExpanded) {
                                setOpenTraces(ids => ids.filter(id => id !== run.id));
                                if (isSelected) setSelectedRunId(null);
                              } else {
                                if (selectedCurrentId && !openTraces.includes(selectedCurrentId)) {
                                  setOpenTraces(ids => [...ids, selectedCurrentId]);
                                }
                                setSelectedRunId(run.id);
                              }
                            }}
                          >
                            <Terminal size={12} aria-hidden="true" />
                            {isExpanded ? 'Hide Live Trace' : 'Live Trace'}
                            {isExpanded ? (
                              <ChevronUp size={13} aria-hidden="true" />
                            ) : (
                              <ChevronDown size={13} aria-hidden="true" />
                            )}
                          </button>
                          <CopyRunLink runId={run.id} />
                          {canCancel && (
                            <button
                              type="button"
                              className="btn btn-danger btn-sm"
                              onClick={async () => {
                                try {
                                  const res = await cancelRun(run.id);
                                  setFeedback({ type: res.ok ? 'info' : 'danger', text: res.message });
                                } catch (error) {
                                  setFeedback({ type: 'danger', text: error instanceof Error ? error.message : 'Could not confirm Stop. Check the latest run status.' });
                                }
                              }}
                            >
                              <Square size={11} aria-hidden="true" /> Stop
                            </button>
                          )}
                        </div>
                      </div>

                      {clarification && (
                        <section className="banner banner-warning" style={{ marginTop: 12 }} aria-label="Clarification needed">
                          <ClarificationForm key={`${clarification.request.attempt.attemptId}:${clarification.request.number}`}
                            clarification={clarification} onRespond={async answer => {
                              await runnerApi.answerClarification(clarification.request, answer);
                              await refreshFromBackend();
                            }} />
                        </section>
                      )}
                      {run.state === 'waiting' && approval && !approval.consumed && (
                        <ApprovalPanel key={`${approval.request.attempt.attemptId}:${approval.request.number}:${approval.request.digest}`}
                          approval={approval} />
                      )}
                      <div className="row active-run-meta">
                        <RunDuration startedAt={run.startedAt} />
                        <span>Runner <strong>{runtime?.name ?? runtimeTypeLabels[run.runtimeType]}</strong></span>
                        <ConnectivityBadge connectivity={runtime?.connectivity ?? 'unknown'} />
                        {task?.workspace && <span>Workspace: {workspaceLabel(task)}</span>}
                        {run.state === 'queued' && run.dispatch && !run.dispatch.attemptId &&
                          <span>Queued until {new Date(run.dispatch.queueUntil).toLocaleString()}</span>}
                      </div>
                      <div className="desk-bubble">
                        <div className="desk-bubble-label">
                          <span>Latest activity · {new Date(latestEvent?.timestamp ?? run.startedAt).toLocaleString()}</span>
                          <span>Started {new Date(run.startedAt).toLocaleTimeString()}</span>
                        </div>
                        <div className="row-between">
                          <span>
                            {latestEvent ? (
                              <>
                                <span className="tool-chip" style={{ marginRight: 8 }}>
                                  {latestEvent.type}
                                </span>
                                <strong>{latestEvent.summary}</strong>
                              </>
                            ) : (
                              'Initializing execution…'
                            )}
                          </span>
                          <span className="mono muted">{run.id}</span>
                        </div>
                      </div>

                      {isExpanded && (() => {
                        const keyEvents = run.events.filter((ev) => ev.type !== 'tool_called');
                        const toolEventCount = run.events.length - keyEvents.length;
                        const visibleLiveEvents = showAllLiveEvents ? run.events : keyEvents;

                        return (
                          <div style={{ marginTop: 14, display: 'flex', flexDirection: 'column', gap: 10 }}>
                            <div className="row-between">
                              <div className="tabs" role="tablist" aria-label="Live trace layout">
                                <button
                                  type="button"
                                  role="tab"
                                  aria-selected={liveTraceMode === 'split'}
                                  className={`tab-btn ${liveTraceMode === 'split' ? 'active' : ''}`}
                                  onClick={() => setLiveTraceMode('split')}
                                >
                                  Split View
                                </button>
                                <button
                                  type="button"
                                  role="tab"
                                  aria-selected={liveTraceMode === 'console'}
                                  className={`tab-btn ${liveTraceMode === 'console' ? 'active' : ''}`}
                                  onClick={() => setLiveTraceMode('console')}
                                >
                                  <Terminal size={12} aria-hidden="true" /> Full Console ({run.logs.length})
                                </button>
                                <button
                                  type="button"
                                  role="tab"
                                  aria-selected={liveTraceMode === 'milestones'}
                                  className={`tab-btn ${liveTraceMode === 'milestones' ? 'active' : ''}`}
                                  onClick={() => setLiveTraceMode('milestones')}
                                >
                                  Milestones ({run.events.length})
                                </button>
                              </div>

                              {liveTraceMode !== 'console' && toolEventCount > 0 && (
                                <button
                                  type="button"
                                  className="btn btn-sm"
                                  onClick={() => setShowAllLiveEvents((v) => !v)}
                                >
                                  {showAllLiveEvents
                                    ? `Key Milestones Only (${keyEvents.length})`
                                    : `Show All + ${toolEventCount} Tool Calls`}
                                </button>
                              )}
                            </div>

                            <div className={liveTraceMode === 'split' ? 'live-trace-grid' : ''}>
                              {liveTraceMode !== 'console' && (
                                <div>
                                  <div className="stat-label" style={{ marginBottom: 8 }}>
                                    {showAllLiveEvents
                                      ? `All Live Events (${run.events.length})`
                                      : `Key Milestones (${keyEvents.length} · ${toolEventCount} tool calls hidden)`}
                                  </div>
                                  <div className="scrollable-timeline">
                                    <div className="rail-timeline rail-timeline-compact">
                                      {visibleLiveEvents.map((ev) => (
                                        <div key={ev.id} className="rail-item">
                                          <div className="rail-dot">{ev.sequence}</div>
                                          <div className="rail-card compact-rail-card">
                                            <div className="row-between">
                                              <span className="tool-chip">{ev.type}</span>
                                              <span className="mono muted">
                                                {new Date(ev.timestamp).toLocaleTimeString()}
                                              </span>
                                            </div>
                                            <div style={{ marginTop: 4, fontSize: 12.5 }}>{ev.summary}</div>
                                          </div>
                                        </div>
                                      ))}
                                    </div>
                                  </div>
                                </div>
                              )}

                              {liveTraceMode !== 'milestones' && (
                                <div>
                                  <div className="stat-label" style={{ marginBottom: 8 }}>
                                    Live Console Output ({run.logs.length} lines)
                                  </div>
                                  <RunLogs logs={run.logs} />
                                </div>
                              )}
                            </div>
                          </div>
                        );
                      })()}
                    </article>
                  );
                })}
              </div>
            )}
          </section>

          {/* Available / Idle Agents */}
          <section className="card" aria-label="Available agents">
            <div className="card-header">
              <div>
                <h2 className="card-title">
                  Available Agents{isStale && ' at last sync'} ({availableAgents.length})
                </h2>
                <p className="card-subtitle">
                  Active teammates with a ready runner and no work in progress.
                </p>
              </div>
            </div>

            {activeAgents.length === 0 ? (
              <div className="banner banner-warning">
                <span>{isStale ? 'No active teammates at last sync.' : 'Activate or onboard a teammate in Agent Roster.'}</span>
                <button
                  type="button"
                  className="btn btn-sm"
                  onClick={() => navigate('roster')}
                >
                  Open Agent Roster
                </button>
              </div>
            ) : availableAgents.length === 0 ? (
              <p className="muted" style={{ margin: 0 }}>
                Check active tasks and runner status in Execution Environments.
              </p>
            ) : (
              <div className="idle-agent-grid">
                {availableAgents.map((member) => {
                  const rt = runtimes.find((r) => r.id === member.defaultRuntimeId);
                  return (
                    <div key={member.id} className="idle-agent-card">
                      <div className="row" style={{ gap: 11, flexWrap: 'nowrap' }}>
                        <AgentAvatar
                          name={member.name}
                          initials={member.avatarInitials}
                          accentColor={member.accentColor}
                          avatarStyle={member.avatarStyle}
                          size={38}
                          status={agentStatuses[member.id]}
                          decorative
                        />
                        <div style={{ minWidth: 0 }}>
                          <div style={{ fontWeight: 700, fontSize: 14 }}>{member.name}</div>
                          <div className="muted">{member.role}</div>
                          <div className="row">
                            <AgentStatusBadges status={agentStatuses[member.id]} compact />
                          </div>
                        </div>
                      </div>
                      <div className="row" style={{ gap: 8 }}>
                        {rt && <ConnectivityBadge connectivity={rt.connectivity} />}
                        <button
                          type="button"
                          className="btn btn-sm"
                          disabled={!!connectionError}
                          onClick={() => setAssignment(member)}
                        >
                          <Send size={12} aria-hidden="true" /> Assign Task
                        </button>
                      </div>
                    </div>
                  );
                })}
              </div>
            )}
          </section>
        </>
      )}

      {activeWorkTab === 'history' && (
        <>
          {historicalRuns.length > 0 && <div className="card" style={{ padding: '14px 18px' }}>
            <div className="filter-bar">
              <div className="row" style={{ flex: 1, minWidth: 240 }}>
                <div style={{ position: 'relative', flex: '1 1 200px', maxWidth: 280 }}>
                  <Search
                    size={15}
                    aria-hidden="true"
                    style={{
                      position: 'absolute',
                      left: 12,
                      top: '50%',
                      transform: 'translateY(-50%)',
                      color: 'var(--text-muted)',
                    }}
                  />
                  <input
                    type="search"
                    className="input"
                    style={{ paddingLeft: 36 }}
                    aria-label="Search historical tasks"
                    placeholder="Search completed tasks or run IDs…"
                    value={histSearch}
                    onChange={(e) => setWorkFilters({ search: e.target.value })}
                  />
                </div>

                <select
                  className="select"
                  style={{ width: 'auto' }}
                  aria-label="Filter historical runs by agent"
                  value={histAgentFilter}
                  onChange={(e) => setWorkFilters({ historyAgent: e.target.value })}
                >
                  <option value="all">All Agents ({historicalRuns.length})</option>
                  {agents.map((a) => {
                    const count = historicalRuns.filter((r) => r.agentId === a.id).length;
                    return (
                      <option key={a.id} value={a.id}>
                        {a.name} ({count})
                      </option>
                    );
                  })}
                </select>

                <select
                  className="select"
                  style={{ width: 'auto' }}
                  aria-label="Filter historical runs by status"
                  value={histStateFilter}
                  onChange={(e) => setWorkFilters({ outcome: e.target.value })}
                >
                  <option value="all">All outcomes</option>
                  <option value="completed">Completed</option>
                  <option value="blocked">Blocked</option>
                  <option value="failed">Failed</option>
                  <option value="interrupted">Interrupted</option>
                  <option value="cancelled">Cancelled</option>
                </select>
              </div>

              <div className="row">
                <button
                  type="button"
                  className={`btn btn-sm ${histGroupByAgent ? 'btn-primary' : ''}`}
                  onClick={() => setWorkFilters({ grouped: !histGroupByAgent })}
                >
                  {histGroupByAgent ? (
                    <>
                      <Layers size={13} aria-hidden="true" /> Grouped by Agent
                    </>
                  ) : (
                    <>
                      <ListFilter size={13} aria-hidden="true" /> Chronological
                    </>
                  )}
                </button>
              </div>
            </div>
          </div>}

          {selectedOutsideFilter && (
            <div className="banner banner-info">
              This run is outside your history filters.
              <button type="button" className="btn btn-sm" onClick={() => openRunInWorkCenter(selectedHistoricalRun)}>
                Show in History
              </button>
            </div>
          )}
          {filteredHistoricalRuns.length === 0 && !selectedHistoricalRun ? (
            <div className="empty-state">
              <h3>{historicalRuns.length ? 'No historical runs match your filter'
                : isStale ? 'No finished runs at last sync' : 'No finished runs yet'}</h3>
              <p>
                {historicalRuns.length === 0
                  ? 'Finished tasks will appear here with full timelines, logs, and artifacts.'
                  : 'Try clearing your agent, outcome, or search filter.'}
              </p>
              {historicalRuns.length > 0 && (
                <button
                  type="button"
                  className="btn"
                  onClick={() => setWorkFilters({ historyAgent: 'all', outcome: 'all', search: '' })}
                >
                  Clear Filters
                </button>
              )}
            </div>
          ) : (
            <div className="history-split">
              {/* Left Pane: Completed/Finished Tasks List */}
              <aside className="history-list-pane" aria-label="Historical runs list">
                {histGroupByAgent ? (
                  <div className="history-groups">
                    {historicalGroupedByAgent.map(({ agent, agentId: grpAgentId, runs: grpRuns }) => (
                      <div key={grpAgentId} className="history-agent-group">
                        <div className="history-agent-group-header">
                          <div className="row" style={{ gap: 9, flexWrap: 'nowrap' }}>
                            {agent && (
                              <AgentAvatar
                                name={agent.name}
                                initials={agent.avatarInitials}
                                accentColor={agent.accentColor}
                                avatarStyle={agent.avatarStyle}
                                size={28}
                              />
                            )}
                            <div>
                              <strong style={{ fontSize: 13.5 }}>
                                {agent?.name ?? grpAgentId}
                              </strong>
                              {agent && (
                                <span className="muted" style={{ marginLeft: 6 }}>
                                  {agent.role}
                                </span>
                              )}
                            </div>
                          </div>
                          <span className="badge badge-neutral">
                            {grpRuns.length} task{grpRuns.length === 1 ? '' : 's'}
                          </span>
                        </div>

                        <div className="history-run-list">
                          {grpRuns.map((run) => renderHistoricalRunItem(run, false))}
                        </div>
                      </div>
                    ))}
                  </div>
                ) : (
                  <div className="history-run-list">
                    {filteredHistoricalRuns.map((run) => renderHistoricalRunItem(run, true))}
                  </div>
                )}
              </aside>

              {/* Right Pane: Merged Run Detail (Timeline, Logs, Artifacts) */}
              <div className="history-detail-pane">
                {selectedHistoricalRun && (
                  <RunDetailPanel
                    key={selectedHistoricalRun.id}
                    run={selectedHistoricalRun}
                    onFeedback={setFeedback}
                    onRetryStarted={openRunInWorkCenter}
                  />
                )}
              </div>
            </div>
          )}
        </>
      )}

      {activeWorkTab === 'scheduled' && (
        <>
          {schedules.length > 0 && <div className="card" style={{ padding: '14px 18px' }}>
            <div className="filter-bar">
              <div className="row">
                <select
                  className="select"
                  style={{ width: 'auto' }}
                  aria-label="Filter scheduled tasks by agent"
                  value={futureAgentFilter}
                  onChange={(e) => setWorkFilters({ scheduleAgent: e.target.value })}
                >
                  <option value="all">All Agents ({schedules.length})</option>
                  {agents.map((a) => {
                    const count = schedules.filter((s) => s.agentId === a.id).length;
                    return (
                      <option key={a.id} value={a.id}>
                        {a.name} ({count})
                      </option>
                    );
                  })}
                </select>

                <select
                  className="select"
                  style={{ width: 'auto' }}
                  aria-label="Filter scheduled tasks by type"
                  value={futureTypeFilter}
                  onChange={(e) => setWorkFilters({ scheduleType: e.target.value })}
                >
                  <option value="all">All scheduled tasks</option>
                  <option value="once">One-time assigned</option>
                  <option value="recurring">Recurring routines</option>
                  <option value="paused">Paused only</option>
                </select>
              </div>

              <span className="muted">
                Sorted by next scheduled run ·{' '}
                <strong>{filteredFutureSchedules.filter((s) => s.enabled).length}</strong> active
              </span>
            </div>
          </div>}

          {filteredFutureSchedules.length === 0 ? (
            <div className="empty-state">
              <h3>{schedules.length ? 'No schedules match these filters'
                : isStale ? 'No schedules at last sync' : 'No tasks scheduled'}</h3>
              {schedules.length > 0 ? (
                <button type="button" className="btn"
                  onClick={() => setWorkFilters({ scheduleAgent: 'all', scheduleType: 'all' })}>
                  Clear Filters
                </button>
              ) : connectionError ? (
                <p>Reconnect to check the latest schedules.</p>
              ) : canCreateTask ? (
                <button type="button" className="btn btn-primary" onClick={() => openSchedule()}>
                  <Plus size={14} aria-hidden="true" /> Schedule Task
                </button>
              ) : (
                <button type="button" className="btn" onClick={() => navigate('roster')}>Open Agent Roster</button>
              )}
            </div>
          ) : (
            <div className="grid-cards">
              {filteredFutureSchedules.map((sc) => {
                const ag = agents.find((a) => a.id === sc.agentId);
                const rt = runtimes.find((r) => r.id === sc.runtimeId);

                return (
                  <article key={sc.id} className="routine-card">
                    <div className="row-between" style={{ alignItems: 'flex-start' }}>
                      <div className="row" style={{ gap: 10, flexWrap: 'nowrap' }}>
                        {ag && (
                          <AgentAvatar
                            name={ag.name}
                            initials={ag.avatarInitials}
                            accentColor={ag.accentColor}
                            avatarStyle={ag.avatarStyle}
                            size={40}
                            status={agentStatuses[ag.id]}
                          />
                        )}
                        <div>
                          <h3 className="card-title">{sc.name}</h3>
                          <div className="muted">
                            Assigned to <strong>{ag?.name ?? sc.agentId}</strong>
                            {ag ? ` · ${ag.role}` : ''}
                          </div>
                        </div>
                      </div>
                      <span
                        className={`badge ${sc.enabled ? 'badge-success' : 'badge-warning'}`}
                      >
                        {sc.enabled ? 'Scheduled' : 'Paused'}
                      </span>
                    </div>

                    <div className="row" style={{ gap: 6 }}>
                      <span
                        className={`badge ${
                          sc.frequency === 'once' ? 'badge-info' : 'badge-neutral'
                        }`}
                      >
                        <CalendarClock size={11} aria-hidden="true" />
                        {formatFrequencyLabel(sc.frequency)}
                      </span>
                      {sc.priority === 'high' && (
                        <span className="badge badge-danger">High Priority</span>
                      )}
                      {sc.enabled && (
                        <span className="badge badge-neutral">
                          <Clock size={11} aria-hidden="true" />
                          {formatCountdown(sc.nextOccurrenceAt)}
                        </span>
                      )}
                    </div>

                    <p className="task-objective" style={{ margin: 0, fontSize: 13.5, color: 'var(--text-secondary)' }}>
                      {sc.objective}
                    </p>

                    {sc.workspace && <div className="muted" style={{ overflowWrap: 'anywhere' }}>Workspace: {rt?.name} · {workspaceLabel(sc)}</div>}
                    {sc.inputs && (
                      <div className="muted">
                        <strong>Inputs:</strong> {sc.inputs}
                      </div>
                    )}

                    <div className="desk-bubble">
                      <div className="desk-bubble-label">
                        <span>
                          {sc.frequency === 'once'
                            ? 'Scheduled one-time execution'
                            : sc.frequency === 'hourly'
                            ? `Every hour at :${sc.runAt.slice(-2)}`
                            : sc.frequency === 'weekly'
                            ? `Every ${weekdays[scheduleWeekday(sc)]} at ${sc.runAt}`
                            : `Daily at ${sc.runAt}`}
                        </span>
                        <span>{sc.timezone}</span>
                      </div>
                      <div style={{ fontWeight: 600 }}>
                        {sc.enabled ? 'Next run' : 'Scheduled time'}: {new Date(sc.nextOccurrenceAt).toLocaleString()}
                        {sc.timezone !== timezone && ` (${timezone})`}
                      </div>
                      {sc.lastRunId && (
                        <div className="row-between" style={{ marginTop: 4 }}>
                          <span className="muted">
                            Last ran:{' '}
                            {sc.lastTriggeredAt
                              ? new Date(sc.lastTriggeredAt).toLocaleString()
                              : 'Previously'}
                          </span>
                          <button
                            type="button"
                            className="btn btn-ghost btn-sm"
                            style={{ padding: '2px 6px', fontSize: 11.5 }}
                            onClick={() => openRunInWorkCenter(sc.lastRunId!)}
                          >
                            Last Run <ArrowUpRight size={11} aria-hidden="true" />
                          </button>
                        </div>
                      )}
                    </div>

                    <div className="row-between">
                      <button
                        type="button"
                        className="btn btn-primary btn-sm"
                        onClick={async () => {
                          const res = await triggerScheduleNow(sc.id);
                          if (!res.ok) {
                            setFeedback({ type: 'danger', text: res.error });
                          } else {
                            setFeedback({
                              type: 'success',
                              text: `Started "${sc.name}".`,
                            });
                            openRunInWorkCenter(res.run);
                          }
                        }}
                      >
                        <Play size={12} aria-hidden="true" /> Run Now
                      </button>
                      <div className="row">
                        <button className="btn btn-sm" type="button" onClick={() => openSchedule(sc)}>
                          <Pencil size={12} aria-hidden="true" /> Edit
                        </button>
                        <button
                          type="button"
                          className="btn btn-sm"
                          onClick={() => toggleScheduleEnabled(sc.id).catch((error: unknown) =>
                            setFeedback({ type: 'danger', text: error instanceof Error ? error.message : 'Could not change schedule.' }))}
                        >
                          <Pause size={12} aria-hidden="true" />{' '}
                          {sc.enabled ? 'Pause' : 'Resume'}
                        </button>
                        <button
                          type="button"
                          className="btn btn-danger btn-sm"
                          aria-label={`Delete schedule ${sc.name}`}
                          onClick={() => {
                            setFeedback(null);
                            setDeleting(sc);
                            deleteDialog.current?.showModal();
                          }}
                        >
                          <Trash2 size={12} aria-hidden="true" />
                        </button>
                      </div>
                    </div>
                  </article>
                );
              })}
            </div>
          )}
        </>
      )}

      {assignment && (
        <AssignTaskModal agent={assignment} chooseAgent onClose={() => setAssignment(null)} />
      )}

      <dialog className="modal-panel delete-dialog" ref={deleteDialog} aria-labelledby="delete-schedule-title"
        onClose={() => setDeleting(undefined)}
        onKeyDown={event => {
          if (event.key !== 'Escape') return;
          event.preventDefault();
          if (!pending) event.currentTarget.close();
        }}
        onCancel={e => { if (pending) e.preventDefault(); }}>
        <h2 id="delete-schedule-title" className="card-title">Delete schedule?</h2>
        <p>Delete <strong>{deleting?.name}</strong> permanently? This stops future runs but keeps run history.</p>
        {feedback?.type === 'danger' && <p role="alert">{feedback.text}</p>}
        <div className="row-between">
          <button className="btn" disabled={pending} onClick={() => deleteDialog.current?.close()}>Cancel</button>
          <button className="btn btn-danger" disabled={pending} onClick={confirmDelete}>
            {pending ? 'Deleting…' : 'Delete Schedule'}
          </button>
        </div>
      </dialog>

      {showScheduleModal && (
        <div
          className="modal-backdrop"
          role="dialog"
          aria-modal="true"
          aria-labelledby="wc-sched-title"
          onClick={() => { if (!pending) setShowScheduleModal(false); }}
          onKeyDown={event => { if (event.key === 'Escape' && !pending) setShowScheduleModal(false); }}
        >
          <div className="modal-panel" onClick={(e) => e.stopPropagation()}>
            <div className="card-header">
              <div>
                <h2 id="wc-sched-title" className="card-title">
                  {editing ? 'Edit Schedule' : 'Schedule Task'}
                </h2>
                <p className="card-subtitle">
                  {editing ? `Changes keep run history and leave the schedule ${editing.enabled ? 'enabled' : 'paused'}.`
                    : 'Assign a one-time task or a recurring routine.'}
                </p>
              </div>
              <button
                type="button"
                className="btn btn-ghost btn-sm"
                aria-label="Close schedule modal"
                disabled={pending}
                onClick={() => setShowScheduleModal(false)}
              >
                <X size={16} aria-hidden="true" />
              </button>
            </div>

            <form className="form-grid" onSubmit={handleSaveSchedule}>
              <div className="grid-two">
                <div className="field">
                  <label htmlFor="sc-name">Task / Routine Name</label>
                  <input
                    id="sc-name"
                    className="input"
                    placeholder="e.g., Pre-Release Architecture Audit"
                    value={schedName}
                    onChange={(e) => setSchedName(e.target.value)}
                    autoFocus
                  />
                </div>
                <div className="field">
                  <label htmlFor="sc-agent">Assigned Agent</label>
                  <select
                    id="sc-agent"
                    className="select"
                    value={schedAgentId}
                    onChange={(e) => setSchedAgentId(e.target.value)}
                  >
                    {!scheduleAgent && <option value={schedAgentId} disabled>Choose an active agent</option>}
                    {activeAgents.map((a) => (
                      <option key={a.id} value={a.id}>
                        {a.name} — {a.role}
                      </option>
                    ))}
                  </select>
                </div>
              </div>

              <div className="field">
                <label htmlFor="sc-objective">Objective</label>
                <textarea
                  id="sc-objective"
                  className="textarea"
                  placeholder="Describe what the agent should accomplish when this runs"
                  value={schedObjective}
                  onChange={(e) => setSchedObjective(e.target.value)}
                />
              </div>

              <div className="grid-two">
                <div className="field">
                  <label htmlFor="sc-freq">Schedule Type</label>
                  <select
                    id="sc-freq"
                    className="select"
                    value={schedFrequency}
                    onChange={(e) => {
                      const next = e.target.value as ScheduleFrequency;
                      setSchedFrequency(next);
                      if (next === 'once') {
                        setSchedRunAt(defaultScheduleTime());
                      } else {
                        setSchedRunAt(next === 'hourly' ? '00:00' : '09:00');
                      }
                    }}
                  >
                    <option value="once">One-time future task</option>
                    <option value="hourly">Recurring · Hourly</option>
                    <option value="daily">Recurring · Daily</option>
                    <option value="weekly">Recurring · Weekly</option>
                  </select>
                </div>

                <div className="field">
                  <label htmlFor="sc-time">
                    {schedFrequency === 'once' ? 'Future Date & Time'
                      : schedFrequency === 'hourly' ? 'Minute of each hour' : 'Time of Day'}
                  </label>
                  {schedFrequency === 'hourly' ? (
                    <select id="sc-time" className="select" value={schedRunAt}
                      onChange={e => setSchedRunAt(e.target.value)}>
                      {Array.from({ length: 60 }, (_, i) => {
                        const minute = String(i).padStart(2, '0');
                        return <option key={minute} value={`00:${minute}`}>:{minute}</option>;
                      })}
                    </select>
                  ) : (
                    <input
                      id="sc-time"
                      required
                      type={schedFrequency === 'once' ? 'datetime-local' : 'time'}
                      className="input"
                      value={schedRunAt}
                      onChange={(e) => setSchedRunAt(e.target.value)}
                    />
                  )}
                </div>
              </div>
              {schedFrequency === 'weekly' && (
                <div className="field">
                  <label htmlFor="sc-day">Day of Week</label>
                  <select className="select" id="sc-day" value={weekday} onChange={e => setWeekday(Number(e.target.value))}>
                    {weekdays.map((day, index) => <option key={day} value={index}>{day}</option>)}
                  </select>
                </div>
              )}
              <div className="desk-bubble" role="status">
                {nextRun ? `${editing?.enabled === false ? 'Next if resumed' : 'Next run'}: ${nextRun.toLocaleString(undefined, { timeZone: displayZone })}`
                  : 'Choose a valid future time.'}
                {' '}({displayZone})
              </div>

              <div className="grid-two">
                <div className="field">
                  <label htmlFor="sc-inputs">
                    {isHostedBackend ? 'Task Context (optional)' : 'Workspace Path / Inputs (optional)'}
                  </label>
                  <input
                    id="sc-inputs"
                    className="input"
                    placeholder={scheduleRuntime?.type === 'hosted_simulator' ? HOSTED_TASK_EXAMPLE.context : isHostedBackend ? 'Additional context' : `e.g., ${LOCAL_TASK_PATH}`}
                    value={schedInputs}
                    onChange={(e) => setSchedInputs(e.target.value)}
                  />
                </div>
                <div className="field">
                  <label htmlFor="sc-priority">Priority</label>
                  <select
                    id="sc-priority"
                    className="select"
                    value={schedPriority}
                    onChange={(e) => setSchedPriority(e.target.value as TaskPriority)}
                  >
                    <option value="low">Low</option>
                    <option value="normal">Normal</option>
                    <option value="high">High</option>
                  </select>
                </div>
              </div>

              {scheduleRuntime && <div className="muted">Runner: {scheduleRuntime.name} · {scheduleRuntime.connectivity}</div>}
              <WorkspacePicker key={schedAgentId} runtime={scheduleRuntime} grants={scheduleAgent?.allowedTools ?? []}
                schedule={editing?.agentId === schedAgentId ? editing : undefined} />
              {!scheduleRuntime && <div role="alert">Select an agent with an available runtime.</div>}
              {feedback?.type === 'danger' && <div role="alert">{feedback.text}</div>}
              <div className="row-between">
                <button
                  type="button"
                  className="btn"
                  disabled={pending}
                  onClick={() => setShowScheduleModal(false)}
                >
                  Cancel
                </button>
                <button type="submit" className="btn btn-primary" disabled={pending || !scheduleRuntime || !nextRun}>
                  <CalendarClock size={14} aria-hidden="true" /> {pending ? 'Saving…' : editing ? 'Save Changes' : 'Save Schedule'}
                </button>
              </div>
            </form>
          </div>
        </div>
      )}

    </div>
  );
};

