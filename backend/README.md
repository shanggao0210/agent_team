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

## V2.3: Delegated paired runners

**New paired Windows PCs default to Delegated.** Dev Boxes default to Managed. Choose either explicitly in **Execution Environments** or use `--mode=delegated` or `--mode=managed` when pairing. Existing registrations stay managed until upgraded. This does not change the direct Local API launcher, simulators or the separate, tool-free Ask Agent synthesis session.

Delegated runs use one slot, one fresh Agency Copilot ACP session per attempt and the signed-in Windows user's local tools, Skills, instructions and MCP configuration. Use `run` without `--restricted`, `--capabilities` or JSONL. Review local configuration and trust first. Real availability depends on the installed CLI, folder trust, enterprise policy and downstream sign-in. A heartbeat is not proof that a particular integration works. No external chat, mailbox, project or tool inventory is required in Agent Team.

**Every agent using the runner shares its underlying account access.** A registered directory or temporary scratch folder is a starting point, not a sandbox. Local tools can modify live files or external systems. Task instructions, legacy managed grants, checkout trust, temporary Git worktrees and the managed gateway do not limit delegated tools. Use Managed mode or a separate restricted account when you need those boundaries.

### Work Center automation

The delegated pairing wizard proposes **Work Center** (`--mode=delegated --work-center`). Existing registrations and commands without that flag keep their previous policies. The hosted owner and the device must both select this profile. It applies to every agent on that runner.

- **Routine work:** only matching Copilot tool-start and permission events from the same prompt qualify. The runner checks the operation, arguments and location before allowing a supported local read/search or creation of a new `.txt` or `.md` scratch note. The **standard** MCP policy limits automation to known Azure Boards reads on trusted local `azure-devops`, `azureDevOps` or `ado` integrations. Review their configuration before enabling this mode. A name, text description or generic `other` classification alone is not sufficient.
- **Action-based Azure Boards tools:** `wit_work_item` (`get`, `get_batch`, `get_type`, `list_comments`, `list_revisions`) and `wit_query` (`wiql` SELECT or `get` by saved query GUID with optional `expand`) can arrive as `other` in ACP. For supported argument shapes the runner checks the last 256 KiB of the current local Copilot session's `events.jsonl` for a matching pending, explicitly read-only MCP permission. It waits up to one second for the entry. Missing, ambiguous or conflicting evidence falls back to owner review. Session records and query text are not uploaded. PowerShell still requires review, even when processing query results.
- **All MCP integrations (local opt-in):** stop the idle Work Center runner after pending deliveries finish. Run `.\agentteam-runner.exe mcp-reads all`, check `.\agentteam-runner.exe status`, then restart with `.\agentteam-runner.exe run`. This trusts **every current and future MCP integration loaded by local Copilot** to classify its own reads honestly. Review the integrations first. The policy applies to all agents on that device and survives restarts. Use `mcp-reads standard` while stopped to revert. No re-pairing, changes to report sharing, or changes to managed or classic delegated mode are required.
- **What qualifies in all mode:** the initial local session inventory (within the first 2 MiB) must identify the MCP tool and server. Copilot must allow host auto-approval and explicitly mark the pending call read-only. Its prompt and permission records must match the ACP call, arguments and session. This covers new tools and actions such as `wit_query.get_results` without adding per-action grants. Only that call is approved, never subsequent calls by association. Read-only is an integration declaration, not a sandbox or a guarantee against a dishonest server. Missing or conflicting evidence requires review.
- **Exceptions:** in **Work Center → Active**, review the operation, reason and redacted target or command preview. The SHA-256 digest is under **Verification details**. Shell commands, external changes, destructive operations, unknown tools and unmatched requests need a decision when Copilot asks. Previews omit bodies, diffs and unrecognized fields; reject unclear requests. Local policy can already allow or deny operations without contacting Agent Team. No permanent allow option is used. Rejection, ten-minute expiry, cancellation, invalid options and lost permits stop the operation.
- **Results:** enable full redacted reports in **Agent Roster → Edit** for existing agents. New agents on this profile start with the option selected; copies start without consent. In **Assign task** or **Schedule**, clear **Store the full redacted report in Work Center** for private work. **History** shows shared scratch and workspace reports, including blockers and failure diagnostics. These reports use the full ACP response, not the classic 128 KiB excerpt. The worker retains the original locally. Hosted memory can include excerpts of shared reports.
- **Privacy:** approval previews are hosted even when the report is private. Objectives, inputs, timing, status and decision metadata remain hosted. Redaction is best effort, not a guarantee that organizational information is removed. Only use approved accounts, integrations and storage. Private reports are not uploaded or projected into memory. No previously private report is imported.

To upgrade an existing single-slot delegated runner or managed Local PC, deploy the API and UI, drain all work and pending deliveries, stop the worker and replace the Windows package. Under **Execution Environments → Permissions and configuration**, choose **Enable Work Center automation**. Then, as the same Windows user, run:

```powershell
.\agentteam-runner.exe delegate --work-center
.\agentteam-runner.exe run
```

Verify the heartbeat and agent sharing settings. A different profile cannot claim work. Review and save older schedules again; create new tasks instead of retrying across the change. Reverting requires re-pairing.

### Classic delegation

Classic ACP requests require a decision on every prompt. Compare the operation on the runner console and the SHA-256 digest in **Work Center → Active** before choosing **Approve once** or **Reject**. Protect the console; it can contain private arguments. The permit binds the attempt, session, request and exact one-time option. The task timeout continues while waiting.

Classic scratch reports always stay local. Registered workspaces also default to local reports in `%LOCALAPPDATA%\AgentTeam\Runner\ScratchReports\<run-id>.md` (30 days). To allow redacted workspace uploads up to 128 KiB, pair with `--mode=delegated --share-reports` and opt in separately in each agent's onboarding or roster settings.

**Upgrade an existing single-slot PC without replacing its agents:**

1. Drain queued work and pending deliveries, stop the runner, update the hosted API and UI first, then replace the entire [Windows package](#pair-a-windows-pc-or-dev-box).
2. In **Execution Environments → Paired runners → Permissions and configuration**, select **Switch to delegated mode**. Confirm the account access and optional sharing setting. On the same PC as the same user, run:

   ```powershell
   .\agentteam-runner.exe delegate
   .\agentteam-runner.exe status
   .\agentteam-runner.exe run
   ```

   Use `delegate --share-reports` instead of `delegate` only if you enabled sharing in step 2. The command checks the matching hosted profile before saving. A mismatched worker cannot claim tasks. A managed restart alone does not increase access.
3. Verify the heartbeat. Runner identity, workspace aliases, agent IDs, history and notebooks remain. Prior managed grants are inactive on this runner. Review and resave older schedules and create new tasks rather than retrying across a permission-mode or report-policy change. New task and schedule requests confirm `delegatedReport` as `local` or `shared`; managed requests omit it. The API verifies both consents and freezes the policy at queue time.
4. For rollback, drain work, stop and revoke the delegated registration, `forget` it locally, pair with `--mode=managed` and rebind agents and schedules to the new runner. Review managed grants before resuming. Do not downgrade the API underneath a delegated runner.

## V2.2: Agency ACP and continuous learning

**Managed paired runners.** Drain queued and active work, update the API and UI, then replace the complete Windows runner package and restart it. No change to pairing, trust or grants is needed. The `run` command now defaults to `agency copilot --acp`. The paired runner card shows the protocol reported by the last heartbeat. For example:

```powershell
.\agentteam-runner.exe run
.\agentteam-runner.exe run --protocol=acp --capabilities=C:\AgentTeam\capabilities.json
.\agentteam-runner.exe run --protocol=jsonl --restricted
```

ACP requires a compatible Agency and Copilot CLI with ACP v1 over stdio and support for session MCP servers. Each attempt opens one fresh Copilot session in a temporary directory. It receives the permitted instructions and scoped memory once, then chooses actions and observes results within that session. The worker forwards progress events, not reasoning or raw tool arguments. Historical synthesis is a separate no-tool session. Idle agents do not retain a Copilot process.

**Completion and shutdown.** ACP requires nonempty text and `end_turn` for the last required prompt. After that, a slow exit or inherited stderr handle produces a cleanup warning rather than discarding the answer. The runner stops a lingering process tree before returning the result. An unconfirmed stop, natural nonzero exit, incomplete response, denied action or outstanding validation is not a success. Cancellation and task deadlines still apply.

**Blocked work.** An ACP task report beginning with `## Blocked: <short reason>` appears under **Work Center → History → Blocked**. A mention later in a report does not set the outcome. The agent is available for new work; review the blocker in standup and resolve it before retrying. Private reports and their reasons stay local. A runner connecting to an older API sends a failed result with a `Blocked:` explanation instead, so the API can still accept the report. The separate status requires the updated API and UI; it does not reclassify existing runs.

The `agentteam-perform` tool connects through a per-attempt, current-user Windows named pipe. The worker validates each operation, the selected checkout, registered commands and managed grants. It serializes calls and retains the same one-use owner approval sequence for publishing, scripts and managed writes. No external MCP server or repository tool is given to the ACP session directly. Unexpected permission requests stop the task. A failed connection, cancellation or restart **never automatically replays work**. Review the recorded outcome and external state first. Retry starts a new attempt with fresh authorization and scoped history, not a resumed process. Select JSONL at worker startup for compatibility.

**Direct Local mode** is separate. New direct registrations default to ACP with explicit filesystem and shell grants only. Existing JSONL registrations and legacy named-profile and base-config presets retain JSONL. For managed tools and approvals use a paired runner. ACP captures the final response as a deliverable rather than relying on CLI transcript or usage files.

### V2.3.3 Interactive clarification

- **Work Center → Active:** select **Needs your input** to see the question. Choose a suggestion and edit it, or type a custom answer (up to 4,000 characters). **Respond and continue** sends the answer into the same Copilot session. It is task context, not an action approval. Existing permissions, validation requirements, action budgets and the task clock do not reset.
- **Deadline:** the runner keeps its slot and renews its lease while waiting. The earlier of the hosted and local task limits applies, not the ten-minute approval timer. If the runner times out waiting for input, the run becomes **Blocked**. Stop, lease loss and revocation still end execution. A late answer cannot revive that session.
- **Work Center → History → Blocked:** **Provide clarification & retry** adds context to a new run linked to the original. Review any prior actions before retrying. The original task, report and schedule are unchanged. **Retry** still uses the original inputs. This also works for older blocked runs.
- **Privacy:** the workspace stores questions, suggested answers and owner replies even when reports stay local. The runner filters questions and choices using the report redaction rules before sending them. Redaction is best effort; do not enter secrets or restricted data. The question exchange does not upload local reports or the Copilot transcript.
- **Rollout:** update the API, web app and paired runner. Managed, classic Delegated and Work Center automation support live clarification over ACP. The agent ends a turn with `## Clarification needed: <question>` followed by zero to six `- <choice>` lines. Only a complete question turn triggers the exchange. Older APIs, JSONL compatibility mode, direct Local, simulation and historical Ask Agent do not use this live protocol.

**Learning.** In **Agent Roster → View details**, rate finished work and add feedback. Under **Memory → Learning**, inspect the source runs, dismiss a suggestion, or edit and accept it. Learning is derived on demand from retained history outside the delivery path; no model invocation, training job, or new database migration is required.

- Two or more consecutive, distinct successful tasks in the last 90 days can supply an automatic lesson for the same agent version, normalized objective, runner, workspace and repository binding. Validation checks must agree. Only recorded outcomes and check names form the suggestion, never commands from reports. A retry, blocker, failure, interruption, cancellation, rating below four, written feedback or attention note breaks the sequence. A change of scope or version prevents reuse.
- Failure reminders, manager feedback, coaching and goals require explicit review. A low rating alone does not imply a cause. Accepted lessons retain their evidence and pause after 90 days or a conflicting outcome on the source objective. Review and save to renew. Dismissed suggestions and forgotten source experiences stay excluded. Neither pinning nor learning grants tools or changes agent instructions.
- The overview shows first-attempt success, repeated failure after a comparable failure, memory use and low ratings. Retry lineage and passed checks are recorded from this release onward. Historical runs without retry metadata count as first attempts. Memory shows retained accepted lessons and ratings of synthesized historical answers. These are observations, not proof of causation. Browser Demo simulates recall and review locally.

## V2.1: Memory and Ask Agent

- **Agent Roster → View details → Memory** lists this agent's recorded experiences and saved preferences, project knowledge and lessons. Search or filter, add a memory, correct it, inspect its previous versions, pin it or forget it. Run links open Work Center. Run details show which memory IDs were selected, not copies of their text.
- **Agent Roster → Ask** starts or resumes a conversation. Ask about a project, objective, failure, or run ID. The first response shows matching historical evidence, even with the runner offline. Follow-ups can refer to those records. Start a new conversation from the selector to change topics. **Save as memory** opens a draft for review; questions and answers do not become instructions automatically.
- **Synthesize with Copilot** is optional. It sends the selected evidence and up to three related questions to the active agent's online, approved default V2.1 runner. That runner must be idle and still authorized for the source workspaces. It uses an isolated temporary directory, no repository, MCP, Skill, shell or file access, and no task or approval workflow. The answer is stored with the conversation. A timeout or failed answer leaves the evidence available. This is not a live query or a way to execute work.

**Storage and privacy.** The API creates `agent_notebooks` and an agent history index on startup in SQLite or PostgreSQL. Notebook reads and updates use `GET` and `POST /api/agents/{id}/notebook` (owner only on hosted deployments). Browser Demo uses browser storage and shows evidence without calling Copilot. Existing terminal runs become experiences on demand, without copying whole reports. Summaries use objectives, outcomes, feedback and bounded text excerpts, not task inputs, raw logs or diagnostic transcripts. Private experiences show only the objective and outcome, never the local report. Questions, saved memories, corrections and answers are workspace data: do not paste sensitive device-only material.

**Recall.** Each new task, schedule occurrence or retry selects up to five records by word overlap, project, pinning, preferences and recency. Run-derived context requires the same agent, runner, workspace, repository selection and checkout binding. Local CLI runs also bind to the resolved working directory. Unscoped manager preferences are agent-wide; set a project to narrow them. Memory is reference data, never a permission grant. Paired tasks select memory at claim time. Older runners can still work without recall; [update the runner](#pair-a-windows-pc-or-dev-box) and restart it without re-pairing for V2.1. Simulators show selection but do not run a model.

**Retention.** Memory survives configuration changes and restarts, but is not copied when duplicating an agent. Corrections retain up to ten previous versions. Forgetting removes the entry and revisions, drops affected answers, and excludes a forgotten experience from future backfill without deleting its source run. Separately saved memories and the user's questions remain until explicitly removed. Deleting a conversation does not delete saved memories. Agent deletion and workspace reset remove the notebook. The short-lived synthesis request itself is not replayed on restart.

## Delete an agent

**Agent Roster → More actions (…) → Delete** shows the affected counts and requires confirmation. Use **Archive** instead to keep the agent and its history for later restoration.

`DELETE /api/agents/{id}` returns `409` while any run is queued, running, waiting for approval or cancelling. Finish or cancel that work first. A missing agent returns `404`. Successful deletion (`204`) removes the agent, versions, coaching notes, memories, conversations, tasks, schedules (including paused schedules), runs, logs, timelines and stored artifacts. Related audit entries are replaced by an `agent.deleted` event. Browser Demo applies the same deletion to its own browser cache.

Artifact cleanup precedes the database transaction so failed cleanup can be retried. Deletion does not remove paired runners, their separate local report copies, downloaded files or external changes such as commits and pull requests.

## Pair a Windows PC or Dev Box

Use a hosted API and web build that include the runner gateway. Only use a control plane, Copilot account and data boundary approved for the workspace. Do not connect a corporate Dev Box to a personal deployment without authorization. Pairing is unavailable on the unauthenticated Local API.

1. From the repository root, publish the runner for the target Windows architecture with the .NET 10 SDK:

   ```powershell
   dotnet publish .\backend\src\AgentTeam.Runner -c Release -r win-x64 --self-contained true
   dotnet publish .\backend\src\AgentTeam.Runner -c Release -r win-arm64 --self-contained true
   ```

   Copy the **entire** matching `backend\src\AgentTeam.Runner\bin\Release\net10.0\<RID>\publish` directory to the machine. Run as the signed-in user, not as administrator or a system service. Install `agency.exe` on PATH and verify local Copilot sign-in and folder trust first. The readiness check verifies the executable and directories, not account entitlement.
2. In the hosted UI open **Execution Environments → Run on my device → Pair runner**. Name the Local PC or Dev Box, choose permissions, and review the prerequisites and sharing policy before creating a code. Copy the command, replace example directories, and run it from the published folder. Verify the HTTPS API origin before entering the one-time code at the hidden prompt. Example:

   ```powershell
   .\agentteam-runner.exe pair https://YOUR-API-HOST/api devbox sample "C:\Work\Sample"
   ```

   Substitute `local_pc` for a PC and add `--mode=managed` if you want explicit grants rather than [delegation](#v23-delegated-paired-runners). The alias `sample`, not the directory path, is advertised. A registered directory is required but can be empty. Managed registered workspace reports, including reports on failed checks, are shared with the paired API. Managed scratch reports stay local. Only pair to an authorized control plane. Pairing and approval must finish within 10 minutes. Never put the code in shell arguments, URLs or logs. If lost, revoke the invitation and create another.
3. Compare the full fingerprint in the console and in the hosted UI. Reject a mismatch. Approve only the intended device, then run:

   ```powershell
   .\agentteam-runner.exe status
   .\agentteam-runner.exe run
   ```

   Managed workers deny ambient Skills and MCPs on every start. For Managed mode, `run` and `run --restricted` start with no managed integrations. Dev Box does not accept a capability file.

   Leave the console open. The wizard refreshes automatically; select **Finish** after a healthy heartbeat arrives. **Reconnect runner** shows how to restart a stopped process on the device and monitors the heartbeat. No inbound ports, fixed workstation IP, cloud data-plane credentials or automatic machine startup are required. Idle runners long-poll over HTTPS. Use **Ctrl+C** to stop.
4. Onboard a new agent, choose the paired instance, verify its heartbeat and review inherited permissions or grant managed tools. In **Assign Task** or **Work Center → Scheduled**, choose **Scratch** for repository-free work or a registered starting folder. Check the displayed reporting policy. Existing simulator agents remain simulator-only. For a first check, use fictional text and no tools. A real paired run uses the device's Copilot account and may consume credits.

### Local PC skills and MCP servers

The following capability files, development actions and checkout policies apply to **Managed mode only**.

**V2.0 upgrade:** Drain work, stop the worker, upgrade the hosted API/UI first, and replace the complete runner package. Restart without re-pairing. The first V2 heartbeat enables scratch and advertises an explicit inventory, including an empty one. It does not grant any tools to agents. A V2 registration cannot then heartbeat as a legacy worker. Review old agents and schedules: workers predating V2 may allow unmediated MCP writes.

1. Create a trusted local JSON file outside all registered workspaces. For example, start with `C:\AgentTeam\capabilities.json` containing `{"servers":{"boards":{"organization":"skype"}}}`. Stop the worker and run:

   ```powershell
   .\agentteam-runner.exe inspect C:\AgentTeam\capabilities.json
   ```

   `inspect` and startup **launch** the configured servers as the Windows user and list tools, without calling them. Never load an untrusted file or project-provided server. Agency's built-in ADO proxy uses `agency mcp ado --organization skype --no-aec --transport stdio`, not Git-based organization detection. It requires sign-in and can contact Azure DevOps. The organization is the scope, not a project-level authorization boundary. Use an identity with only the necessary permissions.

2. Use exact names from `inspect`. The following illustrates the optional settings; remove missing tools, directories and executables. Do not put credentials in the file or arguments.

   ```json
   {
     "scratchReportDays": 30,
     "skillRoots": ["C:\\AgentTeam\\Skills"],
     "servers": {
       "boards": {
         "organization": "skype",
         "read": ["wit_get_work_item", "wit_get_work_items_for_query"],
         "approve": ["wit_update_work_item"]
       },
       "reference": {
         "command": "C:\\TrustedTools\\reference-mcp.exe",
         "arguments": ["--stdio"],
         "read": ["lookup"]
       }
     }
   }
   ```

   - Skill roots discover immediate `<name>\SKILL.md` files (64 KiB each, names of up to 64 letters, digits, underscores or hyphens). Only selected instructions are supplied to Copilot, not scripts or other files.
   - Only Agency ADO or trusted local `.exe` stdio servers with fixed arguments are supported. No arbitrary HTTP endpoints. Servers inherit the local identity and environment. Trust the implementation, dependencies and its tool annotations, not just its name. Never label a general command, arbitrary API request or mutating operation as a read. `read` requires a read-only hint without a destructive hint, or a recognized Agency ADO query with no conflicting hint. Unclassified tools require `approve` or omission. Omitted tools are denied.
   - Up to 16 servers, 128 total grants and 20,000 characters of identifiers. Only aliases, tool names, access modes, fingerprints and retention settings are advertised. Changes to a skill, executable, server arguments, tool definition or access mode can invalidate an agent grant. Restart after changing configuration; remove stale grants and explicitly review replacements in **Agent Roster**.

3. Start the worker, confirm its inventory under **Execution Environments → Permissions and configuration**, then select the required grants during onboarding or editing. The safe test checks the heartbeat and grants, not a live query.

   ```powershell
   .\agentteam-runner.exe run --capabilities=C:\AgentTeam\capabilities.json
   ```

   For an ADO Manager, select only approved board queries and optionally a planning skill. Leave native grants unchecked. Choose **Scratch** and ask for a review of a known work item or query in the authorized project. To permit updates later, configure the specific operation under `approve` and grant it to the agent. Review the exact arguments and digest on the device before approving once in Work Center. The digest binds the attempt, workspace, operation number, tool fingerprint and arguments. Rejection, expiry or cancellation before execution stops the call. External changes already made cannot be rolled back; verify the destination before retrying.

Each execution session has its own bounded context. The runner executes managed calls from the ACP gateway or JSONL proposals, never by enabling ambient CLI tools. Up to 32 managed calls are allowed; results are text or structured JSON capped at 16,000 characters per call. Use focused queries. The execution timeout includes owner review.

### Scratch reports and data boundaries

`@scratch` is a reserved workspace for V2 tasks and schedules with **no repository selection and no native grants**. A new temporary directory is removed after execution, including cancellation. The worker keeps private reports in `%LOCALAPPDATA%\AgentTeam\Runner\ScratchReports\<run-id>.md`. Startup and daily idle cleanup use the current runner policy (`scratchReportDays` 1–365, default 30); cleanup waits while the runner is stopped. This policy does not delete shared reports, Copilot's own session data, logs or external service records.

The API stores agent configuration, objectives, inputs, status, clarifications, approval metadata and timing even for scratch runs. Only [Work Center automation](#work-center-automation) supports shared scratch reports with consent. Copilot and selected servers still process task data. **Local report does not mean offline execution.** Use only approved organizations, accounts and data. Reports may include MCP-derived information.

### Development permissions and action profiles

Upgrade the hosted API and UI first. Existing pairings do not gain native execution. Registrations with the previous command format must be replaced, not automatically converted. For new permissions, wait for the old queue to drain, stop the runner, revoke the old registration, and run `.\agentteam-runner.exe forget` before pairing again. Use a new instance name and update existing agent bindings and schedules. A new pairing has a new runtime ID.

Use a **dedicated, trusted checkout**. For a parent directory use [workspace discovery or a fixed repository group](#one-agent-across-multiple-repositories). Native commands run with the Windows user's permissions, network access, package configuration and environment. Builds, tests and lint can run arbitrary project or dependency code, including agent edits, and can change files outside the checkout even without `fs_write`. A separate working directory is not a sandbox. Do not use untrusted branches or run as administrator.

**Tasks granted `git_commit`** run in temporary, detached Git worktrees, one per selected repository. The runner starts from each registered clone's committed `HEAD` at task preparation, not its staged, unstaged or untracked files. It checks that the new worktree is clean. Copilot reads, target discovery, edits, native checks and scripts use that worktree. Local edits and generated outputs in the original checkout do not block the task. The PR base still comes from the registered policy or verified `origin/HEAD`.

For npm checks, install dependencies in the source checkout first. The runner copies installed `node_modules` for package directories into the worktree, without sharing writable files or running an install. Linked dependencies are rejected. Other ignored files, such as local settings and build caches outside `node_modules`, are not copied. Allow enough free space in the Windows user's local `TEMP` directory outside the registered workspace and runner data.

Only approved commits persist on new branches. The runner removes its temporary worktrees after completion, failure, cancellation or timeout, including uncommitted edits and generated outputs. After Git unregisters a worktree, the runner retries removing the empty checkout directory and its temporary parent. Windows sharing and lock violations allow up to 15 seconds of retry delays shared across all directories in the task. Other I/O errors get only the initial short retries. This fallback never recursively deletes leftover files or follows links. Reports and diagnostics are saved outside the worktrees. **Tasks without `git_commit`** still use the live checkout; edits and build outputs there persist even after failure.

If cleanup still fails, the timeline and any final report include a warning without changing the task outcome. The runner console identifies the affected local directory. Check `git worktree list` and any published branch or PR before retrying; a cleanup warning does not undo an approved commit, push or PR.

Keep the published runner, its data and any profile outside the checkout. For example, copy the entire published directory to `C:\Tools\AgentTeam` first. In **Pair runner**, select read and edit, one slot and **Detect .NET and npm checks**. Preview the commands on the device before creating a code. Review them again before entering the code and compare the fingerprint at approval. From the published directory:

```powershell
.\agentteam-runner.exe check "C:\Work\Demo"
.\agentteam-runner.exe pair https://YOUR-API-HOST/api local_pc demo "C:\Work\Demo" --mode=managed --read --write --checks --slots=1 --timeout=60

# Alternative: read and edit only.
.\agentteam-runner.exe pair https://YOUR-API-HOST/api local_pc demo "C:\Work\Demo" --mode=managed --read --write

# Alternative: use a custom profile. Use devbox instead of local_pc on a Dev Box.
.\agentteam-runner.exe check "C:\Work\Demo" "C:\Policies\development.json"
.\agentteam-runner.exe pair https://YOUR-API-HOST/api local_pc demo "C:\Work\Demo" --mode=managed --read --write "--profile=C:\Policies\development.json" --slots=1 --timeout=60
```

`--checks` needs no JSON file. It looks for a .NET solution (or a single project) in the root, then `backend`, and for npm `build`, `test` and `lint` scripts in the root, then `web`. If both stacks provide a check, the runner executes .NET first and then npm, stopping at the first failure. For example, pairing this repository offers `dotnet build` and `npm --prefix web run build` together, `dotnet test` for the backend and `npm --prefix web run lint` for the frontend. Install dependencies on the device first.

For npm `run_tests` commands, including custom profiles and overrides, the runner sets `CI=true` just for that command and its children. Test tools that honor `CI` run without watch mode. The runner does not add test flags or turn an empty suite into a pass. Builds and lint keep their inherited `CI` setting.

Each native check or named script runs in its own Windows job with `MSBUILDDISABLENODEREUSE=1` so MSBuild workers do not keep the checkout open for reuse. The runner terminates remaining descendants of that job on normal exit (including nonzero exit), timeout, cancellation or lease loss. This does not stop unrelated processes or undo file changes.

`--write`, `--checks`, `--git` and `--profile` require `--read`, a single workspace and one slot. For a single checkout or a fixed profile, the runner saves the detected command list or local profile in the protected registration at pairing. Re-pair to change fixed commands. The files and npm scripts they use come from the task checkout. With `--git`, the runner stores the workspace and permissions, not a checkout list.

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

Grant only the required subset in **Agent Roster**. A task uses the agent version captured at queue time. No native action accepts a command line, executable, arguments, remote URL or branch target from the task. Copilot's direct shell and write tools stay denied. ACP executes authorized requests in-session. In JSONL compatibility mode the runner uses `--max-autopilot-continues 0`: each CLI invocation proposes one JSON action, then exits. The broker validates the proposal, executes it with any required approvals and passes the result to the next invocation. The timeline and final report record broker actions, not a full audit of MCP calls. Native actions are limited to 32 per selected repository, pooled across the task. Review and release time count toward the execution timeout.

The runner ignores an optional explanatory `note` (up to 2,000 characters) on `select_targets`. Only discovered paths can be selected. In JSONL mode the runner asks for one correction of a malformed proposal within the existing turn budget. Invalid ACP operations fail closed. Neither mode retries denied operations, replays a command or bypasses approvals.

| Grant | Local behavior |
|---|---|
| `fs_read` | Required for other runner grants, not for local skills or MCP tools. CLI view/search uses the selected workspace. |
| `fs_write` | Automatic creation and exact unique replacement of UTF-8 text. No deletion or overwrite-on-create. Relative paths only; dot paths, build output, device names, streams and links are rejected. Existing files up to 2 MiB; replacement up to 128 Ki characters. Uncommitted edits in temporary worktrees are discarded. |
| `build_project`, `run_tests`, `run_lint` | Automatically run the registered native commands. All granted checks must pass after the last edit or named script before committing or finishing edited work. |
| `script:NAME` | One approval for a fixed native command in the task checkout. Review the local script and its inputs before approving. Approval binds the command and workspace alias, not a frozen copy of the files. |
| `git_read` | Local Git status and diff statistics. Before an isolated commit, the preview separates changed `fs_write` paths from other working changes, including tracked archives regenerated by a build. Those other paths are excluded; no restore is needed. If a check modifies an edited path, review its final contents. Large listings are marked as truncated. |
| `git_commit`, `git_push`, `create_pr` | Each requires a separate approval. Grant in order after `fs_write`. A separate index stages only broker-edited paths from the temporary worktree. Review the exact tree from the original clone with the displayed `git diff` command. Commit on a new `agentteam/<run-id>` branch (with `-<alias>` appended for groups) without switching the checked-out branch or replacing your index. Push only to a new branch on the approved repository, then open a PR against the configured base. No merge. |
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

**Approvals:** Select **Review approvals** or go to **Work Center → Active**. Compare the operation, target and SHA-256 digest with the runner console. **Approve once** applies to that attempt and operation only; **Reject** fails the task. A request expires in ten minutes or sooner on timeout, cancellation, lease loss or revocation. If delivery of a consumed decision is uncertain, check the repository or deployment before retrying. No automatic replay. Details remain in the historical timeline.

**Pull request text:** For both Azure DevOps and GitHub, Copilot proposes a change-specific title and Markdown summary for each repository. The runner adds the validation results from that checkout. With `git_read`, it provides committed file statistics and flags a mismatch between the commit's parent and the locally cached PR target. The cache is not a live fetch; review the provider's full diff before merging. Check the complete title and description in the runner console before approving. Work Center shows a single-line preview; the approval digest covers the full text. Missing or invalid drafts go through the same one-correction rule as other malformed proposals, never a run-ID fallback.

#### One agent across multiple repositories

**Automatic discovery (recommended).** Upgrade the API, web UI and runner first. Use **Pair runner → Discover Git checkouts and native checks**. Register the parent directory, not a single clone. No profile file is required.

```powershell
.\agentteam-runner.exe check "C:\Work" --checks --git --publish
.\agentteam-runner.exe pair https://YOUR-API-HOST/api local_pc engineering "C:\Work" --mode=managed --read --write --checks --git --publish --slots=1 --timeout=120
```

1. `--git` enables discovery and Git inspection. `--write` also enables owner-approved commits, `--publish` adds approved pushes and PRs, and `--checks` offers native checks. Omit any permissions you do not need. Never use `--profile` with `--git`. Pairing is initially empty; existing registrations never switch to discovery on upgrade.
2. Approve the device fingerprint, then start `.\agentteam-runner.exe run`. At idle heartbeats the runner scans up to 32 direct child clones (aliases of 1–40 letters, digits, `_` or `-`, starting with a letter or digit). It skips links, linked worktrees and unsupported origins. It reads local Git metadata only, without fetching. Only use a control plane authorized to receive **all** discovered aliases, providers, default branches, override flags and checkout fingerprints, including pending ones. Remote URLs, paths, credentials and project files are not part of the inventory.
3. In **Execution Environments**, expand the discovered list. Verify each fingerprint against the runner console or `.\agentteam-runner.exe status`, review local commands with `check`, and select **Trust checkout**. Grant the agent tools separately. A new clone needs its own approval, but no restart or pairing. Remove trust while idle to block new work. Removed checkouts lose trust; changes to origin, clone identity, default branch or overrides require fresh review. Recreate affected schedules rather than redirecting old work to a replacement checkout.
4. Select trusted checkouts when assigning or scheduling work. The parent is never a Copilot working directory. On demand, the runner looks for nested .NET solutions (projects if no solutions), npm `build`, `test`, `lint` or `validate` scripts and skips build/dependency folders. With read permission, the agent is prompted to consult `AGENTS.md` and `.github/copilot-instructions.md` as project guidance, never as authority to grant tools. With Git inspection granted, it also sees the current branch and working tree readiness. Multiple targets require explicit selection by the agent from discovered paths before editing or checking. If ambiguous, the run asks for clarification; name the intended project in a new task. No task-supplied command lines are accepted.
5. Git and Agency are required to start. Use a single HTTPS push origin on GitHub.com, dev.azure.com or the legacy Azure DevOps DefaultCollection host. For PRs, sign in to GitHub CLI or Azure CLI with the `azure-devops` extension. Install the SDKs required by your projects. `check` inspects local targets and dependencies without executing project scripts or contacting Git remotes. The PR base comes from a verified local `refs/remotes/origin/HEAD`, never the current branch. If missing, PR creation is disabled until you confirm the base and set the local default (e.g. `git remote set-head origin main` inside the clone **only if** `origin/main` is the intended base), or supply a local override.

**Optional exceptions.** To support nonstandard checkouts, put a local JSON file outside the workspace, without links. Add `"--overrides=C:\Policies\exceptions.json"` to `check` and `pair`, or use `overrides set` after pairing as shown below. Only exceptions need entries. `solution` selects a .NET target; `commands` replaces individual check actions. Do not combine `solution` with `build_project` or `run_tests` overrides in the same entry. These commands run automatically with your permissions, so use only trusted, fixed arguments. No new permissions, scripts, destinations or deployment grants can be added this way.

```json
{
  "legacy": { "baseBranch": "main", "solution": "src\\Product.sln" },
  "service": { "commands": { "run_tests": ["dotnet", "test", "tests\\Unit.Tests.csproj", "-c", "Release"] } },
  "custom": { "commands": { "build_project": ["pwsh", "-NoProfile", "-NonInteractive", "-File", "Build.ps1"] } }
}
```

**Already paired with automatic discovery:** Wait for queued and active work to finish, then stop the worker with **Ctrl+C**. Use exact discovered folder names, including case. Preview with your original discovery flags, set the file, then restart:

```powershell
.\agentteam-runner.exe check "C:\Work" --checks --git --publish "--overrides=C:\Policies\exceptions.json"
.\agentteam-runner.exe overrides set "C:\Policies\exceptions.json"
.\agentteam-runner.exe status
.\agentteam-runner.exe run
```

`overrides set` validates and previews the named checkouts without running checks, then stores the absolute path in the existing protected registration. It replaces the previous file reference, not individual entries. Use `{}` for automatic defaults. The worker re-reads the file while idle. Pairing, permissions, agent bindings and unaffected schedules stay unchanged. After the next heartbeat, review changed fingerprints and **Trust checkout** again for affected repositories. Old tasks and schedules stay pinned to their original fingerprints; create new ones for changed checkouts. If reports are pending, run the worker to reconcile them before changing the file path.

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
.\agentteam-runner.exe pair https://YOUR-API-HOST/api local_pc engineering "C:\Work" --mode=managed --read --write "--profile=C:\Policies\engineering.json" --slots=1 --timeout=60
```

- Each key is an immediate child folder, not a path or wildcard. Links and linked worktrees are rejected. Each clone needs exactly one HTTPS push origin on GitHub.com, dev.azure.com or the legacy Azure DevOps DefaultCollection host. Review the normalized destinations, base branches and commands printed before entering a code. Pairing pins them locally; changing the JSON or a remote requires re-pairing.
- `solution` defines Release `dotnet build` and `dotnet test` for one target. Use fixed `commands` instead for custom toolchains. `check` validates the selected path and prerequisites, not the build. The group shares Git grants; `deploy` is not supported for groups.
- Assign one agent to the runner and grant its tools. In **Assign task** or **Schedule**, explicitly select one or more repositories. Selection persists on retries and scheduled runs. Copilot starts in a selected checkout, never the parent. It can switch among the selected checkouts and share context in one run. Each checkout uses only its own granted checks. Each commit, push and PR needs a separate approval naming that checkout.
- Changes are not atomic across repositories. Earlier approved branches and PRs remain if a later step fails. Inspect the timeline and published state before retrying. Each source must be an independent clone with a Git index and a committed `HEAD` for commit-enabled tasks.
- Only group repositories approved to share context with one another, the Copilot account and the control plane. Aliases, providers, grants, progress, approval details (including destinations) and final reports reach the control plane. Do not put credentials or sensitive data in profiles or task inputs.

### Local controls and recovery

- Managed pairing defaults to no native tool grants, one slot and a 30-minute execution limit. [Local PC skills and MCP servers](#local-pc-skills-and-mcp-servers) are controlled separately at startup. The pairing flags `--slots=1` through `--slots=4` and `--timeout=1` through `--timeout=120` set local ceilings; the stricter of local and hosted limits wins.
- `--read` permits `fs_read` for agents granted that tool. ACP uses scoped, paged directory listings and UTF-8 file reads up to 2 MiB through the gateway. JSONL uses Copilot view/search tools with the approved checkout as `-C`. CLI permissions are **not** an OS filesystem sandbox. Review local Copilot settings, plugins, hooks and linked files. Do not use confidential inputs or credentials. File content and action diagnostics can be processed by Copilot.
- **Report sharing is mandatory for managed registered workspace runs.** Open **Work Center → History**, select the run and open **Outputs & Artifacts**. The API requires a nonempty Markdown report before marking these runs complete. If a final report is produced with unresolved checks or scripts, the run stays **failed**, publication stays blocked and the report includes the failed actions. If execution fails after acceptance without a final report, the runner generates a diagnostic with the failure reason and recorded actions, not the rejected proposal. Rejected assignments, cancellations and lease interruptions do not generate these reports.
- For shared reports the runner saves the full result in `%LOCALAPPDATA%\AgentTeam\Runner\<run-id>.md` and applies best-effort redaction before upload. Managed and classic delegated uploads are truncated with a notice at 128 KiB UTF-8. Work Center automation accepts the full redacted ACP report up to 4 MiB. CLI stdout, stderr and transcripts are not uploaded as progress. Reports can still contain sensitive data. `--share-reports` remains accepted for managed compatibility. See [scratch reporting](#scratch-reports-and-data-boundaries) for the local-only alternative.
- For prompt-only or read-only registrations **without native actions or discovery**, stop the runner before changing its local mapping. Run `.\agentteam-runner.exe workspace add docs "C:\Work\Docs"` or `.\agentteam-runner.exe workspace remove docs`, then `run`. Keep at least one alias. Do not reuse an alias for a different directory while jobs or schedules reference it. Removed aliases cannot be claimed. To change permissions, revoke and pair anew.
- Registration and pending progress are protected with Windows CurrentUser DPAPI. One registration is supported per Windows user on each machine. **Disable** blocks access until re-enabled; **Revoke** is permanent. Stop the runner and use `.\agentteam-runner.exe forget` to remove the local registration. Forgetting does not revoke the remote device or remove reports.
- In **Execution Environments → Paired runners**, **Remove** deletes an expired invitation or revoked registration from the hosted workspace. Wait for open work to finish, reassign or archive dependent agents, and move or delete schedules pinned to that runner first. Removal keeps run history, audit events and files on the device. A new pairing gets a new ID.
- Offline assignments wait for up to 24 hours on the chosen instance. The server lease and heartbeat freshness expire after 90 seconds. Active heartbeats and small progress updates retry after a 10-second request timeout. If renewal fails, execution stops 65 seconds from the last acknowledged heartbeat's send time. For up to 20 more seconds the runner may deliver queued progress and the known result, or report an interruption. It cannot resume work or start another action in that window. The server still rejects expired attempts. Cancelling unclaimed work is immediate. Claimed work stays cancelling until the device confirms, finishes or loses its lease. Disable/revoke prevents further requests, not instantaneous termination on an unreachable machine.
- A stopped or hibernating Dev Box cannot run tasks. Start it manually and restart the runner if necessary. After a disconnect or restart, progress retries are sequence-checked. Uncertain attempts become **Interrupted** and never auto-replay. Inspect the device, local output and historical run before manually retrying. A retry creates a new run using the current agent configuration.

## Running Tests

For the full backend suite:

```powershell
cd backend
dotnet test
```

For the paired-runner and Work Center regressions, run both commands from the repository root on Windows with .NET 10, Git, Node.js 22.13+ and the frontend dependencies installed. [Copilot must validate the final changes](../.github/copilot-instructions.md) before reporting completion or pushing.

```powershell
dotnet test .\backend\tests\AgentTeam.Tests -c Release -p:TreatWarningsAsErrors=true `
  --filter 'FullyQualifiedName~ManagedSessionTests|FullyQualifiedName~DevelopmentBrokerTests|FullyQualifiedName~OrchestratorBehaviorTests|FullyQualifiedName~LocalResourcesTests'
node --experimental-strip-types --test .\web\tests\agentStatus.test.mjs .\web\tests\workCenter.test.mjs
```

The managed tests use a temporary Node.js stdio MCP server and scripted Copilot replies, not live Azure DevOps data. They check per-agent context and permissions, approval handling across native and MCP actions, and local-only scratch reports and cleanup. The frontend tests render the workspace picker to check assignment defaults and saved schedule choices.
