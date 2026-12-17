---
name: start-backend
description: Start, restart, inspect, or stop the Agent Team .NET 10 ASP.NET Core backend (backend/src/AgentTeam.Api) with Local resources, Azure resources, or hybrid per-resource overrides, and with Simulated or real agency copilot execution mode. Use when asked to run or switch modes on the backend API in this repository.
---

# Start Agent Team Backend (`backend/src/AgentTeam.Api`)

Start or manage only the ASP.NET Core MVP backend and verify active providers via `/api/health` and `/api/providers`.

## Common Modes

1. **Local mode (SQLite + Local Filesystem, clean empty team — no demo agents):**
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Local -Target backend -RunnerMode Simulated
   ```

2. **Local mode + Real `agency copilot` execution:**
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Local -Target backend -RunnerMode AgencyCopilot
   ```

3. **Remote mode (Azure PostgreSQL, Blob Storage, Key Vault, Service Bus):**
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Remote -Target backend -RunnerMode AgencyCopilot
   ```
   Requires Azure settings in `backend/src/AgentTeam.Api/appsettings.Azure.json` or env vars:
   - `AzureResources__Postgres__ConnectionString` (plus `AzureResources__Postgres__UseManagedIdentity`)
   - `AzureResources__BlobStorage__ServiceUri` (or `ConnectionString`)
   - `AzureResources__KeyVault__VaultUri`
   - `AzureResources__ServiceBus__FullyQualifiedNamespace` (or `ConnectionString`)

4. **Hybrid per-resource switching** *(mix Local and Azure per resource)*:
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Local -Target backend -Storage Azure -RunnerMode AgencyCopilot
   ```
   Individual override flags: `-Database`, `-Storage`, `-Secrets`, `-EventBus` (each accepts `Local` or `Azure`).

5. **Custom port or isolated local SQLite data folder:**
   ```powershell
   .\.github\skills\start-agent-team\scripts\manage-dev.ps1 -Action start -Mode Local -Target backend -BackendPort 5085 -DataDir "$env:TEMP\agent-team-scratch"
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

- *"Start backend in Local mode"*
- *"Start backend in Local mode with real agency copilot"*
- *"Start backend in Remote (Azure) mode"*
- *"Start backend with local SQLite and Azure Blob Storage"*
- *"Check backend status and active providers"*
- *"Stop backend"*
