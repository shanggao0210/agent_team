import React, { useEffect, useState } from 'react';
import { Send, X } from 'lucide-react';
import { HOSTED_TASK_EXAMPLE, LOCAL_TASK_PATH } from '../data/seed';
import { useAppStore } from '../store/AppStore';
import type { AgentDefinition, TaskPriority } from '../types/domain';
import { AgentAvatar } from './AgentAvatar';
import { ConnectivityBadge } from './StatusBadge';
import { WorkspacePicker } from './WorkspacePicker';
import { readWorkspace } from '../utils/workspace';

interface AssignTaskModalProps {
  agent: AgentDefinition;
  onClose: () => void;
}

export const AssignTaskModal: React.FC<AssignTaskModalProps> = ({ agent, onClose }) => {
  const { runtimes, isHostedBackend, runtimeTypeLabels, startTask, openRunInWorkCenter } = useAppStore();
  const compatibleRuntimes = runtimes.filter((r) => r.isMvpSupported && r.type === agent.runtimeType);
  const isHostedSimulation = agent.runtimeType === 'hosted_simulator';

  const [objective, setObjective] = useState('');
  const [inputs, setInputs] = useState(isHostedBackend ? '' : LOCAL_TASK_PATH);
  const [runtimeId, setRuntimeId] = useState(agent.defaultRuntimeId);
  const [priority, setPriority] = useState<TaskPriority>('normal');
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [onClose]);

  const selectedRuntime = compatibleRuntimes.find((r) => r.id === runtimeId);

  const handleSubmit = async (e: React.FormEvent<HTMLFormElement>) => {
    e.preventDefault();
    if (!objective.trim()) {
      setError(`Tell ${agent.name} what you'd like them to work on.`);
      return;
    }
    const res = await startTask({
      objective,
      inputs,
      ...readWorkspace(e.currentTarget),
      agentId: agent.id,
      runtimeId,
      priority,
    });
    if (!res.ok) {
      setError(res.error);
      return;
    }
    onClose();
    openRunInWorkCenter(res.run.id);
  };

  return (
    <div
      className="modal-backdrop"
      role="dialog"
      aria-modal="true"
      aria-labelledby="assign-modal-title"
      onClick={onClose}
    >
      <div className="modal-panel" onClick={(e) => e.stopPropagation()}>
        <div className="card-header">
          <div className="row" style={{ gap: 12 }}>
            <AgentAvatar
              name={agent.name}
              initials={agent.avatarInitials}
              accentColor={agent.accentColor}
              avatarStyle={agent.avatarStyle}
              size={44}
              lifecycle={agent.lifecycle}
              connectivity={selectedRuntime?.connectivity}
              executionState={agent.executionState}
              showPresence
            />
            <div>
              <h2 id="assign-modal-title" className="card-title">
                Brief {agent.name}
              </h2>
              <p className="card-subtitle">
                {agent.role} · Pinned to <strong>{runtimeTypeLabels[agent.runtimeType]}</strong>
              </p>
            </div>
          </div>
          <button
            type="button"
            className="btn btn-ghost btn-sm"
            aria-label="Close modal"
            onClick={onClose}
          >
            <X size={16} aria-hidden="true" />
          </button>
        </div>

        {error && (
          <div className="banner banner-danger" role="alert" style={{ marginBottom: 14 }}>
            <span>{error}</span>
          </div>
        )}

        <form className="form-grid" onSubmit={handleSubmit}>
          <div className="field">
            <label htmlFor="quick-objective">What should {agent.name} work on?</label>
            <textarea
              id="quick-objective"
              className="textarea"
              placeholder={isHostedSimulation
                ? HOSTED_TASK_EXAMPLE.objective
                : `e.g., Hey ${agent.name}, summarize the local repository and highlight open risks`}
              value={objective}
              onChange={(e) => {
                setObjective(e.target.value);
                setError(null);
              }}
              autoFocus
            />
          </div>

          <div className="field">
            <label htmlFor="quick-inputs">
              {isHostedBackend ? 'Task Context (optional)' : 'Workspace / Context Path (optional)'}
            </label>
            <input
              id="quick-inputs"
              className="input"
              value={inputs}
              onChange={(e) => setInputs(e.target.value)}
              placeholder={isHostedSimulation ? HOSTED_TASK_EXAMPLE.context : isHostedBackend ? 'Additional context' : `e.g., ${LOCAL_TASK_PATH}`}
            />
            <span className="field-hint">
              {selectedRuntime?.device ? 'Provide context, not a filesystem path.' : isHostedSimulation
                ? 'Provide sample data for the simulation. The simulator cannot read files on your computer.'
                : `${agent.name} can access anywhere on your local PC within their configured skill allowlist.`}
            </span>
          </div>

          <div className="grid-two">
            <div className="field">
              <label htmlFor="quick-runtime">
                {isHostedSimulation ? 'Runtime' : `Workstation (${runtimeTypeLabels[agent.runtimeType]})`}
              </label>
              <select
                id="quick-runtime"
                className="select"
                value={runtimeId}
                onChange={(e) => {
                  setRuntimeId(e.target.value);
                  setError(null);
                }}
              >
                {!selectedRuntime && <option value="">Choose an available instance</option>}
                {compatibleRuntimes.map((r) => (
                  <option key={r.id} value={r.id}>
                    {r.name} ({r.connectivity})
                  </option>
                ))}
              </select>
              {selectedRuntime && (
                <div className="row" style={{ marginTop: 4 }}>
                  <ConnectivityBadge connectivity={selectedRuntime.connectivity} />
                  <span className="muted">{isHostedSimulation ? selectedRuntime.availabilityLabel : selectedRuntime.engine}</span>
                </div>
              )}
            </div>

            <div className="field">
              <label htmlFor="quick-priority">Priority</label>
              <select
                id="quick-priority"
                className="select"
                value={priority}
                onChange={(e) => setPriority(e.target.value as TaskPriority)}
              >
                <option value="low">Low</option>
                <option value="normal">Normal</option>
                <option value="high">High</option>
              </select>
            </div>
          </div>

          <WorkspacePicker runtime={selectedRuntime} />
          <div className="row-between" style={{ marginTop: 6 }}>
            <button type="button" className="btn" onClick={onClose}>
              Cancel
            </button>
            <button type="submit" className="btn btn-primary" disabled={!selectedRuntime}>
              <Send size={14} aria-hidden="true" /> Send to {agent.name}
            </button>
          </div>
        </form>
      </div>
    </div>
  );
};
