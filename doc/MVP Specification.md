# Agent Team Management Platform — MVP Specification

## 1. MVP objective
Deliver a usable, polished **browser-based personal Agent Team control panel**: create an agent from natural language, configure it, run immediate or scheduled tasks on the local runner, and inspect truthful live status, history, and artifacts. Preserve an extensible adapter foundation for future runtimes and observable multi-agent collaboration.

## 2. Scope and release boundary
### Must have (MVP)
1. **Team dashboard:** agent cards, roles, status, runtime, current task, last run, search/filter.
2. **Agent Roster & creation wizard:** Describe → Review → Test → Activate, with the option to save a draft.
3. **Agent management:** edit, duplicate, pause, archive/restore, and delete. Archive preserves versions and work history. Permanent deletion requires confirmation showing the affected tasks, runs, artifacts and schedules, and is blocked until all queued or active runs finish or are cancelled.
4. **Task Work Center:** create/assign/run/cancel immediate tasks and manage one-time or recurring scheduled agent tasks; queued/running/waiting/completed/failed/cancelled states.
5. **Execution detail:** milestone timeline, logs, output, artifacts, timestamps, errors, retry when safe.
6. **Local runner adapter:** real execution through a local runner backed by Copilot CLI wrapped by Agency, with access anywhere on the local PC; no fake task progress.
7. **Runtime registry:** display registered runtimes and capability/health status; adapter contract implemented; enforce runtime-type pinning (no automatic switching across different runtime types) while supporting instance selection within the same runtime type.
8. **Security baseline:** tool allowlists, secrets outside UI, audit events (authentication is not required in the MVP).
9. **Persistent state:** runs, schedules, and events survive browser refresh and backend restart.

### Explicitly not MVP
- User authentication; DevBox, AgentHive, and Scout adapters; two-agent handoff, full multi-agent collaboration graph, and autonomous orchestration; Teams group-chat/channel participation (including independent per-agent Teams member identities); event-triggered automation; optional mobile companion app; shared organizational tenancy; advanced memory; sophisticated cost analytics.

## 3. Primary screens
| Screen | Key elements | Core interaction |
|---|---|---|
| My Agent Team | Agent cards, status chips, quick actions, activity strip | Select agent and assign task |
| Agent Roster | Status and runner, success rate, runs, rating, current or last task | Assign work, ask about history, manage memory in agent details, manage agents or onboard in four steps |
| Work Center | Task list, schedules, state, assignee, runtime, run history | Start, schedule, inspect, cancel |
| Run Detail | Live event timeline, logs, artifact links, memory references | Understand real progress and trace prior evidence |
| Execution Environments | Runner type and icon, status, heartbeat age, permissions and troubleshooting | Register, pair, inspect or reconnect a runner; remove expired invitations or revoked runners without deleting run history |

Deliver as a browser-based, desktop-first web application (not a native desktop app) with an accessible modern visual system, responsive layouts, dark/light mode, and distinct empty/error/offline states.

## 4. User stories and acceptance criteria
### US-01 Create agent
**As a user**, I describe an ADO Manager agent in one sentence.
- If no runner is registered, setup comes before the description. **Runner setup** keeps the draft in memory while I visit Execution Environments. **Resume onboarding** restores it in the same tab and workspace. Closing the wizard, reloading or switching workspaces discards unsaved changes.
- Review keeps my original request separate from editable instructions. I can edit name and role, choose a runner, expand appearance settings and explicitly grant real tools.
- A paired V2 Local PC advertises trusted local skill instructions and individual MCP operations. Grants are versioned per agent, denied by default and independent of filesystem read. Changes to a tool identity require review. The safe test does not query an external service.
- I can save a draft, run a safe test, and activate after a successful check. Pending actions show progress and prevent duplicate submission. Browser demo and hosted simulation identify simulated checks.
- Hosted users choose **Run on my device** for real Copilot or **Try hosted simulation** for sample data without repository access. Pairing covers device permissions, prerequisites, the local command, fingerprint approval and first healthy heartbeat. **Reconnect runner** explains how to restart the process on the device and monitors connectivity; the web app cannot launch it.

### US-02 Run task
**As a user**, I ask an agent to summarize a local repository.
- Task has unique ID, explicit runtime (matching the agent's configured runtime type), start/end timestamps, and terminal state.
- Logs and artifacts are linked to the run; UI reconnect does not lose state.
- Managed paired agents without native grants can use a fresh **Scratch** folder for immediate and scheduled tasks, even on a repository-discovery runner. The folder is cleaned after execution. Reports stay on the device; Work Center shows the local location. Objectives, inputs, status and approval metadata remain hosted. Registered managed workspace tasks still require shared reports and applicable checkout trust.
- Selected MCP reads need no additional approval. Every enabled write needs one approval in Work Center for the exact operation reviewed on the device. See [managed runner setup](../backend/README.md#local-pc-skills-and-mcp-servers).
- Unsupported tools or offline runner produce actionable errors without automatically switching to a different runtime type.

### US-03 Monitor team
**As a user**, I see which agents are available and what they are doing.
- Status reflects actual runtime events; stale connectivity is marked unknown/offline.
- Available means an active agent with a ready, online default runtime and no active work. A prior failure is separate from connectivity. Approved offline devices may queue work without counting as available.
- Agent cards distinguish lifecycle, runner connectivity and current work. Queued is distinct from running, and waiting for approval requires a pending decision. A failed or interrupted last finished run is a secondary note, never the presence indicator.
- Roster cards prioritize **Assign Task** and **View details**. Details includes instructions, tool permissions and performance. **More actions** contains configuration, history, duplication, lifecycle controls, stop and deletion.
- The desktop sidebar collapses to icons. Work Center counts active runs, including zero. Pending approvals have a separate shortcut. The squad lists up to five active agents and links to the full roster for larger teams.
- Settings holds environment and connection details, theme and hosted sign-out. Light-theme warning and success badges require at least 4.5:1 text contrast.
- Local and Remote show Live only after the event stream opens and a fresh snapshot arrives. During reconnection the last workspace and sync time remain visible. Selecting the current mode does not reset it.
- Before the first successful sync, loading or connection recovery replaces workspace content and counts. **Retry connection** and **Troubleshoot** are available on failure. An unreadable response must not expose parser output or replace a valid snapshot.
- After a failed refresh, show the last successful sync and label retained data as stale, not as a current all-clear. Never carry data across a workspace change. A successfully loaded empty team offers onboarding; filtered-out results offer a way to clear filters.
- Settings > Danger Zone requires explicit confirmation to restore the browser demo or clear the connected Local or Remote workspace.
- Agent and task states are not conflated.
- Starting or retrying a task opens its own run in Work Center, with the live trace expanded for active runs.
- Use **Assign Task** throughout the app. **Active** shows elapsed time, latest activity and runner status; **History** shows finished runs. Both support copying a run link and searching logs.
- A run link follows the run into History after completion. Refresh and browser Back/Forward restore the selected run and filters. Links omit search text and require access to the same workspace.
- Keep outputs, timeline and logs separate. Markdown reports open in Preview with Raw, Copy and Download available. Failed runs show the cause, next steps and Retry together.
- Team Standup previews long objectives and updates in two lines each. **Show more** expands the full text and file list; **Show less** collapses them.
- **Mark as read** hides an individual update from Standup and its counts, not from Work Center or performance history. Local and Remote save this across devices in the workspace; Simulate saves it in this browser.
- Opening a live trace in Work Center, requesting Stop successfully, or approving or rejecting an action makes the corresponding update eligible. Viewing a pending approval is not a decision. The next progress event, approval request, final result and follow-up appear independently. Live agent and runner warnings cannot be dismissed.
- A completed run remains inspectable after reload.

### V2.1 — Agent memory and historical questions
- Existing terminal runs provide private, source-linked experiences. An agent can recall scoped historical evidence and manager-approved memories, not another agent's notebook. Pins do not bypass workspace or repository restrictions.
- Memory supports filtering, correction, pinning and forgetting. Backfill must not restore a forgotten experience. Clones start with no memory or conversations; permanent deletion removes both.
- Ask Agent is independent of Assign Task. It supports persistent threads, follow-ups, Work Center citations, explicit saves and an insufficient-evidence state. Historical browsing works offline from the runner; optional Copilot synthesis is read-only and never creates a task. See [data boundaries and rollout](../backend/README.md#v21-memory-and-ask-agent).

### V2.2 — Agency ACP and continuous learning
- Each upgraded paired runner defaults to one ACP session per active task attempt. JSONL is an explicit compatibility mode, not an automatic retry. Cancellation and loss of a lease end the session.
- Slow process or stderr cleanup must not discard a validated final ACP response once termination is confirmed. Explicitly blocked tasks are terminal, filterable in Work Center History, and visible in standup. They retain reports under the usual privacy policy and do not count as deliveries or learning successes.
- The agent selects actions. The worker checks scope and permissions, executes through the capability gateway, and retains owner approvals, validation requirements and local-only scratch reports.
- Agent details expose learning signals and lesson review. Only repeated consistent successes can automatically inform matching work; other suggestions wait for review. Accepted lessons are traceable, editable, expiring and subject to revalidation. See [V2.2 rollout and learning rules](../backend/README.md#v22-agency-acp-and-continuous-learning).

### V2.3 — Delegated paired runners
- New paired Local PCs default to Delegated, Dev Boxes to Managed. Existing single-slot PCs can switch in place with owner confirmation and a matching local upgrade after draining work. Agent identity, memory, history and pairing survive. Managed mode and the direct Local API remain available.
- All agents on a delegated runner inherit its local Copilot tools, Skills, MCP integrations and account access. A scratch or registered starting folder is not an authorization boundary. No external resource inventory or domain-specific broker is required.
- Each attempt uses one ACP session. Never grant persistent access, replay a decision, or continue after rejection, expiry or cancellation. Classic delegation sends every interactive permission request to Work Center and keeps scratch reports and operation arguments on the device.
- With [Work Center automation](../backend/README.md#work-center-automation), verified routine reads and creation of new scratch notes proceed once without interruption. Other prompts show the operation, reason and a redacted preview for a one-time decision. Unknown tools, commands, destructive actions and external changes cannot receive automatic approval.
- A stopped Work Center runner can opt into verified reads from all local MCP integrations, including future tools. Check the session's MCP inventory, explicit read-only and host policy flags, prompt and exact pending operation before each one-time approval. Keep the standard policy by default and support reverting without re-pairing.
- Work Center identifies each approval by number. Once the service accepts a decision, the controls for that request stay locked while the runner acknowledges it, even if the workspace refresh lags.
- With runner and agent consent, Work Center stores the complete redacted report, including scratch outcomes and blockers. Tasks and schedules can opt out. Existing registrations, private runs, retries and schedules cannot silently gain authority or report sharing.

### V2.3.3 — Interactive clarification
- On paired ACP tasks, **Waiting for your input** is distinct from **Waiting for approval**. Work Center, the header, sidebar, standup and roster surface unanswered questions. Watching a run cannot dismiss a question.
- A suggestion or freeform answer continues the same attempt and Copilot session without granting permissions or resetting budgets. The hosted history retains filtered questions, choices and owner answers even for private reports. Reject stale or duplicate owner responses.
- Waiting consumes the existing task timeout. Unanswered work becomes **Blocked** at timeout. **Provide clarification & retry** adds context to a linked run without changing the original or its schedule. Ordinary retry remains available. See [interactive clarification](../backend/README.md#v233-interactive-clarification).

### US-04 Safe cancellation
**As a user**, I cancel a running task.
- Control plane sends cancellation if runtime supports it and reports acknowledgment or limitation.
- No false `cancelled` terminal state before confirmation.

### US-05 Scheduled task
**As a user**, I schedule a recurring or one-time task for an active agent.
- **Scheduled** supports editing, pausing, resuming and confirmed deletion. Edits preserve the schedule ID, creation time, run history and pause state across refresh and backend restart. Deleting a schedule does not delete past runs.
- Weekly schedules use the selected weekday and time in the saved time zone. Running early does not move subsequent runs to another weekday.
- Preview the next run and time zone before saving. Hourly schedules choose a minute (`:00`–`:59`): at 10:14, `:15` means 10:15; at 10:15 or later it means 11:15. Subsequent runs stay on that minute in the saved time zone.
- Each triggered occurrence creates a durable run with visible status, logs, and outputs.

## 5. Suggested implementation backlog
| Order | Workstream | Deliverable |
|---|---|---|
| 1 | Foundation | Monorepo, database schema, agent/task/schedule/event contracts |
| 2 | UI shell | Browser web app shell, navigation, dashboard, responsive visual design, empty states |
| 3 | Agent Roster | Draft generation interface, editable configuration, runtime-type pinning, versioning, test workflow |
| 4 | Runtime | Local runner registration, capabilities, run/start/status/cancel/events |
| 5 | Task operations | Work Center, immediate and scheduled runs, persisted event stream, artifacts, failure handling |
| 6 | Security and quality | Allowlist, audit, reconnect, offline and duplicate-event tests |

## 6. Definition of done
- A real local agent can be created, tested, activated, and assigned an immediate or scheduled task from the web UI.
- At least one task completes with persisted output and inspectable event history.
- Refresh/reconnect retains accurate state; offline runner and failure are visibly differentiated, with no automatic cross-type runtime fallback.
- Cancellation paths behave honestly and are audited.
- Keyboard navigation and responsive layouts are verified; no fabricated collaboration/progress data in production mode.
- Adapter contract and onboarding guide exist for the next runtime (DevBox, then AgentHive/Scout).

## 7. Demo script
1. Open dashboard with two configured agents (one idle, one with a completed run).
2. Describe a new repository-analysis agent in Agent Roster; inspect and edit the generated draft.
3. Select local runner, test, then activate.
4. Assign a read-only repository task (and optionally configure a scheduled run); watch real events and open resulting report.
5. Refresh the browser and confirm history persists.
6. Disconnect runner to demonstrate accurate offline handling.
7. Show DevBox, AgentHive, and Scout as future/post-MVP adapter targets.

## 8. MVP decisions
### Confirmed
- **Hosting:** A hosted web app is sufficient for the MVP.
- **Authentication:** Authentication is not required in the MVP.
- **Runtime support:** MVP supports the local runner only (DevBox, AgentHive, and Scout are post-MVP).
- **Local agent engine:** Copilot CLI wrapped by Agency.
- **Local filesystem scope:** Access anywhere on the local PC is allowed (subject to each agent's configured tool allowlist and OS user permissions).
- **Agent handoff:** MVP does not need to include two-agent handoff.

## 9. Next milestone
Approve the MVP boundary and build a clickable UI prototype for the five screens, then implement the smallest end-to-end path: **create → test → run → observe → retrieve result**.
