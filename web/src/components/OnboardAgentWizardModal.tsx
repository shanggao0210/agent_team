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
import { getAgentStatus } from '../utils/performance';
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
  const { runtimes, isHostedBackend, runtimeTypeLabels, createAgent, testAgentConfig, navigate } = useAppStore();
  const runners = runtimes.filter((r) => r.isMvpSupported);
  const defaultRunner = runners.find(r => r.type === 'hosted_simulator') ?? runners[0];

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

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [onClose]);

  const selectedRunner = runners.find((r) => r.id === draftRuntimeId);
  const isHostedSimulation = selectedRunner?.type === 'hosted_simulator' || (!selectedRunner && isHostedBackend);
  const profile = selectedRunner?.device?.profile;
  const tools = toolOptions(selectedRunner);
  const runtimePicker = (
    <select id="draft-runtime" className="select" value={draftRuntimeId} onChange={e => {
      setDraftRuntimeId(e.target.value);
      setTestResult(null);
      setDraftTools([]);
    }}>
      {!selectedRunner && <option value="">Choose a runtime</option>}
      {runners.map(r => (
        <option key={r.id} value={r.id}>
          {r.type !== 'hosted_simulator' && `${runtimeTypeLabels[r.type]} — `}{r.name} ({r.connectivity})
        </option>
      ))}
    </select>
  );

  const handleGenerateDraft = () => {
    const generated = generateAgentDraftFromPrompt(prompt);
    setDraftName(generated.name);
    setDraftRole(generated.role);
    setDraftTagline(generated.tagline);
    setDraftInstructions(isHostedBackend ? prompt.trim() : generated.instructions);
    setDraftTools(profile ? [] : generated.suggestedTools);
    setDraftAccent(generated.accentColor);
    setDraftStyle(generated.avatarStyle);
    setDraftRuntimeId(selectedRunner?.id ?? defaultRunner?.id ?? '');
    setTestResult(null);
    setWizardNotice(null);
    setStep(2);
  };

  const toggleDraftTool = (toolId: string) => {
    setDraftTools(prev => toggleTool(prev, toolId, !!profile));
    setTestResult(null);
  };

  const save = async (lifecycle: 'draft' | 'active') => {
    if (!draftName.trim() || !selectedRunner) {
      setWizardNotice('An agent name and registered runtime are required.');
      return;
    }
    try {
      const created = await createAgent({
        name: draftName, role: draftRole || 'Engineering Teammate', tagline: draftTagline,
        instructions: draftInstructions, allowedTools: draftTools,
        runtimeType: selectedRunner.type, defaultRuntimeId: selectedRunner.id,
        accentColor: draftAccent, avatarStyle: draftStyle, lifecycle,
      });
      onCreated?.(created.name, lifecycle);
      onClose();
    } catch (e) {
      setWizardNotice(e instanceof Error ? e.message : 'Could not save the agent.');
    }
  };

  const handleRunTest = async () => {
    const result = await testAgentConfig(draftRuntimeId, draftTools, draftName);
    setTestResult(result);
  };

  const handleSaveDraft = () => save('draft');
  const handleActivate = () => save('active');

  return (
    <div
      className="modal-backdrop"
      role="dialog"
      aria-modal="true"
      aria-labelledby="onboard-wizard-title"
      onClick={onClose}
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
            <p className="card-subtitle">
              Guided 4-step flow: <strong>Describe → Review → Test → Activate</strong>.{' '}
              {isHostedSimulation ? 'Tool calls and results are simulated.' : 'No tools are silently granted.'}
            </p>
          </div>
          <button
            type="button"
            className="btn btn-ghost btn-sm"
            aria-label="Close onboarding wizard"
            onClick={onClose}
          >
            <X size={18} aria-hidden="true" />
          </button>
        </div>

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
          <div className="banner banner-info" style={{ marginBottom: 14 }}>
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

        <div className="wizard-split">
          <div>
            {step === 1 && (
              <div className="form-grid">
                {isHostedBackend && runners.length > 1 && (
                  <div className="field">
                    <label htmlFor="draft-runtime">Default Runtime</label>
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
                    placeholder={isHostedSimulation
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
                        onClick={() => setPrompt(isHostedSimulation ? tpl.simulationPrompt : tpl.prompt)}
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
                    disabled={!prompt.trim()}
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

                <div className="field">
                  <label htmlFor="draft-instructions">Working Instructions</label>
                  <textarea
                    id="draft-instructions"
                    className="textarea"
                    value={draftInstructions}
                    onChange={(e) => setDraftInstructions(e.target.value)}
                  />
                </div>

                <div className="field">
                  <label htmlFor="draft-runtime">
                    {isHostedSimulation ? 'Default Runtime' : 'Pinned Workstation Type & Default Runner'}
                  </label>
                  {runners.length === 0 ? (
                    <div className="banner banner-warning">
                      <span>
                        {isHostedSimulation
                          ? 'Add the hosted simulator or pair a runner in Execution Environments first.'
                          : 'No Local PC runners registered yet. Register your PC runner in Execution Environments first so this agent can be tested and activated.'}
                      </span>
                      <button
                        type="button"
                        className="btn btn-sm"
                        onClick={() => {
                          onClose();
                          navigate('environments');
                        }}
                      >
                        Open Execution Environments
                      </button>
                    </div>
                  ) : (
                    runtimePicker
                  )}
                  <span className="field-hint">
                    {profile
                      ? `Real Agency Copilot on ${selectedRunner?.name}. ${profile.allowRead ? 'Select Filesystem Read to enable other grants.' : 'Prompt-only.'} ${reportSharingNotice(profile.shareReports)}`
                      : isHostedSimulation
                      ? 'The hosted simulator runs in Azure without access to your computer or Copilot CLI.'
                      : 'Pinned to Local PC (Copilot CLI wrapped by Agency, full local PC access) until manually changed.'}
                  </span>
                </div>

                <div className="field">
                  <label>
                    {isHostedSimulation
                      ? `Simulated Tools (${draftTools.length} selected)`
                      : `Explicit Skill & Tool Allowlist (${draftTools.length} granted)`}
                  </label>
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
                          <span>
                            {tool.name}
                            {!isHostedSimulation && (
                              <div className="muted" style={{ fontSize: 11, fontWeight: 400 }}>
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
                </div>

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
                      disabled={!draftName.trim() || !selectedRunner}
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
                    <strong>Safe Pre-Onboarding Check</strong>
                    <div className="muted" style={{ color: 'inherit', marginTop: 2 }}>
                      {isHostedSimulation
                        ? 'Checks hosted simulator availability and simulated tools for '
                        : 'Checks runner connectivity and permitted tools for '}
                      <strong>{draftName}</strong> before activation.
                    </div>
                  </div>
                  <button type="button" className="btn btn-primary btn-sm" onClick={handleRunTest}>
                    <Wrench size={14} aria-hidden="true" /> Run Safe Test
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
                  <button type="button" className="btn" onClick={() => setStep(2)}>
                    Back to Review
                  </button>
                  <div className="row">
                    <button type="button" className="btn" onClick={handleSaveDraft}>
                      Save as Draft
                    </button>
                    <button
                      type="button"
                      className="btn btn-primary"
                      disabled={!testResult?.ok}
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
                <div className="banner banner-success">
                  <div>
                    <strong>{draftName} is ready to join your squad (v1)</strong>
                    <div style={{ marginTop: 4 }}>
                      Pinned to <strong>{selectedRunner ? runtimeTypeLabels[selectedRunner.type] : 'Unavailable'} · {selectedRunner?.name}</strong> · {isHostedSimulation ? 'Simulated tools' : 'Skills'}:{' '}
                      <strong>{draftTools.map(getToolLabel).join(', ') || 'Prompt-only'}</strong>
                    </div>
                  </div>
                </div>

                <div className="row-between">
                  <button type="button" className="btn" onClick={() => setStep(3)}>
                    Back
                  </button>
                  <button type="button" className="btn btn-primary" onClick={handleActivate}>
                    <UserPlus size={15} aria-hidden="true" /> Welcome to Team
                  </button>
                </div>
              </div>
            )}
          </div>

          <aside aria-label="Live teammate preview">
            <div
              className="muted"
              style={{
                marginBottom: 8,
                fontWeight: 700,
                textTransform: 'uppercase',
                letterSpacing: '0.05em',
                fontSize: 11,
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
                  {draftTools.length > 0 ? (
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
      </div>
    </div>
  );
};
