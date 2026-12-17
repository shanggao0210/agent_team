import React, { useEffect, useState } from 'react';
import { Send, X } from 'lucide-react';
import { RUNTIME_TYPE_LABELS } from '../data/seed';
import { useAppStore } from '../store/AppStore';
import type { AgentDefinition, TaskPriority } from '../types/domain';
import { AgentAvatar } from './AgentAvatar';
import { ConnectivityBadge } from './StatusBadge';

interface AssignTaskModalProps {
  agent: AgentDefinition;
  onClose: () => void;
}

export const AssignTaskModal: React.FC<AssignTaskModalProps> = ({ agent, onClose }) => {
  const { runtimes, startTask, openRunInWorkCenter } = useAppStore();
  const compatibleRuntimes = runtimes.filter((r) => r.type === agent.runtimeType);

  const [objective, setObjective] = useState('');
  const [inputs, setInputs] = useState('D:\\Workspace\\Code\\agent_team');
  const [runtimeId, setRuntimeId] = useState(
    compatibleRuntimes.find((r) => r.id === agent.defaultRuntimeId)?.id ??
      compatibleRuntimes[0]?.id ??
      ''
  );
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

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!objective.trim()) {
      setError(`Tell ${agent.name} what you'd like them to work on.`);
      return;
    }
    const res = await startTask({
      objective,
      inputs,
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
                {agent.role} · Pinned to <strong>{RUNTIME_TYPE_LABELS[agent.runtimeType]}</strong>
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
              placeholder={`e.g., Hey ${agent.name}, summarize the local repository and highlight open risks`}
              value={objective}
              onChange={(e) => {
                setObjective(e.target.value);
                setError(null);
              }}
              autoFocus
            />
          </div>

          <div className="field">
            <label htmlFor="quick-inputs">Workspace / Context Path (optional)</label>
            <input
              id="quick-inputs"
              className="input"
              value={inputs}
              onChange={(e) => setInputs(e.target.value)}
              placeholder="e.g., D:\Workspace\Code\agent_team"
            />
            <span className="field-hint">
              {agent.name} can access anywhere on your local PC within their configured skill
              allowlist.
            </span>
          </div>

          <div className="grid-two">
            <div className="field">
              <label htmlFor="quick-runtime">
                Workstation ({RUNTIME_TYPE_LABELS[agent.runtimeType]})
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
                {compatibleRuntimes.map((r) => (
                  <option key={r.id} value={r.id}>
                    {r.name} ({r.connectivity})
                  </option>
                ))}
              </select>
              {selectedRuntime && (
                <div className="row" style={{ marginTop: 4 }}>
                  <ConnectivityBadge connectivity={selectedRuntime.connectivity} />
                  <span className="muted">{selectedRuntime.engine}</span>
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

          <div className="row-between" style={{ marginTop: 6 }}>
            <button type="button" className="btn" onClick={onClose}>
              Cancel
            </button>
            <button type="submit" className="btn btn-primary">
              <Send size={14} aria-hidden="true" /> Send to {agent.name}
            </button>
          </div>
        </form>
      </div>
    </div>
  );
};
