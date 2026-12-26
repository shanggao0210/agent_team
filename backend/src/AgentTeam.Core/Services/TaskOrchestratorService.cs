using System.Collections.Concurrent;
using AgentTeam.Core.Contracts;
using AgentTeam.Core.Models;
using AgentTeam.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentTeam.Core.Services;

/// <summary>
/// Provider-agnostic orchestrator enforcing runtime-type pinning, durable state transitions,
/// honest cancellation, versioning/rollback, schedules, and artifact storage across Local and Azure providers.
/// </summary>
public sealed partial class TaskOrchestratorService
{
    private readonly IDataStore _dataStore;
    private readonly IArtifactStorage _artifactStorage;
    private readonly IEventBus _eventBus;
    private readonly ISecretProvider _secretProvider;
    private readonly IReadOnlyDictionary<string, IRuntimeAdapter> _adapters;
    private readonly ResourceProviderOptions _providerOptions;
    private readonly RunnerOptions _runnerOptions;
    private readonly ILogger<TaskOrchestratorService> _logger;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _runLocks = new();
    // Deletion must exclude new assignments as well as schedule edits and scheduler ticks.
    private readonly SemaphoreSlim _scheduleGate = new(1, 1);

    private async Task<T> WithScheduleGateAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await _scheduleGate.WaitAsync(ct);
        try { return await action(); }
        finally { _scheduleGate.Release(); }
    }

    public TaskOrchestratorService(
        IDataStore dataStore,
        IArtifactStorage artifactStorage,
        IEventBus eventBus,
        ISecretProvider secretProvider,
        IEnumerable<IRuntimeAdapter> adapters,
        IOptions<ResourceProviderOptions> providerOptions,
        IOptions<RunnerOptions> runnerOptions,
        ILogger<TaskOrchestratorService> logger,
        TimeProvider? clock = null)
    {
        _dataStore = dataStore;
        _artifactStorage = artifactStorage;
        _eventBus = eventBus;
        _secretProvider = secretProvider;
        _adapters = adapters.ToDictionary(a => a.RuntimeType, StringComparer.OrdinalIgnoreCase);
        _providerOptions = providerOptions.Value;
        _runnerOptions = runnerOptions.Value;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    public ProviderStatusInfo GetProviderStatus() => new()
    {
        DefaultMode = _providerOptions.Mode.ToString(),
        Database = _dataStore.ProviderName,
        Storage = _artifactStorage.ProviderName,
        Secrets = _secretProvider.ProviderName,
        EventBus = _eventBus.ProviderName,
        RunnerExecutionMode = _runnerOptions.ExecutionMode.ToString()
    };

    public async Task InitializeAndSeedAsync(CancellationToken ct = default)
    {
        await _dataStore.InitializeAsync(ct);
        var existingRuntimes = await _dataStore.GetRuntimesAsync(ct);
        if (existingRuntimes.Count == 0)
        {
            await ResetWorkspaceAsync(_providerOptions.SeedDemoData, ct);
        }
        else if (Hosted)
        {
            await MigrateSimulatorBindingsAsync(existingRuntimes, ct);
            await RepairAgentStatesAsync(ct);
            await ReconcileDevicesAsync(ct);
        }
    }

    public Task<WorkspaceSnapshot> GetSnapshotAsync(CancellationToken ct = default)
        => _dataStore.GetSnapshotAsync(ct);

    public Task<WorkspaceSnapshot> ResetDemoDataAsync(CancellationToken ct = default)
        => ResetWorkspaceAsync(includeDemoData: true, ct);

    public async Task<WorkspaceSnapshot> ResetWorkspaceAsync(bool includeDemoData, CancellationToken ct = default)
    {
        var seed = includeDemoData
            ? SeedDataFactory.CreateDefaultSeed()
            : SeedDataFactory.CreateCleanBaseline();

        // Persist any seeded artifacts into the active IArtifactStorage (Local filesystem or Azure Blob)
        var runsWithStoredArtifacts = new List<RunRecord>(seed.Runs.Count);
        foreach (var run in seed.Runs)
        {
            var storedArts = new List<ArtifactRecord>(run.Artifacts.Count);
            foreach (var art in run.Artifacts)
            {
                var info = await _artifactStorage.PutTextAsync(
                    run.Id, art.Id, art.Name, art.MimeType, art.Content, ct);
                storedArts.Add(art with
                {
                    StorageKey = info.StorageKey,
                    SizeBytes = info.SizeBytes
                });
            }
            runsWithStoredArtifacts.Add(run with { Artifacts = storedArts });
        }

        var normalizedSeed = seed with { Runs = runsWithStoredArtifacts };
        await _dataStore.ResetAllAsync(normalizedSeed, ct);
        await NotifyAsync("state_changed", null, ct);
        return normalizedSeed;
    }

    // ---------- Agents ----------

    public async Task<AgentDefinition> CreateAgentAsync(CreateAgentRequest req, CancellationToken ct = default)
    {
        await ValidateBindingAsync(req.RuntimeType, req.DefaultRuntimeId, req.AllowedTools, ct);
        var nowIso = UtcNow();
        var id = Uid("agent");
        var name = req.Name.Trim();
        var role = req.Role.Trim();
        var instructions = req.Instructions.Trim();
        var lifecycle = req.Lifecycle is "active" or "draft" ? req.Lifecycle : "draft";

        var agent = new AgentDefinition
        {
            Id = id,
            Name = name,
            AvatarInitials = SeedDataFactory.GetInitials(name),
            AvatarStyle = req.AvatarStyle ?? "analyst",
            AccentColor = req.AccentColor,
            Role = role,
            TeamGroup = req.TeamGroup?.Trim(),
            Tagline = req.Tagline?.Trim(),
            Instructions = instructions,
            AllowedTools = [.. req.AllowedTools],
            RuntimeType = req.RuntimeType,
            DefaultRuntimeId = req.DefaultRuntimeId,
            Lifecycle = lifecycle,
            ExecutionState = "idle",
            CurrentVersion = 1,
            CoachingNotes = [],
            Versions =
            [
                new AgentVersion
                {
                    Version = 1,
                    CreatedAt = nowIso,
                    Summary = lifecycle == "active"
                        ? "Created and activated via Agent Roster wizard"
                        : "Saved as draft via Agent Roster wizard",
                    Name = name,
                    Role = role,
                    Instructions = instructions,
                    AllowedTools = [.. req.AllowedTools],
                    RuntimeType = req.RuntimeType,
                    DefaultRuntimeId = req.DefaultRuntimeId
                }
            ],
            CreatedAt = nowIso,
            UpdatedAt = nowIso
        };

        await _dataStore.UpsertAgentAsync(agent, ct);
        await AuditAsync(
            lifecycle == "active" ? "agent.activated" : "agent.draft_saved",
            "agent", id, $"{agent.Name} v1 ({lifecycle}) pinned to {agent.RuntimeType}", ct);
        await NotifyAsync("state_changed", id, ct);
        return agent;
    }

    public async Task<AgentDefinition?> UpdateAgentAsync(string agentId, UpdateAgentRequest req, CancellationToken ct = default)
    {
        var existing = await _dataStore.GetAgentAsync(agentId, ct);
        if (existing is null) return null;

        await ValidateBindingAsync(existing.RuntimeType, req.DefaultRuntimeId, req.AllowedTools, ct);
        var nowIso = UtcNow();
        var nextVersion = existing.CurrentVersion + 1;
        var name = req.Name.Trim();
        var role = req.Role.Trim();
        var instructions = req.Instructions.Trim();

        var newVer = new AgentVersion
        {
            Version = nextVersion,
            CreatedAt = nowIso,
            Summary = string.IsNullOrWhiteSpace(req.Summary)
                ? $"Updated configuration (v{nextVersion})"
                : req.Summary.Trim(),
            Name = name,
            Role = role,
            Instructions = instructions,
            AllowedTools = [.. req.AllowedTools],
            RuntimeType = existing.RuntimeType,
            DefaultRuntimeId = req.DefaultRuntimeId
        };

        var updated = existing with
        {
            Name = name,
            AvatarInitials = SeedDataFactory.GetInitials(name),
            Role = role,
            Instructions = instructions,
            AllowedTools = [.. req.AllowedTools],
            DefaultRuntimeId = req.DefaultRuntimeId,
            CurrentVersion = nextVersion,
            UpdatedAt = nowIso,
            Versions = [newVer, .. existing.Versions]
        };

        if (!await _dataStore.TryUpdateAgentAsync(updated, ct)) return null;
        await AuditAsync("agent.updated", "agent", agentId, $"Saved v{nextVersion} for {updated.Name}", ct);
        await NotifyAsync("state_changed", agentId, ct);
        return updated;
    }

    public async Task<AgentDefinition?> RollbackAgentVersionAsync(string agentId, int targetVersion, CancellationToken ct = default)
    {
        var existing = await _dataStore.GetAgentAsync(agentId, ct);
        var found = existing?.Versions.FirstOrDefault(v => v.Version == targetVersion);
        if (existing is null || found is null) return null;
        await ValidateBindingAsync(existing.RuntimeType, found.DefaultRuntimeId ?? existing.DefaultRuntimeId, found.AllowedTools, ct);

        var nowIso = UtcNow();
        var nextVersion = existing.CurrentVersion + 1;
        var rollbackEntry = found with
        {
            Version = nextVersion,
            CreatedAt = nowIso,
            Summary = $"Rolled back to v{targetVersion}"
        };

        var updated = existing with
        {
            Name = found.Name,
            AvatarInitials = SeedDataFactory.GetInitials(found.Name),
            Role = found.Role,
            Instructions = found.Instructions,
            AllowedTools = [.. found.AllowedTools],
            DefaultRuntimeId = found.DefaultRuntimeId ?? existing.DefaultRuntimeId,
            CurrentVersion = nextVersion,
            UpdatedAt = nowIso,
            Versions = [rollbackEntry, .. existing.Versions]
        };

        if (!await _dataStore.TryUpdateAgentAsync(updated, ct)) return null;
        await AuditAsync("agent.rollback", "agent", agentId, $"Rolled back agent to v{targetVersion}", ct);
        await NotifyAsync("state_changed", agentId, ct);
        return updated;
    }

    public async Task<AgentDefinition?> DuplicateAgentAsync(string agentId, CancellationToken ct = default)
    {
        var source = await _dataStore.GetAgentAsync(agentId, ct);
        if (source is null) return null;

        return await CreateAgentAsync(new CreateAgentRequest
        {
            Name = $"{source.Name} (Copy)",
            Role = source.Role,
            TeamGroup = source.TeamGroup,
            Tagline = source.Tagline,
            Instructions = source.Instructions,
            AllowedTools = [.. source.AllowedTools.Where(t => t != RunnerActions.ShareReport)],
            RuntimeType = source.RuntimeType,
            DefaultRuntimeId = source.DefaultRuntimeId,
            AccentColor = source.AccentColor,
            AvatarStyle = source.AvatarStyle,
            Lifecycle = "draft"
        }, ct);
    }

    public async Task<AgentDefinition?> SetAgentLifecycleAsync(string agentId, string lifecycle, CancellationToken ct = default)
    {
        var existing = await _dataStore.GetAgentAsync(agentId, ct);
        if (existing is null) return null;

        var updated = existing with { Lifecycle = lifecycle, UpdatedAt = UtcNow() };
        if (!await _dataStore.TryUpdateAgentAsync(updated, ct)) return null;
        await AuditAsync($"agent.lifecycle.{lifecycle}", "agent", agentId, $"Changed agent lifecycle to {lifecycle}", ct);
        await NotifyAsync("state_changed", agentId, ct);
        return updated;
    }

    public Task<DeleteAgentResult> DeleteAgentAsync(string agentId, CancellationToken ct = default) =>
        WithScheduleGateAsync(async () =>
        {
            if (await _dataStore.GetAgentAsync(agentId, ct) is null) return DeleteAgentResult.NotFound;
            var runs = (await _dataStore.GetRunsAsync(ct)).Where(r => r.AgentId == agentId).ToList();
            if (runs.Any(r => !RunRecord.IsTerminal(r.State)))
                return DeleteAgentResult.Busy;

            // Keep the run IDs and inline content available for retry if external storage fails.
            try
            {
                foreach (var run in runs)
                    await _artifactStorage.DeleteRunArtifactsAsync(run.Id, ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "Failed to delete stored artifacts for agent {AgentId}", agentId);
                return DeleteAgentResult.ArtifactCleanupFailed;
            }

            await _dataStore.DeleteAgentAsync(agentId, ct);
            await AuditAsync("agent.deleted", "agent", agentId, "Deleted agent, schedules and work history", ct);
            await NotifyAsync("state_changed", agentId, ct);
            return DeleteAgentResult.Deleted;
        }, ct);

    public async Task<AgentDefinition?> AddCoachingNoteAsync(string agentId, AddCoachingNoteRequest req, CancellationToken ct = default)
    {
        var existing = await _dataStore.GetAgentAsync(agentId, ct);
        if (existing is null || string.IsNullOrWhiteSpace(req.Text)) return null;

        var note = new CoachingNote
        {
            Id = Uid("cn"),
            CreatedAt = UtcNow(),
            Category = req.Category,
            Text = req.Text.Trim()
        };

        var notes = new List<CoachingNote> { note };
        if (existing.CoachingNotes is not null) notes.AddRange(existing.CoachingNotes);

        var updated = existing with { CoachingNotes = notes, UpdatedAt = UtcNow() };
        if (!await _dataStore.TryUpdateAgentAsync(updated, ct)) return null;
        await AuditAsync("agent.coaching_note_added", "agent", agentId, $"Added {req.Category} note for 1-on-1 review", ct);
        await NotifyAsync("state_changed", agentId, ct);
        return updated;
    }

    public async Task<TestAgentConfigResult> TestAgentConfigAsync(TestAgentConfigRequest req, CancellationToken ct = default)
    {
        var runtime = await _dataStore.GetRuntimeAsync(req.RuntimeId, ct);
        if (runtime is null)
        {
            return new TestAgentConfigResult
            {
                Ok = false,
                CheckedAt = UtcNow(),
                RuntimeName = "Unknown runtime",
                Summary = "Selected runtime instance was not found.",
                Details = _runnerOptions.ExecutionMode == RunnerExecutionMode.HostedSimulation
                    ? ["Add the hosted simulator in Execution Environments before testing."]
                    : ["Select a registered Local PC runner before testing."]
            };
        }

        if (runtime.Device is not null)
        {
            var error = CheckDevice(runtime, req.AllowedTools);
            if (error is null && !IsOnline(runtime)) error = "Start the paired runner and check its heartbeat.";
            return new TestAgentConfigResult
            {
                Ok = error is null,
                RuntimeName = runtime.Name,
                CheckedAt = UtcNow(),
                Summary = error ?? $"Ready on {runtime.Name} (Agency Copilot).",
                Details = error is null
                    ? ["Runner heartbeat and local capabilities verified. No task was executed."]
                    : ["Check the device and its approved workspaces in Execution Environments."]
            };
        }

        if (req.AllowedTools.Any(RunnerActions.IsManaged))
            return new TestAgentConfigResult
            {
                Ok = false, RuntimeName = runtime.Name, CheckedAt = UtcNow(),
                Summary = "Managed tools require a paired runner.", Details = ["Choose a paired Local PC."]
            };
        if (_adapters.TryGetValue(AdapterType(runtime), out var adapter))
        {
            return await adapter.ValidateAsync(runtime, req.AllowedTools, req.AgentName, ct);
        }

        return new TestAgentConfigResult
        {
            Ok = false,
            CheckedAt = UtcNow(),
            RuntimeName = runtime.Name,
            Summary = $"{runtime.Name} ({runtime.Type}) adapter is not connected in the MVP.",
            Details = _runnerOptions.ExecutionMode == RunnerExecutionMode.HostedSimulation
                ? ["Select the hosted simulator before testing."]
                : ["MVP supports the Local PC runner only (Copilot CLI wrapped by Agency)."]
        };
    }

    // ---------- Tasks & Runs ----------

    public Task<StartTaskResult> StartTaskAsync(CreateTaskRequest req, CancellationToken ct = default)
        => WithScheduleGateAsync(() => StartTaskCoreAsync(req, null, ct), ct);

    private async Task<StartTaskResult> StartTaskCoreAsync(CreateTaskRequest req, ScheduleRecord? schedule, CancellationToken ct,
        TaskRecord? retryTask = null, string? retryOf = null)
    {
        if (string.IsNullOrWhiteSpace(req.Objective))
        {
            return new StartTaskResult { Ok = false, Error = "Task objective is required." };
        }

        var agent = await _dataStore.GetAgentAsync(req.AgentId, ct);
        if (agent is null)
        {
            return new StartTaskResult { Ok = false, Error = "Selected agent was not found." };
        }
        if (agent.Lifecycle != "active")
        {
            return new StartTaskResult
            {
                Ok = false,
                Error = $"Agent \"{agent.Name}\" is currently \"{agent.Lifecycle}\". Activate it in Agent Roster before assigning tasks."
            };
        }

        var runtime = await _dataStore.GetRuntimeAsync(req.RuntimeId, ct);
        if (runtime is null)
        {
            return new StartTaskResult { Ok = false, Error = "Selected runtime instance was not found." };
        }

        // Strict runtime-type pinning enforcement (never auto-switch across runtime types)
        if (!string.Equals(runtime.Type, agent.RuntimeType, StringComparison.OrdinalIgnoreCase))
        {
            return new StartTaskResult
            {
                Ok = false,
                Error = $"Runtime-type pinning violation: \"{agent.Name}\" is pinned to \"{agent.RuntimeType}\" and cannot run on \"{runtime.Type}\"."
            };
        }

        var paired = runtime.Device is not null;
        if (!RunnerProfile.AcceptsReport(runtime.Device?.Profile, req.Workspace, agent.AllowedTools, req.DelegatedReport))
            return new() { Ok = false, Error = "Permission mode or report sharing changed. Review the runner and create a new task or schedule." };
        if (!paired && (req.Workspace == RunnerProfile.Scratch || agent.AllowedTools.Any(RunnerActions.IsManaged)))
            return new() { Ok = false, Error = "Scratch tasks and managed tools require a paired runner." };
        if (paired)
        {
            var error = CheckDevice(runtime, agent.AllowedTools) ?? CheckWorkspace(runtime, req.Workspace, req.Repositories, agent.AllowedTools);
            if (error is not null) return new StartTaskResult { Ok = false, Error = error };
            if ((schedule?.RepositoryBinding ?? retryTask?.RepositoryBinding) is { } expected &&
                runtime.Device!.Profile!.Binding(req.Repositories) != expected)
                return new StartTaskResult { Ok = false, Error = "Runner policy or repository identity changed. Review and create a new task or schedule." };
        }
        else if (runtime.Connectivity != "online")
        {
            return new StartTaskResult
            {
                Ok = false,
                Error = $"Runner \"{runtime.Name}\" is {runtime.Connectivity}. Cannot start task and will not automatically fall back to another runtime type."
            };
        }

        _adapters.TryGetValue(AdapterType(runtime), out var adapter);
        if (!paired && adapter is null)
        {
            return new StartTaskResult
            {
                Ok = false,
                Error = $"No execution adapter registered for runtime type \"{runtime.Type}\"."
            };
        }

        var ts = UtcNow();
        var taskId = Uid("task");
        var runId = Guid.NewGuid().ToString();

        var task = new TaskRecord
        {
            Id = taskId,
            Objective = req.Objective.Trim(),
            Inputs = req.Inputs.Trim(),
            Workspace = paired ? req.Workspace : null,
            DelegatedReport = req.DelegatedReport,
            Repositories = paired ? req.Repositories : null,
            RepositoryBinding = runtime.Device?.Profile?.Binding(req.Repositories),
            AgentId = agent.Id,
            RuntimeId = runtime.Id,
            RuntimeType = runtime.Type,
            Priority = req.Priority,
            ScheduleId = req.ScheduleId,
            LatestRunId = runId,
            CreatedAt = ts
        };

        var run = new RunRecord
        {
            Id = runId,
            TaskId = taskId,
            RetryOf = retryOf,
            AgentId = agent.Id,
            AgentVersion = agent.CurrentVersion,
            RuntimeId = runtime.Id,
            RuntimeType = runtime.Type,
            State = "queued",
            Dispatch = paired ? new Dispatch(_clock.GetUtcNow().AddHours(24),
                LocalReportOnly: RunnerProfile.LocalReportOnly(req.Workspace, req.DelegatedReport),
                Delegated: req.DelegatedReport != null) : null,
            Revision = paired ? Revision() : null,
            StartedAt = ts,
            Logs =
            [
                $"[{ts}] [orchestrator] Task {taskId} created and queued on {runtime.Name} (pinned type: {runtime.Type})"
            ],
            Events =
            [
                new RunEvent
                {
                    Id = Uid("evt"),
                    RunId = runId,
                    Sequence = 1,
                    Timestamp = ts,
                    Type = "queued",
                    Actor = "orchestrator",
                    Summary = $"Task queued for {runtime.Name}",
                    RawPayload = new()
                    {
                        ["taskId"] = taskId,
                        ["runtimeId"] = runtime.Id,
                        ["priority"] = req.Priority
                    }
                }
            ],
            Artifacts = []
        };

        var runningAgent = agent with
        {
            ExecutionState = paired ? "waiting" : "running",
            CurrentTaskId = taskId,
            LastRunId = runId,
            LastActivityAt = ts
        };

        if (paired)
            return await QueueDeviceTaskAsync(task, run, runningAgent, schedule, ct);

        string? workingDirectory = null;
        if (_runnerOptions.ExecutionMode == RunnerExecutionMode.AgencyCopilot)
        {
            // Pin the directory used for recall and execution, even if the adapter waits for a slot.
            // Clarification adds prose to Inputs; never interpret it as a change of working directory.
            var pathInput = retryTask?.LocalDirectoryInput ?? retryTask?.Inputs ?? task.Inputs;
            var directory = Directory.Exists(pathInput) ? pathInput :
                Directory.Exists(runtime.DefaultWorkingDir?.Trim()) ? runtime.DefaultWorkingDir.Trim() : Directory.GetCurrentDirectory();
            workingDirectory = Path.GetFullPath(directory);
            var binding = "local:" + Digest(Path.TrimEndingDirectorySeparator(workingDirectory));
            if (task.Inputs != pathInput && retryTask?.RepositoryBinding is { } original && binding != original)
                return new() { Ok = false, Error = "The original working directory changed. Review it before starting a new task." };
            task = task with
            {
                RepositoryBinding = binding,
                LocalDirectoryInput = task.Inputs != pathInput && directory == pathInput ? pathInput : null
            };
        }
        var (usage, memory) = await RecallAsync(task, agent.CurrentVersion, ct);
        run = run with { MemoryUsed = usage };
        await _dataStore.UpsertTaskAsync(task, ct);
        await _dataStore.UpsertRunAsync(run, ct);
        await _dataStore.UpsertAgentAsync(runningAgent, ct);
        await AuditAsync("task.started", "run", runId, $"Assigned \"{task.Objective}\" to {agent.Name} on {runtime.Name}", ct);
        await NotifyAsync("run_updated", runId, ct);

        // Execute asynchronously through the runtime adapter
        var ctx = new RuntimeExecutionContext(run, task, runningAgent, runtime, ApplyRunProgressAsync, workingDirectory, memory);
        _ = Task.Run(async () =>
        {
            try
            {
                await adapter!.StartRunAsync(ctx, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled error executing run {RunId}", runId);
                await ApplyRunProgressAsync(new RunProgressUpdate
                {
                    NextRunState = "failed",
                    NextAgentExecutionState = "failed",
                    ErrorMessage = ex.Message,
                    EndedAt = UtcNow(),
                    LogLine = $"[error] Unhandled runner exception: {ex.Message}",
                    Event = new RunEvent
                    {
                        Id = Uid("evt"),
                        RunId = runId,
                        Sequence = 0, // assigned atomically inside ApplyRunProgressAsync
                        Timestamp = UtcNow(),
                        Type = "failed",
                        Actor = runtime.Id,
                        Summary = $"Run failed: {ex.Message}",
                        RawPayload = new() { ["exception"] = ex.GetType().Name, ["message"] = ex.Message }
                    }
                }, CancellationToken.None);
            }
        }, CancellationToken.None);

        return new StartTaskResult { Ok = true, Run = run, Task = task };
    }

    private async Task ApplyRunProgressAsync(RunProgressUpdate update, CancellationToken ct)
    {
        var runId = update.RunId ?? update.Event?.RunId ?? update.NewArtifact?.RunId;
        if (string.IsNullOrEmpty(runId)) return;

        var gate = _runLocks.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var run = await _dataStore.GetRunAsync(runId, ct);
            if (run is null) return;

            if (RunRecord.IsTerminal(run.State)) return;

            // If cancellation was requested, ignore non-cancellation progress updates
            if (run.State == "cancelling" && update.NextRunState != "cancelled")
            {
                return;
            }

            var logs = new List<string>(run.Logs);
            if (!string.IsNullOrWhiteSpace(update.LogLine))
            {
                logs.Add($"[{UtcNow()}] {update.LogLine}");
            }

            var events = new List<RunEvent>(run.Events);
            if (update.Event is not null)
            {
                var nextSeq = events.Count + 1;
                events.Add(update.Event with { Sequence = nextSeq });
            }

            var artifacts = new List<ArtifactRecord>(run.Artifacts);
            if (update.NewArtifact is not null)
            {
                var stored = await _artifactStorage.PutTextAsync(
                    run.Id,
                    update.NewArtifact.Id,
                    update.NewArtifact.Name,
                    update.NewArtifact.MimeType,
                    update.NewArtifact.Content,
                    ct);
                artifacts.Add(update.NewArtifact with
                {
                    StorageKey = stored.StorageKey,
                    SizeBytes = stored.SizeBytes
                });
            }

            var updatedRun = run with
            {
                State = update.NextRunState ?? run.State,
                EndedAt = update.EndedAt ?? run.EndedAt,
                Output = update.Output ?? run.Output,
                ErrorMessage = update.ErrorMessage ?? run.ErrorMessage,
                AttentionNote = update.AttentionNote ?? run.AttentionNote,
                Logs = logs,
                Events = events,
                Artifacts = artifacts
            };

            if (!await _dataStore.TryUpdateRunAsync(updatedRun, ct)) return;

            if (update.NextAgentExecutionState is not null)
            {
                var agent = await _dataStore.GetAgentAsync(run.AgentId, ct);
                if (agent is not null)
                {
                    var clearTask = update.NextAgentExecutionState is "idle" or "failed";
                    var updatedAgent = agent with
                    {
                        ExecutionState = update.NextAgentExecutionState,
                        CurrentTaskId = clearTask ? null : run.TaskId,
                        LastRunId = run.Id,
                        LastActivityAt = UtcNow()
                    };
                    if (!await _dataStore.TryUpdateAgentAsync(updatedAgent, ct)) return;
                }
            }

            await NotifyAsync("run_updated", runId, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<CancelRunResult> CancelRunAsync(string runId, CancellationToken ct = default)
    {
        var run = await _dataStore.GetRunAsync(runId, ct);
        if (run is null) return new CancelRunResult { Ok = false, Message = "Run not found." };

        if (run.Dispatch is not null) return await CancelDispatchAsync(runId, ct);

        if (RunRecord.IsTerminal(run.State))
        {
            return new CancelRunResult { Ok = false, Message = $"Run is already in terminal state \"{run.State}\"." };
        }
        if (run.State == "cancelling")
        {
            return new CancelRunResult { Ok = true, Message = "Cancellation already requested; awaiting runner acknowledgment." };
        }

        var runtime = await _dataStore.GetRuntimeAsync(run.RuntimeId, ct);
        if (runtime is null)
        {
            return new CancelRunResult { Ok = false, Message = "Associated runtime not found." };
        }
        if (runtime.Connectivity != "online")
        {
            return new CancelRunResult
            {
                Ok = false,
                Message = $"Cannot confirm cancellation while \"{runtime.Name}\" is {runtime.Connectivity}. Run state will not be marked cancelled without runner acknowledgment."
            };
        }

        if (!_adapters.TryGetValue(AdapterType(runtime), out var adapter))
        {
            return new CancelRunResult { Ok = false, Message = $"No runtime adapter available for \"{runtime.Type}\"." };
        }

        // Transition to `cancelling` first (honest cancellation)
        var reqTs = UtcNow();
        var cancellingRun = await ChangeRunAsync(runId, latest => latest.State is "running" or "waiting" or "queued" ? latest with
        {
            State = "cancelling",
            CancelRequestedAt = reqTs,
            Logs = [.. latest.Logs, $"[{reqTs}] [orchestrator] Cancellation signal sent to {latest.RuntimeId}; awaiting runner confirmation"]
        } : null, ct);
        if (cancellingRun is null)
            return new CancelRunResult { Ok = false, Message = "Run changed. Refresh before cancelling." };
        await AuditAsync("run.cancel_requested", "run", runId, "Cancellation requested; awaiting runner confirmation", ct);
        await NotifyAsync("run_updated", runId, ct);

        var result = await adapter.CancelRunAsync(cancellingRun, runtime, ct);
        if (result.Ok)
        {
            // Runner confirmed termination -> commit terminal `cancelled` state
            await ApplyRunProgressAsync(new RunProgressUpdate
            {
                NextRunState = "cancelled",
                NextAgentExecutionState = "idle",
                EndedAt = UtcNow(),
                LogLine = $"[{runtime.Id}] Runner acknowledged cancellation; process tree terminated",
                Event = new RunEvent
                {
                    Id = Uid("evt"),
                    RunId = runId,
                    Sequence = 0,
                    Timestamp = UtcNow(),
                    Type = "cancelled",
                    Actor = runtime.Id,
                    Summary = "Runner confirmed cancellation and stopped execution",
                    RawPayload = new() { ["acknowledgedBy"] = runtime.Id }
                }
            }, ct);
            await AuditAsync("run.cancelled", "run", runId, "Runner confirmed cancellation", ct);
        }

        return result;
    }

    public async Task<StartTaskResult> RetryRunAsync(string runId, CancellationToken ct = default, string? clarification = null)
    {
        var run = await _dataStore.GetRunAsync(runId, ct);
        if (run is null) return new StartTaskResult { Ok = false, Error = "Run not found." };
        var task = await _dataStore.GetTaskAsync(run.TaskId, ct);
        if (task is null) return new StartTaskResult { Ok = false, Error = "Original task not found." };
        var inputs = task.Inputs;
        if (clarification != null)
        {
            if (run.State != "blocked" || !ClarificationRequest.ValidAnswer(clarification))
                return new() { Ok = false, Error = "Provide 1-4000 characters of clarification for a blocked run." };
            inputs = $"{inputs}\n\nOwner clarification: {clarification.Trim()}".TrimStart();
        }

        return await WithScheduleGateAsync(() => StartTaskCoreAsync(new CreateTaskRequest
        {
            Objective = task.Objective,
            Inputs = inputs,
            Workspace = task.Workspace,
            DelegatedReport = task.DelegatedReport,
            Repositories = task.Repositories,
            AgentId = task.AgentId,
            RuntimeId = task.RuntimeId,
            Priority = task.Priority,
            ScheduleId = task.ScheduleId
        }, null, ct, task, runId), ct);
    }

    // Standup reads, ratings and cancellation must not overwrite concurrent progress or decisions.
    private async Task<RunRecord?> ChangeRunAsync(string runId, Func<RunRecord, RunRecord?> change, CancellationToken ct)
    {
        var gate = _runLocks.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        var dispatchLocked = false;
        try
        {
            var run = await _dataStore.GetRunAsync(runId, ct);
            if (run is { Dispatch: not null, EndedAt: null })
            {
                await _dispatchGate.WaitAsync(ct);
                dispatchLocked = true;
                run = await _dataStore.GetRunAsync(runId, ct);
            }
            if (run is null) return null;
            var updated = change(run);
            if (updated is null || updated == run) return updated;
            if (run is { Dispatch: not null, EndedAt: null })
            {
                updated = updated with { Revision = Revision() };
                if (!await _dataStore.TryUpdateDispatchAsync(updated, run.Revision!, ct))
                    throw new ArgumentException("The task changed. Check its latest update.");
                return updated;
            }
            return await _dataStore.TryUpdateRunAsync(updated, ct) ? updated : null;
        }
        finally
        {
            if (dispatchLocked) _dispatchGate.Release();
            gate.Release();
        }
    }

    public async Task<bool> MarkStandupReadAsync(string runId, string item, string? update, CancellationToken ct = default)
    {
        var updated = await ChangeRunAsync(runId, run => item switch
        {
            "result" when RunRecord.IsTerminal(run.State)
                => run with { StandupResultRead = true },
            "follow-up" when run.State == "completed" && !string.IsNullOrWhiteSpace(run.AttentionNote)
                => run with { StandupFollowUpRead = true },
            "activity" when run.State is "queued" or "running" or "waiting" or "cancelling"
                && run.Dispatch?.Approval is not { Approved: null, Consumed: false }
                && !(run.State == "waiting" && run.Dispatch?.Clarifications?.LastOrDefault() is { Answer: null, Consumed: false })
                && update == $"{run.State}:{run.Events.LastOrDefault()?.Id}"
                => run with { StandupActivityRead = update },
            "activity" => throw new ArgumentException("Check the latest task update or respond to the pending request first."),
            _ => throw new ArgumentException("Only finished run results and existing follow-ups can be marked as read.")
        }, ct);
        if (updated is null) return false;
        await NotifyAsync("run_updated", runId, ct);
        return true;
    }

    public async Task<RunRecord?> RateRunAsync(string runId, RateRunRequest req, CancellationToken ct = default)
    {
        var clamped = Math.Clamp(req.Rating, 1, 5);
        var updated = await ChangeRunAsync(runId, run => run.Dispatch is not null && run.EndedAt is null ? null : run with
        {
            ManagerRating = clamped,
            ReviewedAt = _clock.GetUtcNow().ToString("O"),
            ManagerFeedback = req.Feedback ?? run.ManagerFeedback
        }, ct);
        if (updated is null) return null;
        await AuditAsync("run.rated", "run", runId, $"Manager rated deliverable {clamped}/5", ct);
        await NotifyAsync("run_updated", runId, ct);
        return updated;
    }

    public async Task<(ArtifactRecord? Meta, byte[]? Bytes)> DownloadArtifactAsync(string runId, string artifactId, CancellationToken ct = default)
    {
        var run = await _dataStore.GetRunAsync(runId, ct);
        var art = run?.Artifacts.FirstOrDefault(a => a.Id == artifactId);
        if (art is null) return (null, null);

        if (!string.IsNullOrWhiteSpace(art.StorageKey))
        {
            var bytes = await _artifactStorage.GetBytesAsync(art.StorageKey, ct);
            if (bytes is not null) return (art, bytes);
        }

        return (art, System.Text.Encoding.UTF8.GetBytes(art.Content));
    }

    // ---------- Schedules ----------

    public Task<ScheduleRecord> CreateScheduleAsync(CreateScheduleRequest req, CancellationToken ct = default)
        => WithScheduleGateAsync(() => SaveScheduleAsync(req, null, ct), ct);

    public async Task<ScheduleRecord?> UpdateScheduleAsync(string id, CreateScheduleRequest req, CancellationToken ct = default)
    {
        await _scheduleGate.WaitAsync(ct);
        try
        {
            var previous = await _dataStore.GetScheduleAsync(id, ct);
            return previous == null ? null : await SaveScheduleAsync(req, previous, ct);
        }
        finally { _scheduleGate.Release(); }
    }

    private async Task<ScheduleRecord> SaveScheduleAsync(CreateScheduleRequest req, ScheduleRecord? previous, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Objective))
            throw new ArgumentException("Schedule name and objective are required.");
        var runtime = await _dataStore.GetRuntimeAsync(req.RuntimeId, ct);
        var agent = await _dataStore.GetAgentAsync(req.AgentId, ct);
        if (runtime is null || agent is null || agent.RuntimeType != runtime.Type)
            throw new ArgumentException("Schedule must match the agent's runtime type.");
        if (!RunnerProfile.AcceptsReport(runtime.Device?.Profile, req.Workspace, agent.AllowedTools, req.DelegatedReport))
            throw new ArgumentException("Review the runner's permission mode and report sharing before scheduling.");
        if (runtime.Device == null && (req.Workspace == RunnerProfile.Scratch || agent.AllowedTools.Any(RunnerActions.IsManaged)))
            throw new ArgumentException("Scratch tasks and managed tools require a paired runner.");
        if (Hosted || runtime.Device is not null)
        {
            await ValidateBindingAsync(agent.RuntimeType, runtime.Id, agent.AllowedTools, ct);
            if (runtime.Device is not null)
            {
                var error = CheckDevice(runtime, agent.AllowedTools) ?? CheckWorkspace(runtime, req.Workspace, req.Repositories, agent.AllowedTools);
                if (error is not null) throw new ArgumentException(error);
                if (previous?.RepositoryBinding is { } binding && previous.RuntimeId == runtime.Id && req.DelegatedReport == null &&
                    runtime.Device.Profile!.Binding(previous.Repositories) != binding)
                    throw new ArgumentException("Repository identity changed. Review and create a new schedule.");
            }
        }
        var now = _clock.GetUtcNow();
        var timezone = string.IsNullOrWhiteSpace(req.Timezone) ? TimeZoneInfo.Local.Id : req.Timezone;
        var record = new ScheduleRecord
        {
            Id = previous?.Id ?? Uid("sched"),
            Name = req.Name.Trim(),
            Objective = req.Objective.Trim(),
            Inputs = req.Inputs.Trim(),
            Workspace = runtime.Device is not null ? req.Workspace : null,
            DelegatedReport = req.DelegatedReport,
            Repositories = runtime.Device is not null ? req.Repositories : null,
            RepositoryBinding = runtime.Device?.Profile?.Binding(req.Repositories),
            AgentId = req.AgentId,
            RuntimeId = req.RuntimeId,
            Priority = req.Priority,
            Frequency = req.Frequency,
            DayOfWeek = req.DayOfWeek,
            RunAt = req.RunAt,
            Timezone = timezone,
            Enabled = previous?.Enabled ?? true,
            LastRunId = previous?.LastRunId,
            LastTriggeredAt = previous?.LastTriggeredAt,
            NextOccurrenceAt = ComputeNextOccurrence(req.Frequency, req.RunAt, timezone, now, req.DayOfWeek),
            CreatedAt = previous?.CreatedAt ?? now.ToString("O")
        };

        await _dataStore.UpsertScheduleAsync(record, ct);
        var action = previous == null ? "Created" : "Updated";
        await AuditAsync($"schedule.{action.ToLowerInvariant()}", "schedule", record.Id, $"{action} {record.Frequency} schedule \"{record.Name}\"", ct);
        await NotifyAsync("state_changed", record.Id, ct);
        return record;
    }

    public async Task<ScheduleRecord?> ToggleScheduleAsync(string scheduleId, CancellationToken ct = default)
    {
        await _scheduleGate.WaitAsync(ct);
        try
        {
            var sched = await _dataStore.GetScheduleAsync(scheduleId, ct);
            if (sched is null) return null;

            var updated = sched with { Enabled = !sched.Enabled };
            await _dataStore.UpsertScheduleAsync(updated, ct);
            await AuditAsync("schedule.toggled", "schedule", scheduleId, $"Schedule enabled={updated.Enabled}", ct);
            await NotifyAsync("state_changed", scheduleId, ct);
            return updated;
        }
        finally { _scheduleGate.Release(); }
    }

    public async Task DeleteScheduleAsync(string scheduleId, CancellationToken ct = default)
    {
        await _scheduleGate.WaitAsync(ct);
        try
        {
            await _dataStore.DeleteScheduleAsync(scheduleId, ct);
            await AuditAsync("schedule.deleted", "schedule", scheduleId, "Cancelled and removed schedule", ct);
            await NotifyAsync("state_changed", scheduleId, ct);
        }
        finally { _scheduleGate.Release(); }
    }

    public Task<StartTaskResult> TriggerScheduleNowAsync(string scheduleId, CancellationToken ct = default,
        ScheduleRecord? due = null) => WithScheduleGateAsync(() => TriggerScheduleCoreAsync(scheduleId, ct, due), ct);

    private async Task<StartTaskResult> TriggerScheduleCoreAsync(string scheduleId, CancellationToken ct, ScheduleRecord? due)
    {
        var sched = await _dataStore.GetScheduleAsync(scheduleId, ct);
        if (sched is null) return new StartTaskResult { Ok = false, Error = "Schedule not found." };
        if (due != null && (!sched.Enabled || due with { Repositories = sched.Repositories } != sched ||
            !(due.Repositories ?? []).SequenceEqual(sched.Repositories ?? [])))
            return new StartTaskResult { Ok = false, Error = "Schedule changed since polling." };

        var res = await StartTaskCoreAsync(new CreateTaskRequest
        {
            Objective = sched.Objective,
            Inputs = sched.Inputs,
            Workspace = sched.Workspace,
            DelegatedReport = sched.DelegatedReport,
            Repositories = sched.Repositories,
            AgentId = sched.AgentId,
            RuntimeId = sched.RuntimeId,
            Priority = sched.Priority,
            ScheduleId = sched.Id
        }, sched, ct);

        if (res.Ok && res.Run is { Dispatch: null })
        {
            var updated = AdvanceSchedule(sched, res.Run.Id);
            await _dataStore.UpsertScheduleAsync(updated, ct);
            await NotifyAsync("state_changed", scheduleId, ct);
        }

        return res;
    }

    private ScheduleRecord AdvanceSchedule(ScheduleRecord sched, string runId)
    {
        var now = _clock.GetUtcNow();
        var dayOfWeek = sched.DayOfWeek;
        if (sched.Frequency == "weekly" && dayOfWeek == null)
        {
            var zone = sched.Timezone == "Local" ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(sched.Timezone);
            dayOfWeek = (int)TimeZoneInfo.ConvertTime(DateTimeOffset.Parse(sched.NextOccurrenceAt), zone).DayOfWeek;
        }
        return sched with
        {
            LastRunId = runId, LastTriggeredAt = now.ToString("O"), Enabled = sched.Frequency != "once" && sched.Enabled,
            DayOfWeek = dayOfWeek,
            NextOccurrenceAt = ComputeNextOccurrence(sched.Frequency, sched.RunAt, sched.Timezone, now, dayOfWeek)
        };
    }

    // ---------- Runtimes ----------

    public async Task<RuntimeInstance?> SetRuntimeConnectivityAsync(string runtimeId, string connectivity, CancellationToken ct = default)
    {
        var rt = await _dataStore.GetRuntimeAsync(runtimeId, ct);
        if (rt is null || rt.Device is not null) return null;

        var updated = rt with
        {
            Connectivity = connectivity,
            LastHeartbeatAt = connectivity == "online" ? UtcNow() : rt.LastHeartbeatAt
        };
        await _dataStore.UpsertRuntimeAsync(updated, ct);
        await AuditAsync($"runtime.connectivity.{connectivity}", "runtime", runtimeId, $"Runtime connectivity changed to {connectivity}", ct);
        await NotifyAsync("state_changed", runtimeId, ct);
        return updated;
    }

    public async Task<VerifyLocalRunnerResult> VerifyLocalRunnerAsync(
        VerifyLocalRunnerRequest req,
        CancellationToken ct = default)
    {
        if (!_adapters.TryGetValue("local_pc", out var adapter))
        {
            return new VerifyLocalRunnerResult
            {
                Ok = false,
                CheckedAt = UtcNow(),
                Summary = "Local PC runtime adapter is not available.",
                Details = ["Ensure the backend is running with LocalPcRuntimeAdapter registered."]
            };
        }

        return await adapter.ProbeAsync(req, ct);
    }

    public async Task<RuntimeHealthCheckResult?> CheckRuntimeHealthAsync(
        string runtimeId,
        CancellationToken ct = default)
    {
        var rt = await _dataStore.GetRuntimeAsync(runtimeId, ct);
        if (rt is null) return null;

        if (rt.Device is not null)
        {
            var online = IsOnline(rt);
            return new RuntimeHealthCheckResult
            {
                Runtime = rt,
                Check = new VerifyLocalRunnerResult
                {
                    Ok = online, CheckedAt = UtcNow(),
                    Summary = online ? "Recent runner heartbeat received." : "No healthy paired runner heartbeat.",
                    Details = [$"Last heartbeat: {rt.LastHeartbeatAt ?? "never"}"]
                }
            };
        }
        if (!_adapters.TryGetValue(AdapterType(rt), out var adapter))
        {
            return new RuntimeHealthCheckResult
            {
                Runtime = rt,
                Check = new VerifyLocalRunnerResult
                {
                    Ok = false,
                    CheckedAt = UtcNow(),
                    Summary = $"{rt.Name} adapter is not connected in MVP.",
                    Details = ["Only Local PC runners support live health probing in MVP."]
                }
            };
        }

        var probe = await adapter.ProbeAsync(new VerifyLocalRunnerRequest
        {
            Name = rt.Name,
            LauncherCommand = rt.LauncherCommand ?? "agency copilot",
            ExecutionProtocol = rt.ExecutionProtocol ?? "jsonl",
            DefaultWorkingDir = rt.DefaultWorkingDir ?? @"D:\Workspace\Code",
            McpPolicy = rt.McpPolicy ?? "explicit_only",
            AgencyProfile = rt.AgencyProfile,
            DisableAutoUpdate = rt.DisableAutoUpdate ?? true,
            SandboxShell = rt.SandboxShell ?? false,
            MaxConcurrentRuns = rt.MaxConcurrentRuns ?? 2,
            RunTimeoutMinutes = rt.RunTimeoutMinutes ?? 30
        }, ct);

        var updated = rt with
        {
            Connectivity = probe.Ok ? "online" : "offline",
            LastHeartbeatAt = probe.Ok ? probe.CheckedAt : rt.LastHeartbeatAt,
            HostMetadata = probe.HostMetadata ?? rt.HostMetadata
        };

        await _dataStore.UpsertRuntimeAsync(updated, ct);
        await AuditAsync(
            "runtime.health_checked",
            "runtime",
            runtimeId,
            $"Live health check {(probe.Ok ? "passed" : "failed")}: {probe.Summary}",
            ct);
        await NotifyAsync("state_changed", runtimeId, ct);

        return new RuntimeHealthCheckResult { Runtime = updated, Check = probe };
    }

    public async Task<DeleteRuntimeResult> UnregisterRuntimeAsync(
        string runtimeId,
        CancellationToken ct = default)
    {
        var rt = await _dataStore.GetRuntimeAsync(runtimeId, ct);
        if (rt is null)
        {
            return new DeleteRuntimeResult { Ok = false, Error = "Runtime instance was not found." };
        }
        if (rt.Device is { } device)
        {
            if (!Hosted || device.Status is not ("expired" or "revoked"))
                return new DeleteRuntimeResult { Ok = false, Error = "Only expired or revoked paired runners can be removed." };
            if ((await _dataStore.GetOpenDispatchesAsync(ct)).Any(run => run.RuntimeId == runtimeId))
                return new DeleteRuntimeResult { Ok = false, Error = "Wait for this runner's pending work to finish before removing it." };
        }
        else if (!rt.IsMvpSupported)
        {
            return new DeleteRuntimeResult
            {
                Ok = false,
                Error = "Post-MVP adapter placeholders cannot be unregistered."
            };
        }

        var agents = await _dataStore.GetAgentsAsync(ct);
        var dependent = agents
            .Where(a => a.DefaultRuntimeId == runtimeId && a.Lifecycle != "archived")
            .ToList();
        if (dependent.Count > 0)
        {
            var names = string.Join(", ", dependent.Select(a => a.Name));
            return new DeleteRuntimeResult
            {
                Ok = false,
                Error = $"Cannot unregister \"{rt.Name}\" while active/draft/paused agent(s) are assigned to it ({names}). Reassign or archive them first."
            };
        }

        if (rt.Device is not null)
        {
            var schedules = (await _dataStore.GetSchedulesAsync(ct)).Where(s => s.RuntimeId == runtimeId).ToList();
            if (schedules.Count > 0)
                return new DeleteRuntimeResult
                {
                    Ok = false,
                    Error = $"Remove or reassign schedules using this runner in Work Center first: {string.Join(", ", schedules.Select(s => s.Name))}."
                };
        }

        await _dataStore.DeleteRuntimeAsync(runtimeId, ct);
        var summary = rt.Device is null ? $"Unregistered Local PC runner \"{rt.Name}\""
            : $"Removed {rt.Device.Status} {rt.Type} runner \"{rt.Name}\"";
        await AuditAsync("runtime.unregistered", "runtime", runtimeId, summary, ct);
        await NotifyAsync("state_changed", runtimeId, ct);
        return new DeleteRuntimeResult { Ok = true };
    }

    public async Task<RuntimeInstance> RegisterLocalRunnerAsync(RegisterLocalRunnerRequest req, CancellationToken ct = default)
    {
        var runner = _runnerOptions.ExecutionMode == RunnerExecutionMode.HostedSimulation
            ? new RuntimeInstance
            {
                Id = Uid("rt-sim"),
                Name = req.Name.Trim(),
                Type = "hosted_simulator",
                Engine = "Hosted simulator",
                IsMvpSupported = true,
                AvailabilityLabel = "Simulation only",
                Connectivity = "online",
                Endpoint = "In-process simulation",
                FilesystemScope = "No local filesystem access",
                LauncherCommand = "simulation",
                Capabilities = ["Simulated tasks", "Artifact export", "Cancellation", "Scheduled triggers"],
                UnsupportedCapabilities = ["Copilot CLI", "Local PC access"]
            }
            : CreateLocalRunner(req);

        await _dataStore.UpsertRuntimeAsync(runner, ct);
        await AuditAsync("runtime.registered", "runtime", runner.Id, $"Registered \"{runner.Name}\" ({runner.Engine})", ct);
        await NotifyAsync("state_changed", runner.Id, ct);
        return runner;
    }

    private static RuntimeInstance CreateLocalRunner(RegisterLocalRunnerRequest req)
    {
        if (req.ExecutionProtocol is not ("jsonl" or "acp"))
            throw new ArgumentException("Select the ACP or JSONL execution protocol.");
        if (req.ExecutionProtocol == "acp" && req.McpPolicy != "explicit_only")
            throw new ArgumentException("Direct ACP requires the explicit-only policy. Use a paired runner for managed MCPs.");
        var endpoint = req.ConnectionMode != "local_bff"
            ? "Direct (API machine)"
            : string.IsNullOrWhiteSpace(req.LocalBffUrl) ? "http://127.0.0.1:4173" : req.LocalBffUrl.Trim();

        return new RuntimeInstance
        {
            Id = Uid("rt-local"),
            Name = req.Name.Trim(),
            Type = "local_pc",
            Engine = "Copilot CLI wrapped by Agency",
            IsMvpSupported = true,
            AvailabilityLabel = "MVP Supported",
            Connectivity = "online",
            Endpoint = endpoint,
            ConnectionMode = req.ConnectionMode == "local_bff" ? "local_bff" : "direct",
            LauncherCommand = string.IsNullOrWhiteSpace(req.LauncherCommand) ? "agency copilot" : req.LauncherCommand.Trim(),
            ExecutionProtocol = req.ExecutionProtocol,
            DefaultWorkingDir = string.IsNullOrWhiteSpace(req.DefaultWorkingDir) ? @"D:\Workspace\Code" : req.DefaultWorkingDir.Trim(),
            ArtifactDir = string.IsNullOrWhiteSpace(req.ArtifactDir) ? @"%LOCALAPPDATA%\AgentTeam\artifacts" : req.ArtifactDir.Trim(),
            DefaultModel = string.IsNullOrWhiteSpace(req.DefaultModel) ? "auto" : req.DefaultModel.Trim(),
            McpPolicy = req.McpPolicy,
            AgencyProfile = string.IsNullOrWhiteSpace(req.AgencyProfile) ? null : req.AgencyProfile.Trim(),
            DisableAutoUpdate = req.DisableAutoUpdate,
            SandboxShell = req.SandboxShell,
            MaxConcurrentRuns = Math.Clamp(req.MaxConcurrentRuns, 1, 8),
            RunTimeoutMinutes = Math.Max(1, req.RunTimeoutMinutes),
            Labels = req.Labels.Select(l => l.Trim()).Where(l => !string.IsNullOrEmpty(l)).ToList(),
            HostMetadata = req.HostMetadata,
            FilesystemScope = string.IsNullOrWhiteSpace(req.FilesystemScope)
                ? "Anywhere on local PC (subject to agent tool allowlist)"
                : req.FilesystemScope.Trim(),
            Capabilities =
            [
                "Real task execution",
                req.ExecutionProtocol == "acp" ? "ACP JSON-RPC streaming" : "JSONL event streaming",
                "Artifact export",
                "Cancellation",
                "Scheduled triggers"
            ],
            UnsupportedCapabilities = ["Cross-type automatic migration"],
            LastHeartbeatAt = UtcNow()
        };
    }

    // ---------- Helpers ----------

    public static string ComputeNextOccurrence(string frequency, string runAt, string? timezone = null,
        DateTimeOffset? asOf = null, int? dayOfWeek = null)
    {
        if (dayOfWeek != null && (frequency != "weekly" || dayOfWeek is < 0 or > 6))
            throw new ArgumentException("Choose a valid weekday for a weekly schedule.");
        var now = asOf ?? DateTimeOffset.UtcNow;
        if (frequency == "once")
        {
            return DateTimeOffset.TryParse(runAt, out var parsed)
                ? parsed.ToUniversalTime().ToString("O")
                : throw new ArgumentException("Choose a valid date and time for the task.");
        }

        var zone = TimeZoneInfo.Local;
        if ((!string.IsNullOrWhiteSpace(timezone) && timezone != "Local" &&
             !TimeZoneInfo.TryFindSystemTimeZoneById(timezone, out zone)) ||
            !TimeOnly.TryParseExact(runAt, "HH':'mm", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var time) ||
            frequency is not ("hourly" or "daily" or "weekly"))
            throw new ArgumentException("Choose a valid time and timezone for the recurring task.");

        if (frequency == "hourly")
        {
            // Walk real minutes so repeated/skipped local hours and fractional offsets work.
            var next = DateTimeOffset.FromUnixTimeSeconds((now.ToUnixTimeSeconds() / 60 + 1) * 60);
            while (TimeZoneInfo.ConvertTime(next, zone).Minute != time.Minute)
                next = next.AddMinutes(1);
            return next.ToString("O");
        }

        var localNow = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var nextLocal = localNow.Date + time.ToTimeSpan();
        if (frequency == "weekly" && dayOfWeek.HasValue)
            nextLocal = nextLocal.AddDays((dayOfWeek.Value - (int)localNow.DayOfWeek + 7) % 7);
        if (nextLocal <= localNow)
            nextLocal = nextLocal.AddDays(frequency == "weekly" ? 7 : 1);
        while (zone.IsInvalidTime(nextLocal)) nextLocal = nextLocal.AddMinutes(1);
        return TimeZoneInfo.ConvertTimeToUtc(nextLocal, zone).ToString("O");
    }

    private async Task AuditAsync(string action, string targetType, string targetId, string details, CancellationToken ct)
    {
        await _dataStore.AppendAuditEventAsync(new AuditEvent
        {
            Id = Uid("aud"),
            Timestamp = UtcNow(),
            Actor = "local-user",
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            Details = details
        }, ct);
    }

    private Task NotifyAsync(string kind, string? entityId, CancellationToken ct)
        => _eventBus.PublishAsync(new DomainNotification(kind, entityId, UtcNow()), ct);

    private static string UtcNow() => DateTimeOffset.UtcNow.ToString("O");

    private static string Uid(string prefix)
        => $"{prefix}-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}-{Guid.NewGuid().ToString("N")[..6]}";
}
