---
name: start-frontend
description: Start, restart, check, or stop the Agent Team React + Vite frontend (web/), either standalone in Browser Demo mode without a backend or proxied to a local/Azure backend API. Use when asked to run or stop only the frontend/UI in this repository.
---

# Start Agent Team Frontend (`web/`)

Start or manage only the React + TypeScript + Vite frontend in `web/`.

## Common Modes

1. **Frontend with default backend proxy (`http://localhost:5080`):**
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Target frontend
   ```
   - Runs Vite at `http://localhost:5173` and proxies `/api` to `http://localhost:5080`.
   - If the backend is not running, the UI automatically falls back to **Browser Demo** mode (`localStorage` persistence) without crashing.

2. **Frontend on a custom port or pointing to a custom backend port:**
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Target frontend -FrontendPort 5178 -BackendPort 5080
   ```

3. **Frontend pointing to a deployed Azure backend URL (direct foreground/custom env):**
   ```powershell
   Set-Location web
   $env:VITE_API_TARGET = "https://<your-backend-app>.azurecontainerapps.io"
   npm run dev
   ```

4. **Check status or stop frontend:**
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action status
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action stop -Target frontend
   ```

## Notes

- Verify readiness at `http://localhost:<FrontendPort>/` and report the URL, PID, proxy target, and whether the sidebar shows `API · Live` or `Browser Demo`.
- Install packages (`npm install` in `web/`) only if `web/node_modules` is missing.

## Example Prompts

- *"Start frontend only"*
- *"Start the web UI in browser demo mode without backend"*
- *"Start frontend on port 5178 pointing to backend port 5080"*
- *"Stop frontend"*
