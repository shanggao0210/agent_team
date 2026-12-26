import React, { useMemo, useState } from 'react';
import {
  Activity,
  AlertTriangle,
  ArrowUpRight,
  Award,
  BarChart3,
  CheckCircle2,
  Clock,
  Crown,
  FileText,
  MessageSquareText,
  Network,
  Send,
  Star,
  UserPlus,
  WifiOff,
} from 'lucide-react';
import { AgentAvatar } from '../components/AgentAvatar';
import { AgentPerformanceDrawer } from '../components/AgentPerformanceDrawer';
import { AssignTaskModal } from '../components/AssignTaskModal';
import { AgentStatusBadges, ConnectivityBadge } from '../components/StatusBadge';
import { indicators } from '../components/agentIndicators';
import { useAppStore } from '../store/AppStore';
import { EmptyTeam } from '../components/EmptyTeam';
import { StandupItem, type StandupEntry } from '../components/StandupItem';
import type { AgentDefinition } from '../types/domain';
import { computeAgentPerformance, currentClarification, formatDuration, formatRelative, isActiveRunState, needsApproval, needsInput, standupActivity } from '../utils/performance';

export const TeamDashboardPage: React.FC = () => {
  const {
    agents,
    isStale,
    connectionError,
    agentStatuses,
    watchedUpdates,
    availableAgents,
    runtimes,
    isHostedBackend,
    runtimeTypeLabels,
    tasks,
    runs,
    schedules,
    navigate,
    openOnboardWizard,
  } = useAppStore();

  const [assignTarget, setAssignTarget] = useState<AgentDefinition | null>(null);
  const [reviewAgentId, setReviewAgentId] = useState<string | null>(null);
  const [showArchivedInOrg, setShowArchivedInOrg] = useState(false);
  const [standupFilter, setStandupFilter] = useState<'all' | 'attention'>('all');

  const runners = runtimes.filter(r => r.isMvpSupported);
  const allOffline = runners.length > 0 && runners.every(r => r.connectivity !== 'online');

  const archivedCount = agents.filter((a) => a.lifecycle === 'archived').length;
  const visibleTeamAgents = useMemo(
    () =>
      agents.filter((a) => (showArchivedInOrg ? true : a.lifecycle !== 'archived')),
    [agents, showArchivedInOrg]
  );

  const activeAgents = agents.filter((a) => a.lifecycle === 'active');

  const perfByAgent = useMemo(() => {
    const map = new Map<string, ReturnType<typeof computeAgentPerformance>>();
    agents.forEach((a) => map.set(a.id, computeAgentPerformance(a, runs)));
    return map;
  }, [agents, runs]);

  const standupByAgent = useMemo(() => {
    return agents
      .filter((a) => a.lifecycle !== 'archived')
      .map((agent) => {
        const status = agentStatuses[agent.id];
        const runtime = runtimes.find((r) => r.id === (status.activeRun?.runtimeId ?? agent.defaultRuntimeId));
        const perf = perfByAgent.get(agent.id)!;
        const agentRuns = runs
          .filter((r) => r.agentId === agent.id)
          .sort((a, b) => new Date(b.startedAt).getTime() - new Date(a.startedAt).getTime());

        const updates: StandupEntry[] = [];
        const issues: StandupEntry[] = [];
        let hasReadIssues = false;
        let hasReadUpdates = false;

        agentRuns.forEach((run) => {
          const task = tasks.find((t) => t.id === run.taskId);
          const taskTitle = task?.objective ?? run.taskId;

          if (run.state === 'completed') {
            if (run.standupResultRead) {
              hasReadUpdates = true;
            } else {
              updates.push({
                id: `acc-${run.id}`,
                tone: 'ok',
                readItem: 'result',
                runId: run.id,
                title: taskTitle,
                detail: run.output || 'Task completed successfully.',
                timestamp: run.endedAt ?? run.startedAt,
                artifactNames: run.artifacts.map((art) => art.name),
              });
            }

            if (run.standupFollowUpRead) {
              hasReadIssues = true;
            } else if (run.attentionNote?.trim()) {
              issues.push({
                id: `att-${run.id}`,
                tone: 'warn',
                readItem: 'follow-up',
                title: `Follow-up from "${taskTitle}"`,
                detail: run.attentionNote,
                timestamp: run.endedAt ?? run.startedAt,
                runId: run.id,
              });
            }
          } else if (needsInput(run)) {
            issues.unshift({
              id: `clarification-${run.id}`,
              tone: 'warn',
              title: `Waiting for your input: ${taskTitle}`,
              detail: currentClarification(run)!.request.question,
              runId: run.id,
              needsInput: true,
            });
          } else if (needsApproval(run)) {
            issues.unshift({
              id: `approval-${run.id}`,
              tone: 'warn',
              title: `Waiting for approval: ${taskTitle}`,
              detail: 'Review the requested action in Work Center.',
              runId: run.id,
            });
          } else if (isActiveRunState(run.state)) {
            const activity = standupActivity(run, watchedUpdates[run.id]);
            if (!activity || activity.read) {
              hasReadUpdates = true;
              return;
            }
            const latestEv = run.events[run.events.length - 1];
            const label = activity.decision == null ? indicators[run.state].label
              : activity.decision ? 'Approved' : 'Rejected';
            updates.unshift({
              id: `live-${run.id}-${activity.update}`,
              tone: 'live',
              runId: run.id,
              readItem: activity.canRead ? { activity: activity.update } : undefined,
              title: `${label}: ${taskTitle}`,
              detail: latestEv?.summary ?? 'Task in progress.',
              timestamp: latestEv?.timestamp ?? run.startedAt,
            });
          } else if (run.standupResultRead) {
            hasReadIssues = true;
          } else if (run.state === 'failed' || run.state === 'interrupted' || run.state === 'blocked') {
            issues.push({
              id: `${run.state}-${run.id}`,
              tone: run.state === 'blocked' ? 'warn' : 'danger',
              readItem: 'result',
              title: `${run.state === 'blocked' ? 'Blocked' : run.state === 'interrupted' ? 'Interrupted' : 'Failed'}: ${taskTitle}`,
              detail: run.errorMessage || 'Run terminated with an error and requires investigation.',
              timestamp: run.endedAt ?? run.startedAt,
              runId: run.id,
              canRetry: run.state !== 'interrupted',
            });
          } else if (run.state === 'cancelled') {
            issues.push({
              id: `cancel-${run.id}`,
              tone: 'warn',
              readItem: 'result',
              title: `Cancelled: ${taskTitle}`,
              detail: 'Run was stopped before completion — decide whether to re-run or drop.',
              timestamp: run.endedAt ?? run.startedAt,
              runId: run.id,
              canRetry: true,
            });
          }
        });

        if (status.activity === 'blocked') {
          issues.unshift({
            id: `blocked-${agent.id}`,
            tone: 'danger',
            title: 'Work is blocked',
            detail: 'Check the agent and runner before assigning more work.',
          });
        }

        if (status.connectivity !== 'online' || status.activity === 'unready') {
          issues.unshift({
            id: `offline-${agent.id}`,
            tone: 'warn',
            title: indicators[status.activity === 'unready' ? 'unready' : status.connectivity].label,
            detail: runtime?.device?.status === 'active' && status.connectivity !== 'online'
              ? 'Tasks can queue for up to 24 hours while this runner is offline.'
              : 'Check the runtime in Execution Environments before assigning new tasks.',
          });
        }

        if (perf.standing === 'low_score') {
          issues.push({
            id: `score-${agent.id}`,
            tone: 'warn',
            title: perf.standingLabel,
            detail: `${perf.deliveryRate}% success across ${perf.completedRuns + perf.blockedRuns + perf.failedRuns} finished runs` +
              (perf.avgRating === null ? '.' : ` · Average rating: ${perf.avgRating}/5.`),
          });
        }

        if (agent.lifecycle === 'draft' || agent.lifecycle === 'paused') {
          issues.push({
            id: `life-${agent.id}`,
            tone: 'warn',
            title: `Agent is currently ${agent.lifecycle}`,
            detail:
              agent.lifecycle === 'draft'
                ? 'Activate this teammate in Agent Roster before assigning work.'
                : 'Paused by manager — resume in Agent Roster when ready for tasks.',
          });
        }

        return {
          agent,
          status,
          updates,
          issues,
          hasReadUpdates,
          hasReadIssues,
        };
      });
  }, [agents, agentStatuses, runs, tasks, runtimes, perfByAgent, watchedUpdates]);

  // Part 2: Team-wide high-level performance metrics
  const teamMetrics = useMemo(() => {
    const completed = runs.filter((r) => r.state === 'completed');
    const blocked = runs.filter((r) => r.state === 'blocked');
    const failed = runs.filter((r) => r.state === 'failed' || r.state === 'interrupted');
    const activeRuns = runs.filter((r) => isActiveRunState(r.state));
    const decisive = completed.length + blocked.length + failed.length;
    const deliveryRate = decisive > 0 ? Math.round((completed.length / decisive) * 100) : null;

    const totalArtifacts = runs.reduce((sum, r) => sum + r.artifacts.length, 0);

    const rated = runs.filter((r) => typeof r.managerRating === 'number');
    const avgRating =
      rated.length > 0
        ? Number(
            (rated.reduce((s, r) => s + (r.managerRating ?? 0), 0) / rated.length).toFixed(1)
          )
        : null;

    const completedDurations = completed
      .filter((r) => r.endedAt)
      .map((r) => Math.max(1000, new Date(r.endedAt!).getTime() - new Date(r.startedAt).getTime()));
    const avgTurnaroundMs =
      completedDurations.length > 0
        ? Math.round(
            completedDurations.reduce((acc, d) => acc + d, 0) / completedDurations.length
          )
        : null;

    const workingAgentsCount = activeAgents.filter(a => agentStatuses[a.id].activity === 'running').length;
    const availableAgentsCount = availableAgents.length;
    const activeSchedulesCount = schedules.filter((s) => s.enabled).length;
    const totalIssues = standupByAgent.reduce((sum, entry) => sum + entry.issues.length, 0);
    const agentsWithIssues = standupByAgent.filter((entry) => entry.issues.length > 0).length;

    return {
      completedCount: completed.length,
      blockedCount: blocked.length,
      failedCount: failed.length,
      activeRunsCount: activeRuns.length,
      deliveryRate,
      totalArtifacts,
      avgRating,
      ratedCount: rated.length,
      avgTurnaroundMs,
      workingAgentsCount,
      availableAgentsCount,
      activeSchedulesCount,
      totalIssues,
      agentsWithIssues,
    };
  }, [runs, agentStatuses, availableAgents, activeAgents, schedules, standupByAgent]);

  const visibleStandups =
    standupFilter === 'attention'
      ? standupByAgent.filter((s) => s.issues.length > 0)
      : standupByAgent;

  const reviewAgent = agents.find((a) => a.id === reviewAgentId) ?? null;

  if (agents.length === 0) {
    return <div className="page-content"><EmptyTeam /></div>;
  }

  const deliveryBarClass =
    (teamMetrics.deliveryRate ?? 0) >= 90
      ? 'high'
      : (teamMetrics.deliveryRate ?? 0) >= 70
      ? 'mid'
      : 'low';

  return (
    <div className="page-content">
      {allOffline && !isStale && (
        <div className="banner banner-danger" role="alert">
          <div className="row">
            <WifiOff size={18} aria-hidden="true" />
            <div>
              <strong>No runtimes are online.</strong>{' '}
              Teammates cannot start new tasks until their runtime is online.
            </div>
          </div>
          <button
            type="button"
            className="btn btn-sm"
            onClick={() => navigate('environments')}
          >
            Check runtimes
          </button>
        </div>
      )}

      {/* PART 1: Agent Team Structure Chart */}
      <section className="card" aria-label="Agent team structure chart">
        <div className="card-header">
          <div className="row" style={{ gap: 10, flexWrap: 'nowrap', alignItems: 'flex-start' }}>
            <div className="section-icon-badge" aria-hidden="true">
              <Network size={18} />
            </div>
            <div>
              <h2 className="card-title">Agent Team Structure</h2>
              <p className="card-subtitle">
                {isStale ? 'Team and runner status at last sync.' : 'Reporting hierarchy, live availability, and specialist coverage across your AI squad.'}
              </p>
            </div>
          </div>
          <div className="row">
            {archivedCount > 0 && (
              <button
                type="button"
                className="btn btn-sm"
                onClick={() => setShowArchivedInOrg((v) => !v)}
              >
                {showArchivedInOrg ? 'Hide Archived' : `Show Archived (${archivedCount})`}
              </button>
            )}
            <button type="button" className="btn btn-sm" onClick={() => navigate('roster')}>
              Manage Roster
            </button>
            {!connectionError && <button type="button" className="btn btn-primary btn-sm" onClick={openOnboardWizard}>
              <UserPlus size={14} aria-hidden="true" /> Onboard Agent
            </button>}
          </div>
        </div>

        <div className="org-chart" role="region" aria-label="Team organization chart">
          {/* Root Lead Node */}
          <div className="org-root-wrap">
            <div className="org-root-node">
              <div className="org-lead-avatar" aria-hidden="true">
                <Crown size={20} />
              </div>
              <div style={{ minWidth: 0 }}>
                <div className="row" style={{ gap: 8 }}>
                  <strong style={{ fontSize: 15 }}>You · Team Lead</strong>
                  {runners.length === 1 && <ConnectivityBadge connectivity={runners[0].connectivity} />}
                  {runners.length > 1 && <span>{runners.filter(r => r.connectivity === 'online').length}/{runners.length} online</span>}
                </div>
                <div className="muted" style={{ marginTop: 2 }}>
                  Engineering Manager · {activeAgents.length} active agent
                  {activeAgents.length === 1 ? '' : 's'} reporting directly
                </div>
              </div>
            </div>
          </div>

          {visibleTeamAgents.length === 0 ? (
            <div className="empty-state" style={{ marginTop: 18 }}>
              <h3>{isStale ? 'All agents were archived at last sync' : 'All agents are archived'}</h3>
              <p>Show archived agents here or restore one in Agent Roster.</p>
              <button type="button" className="btn" onClick={() => setShowArchivedInOrg(true)}>
                Show Archived
              </button>
            </div>
          ) : (
            <>
              <div className="org-trunk-line" aria-hidden="true" />
              <div
                className={`org-branches ${visibleTeamAgents.length === 1 ? 'single-branch' : ''}`}
              >
                {visibleTeamAgents.map((agent) => {
                  const status = agentStatuses[agent.id];
                  const runtime = runtimes.find(r => r.id === (status.activeRun?.runtimeId ?? agent.defaultRuntimeId));
                  const currentTask = tasks.find(t => t.id === (status.activeRun?.taskId ?? agent.currentTaskId));
                  const perf = perfByAgent.get(agent.id)!;
                  const isWorking = status.activity === 'running';

                  const standingClass =
                    perf.standing === 'top_performer'
                      ? 'badge-success'
                      : perf.standing === 'reliable'
                      ? 'badge-info'
                      : perf.standing === 'low_score'
                      ? 'badge-warning'
                      : 'badge-neutral';

                  return (
                    <div key={agent.id} className="org-branch-item">
                      <div className="org-branch-stem" aria-hidden="true" />
                      <article
                        className="org-agent-node"
                        style={{
                          borderTopColor: agent.accentColor,
                        }}
                        aria-label={`${agent.name} — ${agent.role}`}
                      >
                        <div className="org-node-group-pill">
                          {agent.teamGroup || agent.role}
                        </div>

                        <div className="row" style={{ gap: 12, flexWrap: 'nowrap' }}>
                          <AgentAvatar
                            name={agent.name}
                            initials={agent.avatarInitials}
                            accentColor={agent.accentColor}
                            avatarStyle={agent.avatarStyle}
                            size={44}
                            status={status}
                            decorative
                          />
                          <div style={{ minWidth: 0 }}>
                            <div className="org-agent-name">{agent.name}</div>
                            <div className="org-agent-role">{agent.role}</div>
                          </div>
                        </div>

                        <div className="row" style={{ gap: 6 }}>
                          <AgentStatusBadges status={status} />
                          <span className={`badge ${standingClass}`}>
                            <Award size={11} aria-hidden="true" /> {perf.standingLabel}
                          </span>
                        </div>

                        <div className="org-node-focus">
                          {isWorking && currentTask ? (
                            <>
                              <span className="org-focus-label">Working on</span>
                              <span className="org-focus-text">{currentTask.objective}</span>
                            </>
                          ) : (
                            <>
                              <span className="org-focus-label">{isHostedBackend ? 'Runtime' : 'Workstation'}</span>
                              <span className="org-focus-text">
                                {runtime?.name ?? runtimeTypeLabels[agent.runtimeType]}
                              </span>
                            </>
                          )}
                        </div>

                        <div className="org-node-actions">
                          <button
                            type="button"
                            className="btn btn-primary btn-sm"
                            disabled={agent.lifecycle !== 'active'}
                            onClick={() => setAssignTarget(agent)}
                          >
                            <Send size={11} aria-hidden="true" /> Assign Task
                          </button>
                          <button
                            type="button"
                            className="btn btn-sm"
                            onClick={() => setReviewAgentId(agent.id)}
                          >
                            <BarChart3 size={11} aria-hidden="true" /> View details
                          </button>
                        </div>
                      </article>
                    </div>
                  );
                })}
              </div>
            </>
          )}
        </div>
      </section>

      {/* PART 2: High-Level Metrics of Agent Team Performance */}
      <section className="card" aria-label="High-level agent team performance metrics">
        <div className="card-header">
          <div className="row" style={{ gap: 10, flexWrap: 'nowrap', alignItems: 'flex-start' }}>
            <div className="section-icon-badge" aria-hidden="true">
              <BarChart3 size={18} />
            </div>
            <div>
              <h2 className="card-title">Team Performance Metrics</h2>
              <p className="card-subtitle">
                Based on team runs, quality reviews, and live workload.
              </p>
            </div>
          </div>
          <button
            type="button"
            className="btn btn-sm"
            onClick={() => navigate('work', { workTab: 'history' })}
          >
            Inspect Run History <ArrowUpRight size={13} aria-hidden="true" />
          </button>
        </div>

        <div className="team-kpi-grid">
          <div className="team-kpi-card">
            <div className="team-kpi-head">
              <span className="stat-label">Squad Delivery Rate</span>
              <CheckCircle2 size={15} aria-hidden="true" style={{ color: 'var(--success)' }} />
            </div>
            <div className="team-kpi-value">
              {teamMetrics.deliveryRate !== null ? `${teamMetrics.deliveryRate}%` : '—'}
            </div>
            {teamMetrics.deliveryRate !== null && (
              <div className="perf-bar-track" style={{ marginTop: 4 }}>
                <div
                  className={`perf-bar-fill ${deliveryBarClass}`}
                  style={{ width: `${teamMetrics.deliveryRate}%` }}
                />
              </div>
            )}
            <div className="muted">
              {teamMetrics.completedCount} completed · {teamMetrics.blockedCount} blocked · {teamMetrics.failedCount} failed or interrupted
            </div>
          </div>

          <div className="team-kpi-card">
            <div className="team-kpi-head">
              <span className="stat-label">Deliverables Shipped</span>
              <FileText size={15} aria-hidden="true" style={{ color: 'var(--accent)' }} />
            </div>
            <div className="team-kpi-value">{teamMetrics.completedCount}</div>
            <div className="muted">
              {teamMetrics.totalArtifacts} report artifact
              {teamMetrics.totalArtifacts === 1 ? '' : 's'} exported
            </div>
          </div>

          <div className="team-kpi-card">
            <div className="team-kpi-head">
              <span className="stat-label">Avg Quality Score</span>
              <Star size={15} fill="#f59e0b" color="#f59e0b" aria-hidden="true" />
            </div>
            <div className="team-kpi-value">
              {teamMetrics.avgRating !== null ? `${teamMetrics.avgRating} / 5` : 'Unrated'}
            </div>
            <div className="muted">
              Across {teamMetrics.ratedCount} reviewed run{teamMetrics.ratedCount === 1 ? '' : 's'}
            </div>
          </div>

          <div className="team-kpi-card">
            <div className="team-kpi-head">
              <span className="stat-label">Avg Turnaround</span>
              <Clock size={15} aria-hidden="true" style={{ color: 'var(--text-secondary)' }} />
            </div>
            <div className="team-kpi-value">{formatDuration(teamMetrics.avgTurnaroundMs)}</div>
            <div className="muted">Mean duration per completed task</div>
          </div>

          <div className="team-kpi-card">
            <div className="team-kpi-head">
              <span className="stat-label">Team Capacity</span>
              <Activity size={15} aria-hidden="true" style={{ color: 'var(--accent)' }} />
            </div>
            <div className="team-kpi-value">
              {teamMetrics.workingAgentsCount} / {activeAgents.length}
              <span className="team-kpi-unit"> working</span>
            </div>
            <div className="muted">
              {teamMetrics.availableAgentsCount} available · {teamMetrics.activeSchedulesCount}{' '}
              upcoming scheduled
            </div>
          </div>

          <div
            className={`team-kpi-card ${
              teamMetrics.totalIssues > 0 ? 'team-kpi-attention' : ''
            }`}
          >
            <div className="team-kpi-head">
              <span className="stat-label">Needs Your Attention</span>
              <AlertTriangle
                size={15}
                aria-hidden="true"
                style={{
                  color: teamMetrics.totalIssues > 0 ? 'var(--warning)' : 'var(--text-muted)',
                }}
              />
            </div>
            <div className="team-kpi-value">{teamMetrics.totalIssues}</div>
            <div className="muted">
              {teamMetrics.totalIssues > 0
                ? `Across ${teamMetrics.agentsWithIssues} teammate${
                    teamMetrics.agentsWithIssues === 1 ? '' : 's'
                  } in standup below`
                : isStale ? 'No unreviewed issues at last sync'
                : standupByAgent.some(entry => entry.hasReadIssues) ? 'No issues left to review'
                : standupByAgent.length ? 'All clear — no open blockers' : 'No agents to review'}
            </div>
          </div>
        </div>
      </section>

      {/* PART 3: Per-Agent Team Standup */}
      <section className="card team-standup" aria-label="Team standup organized per agent">
        <div className="card-header">
          <div className="row" style={{ gap: 10, flexWrap: 'nowrap', alignItems: 'flex-start' }}>
            <div className="section-icon-badge" aria-hidden="true">
              <MessageSquareText size={18} />
            </div>
            <div>
              <h2 className="card-title">Team Standup</h2>
              <p className="card-subtitle">
                Watch a task, request Stop, or approve or reject a request to unlock Mark as read. New progress appears here.
              </p>
            </div>
          </div>

          <div className="tabs" role="tablist" aria-label="Filter standup entries">
            <button
              type="button"
              role="tab"
              aria-selected={standupFilter === 'all'}
              className={`tab-btn ${standupFilter === 'all' ? 'active' : ''}`}
              onClick={() => setStandupFilter('all')}
            >
              All Agents ({standupByAgent.length})
            </button>
            <button
              type="button"
              role="tab"
              aria-selected={standupFilter === 'attention'}
              className={`tab-btn ${standupFilter === 'attention' ? 'active' : ''}`}
              onClick={() => setStandupFilter('attention')}
            >
              Needs Attention ({teamMetrics.agentsWithIssues})
            </button>
          </div>
        </div>

        {visibleStandups.length === 0 ? (
          <div className="empty-state">
            <h3>
              {!standupByAgent.length ? 'No standup updates'
                : isStale ? 'No unreviewed issues at last sync' : 'No issues left to review'}
            </h3>
            <p>
              {!standupByAgent.length ? 'Archived agents are not included in standup.'
                : isStale ? 'Reconnect to check the latest updates.' : 'Switch to All Agents to see recent task updates.'}
            </p>
            {standupFilter === 'attention' && (
              <button
                type="button"
                className="btn"
                onClick={() => setStandupFilter('all')}
              >
                Show All Agents
              </button>
            )}
          </div>
        ) : (
          <div className="standup-list">
            {visibleStandups.map(({ agent, status, updates, issues, hasReadUpdates, hasReadIssues }) => (
              <article
                key={agent.id}
                className="standup-agent-card"
                aria-label={`Standup update from ${agent.name}`}
              >
                <div className="standup-agent-header">
                  <div className="row" style={{ gap: 12, flexWrap: 'nowrap' }}>
                    <AgentAvatar
                      name={agent.name}
                      initials={agent.avatarInitials}
                      accentColor={agent.accentColor}
                      avatarStyle={agent.avatarStyle}
                      size={42}
                      status={status}
                      decorative
                    />
                    <div>
                      <div className="row" style={{ gap: 8 }}>
                        <strong style={{ fontSize: 15.5 }}>{agent.name}</strong>
                        <span className="muted" style={{ fontSize: 12.5 }}>
                          {agent.role}
                        </span>
                        <AgentStatusBadges status={status} compact />
                      </div>
                      <div className="muted" style={{ marginTop: 2 }}>
                        Last update: {formatRelative(agent.lastActivityAt)}
                      </div>
                    </div>
                  </div>

                  <div className="row">
                    <span className={`badge ${updates.length ? 'badge-info' : 'badge-neutral'}`}>
                      <Activity size={11} aria-hidden="true" />
                      {updates.length} task update{updates.length === 1 ? '' : 's'}
                    </span>
                    <span
                      className={`badge ${
                        issues.length > 0 ? 'badge-warning' : 'badge-neutral'
                      }`}
                    >
                      <AlertTriangle size={11} aria-hidden="true" />
                      {issues.length > 0
                        ? `${issues.length} issue${issues.length === 1 ? '' : 's'} to review`
                        : isStale ? 'None to review at last sync' : hasReadIssues ? 'All reviewed' : 'No issues'}
                    </span>
                    <button
                      type="button"
                      className="btn btn-sm"
                      onClick={() => setReviewAgentId(agent.id)}
                    >
                      View details
                    </button>
                  </div>
                </div>

                <div className="standup-columns">
                  <div className="standup-col">
                    <div className="standup-col-title">
                      <Activity size={14} aria-hidden="true" />
                      Task Updates ({updates.length})
                    </div>
                    {updates.length === 0 ? (
                      <div className="standup-empty">
                        {hasReadUpdates ? 'No unread task updates.' : 'No task updates yet.'}
                      </div>
                    ) : (
                      <ul className="standup-items">
                        {updates.map(item => <StandupItem key={item.id} item={item} />)}
                      </ul>
                    )}
                  </div>

                  <div className="standup-col">
                    <div className="standup-col-title standup-col-attention">
                      <AlertTriangle size={14} aria-hidden="true" />
                      Issues Needing Your Attention ({issues.length})
                    </div>
                    {issues.length === 0 ? (
                      <div className={`standup-empty${isStale ? '' : ' standup-empty-clear'}`}>
                        {isStale ? 'No unreviewed issues at last sync.'
                          : hasReadIssues ? 'No issues left to review.'
                          : `All clear — ${agent.name} has no blockers or escalations for you.`}
                      </div>
                    ) : (
                      <ul className="standup-items">
                        {issues.map(issue => <StandupItem key={issue.id} item={issue} />)}
                      </ul>
                    )}
                  </div>
                </div>
              </article>
            ))}
          </div>
        )}
      </section>

      {assignTarget && (
        <AssignTaskModal agent={assignTarget} onClose={() => setAssignTarget(null)} />
      )}

      {reviewAgent && (
        <AgentPerformanceDrawer
          agent={reviewAgent}
          onClose={() => setReviewAgentId(null)}
          onAssignTask={(ag) => setAssignTarget(ag)}
        />
      )}
    </div>
  );
};

