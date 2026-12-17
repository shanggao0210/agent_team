---
name: start-agent-team
description: Start, restart, inspect, or stop the Agent Team frontend, backend, or full stack in any combination of Local resources, Azure resources, hybrid per-resource overrides, Simulated mode, or real agency copilot execution mode. Use when asked to launch, run, switch modes, check status, or stop the Agent Team app in this repository.
---

# Start Agent Team (Full Stack & Mode Switcher)

Use the project launcher script `.github/skills/start-agent-team/scripts/manage-dev.ps1` to start, switch modes, check status, or stop the Agent Team frontend (`web/`) and/or backend (`backend/src/AgentTeam.Api`).

## The Three Application Modes

| Mode | Storage & Persistence | Initial Data | Command |
|---|---|---|---|
| **Simulate** | Browser cache (`localStorage`), no backend needed | Demo agents (`Maya`, `Liam`, `Sam`) & demo runs | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Simulate` |
| **Local** | Local SQLite DB + Local Filesystem via backend (survives browser refresh & restart) | Clean team (zero demo agents; default runtimes ready) | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Local -RunnerMode AgencyCopilot` *(or `-RunnerMode Simulated`)* |
| **Remote** | Azure resources (PostgreSQL, Blob Storage, Key Vault, Service Bus) | Clean team stored in Azure | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Remote -RunnerMode AgencyCopilot` |

You can also switch between **Simulate**, **Local**, and **Remote** directly in the sidebar mode switcher.

## Additional Commands

| Goal | Command |
|---|---|
| **Hybrid — Local SQLite + Azure Blob Storage** | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Local -Storage Azure` |
| **Remote frontend pointing to deployed Azure API** | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Remote -Target frontend -RemoteApiUrl "https://<api>.azurecontainerapps.io/api"` |
| **Backend only (Local, clean SQLite)** | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Local -Target backend` |
| **Check live status & active providers** | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action status` |
| **Stop running frontend/backend** | `.\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action stop -Target all` |

## Parameters

- `-Action`: `start` | `restart` | `status` | `stop` (default: `start`)
- `-Mode`: `Simulate` | `Local` | `Remote` (default: `Local`)
- `-Target`: `all` | `frontend` | `backend` (default: `all`; automatically `frontend` when `-Mode Simulate`)
- Per-resource overrides *(each `Local` or `Azure`)*: `-ResourceMode`, `-Database`, `-Storage`, `-Secrets`, `-EventBus`
- `-RunnerMode`: `Simulated` (safe zero-cost simulation) | `AgencyCopilot` (real local `agency copilot` execution)
- `-RemoteApiUrl`: deployed Azure API URL for `-Mode Remote`
- `-BackendPort` (default `5080`), `-FrontendPort` (default `5173`), `-DataDir`, `-SeedDemoData`, `-NoBuild`, `-BypassViteLock`

## Execution Rules

1. Confirm which of the 3 modes the user wants (**Simulate**, **Local**, or **Remote**) and whether to use `Simulated` or `AgencyCopilot` runner execution. Default to `-Mode Local -RunnerMode Simulated` if unspecified.
2. When using `-Mode Remote` or any `Azure` override, verify that `AzureResources__*` environment variables or `backend/src/AgentTeam.Api/appsettings.Azure.json` are configured before launching, and never print secrets.
3. Run the script from the repository root. Logs and PID state are stored under `$env:TEMP\agent-team-dev\`.
4. To stop services later, use `-Action stop` (never kill processes by generic name like `dotnet` or `node`).

## Example Prompts

- *"Start Agent Team in Simulate mode"*
- *"Start Agent Team in Local mode"*
- *"Start Agent Team in Local mode with real agency copilot"*
- *"Start Agent Team in Remote mode (Azure)"*
- *"Start with local SQLite and Azure Blob Storage"*
- *"Check Agent Team dev status"*
- *"Stop frontend and backend"*
