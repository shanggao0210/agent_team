import React, { useMemo, useRef, useState } from 'react';
import {
  AlertTriangle,
  Archive,
  Award,
  BarChart3,
  Copy,
  Edit3,
  History,
  Pause,
  Play,
  RotateCcw,
  Search,
  Send,
  Settings2,
  Square,
  Star,
  Trash2,
  UserPlus,
} from 'lucide-react';
import { AgentAvatar } from '../components/AgentAvatar';
import { AgentPerformanceDrawer } from '../components/AgentPerformanceDrawer';
import { AssignTaskModal } from '../components/AssignTaskModal';
import { AgentStatusBadges } from '../components/StatusBadge';
import { indicators } from '../components/agentIndicators';
import {
  toolOptions,
  missingPrerequisite,
  toggleTool,
  getToolLabel,
} from '../data/seed';
import { useAppStore } from '../store/AppStore';
import type { AgentDefinition, AgentLifecycle } from '../types/domain';
import { computeAgentPerformance, formatDuration } from '../utils/performance';

type RosterSortKey = 'performance' | 'deliverables' | 'speed' | 'name';
const statusFilters = ['available', 'queued', 'running', 'waiting', 'approval', 'blocked', 'cancelling',
  'online', 'offline', 'unknown', 'unready', 'failed', 'interrupted'] as const;

export const AgentRosterPage: React.FC = () => {
  const {
    agents,
    agentStatuses,
    runtimes,
    runtimeTypeLabels,
    runs,
    tasks,
    schedules,
    updateAgent,
    rollbackAgentVersion,
    duplicateAgent,
    setAgentLifecycle,
    deleteAgent,
    cancelRun,
    openRunInWorkCenter,
    openOnboardWizard,
  } = useAppStore();

  // Filters & sorting
  const [search, setSearch] = useState('');
  const [lifecycleFilter, setLifecycleFilter] = useState<'all' | AgentLifecycle>('all');
  const [statusFilter, setStatusFilter] = useState('all');
  const [sortBy, setSortBy] = useState<RosterSortKey>('performance');
  const [expandedInstructions, setExpandedInstructions] = useState<Record<string, boolean>>({});
  const [feedback, setFeedback] = useState<{
    type: 'info' | 'danger' | 'success';
    text: string;
  } | null>(null);

  // Action modals & drawers
  const [assignTarget, setAssignTarget] = useState<AgentDefinition | null>(null);
  const [reviewAgentId, setReviewAgentId] = useState<string | null>(null);
  const deleteDialog = useRef<HTMLDialogElement>(null);
  const [deleteId, setDeleteId] = useState<string>();
  const [deleting, setDeleting] = useState(false);
  const [deleteError, setDeleteError] = useState('');
  const deleteTarget = agents.find(a => a.id === deleteId);
  const deleteBlocked = deleteTarget && agentStatuses[deleteTarget.id].activeRun;
  const targetRuns = deleteTarget ? runs.filter(r => r.agentId === deleteTarget.id) : [];

  // Edit / Versions modal state
  const [editingAgent, setEditingAgent] = useState<AgentDefinition | null>(null);
  const [editName, setEditName] = useState('');
  const [editRole, setEditRole] = useState('');
  const [editInstructions, setEditInstructions] = useState('');
  const [editTools, setEditTools] = useState<string[]>([]);
  const [editRuntimeId, setEditRuntimeId] = useState('');
  const compatibleRunners = runtimes.filter(r => r.type === editingAgent?.runtimeType && r.isMvpSupported);
  const editingRuntime = compatibleRunners.find(r => r.id === editRuntimeId);
  const editOptions = toolOptions(editingRuntime);
  const [editSummary, setEditSummary] = useState('');
  const [historyAgentId, setHistoryAgentId] = useState<string | null>(null);

  const perfByAgent = useMemo(() => {
    const map = new Map<string, ReturnType<typeof computeAgentPerformance>>();
    agents.forEach((a) => map.set(a.id, computeAgentPerformance(a, runs)));
    return map;
  }, [agents, runs]);

  const filteredAgents = useMemo(() => {
    const q = search.trim().toLowerCase();
    const list = agents.filter((a) => {
      if (lifecycleFilter !== 'all' && a.lifecycle !== lifecycleFilter) return false;
      const status = agentStatuses[a.id];
      if (statusFilter !== 'all' && statusFilter !== status.activity &&
          statusFilter !== status.connectivity && statusFilter !== status.lastIssue) return false;
      if (!q) return true;
      return (
        a.name.toLowerCase().includes(q) ||
        a.role.toLowerCase().includes(q) ||
        (a.tagline ?? '').toLowerCase().includes(q) ||
        a.instructions.toLowerCase().includes(q) ||
        a.allowedTools.some((t) => `${t} ${getToolLabel(t)}`.toLowerCase().includes(q))
      );
    });

    return [...list].sort((a, b) => {
      const pa = perfByAgent.get(a.id)!;
      const pb = perfByAgent.get(b.id)!;
      if (sortBy === 'performance') {
        const ra = pa.deliveryRate ?? -1;
        const rb = pb.deliveryRate ?? -1;
        if (rb !== ra) return rb - ra;
        return (pb.avgRating ?? -1) - (pa.avgRating ?? -1);
      }
      if (sortBy === 'deliverables') {
        return pb.completedRuns - pa.completedRuns;
      }
      if (sortBy === 'speed') {
        const da = pa.avgDurationMs ?? Number.MAX_SAFE_INTEGER;
        const db = pb.avgDurationMs ?? Number.MAX_SAFE_INTEGER;
        return da - db;
      }
      return a.name.localeCompare(b.name);
    });
  }, [agents, agentStatuses, search, lifecycleFilter, statusFilter, sortBy, perfByAgent]);

  const startEditing = (agent: AgentDefinition) => {
    setEditingAgent(agent);
    setEditName(agent.name);
    setEditRole(agent.role);
    setEditInstructions(agent.instructions);
    setEditTools([...agent.allowedTools]);
    setEditRuntimeId(agent.defaultRuntimeId);
    setEditSummary('');
  };

  const saveEdit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!editingAgent || !editName.trim()) return;
    try {
      await updateAgent(editingAgent.id, {
        name: editName, role: editRole, instructions: editInstructions,
        allowedTools: editTools, defaultRuntimeId: editRuntimeId, summary: editSummary,
      });
    } catch (error) {
      setFeedback({ type: 'danger', text: error instanceof Error ? error.message : 'Could not update agent.' });
      return;
    }
    setFeedback({
      type: 'success',
      text: `Saved ${editName} configuration as v${editingAgent.currentVersion + 1}.`,
    });
    setEditingAgent(null);
  };

  const handleStopActive = async (runId: string) => {
    const res = await cancelRun(runId);
    setFeedback({ type: res.ok ? 'info' : 'danger', text: res.message });
  };

  const handleClone = async (agent: AgentDefinition) => {
    const cloned = await duplicateAgent(agent.id);
    if (cloned) {
      setFeedback({
        type: 'info',
        text: `Cloned "${agent.name}" into draft "${cloned.name}".`,
      });
    }
  };

  const confirmDelete = async () => {
    if (!deleteTarget || deleting || deleteBlocked) return;
    setDeleting(true);
    setDeleteError('');
    try {
      await deleteAgent(deleteTarget.id);
      deleteDialog.current?.close();
      setFeedback({ type: 'success', text: `Deleted "${deleteTarget.name}" and its work history.` });
    } catch (error) {
      setDeleteError(error instanceof Error ? error.message : 'Could not delete agent.');
    } finally {
      setDeleting(false);
    }
  };

  const historyAgent = agents.find((a) => a.id === historyAgentId) ?? null;
  const reviewAgent = agents.find((a) => a.id === reviewAgentId) ?? null;

  return (
    <div className="page-content">
      {feedback && (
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

      {/* Roster Toolbar: Filters + Onboard Agent Trigger */}
      <div className="filter-bar">
        <div className="row" style={{ flex: 1, minWidth: 240 }}>
          <div style={{ position: 'relative', flex: '1 1 220px', maxWidth: 320 }}>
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
              aria-label="Search agents by name, role, instructions, or skills"
              placeholder="Search agents, skills, or instructions…"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
            />
          </div>

          <select
            className="select"
            style={{ width: 'auto' }}
            aria-label="Sort agents"
            value={sortBy}
            onChange={(e) => setSortBy(e.target.value as RosterSortKey)}
          >
            <option value="performance">Sort: Performance</option>
            <option value="deliverables">Sort: Deliverables</option>
            <option value="speed">Sort: Turnaround Speed</option>
            <option value="name">Sort: Name</option>
          </select>

          <select
            className="select"
            style={{ width: 'auto' }}
            aria-label="Filter by lifecycle"
            value={lifecycleFilter}
            onChange={(e) => setLifecycleFilter(e.target.value as 'all' | AgentLifecycle)}
          >
            <option value="all">All lifecycles</option>
            <option value="active">Active</option>
            <option value="draft">Draft</option>
            <option value="paused">Paused</option>
            <option value="archived">Archived</option>
          </select>

          <select
            className="select"
            style={{ width: 'auto' }}
            aria-label="Filter by agent status"
            value={statusFilter}
            onChange={e => setStatusFilter(e.target.value)}
          >
            <option value="all">All statuses</option>
            {statusFilters.map(kind => <option key={kind} value={kind}>{indicators[kind].label}</option>)}
          </select>
        </div>

        <div className="row">
          <span className="muted">
            <strong>{filteredAgents.length}</strong> of {agents.length} agent
            {agents.length === 1 ? '' : 's'}
          </span>
          <button type="button" className="btn btn-primary" onClick={openOnboardWizard}>
            <UserPlus size={15} aria-hidden="true" /> Onboard Agent
          </button>
        </div>
      </div>

      {/* Per-Agent Performance, Configuration & Actions Grid */}
      {filteredAgents.length === 0 ? (
        <div className="empty-state">
          <AlertTriangle size={28} aria-hidden="true" />
          <h3>No agents match your filter</h3>
          <p>Adjust your search filters or onboard a new teammate to expand your squad.</p>
          <div className="row" style={{ justifyContent: 'center' }}>
            <button
              type="button"
              className="btn"
              onClick={() => {
                setSearch('');
                setLifecycleFilter('all');
                setStatusFilter('all');
              }}
            >
              Reset Filters
            </button>
            <button type="button" className="btn btn-primary" onClick={openOnboardWizard}>
              <UserPlus size={14} aria-hidden="true" /> Onboard Agent
            </button>
          </div>
        </div>
      ) : (
        <div className="roster-grid">
          {filteredAgents.map((agent) => {
            const runtime = runtimes.find((r) => r.id === agent.defaultRuntimeId);
            const status = agentStatuses[agent.id];
            const activeRun = status.activeRun;
            const perf = perfByAgent.get(agent.id)!;
            const isInstructionsExpanded = !!expandedInstructions[agent.id];

            const standingBadgeClass =
              perf.standing === 'top_performer'
                ? 'badge-success'
                : perf.standing === 'reliable'
                ? 'badge-info'
                : perf.standing === 'needs_coaching'
                ? 'badge-warning'
                : 'badge-neutral';

            const barClass =
              (perf.deliveryRate ?? 0) >= 90
                ? 'high'
                : (perf.deliveryRate ?? 0) >= 70
                ? 'mid'
                : 'low';

            return (
              <article
                key={agent.id}
                className="teammate-card"
                aria-label={`Agent ${agent.name}`}
              >
                <div
                  className="teammate-card-accent"
                  style={{
                    background: `linear-gradient(90deg, ${agent.accentColor}, color-mix(in srgb, ${agent.accentColor} 40%, #60a5fa))`,
                  }}
                />
                <div className="teammate-card-body">
                  {/* Identity & Status */}
                  <div className="teammate-header">
                    <div className="teammate-identity">
                      <AgentAvatar
                        name={agent.name}
                        initials={agent.avatarInitials}
                        accentColor={agent.accentColor}
                        avatarStyle={agent.avatarStyle}
                        size={52}
                        status={status}
                        decorative
                      />
                      <div>
                        <h3 className="teammate-name">{agent.name}</h3>
                        <div className="teammate-role">{agent.role}</div>
                        {agent.tagline && (
                          <div className="muted" style={{ marginTop: 2 }}>
                            {agent.tagline}
                          </div>
                        )}
                      </div>
                    </div>
                    <span className={`badge ${standingBadgeClass}`} title="Performance standing">
                      <Award size={12} aria-hidden="true" /> {perf.standingLabel}
                    </span>
                  </div>

                  <div className="row">
                    <AgentStatusBadges status={status} />
                    <span className="muted mono" style={{ marginLeft: 'auto' }}>
                      v{agent.currentVersion}
                    </span>
                  </div>

                  {/* Performance Summary */}
                  <div className="perf-scorecard" aria-label={`${agent.name} performance`}>
                    <div className="perf-metrics-row">
                      <div className="perf-metric-cell">
                        <span className="perf-metric-label">Reliability</span>
                        <span className="perf-metric-val">
                          {perf.deliveryRate !== null ? `${perf.deliveryRate}%` : 'New'}
                        </span>
                        <span className="muted">
                          {perf.completedRuns}/{perf.completedRuns + perf.failedRuns} shipped
                        </span>
                      </div>

                      <div className="perf-metric-cell">
                        <span className="perf-metric-label">Turnaround</span>
                        <span className="perf-metric-val">
                          {formatDuration(perf.avgDurationMs)}
                        </span>
                        <span className="muted">
                          {perf.artifactsDelivered} artifact
                          {perf.artifactsDelivered === 1 ? '' : 's'}
                        </span>
                      </div>

                      <div className="perf-metric-cell">
                        <span className="perf-metric-label">Quality</span>
                        <span className="perf-metric-val">
                          {perf.avgRating !== null ? (
                            <>
                              {perf.avgRating}
                              <Star
                                size={13}
                                fill="#f59e0b"
                                color="#f59e0b"
                                aria-hidden="true"
                              />
                            </>
                          ) : (
                            'Unrated'
                          )}
                        </span>
                        <span className="muted">
                          {perf.ratedRunCount > 0 ? `${perf.ratedRunCount} reviews` : 'No rating'}
                        </span>
                      </div>
                    </div>

                    {perf.deliveryRate !== null && (
                      <div
                        className="perf-bar-track"
                        role="img"
                        aria-label={`Delivery reliability ${perf.deliveryRate}%`}
                      >
                        <div
                          className={`perf-bar-fill ${barClass}`}
                          style={{ width: `${perf.deliveryRate}%` }}
                        />
                      </div>
                    )}

                    <div className="streak-row">
                      <span className="muted" style={{ fontWeight: 600 }}>
                        Recent track record ({perf.recentOutcomes.length})
                      </span>
                      {perf.recentOutcomes.length === 0 ? (
                        <span className="muted">No runs yet</span>
                      ) : (
                        <div className="streak-dots" aria-label="Recent run outcomes">
                          {perf.recentOutcomes.map((o) => (
                            <button
                              key={o.runId}
                              type="button"
                              className={`streak-dot-btn streak-dot ${o.state}`}
                              title={`${o.runId}: ${o.state} — click to inspect`}
                              aria-label={`Inspect run ${o.runId} (${o.state})`}
                              onClick={() => openRunInWorkCenter(o.runId)}
                            />
                          ))}
                        </div>
                      )}
                    </div>
                  </div>

                  {/* Configuration Summary */}
                  <div className="roster-config-box" aria-label={`${agent.name} configuration`}>
                    <div className="desk-bubble-label">
                      <span className="row" style={{ gap: 5 }}>
                        <Settings2 size={12} aria-hidden="true" /> Configuration
                      </span>
                      <span>Updated {new Date(agent.updatedAt).toLocaleDateString()}</span>
                    </div>

                    <div className="roster-config-grid">
                      <div>
                        <span className="roster-config-key">Pinned Runtime</span>
                        <div className="roster-config-val">
                          {runtime?.name ??
                            `${runtimeTypeLabels[agent.runtimeType]} (${agent.defaultRuntimeId})`}
                        </div>
                      </div>
                      <div>
                        <span className="roster-config-key">
                          {agent.runtimeType === 'hosted_simulator' ? 'Simulated Tools' : 'Allowed Skills'} ({agent.allowedTools.length})
                        </span>
                        <div className="chip-list" style={{ marginTop: 4 }}>
                          {agent.allowedTools.length > 0 ? (
                            agent.allowedTools.map((tool) => (
                              <span key={tool} className="skill-pill">
                                {getToolLabel(tool)}
                              </span>
                            ))
                          ) : (
                            <span className="muted">Prompt-only</span>
                          )}
                        </div>
                      </div>
                    </div>

                    <div style={{ marginTop: 4 }}>
                      <div className="row-between">
                        <span className="roster-config-key">Working Instructions</span>
                        {agent.instructions.length > 120 && (
                          <button
                            type="button"
                            className="btn btn-ghost btn-sm"
                            style={{ padding: '2px 6px', fontSize: 11 }}
                            onClick={() =>
                              setExpandedInstructions((prev) => ({
                                ...prev,
                                [agent.id]: !prev[agent.id],
                              }))
                            }
                          >
                            {isInstructionsExpanded ? 'Collapse' : 'Expand'}
                          </button>
                        )}
                      </div>
                      <p
                        className={`roster-instructions ${
                          isInstructionsExpanded ? 'expanded' : ''
                        }`}
                      >
                        {agent.instructions}
                      </p>
                    </div>
                  </div>
                </div>

                {/* Actions Footer */}
                <div className="teammate-footer roster-actions-footer">
                  <div className="row">
                    <button
                      type="button"
                      className="btn btn-primary btn-sm"
                      disabled={agent.lifecycle !== 'active'}
                      onClick={() => setAssignTarget(agent)}
                    >
                      <Send size={12} aria-hidden="true" /> Assign Task
                    </button>

                    <button
                      type="button"
                      className="btn btn-sm"
                      onClick={() => setReviewAgentId(agent.id)}
                    >
                      <BarChart3 size={12} aria-hidden="true" /> 1-on-1 Review
                    </button>

                    {activeRun && (
                      <button
                        type="button"
                        className="btn btn-danger btn-sm"
                        disabled={activeRun.state === 'cancelling'}
                        onClick={() => handleStopActive(activeRun.id)}
                      >
                        <Square size={11} aria-hidden="true" />
                        {activeRun.state === 'cancelling' ? 'Stopping…' : 'Stop'}
                      </button>
                    )}
                  </div>

                  <div className="row">
                    <button
                      type="button"
                      className="btn btn-sm"
                      onClick={() => startEditing(agent)}
                    >
                      <Edit3 size={12} aria-hidden="true" /> Edit
                    </button>
                    <button
                      type="button"
                      className="btn btn-sm"
                      onClick={() => setHistoryAgentId(agent.id)}
                    >
                      <History size={12} aria-hidden="true" /> Versions
                    </button>
                    <button
                      type="button"
                      className="btn btn-sm"
                      title="Duplicate agent as draft"
                      onClick={() => handleClone(agent)}
                    >
                      <Copy size={12} aria-hidden="true" /> Clone
                    </button>
                    {agent.lifecycle === 'active' ? (
                      <button
                        type="button"
                        className="btn btn-sm"
                        onClick={() => setAgentLifecycle(agent.id, 'paused')}
                      >
                        <Pause size={12} aria-hidden="true" /> Pause
                      </button>
                    ) : (
                      <button
                        type="button"
                        className="btn btn-sm"
                        onClick={() => setAgentLifecycle(agent.id, 'active')}
                      >
                        <Play size={12} aria-hidden="true" />{' '}
                        {agent.lifecycle === 'archived' ? 'Restore' : 'Activate'}
                      </button>
                    )}
                    {agent.lifecycle !== 'archived' && (
                      <button
                        type="button"
                        className="btn btn-sm"
                        onClick={() => setAgentLifecycle(agent.id, 'archived')}
                      >
                        <Archive size={12} aria-hidden="true" /> Archive
                      </button>
                    )}
                    <button
                      type="button"
                      className="btn btn-danger btn-sm"
                      aria-label={`Delete agent ${agent.name}`}
                      onClick={() => {
                        setFeedback(null);
                        setDeleteError('');
                        setDeleteId(agent.id);
                        deleteDialog.current?.showModal();
                      }}
                    >
                      <Trash2 size={12} aria-hidden="true" /> Delete
                    </button>
                  </div>
                </div>
              </article>
            );
          })}
        </div>
      )}

      <dialog className="modal-panel delete-dialog" ref={deleteDialog} aria-labelledby="delete-agent-title"
        aria-describedby="delete-agent-warning" onClose={() => setDeleteId(undefined)}
        onKeyDown={event => {
          if (event.key !== 'Escape') return;
          event.preventDefault();
          if (!deleting) event.currentTarget.close();
        }}
        onCancel={e => { if (deleting) e.preventDefault(); }}>
        <h2 id="delete-agent-title" className="card-title">Delete agent?</h2>
        {deleteTarget ? (
          <>
            <p id="delete-agent-warning">
              Permanently delete <strong>{deleteTarget.name}</strong>, all configuration versions, coaching notes,
              and the following work from Agent Team? <strong>This cannot be undone.</strong>
            </p>
            <dl className="delete-agent-counts">
              <div><dt>Tasks</dt><dd>{tasks.filter(t => t.agentId === deleteId).length}</dd></div>
              <div><dt>Runs and logs</dt><dd>{targetRuns.length}</dd></div>
              <div><dt>Artifacts</dt><dd>{targetRuns.reduce((sum, r) => sum + r.artifacts.length, 0)}</dd></div>
              <div><dt>Schedules</dt><dd>{schedules.filter(s => s.agentId === deleteId).length}</dd></div>
            </dl>
            <p className="muted">Archive instead to keep this history. Copies on paired devices and external changes are not removed.</p>
            {deleteBlocked && <p className="banner banner-danger" role="alert">Finish or cancel all queued and active runs before deleting this agent.</p>}
          </>
        ) : !deleting && <p id="delete-agent-warning">This agent is no longer on the roster.</p>}
        {deleteError && <p className="banner banner-danger" role="alert">{deleteError}</p>}
        <div className="row-between">
          <button type="button" className="btn" disabled={deleting} onClick={() => deleteDialog.current?.close()}>Cancel</button>
          <button type="button" className="btn btn-danger" disabled={!deleteTarget || !!deleteBlocked || deleting}
            onClick={confirmDelete}>
            {deleting ? 'Deleting…' : 'Delete Agent'}
          </button>
        </div>
      </dialog>

      {/* Edit Configuration Modal */}
      {editingAgent && (
        <div
          className="modal-backdrop"
          role="dialog"
          aria-modal="true"
          aria-labelledby="edit-agent-title"
          onClick={() => setEditingAgent(null)}
        >
          <div className="modal-panel" onClick={(e) => e.stopPropagation()}>
            <h2 id="edit-agent-title" className="card-title" style={{ marginBottom: 12 }}>
              Edit {editingAgent.name} (creates v{editingAgent.currentVersion + 1})
            </h2>
            <form className="form-grid" onSubmit={saveEdit}>
              <div className="field">
                <label htmlFor="edit-name">Name</label>
                <input
                  id="edit-name"
                  className="input"
                  value={editName}
                  onChange={(e) => setEditName(e.target.value)}
                />
              </div>
              <div className="field">
                <label htmlFor="edit-role">Role</label>
                <input
                  id="edit-role"
                  className="input"
                  value={editRole}
                  onChange={(e) => setEditRole(e.target.value)}
                />
              </div>
              <div className="field">
                <label htmlFor="edit-instructions">Instructions</label>
                <textarea
                  id="edit-instructions"
                  className="textarea"
                  value={editInstructions}
                  onChange={(e) => setEditInstructions(e.target.value)}
                />
              </div>
              <div className="field">
                <label htmlFor="edit-runtime">
                  Default Runtime Instance ({runtimeTypeLabels[editingAgent.runtimeType]})
                </label>
                <select
                  id="edit-runtime"
                  className="select"
                  value={editRuntimeId}
                  onChange={(e) => {
                    setEditRuntimeId(e.target.value);
                    if (editingRuntime?.device || compatibleRunners.find(r => r.id === e.target.value)?.device) setEditTools([]);
                  }}
                >
                  {!editingRuntime && <option value="">Choose a registered runtime</option>}
                  {compatibleRunners.map((r) => (
                    <option key={r.id} value={r.id}>
                      {r.name} ({r.connectivity})
                    </option>
                  ))}
                </select>
              </div>
              <div className="field">
                <label>{editingAgent.runtimeType === 'hosted_simulator' ? 'Simulated Tools' : 'Tool Allowlist'}</label>
                {editingRuntime?.device?.profile?.allowRead && (
                  <span className="field-hint">Read is required for other grants. Edits and native checks run automatically. Checks can execute project code as the Windows user. Scripts, Git writes and deployments require approval. Grant edit, commit, push and PR in order.</span>
                )}
                <div className="row">
                  {!editOptions.length && <span>Prompt-only</span>}
                  {editOptions.map((tool) => {
                    const checked = editTools.includes(tool.id);
                    return (
                      <label
                        key={tool.id}
                        className="tool-chip"
                        title={tool.description}
                        style={{
                          display: 'inline-flex',
                          alignItems: 'center',
                          gap: 5,
                          cursor: 'pointer',
                        }}
                      >
                        <input
                          type="checkbox"
                          checked={checked}
                          disabled={!!editingRuntime?.device && missingPrerequisite(tool.id, editTools)}
                          onChange={() => setEditTools(prev => toggleTool(prev, tool.id, !!editingRuntime?.device))}
                        />
                        {editingRuntime?.device ? tool.name : tool.id}
                      </label>
                    );
                  })}
                </div>
              </div>
              <div className="field">
                <label htmlFor="edit-summary">Version Note</label>
                <input
                  id="edit-summary"
                  className="input"
                  placeholder="What changed in this version?"
                  value={editSummary}
                  onChange={(e) => setEditSummary(e.target.value)}
                />
              </div>
              <div className="row-between">
                <button type="button" className="btn" onClick={() => setEditingAgent(null)}>
                  Cancel
                </button>
                <button type="submit" className="btn btn-primary" disabled={!editingRuntime}>
                  Save Version v{editingAgent.currentVersion + 1}
                </button>
              </div>
            </form>
          </div>
        </div>
      )}

      {/* Version History Modal */}
      {historyAgent && (
        <div
          className="modal-backdrop"
          role="dialog"
          aria-modal="true"
          aria-labelledby="history-modal-title"
          onClick={() => setHistoryAgentId(null)}
        >
          <div className="modal-panel" onClick={(e) => e.stopPropagation()}>
            <div className="card-header">
              <div>
                <h2 id="history-modal-title" className="card-title">
                  Version History — {historyAgent.name}
                </h2>
                <p className="card-subtitle">
                  Current version: v{historyAgent.currentVersion}
                </p>
              </div>
              <button
                type="button"
                className="btn btn-sm"
                onClick={() => setHistoryAgentId(null)}
              >
                Close
              </button>
            </div>
            <div className="form-grid">
              {historyAgent.versions.map((v) => (
                <div
                  key={v.version}
                  style={{
                    padding: 12,
                    border: '1px solid var(--border-subtle)',
                    borderRadius: 10,
                  }}
                >
                  <div className="row-between">
                    <strong>
                      v{v.version} — {v.summary}
                    </strong>
                    {v.version !== historyAgent.currentVersion && (
                      <button
                        type="button"
                        className="btn btn-sm"
                        onClick={() => rollbackAgentVersion(historyAgent.id, v.version)}
                      >
                        <RotateCcw size={12} aria-hidden="true" /> Rollback
                      </button>
                    )}
                  </div>
                  <div className="muted" style={{ marginTop: 4 }}>
                    {new Date(v.createdAt).toLocaleString()} · Tools:{' '}
                    <span className="mono">{v.allowedTools.join(', ') || 'none'}</span>
                  </div>
                </div>
              ))}
            </div>
          </div>
        </div>
      )}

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

