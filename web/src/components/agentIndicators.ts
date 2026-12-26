import {
  Activity, AlertTriangle, Circle, CircleCheck, CircleHelp, CircleX, Clock, Hourglass,
  PauseCircle, Square, Wifi, type LucideIcon,
} from 'lucide-react';
import type { AgentStatus } from '../utils/performance';

type Indicator = NonNullable<AgentStatus['lifecycle' | 'connectivity' | 'activity' | 'lastIssue']>;

export const indicators = {
  active: { label: 'Active', Icon: CircleCheck, tone: 'neutral' },
  draft: { label: 'Draft', Icon: Clock, tone: 'neutral' },
  paused: { label: 'Paused', Icon: PauseCircle, tone: 'neutral' },
  archived: { label: 'Archived', Icon: Circle, tone: 'neutral' },
  online: { label: 'Online', Icon: Wifi, tone: 'neutral' },
  offline: { label: 'Runner offline', Icon: Circle, tone: 'neutral' },
  unknown: { label: 'Runner status unknown', Icon: CircleHelp, tone: 'warning' },
  unready: { label: 'Runner not ready', Icon: CircleHelp, tone: 'warning' },
  available: { label: 'Available', Icon: Circle, tone: 'success' },
  queued: { label: 'Queued', Icon: Hourglass, tone: 'neutral' },
  running: { label: 'Running', Icon: Activity, tone: 'info' },
  waiting: { label: 'Waiting', Icon: Clock, tone: 'warning' },
  approval: { label: 'Waiting for approval', Icon: Clock, tone: 'warning' },
  clarification: { label: 'Waiting for your input', Icon: CircleHelp, tone: 'warning' },
  blocked: { label: 'Blocked', Icon: AlertTriangle, tone: 'danger' },
  cancelling: { label: 'Cancelling', Icon: Square, tone: 'neutral' },
  failed: { label: 'Last run failed', Icon: CircleX, tone: 'danger' },
  last_blocked: { label: 'Last run blocked', Icon: AlertTriangle, tone: 'warning' },
  interrupted: { label: 'Last run interrupted', Icon: AlertTriangle, tone: 'warning' },
} satisfies Record<Indicator, { label: string; Icon: LucideIcon; tone: string }>;

// The first compact indicator controls presence. A past outcome can only be secondary.
export function agentIndicators(status: AgentStatus, compact = false): Indicator[] {
  const keys: Indicator[] = [];
  if (!compact || status.lifecycle !== 'active') keys.push(status.lifecycle);
  if (!compact || status.connectivity !== 'online') keys.push(status.connectivity);
  if (status.activity) keys.push(status.activity);
  if (status.lastIssue) keys.push(status.lastIssue);
  return keys;
}
