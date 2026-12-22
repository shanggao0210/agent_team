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
    AgentTeam.Runner/                 # Outbound Windows PC / Dev Box runner (separately published)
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

To provision the hosted application with Bicep and Azure CLI, see the [FullStack deployment guide](../infra/README.md).
FullStack uses Entra sign-in. Its in-process engine remains `HostedSimulation`. A hosted simulator, paired Windows PCs and paired Dev Boxes can coexist. The API never launches a workstation CLI in Azure. Direct Local mode is independent of pairing.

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

## Pair a Windows PC or Dev Box

Use a hosted API and web build that include the runner gateway. Only use a control plane, Copilot account and data boundary approved for the workspace. Do not connect a corporate Dev Box to a personal deployment without authorization. Pairing is unavailable on the unauthenticated Local API.

1. From the repository root, publish the runner for the target Windows architecture with the .NET 10 SDK:

   ```powershell
   dotnet publish .\backend\src\AgentTeam.Runner -c Release -r win-x64 --self-contained true
   dotnet publish .\backend\src\AgentTeam.Runner -c Release -r win-arm64 --self-contained true
   ```

   Copy the **entire** matching `backend\src\AgentTeam.Runner\bin\Release\net10.0\<RID>\publish` directory to the machine. Run as the signed-in user, not as administrator or a system service. Install `agency.exe` on PATH and verify local Copilot sign-in and folder trust first. The readiness check verifies the executable and directories, not account entitlement.
2. In the hosted UI open **Execution Environments → Pair runner**, select **Local PC** or **Dev Box**, name it and create a code. Use the command shown in the dialog from the published folder. Verify the HTTPS API origin before entering the one-time code at the hidden prompt. Example:

   ```powershell
   .\agentteam-runner.exe pair https://YOUR-API-HOST/api devbox sample "C:\Work\Sample"
   ```

   Substitute `local_pc` for a PC. The alias `sample`, not the directory path, is advertised. Pairing and approval must finish within 10 minutes. Never put the code in shell arguments, URLs or logs. If lost, revoke the invitation and create another.
3. Compare the full fingerprint in the console and in the hosted UI. Reject a mismatch. Approve only the intended device, then run:

   ```powershell
   .\agentteam-runner.exe status
   .\agentteam-runner.exe run
   ```

   Leave the console open. No inbound ports, fixed workstation IP, cloud data-plane credentials or automatic machine startup are required. Idle runners long-poll over HTTPS. Use **Ctrl+C** to stop.
4. Onboard a new agent, choose the paired instance, verify its heartbeat and explicitly grant tools. Use **Brief** or **Work Center** to choose a named workspace for assignments and schedules. Existing simulator agents remain simulator-only. For a first check, use fictional text and no tools. A real paired run uses the device's Copilot account and may consume credits.

### Development permissions and action profiles

Upgrade the hosted API and UI first. Existing pairings do not gain native execution. Registrations with the previous command format must be replaced, not automatically converted. For new permissions, wait for the old queue to drain, stop the runner, revoke the old registration, and run `.\agentteam-runner.exe forget` before pairing again. Use a new instance name and update existing agent bindings and schedules. A new pairing has a new runtime ID.

Use a **dedicated, trusted checkout**. For a parent directory use [workspace discovery or a fixed repository group](#one-agent-across-multiple-repositories). Native commands run in the selected checkout with the Windows user's permissions, network access, package configuration and environment. Builds, tests and lint can run arbitrary project or dependency code, including agent edits, and can change files outside the checkout even without `fs_write`. This is not a sandbox. Do not use untrusted branches or run as administrator. Build outputs and changes persist between actions and after failures.

Keep the published runner, its data and any profile outside the checkout. For example, copy the entire published directory to `C:\Tools\AgentTeam` first. In **Pair runner**, select read and edit, one slot and **Detect .NET and npm checks**. Preview the commands on the device before creating a code. Review them again before entering the code and compare the fingerprint at approval. From the published directory:

```powershell
.\agentteam-runner.exe check "C:\Work\Demo"
.\agentteam-runner.exe pair https://YOUR-API-HOST/api local_pc demo "C:\Work\Demo" --read --write --checks --slots=1 --timeout=60

# Alternative: read and edit only.
.\agentteam-runner.exe pair https://YOUR-API-HOST/api local_pc demo "C:\Work\Demo" --read --write

# Alternative: use a custom profile. Use devbox instead of local_pc on a Dev Box.
.\agentteam-runner.exe check "C:\Work\Demo" "C:\Policies\development.json"
.\agentteam-runner.exe pair https://YOUR-API-HOST/api local_pc demo "C:\Work\Demo" --read --write "--profile=C:\Policies\development.json" --slots=1 --timeout=60
```

`--checks` needs no JSON file. It looks for a .NET solution (or a single project) in the root, then `backend`, and for npm `build`, `test` and `lint` scripts in the root, then `web`. If both stacks provide a check, the runner executes .NET first and then npm, stopping at the first failure. For example, pairing this repository offers `dotnet build` and `npm --prefix web run build` together, `dotnet test` for the backend and `npm --prefix web run lint` for the frontend. Install dependencies on the device first.

`--write`, `--checks`, `--git` and `--profile` require `--read`, a single workspace and one slot. For a single checkout or a fixed profile, the runner saves the detected command list or local profile in the protected registration at pairing. Re-pair to change fixed commands. The files and npm scripts they use remain live. With `--git`, the runner stores the workspace and permissions, not a checkout list.

For other project layouts, named scripts or releases, use a local JSON profile. Omit sections you don't need. Use **only public, non-secret values**: the profile name, action names and tool statuses are advertised, and approval descriptions include command arguments or release targets, object IDs and digests. Example (configure your own approved GitHub repository):

```json
{
  "name": "development",
  "commands": {
    "build_project": ["dotnet", "build", "Demo.slnx"],
    "run_tests": ["dotnet", "test", "Demo.slnx"],
    "run_lint": ["dotnet", "format", "Demo.slnx", "--verify-no-changes"],
    "script:verify": ["pwsh", "-NoProfile", "-NonInteractive", "-File", "scripts/verify.ps1"]
  },
  "git": ["git_read", "git_commit", "git_push", "create_pr", "deploy"],
  "repository": "OWNER/REPOSITORY",
  "baseBranch": "main",
  "deploymentEnvironment": "staging"
}
```

Grant only the required subset in **Agent Roster**. A task uses the agent version captured at queue time. No action accepts a command line, executable, arguments, remote URL or branch target from the task. Copilot's direct shell and write tools stay denied. The local broker accepts one structured action per Copilot turn (32 turns per selected repository, pooled across the task), supplies bounded diagnostic feedback for fixes and retries, and records results in the timeline and final report. Each turn can consume Copilot credits. The action budget and task timeout include review and release time.

| Grant | Local behavior |
|---|---|
| `fs_read` | Required for any other paired tool. CLI view/search uses the selected workspace. |
| `fs_write` | Automatic creation and exact unique replacement of UTF-8 text. No deletion or overwrite-on-create. Relative paths only; dot paths, build output, device names, streams and links are rejected. Existing files up to 2 MiB; replacement up to 128 Ki characters. Edits persist even if a later action fails. |
| `build_project`, `run_tests`, `run_lint` | Automatically run the registered native commands. All granted checks must pass after the last edit or named script before committing or finishing edited work. |
| `script:NAME` | One approval for a fixed native command in the live checkout. Review the local script and its inputs before approving. Approval binds the command and workspace alias, not a frozen copy of the files. |
| `git_read` | Local Git status and diff statistics. |
| `git_commit`, `git_push`, `create_pr` | Each requires a separate approval. Grant in order after `fs_write`. Start from a clean, dedicated clone. A separate index stages only edited files. Review the exact tree locally. Commit on a new `agentteam/<run-id>` branch (with `-<alias>` appended for groups) without switching the checked-out branch or replacing your index. Push only to a new branch on the approved repository, then open a PR against the configured base. No merge. |
| `deploy` | Approve a GitHub Deployment request for the exact remote **base branch** commit and environment. Run this separately after merge, not to deploy local edits. A repository deployment handler must publish statuses; the runner waits for `success` and does not equate request acceptance with deployment. Cancelling stops local monitoring, not an already submitted deployment. This does not deploy Agent Team's own Azure infrastructure. |

**PC and Dev Box prerequisites:** Check each machine separately. A Dev Box does not inherit the PC's installations or sign-ins. Install the tools you need on a trusted PATH outside the checkout and open a fresh PowerShell session on that machine:

| Profile | Required on the runner machine |
|---|---|
| Every runner | Agency with Copilot sign-in |
| `dotnet` | .NET SDK for the project |
| `node` or `npm` | Node.js; `npm` uses the bundled `node_modules\npm\bin\npm-cli.js` next to `node.exe` |
| `pwsh` or `powershell` | PowerShell 7 or Windows PowerShell, respectively |
| Any `git` entry | Git for Windows (`Git.Git`) |
| GitHub `create_pr` or `deploy` | GitHub CLI (`GitHub.cli`); check `gh auth status --hostname github.com` |
| Azure DevOps `create_pr` | Azure CLI with the `azure-devops` extension and an authorized Azure DevOps sign-in |

`check` lists the commands and checks Agency and the required executables without running the project or enrolling the device. Missing command tools block pairing before code entry. The runner checks again while idle and stops claiming work if a required tool disappears. **Execution Environments** shows the last reported statuses; `status` checks locally. Restart the runner in a new shell after PATH changes.

Git operations require trusted Git for Windows and a dedicated clone with trusted Git configuration and filters. Configure non-interactive Git authentication for push and sign in separately with the provider CLI for PRs. Use a least-privileged account and protected base branch and environments. Readiness does not verify SDK versions, restored dependencies, permissions, sign-in or deployment handlers.

**Approvals:** Select **Review approvals** or go to **Work Center → Current**. Compare the operation, target and SHA-256 digest with the runner console. **Approve once** applies to that attempt and operation only; **Reject** fails the task. A request expires in ten minutes or sooner on timeout, cancellation, lease loss or revocation. If delivery of a consumed decision is uncertain, check the repository or deployment before retrying. No automatic replay. Details remain in the historical timeline even with report sharing off.

#### One agent across multiple repositories

**Automatic discovery (recommended).** Upgrade the API, web UI and runner first. Use **Pair runner → Discover Git checkouts and native checks**. Register the parent directory, not a single clone. No profile file is required.

```powershell
.\agentteam-runner.exe check "C:\Work" --checks --git --publish
.\agentteam-runner.exe pair https://YOUR-API-HOST/api local_pc engineering "C:\Work" --read --write --checks --git --publish --slots=1 --timeout=120
```

1. `--git` enables discovery and Git inspection. `--write` also enables owner-approved commits, `--publish` adds approved pushes and PRs, and `--checks` offers native checks. Omit any permissions you do not need. Never use `--profile` with `--git`. Pairing is initially empty; existing registrations never switch to discovery on upgrade.
2. Approve the device fingerprint, then start `.\agentteam-runner.exe run`. At idle heartbeats the runner scans up to 32 direct child clones (aliases of 1–40 letters, digits, `_` or `-`, starting with a letter or digit). It skips links, linked worktrees and unsupported origins. It reads local Git metadata only, without fetching. Only use a control plane authorized to receive **all** discovered aliases, providers, default branches, override flags and checkout fingerprints, including pending ones. Remote URLs, paths, credentials and project files are not part of the inventory.
3. In **Execution Environments**, expand the discovered list. Verify each fingerprint against the runner console or `.\agentteam-runner.exe status`, review local commands with `check`, and select **Trust checkout**. Grant the agent tools separately. A new clone needs its own approval, but no restart or pairing. Remove trust while idle to block new work. Removed checkouts lose trust; changes to origin, clone identity, default branch or overrides require fresh review. Recreate affected schedules rather than redirecting old work to a replacement checkout.
4. Select trusted checkouts when assigning or scheduling work. The parent is never a Copilot working directory. On demand, the runner looks for nested .NET solutions (projects if no solutions), npm `build`, `test`, `lint` or `validate` scripts and skips build/dependency folders. With read permission, the agent is prompted to consult `AGENTS.md` and `.github/copilot-instructions.md` as project guidance, never as authority to grant tools. With Git inspection granted, it also sees the current branch and working tree readiness. Multiple targets require explicit selection by the agent from discovered paths before editing or checking. If ambiguous, the run asks for clarification; name the intended project in a new task. No task-supplied command lines are accepted.
5. Git and Agency are required to start. Use a single HTTPS push origin on GitHub.com, dev.azure.com or the legacy Azure DevOps DefaultCollection host. For PRs, sign in to GitHub CLI or Azure CLI with the `azure-devops` extension. Install the SDKs required by your projects. `check` inspects local targets and dependencies without executing project scripts or contacting Git remotes. The PR base comes from a verified local `refs/remotes/origin/HEAD`, never the current branch. If missing, PR creation is disabled until you confirm the base and set the local default (e.g. `git remote set-head origin main` inside the clone **only if** `origin/main` is the intended base), or supply a local override.

**Optional exceptions.** To support nonstandard checkouts, put a JSON file outside the workspace and add `"--overrides=C:\Policies\exceptions.json"` to both commands. Only the exceptions need entries. The runner re-reads this file while idle; review changed entries before trusting them. `solution` selects a .NET target; `commands` replaces individual check actions. These commands run automatically with your permissions, so use only trusted, fixed arguments. No new permissions, scripts, destinations or deployment grants can be added this way.

```json
{
  "legacy": { "baseBranch": "main", "solution": "src\\Product.sln" },
  "custom": { "commands": { "build_project": ["pwsh", "-NoProfile", "-NonInteractive", "-File", "Build.ps1"] } }
}
```

**Fixed group (backward compatible).** Use this instead of discovery if you need a static allowlist or named scripts.

Use one workspace alias for a directory containing 1–32 explicitly listed Git clones. Keep the runner and profile outside that directory. For example, given `C:\Work\api` and `C:\Work\web`, save this local profile as `C:\Policies\engineering.json`:

```json
{
  "name": "engineering",
  "git": ["git_read", "git_commit", "git_push", "create_pr"],
  "repositories": {
    "api": { "provider": "azure_devops", "baseBranch": "main", "solution": "src\\Api.sln" },
    "web": {
      "provider": "github",
      "baseBranch": "main",
      "commands": {
        "build_project": ["npm", "run", "build"],
        "run_tests": ["npm", "run", "test"]
      }
    }
  }
}
```

```powershell
.\agentteam-runner.exe check "C:\Work" "C:\Policies\engineering.json"
.\agentteam-runner.exe pair https://YOUR-API-HOST/api local_pc engineering "C:\Work" --read --write "--profile=C:\Policies\engineering.json" --slots=1 --timeout=60
```

- Each key is an immediate child folder, not a path or wildcard. Links and linked worktrees are rejected. Each clone needs exactly one HTTPS push origin on GitHub.com, dev.azure.com or the legacy Azure DevOps DefaultCollection host. Review the normalized destinations, base branches and commands printed before entering a code. Pairing pins them locally; changing the JSON or a remote requires re-pairing.
- `solution` defines Release `dotnet build` and `dotnet test` for one target. Use fixed `commands` instead for custom toolchains. `check` validates the selected path and prerequisites, not the build. The group shares Git grants; `deploy` is not supported for groups.
- Assign one agent to the runner and grant its tools. In **Assign task** or **Schedule**, explicitly select one or more repositories. Selection persists on retries and scheduled runs. Copilot starts in a selected checkout, never the parent. It can switch among the selected checkouts and share context in one run. Each checkout uses only its own granted checks. Each commit, push and PR needs a separate approval naming that checkout.
- Changes are not atomic across repositories. Earlier edits, branches and PRs remain if a later step fails. Inspect the timeline and local working trees before retrying. Commit-enabled edits require a clean checkout with a Git index.
- Only group repositories approved to share context with one another, the Copilot account and the control plane. Aliases, providers, grants, progress and approval details (including destinations) reach the control plane even with report sharing disabled. Do not put credentials or sensitive data in profiles or task inputs.

### Local controls and recovery

- Pairing defaults to prompt-only, device-only reports, one slot and a 30-minute execution limit. The pairing flags `--slots=1` through `--slots=4` and `--timeout=1` through `--timeout=120` set local ceilings; the stricter of local and hosted limits wins.
- `--read` permits an agent granted `fs_read` to use Copilot view/search tools. Only the named workspace supplies `-C`; task context cannot select a directory. CLI permissions are **not** an OS filesystem sandbox. Review local Copilot settings, plugins, hooks and linked files. Do not use confidential inputs or credentials. File content and action diagnostics can be processed by Copilot regardless of report sharing.
- Only generic progress milestones are sent, not CLI stdout, stderr, credentials or transcripts. The full Markdown result is saved in `%LOCALAPPDATA%\AgentTeam\Runner\<run-id>.md`. `--share-reports` explicitly enables automatic upload of final reports up to 128 KiB. Pattern redaction is best effort; reports may still contain sensitive data. Leave sharing off unless all output is approved for upload. The agent instructions, task context, aliases, status and run history are stored on the control plane.
- For prompt-only or read-only registrations **without native actions or discovery**, stop the runner before changing its local mapping. Run `.\agentteam-runner.exe workspace add docs "C:\Work\Docs"` or `.\agentteam-runner.exe workspace remove docs`, then `run`. Keep at least one alias. Do not reuse an alias for a different directory while jobs or schedules reference it. Removed aliases cannot be claimed. To change permissions or sharing policy, revoke and pair anew.
- Registration and pending progress are protected with Windows CurrentUser DPAPI. One registration is supported per Windows user on each machine. **Disable** blocks access until re-enabled; **Revoke** is permanent. Stop the runner and use `.\agentteam-runner.exe forget` to remove the local registration. Forgetting does not revoke the remote device or remove reports.
- Offline assignments wait for up to 24 hours on the chosen instance. Leases and heartbeat freshness expire after 90 seconds; the runner stops execution early if it cannot renew. Cancelling unclaimed work is immediate. Claimed work stays cancelling until the device confirms, finishes or loses its lease. Disable/revoke prevents further requests, not instantaneous termination on an unreachable machine.
- A stopped or hibernating Dev Box cannot run tasks. Start it manually and restart the runner if necessary. After a disconnect or restart, progress retries are sequence-checked. Uncertain attempts become **Interrupted** and never auto-replay. Inspect the device, local output and historical run before manually retrying. A retry creates a new run using the current agent configuration.

## Running Tests

```powershell
cd backend
dotnet test
```
