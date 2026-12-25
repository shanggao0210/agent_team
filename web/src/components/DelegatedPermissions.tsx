import { delegatedAccess, workCenterAccess } from '../utils/workspace';

export function DelegatedPermissions({ canShare, workCenter, grants, onChange }: {
  canShare: boolean;
  workCenter?: boolean;
  grants: string[];
  onChange: (grants: string[]) => void;
}) {
  return (
    <div className="field">
      <strong>Delegated to local Copilot</strong>
      <span className="field-hint">{delegatedAccess} Managed grants do not apply.</span>
      {workCenter && <span className="field-hint">{workCenterAccess}</span>}
      {canShare ? <>
        <label className="row">
          <input type="checkbox" checked={grants.includes('share_report')}
            onChange={e => onChange(e.target.checked ? ['share_report'] : [])} />
          {workCenter ? 'Share full redacted reports in Work Center, including scratch tasks' : 'Share redacted workspace reports in Work Center'}
        </label>
        <span className="field-hint">Redaction is best effort. {workCenter
          ? 'You can keep individual task reports local. Approval previews are still hosted.'
          : 'Scratch reports always stay on the device.'}</span>
      </> : <span className="field-hint">The runner keeps all reports local.</span>}
    </div>
  );
}
