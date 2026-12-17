import React from 'react';
import type {
  AgentLifecycle,
  AvatarStyle,
  ExecutionState,
  RuntimeConnectivity,
} from '../types/domain';

interface AgentAvatarProps {
  name: string;
  initials: string;
  accentColor: string;
  avatarStyle?: AvatarStyle;
  size?: number;
  lifecycle?: AgentLifecycle;
  connectivity?: RuntimeConnectivity;
  executionState?: ExecutionState;
  showPresence?: boolean;
}

const PALETTES: Record<string, [string, string]> = {
  '#0d9488': ['#0f766e', '#2dd4bf'],
  '#2563eb': ['#1d4ed8', '#60a5fa'],
  '#7c3aed': ['#6d28d9', '#c084fc'],
  '#d97706': ['#b45309', '#fbbf24'],
  '#db2777': ['#be185d', '#f472b6'],
  '#059669': ['#047857', '#34d399'],
};

function getGradient(accent: string): [string, string] {
  return PALETTES[accent] ?? [accent, '#60a5fa'];
}

function getPresenceClass(
  lifecycle?: AgentLifecycle,
  connectivity?: RuntimeConnectivity,
  executionState?: ExecutionState
): { cls: string; label: string } {
  if (lifecycle === 'archived') return { cls: 'presence-muted', label: 'Archived' };
  if (lifecycle === 'paused') return { cls: 'presence-amber', label: 'Paused' };
  if (lifecycle === 'draft') return { cls: 'presence-muted', label: 'Draft' };
  if (connectivity && connectivity !== 'online') {
    return { cls: 'presence-red', label: 'Runner offline' };
  }
  if (executionState === 'running') {
    return { cls: 'presence-working', label: 'Working on a task' };
  }
  if (executionState === 'failed') {
    return { cls: 'presence-red', label: 'Last run failed' };
  }
  return { cls: 'presence-online', label: 'Available' };
}

export const AgentAvatar: React.FC<AgentAvatarProps> = ({
  name,
  initials,
  accentColor,
  avatarStyle = 'analyst',
  size = 48,
  lifecycle,
  connectivity,
  executionState,
  showPresence = false,
}) => {
  const [from, to] = getGradient(accentColor);
  const gradId = `av-${name.replace(/[^a-z0-9]/gi, '').toLowerCase()}-${size}`;
  const presence = getPresenceClass(lifecycle, connectivity, executionState);
  const isWorking = executionState === 'running' && connectivity === 'online';

  return (
    <div
      className={`teammate-avatar-wrap ${isWorking ? 'is-working' : ''}`}
      style={{ width: size, height: size }}
      aria-label={showPresence ? `${name} (${presence.label})` : name}
    >
      <svg
        width={size}
        height={size}
        viewBox="0 0 64 64"
        fill="none"
        xmlns="http://www.w3.org/2000/svg"
        className="teammate-avatar-svg"
        aria-hidden="true"
      >
        <defs>
          <linearGradient id={gradId} x1="0" y1="0" x2="64" y2="64" gradientUnits="userSpaceOnUse">
            <stop offset="0%" stopColor={from} />
            <stop offset="100%" stopColor={to} />
          </linearGradient>
        </defs>
        <rect width="64" height="64" rx="18" fill={`url(#${gradId})`} />
        {/* Subtle decorative aura */}
        <circle cx="52" cy="12" r="14" fill="white" fillOpacity="0.14" />
        <circle cx="10" cy="56" r="16" fill="black" fillOpacity="0.12" />

        {/* Stylized teammate silhouette & emblem */}
        {avatarStyle === 'analyst' && (
          <>
            <circle cx="32" cy="24" r="10.5" fill="white" fillOpacity="0.95" />
            <path
              d="M15 53C15 43.6 22.6 37 32 37C41.4 37 49 43.6 49 53"
              fill="white"
              fillOpacity="0.92"
            />
            <rect x="24" y="21.5" width="7" height="4.5" rx="2" stroke={from} strokeWidth="2" />
            <rect x="33" y="21.5" width="7" height="4.5" rx="2" stroke={from} strokeWidth="2" />
            <line x1="31" y1="23.5" x2="33" y2="23.5" stroke={from} strokeWidth="2" />
          </>
        )}

        {avatarStyle === 'coordinator' && (
          <>
            <circle cx="32" cy="24" r="10.5" fill="white" fillOpacity="0.95" />
            <path
              d="M15 53C15 43.6 22.6 37 32 37C41.4 37 49 43.6 49 53"
              fill="white"
              fillOpacity="0.92"
            />
            <path
              d="M20 22C20 15 25 11.5 32 11.5C39 11.5 44 15 44 22"
              stroke="white"
              strokeWidth="2.8"
              strokeLinecap="round"
            />
            <rect x="42" y="21" width="4" height="7" rx="2" fill="white" />
            <path d="M44 28C44 31 40 32.5 36 32.5" stroke="white" strokeWidth="2" strokeLinecap="round" />
          </>
        )}

        {avatarStyle === 'ops' && (
          <>
            <circle cx="32" cy="24" r="10.5" fill="white" fillOpacity="0.95" />
            <path
              d="M15 53C15 43.6 22.6 37 32 37C41.4 37 49 43.6 49 53"
              fill="white"
              fillOpacity="0.92"
            />
            <path
              d="M26 45L30 49L38 41"
              stroke={from}
              strokeWidth="3"
              strokeLinecap="round"
              strokeLinejoin="round"
            />
          </>
        )}

        {avatarStyle === 'builder' && (
          <>
            <circle cx="32" cy="24" r="10.5" fill="white" fillOpacity="0.95" />
            <path
              d="M15 53C15 43.6 22.6 37 32 37C41.4 37 49 43.6 49 53"
              fill="white"
              fillOpacity="0.92"
            />
            <path
              d="M26 45L22 48L26 51M38 45L42 48L38 51M33.5 43.5L30.5 52.5"
              stroke={from}
              strokeWidth="2.3"
              strokeLinecap="round"
              strokeLinejoin="round"
            />
          </>
        )}

        {avatarStyle === 'monogram' && (
          <text
            x="32"
            y="38"
            textAnchor="middle"
            fill="white"
            fontSize="21"
            fontWeight="800"
            fontFamily="Plus Jakarta Sans, sans-serif"
          >
            {initials}
          </text>
        )}
      </svg>

      {showPresence && (
        <span
          className={`presence-dot ${presence.cls}`}
          title={presence.label}
          aria-hidden="true"
        />
      )}
    </div>
  );
};
