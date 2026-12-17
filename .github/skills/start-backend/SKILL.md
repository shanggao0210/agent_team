---
name: start-backend
description: Start, restart, inspect, or stop the Agent Team .NET 10 ASP.NET Core backend (backend/src/AgentTeam.Api) with Local resources, Azure resources, or hybrid per-resource overrides, and with Simulated or real agency copilot execution mode. Use when asked to run or switch modes on the backend API in this repository.
---

# Start Agent Team Backend (`backend/src/AgentTeam.Api`)

Start or manage only the ASP.NET Core MVP backend and verify active providers via `/api/health` and `/api/providers`.

## Common Modes

1. **Local resources + Simulated mode** *(zero external deps, safe testing)*:
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Target backend -ResourceMode Local -RunnerMode Simulated
   ```

2. **Local resources + Real `agency copilot` mode** *(without simulate mode)*:
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Target backend -ResourceMode Local -RunnerMode AgencyCopilot
   ```

3. **Azure resources + Real `agency copilot` mode**:
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Target backend -ResourceMode Azure -RunnerMode AgencyCopilot
   ```
   Requires Azure settings in `backend/src/AgentTeam.Api/appsettings.Azure.json` or env vars:
   - `AzureResources__Postgres__ConnectionString` (plus `AzureResources__Postgres__UseManagedIdentity`)
   - `AzureResources__BlobStorage__ServiceUri` (or `ConnectionString`)
   - `AzureResources__KeyVault__VaultUri`
   - `AzureResources__ServiceBus__FullyQualifiedNamespace` (or `ConnectionString`)

4. **Hybrid per-resource switching** *(mix Local and Azure per resource)*:
   ```powershell
   # Example: Local SQLite DB + Azure Blob Storage, real agency copilot runner
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Target backend -ResourceMode Local -Storage Azure -RunnerMode AgencyCopilot
   ```
   Individual override flags: `-Database`, `-Storage`, `-Secrets`, `-EventBus` (each accepts `Local` or `Azure`).

5. **Custom port or isolated local SQLite data folder:**
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Target backend -BackendPort 5085 -DataDir "$env:TEMP\agent-team-scratch"
   ```

6. **Check status or stop backend:**
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action status
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action stop -Target backend
   ```

## Verification Checklist

After starting, confirm `/api/providers` reports the exact expected combination:
- `defaultMode`: `Local` or `Azure`
- `database`: `Local SQLite (...)` or `Azure Database for PostgreSQL`
- `storage`: `Local Filesystem (...)` or `Azure Blob Storage (...)`
- `secrets`: `Local Secret Store (...)` or `Azure Key Vault`
- `eventBus`: `Local In-Memory Event Bus` or `Azure Service Bus (...)`
- `runnerExecutionMode`: `Simulated` or `AgencyCopilot`

## Example Prompts

- *"Start backend with local resources and simulate mode"*
- *"Start backend without simulate mode (real agency copilot) using local resources"*
- *"Start backend with Azure resources"*
- *"Start backend with local SQLite and Azure Blob Storage"*
- *"Check backend status and active providers"*
- *"Stop backend"*
