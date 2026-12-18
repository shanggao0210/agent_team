import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import './styles/global.css';
import App from './App.tsx';
import { hosted, signIn } from './api/hostedAccess';

const root = createRoot(document.getElementById('root')!);
async function start() {
  if (hosted && !(await signIn())) return;
  root.render(<StrictMode><App /></StrictMode>);
}

void start().catch((error: unknown) => {
  root.render(<p role="alert">Sign-in failed: {error instanceof Error ? error.message : String(error)}</p>);
});
