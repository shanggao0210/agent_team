import React, { useEffect, useState } from 'react';
import {
  CheckCircle2,
  Sparkles,
  UserPlus,
  Wrench,
  X,
} from 'lucide-react';
import {
  ACCENT_COLORS,
  AGENT_TEMPLATES,
  toolOptions,
  missingPrerequisite,
  toggleTool,
  AVATAR_STYLE_OPTIONS,
  generateAgentDraftFromPrompt,
  getInitials,
  getToolLabel,
} from '../data/seed';
import { useAppStore } from '../store/AppStore';
import type { TestAgentResult } from '../store/AppStore';
import type { AvatarStyle } from '../types/domain';
import { reportSharingNotice } from '../utils/workspace';
import { DelegatedPermissions } from './DelegatedPermissions';
import { getAgentStatus, isRunnerReady } from '../utils/performance';
import { AgentAvatar } from './AgentAvatar';
import { ConnectivityBadge, LifecycleBadge } from './StatusBadge';

type WizardStep = 1 | 2 | 3 | 4;

interface OnboardAgentWizardModalProps {
  onClose: () => void;
  onCreated?: (agentName: string, lifecycle: 'draft' | 'active') => void;
}

export const OnboardAgentWizardModal: React.FC<OnboardAgentWizardModalProps> = ({
  onClose,
  onCreated,
}) => {
  const { runtimes, appMode, isHostedBackend, runtimeTypeLabels, createAgent, testAgentConfig,
    onboarding, setupOnboardingRunner } = useAppStore();
  const runners = runtimes.filter((r) => r.isMvpSupported);
  const defaultRunner = runners.find(r => r.type === 'hosted_simulator' && isRunnerReady(r))
    ?? runners.find(isRunnerReady) ?? runners[0];
  const demo = appMode === 'simulate';

  const [step, setStep] = useState<WizardStep>(1);
  const [prompt, setPrompt] = useState('');
  const [draftName, setDraftName] = useState('');
  const [draftRole, setDraftRole] = useState('');
  const [draftTagline, setDraftTagline] = useState('');
  const [draftInstructions, setDraftInstructions] = useState('');
  const [draftTools, setDraftTools] = useState<string[]>([]);
  const [draftRuntimeId, setDraftRuntimeId] = useState(defaultRunner?.id ?? '');
  const [draftAccent, setDraftAccent] = useState('#2563eb');
  const [draftStyle, setDraftStyle] = useState<AvatarStyle>('analyst');
  const [testResult, setTestResult] = useState<TestAgentResult | null>(null);
  const [wizardNotice, setWizardNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState<'test' | 'draft' | 'active'>();

  useEffect(() => {
    if (onboarding !== 'open' || busy) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [onClose, onboarding, busy]);

  const selectedRunner = draftRuntimeId ? runners.find(r => r.id === draftRuntimeId) : defaultRunner;
  const ready = isRunnerReady(selectedRunner);
  if (!ready && testResult) {
    setTestResult(null);
    if (step === 4) setStep(3);
  }

  // Stay mounted during runner setup, without storing private instructions in browser storage.
  if (onboarding !== 'open') return null;
  const isHostedSimulation = selectedRunner?.type === 'hosted_simulator';
  const simulation = demo || isHostedSimulation;
  const profile = selectedRunner?.device?.profile;
  const tools = toolOptions(selectedRunner);
  const runtimePicker = (
    <select id="draft-runtime" className="select" value={selectedRunner?.id ?? ''} onChange={e => {
      setDraftRuntimeId(e.target.value);
      setTestResult(null);
      setDraftTools(runners.find(r => r.id === e.target.value)?.device?.profile?.workCenter ? ['share_report'] : []);
    }}>
      {!selectedRunner && <option value="" disabled>Choose a runner</option>}
      {runners.map(r => (
        <option key={r.id} value={r.id}>
          {r.type !== 'hosted_simulator' && `${runtimeTypeLabels[r.type]} — `}{r.name} ({r.connectivity})
        </option>
      ))}
    </select>
  );

  const setup = () => {
    setTestResult(null);
    setWizardNotice(null);
    if (step > 2) setStep(2);
    setupOnboardingRunner();
  };

  const handleGenerateDraft = () => {
    if (!selectedRunner) return;
    const generated = generateAgentDraftFromPrompt(prompt);
    setDraftName(generated.name);
    setDraftRole(generated.role);
    setDraftTagline(generated.tagline);
    const request = prompt.trim();
    const suggested = generated.instructions.startsWith(`${request}\n\n`)
      ? generated.instructions : `${request}\n\n${generated.instructions}`;
    setDraftInstructions(isHostedBackend ? request : suggested);
    setDraftTools(simulation ? generated.suggestedTools : profile?.workCenter ? ['share_report'] : []);
    setDraftAccent(generated.accentColor);
    setDraftStyle(generated.avatarStyle);
    setDraftRuntimeId(selectedRunner.id);
    setTestResult(null);
    setWizardNotice(null);
    setStep(2);
  };

  const toggleDraftTool = (toolId: string) => {
    setDraftTools(prev => toggleTool(prev, toolId, !!profile));
    setTestResult(null);
  };

  const save = async (lifecycle: 'draft' | 'active') => {
    if (busy) return;
    if (!draftName.trim() || !selectedRunner) {
      setWizardNotice('An agent name and registered runtime are required.');
      return;
    }
    if (lifecycle === 'active' && (!ready || !testResult?.ok)) {
      setWizardNotice('Reconnect the runner and run the check again before activation.');
      return;
    }
    setBusy(lifecycle);
    setWizardNotice(null);
    try {
      const created = await createAgent({
        name: draftName, role: draftRole || (profile?.delegated ? 'Teammate' : 'Engineering Teammate'), tagline: draftTagline,
        instructions: draftInstructions, allowedTools: draftTools,
        runtimeType: selectedRunner.type, defaultRuntimeId: selectedRunner.id,
        accentColor: draftAccent, avatarStyle: draftStyle, lifecycle,
      });
      onCreated?.(created.name, lifecycle);
      onClose();
    } catch (e) {
      setWizardNotice(e instanceof Error ? e.message : 'Could not save the agent.');
    } finally {
      setBusy(undefined);
    }
  };

  const handleRunTest = async () => {
    if (busy || !selectedRunner) return;
    setBusy('test');
    setWizardNotice(null);
    setTestResult(null);
    try {
      setTestResult(await testAgentConfig(selectedRunner.id, draftTools, draftName));
    } catch (error) {
      setWizardNotice(error instanceof Error ? error.message : 'Could not check this runner. Try again.');
    } finally {
      setBusy(undefined);
    }
  };

  const handleSaveDraft = () => save('draft');
  const handleActivate = () => save('active');

  return (
    <div
      className="modal-backdrop"
      role="dialog"
      aria-modal="true"
      aria-labelledby="onboard-wizard-title"
      onClick={busy ? undefined : onClose}
    >
      <div
        className="modal-panel modal-panel-wide"
        onClick={(e) => e.stopPropagation()}
      >
        <div className="card-header">
          <div>
            <h2 id="onboard-wizard-title" className="card-title">
              Onboard New Agent
            </h2>
            {simulation && <p className="card-subtitle">
              {demo ? 'Browser demo' : 'Hosted simulation'} · No real Copilot or repository access.
            </p>}
          </div>
          <button
            type="button"
            className="btn btn-ghost btn-sm"
            aria-label="Close onboarding wizard"
            disabled={!!busy}
            onClick={onClose}
          >
            <X size={18} aria-hidden="true" />
          </button>
        </div>

        {!runners.length ? (
          <div className="form-grid">
            <h3 className="card-title">Set up a runner first</h3>
            <p>{isHostedBackend ? 'Pair a Windows device or add the hosted simulator.'
              : demo ? 'Register a simulated runner to try onboarding.' : 'Register a local runner before configuring your agent.'}
              {' '}Your draft stays here while you set up the runner.</p>
            <div className="row-between">
              <button type="button" className="btn" onClick={onClose}>Cancel</button>
              <button type="button" className="btn btn-primary" onClick={setup}>Open Execution Environments</button>
            </div>
          </div>
        ) : <>
        <div className="stepper" role="list" aria-label="Onboarding steps">
          {[
            { num: 1, label: '1. Describe' },
            { num: 2, label: '2. Review' },
            { num: 3, label: '3. Test' },
            { num: 4, label: '4. Activate' },
          ].map((s) => (
            <div
              key={s.num}
              role="listitem"
              className={`step-pill ${step === s.num ? 'current' : step > s.num ? 'done' : ''}`}
            >
              {step > s.num && <CheckCircle2 size={14} aria-hidden="true" />}
              <span>{s.label}</span>
            </div>
          ))}
        </div>

        {wizardNotice && (
          <div className="banner banner-danger" role="alert" style={{ marginBottom: 14 }}>
            <span>{wizardNotice}</span>
            <button
              type="button"
              className="btn btn-ghost btn-sm"
              onClick={() => setWizardNotice(null)}
            >
              Dismiss
            </button>
          </div>
        )}

        {busy && <p className="muted" role="status">
          {busy === 'test' ? 'Checking runner and tools…' : busy === 'active' ? 'Activating agent…' : 'Saving draft…'}
        </p>}
        <div className="wizard-split">
          <fieldset className="wizard-fields" disabled={!!busy} aria-busy={!!busy}>
            {(!ready || step < 3 || testResult?.ok === false) && (
              <div className={`row-between wizard-setup${ready ? '' : ' banner banner-warning'}`}>
                <span>{!selectedRunner ? 'Select a runner to continue.' : ready
                  ? `Runner: ${selectedRunner.name}` : `${selectedRunner.name} is not ready. Reconnect before testing.`}</span>
                <button type="button" className="btn btn-sm" onClick={setup}>
                  {ready ? 'Runner setup' : 'Open Execution Environments'}
                </button>
              </div>
            )}
            {step === 1 && (
              <div className="form-grid">
                {(runners.length > 1 || !selectedRunner) && (
                  <div className="field">
                    <label htmlFor="draft-runtime">Default runner</label>
                    {runtimePicker}
                  </div>
                )}
                <div className="field">
                  <label htmlFor="agent-prompt">
                    Who do you want to add to your team?
                  </label>
                  <textarea
                    id="agent-prompt"
                    className="textarea"
                    placeholder={simulation
                      ? 'e.g., Simulate a sprint review using sample work items'
                      : 'e.g., Create an ADO Manager teammate who reviews sprint work items and flags blockers'}
                    value={prompt}
                    onChange={(e) => setPrompt(e.target.value)}
                    autoFocus
                  />
                </div>

                <div>
                  <div className="muted" style={{ marginBottom: 8 }}>
                    Quick teammate blueprints:
                  </div>
                  <div className="row">
                    {AGENT_TEMPLATES.map((tpl) => (
                      <button
                        key={tpl.id}
                        type="button"
                        className="btn btn-sm"
                        onClick={() => setPrompt(simulation ? tpl.simulationPrompt : tpl.prompt)}
                      >
                        {tpl.label}
                      </button>
                    ))}
                  </div>
                </div>

                <div className="row-between">
                  <button type="button" className="btn" onClick={onClose}>
                    Cancel
                  </button>
                  <button
                    type="button"
                    className="btn btn-primary"
                    disabled={!prompt.trim() || !selectedRunner}
                    onClick={handleGenerateDraft}
                  >
                    <Sparkles size={15} aria-hidden="true" /> Draft Teammate
                  </button>
                </div>
              </div>
            )}

            {step === 2 && (
              <div className="form-grid">
                <div className="grid-two">
                  <div className="field">
                    <label htmlFor="draft-name">Teammate Name</label>
                    <input
                      id="draft-name"
                      className="input"
                      value={draftName}
                      onChange={(e) => setDraftName(e.target.value)}
                    />
                  </div>
                  <div className="field">
                    <label htmlFor="draft-role">Role</label>
                    <input
                      id="draft-role"
                      className="input"
                      value={draftRole}
                      onChange={(e) => setDraftRole(e.target.value)}
                    />
                  </div>
                </div>

                <details className="wizard-section">
                  <summary>Advanced settings · Bio and appearance</summary>
                  <div className="form-grid">
                <div className="field">
                  <label htmlFor="draft-tagline">Short Team Bio (optional)</label>
                  <input
                    id="draft-tagline"
                    className="input"
                    value={draftTagline}
                    onChange={(e) => setDraftTagline(e.target.value)}
                    placeholder="One sentence describing how they help your squad"
                  />
                </div>

                <div className="grid-two">
                  <div className="field">
                    <label>Avatar Style</label>
                    <div className="row">
                      {AVATAR_STYLE_OPTIONS.map((opt) => (
                        <button
                          key={opt.id}
                          type="button"
                          className={`btn btn-sm ${draftStyle === opt.id ? 'btn-primary' : ''}`}
                          onClick={() => setDraftStyle(opt.id)}
                        >
                          {opt.label}
                        </button>
                      ))}
                    </div>
                  </div>
                  <div className="field">
                    <label>Persona Color</label>
                    <div className="row" style={{ paddingTop: 4 }}>
                      {ACCENT_COLORS.map((c) => (
                        <button
                          key={c.hex}
                          type="button"
                          className={`swatch-btn ${draftAccent === c.hex ? 'selected' : ''}`}
                          style={{ background: c.hex }}
                          aria-label={c.label}
                          title={c.label}
                          onClick={() => setDraftAccent(c.hex)}
                        />
                      ))}
                    </div>
                  </div>
                </div>

                  </div>
                </details>
                <div className="field">
                  <strong>Original request</strong>
                  <div className="original-request task-objective">{prompt}</div>
                  <div className="row-between">
                    <label htmlFor="draft-instructions">Suggested instructions (editable)</label>
                    <button type="button" className="btn btn-ghost btn-sm" onClick={() => setDraftInstructions(prompt.trim())}>
                      Use original request
                    </button>
                  </div>
                  <textarea
                    id="draft-instructions"
                    className="textarea"
                    value={draftInstructions}
                    onChange={(e) => setDraftInstructions(e.target.value)}
                  />
                </div>

                <div className="field">
                  <label htmlFor="draft-runtime">Default runner</label>
                  {runtimePicker}
                  <span className="field-hint">
                    {demo ? 'This runner and its tools are simulated in the browser.' : profile
                      ? `Real Agency Copilot on ${selectedRunner?.name}. ${profile.managedTools && !profile.delegated ? 'Scratch reports stay local.' : ''} ${reportSharingNotice(profile.shareReports, profile.delegated, profile.workCenter)}`
                      : isHostedSimulation
                      ? 'The hosted simulator runs in Azure without access to your computer or Copilot CLI.'
                      : 'Local PC access depends on this runner’s configuration and the tools you grant.'}
                  </span>
                </div>

                {profile?.delegated ? <DelegatedPermissions canShare={profile.shareReports} workCenter={profile.workCenter} grants={draftTools}
                  onChange={grants => { setDraftTools(grants); setTestResult(null); }} /> : <details className="wizard-section">
                  <summary>{simulation ? 'Simulated tools' : 'Tool permissions'} ({draftTools.length} selected)</summary>
                  {!simulation && !isHostedBackend && <p className="field-hint">
                    Suggested: {generateAgentDraftFromPrompt(prompt).suggestedTools.map(getToolLabel).join(', ')}. Select tools to grant access.
                  </p>}
                  {profile && <p className="field-hint">
                    {profile.managedTools ? 'Unselected tools are denied. Grant only skills and MCP tools for repository-free tasks. Filesystem Read enables native grants and requires a registered workspace.'
                      : 'Legacy runner: upgrade before relying on per-agent skill and MCP permissions.'}
                  </p>}
                  {profile && draftTools.filter(id => !tools.some(t => t.id === id)).map(id =>
                    <button type="button" className="btn btn-sm" key={id} onClick={() => toggleDraftTool(id)}>
                      Remove changed or unavailable grant: {getToolLabel(id)}
                    </button>)}
                  {!tools.length && <p>Prompt-only. No file or development tools are available.</p>}
                  {profile?.allowRead && <p className="field-hint">Checks can run project code with your Windows permissions. Grant access only for trusted workspaces.</p>}
                  <div
                    style={{
                      display: 'grid',
                      gridTemplateColumns: 'repeat(auto-fill, minmax(190px, 1fr))',
                      gap: 8,
                    }}
                  >
                    {tools.map((tool) => {
                      const checked = draftTools.includes(tool.id);
                      return (
                        <label
                          key={tool.id}
                          style={{
                            display: 'flex',
                            alignItems: 'flex-start',
                            gap: 8,
                            padding: '8px 10px',
                            borderRadius: 10,
                            border: `1px solid ${
                              checked ? 'var(--accent)' : 'var(--border-subtle)'
                            }`,
                            background: checked ? 'var(--accent-soft)' : 'var(--bg-surface)',
                            cursor: 'pointer',
                            fontWeight: 600,
                            fontSize: 12,
                          }}
                        >
                          <input
                            type="checkbox"
                            checked={checked}
                            disabled={!!profile && missingPrerequisite(tool.id, draftTools)}
                            onChange={() => toggleDraftTool(tool.id)}
                          />
                          <span style={{ overflowWrap: 'anywhere' }}>
                            {tool.name}
                            {!simulation && (
                              <div className="muted" style={{ fontSize: 12, fontWeight: 400 }}>
                                {tool.description}
                              </div>
                            )}
                          </span>
                        </label>
                      );
                    })}
                  </div>
                  {profile?.actions?.includes('git_commit') && (
                    <p className="field-hint">Publishing grants build on one another: edit, commit, publish branch, then open a pull request.</p>
                  )}
                </details>}

                <div className="row-between">
                  <button type="button" className="btn" onClick={() => setStep(1)}>
                    Back
                  </button>
                  <div className="row">
                    <button type="button" className="btn" onClick={handleSaveDraft}>
                      Save as Draft
                    </button>
                    <button
                      type="button"
                      className="btn btn-primary"
                      disabled={!draftName.trim() || !draftInstructions.trim() || !ready}
                      onClick={() => setStep(3)}
                    >
                      Continue to Test
                    </button>
                  </div>
                </div>
              </div>
            )}

            {step === 3 && (
              <div className="form-grid">
                <div className="banner banner-info">
                  <div>
                    <strong>{simulation ? 'Simulated check' : 'Runner check'}</strong>
                    <div className="muted" style={{ color: 'inherit', marginTop: 2 }}>
                      {demo ? 'Checks simulated runner status and selected tools for ' : isHostedSimulation
                        ? 'Checks hosted simulator availability and simulated tools for '
                        : 'Checks runner connectivity and permitted tools for '}
                      <strong>{draftName}</strong> before activation.
                    </div>
                  </div>
                  <button type="button" className="btn btn-primary btn-sm" disabled={!ready} onClick={handleRunTest}>
                    <Wrench size={14} aria-hidden="true" /> {busy === 'test' ? 'Checking…' : 'Run Safe Test'}
                  </button>
                </div>

                {testResult && (
                  <div
                    className={`banner ${testResult.ok ? 'banner-success' : 'banner-danger'}`}
                    role="status"
                  >
                    <div>
                      <strong>{testResult.summary}</strong>
                      <ul style={{ margin: '8px 0 0', paddingLeft: 18 }}>
                        {testResult.details.map((line, i) => (
                          <li key={i}>{line}</li>
                        ))}
                      </ul>
                      <div className="muted" style={{ marginTop: 6, color: 'inherit' }}>
                        Checked at {new Date(testResult.checkedAt).toLocaleTimeString()}
                      </div>
                    </div>
                  </div>
                )}

                <div className="row-between">
                  <button type="button" className="btn" onClick={() => { setTestResult(null); setStep(2); }}>
                    Back to Review
                  </button>
                  <div className="row">
                    <button type="button" className="btn" onClick={handleSaveDraft}>
                      Save as Draft
                    </button>
                    <button
                      type="button"
                      className="btn btn-primary"
                      disabled={!testResult?.ok || !ready}
                      title={!testResult?.ok ? 'Run and pass the safe test first' : undefined}
                      onClick={() => setStep(4)}
                    >
                      Continue to Activate
                    </button>
                  </div>
                </div>
              </div>
            )}

            {step === 4 && (
              <div className="form-grid">
                <div className={`banner ${ready ? 'banner-success' : 'banner-warning'}`}>
                  <div>
                    <strong>{ready ? `${draftName} is ready to join your squad` : 'Runner unavailable'}</strong>
                    <div style={{ marginTop: 4 }}>
                      Runner: <strong>{selectedRunner ? runtimeTypeLabels[selectedRunner.type] : 'Unavailable'} · {selectedRunner?.name}</strong> · {simulation ? 'Simulated tools' : 'Tool permissions'}:{' '}
                      <strong>{profile?.delegated ? `Delegated · ${draftTools.includes('share_report') ? (profile.workCenter ? 'Redacted reports including scratch' : 'Share redacted workspace reports') : 'Local reports'}` :
                        draftTools.map(getToolLabel).join(', ') || 'Prompt-only'}</strong>
                    </div>
                  </div>
                </div>

                <div className="row-between">
                  <button type="button" className="btn" onClick={() => setStep(3)}>
                    Back
                  </button>
                  <button type="button" className="btn btn-primary" disabled={!ready || !testResult?.ok} onClick={handleActivate}>
                    <UserPlus size={15} aria-hidden="true" /> {busy === 'active' ? 'Activating…' : 'Activate Agent'}
                  </button>
                </div>
              </div>
            )}
          </fieldset>

          <aside aria-label="Live teammate preview">
            <div
              className="muted"
              style={{
                marginBottom: 8,
                fontWeight: 700,
                textTransform: 'uppercase',
                letterSpacing: '0.05em',
                fontSize: 12,
              }}
            >
              Live Teammate Preview
            </div>
            <div className="teammate-card">
              <div
                className="teammate-card-accent"
                style={{
                  background: `linear-gradient(90deg, ${draftAccent}, color-mix(in srgb, ${draftAccent} 40%, #60a5fa))`,
                }}
              />
              <div className="teammate-card-body">
                <div className="teammate-identity">
                  <AgentAvatar
                    name={draftName || 'New Teammate'}
                    initials={getInitials(draftName || 'NT')}
                    accentColor={draftAccent}
                    avatarStyle={draftStyle}
                    size={52}
                    status={getAgentStatus({ lifecycle: step === 4 ? 'active' : 'draft', executionState: 'idle' }, selectedRunner)}
                  />
                  <div>
                    <h3 className="teammate-name">{draftName || 'New Teammate'}</h3>
                    <div className="teammate-role">
                      {draftRole || 'Describe their role in Step 1'}
                    </div>
                  </div>
                </div>
                <p className="teammate-tagline">
                  {draftTagline ||
                    'Once onboarded, this teammate appears on My Agent Team and Agent Roster ready for tasks.'}
                </p>
                <div className="row">
                  <LifecycleBadge lifecycle={step === 4 ? 'active' : 'draft'} />
                  {selectedRunner && (
                    <ConnectivityBadge connectivity={selectedRunner.connectivity} />
                  )}
                </div>
                <div className="chip-list">
                  {profile?.delegated ? <span className="skill-pill">Delegated to local Copilot</span> : draftTools.length > 0 ? (
                    draftTools.map((t) => (
                      <span key={t} className="skill-pill">
                        {getToolLabel(t)}
                      </span>
                    ))
                  ) : (
                    <span className="muted">{isHostedSimulation ? 'No tools selected' : 'No tools granted yet'}</span>
                  )}
                </div>
              </div>
            </div>
          </aside>
        </div>
        </>}
      </div>
    </div>
  );
};
