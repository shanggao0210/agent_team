export const SCRATCH = '@scratch';

export function isPrivateReport(task?: { workspace?: string; delegatedReport?: 'local' | 'shared' }, localReportOnly?: boolean) {
  return !!localReportOnly || task?.delegatedReport === 'local' || (task?.workspace === SCRATCH && task.delegatedReport !== 'shared');
}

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

export const delegatedAccess = 'All agents on this runner inherit local Copilot tools, Skills, integrations and account permissions. Starting folders are not sandboxes.';
export const workCenterAccess = 'Verified routine reads and new scratch notes proceed automatically. Work Center receives redacted previews for other permission requests. Commands, external changes and unknown tools require review when Copilot asks.';

export function reportSharingNotice(enabled: boolean, delegated = false, workCenter = false) {
  if (workCenter) return 'Work Center can store full redacted reports for scratch and registered folders with agent consent. Redaction is best effort.';
  if (delegated) return enabled
    ? 'Reports stay local unless the agent opts in to redacted workspace uploads. Scratch is always local.'
    : 'All reports stay on the runner.';
  return enabled
    ? 'Workspace reports are shared in Work Center.'
    : 'Report sharing is required. Update and restart the runner without re-pairing.';
}
