import { UserPlus } from 'lucide-react';
import { useAppStore } from '../store/AppStore';

export function EmptyTeam() {
  const { connectionError, isStale, openOnboardWizard } = useAppStore();
  if (connectionError) return null;

  return (
    <div className="empty-state">
      <h3>{isStale ? 'No agents at last sync' : 'No agents yet'}</h3>
      <p>Onboard your first agent to start assigning tasks.</p>
      <button type="button" className="btn btn-primary" onClick={openOnboardWizard}>
        <UserPlus size={14} aria-hidden="true" /> Onboard Agent
      </button>
    </div>
  );
}
