using System.Text;
using AgentTeam.Core.Models;

namespace AgentTeam.Core.Services;

public sealed partial class TaskOrchestratorService
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _wake = new();

    private SemaphoreSlim WakeSignal(string id) => _wake.GetOrAdd(id, _ => new SemaphoreSlim(0, 1));

    private void WakeRunner(string id)
    {
        var signal = WakeSignal(id);
        lock (signal)
            if (signal.CurrentCount == 0) signal.Release();
    }

    public Task WaitForWorkAsync(string id, CancellationToken ct) =>
        WakeSignal(id).WaitAsync(TimeSpan.FromSeconds(20), ct);

    private async Task<StartTaskResult> QueueDeviceTaskAsync(TaskRecord task, RunRecord run, AgentDefinition agent,
        ScheduleRecord? schedule, CancellationToken ct)
    {
        await _dispatchGate.WaitAsync(ct);
        try
        {
            var rt = await _dataStore.GetRuntimeAsync(task.RuntimeId, ct);
            if (rt?.Device?.Status != "active")
                return new() { Ok = false, Error = "Runner is no longer active." };
            if (CheckDevice(rt, agent.AllowedTools) != null ||
                CheckWorkspace(rt, task.Workspace, task.Repositories, agent.AllowedTools) != null ||
                !RunnerProfile.AcceptsReport(rt.Device.Profile, task.Workspace, agent.AllowedTools, task.DelegatedReport) ||
                task.RepositoryBinding != rt.Device.Profile!.Binding(task.Repositories))
                return new() { Ok = false, Error = "Workspace or checkout trust changed. Refresh and retry." };
            var open = await _dataStore.GetOpenDispatchesAsync(ct);
            if (open.Any(r => r.AgentId == agent.Id))
                return new() { Ok = false, Error = "This agent already has a queued or active task." };

            var advanced = schedule is null ? null : AdvanceSchedule(schedule, run.Id);
            if (!await _dataStore.TryQueueAsync(task, run, agent, schedule, advanced, ct))
                return new() { Ok = false, Error = "Agent or schedule changed before queueing. Refresh and retry." };
            WakeRunner(rt.Id);
            await AuditAsync("task.queued", "run", run.Id, $"Queued for {rt.Name} / {task.Workspace}", ct);
            await NotifyAsync("run_updated", run.Id, ct);
            return new() { Ok = true, Run = run, Task = task };
        }
        finally { _dispatchGate.Release(); }
    }

    public async Task<RunnerReply?> PulseAsync(string id, RunnerPulse pulse, CancellationToken ct)
    {
        // A legacy pairing can upgrade on heartbeat, but cannot opt out or downgrade.
        if (!Hosted || pulse.Profile == null || (!pulse.Profile.ShareReports && !pulse.Profile.Delegated) ||
            !ValidProfile(pulse.Profile) || pulse.Active is not { Length: <= 4 })
            return null;
        await _dispatchGate.WaitAsync(ct);
        try
        {
            var rt = await _dataStore.GetRuntimeAsync(id, ct);
            if (rt?.Device is not { Status: "active", Profile: { } registered } device ||
                registered.Type != pulse.Profile.Type || registered.AllowRead != pulse.Profile.AllowRead ||
                registered.AllowWrite != pulse.Profile.AllowWrite || registered.ExecutionProfile != pulse.Profile.ExecutionProfile ||
                registered.Delegated && (registered.ShareReports != pulse.Profile.ShareReports ||
                    !registered.Workspaces.SequenceEqual(pulse.Profile.Workspaces)) ||
                registered.DiscoverRepositories != pulse.Profile.DiscoverRepositories ||
                registered.ManagedTools != null && pulse.Profile.ManagedTools == null ||
                (!registered.DiscoverRepositories && !registered.SameRepositories(pulse.Profile)) ||
                !(registered.Actions ?? []).SequenceEqual(pulse.Profile.Actions ?? []) ||
                !(registered.Dependencies ?? []).Select(d => d.Name).SequenceEqual((pulse.Profile.Dependencies ?? []).Select(d => d.Name)) ||
                ((registered.AllowWrite || registered.Actions != null) && !registered.Workspaces.SequenceEqual(pulse.Profile.Workspaces))) return null;

            var now = _clock.GetUtcNow();
            var inventoryChanged = !registered.SameRepositories(pulse.Profile);
            if (inventoryChanged && pulse.Active.Length != 0) return null;
            var open = (await _dataStore.GetOpenDispatchesAsync(ct)).Where(r => r.RuntimeId == id).ToList();
            if (inventoryChanged && (!pulse.Profile.Ready || open.Any(r => r.Dispatch!.AttemptId != null)))
            {
                // A restarting runner may have no scan yet or an old lease awaiting reconciliation.
                pulse = pulse with { Profile = pulse.Profile with { Repositories = registered.Repositories, Ready = false } };
                inventoryChanged = false;
            }
            if (inventoryChanged)
            {
                // Inventory comes from the device. Only the authenticated owner can add trust.
                device = device with
                {
                    TrustedRepositories = registered.Repositories!.Where(r =>
                        device.TrustedRepositories?.Contains(r.Identity!) == true &&
                        pulse.Profile.Repositories!.Any(r.SameCheckout)).Select(r => r.Identity!).ToArray()
                };
            }
            var managedChanged = registered.ExecutionProtocol != pulse.Profile.ExecutionProtocol ||
                registered.SupportsMemory != pulse.Profile.SupportsMemory ||
                registered.ScratchReportDays != pulse.Profile.ScratchReportDays ||
                (registered.ManagedTools == null) != (pulse.Profile.ManagedTools == null) ||
                !(registered.ManagedTools ?? []).SequenceEqual(pulse.Profile.ManagedTools ?? []);
            if (managedChanged && pulse.Active.Length > 0) return null;
            var heartbeat = rt with
            {
                Connectivity = pulse.Profile.Ready ? "online" : "unknown",
                AvailabilityLabel = pulse.Profile.Ready ? "Online" : "Degraded",
                LastHeartbeatAt = now.ToString("O"), Revision = Revision(),
                ExecutionProtocol = pulse.Profile.ExecutionProtocol,
                Device = device with { Profile = pulse.Profile },
                Capabilities = [.. pulse.Profile.Tools(), .. pulse.Profile.ManagedTools ?? []]
            };
            if (!await _dataStore.TryUpdateDeviceAsync(heartbeat, rt.Revision!, ct)) return null;
            if (registered.ShareReports != pulse.Profile.ShareReports || inventoryChanged || managedChanged ||
                rt.Connectivity != heartbeat.Connectivity || !registered.Workspaces.SequenceEqual(pulse.Profile.Workspaces) ||
                !(registered.Dependencies ?? []).SequenceEqual(pulse.Profile.Dependencies ?? []) ||
                !DateTimeOffset.TryParse(rt.LastHeartbeatAt, out var previous) || previous.Minute != now.Minute)
                await NotifyAsync("state_changed", id, ct);

            var renewed = new List<Attempt>();
            var cancel = new List<Attempt>();
            foreach (var run in open.Where(r => r.Dispatch!.AttemptId != null))
            {
                var dispatch = run.Dispatch!;
                var attempt = new Attempt(run.Id, dispatch.AttemptId!);
                if (!pulse.Active.Contains(attempt) || dispatch.LeaseUntil <= now) continue;
                var next = run with { Dispatch = dispatch with { LeaseUntil = now.AddSeconds(90) }, Revision = Revision() };
                if (!await _dataStore.TryUpdateDispatchAsync(next, run.Revision!, ct)) continue;
                renewed.Add(attempt);
                if (run.State == "cancelling") cancel.Add(attempt);
            }
            RunnerJob? job = null;
            if (pulse.RequestWork && pulse.Profile.Ready && open.Count(r => r.Dispatch!.AttemptId != null) < rt.MaxConcurrentRuns)
            {
                foreach (var run in open.Where(r => r.Dispatch!.AttemptId is null && r.Dispatch.QueueUntil > now))
                {
                    job = await TryClaimAsync(heartbeat, run, ct);
                    if (job is not null) break;
                }
            }
            var question = job == null && pulse.RequestWork && pulse.Active.Length == 0 && open.Count == 0 &&
                pulse.Profile is { Ready: true, SupportsMemory: true }
                ? await ClaimQuestionAsync(heartbeat, ct) : null;
            return new(renewed.ToArray(), cancel.ToArray(), job, question);
        }
        finally { _dispatchGate.Release(); }
    }

    private async Task<RunnerJob?> TryClaimAsync(RuntimeInstance rt, RunRecord run, CancellationToken ct)
    {
        var task = await _dataStore.GetTaskAsync(run.TaskId, ct);
        var agent = await _dataStore.GetAgentAsync(run.AgentId, ct);
        var version = agent?.Versions.SingleOrDefault(v => v.Version == run.AgentVersion);
        if (task is null || agent?.Lifecycle != "active" || version is null ||
            agent.RuntimeType != rt.Type || version.RuntimeType != rt.Type || task.RuntimeId != rt.Id || run.RuntimeType != rt.Type ||
            CheckDevice(rt, version.AllowedTools) != null || CheckWorkspace(rt, task.Workspace, task.Repositories, version.AllowedTools) != null ||
            !RunnerProfile.AcceptsReport(rt.Device!.Profile, task.Workspace, version.AllowedTools, task.DelegatedReport) ||
            task.DelegatedReport == "shared" && !agent.AllowedTools.Contains(RunnerActions.ShareReport) ||
            run.Dispatch!.Delegated != rt.Device.Profile!.Delegated ||
            run.Dispatch.LocalReportOnly != RunnerProfile.LocalReportOnly(task.Workspace, task.DelegatedReport) ||
            task.RepositoryBinding != rt.Device!.Profile!.Binding(task.Repositories))
        {
            await InterruptAsync(run, "Agent, runtime or workspace changed before dispatch. Review and retry.", ct);
            return null;
        }
        var (usage, memory) = rt.Device!.Profile!.SupportsMemory ? await RecallAsync(task, version.Version, ct) : (null, null);
        var attempt = new Attempt(run.Id, Revision());
        var leased = run with
        {
            Revision = Revision(), MemoryUsed = usage,
            Dispatch = run.Dispatch! with { AttemptId = attempt.AttemptId, LeaseUntil = _clock.GetUtcNow().AddSeconds(90) }
        };
        if (!await _dataStore.TryUpdateDispatchAsync(leased, run.Revision!, ct)) return null;
        string[] tools = task.DelegatedReport switch
        {
            "local" => [],
            "shared" => [RunnerActions.ShareReport],
            _ => [.. version.AllowedTools]
        };
        return new(attempt, rt.Type, task.Workspace!, version.Name, version.Role, version.Version,
            version.Instructions, tools, task.Objective, task.Inputs, rt.RunTimeoutMinutes!.Value,
            task.Repositories, task.RepositoryBinding, memory, SupportsBlocked: true, Delegated: run.Dispatch.Delegated,
            SupportsClarification: rt.Device.Profile.ExecutionProtocol == "acp");
    }

    public async Task<RunnerReceipt?> ReportAsync(string id, RunnerBatch batch, CancellationToken ct)
    {
        if (!Hosted || batch.Attempt is not { RunId.Length: > 0, AttemptId.Length: > 0 } ||
            batch.FirstSequence < 1 || batch.Notes is not { Length: > 0 and <= 32 }) return null;
        await _dispatchGate.WaitAsync(ct);
        try
        {
            var rt = await _dataStore.GetRuntimeAsync(id, ct);
            var run = await _dataStore.GetRunAsync(batch.Attempt.RunId, ct);
            if (rt?.Device is not { Status: "active", Profile: { } profile } || run?.Dispatch is not { } dispatch ||
                run.RuntimeId != id || batch.Attempt.AttemptId != dispatch.AttemptId) return null;
            if (run.EndedAt is null && dispatch.LeaseUntil <= _clock.GetUtcNow()) return null;
            if (batch.FirstSequence <= dispatch.Sequence)
                return batch.FirstSequence + batch.Notes.Length - 1 <= dispatch.Sequence
                    ? new(dispatch.Sequence, run.State == "cancelling" || run.EndedAt != null) : null;
            if (run.EndedAt != null || batch.FirstSequence != dispatch.Sequence + 1) return null;

            var updated = run;
            for (var i = 0; i < batch.Notes.Length; i++)
            {
                var note = batch.Notes[i];
                if (updated.EndedAt != null || note is not { Message.Length: > 0 and <= RunnerNote.MaxMessageLength } ||
                    note.Kind is not ("started" or "message" or "tool_called") && !RunRecord.IsTerminal(note.Kind))
                    return null;
                if (note.Kind == "cancelled" && run.State != "cancelling") return null;
                var hasAnswer = note.Kind is "completed" or "blocked";
                var blockedOnInput = note.Kind == "blocked" && note.Message == ClarificationRequest.TimeoutMessage &&
                    dispatch.Clarifications?.LastOrDefault() is { Consumed: false } && dispatch.Approval is not { Consumed: false };
                if (hasAnswer && (updated.State == "waiting" && !blockedOnInput || dispatch.Approval?.Approved == false)) return null;
                if (RunRecord.IsTerminal(note.Kind) && i != batch.Notes.Length - 1) return null;
                if (note.Kind == "started" && updated.Dispatch!.Sequence != 0) return null;
                if (updated.State == "queued" && note.Kind is not ("started" or "failed" or "interrupted")) return null;
                if (dispatch.LocalReportOnly && note.Report != null) return null;
                if (note.PassedChecks is { } checks)
                {
                    if (dispatch.Delegated || dispatch.LocalReportOnly || note.Kind != "completed" || checks.Length is < 1 or > 3 ||
                        !checks.All(RunnerActions.IsCheck) || checks.Distinct().Count() != checks.Length ||
                        checks.Except(profile.Tools()).Any()) return null;
                    var owner = await _dataStore.GetAgentAsync(run.AgentId, ct);
                    var version = owner?.Versions.SingleOrDefault(v => v.Version == run.AgentVersion);
                    if (version == null || checks.Except(version.AllowedTools).Any()) return null;
                    updated = updated with { PassedChecks = checks.Order(StringComparer.Ordinal).ToArray() };
                }
                if (!dispatch.LocalReportOnly && (hasAnswer || note.Report != null))
                {
                    if ((!hasAnswer && note.Kind != "failed") || updated.Dispatch!.Sequence == 0 ||
                        !profile.ShareReports || string.IsNullOrWhiteSpace(note.Report) ||
                        Encoding.UTF8.GetByteCount(note.Report) > (profile.WorkCenter ? RunnerNote.MaxWorkCenterReportBytes : RunnerNote.MaxReportBytes)) return null;
                    var artifactId = $"report-{dispatch.AttemptId}";
                    var name = $"{run.Id}-output.md";
                    var stored = await _artifactStorage.PutTextAsync(run.Id, artifactId, name, "text/markdown", note.Report, ct);
                    updated = updated with
                    {
                        Artifacts = [new ArtifactRecord
                        {
                            Id = artifactId, RunId = run.Id, CreatedAt = UtcNow(), Name = name,
                            MimeType = "text/markdown", SizeBytes = stored.SizeBytes, StorageKey = stored.StorageKey, Content = note.Report
                        }]
                    };
                    updated = AppendEvent(updated, "artifact_created", $"Saved {name}");
                }
                updated = AppendEvent(updated, note.Kind, note.Message);
                updated = updated with { Dispatch = updated.Dispatch! with { Sequence = updated.Dispatch.Sequence + 1 } };
            }
            if (!await SaveDispatchAsync(run, updated, ct)) return null;
            return new(updated.Dispatch!.Sequence, updated.State == "cancelling");
        }
        finally { _dispatchGate.Release(); }
    }

    private RunRecord AppendEvent(RunRecord run, string kind, string text)
    {
        var now = _clock.GetUtcNow().ToString("O");
        var terminal = RunRecord.IsTerminal(kind);
        var state = terminal ? kind : kind switch
        {
            "started" when run.State != "cancelling" => "running",
            "approval_requested" or "clarification_requested" => "waiting",
            "approval_consumed" or "clarification_consumed" => "running",
            "cancel_requested" => "cancelling",
            _ => run.State
        };
        return run with
        {
            State = state, EndedAt = terminal ? now : null,
            Dispatch = terminal || state == "cancelling" ? run.Dispatch! with { Approval = null } : run.Dispatch,
            ErrorMessage = state is "failed" or "interrupted" or "blocked" ? text : null,
            Output = state == "completed" ? text : null,
            Logs = [.. run.Logs, $"[{now}] [{run.RuntimeId}] {text}"],
            Events = [.. run.Events, new RunEvent
            {
                Id = Uid("evt"), RunId = run.Id, Timestamp = now, Sequence = run.Events.Count + 1,
                Type = kind, Summary = text, Actor = run.RuntimeId, RawPayload = []
            }]
        };
    }

    // Recover if the API stopped between committing a run transition and projecting it onto the agent.
    private async Task RepairAgentStatesAsync(CancellationToken ct)
    {
        foreach (var agent in await _dataStore.GetAgentsAsync(ct))
        {
            if (agent.CurrentTaskId == null || agent.LastRunId == null) continue;
            var run = await _dataStore.GetRunAsync(agent.LastRunId, ct);
            if (run?.Dispatch != null && run.TaskId == agent.CurrentTaskId)
                await ProjectAgentAsync(run, agent, ct);
        }
    }

    private async Task ProjectAgentAsync(RunRecord run, AgentDefinition agent, CancellationToken ct)
    {
        var state = run.State switch
        {
            "queued" or "waiting" => "waiting",
            "interrupted" or "failed" => "failed",
            "completed" or "blocked" or "cancelled" => "idle",
            _ => "running"
        };
        if (agent.CurrentTaskId != run.TaskId || (run.EndedAt is null && state == agent.ExecutionState)) return;
        await _dataStore.TryUpdateAgentAsync(agent with
        {
            CurrentTaskId = run.EndedAt == null ? run.TaskId : null,
            ExecutionState = state, LastActivityAt = _clock.GetUtcNow().ToString("O")
        }, ct);
    }

    private async Task<bool> SaveDispatchAsync(RunRecord old, RunRecord next, CancellationToken ct)
    {
        if (!await _dataStore.TryUpdateDispatchAsync(next with { Revision = Revision() }, old.Revision!, ct)) return false;
        if (old.State != next.State)
        {
            var agent = await _dataStore.GetAgentAsync(next.AgentId, ct);
            if (agent != null) await ProjectAgentAsync(next, agent, ct);
            await AuditAsync($"run.{next.State}", "run", next.Id, $"Runner {next.RuntimeId}: {next.State}", ct);
        }
        await NotifyAsync("run_updated", next.Id, ct);
        return true;
    }

    private Task<bool> InterruptAsync(RunRecord run, string reason, CancellationToken ct) =>
        SaveDispatchAsync(run, run.Dispatch!.AttemptId is null
            ? AppendEvent(run, "failed", reason)
            : AppendEvent(run, "interrupted", $"{reason} Execution outcome unknown. Check the device before retrying."), ct);

    private async Task<CancelRunResult> CancelDispatchAsync(string id, CancellationToken ct)
    {
        await _dispatchGate.WaitAsync(ct);
        try
        {
            var run = await _dataStore.GetRunAsync(id, ct);
            if (run?.Dispatch is null || run.EndedAt != null)
                return new() { Ok = false, Message = "Run is no longer active." };
            var queued = run.Dispatch.AttemptId is null;
            var message = queued ? "Cancelled before dispatch." : "Cancellation requested. Waiting for device confirmation.";
            if (run.State != "cancelling")
            {
                var next = AppendEvent(run, queued ? "cancelled" : "cancel_requested", message);
                if (!await SaveDispatchAsync(run, next with { CancelRequestedAt = UtcNow() }, ct))
                    return new() { Ok = false, Message = "Run changed. Refresh before cancelling." };
            }
            return new() { Ok = true, Message = message };
        }
        finally { _dispatchGate.Release(); }
    }
}
