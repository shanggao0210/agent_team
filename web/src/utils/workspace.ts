export const SCRATCH = '@scratch';

export function readWorkspace(form: HTMLFormElement) {
  const data = new FormData(form);
  return {
    workspace: data.get('workspace')?.toString(),
    repositories: data.has('repositories') ? data.getAll('repositories').map(String) : undefined,
  };
}

export function workspaceLabel(item: { workspace?: string; repositories?: string[] }) {
  if (item.workspace === SCRATCH) return 'Scratch · local report only';
  return item.repositories?.length ? `${item.workspace} (${item.repositories.join(', ')})` : item.workspace;
}

export function reportSharingNotice(enabled: boolean) {
  return enabled
    ? 'Workspace reports are shared in Work Center.'
    : 'Report sharing is required. Update and restart the runner without re-pairing.';
}
