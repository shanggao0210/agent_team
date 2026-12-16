# Agent Team Management Platform — Technical Design

## 1. Problem and design goals
Agent execution is fragmented across developer machines, DevBoxes, Scout, AgentHive, and other systems. Users need a unified way to define agents, assign work, see real progress, and coordinate safe multi-agent workflows. The platform is a **control plane**, not a replacement for existing runtimes.

Design goals: portable definitions, explicit runtime compatibility, durable orchestration, observable collaboration, least-privilege execution, and an approachable UI.

## 2. Architecture

```text
Web UI (Team / Work / Roster / Collaboration / Environments)
                       |
                Backend API / BFF
                       |
     +-----------------+------------------+
     |                 |                  |
 Agent Registry    Task Orchestrator   Policy/Approval
     |                 |                  |
     +--------- Event Bus / Run Store ----+
                       |
               Runtime Adapter API
             /         |        |        \
        Local Runner  AgentHive DevBox   Scout
                       |
              Tools / MCP / Artifacts

Per-Agent Teams Identities / Gateway --> Backend API (same tasks and runs)
Observability <-- structured events from orchestrator and adapters
```

## 3. Component choices and recommendations
| Component | Options | Recommendation / trade-off |
|---|---|---|
| UI | React + TypeScript; Blazor | React + TypeScript for interactive graph/timeline ecosystem; more frontend stack to maintain. |
| Backend | ASP.NET Core; FastAPI | ASP.NET Core for Entra integration and typed service contracts; FastAPI is a viable Python-centric alternative. |
| Persistence | PostgreSQL; Azure SQL | PostgreSQL for relational task/event metadata and JSON extensions; Azure SQL may align better with enterprise operations. |
| Async work | Queue + workers; Temporal | Start queue + durable workers/state machine; Temporal adds robust workflows but operational complexity. |
| Live updates | SSE; WebSocket | SSE for one-way status/event streaming; use WebSocket only if bidirectional live collaboration requires it. |
| Graph UI | React Flow; custom canvas | React Flow for inspectable agent/task links; retain timeline as accessible alternative. |
| Secrets | Azure Key Vault; local secure store | Key Vault for hosted services, OS-protected store for local runner; never expose credentials to browser. |
| Identity | Entra ID; custom accounts | Entra ID for organizational deployment; explicit per-runtime delegated/workload identity mapping. |

These are proposed choices, not claims about existing IC3 infrastructure.

## 4. Domain model
- **AgentDefinition:** id, version, name, role, system instructions, skills, tool references, allowed actions, configured runtime type, optional default runtime instance.
- **AgentDeployment:** agent version, runtime id (must match the agent's configured runtime type), runtime-specific configuration, capability validation, health.
- **Runtime:** id, type, endpoint/connection method, capabilities, connectivity, identity requirements.
- **Task:** id, objective, owner, priority, inputs, parent task, policy, state.
- **Run:** id, task id, agent deployment, start/end, state, cancellation token, outputs.
- **Event:** id, run id, sequence, timestamp, type, actor, payload reference, correlation id.
- **Handoff:** source run, target agent/task, request contract, result reference, status.
- **Approval:** action, risk category, requester, approver, decision, expiry, audit record.
- **Artifact:** storage URI, checksum, access scope, provenance.

Keep agent lifecycle, deployment connectivity, task state, and run state distinct.

## 5. Runtime adapter contract
Adapters expose conceptual operations:
- `GetCapabilities()` and `Health()`
- `Validate(agentDefinition, deploymentConfig)`
- `StartRun(task, context, idempotencyKey) -> externalRunId`
- `StreamEvents(externalRunId, cursor)` or `PollStatus(...)`
- `GetArtifacts(externalRunId)`
- `CancelRun(externalRunId)` where supported

Normalize events (`queued`, `started`, `step_started`, `message`, `tool_called`, `artifact_created`, `approval_requested`, `blocked`, `completed`, `failed`, `cancelled`). Preserve raw runtime payload separately. Unsupported operations must return explicit capability errors.

### Runtime binding and considerations
- **Runtime-type pinning:** Once an agent is configured with a runtime type (e.g., Local PC, DevBox, AgentHive, Scout), it stays bound to that runtime type until manually changed by the user; the platform must never automatically switch an agent to a different runtime type (for example, from Local PC to AgentHive). Reassignment across instances of the **same** runtime type is allowed (for example, assigning a DevBox agent to any of several registered DevBox instances).
- **Local PC:** outbound-only runner/daemon preferred; device offline means queued or unavailable tasks; enforce local tool sandbox and OS identity constraints.
- **DevBox:** agent runner installed and enrolled; lifecycle and connectivity depend on DevBox state and corporate policy.
- **AgentHive:** integrate through verified submission/status/artifact interfaces; map native job and repository evidence into canonical events.
- **Microsoft Scout:** integration depends on actual supported APIs, identity, and telemetry; begin with discovery/spike before committing to launch/cancel behavior.

## 6. Orchestration and collaboration
1. User or per-agent Teams gateway submits task; API validates scope and creates durable task/run record.
2. Scheduler selects a compatible healthy runtime instance **within the agent's configured runtime type** (e.g., choosing among available DevBox instances) based on capabilities, policy, availability, and optional user preference. It never automatically switches an agent to a different runtime type; if no instance of the configured type is available, the task waits or fails according to policy until an instance is online or the user manually changes the agent's runtime type.
3. Adapter launches run; events are persisted with monotonic sequence and delivered to UI.
4. Agent can request a handoff; orchestrator creates child task with explicit context and permissions.
5. Child result/artifacts are linked to parent; parent resumes or reports blocker.
6. Sensitive actions pause for approval with expiry and auditable decision.
7. Terminal result, cost (if known), and provenance remain queryable.

Avoid free-form uncontrolled agent loops: cap delegation depth, fan-out, retries, run duration, and budget. Treat agent-produced instructions and retrieved content as untrusted inputs.

## 7. Teams integration
Each agent must present as an independent Microsoft Teams member with its own identity, display name, and mentionable presence so users can add and collaborate with individual agents directly in group chats and channels. Provision and synchronize a dedicated Teams identity (such as a per-agent bot/app registration or supported Teams agent identity) with the agent's lifecycle, and route inbound mentions/messages and outbound updates, results, and task/approval links through the Backend API so all activity correlates to canonical tasks and runs. Confirm tenant policy, automated identity/app provisioning, installation scope, permissions, and supported group-chat/channel behaviors before implementation.

## 8. Security and reliability
- Enforce authorization on every task, artifact, tool, and handoff; no privilege escalation through delegation.
- Credentials stored in approved secret stores and resolved only inside trusted execution boundary.
- Approval required for high-impact writes (e.g., PR merges, deployment changes, broad ADO edits) by policy.
- Event deduplication, idempotent submission, optimistic state transitions, heartbeat/lease timeout, dead-letter handling.
- Explicit distinction between `unknown`, `offline`, `blocked`, and `failed`; missing telemetry is not progress.
- Audit user, agent, tool, runtime, and approver with correlation IDs; apply retention and redaction.

## 9. API surface (illustrative)
- `POST /agents`, `GET /agents`, `POST /agents/{id}/versions`, `POST /agents/{id}/test`
- `GET /runtimes`, `POST /runtimes`, `GET /runtimes/{id}/capabilities`
- `POST /tasks`, `GET /tasks/{id}`, `POST /runs/{id}/cancel`
- `GET /runs/{id}/events?cursor=...`, `GET /runs/{id}/artifacts`
- `POST /approvals/{id}/decision`, `GET /collaborations/{taskId}`

## 10. Implementation sequence
1. Define canonical schemas, status transitions, security policy, and adapter contract.
2. Build agent registry, creation wizard, durable tasks, local runner, and event viewer.
3. Add DevBox adapter after verifying interfaces; test failure/reconnect/cancel paths.
4. Add delegation graph and child-task lineage with bounded orchestration.
5. Integrate Teams with independent per-agent member identities through the approved provisioning and channel model.
6. Add AgentHive/Scout adapters based on feasibility spikes, verified APIs, authorization, and telemetry availability.

## 11. Validation strategy
Contract tests for every adapter; end-to-end tests for create/test/run/cancel/reconnect; simulated offline runner and duplicate events; permission-denied and approval-expiry tests; cross-agent context isolation tests; accessibility review and usability test of creation wizard.

## 12. Risks and open questions
- Runtime API availability and differences in cancellation/streaming semantics.
- Identity propagation between user, control plane, and remote runtime.
- Teams per-agent identity provisioning and app/tenant policy restrictions.
- Long-running agent reliability, cost control, and potentially sensitive execution logs.

Resolve through short integration spikes rather than assuming platform features.
