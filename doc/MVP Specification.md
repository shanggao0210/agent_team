# Agent Team Management Platform — MVP Specification

## 1. MVP objective
Deliver a usable, polished **browser-based personal Agent Team control panel**: create an agent from natural language, configure it, run immediate or scheduled tasks on the local runner, and inspect truthful live status, history, and artifacts. Preserve an extensible adapter foundation for future runtimes and observable multi-agent collaboration.

## 2. Scope and release boundary
### Must have (MVP)
1. **Team dashboard:** agent cards, roles, status, runtime, current task, last run, search/filter.
2. **Agent Roster & creation wizard:** describe → generated draft → review instructions/tools/runtime type/permissions → save → test → activate.
3. **Agent management:** edit, duplicate, pause/archive; agent versions recorded.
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
| Agent Roster | Natural-language prompt, proposed configuration, test panel | Create agent in four steps |
| Work Center | Task list, schedules, state, assignee, runtime, run history | Start, schedule, inspect, cancel |
| Run Detail | Live event timeline, logs, artifact links | Understand real progress |
| Execution Environments | Runtime cards, connectivity, capabilities | Register/inspect runner |

Deliver as a browser-based, desktop-first web application (not a native desktop app) with an accessible modern visual system, responsive layouts, dark/light mode, and distinct empty/error/offline states.

## 4. User stories and acceptance criteria
### US-01 Create agent
**As a user**, I describe an ADO Manager agent in one sentence.
- Draft includes editable name, role, instructions, suggested tools, and configured runtime type (pinned until manually changed).
- No tools or privileges are silently granted.
- I can save a draft, run a safe test, and activate after review.

### US-02 Run task
**As a user**, I ask an agent to summarize a local repository.
- Task has unique ID, explicit runtime (matching the agent's configured runtime type), start/end timestamps, and terminal state.
- Logs and artifacts are linked to the run; UI reconnect does not lose state.
- Unsupported tools or offline runner produce actionable errors without automatically switching to a different runtime type.

### US-03 Monitor team
**As a user**, I see which agents are available and what they are doing.
- Status reflects actual runtime events; stale connectivity is marked unknown/offline.
- Agent and task states are not conflated.
- A completed run remains inspectable after reload.

### US-04 Safe cancellation
**As a user**, I cancel a running task.
- Control plane sends cancellation if runtime supports it and reports acknowledgment or limitation.
- No false `cancelled` terminal state before confirmation.

### US-05 Scheduled task
**As a user**, I schedule a recurring or one-time task for an active agent.
- Schedule persists across browser refresh and backend restart, and can be edited, paused, or cancelled.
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
