import { delegatedAccess } from '../utils/workspace';

export function DelegatedPermissions({ canShare, grants, onChange }: {
  canShare: boolean;
  grants: string[];
  onChange: (grants: string[]) => void;
}) {
  return (
    <div className="field">
      <strong>Delegated to local Copilot</strong>
      <span className="field-hint">{delegatedAccess} Managed grants do not apply.</span>
      {canShare ? <>
        <label className="row">
          <input type="checkbox" checked={grants.includes('share_report')}
            onChange={e => onChange(e.target.checked ? ['share_report'] : [])} />
          Share redacted workspace reports in Work Center
        </label>
        <span className="field-hint">Redaction is best effort. Scratch reports always stay on the device.</span>
      </> : <span className="field-hint">The runner keeps all reports local.</span>}
    </div>
  );
}
