import { useEffect, useState } from 'react';
import type { RunClarification } from '../types/domain';

interface Props {
  clarification?: RunClarification;
  retry?: boolean;
  disabled?: boolean;
  onRespond: (answer: string) => Promise<void>;
}

export function ClarificationForm({ clarification, retry, disabled, onRespond }: Props) {
  const [answer, setAnswer] = useState(retry ? clarification?.answer ?? '' : '');
  const [busy, setBusy] = useState(false);
  const [sent, setSent] = useState(false);
  const [error, setError] = useState('');
  const request = clarification?.request;
  const expires = !retry && request ? request.expiresAt : undefined;
  const [expired, setExpired] = useState(() => !!expires && Date.parse(expires) <= Date.now());
  useEffect(() => {
    if (!expires) return;
    const timer = window.setTimeout(() => setExpired(true), Date.parse(expires) - Date.now());
    return () => window.clearTimeout(timer);
  }, [expires]);

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    if (disabled || busy || expired || !answer.trim()) return;
    setBusy(true);
    setError('');
    try {
      await onRespond(answer.trim());
      if (!retry) setSent(true);
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not submit your answer. Check the latest run status.');
    } finally { setBusy(false); }
  }

  return (
    <form className="form-grid clarification-form" onSubmit={submit}>
      {request && <strong>{request.question}</strong>}
      {!retry && (sent || clarification?.answer != null) ? (
        <span role="status">Answer sent. Waiting for the runner to continue.</span>
      ) : expired ? (
        <span role="status">The task deadline has passed. Check History to provide clarification and retry.</span>
      ) : <>
        {retry && <span>A new run will include the original task and your clarification. Review any actions already taken before retrying.</span>}
        {!!request?.choices.length && (
          <div className="row" role="group" aria-label="Suggested answers">
            {request.choices.map(choice => (
              <button key={choice} type="button" className="btn btn-sm" disabled={busy || disabled}
                aria-pressed={answer === choice} onClick={() => setAnswer(choice)}>{choice}</button>
            ))}
          </div>
        )}
        <label className="field">
          {retry ? 'Additional context' : 'Your answer'}
          <textarea className="textarea" required maxLength={4000} value={answer} disabled={busy || disabled}
            placeholder={request?.choices.length ? 'Choose a suggestion to edit or write your own answer' : 'Add the missing details'}
            onChange={event => setAnswer(event.target.value)} />
        </label>
        <span className="field-hint">
          {expires && <>Respond before {new Date(expires).toLocaleString()}. </>}
          This adds context, not permission. Answers are saved with the task even for private reports. Do not include secrets.
        </span>
        <div className="row">
          <button type="submit" className="btn btn-primary" disabled={busy || disabled || !answer.trim()}>
            {busy ? 'Submitting…' : retry ? 'Start linked retry' : 'Respond and continue'}
          </button>
        </div>
      </>}
      {error && <div role="alert">{error}</div>}
    </form>
  );
}
