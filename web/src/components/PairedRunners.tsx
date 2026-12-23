import { useEffect, useState } from 'react';
import { Plus, X } from 'lucide-react';
import { toolOptions } from '../data/seed';
import { useAppStore } from '../store/AppStore';
import type { DeviceAction, PairInvitation, PairRequest, RuntimeInstance } from '../types/domain';
import { reportSharingNotice } from '../utils/workspace';

const dependencyLabels = {
  dotnet: 'dotnet', node: 'Node.js', npm: 'npm', pwsh: 'PowerShell (pwsh)',
  powershell: 'Windows PowerShell', git: 'Git', gh: 'GitHub CLI (gh)', az: 'Azure CLI (az)',
};

function ProfileDependencies({ runtime }: { runtime: RuntimeInstance }) {
  const profile = runtime.device?.profile;
  if (!profile?.executionProfile) return null;
  if (!profile.dependencies?.length || profile.dependencies.some(d => !Object.hasOwn(dependencyLabels, d.name))) {
    return <p className="muted">Update the runner and pair again to confirm native tools and permissions.</p>;
  }
  return (
    <>
    {!profile.discoverRepositories && profile.repositories && (
      <details>
        <summary>{profile.repositories.length} approved checkout paths · review per-repository actions</summary>
        {profile.repositories.map(repo => (
          <p className="field-hint" key={repo.alias}>
            <strong>{repo.alias}</strong> · {repo.provider === 'github' ? 'GitHub' : 'Azure DevOps'} · {repo.actions.join(', ')}
          </p>
        ))}
      </details>
    )}
    <div className="row" aria-label="Last dependency check">
      {profile.dependencies.map(({ name, status }) => (
        <span className={`badge ${status === 'found' ? 'badge-success' : 'badge-warning'}`} key={name}>
          {dependencyLabels[name]}: {status === 'found' ? 'installed' : 'missing from PATH'}
        </span>
      ))}
    </div>
    </>
  );
}

export function PairedRunners() {
  const { runtimes, runs, runnerApi, refreshFromBackend, runtimeTypeLabels } = useAppStore();
  const [open, setOpen] = useState(false);
  const [request, setRequest] = useState<PairRequest>({
    name: '', type: 'local_pc', maxConcurrentRuns: 1, runTimeoutMinutes: 30,
  });
  const [invitation, setInvitation] = useState<PairInvitation>();
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [access, setAccess] = useState('prompt');
  const [actions, setActions] = useState('none');
  const [publish, setPublish] = useState(false);
  const discover = actions === 'workspace';
  const dedicated = access === 'edit' || actions !== 'none';
  const profilePath = 'C:\\Policies\\development.json';
  const directory = discover ? 'C:\\Work' : 'C:\\Work\\Sample';
  const actionFlags = discover ? ` --checks --git${access === 'edit' && publish ? ' --publish' : ''}` :
    actions === 'checks' ? ' --checks' : actions === 'profile' ? ` "--profile=${profilePath}"` : '';
  const slots = dedicated ? 1 : request.maxConcurrentRuns;
  const devices = runtimes.filter((r) => r.device);
  const selected = devices.find((r) => r.id === invitation?.runtimeId);

  const close = () => {
    setOpen(false);
    setInvitation(undefined);
    setAccess('prompt');
    setActions('none');
    setPublish(false);
    setError('');
  };
  useEffect(() => {
    if (!open || busy) return;
    const escape = (e: KeyboardEvent) => { if (e.key === 'Escape') close(); };
    window.addEventListener('keydown', escape);
    return () => window.removeEventListener('keydown', escape);
  }, [open, busy]);

  const submit = async (operation?: () => Promise<void>) => {
    setBusy(true);
    setError('');
    try {
      await operation?.();
      await refreshFromBackend();
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Runner operation failed.');
    } finally {
      setBusy(false);
    }
  };

  function manage(rt: RuntimeInstance, action: DeviceAction) {
    if ((action === 'revoke' || action === 'disable') &&
        !window.confirm(`${action === 'revoke' ? 'Permanently revoke' : 'Disable'} ${rt.name}? Queued runs will fail. Active work may continue until the device detects the change.`)) return;
    void submit(async () => {
      await runnerApi.manageDevice(rt.id, action, action === 'approve' ? rt.device?.fingerprint : undefined);
      if (open) close();
    });
  }

  function approval(rt: RuntimeInstance) {
    return (
      <div className="form-grid">
        <p>Compare the full fingerprint with the one printed on the device. Only approve an exact match.</p>
        <p>Confirm actual permissions: {toolOptions(rt).map(t => t.name).join(', ') || 'Prompt-only'} · {reportSharingNotice(!!rt.device?.profile?.shareReports)}</p>
        {rt.device?.profile?.discoverRepositories
          ? <p>This pairs the workspace only. Start the runner, then trust individual checkouts here before assigning work.</p>
          : rt.device?.profile?.executionProfile && <p>Review the commands printed on the device. Granted checks run automatically with the runner user’s Windows permissions.</p>}
        <ProfileDependencies runtime={rt} />
        <code style={{ overflowWrap: 'anywhere' }}>{rt.device?.fingerprint}</code>
        <div className="row">
          <button className="btn btn-primary" disabled={busy} onClick={() => manage(rt, 'approve')}>Fingerprints match — approve</button>
          <button className="btn" disabled={busy} onClick={() => manage(rt, 'revoke')}>Reject</button>
        </div>
        <p className="field-hint">After approval, start <code>.\agentteam-runner.exe run</code> on the device.</p>
      </div>
    );
  }

  function inventory(rt: RuntimeInstance, running: boolean) {
    const device = rt.device;
    const repos = device?.profile?.repositories ?? [];
    const trusted = device?.trustedRepositories ?? [];
    if (!repos.length) return <p className="field-hint">No checkouts discovered yet. Start the runner and check its console for skipped folders.</p>;
    return (
      <details>
        <summary>{repos.length} discovered · {trusted.length} trusted · {repos.length - trusted.length} pending review</summary>
        <p className="field-hint">Compare each fingerprint with the local runner status. Trust allows granted checks to execute project code as the Windows user. Removing trust blocks future assignments and scheduled runs.</p>
        {repos.map(repo => {
          const identity = repo.identity;
          const approved = !!identity && trusted.includes(identity);
          return (
            <div key={identity ?? repo.alias} className="card" style={{ marginTop: 8, overflowWrap: 'anywhere' }}>
              <div className="row-between">
                <strong>{repo.alias}</strong>
                <span className={`badge ${approved ? 'badge-success' : 'badge-warning'}`}>{approved ? 'Trusted' : 'Not trusted'}</span>
              </div>
              <p>{repo.provider === 'github' ? 'GitHub' : 'Azure DevOps'} · {repo.baseBranch ? `Base: ${repo.baseBranch}` : 'Unknown base · PR disabled'}{repo.hasOverride && ' · Local override'}</p>
              <p className="field-hint">{repo.actions.join(', ')}</p>
              <p><code>{identity}</code></p>
              <button className="btn btn-sm" disabled={busy || !identity || (approved && running)} onClick={() => {
                if (!identity || !window.confirm(approved ? `Remove trust for ${repo.alias}?` :
                  `Trust ${repo.alias} on ${rt.name}? Verify the fingerprint and local checkout first. Project code can execute with your Windows permissions.`)) return;
                void submit(() => runnerApi.reviewRepository(rt.id, repo.alias, identity, !approved));
              }}>{approved ? 'Remove trust' : 'Trust checkout'}</button>
            </div>
          );
        })}
      </details>
    );
  }

  return (
    <>
      <section className="card">
        <div className="card-header">
          <div>
            <h2 className="card-title">Paired runners</h2>
            <p className="card-subtitle">Run Agency Copilot on a Windows PC or Dev Box using outbound HTTPS.</p>
          </div>
          <button className="btn btn-primary" onClick={() => { setOpen(true); setError(''); }}>
            <Plus size={16} /> Pair runner
          </button>
        </div>
        {!open && error && <div className="banner banner-danger" role="alert">{error}</div>}
        {!devices.length && <p>No devices paired. Use only a control plane approved for your workspaces.</p>}
        {devices.map((rt) => {
          const device = rt.device!;
          const profile = device.profile;
          const active = runs.filter(r => r.runtimeId === rt.id && !r.endedAt);
          const busyCount = active.filter(r => r.dispatch?.attemptId).length;
          const status = device.status !== 'active' ? device.status : !profile?.shareReports ? 'Update required' :
            rt.connectivity === 'online' ? (busyCount ? 'Busy' : 'Online') : rt.availabilityLabel;
          return (
            <article className="card" key={rt.id} style={{ marginTop: 12 }}>
              <div className="row-between">
                <h3 className="card-title">{rt.name} · {runtimeTypeLabels[rt.type]}</h3>
                <span className={`badge ${device.status === 'active' && profile?.shareReports && rt.connectivity === 'online' ? 'badge-success' : 'badge-neutral'}`}>{status}</span>
              </div>
              {profile && (
                <>
                  <p>{profile.platform} · Agency {profile.agencyVersion} · {busyCount}/{rt.maxConcurrentRuns} slots in use · {active.length - busyCount} queued · {rt.runTimeoutMinutes} min limit</p>
                  <p>Workspaces: <strong>{profile.workspaces.join(', ')}</strong> · {profile.allowWrite ? 'File tools: read and edit' : profile.allowRead ? 'File tools: read' : 'Prompt-only'}</p>
                  {device.status === 'active' && <p className={profile.shareReports ? 'field-hint' : 'banner banner-warning'}>{reportSharingNotice(profile.shareReports)}</p>}
                  {profile.executionProfile && <p>Native actions: <strong>{profile.executionProfile}</strong> · {profile.actions?.join(', ')}</p>}
                  <ProfileDependencies runtime={rt} />
                  {device.status === 'active' && profile.discoverRepositories && inventory(rt, busyCount > 0)}
                  <p className="muted">Last heartbeat: {rt.lastHeartbeatAt ? new Date(rt.lastHeartbeatAt).toLocaleString() : 'Not received'}</p>
                </>
              )}
              {device.status === 'invited' && <p>Waiting for pairing until {new Date(device.pairUntil).toLocaleTimeString()}. Lost your code? Revoke and start again.</p>}
              {device.status === 'active' && !rt.lastHeartbeatAt && <p>Start <code>.\agentteam-runner.exe run</code> on this device.</p>}
              {device.status === 'pending' && !open && approval(rt)}
              <div className="row">
                {device.status === 'active' && <button className="btn" disabled={busy} onClick={() => manage(rt, 'disable')}>Disable</button>}
                {device.status === 'disabled' && <button className="btn" disabled={busy} onClick={() => manage(rt, 'enable')}>Enable</button>}
                {['invited', 'active', 'disabled'].includes(device.status) &&
                  <button className="btn" disabled={busy} onClick={() => manage(rt, 'revoke')}>Revoke</button>}
              </div>
            </article>
          );
        })}
        <p className="field-hint">        Without edits or native actions, stop and use <code>workspace add ALIAS DIRECTORY</code> or <code>workspace remove ALIAS</code>. Discovery scans one workspace automatically. Re-pair to change permissions.</p>
      </section>
      {open && (
        <div role="dialog" aria-modal="true" aria-labelledby="pair-title" className="modal-backdrop">
          <div className="modal-panel">
            <div className="card-header">
              <h2 id="pair-title" className="card-title">Pair a Windows runner</h2>
              <button className="btn btn-ghost" aria-label="Close pairing" disabled={busy} onClick={close}><X size={16} /></button>
            </div>
            {error && <div role="alert" className="banner banner-danger">{error}</div>}
            {!invitation ? (
              <form className="form-grid" onSubmit={(e) => {
                e.preventDefault();
                void submit(async () => setInvitation(await runnerApi.inviteDevice({ ...request, maxConcurrentRuns: slots })));
              }}>
                <label className="field">Device name
                  <input autoFocus required maxLength={64} className="input" value={request.name}
                    onChange={e => setRequest({ ...request, name: e.target.value })} />
                </label>
                <label className="field">Runtime type
                  <select className="select" value={request.type}
                    onChange={e => setRequest({ ...request, type: e.target.value === 'devbox' ? 'devbox' : 'local_pc' })}>
                    <option value="local_pc">Local PC</option><option value="devbox">Dev Box</option>
                  </select>
                </label>
                <label className="field">Workspace access in local command
                  <select className="select" value={access} onChange={e => {
                    setAccess(e.target.value);
                    setPublish(false);
                    if (e.target.value === 'prompt') setActions('none');
                  }}>
                    <option value="prompt">Prompt-only</option>
                    <option value="read">Read files</option>
                    <option value="edit">Read and edit text files</option>
                  </select>
                </label>
                {access !== 'prompt' && <label className="field">Native development actions
                  <select className="select" value={actions} onChange={e => { setActions(e.target.value); setPublish(false); }}>
                    <option value="none">None</option>
                    <option value="workspace">Discover Git checkouts and native checks</option>
                    <option value="checks">Detect .NET and npm checks</option>
                    <option value="profile">Local profile for checks, scripts or releases</option>
                  </select>
                </label>}
                {discover && access === 'edit' && <label className="row">
                  <input type="checkbox" checked={publish} onChange={e => setPublish(e.target.checked)} />
                  Allow approved branch pushes and pull requests
                </label>}
                {dedicated && <p className="field-hint">Use one trusted workspace and one slot. Keep the runner and any local configuration outside it. Grant tools separately per agent.</p>}
                <div className="field-hint">
                  <strong>Requirements on this {request.type === 'devbox' ? 'Dev Box' : 'PC'}</strong>
                  <p>Install Agency and sign in to Copilot on this device.</p>
                  <p>Report sharing is required. Every completed run uploads a redacted Markdown report to Work Center. Redaction is best effort. Only use workspaces approved for sharing.</p>
                  {actions !== 'none' && <>
                    <p>Granted checks run automatically in the checkout. Project code can access files and services with your Windows permissions, even without an edit grant.</p>
                    {discover ? <>
                      <p>Choose the parent of your Git clones. The runner shares checkout aliases, providers, default branches and fingerprints with this control plane. Trust each checkout separately after pairing.</p>
                      <p>Install Git and project SDKs. .NET and npm targets are detected per task. No profile required. {access === 'edit' && 'Commits require approval. '}{publish && 'PRs need GitHub CLI or Azure CLI with the azure-devops extension.'}</p>
                    </> : actions === 'checks'
                      ? <p>Install the project SDKs and dependencies. The runner looks for .NET in the root or backend and npm scripts in the root or web. No profile file needed.</p>
                      : <p>For a repository group, use the parent of the listed checkouts. Git actions need Git for Windows. PRs need GitHub CLI or Azure CLI with the azure-devops extension, depending on the provider. Only pair to a control plane approved for every listed repo.</p>}
                    <p>Preview the commands and check installed tools locally. Replace the example paths:</p>
                    <code style={{ overflowWrap: 'anywhere' }}>{`.\\agentteam-runner.exe check "${directory}"${discover ? actionFlags : actions === 'profile' ? ` "${profilePath}"` : ''}`}</code>
                  </>}
                </div>
                <div className="grid-two">
                  <label className="field">Concurrent runs
                    <input required className="input" type="number" min={1} max={4} disabled={dedicated} value={slots}
                      onChange={e => setRequest({ ...request, maxConcurrentRuns: Number(e.target.value) })} />
                  </label>
                  <label className="field">Timeout (minutes)
                    <input required className="input" type="number" min={1} max={120} value={request.runTimeoutMinutes}
                      onChange={e => setRequest({ ...request, runTimeoutMinutes: Number(e.target.value) })} />
                  </label>
                </div>
                <button className="btn btn-primary" disabled={busy || !request.name.trim()}>Create one-time code</button>
              </form>
            ) : selected?.device?.status === 'pending' ? approval(selected) :
              selected?.device && selected.device.status !== 'invited' ? <p>Invitation status: {selected.device.status}</p> : (
              <div className="form-grid">
                <p>On {request.name}, open PowerShell in the published runner folder. Check the API address and replace the example with a trusted directory.</p>
                <code style={{ overflowWrap: 'anywhere' }}>{`.\\agentteam-runner.exe pair ${runnerApi.baseUrl} ${request.type} ${discover ? 'engineering' : 'sample'} "${directory}" --share-reports --slots=${slots} --timeout=${request.runTimeoutMinutes}${access !== 'prompt' ? ' --read' : ''}${access === 'edit' ? ' --write' : ''}${actionFlags}`}</code>
                {discover && <p>Use a parent directory, not a single clone. After device approval start the runner, then review and trust individual checkouts.</p>}
                <p>The local command sets the maximum permissions. Final reports are always shared in Work Center → History → Artifacts.</p>
                {actions === 'checks' && <p>Review the detected native commands before entering the code. Grant checks to agents only for trusted repositories.</p>}
                {actions === 'profile' && <p>Replace the example profile with a trusted local JSON file. Review the commands before entering the code. Scripts, publishing and deployment require approval in Work Center.</p>}
                <p>Enter this code at the hidden prompt. It expires at {new Date(invitation.expiresAt).toLocaleTimeString()}.</p>
                <code style={{ overflowWrap: 'anywhere' }}>{invitation.code}</code>
                <button className="btn" disabled={busy} onClick={() => void submit()}>Check pairing status</button>
              </div>
            )}
          </div>
        </div>
      )}
    </>
  );
}
