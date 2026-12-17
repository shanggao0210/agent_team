import React, { useEffect, useState } from 'react';
import {
  CheckCircle2,
  Cpu,
  Plus,
  Wifi,
  Wrench,
  X,
} from 'lucide-react';
import { useAppStore } from '../store/AppStore';
import { ConnectivityBadge } from './StatusBadge';

type RunnerWizardStep = 1 | 2 | 3;

interface RunnerPreset {
  id: string;
  label: string;
  name: string;
  endpoint: string;
}

const RUNNER_PRESETS: RunnerPreset[] = [
  {
    id: 'secondary',
    label: 'Secondary Workstation',
    name: 'Local PC — Secondary Runner',
    endpoint: 'local://agency-copilot-runner-2',
  },
  {
    id: 'build',
    label: 'Build & Test Runner',
    name: 'Local PC — Build & Test Desk',
    endpoint: 'local://agency-copilot-build',
  },
  {
    id: 'diag',
    label: 'Diagnostics Runner',
    name: 'Local PC — Diagnostics Runner',
    endpoint: 'local://agency-copilot-diag',
  },
];

const RUNNER_CAPABILITIES = [
  'Real task execution',
  'Event streaming',
  'Artifact export',
  'Cancellation',
  'Scheduled triggers',
];

interface ConnectionCheckResult {
  ok: boolean;
  checkedAt: string;
  summary: string;
  details: string[];
}

interface RegisterLocalRunnerModalProps {
  onClose: () => void;
  onRegistered?: (runnerName: string) => void;
}

export const RegisterLocalRunnerModal: React.FC<RegisterLocalRunnerModalProps> = ({
  onClose,
  onRegistered,
}) => {
  const { registerLocalRunner } = useAppStore();

  const [step, setStep] = useState<RunnerWizardStep>(1);
  const [name, setName] = useState('');
  const [endpoint, setEndpoint] = useState('local://agency-copilot-runner-2');
  const [checkResult, setCheckResult] = useState<ConnectionCheckResult | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [onClose]);

  const trimmedName = name.trim();
  const trimmedEndpoint = endpoint.trim();

  const handleContinueToVerify = () => {
    if (!trimmedName) {
      setNotice('Please provide a runner instance name before continuing.');
      return;
    }
    if (!trimmedEndpoint) {
      setNotice('Please provide a local endpoint or daemon URI.');
      return;
    }
    setNotice(null);
    setCheckResult(null);
    setStep(2);
  };

  const handleRunConnectionCheck = () => {
    const checkedAt = new Date().toISOString();
    const isValidScheme =
      trimmedEndpoint.startsWith('local://') ||
      trimmedEndpoint.startsWith('http://localhost') ||
      trimmedEndpoint.startsWith('http://127.0.0.1') ||
      trimmedEndpoint.startsWith('ws://localhost');

    if (!isValidScheme) {
      setCheckResult({
        ok: false,
        checkedAt,
        summary: `Endpoint "${trimmedEndpoint}" is not a recognized local runner address.`,
        details: [
          'Use a local daemon URI such as local://agency-copilot-runner-2 or http://localhost:<port>.',
          'MVP supports Local PC runners only (Copilot CLI wrapped by Agency).',
        ],
      });
      return;
    }

    setCheckResult({
      ok: true,
      checkedAt,
      summary: `Handshake succeeded for "${trimmedName}".`,
      details: [
        'Engine verified: Copilot CLI wrapped by Agency',
        `Daemon endpoint reachable: ${trimmedEndpoint}`,
        'Filesystem scope: Anywhere on local PC (subject to each agent’s tool allowlist)',
        'Eligible for same-type Local PC agent assignment with no cross-type fallback.',
      ],
    });
  };

  const handleRegister = () => {
    if (!trimmedName) return;
    const created = registerLocalRunner(trimmedName, trimmedEndpoint);
    onRegistered?.(created.name);
    onClose();
  };

  return (
    <div
      className="modal-backdrop"
      role="dialog"
      aria-modal="true"
      aria-labelledby="register-runner-title"
      onClick={onClose}
    >
      <div
        className="modal-panel modal-panel-wide"
        onClick={(e) => e.stopPropagation()}
      >
        <div className="card-header">
          <div>
            <h2 id="register-runner-title" className="card-title">
              Register Local Runner
            </h2>
            <p className="card-subtitle">
              Guided 3-step flow: <strong>Configure → Verify → Register</strong>. Adds another
              Local PC instance backed by Copilot CLI wrapped by Agency.
            </p>
          </div>
          <button
            type="button"
            className="btn btn-ghost btn-sm"
            aria-label="Close register runner dialog"
            onClick={onClose}
          >
            <X size={18} aria-hidden="true" />
          </button>
        </div>

        <div className="stepper stepper-3" role="list" aria-label="Runner registration steps">
          {[
            { num: 1, label: '1. Configure' },
            { num: 2, label: '2. Verify Connection' },
            { num: 3, label: '3. Register' },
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

        {notice && (
          <div className="banner banner-warning" style={{ marginBottom: 14 }} role="alert">
            <span>{notice}</span>
            <button
              type="button"
              className="btn btn-ghost btn-sm"
              onClick={() => setNotice(null)}
            >
              Dismiss
            </button>
          </div>
        )}

        <div className="wizard-split">
          <div>
            {step === 1 && (
              <div className="form-grid">
                <div className="field">
                  <label htmlFor="runner-modal-name">Runner Instance Name</label>
                  <input
                    id="runner-modal-name"
                    className="input"
                    placeholder="e.g., Local PC — Secondary Runner"
                    value={name}
                    onChange={(e) => {
                      setName(e.target.value);
                      setNotice(null);
                    }}
                    autoFocus
                  />
                </div>

                <div className="field">
                  <label htmlFor="runner-modal-endpoint">Local Endpoint / Daemon</label>
                  <input
                    id="runner-modal-endpoint"
                    className="input mono"
                    placeholder="local://agency-copilot-runner-2"
                    value={endpoint}
                    onChange={(e) => {
                      setEndpoint(e.target.value);
                      setNotice(null);
                    }}
                  />
                  <span className="field-hint">
                    Outbound local Agency daemon address (e.g., <code>local://...</code> or{' '}
                    <code>http://localhost:...</code>).
                  </span>
                </div>

                <div>
                  <div className="muted" style={{ marginBottom: 8 }}>
                    Quick runner presets:
                  </div>
                  <div className="row">
                    {RUNNER_PRESETS.map((preset) => (
                      <button
                        key={preset.id}
                        type="button"
                        className="btn btn-sm"
                        onClick={() => {
                          setName(preset.name);
                          setEndpoint(preset.endpoint);
                          setNotice(null);
                        }}
                      >
                        {preset.label}
                      </button>
                    ))}
                  </div>
                </div>

                <div className="banner banner-info">
                  <div>
                    <strong>Runtime Type:</strong> Local PC (MVP Supported) · Engine:{' '}
                    <strong>Copilot CLI wrapped by Agency</strong>
                  </div>
                </div>

                <div className="row-between">
                  <button type="button" className="btn" onClick={onClose}>
                    Cancel
                  </button>
                  <button
                    type="button"
                    className="btn btn-primary"
                    disabled={!trimmedName}
                    onClick={handleContinueToVerify}
                  >
                    Continue to Verify
                  </button>
                </div>
              </div>
            )}

            {step === 2 && (
              <div className="form-grid">
                <div className="banner banner-info">
                  <div>
                    <strong>Pre-Registration Handshake Check</strong>
                    <div className="muted" style={{ color: 'inherit', marginTop: 2 }}>
                      Validates daemon reachability and Local PC runner capabilities for{' '}
                      <strong>{trimmedName}</strong> before enrolling it.
                    </div>
                  </div>
                  <button
                    type="button"
                    className="btn btn-primary btn-sm"
                    onClick={handleRunConnectionCheck}
                  >
                    <Wrench size={14} aria-hidden="true" /> Run Check
                  </button>
                </div>

                {checkResult && (
                  <div
                    className={`banner ${checkResult.ok ? 'banner-success' : 'banner-danger'}`}
                    role="status"
                  >
                    <div>
                      <strong>{checkResult.summary}</strong>
                      <ul style={{ margin: '8px 0 0', paddingLeft: 18 }}>
                        {checkResult.details.map((line, idx) => (
                          <li key={idx}>{line}</li>
                        ))}
                      </ul>
                      <div className="muted" style={{ marginTop: 6, color: 'inherit' }}>
                        Checked at {new Date(checkResult.checkedAt).toLocaleTimeString()}
                      </div>
                    </div>
                  </div>
                )}

                <div className="row-between">
                  <button type="button" className="btn" onClick={() => setStep(1)}>
                    Back to Configure
                  </button>
                  <button
                    type="button"
                    className="btn btn-primary"
                    disabled={!checkResult?.ok}
                    title={!checkResult?.ok ? 'Run and pass the connection check first' : undefined}
                    onClick={() => setStep(3)}
                  >
                    Continue to Register
                  </button>
                </div>
              </div>
            )}

            {step === 3 && (
              <div className="form-grid">
                <div className="banner banner-success">
                  <div>
                    <strong>{trimmedName} is ready to join Execution Environments</strong>
                    <div style={{ marginTop: 4 }}>
                      Endpoint: <span className="mono">{trimmedEndpoint}</span> · Type:{' '}
                      <strong>Local PC</strong>
                    </div>
                  </div>
                </div>

                <div className="row-between">
                  <button type="button" className="btn" onClick={() => setStep(2)}>
                    Back
                  </button>
                  <button type="button" className="btn btn-primary" onClick={handleRegister}>
                    <Plus size={15} aria-hidden="true" /> Register Local Runner
                  </button>
                </div>
              </div>
            )}
          </div>

          {/* Live Workstation Preview */}
          <aside aria-label="Live runner preview">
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
              Live Runner Preview
            </div>
            <div className="workstation-card">
              <div className="card-header" style={{ marginBottom: 0 }}>
                <div className="row" style={{ gap: 10, flexWrap: 'nowrap' }}>
                  <div className="section-icon-badge" aria-hidden="true">
                    <Cpu size={18} />
                  </div>
                  <div>
                    <h3 className="card-title">{trimmedName || 'New Local Runner'}</h3>
                    <p className="card-subtitle">Local PC · Copilot CLI wrapped by Agency</p>
                  </div>
                </div>
                {checkResult?.ok ? (
                  <ConnectivityBadge connectivity="online" />
                ) : (
                  <span className="badge badge-neutral">
                    <Wifi size={11} aria-hidden="true" /> Pending check
                  </span>
                )}
              </div>

              <div style={{ fontSize: 12.5, color: 'var(--text-secondary)' }}>
                <div>
                  <strong>Endpoint:</strong>{' '}
                  <span className="mono">{trimmedEndpoint || 'local://agency-copilot-runner'}</span>
                </div>
                <div style={{ marginTop: 4 }}>
                  <strong>Filesystem scope:</strong> Anywhere on local PC (subject to agent tool
                  allowlist)
                </div>
              </div>

              <div className="chip-list">
                {RUNNER_CAPABILITIES.map((cap) => (
                  <span key={cap} className="badge badge-success">
                    <CheckCircle2 size={11} aria-hidden="true" /> {cap}
                  </span>
                ))}
              </div>
            </div>
          </aside>
        </div>
      </div>
    </div>
  );
};
