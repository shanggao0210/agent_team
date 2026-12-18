# Agent Team — MVP Backend (.NET 10 / ASP.NET Core)

Provider-abstracted control-plane backend designed to run **100% locally** on day one and switch cleanly to **Azure resources** globally or per resource without changing domain/orchestration code.

## Project & Folder Separation

```text
backend/
  AgentTeam.slnx
  src/
    AgentTeam.Core/                   # Provider-agnostic domain models, contracts, orchestrator, scheduler
    AgentTeam.Infrastructure.Local/   # Local resources: SQLite DB, Local Filesystem, Local Secrets, In-Memory Bus, Local PC Runner (Simulated + agency copilot)
    AgentTeam.Infrastructure.Azure/   # Azure resources: Azure Database for PostgreSQL, Azure Blob Storage, Azure Key Vault, Azure Service Bus
    AgentTeam.Api/                    # ASP.NET Core Minimal API, SSE event stream, and provider composition switchboard
  tests/
    AgentTeam.Tests/                  # xUnit tests covering provider switching, persistence, pinning, cancellation, versioning
```

## Resource Abstraction Matrix

| Resource Contract | Local Implementation (`AgentTeam.Infrastructure.Local`) | Azure Implementation (`AgentTeam.Infrastructure.Azure`) |
|---|---|---|
| `IDataStore` | `SqliteDataStore` (`./data/agent-team.db`, WAL mode) | `AzurePostgresDataStore` (`Npgsql`, JSONB, Entra ID / connection string) |
| `IArtifactStorage` | `LocalFileArtifactStorage` (`./data/artifacts/`) | `AzureBlobArtifactStorage` (`Azure.Storage.Blobs`, Managed Identity / connection string) |
| `ISecretProvider` | `LocalFileSecretProvider` (Env vars + `./data/secrets.json`) | `AzureKeyVaultSecretProvider` (`Azure.Security.KeyVault.Secrets`, `DefaultAzureCredential`) |
| `IEventBus` | `InMemoryEventBus` (`System.Threading.Channels`) | `AzureServiceBusEventBus` (`Azure.Messaging.ServiceBus` Topic/Subscription) |

## Running Locally (Zero Cloud Resources)

```powershell
cd backend
dotnet run --project src/AgentTeam.Api
```

- Listens on `http://localhost:5080`
- Stores durable state in `backend/src/AgentTeam.Api/data/agent-team.db` and artifacts in `backend/src/AgentTeam.Api/data/artifacts/`
- Inspect active providers at `GET http://localhost:5080/api/providers`

### Enabling Real `agency copilot` Local Execution

By default `Runner:ExecutionMode` is `Simulated` (safe zero-cost step-by-step execution persisted through the real SQLite DB, local artifact files, and SSE bus). To spawn the real `agency copilot` CLI per run:

```powershell
$env:Runner__ExecutionMode = "AgencyCopilot"
dotnet run --project src/AgentTeam.Api
```

## Switching to Azure Resources

To provision resources with Bicep and Azure CLI, see the [DataOnly and FullStack deployment guide](../infra/README.md).
Use DataOnly to keep real `agency copilot` execution on your PC. FullStack uses Entra sign-in and an opt-in hosted simulator, not a connection to your PC.

Switch **all resources at once** via `ASPNETCORE_ENVIRONMENT=Azure` (loads `appsettings.Azure.json`) or environment variable:

```powershell
$env:Resources__Mode = "Azure"
```

Or **mix and match per resource** (e.g., local SQLite DB + Azure Blob Storage):

```powershell
$env:Resources__Mode = "Local"
$env:Resources__Storage = "Azure"
$env:AzureResources__BlobStorage__ServiceUri = "https://<account>.blob.core.windows.net"
```

## Running Tests

```powershell
cd backend
dotnet test
```
