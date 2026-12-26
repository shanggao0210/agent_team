import { useCallback, useEffect, useState } from 'react';
import { Boxes, CloudCog, Copy, FlaskConical, Laptop, Radar, Server, Trash2, X } from 'lucide-react';
import type { DeleteRuntimeApiResult } from '../api/client';
import { getToolLabel, RUNTIME_TYPE_LABELS, toolOptions } from '../data/seed';
import { useAppStore } from '../store/AppStore';
import type { DeviceAction, PairInvitation, PairRequest, RunnerDevice, RuntimeInstance, RuntimeType } from '../types/domain';
import { delegatedAccess, reportSharingNotice, workCenterAccess } from '../utils/workspace';
import { formatRelative, isRunnerReady } from '../utils/performance';

type PairedRuntime = RuntimeInstance & { device: RunnerDevice };

const runnerIcons = {
  local_pc: Laptop,
  devbox: CloudCog,
  hosted_simulator: FlaskConical,
  agenthive: Boxes,
  scout: Radar,
};

export function RunnerTypeBadge({ type }: { type: RuntimeType }) {
  const Icon = runnerIcons[type] ?? Server;
  return (
    <span className="runner-type" data-type={type}>
      <Icon size={16} aria-hidden="true" /> {RUNTIME_TYPE_LABELS[type] ?? type}
    </span>
  );
}

export function Heartbeat({ runtime }: { runtime: RuntimeInstance }) {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 10_000);
    return () => window.clearInterval(timer);
  }, []);
  const last = runtime.lastHeartbeatAt;
  return <span className="muted">Last heartbeat: {last
    ? <time dateTime={last} title={new Date(last).toLocaleString()}>{formatRelative(last, now)}</time>
    : 'Not received'}</span>;
}

function connected(runtime?: RuntimeInstance) {
  return !!runtime?.lastHeartbeatAt && isRunnerReady(runtime);
}

export function PairedRunnerHeader({ runtime, busyCount, busy, onRemove }: {
  runtime: PairedRuntime;
  busyCount: number;
  busy: boolean;
  onRemove: (id: string) => Promise<DeleteRuntimeApiResult>;
}) {
  const [removing, setRemoving] = useState(false);
  const [error, setError] = useState('');
  const { device } = runtime;
  const online = connected(runtime);
  const removable = device.status === 'expired' || device.status === 'revoked';
  const identity = `${runtime.name} (${RUNTIME_TYPE_LABELS[runtime.type]})`;
  const label = device.status !== 'active' ? device.status[0].toUpperCase() + device.status.slice(1)
    : !device.profile?.shareReports && !device.profile?.delegated ? 'Update required'
    : runtime.connectivity !== 'online' ? runtime.availabilityLabel : !online ? 'Not ready' : busyCount ? 'Busy' : 'Online';

  async function remove() {
    if (!window.confirm(`Remove ${identity} from Execution Environments? This cannot be undone. Run history and files on the device will be kept.`)) return;
    setRemoving(true);
    setError('');
    try {
      const result = await onRemove(runtime.id);
      if (!result.ok) setError(result.error ?? `Could not remove ${identity}.`);
    } catch (e) {
      setError(e instanceof Error ? e.message : `Could not remove ${identity}.`);
    } finally {
      setRemoving(false);
    }
  }

  return (
    <>
      <div className="row-between">
        <div className="row">
          <RunnerTypeBadge type={runtime.type} />
          <h3 className="card-title">{runtime.name}</h3>
        </div>
        <div className="row">
          <span className={`badge ${online ? 'badge-success' : 'badge-neutral'}`}>{label}</span>
          {removable && (
            <button type="button" className="btn btn-danger btn-sm" disabled={busy || removing}
              aria-label={`Remove ${identity}`} onClick={remove}>
              <Trash2 size={14} aria-hidden="true" /> {removing ? 'Removing…' : 'Remove'}
            </button>
          )}
        </div>
      </div>
      {error && <div className="banner banner-danger" role="alert">{error}</div>}
      {!removable && <Heartbeat runtime={runtime} />}
    </>
  );
}

function RunnerCommand({ command }: { command: string }) {
  const [message, setMessage] = useState('');
  async function copy() {
    try {
      await navigator.clipboard.writeText(command);
      setMessage('Copied');
    } catch {
      setMessage('Clipboard unavailable. Select and copy the command above.');
    }
  }
  return <div className="runner-command">
    <code>{command}</code>
    <div className="row">
      <button type="button" className="btn btn-sm" onClick={copy}><Copy size={13} /> Copy command</button>
      <span className="muted" role="status">{message}</span>
    </div>
  </div>;
}

const dependencyLabels = {
  dotnet: 'dotnet', node: 'Node.js', npm: 'npm', pwsh: 'PowerShell (pwsh)',
  powershell: 'Windows PowerShell', git: 'Git', gh: 'GitHub CLI (gh)', az: 'Azure CLI (az)',
};

function ProfileDependencies({ runtime }: { runtime: RuntimeInstance }) {
  const profile = runtime.device?.profile;
  if (!profile?.executionProfile || profile.delegated) return null;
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

export function PairedRunners({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { runtimes, runs, runnerApi, deleteRuntime, refreshFromBackend, runtimeTypeLabels, onboarding, openOnboardWizard, isStale } = useAppStore();
  const [review, setReview] = useState(false);
  const [trackingId, setTrackingId] = useState<string>();
  const visible = open || !!trackingId;
  const [request, setRequest] = useState<PairRequest>({
    name: '', type: 'local_pc', maxConcurrentRuns: 1, runTimeoutMinutes: 30,
  });
  const [invitation, setInvitation] = useState<PairInvitation>();
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [delegated, setDelegated] = useState(true);
  const [policy, setPolicy] = useState('work-center');
  const workCenter = delegated && policy === 'work-center';
  const shareReports = workCenter || policy === 'shared';
  const [access, setAccess] = useState('prompt');
  const [actions, setActions] = useState('none');
  const [publish, setPublish] = useState(false);
  const discover = actions === 'workspace';
  const dedicated = delegated || access === 'edit' || actions !== 'none';
  const profilePath = 'C:\\Policies\\development.json';
  const directory = discover ? 'C:\\Work' : 'C:\\Work\\Sample';
  const actionFlags = discover ? ` --checks --git${access === 'edit' && publish ? ' --publish' : ''}` :
    actions === 'checks' ? ' --checks' : actions === 'profile' ? ` "--profile=${profilePath}"` : '';
  const slots = dedicated ? 1 : request.maxConcurrentRuns;
  const modeFlags = delegated ? `--mode=delegated${workCenter ? ' --work-center' : shareReports ? ' --share-reports' : ''}` : '--mode=managed --share-reports';
  const devices = runtimes.filter((r): r is PairedRuntime => !!r.device);
  const selected = devices.find(r => r.id === (invitation?.runtimeId ?? trackingId));
  const status = selected?.device?.status;
  const ready = connected(selected);
  const step = status === 'active' ? 5 : status === 'pending' ? 4 : invitation ? 3 : review ? 2 : 1;
  const monitoring = visible && !busy && (!!invitation || !!trackingId) && !ready &&
    (!status || status === 'invited' || status === 'pending' || status === 'active');
  const apiUrl = URL.canParse(runnerApi.baseUrl) ? new URL(runnerApi.baseUrl) : null;
  const pairApi = apiUrl?.protocol === 'https:' && apiUrl.pathname === '/api' &&
    !apiUrl.username && !apiUrl.password && !apiUrl.search && !apiUrl.hash ? apiUrl.href : null;

  const changeMode = useCallback((value: boolean) => {
    setDelegated(value);
    setPolicy('work-center');
    setAccess('prompt');
    setActions('none');
    setPublish(false);
  }, []);
  const close = useCallback(() => {
    onClose();
    setReview(false);
    setTrackingId(undefined);
    setInvitation(undefined);
    changeMode(request.type === 'local_pc');
    setError('');
  }, [onClose, changeMode, request.type]);
  useEffect(() => {
    if (!visible || busy) return;
    const escape = (e: KeyboardEvent) => { if (e.key === 'Escape') close(); };
    window.addEventListener('keydown', escape);
    return () => window.removeEventListener('keydown', escape);
  }, [visible, busy, close]);

  useEffect(() => {
    if (!monitoring) return;
    let checking = false;
    const timer = window.setInterval(async () => {
      if (checking) return;
      checking = true;
      try { await refreshFromBackend(); }
      finally { checking = false; }
    }, 5000);
    return () => window.clearInterval(timer);
  }, [monitoring, refreshFromBackend]);

  const submit = async (operation?: () => Promise<void>) => {
    if (busy) return;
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
    const center = action === 'work-center';
    const upgrading = action === 'delegate' || action === 'delegate-shared' || center;
    if (upgrading && !window.confirm(`Switch ${rt.name} and every agent using it to ${center ? 'Work Center automation' : 'delegated ACP'}? ${delegatedAccess} ${center ? workCenterAccess : ''} ${reportSharingNotice(action === 'delegate-shared', true, center)} Review and save old schedules again. Reverting requires re-pairing.`)) return;
    if ((action === 'revoke' || action === 'disable') &&
        !window.confirm(`${action === 'revoke' ? 'Permanently revoke' : 'Disable'} ${rt.name}? Queued runs will fail. Active work may continue until the device detects the change.`)) return;
    void submit(async () => {
      await runnerApi.manageDevice(rt.id, action, action === 'approve' || upgrading ? rt.device?.fingerprint : undefined);
      if (upgrading) setTrackingId(rt.id);
      if (visible && action === 'revoke') close();
    });
  }

  function approval(rt: RuntimeInstance) {
    return (
      <div className="form-grid">
        <p>Compare the full fingerprint with the one printed on <strong>{rt.name} ({runtimeTypeLabels[rt.type]})</strong>. Only approve an exact match.</p>
        <p>Confirm actual permissions: {rt.device?.profile?.delegated ? `Delegated. ${delegatedAccess}` :
          toolOptions(rt).map(t => t.name).join(', ') || 'Prompt-only'} · {reportSharingNotice(!!rt.device?.profile?.shareReports, rt.device?.profile?.delegated, rt.device?.profile?.workCenter)}</p>
        {rt.device?.profile?.workCenter && <p>{workCenterAccess}</p>}
        {rt.device?.profile?.discoverRepositories
          ? <p>This pairs the workspace only. Start the runner, then trust individual checkouts here before assigning work.</p>
          : !rt.device?.profile?.delegated && rt.device?.profile?.executionProfile && <p>Review the commands printed on the device. Granted checks run automatically with the runner user’s Windows permissions.</p>}
        <ProfileDependencies runtime={rt} />
        <code style={{ overflowWrap: 'anywhere' }}>{rt.device?.fingerprint}</code>
        <div className="row">
          <button className="btn btn-primary" disabled={busy || !rt.device?.fingerprint} onClick={() => manage(rt, 'approve')}>Fingerprints match — approve</button>
          <button className="btn" disabled={busy} onClick={() => manage(rt, 'revoke')}>Reject</button>
        </div>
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
      <section className="card paired-list">
        <div className="card-header">
          <div>
            <h2 className="card-title">Paired runners</h2>
          </div>
        </div>
        {!visible && error && <div className="banner banner-danger" role="alert">{error}</div>}
        {!devices.length && <p className="muted">{isStale ? 'No paired devices at last sync.' : 'No devices paired yet.'}</p>}
        {devices.map((rt) => {
          const device = rt.device;
          const profile = device.profile;
          const active = runs.filter(r => r.runtimeId === rt.id && !r.endedAt);
          const busyCount = active.filter(r => r.dispatch?.attemptId).length;
          const online = connected(rt);
          return (
            <article className="paired-device" key={rt.id}>
              <PairedRunnerHeader runtime={rt} busyCount={busyCount} busy={busy} onRemove={deleteRuntime} />
              {profile && (
                <>
                  <p>{profile.delegated ? 'Delegated to local Copilot' : 'Managed permissions'} · {reportSharingNotice(profile.shareReports, profile.delegated, profile.workCenter)}</p>
                  {device.status === 'active' && profile.discoverRepositories && inventory(rt, busyCount > 0)}
                  <details>
                    <summary>Permissions and configuration</summary>
                    <p>{profile.platform} · Agency {profile.agencyVersion} · {(profile.executionProtocol ?? 'jsonl').toUpperCase()} · {busyCount}/{rt.maxConcurrentRuns} slots in use · {active.length - busyCount} queued · {rt.runTimeoutMinutes} min limit</p>
                    {profile.delegated ? <>
                      <p>Starting folders: <strong>{profile.workspaces.join(', ')}</strong> or temporary scratch</p>
                      <p>{delegatedAccess} {profile.workCenter ? workCenterAccess : 'All interactive requests need manual review.'}</p>
                      {profile.workCenter && <p>Enable redacted reports for existing agents in Agent Roster. You can keep individual task reports private.</p>}
                      <p>Private reports are kept locally for {profile.scratchReportDays ?? 30} days.</p>
                    </> : <>
                    <p>Workspaces: <strong>{profile.workspaces.join(', ')}</strong> · {profile.allowWrite ? 'File tools: read and edit' : profile.allowRead ? 'File tools: read' : 'No file access'}</p>
                    {profile.managedTools ? <>
                      <p>Scratch available · no repository · reports kept locally for {profile.scratchReportDays ?? 30} days</p>
                      {rt.type === 'local_pc' && <>
                        <p>Skills and MCP tools ({profile.managedTools.length}) · grant individually in Agent Roster.</p>
                        {profile.managedTools.length ? <ul style={{ overflowWrap: 'anywhere' }}>
                          {profile.managedTools.map(id => <li key={id}>{getToolLabel(id)}</li>)}
                        </ul> : <p className="field-hint">Use <code>run --capabilities=FILE</code> with a trusted local configuration to enable tools.</p>}
                      </>}
                    </> : <p>Legacy runner. Upgrade for scratch workspaces and per-agent skill and MCP permissions.</p>}
                    {profile.executionProfile && <p>Native actions: <strong>{profile.executionProfile}</strong> · {profile.actions?.join(', ')}</p>}
                    <ProfileDependencies runtime={rt} />
                    {device.status === 'active' && rt.type === 'local_pc' && rt.maxConcurrentRuns === 1 &&
                      <form className="form-grid" onSubmit={e => {
                        e.preventDefault();
                        manage(rt, new FormData(e.currentTarget).has('share') ? 'delegate-shared' : 'delegate');
                      }}>
                        <p>For classic delegation, finish queued and active work, then stop the runner before upgrading. {delegatedAccess}</p>
                        <label className="row"><input type="checkbox" name="share" /> Allow redacted workspace uploads with agent opt-in</label>
                        <button className="btn btn-sm" disabled={busy || active.length > 0 || !device.fingerprint}>Switch to delegated mode</button>
                      </form>}
                    </>}
                    {device.status === 'active' && !profile.workCenter && rt.maxConcurrentRuns === 1 &&
                      (profile.delegated || rt.type === 'local_pc') && <div className="form-grid">
                        <strong>Work Center automation</strong>
                        <p>{workCenterAccess} {reportSharingNotice(true, true, true)}</p>
                        <p>Finish all work, stop the runner and install the updated package. Confirm here, then follow the one-time device instructions.</p>
                        <button type="button" className="btn btn-sm" disabled={busy || active.length > 0 || !device.fingerprint}
                          onClick={() => manage(rt, 'work-center')}>Enable Work Center automation</button>
                      </div>}
                  </details>
                </>
              )}
              {device.status === 'invited' && <p>Waiting for pairing until {new Date(device.pairUntil).toLocaleTimeString()}. Lost your code? Revoke and start again.</p>}
              <div className="row runner-actions">
                {(device.status === 'pending' || (device.status === 'active' && !online)) && (
                  <button className="btn btn-primary" disabled={busy} onClick={() => {
                    setTrackingId(rt.id);
                    void submit();
                  }}>{device.status === 'pending' ? 'Verify device identity' : 'Reconnect runner'}</button>
                )}
                {device.status === 'active' && <button className="btn" disabled={busy} onClick={() => manage(rt, 'disable')}>Disable</button>}
                {device.status === 'disabled' && <button className="btn" disabled={busy} onClick={() => manage(rt, 'enable')}>Enable</button>}
                {['invited', 'active', 'disabled'].includes(device.status) &&
                  <button className="btn" disabled={busy} onClick={() => manage(rt, 'revoke')}>Revoke</button>}
              </div>
            </article>
          );
        })}
        <details>
          <summary>Troubleshooting and workspace changes</summary>
          <p>Check Agency sign-in, outbound HTTPS and your local runner status. Do not start another process if one is running.</p>
          <RunnerCommand command=".\\agentteam-runner.exe status" />
          <p className="field-hint">For managed runners without edits or native actions, stop and use <code>workspace add ALIAS DIRECTORY</code> or <code>workspace remove ALIAS</code>. Delegated starting folders are fixed at pairing.</p>
        </details>
      </section>
      {visible && (
        <div role="dialog" aria-modal="true" aria-labelledby="pair-title" className="modal-backdrop">
          <div className="modal-panel pairing-panel">
            <div className="card-header">
              <div>
                <p className="muted">{trackingId ? selected?.name : `Pair a Windows runner · Step ${step} of 5`}</p>
                <h2 id="pair-title" className="card-title">{['Choose device and permissions', 'Check prerequisites',
                  'Copy and run the pairing command', 'Verify device identity', 'Confirm connectivity'][step - 1]}</h2>
              </div>
              <button className="btn btn-ghost" aria-label="Close pairing" disabled={busy} onClick={close}><X size={16} /></button>
            </div>
            {error && <div role="alert" className="banner banner-danger">{error}</div>}
            {busy && <p role="status">Updating runner…</p>}
            {(trackingId && !selected) || (status && ['expired', 'disabled', 'revoked'].includes(status)) ? (
              <p role="alert">This runner is {status ?? 'unavailable'}. Close this dialog and check the paired runners list.</p>
            ) : step === 1 ? (
              <form className="form-grid" onSubmit={(e) => {
                e.preventDefault();
                setReview(true);
              }}>
                <label className="field">Device name
                  <input autoFocus required maxLength={64} className="input" value={request.name}
                    onChange={e => setRequest({ ...request, name: e.target.value })} />
                </label>
                <label className="field">Device type
                  <select className="select" value={request.type}
                    onChange={e => {
                      changeMode(e.target.value === 'local_pc');
                      setRequest({ ...request, type: e.target.value === 'devbox' ? 'devbox' : 'local_pc' });
                    }}>
                    <option value="local_pc">Local PC</option><option value="devbox">Dev Box</option>
                  </select>
                </label>
                <label className="field">Permission mode
                  <select className="select" value={delegated ? 'delegated' : 'managed'} onChange={e => changeMode(e.target.value === 'delegated')}>
                    <option value="delegated">Delegated · local Copilot account</option>
                    <option value="managed">Managed · explicit agent grants</option>
                  </select>
                </label>
                {delegated ? <>
                  <p className="field-hint">{delegatedAccess}</p>
                  <label className="field">Approval and report policy
                    <select className="select" value={policy} onChange={e => setPolicy(e.target.value)}>
                      <option value="work-center">Work Center · routine automation and redacted reports</option>
                      <option value="private">Classic · ask every time, local reports</option>
                      <option value="shared">Classic · ask every time, optional workspace uploads</option>
                    </select>
                  </label>
                  {workCenter && <p className="field-hint">{workCenterAccess} {reportSharingNotice(true, true, true)}</p>}
                </> : <>
                <label className="field">Workspace access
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
                </>}
                <details>
                  <summary>Advanced settings · {slots} concurrent · {request.runTimeoutMinutes} min timeout</summary>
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
                </details>
                <button className="btn btn-primary" disabled={!request.name.trim()}>Check prerequisites</button>
              </form>
            ) : step === 2 ? (
              <form className="form-grid" onSubmit={e => {
                e.preventDefault();
                void submit(async () => setInvitation(await runnerApi.inviteDevice({ ...request, maxConcurrentRuns: slots })));
              }}>
                <div className="desk-bubble">
                  <strong>{request.name} · {request.type === 'devbox' ? 'Dev Box' : 'Windows PC'}</strong>
                  {delegated ? <span>Delegated · {delegatedAccess}</span> : <>
                  <span>Managed access: {access === 'prompt' ? 'Prompt-only' : access === 'read' ? 'Read files' : 'Read and edit files'}</span>
                  <span>Actions: {discover ? `Git discovery and checks${access === 'edit' ? ', approved commits' : ''}${publish ? ', approved pushes and PRs' : ''}`
                    : actions === 'profile' ? 'As defined in the local profile' : actions === 'checks' ? '.NET and npm checks' : 'None'}</span>
                  </>}
                  <span>{slots} concurrent · {request.runTimeoutMinutes} min timeout · {reportSharingNotice(!delegated || shareReports, delegated, workCenter)}</span>
                  {workCenter && <span>{workCenterAccess}</span>}
                </div>
                <div className="field-hint">
                  <strong>Requirements on this {request.type === 'devbox' ? 'Dev Box' : 'PC'}</strong>
                  <p>Install Agency, sign in to Copilot and open PowerShell in the published Windows runner folder. Use your regular Windows account and allow outbound HTTPS.</p>
                  <p>Redaction is best effort. {!workCenter && 'Scratch reports stay on the device. '}Task descriptions, inputs, status, approval metadata and clarifications are always hosted.</p>
                  {!delegated && request.type === 'local_pc' && <p>Managed runs deny ambient tools. Use <code>inspect FILE</code> to review a trusted capability file before starting with <code>run --capabilities=FILE</code>.</p>}
                  {actions !== 'none' && <>
                    <p>Granted checks run automatically in the checkout. Project code can access files and services with your Windows permissions, even without an edit grant.</p>
                    {discover ? <>
                      <p>Choose the parent of your Git clones. The runner shares checkout aliases, providers, default branches and fingerprints with this control plane. Trust each checkout separately after pairing.</p>
                      <p>Install Git and project SDKs. .NET and npm targets are detected per task. No profile required. {access === 'edit' && 'Commits require approval. '}{publish && 'PRs need GitHub CLI or Azure CLI with the azure-devops extension.'}</p>
                    </> : actions === 'checks'
                      ? <p>Install the project SDKs and dependencies. The runner looks for .NET in the root or backend and npm scripts in the root or web. No profile file needed.</p>
                      : <p>For a repository group, use the parent of the listed checkouts. Git actions need Git for Windows. PRs need GitHub CLI or Azure CLI with the azure-devops extension, depending on the provider. Only pair to a control plane approved for every listed repo.</p>}
                    <p>Preview the commands and check installed tools locally. Replace the example paths:</p>
                    <RunnerCommand command={`.\\agentteam-runner.exe check "${directory}"${discover ? actionFlags : actions === 'profile' ? ` "${profilePath}"` : ''}`} />
                  </>}
                </div>
                {!pairApi && <p role="alert">Set the hosted HTTPS API URL ending in /api in Settings before pairing.</p>}
                <label className="row"><input type="checkbox" required /> I checked the prerequisites and reviewed access and report sharing.</label>
                <div className="row-between">
                  <button className="btn" type="button" disabled={busy} onClick={() => setReview(false)}>Back</button>
                  <button className="btn btn-primary" disabled={busy || !pairApi}>Create one-time code</button>
                </div>
              </form>
            ) : selected && status === 'pending' ? approval(selected) :
              selected && status === 'active' ? (
                <div className="form-grid">
                  <strong>{selected.name} · {ready ? 'Connected' : 'Waiting for a healthy heartbeat'}</strong>
                  <Heartbeat runtime={selected} />
                  {!ready && <>
                    <p>On this device, check that Agency is signed in and the workspace is available. If the runner is stopped, start it from the published folder:</p>
                    {selected.device.profile?.delegated ? <>
                      {!selected.lastHeartbeatAt && (selected.type === 'local_pc' || selected.device.profile.workCenter) && <>
                        <p>Only when upgrading an existing registration, run this once first. Skip for new pairings:</p>
                        <RunnerCommand command={`.\\agentteam-runner.exe delegate${selected.device.profile.workCenter ? ' --work-center' : selected.device.profile.shareReports ? ' --share-reports' : ''}`} />
                      </>}
                      <p>Start delegated ACP:</p>
                      <RunnerCommand command={'.\\agentteam-runner.exe run'} />
                    </> : <>
                    <RunnerCommand command={selected.type === 'local_pc' ? '.\\agentteam-runner.exe run --restricted' : '.\\agentteam-runner.exe run'} />
                    <p className="field-hint">V2.2 uses ACP by default. Add <code>--protocol=jsonl</code> at startup for compatibility.</p>
                    {selected.type === 'local_pc' && <p className="field-hint">Restricted mode disables all skills and MCPs. On V2 use <code>run --capabilities=FILE</code> instead to advertise reviewed tools.</p>}
                    {!selected.device?.profile?.shareReports && <p role="alert">{reportSharingNotice(false)}</p>}
                    </>}
                  </>}
                  {selected.device?.profile?.discoverRepositories && <p>Review and trust individual checkouts in Paired runners before assigning repository work. Scratch tasks need no checkout.</p>}
                  <button className="btn btn-primary" disabled={!ready || busy} onClick={() => {
                    close();
                    if (onboarding === 'setup') openOnboardWizard();
                  }}>{onboarding === 'setup' ? 'Finish and resume onboarding' : 'Finish'}</button>
                </div>
              ) : invitation && (
              <div className="form-grid">
                <p>On {request.name}, open PowerShell in the published runner folder. Check the API address and replace the example with a trusted directory.</p>
                <RunnerCommand command={`.\\agentteam-runner.exe pair ${pairApi} ${request.type} ${discover ? 'engineering' : 'sample'} "${directory}" ${modeFlags} --slots=${slots} --timeout=${request.runTimeoutMinutes}${access !== 'prompt' ? ' --read' : ''}${access === 'edit' ? ' --write' : ''}${actionFlags}`} />
                {discover && <p>Use a parent directory, not a single clone. After device approval start the runner, then review and trust individual checkouts.</p>}
                <p>{delegated ? delegatedAccess : 'The pairing command sets workspace permissions. Scratch reports stay local.'} {workCenter && workCenterAccess} {reportSharingNotice(!delegated || shareReports, delegated, workCenter)}</p>
                {actions === 'checks' && <p>Review the detected native commands before entering the code. Grant checks to agents only for trusted repositories.</p>}
                {actions === 'profile' && <p>Replace the example profile with a trusted local JSON file. Review the commands before entering the code. Scripts, publishing and deployment require approval in Work Center.</p>}
                <p>Enter this code only at the hidden prompt, never in the command. It expires at {new Date(invitation.expiresAt).toLocaleTimeString()}.</p>
                <code style={{ overflowWrap: 'anywhere' }}>{invitation.code}</code>
              </div>
            )}
            {monitoring && <div className="row-between">
              <span className="muted">Checking automatically every 5 seconds</span>
              <button className="btn btn-sm" onClick={() => void submit()}>Refresh status</button>
            </div>}
          </div>
        </div>
      )}
    </>
  );
}
