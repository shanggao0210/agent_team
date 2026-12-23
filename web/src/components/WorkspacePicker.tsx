import type { RuntimeInstance, ScheduleRecord } from '../types/domain';
import { reportSharingNotice } from '../utils/workspace';

export function WorkspacePicker({ runtime, schedule }: { runtime?: RuntimeInstance; schedule?: ScheduleRecord }) {
  if (!runtime?.device) return null;
  const initial = runtime.id === schedule?.runtimeId ? schedule : undefined;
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
        Real Agency Copilot execution. {profile && reportSharingNotice(profile.shareReports)}
        {runtime.connectivity !== 'online' && ' The runner is unavailable. Work queues for up to 24 hours.'}
      </span>
    </label>
  );
}
