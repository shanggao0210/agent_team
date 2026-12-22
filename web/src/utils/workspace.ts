export function readWorkspace(form: HTMLFormElement) {
  const data = new FormData(form);
  return {
    workspace: data.get('workspace')?.toString(),
    repositories: data.has('repositories') ? data.getAll('repositories').map(String) : undefined,
  };
}

export function workspaceLabel(item: { workspace?: string; repositories?: string[] }) {
  return item.repositories?.length ? `${item.workspace} (${item.repositories.join(', ')})` : item.workspace;
}
