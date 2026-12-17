---
name: start-agent-team
description: Start, restart, inspect, or stop the Agent Team frontend, backend, or full stack in any combination of Local resources, Azure resources, hybrid per-resource overrides, Simulated mode, or real agency copilot execution mode. Use when asked to launch, run, switch modes, check status, or stop the Agent Team app in this repository.
---

# Start Agent Team (Full Stack & Mode Switcher)

Use the project launcher script `.github/skills/start-agent-team/scripts/manage-dev.ps1` to start, switch modes, check status, or stop the Agent Team frontend (`web/`) and/or backend (`backend/src/AgentTeam.Api`).

## Quick Mode Matrix

| Goal | Command |
|---|---|
| **Full stack — Local resources + Simulated mode** *(default)* | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Target all -ResourceMode Local -RunnerMode Simulated` |
| **Full stack — Local resources + Real `agency copilot` (no simulate)** | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Target all -ResourceMode Local -RunnerMode AgencyCopilot` |
| **Full stack — Azure resources + Real `agency copilot`** | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Target all -ResourceMode Azure -RunnerMode AgencyCopilot` |
| **Full stack — Azure resources + Simulated mode** | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Target all -ResourceMode Azure -RunnerMode Simulated` |
| **Hybrid — Local SQLite + Azure Blob Storage** | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Target all -ResourceMode Local -Storage Azure` |
| **Frontend only (Browser Demo mode, no backend)** | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Target frontend` |
| **Backend only** | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Target backend -ResourceMode Local -RunnerMode Simulated` |
| **Check live status & active providers** | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action status` |
| **Stop running frontend/backend** | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action stop -Target all` |

## Parameters

- `-Action`: `start` | `restart` | `status` | `stop` (default: `start`)
- `-Target`: `all` | `frontend` | `backend` (default: `all`)
- `-ResourceMode`: `Local` (SQLite + Local Filesystem + Local Secrets + In-Memory Bus) | `Azure` (PostgreSQL + Blob Storage + Key Vault + Service Bus)
- Per-resource overrides *(each `Local` or `Azure`, overrides `-ResourceMode`)*:
  - `-Database`
  - `-Storage`
  - `-Secrets`
  - `-EventBus`
- `-RunnerMode`: `Simulated` (safe zero-cost simulation) | `AgencyCopilot` (real local `agency copilot` subprocess execution)
- `-BackendPort` (default `5080`), `-FrontendPort` (default `5173`), `-DataDir` (optional custom SQLite/artifacts folder), `-NoBuild` (skip dotnet rebuild)

## Execution Rules

1. Always confirm which combination the user requested (frontend only vs backend only vs both; `Local` vs `Azure` vs hybrid resources; `Simulated` vs `AgencyCopilot` runner). If unspecified, default to `-Target all -ResourceMode Local -RunnerMode Simulated`.
2. When any resource is set to `Azure`, verify that the corresponding `AzureResources__*` environment variables or `backend/src/AgentTeam.Api/appsettings.Azure.json` values are configured before launching, and never print secrets.
3. Run the script from the repository root. The script automatically starts the detached process(es), waits for HTTP readiness (`/api/health` and frontend `/`), prints PIDs, URLs, active provider summary (`/api/providers`), and log file paths under `$env:TEMP\agent-team-dev\`.
4. To stop services later, use `-Action stop` (never kill processes by generic name like `dotnet` or `node`).

## Example Prompts

- *"Start frontend and backend with local resources and simulate mode"*
- *"Start full stack with local resources and real agency copilot (no simulate mode)"*
- *"Start full stack with Azure resources"*
- *"Start the app with local SQLite and Azure Blob Storage"*
- *"Restart backend without simulate mode"*
- *"Check Agent Team dev status"*
- *"Stop frontend and backend"*
