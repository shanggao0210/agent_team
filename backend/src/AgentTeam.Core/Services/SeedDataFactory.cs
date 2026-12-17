using AgentTeam.Core.Models;

namespace AgentTeam.Core.Services;

public static class SeedDataFactory
{
    public static string GetInitials(string name)
    {
        var parts = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "AG";
        if (parts.Length == 1) return parts[0][..Math.Min(2, parts[0].Length)].ToUpperInvariant();
        return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";
    }

    /// <summary>
    /// Clean initial baseline for real Local and Remote (Azure) modes:
    /// zero pre-seeded Local PC runners, agents, tasks, runs, or schedules —
    /// keeps only the post-MVP adapter placeholders so the user registers their real Local PC runner from scratch.
    /// </summary>
    public static WorkspaceSnapshot CreateCleanBaseline()
    {
        var defaultSeed = CreateDefaultSeed();
        return new WorkspaceSnapshot
        {
            Agents = [],
            Runtimes = defaultSeed.Runtimes.Where(r => !r.IsMvpSupported).ToList(),
            Tasks = [],
            Runs = [],
            Schedules = [],
            AuditEvents = []
        };
    }

    public static WorkspaceSnapshot CreateDefaultSeed()
    {
        var now = DateTimeOffset.UtcNow;
        string MinsAgo(int m) => now.AddMinutes(-m).ToString("O");
        string HoursAhead(int h) => now.AddHours(h).ToString("O");

        const string sampleReport = """
            # Local Repository Summary — agent_team

            **Scanned Path:** `D:\Workspace\Code\agent_team`  
            **Runtime:** Local PC — Primary Runner (Copilot CLI wrapped by Agency)

            ## Key Documents Found
            1. `doc/Requirements.md` — Product vision, P0–P2 requirements, browser-first UX, mandatory per-agent Teams identities.
            2. `doc/Technical Design.md` — BFF + Orchestrator + Runtime Adapter architecture, runtime-type pinning policy, DevBox before AgentHive sequence.
            3. `doc/MVP Specification.md` — Hosted web app MVP, no auth required, local runner only (Copilot CLI via Agency), full PC filesystem access.

            ## Repository Status
            - Branch: `main` (clean working tree)
            - Next milestone: End-to-end MVP backend wired to Local SQLite/Storage with pluggable Azure providers.
            """;

        const string sampleDiagReport = """
            # Local Runner Diagnostics — Agency Gateway

            **Scanned Path:** `%LOCALAPPDATA%\Agency\logs`  
            **Runtime:** Local PC — Primary Runner

            ## Findings
            - Analyzed 480 log entries from the past 2 hours.
            - **14 transient HTTP 429 / retry backoff warnings** observed during batch ADO queries.
            - Average Copilot CLI startup latency: **1.8s** (healthy).

            ## Recommended Action
            Confirm whether exponential backoff max-wait should be raised from 4s to 10s for large sprint queries.
            """;

        var runtimes = new List<RuntimeInstance>
        {
            new()
            {
                Id = "rt-local-primary",
                Name = "Local PC — Primary Runner",
                Type = "local_pc",
                Engine = "Copilot CLI wrapped by Agency",
                IsMvpSupported = true,
                AvailabilityLabel = "MVP Supported",
                Connectivity = "online",
                Endpoint = "Outbound pairing (WebSocket / SSE)",
                ConnectionMode = "outbound_pairing",
                LauncherCommand = "agency copilot",
                ExecutionProtocol = "jsonl",
                DefaultWorkingDir = @"D:\Workspace\Code",
                ArtifactDir = @"%LOCALAPPDATA%\AgentTeam\artifacts",
                DefaultModel = "auto",
                McpPolicy = "explicit_only",
                DisableAutoUpdate = true,
                SandboxShell = false,
                MaxConcurrentRuns = 2,
                RunTimeoutMinutes = 30,
                Labels = ["windows", "primary"],
                HostMetadata = new RunnerHostMetadata
                {
                    Hostname = Environment.MachineName,
                    Os = $"{Environment.OSVersion.Platform} ({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture})",
                    AgencyVersion = "2026.12.14.5",
                    CopilotCliVersion = "1.0.124",
                    AuthStatus = "authenticated"
                },
                FilesystemScope = "Anywhere on local PC (subject to agent tool allowlist)",
                Capabilities =
                [
                    "Real task execution",
                    "JSONL event streaming",
                    "Artifact export",
                    "Cancellation",
                    "Scheduled triggers"
                ],
                UnsupportedCapabilities = ["Cross-type automatic migration"],
                LastHeartbeatAt = MinsAgo(1)
            },
            new()
            {
                Id = "rt-devbox-future",
                Name = "DevBox Adapter",
                Type = "devbox",
                Engine = "Enrolled DevBox Runner",
                IsMvpSupported = false,
                AvailabilityLabel = "Post-MVP — Next Adapter Target",
                Connectivity = "offline",
                Endpoint = "Not connected",
                FilesystemScope = "Enrolled DevBox workspace (planned)",
                Capabilities = ["Same-type multi-instance assignment (planned)"],
                UnsupportedCapabilities = ["Not connected in MVP"]
            },
            new()
            {
                Id = "rt-agenthive-future",
                Name = "AgentHive Adapter",
                Type = "agenthive",
                Engine = "AgentHive Remote Runtime",
                IsMvpSupported = false,
                AvailabilityLabel = "Post-MVP — Later Target",
                Connectivity = "offline",
                Endpoint = "Not connected",
                FilesystemScope = "Remote repository sandbox (planned)",
                Capabilities = ["Remote repository investigation (planned)"],
                UnsupportedCapabilities = ["Not connected in MVP"]
            },
            new()
            {
                Id = "rt-scout-future",
                Name = "Microsoft Scout Adapter",
                Type = "scout",
                Engine = "Microsoft Scout Runtime",
                IsMvpSupported = false,
                AvailabilityLabel = "Post-MVP — Later Target",
                Connectivity = "offline",
                Endpoint = "Not connected",
                FilesystemScope = "Pending API & authorization discovery",
                Capabilities = ["Discovery spike required"],
                UnsupportedCapabilities = ["Not connected in MVP"]
            }
        };

        var agents = new List<AgentDefinition>
        {
            new()
            {
                Id = "agent-repo-analyst",
                Name = "Maya",
                AvatarInitials = "MY",
                AvatarStyle = "analyst",
                AccentColor = "#0d9488",
                Role = "Repo Analyst",
                TeamGroup = "Architecture & Code",
                Tagline = "Maps local codebases, tracks git history, and drafts crisp architecture briefs.",
                Instructions = "Analyze local repositories, summarize key design documents and code structure, and produce a concise Markdown report artifact.",
                AllowedTools = ["fs_read", "git_read"],
                RuntimeType = "local_pc",
                DefaultRuntimeId = "rt-local-primary",
                Lifecycle = "active",
                ExecutionState = "idle",
                LastRunId = "run-demo-001",
                LastActivityAt = MinsAgo(18),
                CurrentVersion = 1,
                CoachingNotes =
                [
                    new CoachingNote
                    {
                        Id = "cn-maya-1",
                        CreatedAt = MinsAgo(15),
                        Category = "praise",
                        Text = "Crisp, well-structured repository summary with accurate file links and zero fluff."
                    }
                ],
                Versions =
                [
                    new AgentVersion
                    {
                        Version = 1,
                        CreatedAt = MinsAgo(120),
                        Summary = "Joined the squad after passing Local PC dry-run",
                        Name = "Maya",
                        Role = "Repo Analyst",
                        Instructions = "Analyze local repositories, summarize key design documents and code structure, and produce a concise Markdown report artifact.",
                        AllowedTools = ["fs_read", "git_read"],
                        RuntimeType = "local_pc",
                        DefaultRuntimeId = "rt-local-primary"
                    }
                ],
                CreatedAt = MinsAgo(120),
                UpdatedAt = MinsAgo(120)
            },
            new()
            {
                Id = "agent-ado-coord",
                Name = "Liam",
                AvatarInitials = "LM",
                AvatarStyle = "coordinator",
                AccentColor = "#2563eb",
                Role = "ADO Sprint Coordinator",
                TeamGroup = "Sprint & Delivery",
                Tagline = "Keeps sprint backlogs organized, flags blockers, and prepares morning digests.",
                Instructions = "Inspect Azure DevOps sprint items and local notes to prepare clear daily standup summaries and highlight unassigned or blocked tasks.",
                AllowedTools = ["ado_read", "fs_read"],
                RuntimeType = "local_pc",
                DefaultRuntimeId = "rt-local-primary",
                Lifecycle = "active",
                ExecutionState = "idle",
                LastRunId = "run-liam-003",
                LastActivityAt = MinsAgo(42),
                CurrentVersion = 1,
                CoachingNotes =
                [
                    new CoachingNote
                    {
                        Id = "cn-liam-1",
                        CreatedAt = MinsAgo(35),
                        Category = "coaching",
                        Text = "Hit an ADO rate-limit failure on the previous sprint pull; add retry guidance and prioritize P0 blockers first."
                    }
                ],
                Versions =
                [
                    new AgentVersion
                    {
                        Version = 1,
                        CreatedAt = MinsAgo(90),
                        Summary = "Joined the squad on Local PC runner",
                        Name = "Liam",
                        Role = "ADO Sprint Coordinator",
                        Instructions = "Inspect Azure DevOps sprint items and local notes to prepare clear daily standup summaries and highlight unassigned or blocked tasks.",
                        AllowedTools = ["ado_read", "fs_read"],
                        RuntimeType = "local_pc",
                        DefaultRuntimeId = "rt-local-primary"
                    }
                ],
                CreatedAt = MinsAgo(90),
                UpdatedAt = MinsAgo(90)
            },
            new()
            {
                Id = "agent-ops-investigator",
                Name = "Sam",
                AvatarInitials = "SM",
                AvatarStyle = "ops",
                AccentColor = "#d97706",
                Role = "Ops & Log Investigator",
                TeamGroup = "Ops & Diagnostics",
                Tagline = "Scans local runner logs, correlates latency spikes, and builds root-cause timelines.",
                Instructions = "Examine local runner diagnostics and Agency CLI logs to identify error spikes, correlate timestamps, and recommend concrete threshold or retry adjustments.",
                AllowedTools = ["fs_read", "shell_exec"],
                RuntimeType = "local_pc",
                DefaultRuntimeId = "rt-local-primary",
                Lifecycle = "active",
                ExecutionState = "idle",
                LastRunId = "run-sam-001",
                LastActivityAt = MinsAgo(59),
                CurrentVersion = 1,
                CoachingNotes =
                [
                    new CoachingNote
                    {
                        Id = "cn-sam-1",
                        CreatedAt = MinsAgo(55),
                        Category = "goal",
                        Text = "Baseline Agency runner retry latencies across daily batch runs and flag any timeout drift."
                    }
                ],
                Versions =
                [
                    new AgentVersion
                    {
                        Version = 1,
                        CreatedAt = MinsAgo(160),
                        Summary = "Onboarded on Local PC with read-only log & shell diagnostics",
                        Name = "Sam",
                        Role = "Ops & Log Investigator",
                        Instructions = "Examine local runner diagnostics and Agency CLI logs to identify error spikes, correlate timestamps, and recommend concrete threshold or retry adjustments.",
                        AllowedTools = ["fs_read", "shell_exec"],
                        RuntimeType = "local_pc",
                        DefaultRuntimeId = "rt-local-primary"
                    }
                ],
                CreatedAt = MinsAgo(160),
                UpdatedAt = MinsAgo(160)
            }
        };

        var tasks = new List<TaskRecord>
        {
            new()
            {
                Id = "task-demo-001",
                Objective = "Summarize the local agent_team repository and list key specification documents",
                Inputs = @"Target path: D:\Workspace\Code\agent_team (read-only)",
                AgentId = "agent-repo-analyst",
                RuntimeId = "rt-local-primary",
                RuntimeType = "local_pc",
                Priority = "normal",
                LatestRunId = "run-demo-001",
                CreatedAt = MinsAgo(20)
            },
            new()
            {
                Id = "task-sam-001",
                Objective = "Analyze Agency local runner logs for recent timeout spikes and summarize root causes",
                Inputs = @"Log directory: %LOCALAPPDATA%\Agency\logs",
                AgentId = "agent-ops-investigator",
                RuntimeId = "rt-local-primary",
                RuntimeType = "local_pc",
                Priority = "normal",
                LatestRunId = "run-sam-001",
                CreatedAt = MinsAgo(62)
            },
            new()
            {
                Id = "task-maya-002",
                Objective = "Check git commit history and document recent MVP scope decisions",
                Inputs = @"Target path: D:\Workspace\Code\agent_team\doc",
                AgentId = "agent-repo-analyst",
                RuntimeId = "rt-local-primary",
                RuntimeType = "local_pc",
                Priority = "normal",
                LatestRunId = "run-maya-002",
                CreatedAt = MinsAgo(95)
            },
            new()
            {
                Id = "task-liam-001",
                Objective = "Draft morning standup summary of active sprint work items and unassigned bugs",
                Inputs = "Iteration: Current Sprint · Read-only ADO query",
                AgentId = "agent-ado-coord",
                RuntimeId = "rt-local-primary",
                RuntimeType = "local_pc",
                Priority = "normal",
                LatestRunId = "run-liam-001",
                CreatedAt = MinsAgo(150)
            },
            new()
            {
                Id = "task-liam-002",
                Objective = "Compile weekly horizontal NPE buildout completion roll-up",
                Inputs = @"Area path: IC3\NPE Buildout",
                AgentId = "agent-ado-coord",
                RuntimeId = "rt-local-primary",
                RuntimeType = "local_pc",
                Priority = "high",
                LatestRunId = "run-liam-002",
                CreatedAt = MinsAgo(85)
            },
            new()
            {
                Id = "task-liam-003",
                Objective = "Pull full cross-team dependency backlog across 18 ADO queries",
                Inputs = "Iteration: Sprint 42 · Broad query batch",
                AgentId = "agent-ado-coord",
                RuntimeId = "rt-local-primary",
                RuntimeType = "local_pc",
                Priority = "normal",
                LatestRunId = "run-liam-003",
                CreatedAt = MinsAgo(45)
            }
        };

        var runs = new List<RunRecord>
        {
            new()
            {
                Id = "run-demo-001",
                TaskId = "task-demo-001",
                AgentId = "agent-repo-analyst",
                AgentVersion = 1,
                RuntimeId = "rt-local-primary",
                RuntimeType = "local_pc",
                State = "completed",
                StartedAt = MinsAgo(20),
                EndedAt = MinsAgo(18),
                ManagerRating = 5,
                ManagerFeedback = "Accurate, well-organized summary with a ready-to-share markdown report.",
                Output = @"Completed read-only summary of D:\Workspace\Code\agent_team. Found 3 specification documents and exported repo-summary.md.",
                Logs =
                [
                    $"[{MinsAgo(20)}] [orchestrator] Task task-demo-001 accepted; pinned runtime type: local_pc",
                    $"[{MinsAgo(20)}] [rt-local-primary] Agency launcher started Copilot CLI session",
                    $"[{MinsAgo(19)}] [tool:fs_read] Listed D:\\Workspace\\Code\\agent_team\\doc (3 files)",
                    $"[{MinsAgo(19)}] [tool:git_read] Checked git status and latest commit on main",
                    $"[{MinsAgo(18)}] [artifact] Saved repo-summary.md ({sampleReport.Length} bytes)",
                    $"[{MinsAgo(18)}] [rt-local-primary] Run run-demo-001 reached terminal state: completed"
                ],
                Events =
                [
                    new RunEvent
                    {
                        Id = "evt-001", RunId = "run-demo-001", Sequence = 1, Timestamp = MinsAgo(20),
                        Type = "queued", Actor = "orchestrator", Summary = "Task queued for Local PC — Primary Runner",
                        RawPayload = new() { ["runtimeId"] = "rt-local-primary", ["runtimeType"] = "local_pc" }
                    },
                    new RunEvent
                    {
                        Id = "evt-002", RunId = "run-demo-001", Sequence = 2, Timestamp = MinsAgo(20),
                        Type = "started", Actor = "rt-local-primary", Summary = "Agency started Copilot CLI execution",
                        RawPayload = new() { ["engine"] = "agency-copilot", ["agentVersion"] = 1 }
                    },
                    new RunEvent
                    {
                        Id = "evt-003", RunId = "run-demo-001", Sequence = 3, Timestamp = MinsAgo(19),
                        Type = "tool_called", Actor = "agent-repo-analyst", Summary = @"Called fs_read on D:\Workspace\Code\agent_team\doc",
                        RawPayload = new() { ["tool"] = "fs_read", ["filesMatched"] = 3 }
                    },
                    new RunEvent
                    {
                        Id = "evt-004", RunId = "run-demo-001", Sequence = 4, Timestamp = MinsAgo(18),
                        Type = "artifact_created", Actor = "rt-local-primary", Summary = "Created artifact repo-summary.md",
                        RawPayload = new() { ["artifactId"] = "art-demo-001", ["name"] = "repo-summary.md" }
                    },
                    new RunEvent
                    {
                        Id = "evt-005", RunId = "run-demo-001", Sequence = 5, Timestamp = MinsAgo(18),
                        Type = "completed", Actor = "rt-local-primary", Summary = "Run completed successfully with 1 artifact",
                        RawPayload = new() { ["exitCode"] = 0, ["artifacts"] = 1 }
                    }
                ],
                Artifacts =
                [
                    new ArtifactRecord
                    {
                        Id = "art-demo-001", RunId = "run-demo-001", Name = "repo-summary.md",
                        MimeType = "text/markdown", SizeBytes = sampleReport.Length, CreatedAt = MinsAgo(18),
                        Content = sampleReport
                    }
                ]
            },
            new()
            {
                Id = "run-liam-003",
                TaskId = "task-liam-003",
                AgentId = "agent-ado-coord",
                AgentVersion = 1,
                RuntimeId = "rt-local-primary",
                RuntimeType = "local_pc",
                State = "failed",
                StartedAt = MinsAgo(45),
                EndedAt = MinsAgo(42),
                ManagerRating = 3,
                ErrorMessage = "Azure DevOps query batch exceeded rate limit on query 14/18 (HTTP 429).",
                Logs =
                [
                    $"[{MinsAgo(45)}] [rt-local-primary] Started ADO backlog scan for Sprint 42",
                    $"[{MinsAgo(43)}] [tool:ado_read] Completed 13/18 queries",
                    $"[{MinsAgo(42)}] [error] HTTP 429 Too Many Requests from ADO API; run stopped cleanly"
                ],
                Events =
                [
                    new RunEvent
                    {
                        Id = "evt-l3-1", RunId = "run-liam-003", Sequence = 1, Timestamp = MinsAgo(45),
                        Type = "started", Actor = "rt-local-primary", Summary = "Started Sprint 42 cross-team dependency pull",
                        RawPayload = new() { ["queriesPlanned"] = 18 }
                    },
                    new RunEvent
                    {
                        Id = "evt-l3-2", RunId = "run-liam-003", Sequence = 2, Timestamp = MinsAgo(42),
                        Type = "failed", Actor = "rt-local-primary", Summary = "Failed on query 14/18 due to Azure DevOps HTTP 429 rate limit",
                        RawPayload = new() { ["status"] = 429, ["completedQueries"] = 13 }
                    }
                ],
                Artifacts = []
            },
            new()
            {
                Id = "run-sam-001",
                TaskId = "task-sam-001",
                AgentId = "agent-ops-investigator",
                AgentVersion = 1,
                RuntimeId = "rt-local-primary",
                RuntimeType = "local_pc",
                State = "completed",
                StartedAt = MinsAgo(62),
                EndedAt = MinsAgo(59),
                ManagerRating = 4,
                Output = "Analyzed 480 local Agency log entries and exported runner-diagnostics.md with root-cause timestamps.",
                AttentionNote = "14 transient retry backoff warnings detected during batch ADO calls — confirm raising max-wait threshold from 4s to 10s.",
                Logs =
                [
                    $"[{MinsAgo(62)}] [rt-local-primary] Started Agency log scan",
                    $"[{MinsAgo(61)}] [tool:fs_read] Parsed 480 entries in %LOCALAPPDATA%\\Agency\\logs",
                    $"[{MinsAgo(59)}] [artifact] Saved runner-diagnostics.md ({sampleDiagReport.Length} bytes)",
                    $"[{MinsAgo(59)}] [rt-local-primary] Run run-sam-001 completed cleanly"
                ],
                Events =
                [
                    new RunEvent
                    {
                        Id = "evt-s1-1", RunId = "run-sam-001", Sequence = 1, Timestamp = MinsAgo(62),
                        Type = "started", Actor = "rt-local-primary", Summary = "Started local runner log inspection",
                        RawPayload = new() { ["directory"] = @"%LOCALAPPDATA%\Agency\logs" }
                    },
                    new RunEvent
                    {
                        Id = "evt-s1-2", RunId = "run-sam-001", Sequence = 2, Timestamp = MinsAgo(59),
                        Type = "completed", Actor = "rt-local-primary", Summary = "Completed log diagnostics with 1 threshold recommendation",
                        RawPayload = new() { ["exitCode"] = 0, ["artifacts"] = 1 }
                    }
                ],
                Artifacts =
                [
                    new ArtifactRecord
                    {
                        Id = "art-sam-001", RunId = "run-sam-001", Name = "runner-diagnostics.md",
                        MimeType = "text/markdown", SizeBytes = sampleDiagReport.Length, CreatedAt = MinsAgo(59),
                        Content = sampleDiagReport
                    }
                ]
            },
            new()
            {
                Id = "run-liam-002",
                TaskId = "task-liam-002",
                AgentId = "agent-ado-coord",
                AgentVersion = 1,
                RuntimeId = "rt-local-primary",
                RuntimeType = "local_pc",
                State = "completed",
                StartedAt = MinsAgo(85),
                EndedAt = MinsAgo(82),
                ManagerRating = 4,
                Output = "Compiled weekly NPE horizontal roll-up across 24 services and flagged 3 stalled owners.",
                AttentionNote = "3 NPE buildout services are stalled awaiting owner handoff approval.",
                Logs = [$"[{MinsAgo(82)}] [rt-local-primary] Exported npe-rollup.md"],
                Events =
                [
                    new RunEvent
                    {
                        Id = "evt-l2-1", RunId = "run-liam-002", Sequence = 1, Timestamp = MinsAgo(82),
                        Type = "completed", Actor = "rt-local-primary", Summary = "Shipped weekly NPE buildout roll-up report",
                        RawPayload = new() { ["servicesScanned"] = 24 }
                    }
                ],
                Artifacts =
                [
                    new ArtifactRecord
                    {
                        Id = "art-liam-002", RunId = "run-liam-002", Name = "npe-rollup.md",
                        MimeType = "text/markdown", SizeBytes = 94, CreatedAt = MinsAgo(82),
                        Content = "# Weekly NPE Buildout Roll-up\n\n- 21/24 services on track\n- 3 services awaiting owner handoff\n"
                    }
                ]
            },
            new()
            {
                Id = "run-maya-002",
                TaskId = "task-maya-002",
                AgentId = "agent-repo-analyst",
                AgentVersion = 1,
                RuntimeId = "rt-local-primary",
                RuntimeType = "local_pc",
                State = "completed",
                StartedAt = MinsAgo(95),
                EndedAt = MinsAgo(94),
                ManagerRating = 5,
                Output = "Documented all finalized MVP scope decisions from recent git commits.",
                Logs = [$"[{MinsAgo(94)}] [rt-local-primary] Run run-maya-002 completed cleanly"],
                Events =
                [
                    new RunEvent
                    {
                        Id = "evt-m2-1", RunId = "run-maya-002", Sequence = 1, Timestamp = MinsAgo(94),
                        Type = "completed", Actor = "rt-local-primary", Summary = "Summarized recent git commits and MVP decisions",
                        RawPayload = new() { ["commitsReviewed"] = 2 }
                    }
                ],
                Artifacts =
                [
                    new ArtifactRecord
                    {
                        Id = "art-maya-002", RunId = "run-maya-002", Name = "mvp-decisions.md",
                        MimeType = "text/markdown", SizeBytes = 112, CreatedAt = MinsAgo(94),
                        Content = "# Finalized MVP Decisions\n\n- Hosted web app\n- No auth in MVP\n- Local PC runner (agency copilot)\n"
                    }
                ]
            },
            new()
            {
                Id = "run-liam-001",
                TaskId = "task-liam-001",
                AgentId = "agent-ado-coord",
                AgentVersion = 1,
                RuntimeId = "rt-local-primary",
                RuntimeType = "local_pc",
                State = "completed",
                StartedAt = MinsAgo(150),
                EndedAt = MinsAgo(148),
                ManagerRating = 4,
                Output = "Prepared morning standup brief covering 11 active work items and 2 unassigned P1 bugs.",
                AttentionNote = "2 unassigned P1 bugs in the current sprint need an owner before tomorrow's triage.",
                Logs = [$"[{MinsAgo(148)}] [rt-local-primary] Run run-liam-001 completed cleanly"],
                Events =
                [
                    new RunEvent
                    {
                        Id = "evt-l1-1", RunId = "run-liam-001", Sequence = 1, Timestamp = MinsAgo(148),
                        Type = "completed", Actor = "rt-local-primary", Summary = "Delivered morning sprint standup brief",
                        RawPayload = new() { ["itemsReviewed"] = 11 }
                    }
                ],
                Artifacts =
                [
                    new ArtifactRecord
                    {
                        Id = "art-liam-001", RunId = "run-liam-001", Name = "standup-brief.md",
                        MimeType = "text/markdown", SizeBytes = 94, CreatedAt = MinsAgo(148),
                        Content = "# Morning Sprint Standup\n\n- 11 active items\n- 2 unassigned P1 bugs flagged for triage\n"
                    }
                ]
            }
        };

        var schedules = new List<ScheduleRecord>
        {
            new()
            {
                Id = "sched-maya-once-001",
                Name = "Architecture Review Brief for Next Milestone",
                Objective = "Compile updated component boundaries and open design risks ahead of the architecture review",
                Inputs = @"Path: D:\Workspace\Code\agent_team\doc",
                AgentId = "agent-repo-analyst",
                RuntimeId = "rt-local-primary",
                Priority = "high",
                Frequency = "once",
                RunAt = HoursAhead(5)[..16],
                Timezone = TimeZoneInfo.Local.Id,
                Enabled = true,
                NextOccurrenceAt = HoursAhead(5),
                CreatedAt = MinsAgo(50)
            },
            new()
            {
                Id = "sched-liam-001",
                Name = "Morning Sprint Blocker & Unassigned Bug Sweep",
                Objective = "Query active sprint work items in smaller batches and highlight unassigned P0/P1 bugs",
                Inputs = "Iteration: Current Sprint · Batched ADO query",
                AgentId = "agent-ado-coord",
                RuntimeId = "rt-local-primary",
                Priority = "high",
                Frequency = "daily",
                RunAt = "08:30",
                Timezone = TimeZoneInfo.Local.Id,
                Enabled = true,
                NextOccurrenceAt = HoursAhead(13),
                LastRunId = "run-liam-001",
                LastTriggeredAt = MinsAgo(150),
                CreatedAt = MinsAgo(130)
            },
            new()
            {
                Id = "sched-demo-001",
                Name = "Daily Morning Repo Check",
                Objective = "Inspect local agent_team repository for uncommitted changes and summarize recent commits",
                Inputs = @"Path: D:\Workspace\Code\agent_team",
                AgentId = "agent-repo-analyst",
                RuntimeId = "rt-local-primary",
                Priority = "normal",
                Frequency = "daily",
                RunAt = "09:00",
                Timezone = TimeZoneInfo.Local.Id,
                Enabled = true,
                NextOccurrenceAt = HoursAhead(14),
                LastRunId = "run-demo-001",
                LastTriggeredAt = MinsAgo(20),
                CreatedAt = MinsAgo(110)
            },
            new()
            {
                Id = "sched-sam-001",
                Name = "Weekly Runner Health & Log Rotation Audit",
                Objective = "Audit Agency CLI log sizes, retry frequencies, and p95 startup timings across the week",
                Inputs = @"Log directory: %LOCALAPPDATA%\Agency\logs",
                AgentId = "agent-ops-investigator",
                RuntimeId = "rt-local-primary",
                Priority = "normal",
                Frequency = "weekly",
                RunAt = "18:00",
                Timezone = TimeZoneInfo.Local.Id,
                Enabled = false,
                NextOccurrenceAt = HoursAhead(30),
                LastRunId = "run-sam-001",
                LastTriggeredAt = MinsAgo(62),
                CreatedAt = MinsAgo(140)
            }
        };

        var audit = new List<AuditEvent>
        {
            new()
            {
                Id = "aud-001",
                Timestamp = MinsAgo(120),
                Actor = "local-user",
                Action = "agent.activated",
                TargetType = "agent",
                TargetId = "agent-repo-analyst",
                Details = "Activated Maya (Repo Analyst v1) on Local PC (tools: fs_read, git_read)"
            },
            new()
            {
                Id = "aud-002",
                Timestamp = MinsAgo(20),
                Actor = "local-user",
                Action = "task.started",
                TargetType = "run",
                TargetId = "run-demo-001",
                Details = "Started task-demo-001 on rt-local-primary"
            }
        };

        return new WorkspaceSnapshot
        {
            Agents = agents,
            Runtimes = runtimes,
            Tasks = tasks,
            Runs = runs,
            Schedules = schedules,
            AuditEvents = audit
        };
    }
}
