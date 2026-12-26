import React from 'react';
import {
  AlertCircle,
  CheckCircle2,
  XCircle,
} from 'lucide-react';
import type {
  AgentLifecycle,
  RunRecord,
  RuntimeConnectivity,
} from '../types/domain';
import { isActiveRunState, needsApproval, needsInput, type AgentStatus } from '../utils/performance';
import { agentIndicators, indicators } from './agentIndicators';

function Indicator({ kind, title }: { kind: keyof typeof indicators; title: string }) {
  const { label, Icon, tone } = indicators[kind];
  const historical = kind === 'failed' || kind === 'interrupted' || kind === 'last_blocked';
  return (
    <span className={`agent-indicator ${historical ? 'last-run-issue' : 'badge'} badge-${tone}`} title={title}>
      <Icon size={12} aria-hidden="true" fill={kind === 'available' ? 'currentColor' : 'none'} /> {label}
    </span>
  );
}

export function LifecycleBadge({ lifecycle }: { lifecycle: AgentLifecycle }) {
  return <Indicator kind={lifecycle} title="Agent lifecycle" />;
}

export function ConnectivityBadge({ connectivity }: { connectivity: RuntimeConnectivity }) {
  return <Indicator kind={connectivity} title="Runtime connectivity" />;
}

export function AgentStatusBadges({ status, compact }: { status: AgentStatus; compact?: boolean }) {
  return agentIndicators(status, compact).map(kind => {
    const title = kind === status.lifecycle ? 'Agent lifecycle'
      : kind === status.connectivity || kind === 'unready' ? 'Runtime connectivity'
      : kind === status.lastIssue ? 'Last finished run' : 'Current work';
    return <Indicator key={kind} kind={kind} title={title} />;
  });
}

export const RunStateBadge: React.FC<{ run: RunRecord }> = ({ run }) => {
  if (isActiveRunState(run.state)) {
    return <Indicator kind={needsInput(run) ? 'clarification' : needsApproval(run) ? 'approval' : run.state} title="Run state" />;
  }
  switch (run.state) {
    case 'completed':
      return (
        <span className="badge badge-success">
          <CheckCircle2 size={12} aria-hidden="true" /> Completed
        </span>
      );
    case 'failed':
      return (
        <span className="badge badge-danger">
          <XCircle size={12} aria-hidden="true" /> Failed
        </span>
      );
    case 'blocked':
      return <span className="badge badge-warning"><AlertCircle size={12} aria-hidden="true" /> Blocked</span>;
    case 'interrupted':
      return <span className="badge badge-warning"><AlertCircle size={12} /> Interrupted</span>;
    case 'cancelled':
      return (
        <span className="badge badge-neutral">
          <XCircle size={12} aria-hidden="true" /> Cancelled
        </span>
      );
  }
};
