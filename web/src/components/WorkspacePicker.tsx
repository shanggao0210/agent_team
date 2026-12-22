import type { RuntimeInstance } from '../types/domain';

export function WorkspacePicker({ runtime }: { runtime?: RuntimeInstance }) {
  if (!runtime?.device) return null;
  const { profile, trustedRepositories } = runtime.device;
  if (profile?.repositories) {
    const repositories = profile.repositories.filter(repo =>
      !profile.discoverRepositories || (repo.identity && trustedRepositories?.includes(repo.identity)));
    return (
      <label className="field">
        Repositories on {runtime.name} · {profile.workspaces[0]}
        <input type="hidden" name="workspace" value={profile.workspaces[0]} />
        <select key={runtime.id} className="select" name="repositories" multiple required size={Math.max(1, Math.min(8, repositories.length))}
          style={{ height: 'auto' }} defaultValue={[]}>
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
          {profile.shareReports ? ' Final reports are shared.' : ' Reports stay on the device.'}
          {runtime.connectivity !== 'online' && ' The runner is unavailable. Work queues for up to 24 hours.'}
        </span>
      </label>
    );
  }
  return (
    <label className="field">
      Workspace on {runtime.name}
      <select key={runtime.id} className="select" name="workspace" required defaultValue="">
        <option value="" disabled>Choose a workspace</option>
        {profile?.workspaces.map(alias => <option key={alias} value={alias}>{alias}</option>)}
      </select>
      <span className="field-hint">
        Real Agency Copilot execution. {profile?.shareReports ? 'Final reports are shared.' : 'Reports stay on the device.'}
        {runtime.connectivity !== 'online' && ' The runner is unavailable. Work queues for up to 24 hours.'}
      </span>
    </label>
  );
}
