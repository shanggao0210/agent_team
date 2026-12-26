import { useState } from 'react';
import type { RuntimeInstance, ScheduleRecord } from '../types/domain';
import { reportSharingNotice, SCRATCH, workCenterAccess } from '../utils/workspace';
import { isManagedTool } from '../data/seed';

export function WorkspacePicker({ runtime, schedule, grants }: {
  runtime?: RuntimeInstance; schedule?: ScheduleRecord; grants: string[];
}) {
  if (!runtime?.device?.profile) return null;
  const initial = runtime.id === schedule?.runtimeId ? schedule : undefined;
  const profile = runtime.device.profile;
  const scratch = !!profile.delegated || (!!profile.managedTools && grants.every(isManagedTool));
  if (!scratch && initial?.workspace !== SCRATCH) return <RegisteredWorkspace runtime={runtime} initial={initial} />;
  return <SessionPicker key={`${runtime.id}:${initial?.id ?? ''}:${profile.executionProfile}`} runtime={runtime} initial={initial}
    scratch={scratch} share={!profile.delegated || (profile.shareReports && grants.includes('share_report'))} />;
}

interface WorkspaceProps { runtime: RuntimeInstance; initial?: ScheduleRecord }

function SessionPicker({ runtime, initial, scratch, share }: WorkspaceProps & { scratch: boolean; share: boolean }) {
  const [local, setLocal] = useState(!initial || initial.workspace === SCRATCH);
  const [privateReport, setPrivateReport] = useState(initial?.delegatedReport === 'local');
  const profile = runtime.device?.profile;
  const center = profile?.workCenter;
  const policy = share && (center ? !privateReport : !local) ? 'shared' : 'local';
  return <>
    {profile?.delegated && <>
      <input type="hidden" name="delegatedReport" value={policy} />
      <span className="field-hint">Delegated to local Copilot. The starting folder does not limit account access. {center && workCenterAccess}</span>
      {center && share && <label className="row">
        <input type="checkbox" checked={!privateReport} onChange={e => setPrivateReport(!e.target.checked)} />
        Store the full redacted report in Work Center
      </label>}
      <span className="field-hint">Task inputs, status, approval metadata and clarifications are hosted. {policy === 'shared'
        ? 'Work Center receives a redacted report. Redaction is best effort.' : 'The report stays on the device.'}
        {center && !share && ' Enable report sharing in Agent Roster to see results here.'}</span>
      {initial && (initial.delegatedReport !== policy || (center && initial.repositoryBinding !== profile.executionProfile)) && <label className="row">
        <input type="checkbox" required key={policy} /> I reviewed the changed permission mode or report policy for this schedule.
      </label>}
    </>}
    <label className="field">
      Execution workspace
      <select className="select" value={local ? SCRATCH : 'registered'} onChange={e => setLocal(e.target.value === SCRATCH)}>
        <option value={SCRATCH} disabled={!scratch}>Scratch · no repository{!center && ' · local report'}</option>
        <option value="registered">Registered workspace{!center && (share ? ' · shared report' : ' · local report')}</option>
      </select>
    </label>
    {local ? <>
      <input type="hidden" name="workspace" value={SCRATCH} />
      {!scratch && <span role="alert">Scratch requires a V2 runner and no native tool grants. Review this schedule before changing report sharing.</span>}
      <span className="field-hint">
        A temporary folder on {runtime.name} is removed after the task.
        {policy === 'local' && ` Reports stay on the device for ${profile?.scratchReportDays ?? 30} days.`}
        The objective, inputs, status, approval metadata and clarifications are still hosted. Copilot and selected tools process task data.
        {runtime.connectivity !== 'online' && ' The runner is unavailable. Work queues for up to 24 hours.'}
      </span>
    </> : <RegisteredWorkspace runtime={runtime} initial={initial?.workspace === SCRATCH ? undefined : initial} />}
  </>;
}

function RegisteredWorkspace({ runtime, initial }: WorkspaceProps) {
  if (!runtime.device) return null;
  const { profile, trustedRepositories } = runtime.device;
  if (profile?.repositories) {
    const repositories = profile.repositories.filter(repo =>
      !profile.discoverRepositories || (repo.identity && trustedRepositories?.includes(repo.identity)));
    const missing = initial?.repositories?.filter(alias => !repositories.some(repo => repo.alias === alias));
    return (
      <label className="field">
        Repositories on {runtime.name} · {profile.workspaces[0]}
        <input type="hidden" name="workspace" value={profile.workspaces[0]} />
        {missing?.length ? <span role="alert">No longer trusted or available: {missing.join(', ')}. Select repositories again.</span> : null}
        <select key={`${runtime.id}:${missing?.join(',')}`} className="select" name="repositories" multiple required size={Math.max(1, Math.min(8, repositories.length))}
          style={{ height: 'auto' }} defaultValue={missing?.length ? [] : initial?.repositories ?? []}>
          {!repositories.length && <option disabled>No trusted checkouts</option>}
          {repositories.map(repo => (
            <option key={repo.identity ?? repo.alias} value={repo.alias}>
              {repo.alias} · {repo.provider === 'github' ? 'GitHub' : 'Azure DevOps'}
              {profile.discoverRepositories && ` · ${repo.baseBranch ?? 'PR unavailable'}`}
            </option>
          ))}
        </select>
        <span className="field-hint">
          {!repositories.length && 'Start the runner and trust a checkout in Execution Environments. '}
          Hold Ctrl or Shift to select multiple repositories for one task. Select only repositories allowed to share context.
          {profile.discoverRepositories && ' Mention the intended project in the task if the repository has several build targets. '}
          Checks apply per checkout. Commits, pushes and PRs need separate approvals.
          {' '}{reportSharingNotice(profile.shareReports)}
          {runtime.connectivity !== 'online' && ' The runner is unavailable. Work queues for up to 24 hours.'}
        </span>
      </label>
    );
  }
  const missingWorkspace = initial?.workspace && !profile?.workspaces.includes(initial.workspace);
  return (
    <label className="field">
      Workspace on {runtime.name}
      {missingWorkspace && <span role="alert">The saved workspace is no longer available. Choose a workspace.</span>}
      <select key={`${runtime.id}:${missingWorkspace}`} className="select" name="workspace" required
        defaultValue={missingWorkspace ? '' : initial?.workspace ?? ''}>
        <option value="" disabled>Choose a workspace</option>
        {profile?.workspaces.map(alias => <option key={alias} value={alias}>{alias}</option>)}
      </select>
      <span className="field-hint">
        Real Agency Copilot execution. {profile && !profile.delegated && reportSharingNotice(profile.shareReports)}
        {runtime.connectivity !== 'online' && ' The runner is unavailable. Work queues for up to 24 hours.'}
      </span>
    </label>
  );
}
