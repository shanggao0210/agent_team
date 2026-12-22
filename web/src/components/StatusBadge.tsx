import React from 'react';
import {
  Activity,
  AlertCircle,
  CheckCircle2,
  Clock,
  PauseCircle,
  Wifi,
  WifiOff,
  XCircle,
  HelpCircle,
} from 'lucide-react';
import type {
  AgentLifecycle,
  ExecutionState,
  RunState,
  RuntimeConnectivity,
} from '../types/domain';

export const LifecycleBadge: React.FC<{ lifecycle: AgentLifecycle }> = ({ lifecycle }) => {
  switch (lifecycle) {
    case 'active':
      return (
        <span className="badge badge-success" title="Agent lifecycle">
          <CheckCircle2 size={12} aria-hidden="true" /> Active
        </span>
      );
    case 'draft':
      return (
        <span className="badge badge-info" title="Agent lifecycle">
          <Clock size={12} aria-hidden="true" /> Draft
        </span>
      );
    case 'paused':
      return (
        <span className="badge badge-warning" title="Agent lifecycle">
          <PauseCircle size={12} aria-hidden="true" /> Paused
        </span>
      );
    case 'archived':
      return (
        <span className="badge badge-neutral" title="Agent lifecycle">
          Archived
        </span>
      );
  }
};

export const ConnectivityBadge: React.FC<{ connectivity: RuntimeConnectivity }> = ({
  connectivity,
}) => {
  switch (connectivity) {
    case 'online':
      return (
        <span className="badge badge-success" title="Runtime connectivity">
          <Wifi size={12} aria-hidden="true" /> Online
        </span>
      );
    case 'offline':
      return (
        <span className="badge badge-danger" title="Runtime connectivity">
          <WifiOff size={12} aria-hidden="true" /> Offline
        </span>
      );
    case 'unknown':
      return (
        <span className="badge badge-warning" title="Runtime connectivity">
          <HelpCircle size={12} aria-hidden="true" /> Unknown
        </span>
      );
  }
};

export const ExecutionBadge: React.FC<{ state: ExecutionState }> = ({ state }) => {
  switch (state) {
    case 'running':
      return (
        <span className="badge badge-info" title="Execution state">
          <Activity size={12} aria-hidden="true" /> Running
        </span>
      );
    case 'waiting':
      return (
        <span className="badge badge-warning" title="Execution state">
          <Clock size={12} aria-hidden="true" /> Waiting
        </span>
      );
    case 'blocked':
      return (
        <span className="badge badge-warning" title="Execution state">
          <AlertCircle size={12} aria-hidden="true" /> Blocked
        </span>
      );
    case 'failed':
      return (
        <span className="badge badge-danger" title="Execution state">
          <XCircle size={12} aria-hidden="true" /> Failed
        </span>
      );
    case 'idle':
    default:
      return (
        <span className="badge badge-neutral" title="Execution state">
          Idle
        </span>
      );
  }
};

export const RunStateBadge: React.FC<{ state: RunState }> = ({ state }) => {
  switch (state) {
    case 'queued':
      return (
        <span className="badge badge-neutral">
          <Clock size={12} aria-hidden="true" /> Queued
        </span>
      );
    case 'running':
      return (
        <span className="badge badge-info">
          <Activity size={12} aria-hidden="true" /> Running
        </span>
      );
    case 'waiting':
      return (
        <span className="badge badge-warning">
          <Clock size={12} aria-hidden="true" /> Waiting
        </span>
      );
    case 'cancelling':
      return (
        <span className="badge badge-warning">
          <Clock size={12} aria-hidden="true" /> Cancelling…
        </span>
      );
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
