# Agent Team Management Platform — MVP Specification

## 1. MVP objective
Deliver a usable, polished **personal Agent Team control panel**: create an agent from natural language, configure it, run a real task on a supported runtime, and inspect truthful live status, history, and artifacts. Preserve an extensible adapter foundation for additional runtimes and collaboration.

## 2. Scope and release boundary
### Must have (MVP)
1. **Team dashboard:** agent cards, roles, status, runtime, current task, last run, search/filter.
2. **Create Agent wizard:** describe → generated draft → review instructions/tools/runtime/permissions → save → test → activate.
3. **Agent management:** edit, duplicate, pause/archive; agent versions recorded.
4. **Task Work Center:** create/assign/run/cancel; queued/running/waiting/completed/failed/cancelled states.
5. **Execution detail:** milestone timeline, logs, output, artifacts, timestamps, errors, retry when safe.
6. **Local runner adapter:** real execution through a narrowly scoped, authenticated local runner; no fake task progress.
7. **Runtime registry:** display registered runtimes and capability/health status; adapter contract implemented.
8. **Security baseline:** authenticated access, tool allowlists, secrets outside UI, write-action approvals, audit events.
9. **Persistent state:** runs and events survive browser refresh and backend restart.

### Stretch, contingent on integration access
- **AgentHive adapter:** real task submission, status/event mapping, artifacts, and cancellation if supported. Prioritize after a short API feasibility spike.
- Basic collaboration: parent/child task handoff between two agents, with a simple timeline.

### Explicitly not MVP
- Teams group-chat/channel participation; full multi-agent graph and autonomous orchestration; scheduling; shared organizational tenancy; Scout/DevBox production adapters; advanced memory; sophisticated cost analytics.

## 3. Primary screens
| Screen | Key elements | Core interaction |
|---|---|---|
| My Agent Team | Agent cards, status chips, quick actions, activity strip | Select agent and assign task |
| Agent Studio | Natural-language prompt, proposed configuration, test panel | Create agent in four steps |
| Work Center | Task list, state, assignee, runtime, run history | Start, inspect, cancel |
| Run Detail | Live event timeline, logs, artifact links, approvals | Understand real progress |
| Execution Environments | Runtime cards, connectivity, capabilities | Register/inspect runner |

Use an accessible modern visual system, responsive layouts, dark/light mode, and distinct empty/error/offline states.

## 4. User stories and acceptance criteria
### US-01 Create agent
**As a user**, I describe an ADO Manager agent in one sentence.
- Draft includes editable name, role, instructions, suggested tools, and runtime.
- No tools or privileges are silently granted.
- I can save a draft, run a safe test, and activate after review.

### US-02 Run task
**As a user**, I ask an agent to summarize a local repository.
- Task has unique ID, explicit runtime, start/end timestamps, and terminal state.
- Logs and artifacts are linked to the run; UI reconnect does not lose state.
- Unsupported tools or offline runner produce actionable errors.

### US-03 Monitor team
**As a user**, I see which agents are available and what they are doing.
- Status reflects actual runtime events; stale connectivity is marked unknown/offline.
- Agent and task states are not conflated.
- A completed run remains inspectable after reload.

### US-04 Safe cancellation
**As a user**, I cancel a running task.
- Control plane sends cancellation if runtime supports it and reports acknowledgment or limitation.
- No false `cancelled` terminal state before confirmation.

### US-05 Sensitive action
**As a user**, I configure an agent with ADO write capabilities.
- Policy requires explicit approval before a protected mutation.
- Decision and attempted action appear in the audit trail.

## 5. Suggested implementation backlog
| Order | Workstream | Deliverable |
|---|---|---|
| 1 | Foundation | Monorepo, authentication, database schema, agent/task/event contracts |
| 2 | UI shell | Navigation, dashboard, responsive visual design, empty states |
| 3 | Agent Studio | Draft generation interface, editable configuration, versioning, test workflow |
| 4 | Runtime | Local runner registration, capabilities, run/start/status/cancel/events |
| 5 | Task operations | Work Center, persisted runs, event stream, artifacts, failure handling |
| 6 | Security and quality | Allowlist, approvals, audit, reconnect, offline and duplicate-event tests |
| 7 | Optional integration | AgentHive adapter spike and implementation if supported |

## 6. Definition of done
- A real local agent can be created, tested, activated, and assigned a task from the UI.
- At least one task completes with persisted output and inspectable event history.
- Refresh/reconnect retains accurate state; offline runner and failure are visibly differentiated.
- Cancellation and approval paths behave honestly and are audited.
- Keyboard navigation and responsive layouts are verified; no fabricated collaboration/progress data in production mode.
- Adapter contract and onboarding guide exist for the next runtime.

## 7. Demo script
1. Open dashboard with two configured agents (one idle, one with a completed run).
2. Describe a new repository-analysis agent; inspect and edit the generated draft.
3. Select local runner, test, then activate.
4. Assign a read-only repository task; watch real events and open resulting report.
5. Refresh the browser and confirm history persists.
6. Disconnect runner to demonstrate accurate offline handling.
7. Show AgentHive as a future/optional adapter only if not actually connected.

## 8. MVP decisions to confirm
- Preferred hosting: local-first desktop/web versus centrally hosted web app.
- Agent engine for the local runner and allowed local filesystem/tool scope.
- Authentication approach and whether enterprise credentials are required in first release.
- Availability of AgentHive submission/status interfaces.
- Whether the MVP must include one genuine two-agent handoff; currently classified as stretch.

## 9. Next milestone
Approve the MVP boundary and build a clickable UI prototype for the five screens, then implement the smallest end-to-end path: **create → test → run → observe → retrieve result**.
