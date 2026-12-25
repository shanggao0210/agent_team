export const SCRATCH = '@scratch';

export function readWorkspace(form: HTMLFormElement) {
  const data = new FormData(form);
  const policy = data.get('delegatedReport');
  const delegatedReport: 'local' | 'shared' | undefined = policy === 'local' || policy === 'shared' ? policy : undefined;
  return {
    workspace: data.get('workspace')?.toString(),
    delegatedReport,
    repositories: data.has('repositories') ? data.getAll('repositories').map(String) : undefined,
  };
}

export function workspaceLabel(item: { workspace?: string; repositories?: string[]; delegatedReport?: 'local' | 'shared' }) {
  if (item.delegatedReport) return `${item.workspace === SCRATCH ? 'Scratch' : item.workspace} · Delegated · ${item.delegatedReport === 'local' ? 'local report only' : 'shared report'}`;
  if (item.workspace === SCRATCH) return 'Scratch · local report only';
  return item.repositories?.length ? `${item.workspace} (${item.repositories.join(', ')})` : item.workspace;
}

export const delegatedAccess = 'All agents on this runner inherit local Copilot tools, Skills, integrations and account permissions. Starting folders are not sandboxes. Interactive permission requests go to Work Center.';

export function reportSharingNotice(enabled: boolean, delegated = false) {
  if (delegated) return enabled
    ? 'Reports stay local unless the agent opts in to redacted workspace uploads. Scratch is always local.'
    : 'All reports stay on the runner.';
  return enabled
    ? 'Workspace reports are shared in Work Center.'
    : 'Report sharing is required. Update and restart the runner without re-pairing.';
}
