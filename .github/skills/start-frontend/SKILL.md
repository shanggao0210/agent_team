---
name: start-frontend
description: Start, restart, check, or stop the Agent Team React + Vite frontend (web/), either standalone in Browser Demo mode without a backend or proxied to a local/Azure backend API. Use when asked to run or stop only the frontend/UI in this repository.
---

# Start Agent Team Frontend (`web/`)

Start or manage only the React + TypeScript + Vite frontend in `web/`.

## Common Modes

1. **Simulate mode (demo data in browser cache, no backend needed):**
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Simulate
   ```

2. **Local mode (proxied to local backend at `http://localhost:5080`):**
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Local -Target frontend
   ```

3. **Remote mode (pointing directly to a deployed Azure backend URL):**
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Remote -Target frontend -RemoteApiUrl "https://<your-backend-app>.azurecontainerapps.io/api"
   ```

4. **Check status or stop frontend:**
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action status
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action stop -Target frontend
   ```

## Notes

- Verify readiness at `http://localhost:<FrontendPort>/` and report the URL, PID, and active UI mode (`Simulate`, `Local`, or `Remote`).
- Install packages (`npm install` in `web/`) only if `web/node_modules` is missing.

## Example Prompts

- *"Start frontend in Simulate mode"*
- *"Start frontend in Local mode"*
- *"Start frontend in Remote mode pointing to Azure"*
- *"Stop frontend"*
