using System.Net;
using System.Net.Http.Json;
using System.Text;
using AgentTeam.Api;
using AgentTeam.Api.Endpoints;
using AgentTeam.Core.Contracts;
using AgentTeam.Core.Models;
using AgentTeam.Core.Options;
using AgentTeam.Core.Services;
using AgentTeam.Infrastructure.Local;
using AgentTeam.Infrastructure.Local.Database;
using AgentTeam.Infrastructure.Local.EventBus;
using AgentTeam.Infrastructure.Local.Runners;
using AgentTeam.Infrastructure.Local.Secrets;
using AgentTeam.Infrastructure.Local.Storage;
using AgentTeam.Runner;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AgentTeam.Tests;

public sealed class OrchestratorBehaviorTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"at-orch-{Guid.NewGuid():N}");

    private async Task<(TaskOrchestratorService Orchestrator, SqliteDataStore Store)> CreateOrchestratorAsync(
        bool seedDemoData = true, RunnerExecutionMode executionMode = RunnerExecutionMode.Simulated,
        TimeProvider? clock = null)
    {
        var localOpts = Options.Create(new LocalResourceOptions { DataDirectory = _tempDir });
        var providerOpts = Options.Create(new ResourceProviderOptions
        {
            Mode = ResourceProviderKind.Local,
            SeedDemoData = seedDemoData
        });
        var runnerOpts = Options.Create(new RunnerOptions { ExecutionMode = executionMode });

        var store = new SqliteDataStore(localOpts);
        var storage = new LocalFileArtifactStorage(localOpts);
        var secrets = new LocalFileSecretProvider(localOpts);
        var bus = new InMemoryEventBus();
        var adapter = new LocalPcRuntimeAdapter(runnerOpts, localOpts, NullLogger<LocalPcRuntimeAdapter>.Instance);

        var orchestrator = new TaskOrchestratorService(
            store,
            storage,
            bus,
            secrets,
            [adapter],
            providerOpts,
            runnerOpts,
            NullLogger<TaskOrchestratorService>.Instance, clock);

        await orchestrator.InitializeAndSeedAsync();
        return (orchestrator, store);
    }

    [Fact]
    public async Task Clean_Local_Init_Has_No_Demo_Agents_And_Zero_Preseeded_Local_Runners()
    {
        var (orch, _) = await CreateOrchestratorAsync(seedDemoData: false);
        var snapshot = await orch.GetSnapshotAsync();

        Assert.Empty(snapshot.Agents);
        Assert.Empty(snapshot.Tasks);
        Assert.Empty(snapshot.Runs);
        Assert.Empty(snapshot.Schedules);
        Assert.Equal(3, snapshot.Runtimes.Count);
        Assert.DoesNotContain(snapshot.Runtimes, r => r.IsMvpSupported);
    }

    [Fact]
    public async Task Hosted_Simulator_Can_Be_Onboarded_Without_A_Workstation_Cli()
    {
        var (orch, _) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var runner = await orch.RegisterLocalRunnerAsync(new RegisterLocalRunnerRequest
        {
            Name = "Hosted simulator",
            LauncherCommand = "not-a-workstation-cli",
            DefaultWorkingDir = Path.Combine(_tempDir, "missing")
        });
        Assert.Null(runner.DefaultWorkingDir);
        Assert.Null(runner.HostMetadata);
        Assert.DoesNotContain("Real task execution", runner.Capabilities);

        var check = await orch.TestAgentConfigAsync(new TestAgentConfigRequest
        {
            RuntimeId = runner.Id,
            AllowedTools = ["fs_read"],
            AgentName = "Analyst"
        });
        Assert.True(check.Ok);
        Assert.Contains(check.Details, detail => detail.Contains("simulated", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(check.Details, detail => detail.Contains("Local PC", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Hosted_Onboarding_Directs_Missing_Runtime_To_The_Simulator()
    {
        var (orch, _) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var check = await orch.TestAgentConfigAsync(new TestAgentConfigRequest
        {
            RuntimeId = "missing",
            AllowedTools = [],
            AgentName = "Analyst"
        });

        Assert.False(check.Ok);
        Assert.Contains(check.Details, detail => detail.Contains("hosted simulator", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task VerifyLocalRunner_Rejects_Nonexistent_Directory_And_Unknown_Binary()
    {
        var (orch, _) = await CreateOrchestratorAsync(seedDemoData: false);

        var res = await orch.VerifyLocalRunnerAsync(new VerifyLocalRunnerRequest
        {
            Name = "Invalid Desk",
            LauncherCommand = "definitely-not-a-real-binary-xyz",
            DefaultWorkingDir = Path.Combine(_tempDir, "does-not-exist")
        });

        Assert.False(res.Ok);
        Assert.Contains(res.Details, d => d.Contains("not found", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(res.Details, d => d.Contains("does not exist", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Register_And_Unregister_Local_Runner_Enforces_Agent_Dependency_Guard()
    {
        var (orch, _) = await CreateOrchestratorAsync(seedDemoData: false);
        var runner = await orch.RegisterLocalRunnerAsync(new RegisterLocalRunnerRequest
        {
            Name = "My Local PC",
            DefaultWorkingDir = _tempDir
        });

        var agent = await orch.CreateAgentAsync(new CreateAgentRequest
        {
            Name = "Scout",
            Role = "Analyst",
            Instructions = "Inspect repos",
            AllowedTools = ["fs_read"],
            DefaultRuntimeId = runner.Id,
            Lifecycle = "active"
        });

        // Cannot unregister while active agent references this runner
        var blocked = await orch.UnregisterRuntimeAsync(runner.Id);
        Assert.False(blocked.Ok);
        Assert.Contains("Scout", blocked.Error, StringComparison.OrdinalIgnoreCase);

        // Once archived, unregister succeeds
        await orch.SetAgentLifecycleAsync(agent.Id, "archived");
        var deleted = await orch.UnregisterRuntimeAsync(runner.Id);
        Assert.True(deleted.Ok);
    }

    [Fact]
    public async Task Delete_Agent_Purges_Only_Its_Work_And_Artifacts_Across_Restart()
    {
        var (orch, store) = await CreateOrchestratorAsync();
        const string id = "agent-repo-analyst";
        var before = await orch.GetSnapshotAsync();
        var agent = before.Agents.Single(a => a.Id == id);
        var removedRuns = before.Runs.Where(r => r.AgentId == id).ToList();
        var removedSchedules = before.Schedules.Where(s => s.AgentId == id).ToList();
        var reassigned = before.Schedules.First(s => s.AgentId != id);
        await store.UpsertScheduleAsync(reassigned with { LastRunId = removedRuns[0].Id });
        var options = new LocalResourceOptions { DataDirectory = _tempDir };
        var storage = new LocalFileArtifactStorage(Options.Create(options));
        var staging = Directory.CreateDirectory(Path.Combine(options.GetArtifactsDirectory(), "_staging", removedRuns[0].Id));
        await File.WriteAllTextAsync(Path.Combine(staging.FullName, "transcript.md"), "test transcript");
        await orch.SetAgentLifecycleAsync(id, "archived");

        Assert.Equal(DeleteAgentResult.Deleted, await orch.DeleteAgentAsync(id));
        Assert.Equal(DeleteAgentResult.NotFound, await orch.DeleteAgentAsync(id));
        Assert.False(await store.TryUpdateAgentAsync(agent, default));
        Assert.False(await store.TryUpdateRunAsync(removedRuns[0], default));
        var (reopened, _) = await CreateOrchestratorAsync();
        var after = await reopened.GetSnapshotAsync();
        Assert.Equal(before.Agents.Where(a => a.Id != id).Select(a => a.Id), after.Agents.Select(a => a.Id));
        Assert.Equal(before.Runtimes.Select(r => r.Id), after.Runtimes.Select(r => r.Id));
        Assert.Equal(before.Tasks.Where(t => t.AgentId != id).Select(t => t.Id), after.Tasks.Select(t => t.Id));
        Assert.Equal(before.Runs.Where(r => r.AgentId != id).Select(r => r.Id), after.Runs.Select(r => r.Id));
        Assert.Equal(before.Schedules.Where(s => s.AgentId != id).Select(s => s.Id), after.Schedules.Select(s => s.Id));
        Assert.Null(after.Schedules.Single(s => s.Id == reassigned.Id).LastRunId);
        Assert.DoesNotContain(after.AuditEvents, e => removedRuns.Any(r => r.Id == e.TargetId));
        Assert.Equal("agent.deleted", Assert.Single(after.AuditEvents, e => e.TargetId == id).Action);
        Assert.False(Directory.Exists(staging.FullName));
        foreach (var run in removedRuns)
        {
            Assert.False((await reopened.RetryRunAsync(run.Id)).Ok);
            foreach (var artifact in run.Artifacts)
            {
                Assert.Null(await storage.GetBytesAsync(artifact.StorageKey!));
                Assert.Null((await reopened.DownloadArtifactAsync(run.Id, artifact.Id)).Meta);
            }
        }
        foreach (var schedule in removedSchedules)
            Assert.False((await reopened.TriggerScheduleNowAsync(schedule.Id, due: schedule)).Ok);
        var kept = after.Runs.SelectMany(r => r.Artifacts).First();
        Assert.NotNull(await storage.GetBytesAsync(kept.StorageKey!));
    }

    [Fact]
    public async Task Delete_Agent_Keeps_History_For_Retry_When_Artifact_Cleanup_Fails()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (orch, store) = await CreateOrchestratorAsync();
        var run = (await store.GetRunAsync("run-demo-001"))!;
        var root = new LocalResourceOptions { DataDirectory = _tempDir }.GetArtifactsDirectory();
        var file = Path.Combine(root, run.Artifacts.Single().StorageKey!);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(DeleteAgentResult.ArtifactCleanupFailed, await orch.DeleteAgentAsync(run.AgentId));
            Assert.NotNull(await store.GetAgentAsync(run.AgentId));
            Assert.NotNull(await store.GetRunAsync(run.Id));
            Assert.Contains(await store.GetSchedulesAsync(), s => s.AgentId == run.AgentId);
        }
        Assert.Equal(DeleteAgentResult.Deleted, await orch.DeleteAgentAsync(run.AgentId));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task Delete_Agent_Endpoint_Protects_Queued_Work_Until_Cancelled()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var (grant, task) = await EnrollAsync(orch, Profile);
        var start = await orch.StartTaskAsync(task);
        Assert.True(start.Ok, start.Error);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(orch);
        builder.Services.AddSingleton<AgentTeam.Core.Contracts.IDataStore>(store);
        await using var app = builder.Build();
        app.MapGroup("/api").MapAgentEndpoints();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/api/") };
        var path = $"agents/{task.AgentId}";
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync(path)).StatusCode);
        Assert.NotNull(await store.GetTaskAsync(start.Task!.Id));
        Assert.True((await orch.CancelRunAsync(start.Run!.Id)).Ok);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(path)).StatusCode);
        Assert.NotNull(await store.GetRuntimeAsync(grant.RuntimeId));
        Assert.Null(await store.GetRunAsync(start.Run.Id));
    }

    [Fact]
    public async Task Enforces_RuntimeType_Pinning_Without_Fallback()
    {
        var (orch, _) = await CreateOrchestratorAsync();

        // Maya is pinned to local_pc; trying to run on rt-devbox-future (devbox) must fail
        var res = await orch.StartTaskAsync(new CreateTaskRequest
        {
            Objective = "Attempt cross-type assignment",
            AgentId = "agent-repo-analyst",
            RuntimeId = "rt-devbox-future"
        });

        Assert.False(res.Ok);
        Assert.Contains("pinning violation", res.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Rejects_Task_When_Local_Runner_Is_Offline()
    {
        var (orch, _) = await CreateOrchestratorAsync();
        await orch.SetRuntimeConnectivityAsync("rt-local-primary", "offline");

        var res = await orch.StartTaskAsync(new CreateTaskRequest
        {
            Objective = "Run while offline",
            AgentId = "agent-repo-analyst",
            RuntimeId = "rt-local-primary"
        });

        Assert.False(res.Ok);
        Assert.Contains("offline", res.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Executes_Run_To_Completion_And_Persists_Downloadable_Artifact()
    {
        var (orch, store) = await CreateOrchestratorAsync();

        var start = await orch.StartTaskAsync(new CreateTaskRequest
        {
            Objective = "Summarize backend architecture",
            Inputs = @"D:\Workspace\Code\agent_team\backend",
            AgentId = "agent-repo-analyst",
            RuntimeId = "rt-local-primary",
            Priority = "high"
        });

        Assert.True(start.Ok);
        Assert.NotNull(start.Run);

        // Wait up to 8 seconds for simulated steps to finish
        RunRecord? completed = null;
        for (var i = 0; i < 40; i++)
        {
            completed = await store.GetRunAsync(start.Run!.Id);
            if (completed?.State == "completed") break;
            await Task.Delay(200);
        }

        Assert.NotNull(completed);
        Assert.Equal("completed", completed!.State);
        Assert.Single(completed.Artifacts);

        var (meta, bytes) = await orch.DownloadArtifactAsync(completed.Id, completed.Artifacts[0].Id);
        Assert.NotNull(meta);
        Assert.NotNull(bytes);
        Assert.Contains("Summarize backend architecture", System.Text.Encoding.UTF8.GetString(bytes!));
    }

    [Fact]
    public async Task Cancels_Running_Task_Honestly_And_Returns_Agent_To_Idle()
    {
        var (orch, store) = await CreateOrchestratorAsync();

        var start = await orch.StartTaskAsync(new CreateTaskRequest
        {
            Objective = "Long running scan to cancel",
            AgentId = "agent-ops-investigator",
            RuntimeId = "rt-local-primary"
        });

        Assert.True(start.Ok);
        await Task.Delay(250);

        var cancel = await orch.CancelRunAsync(start.Run!.Id);
        Assert.True(cancel.Ok);

        var run = await store.GetRunAsync(start.Run.Id);
        var agent = await store.GetAgentAsync("agent-ops-investigator");

        Assert.Equal("cancelled", run?.State);
        Assert.Equal("idle", agent?.ExecutionState);
        Assert.Null(agent?.CurrentTaskId);
    }

    [Fact]
    public async Task Agent_Versioning_And_Rollback_Creates_New_Version_With_Previous_Config()
    {
        var (orch, _) = await CreateOrchestratorAsync();

        var v2 = await orch.UpdateAgentAsync("agent-repo-analyst", new UpdateAgentRequest
        {
            Name = "Maya Updated",
            Role = "Senior Repo Analyst",
            Instructions = "Updated instructions v2",
            AllowedTools = ["fs_read", "git_read", "web_fetch"],
            DefaultRuntimeId = "rt-local-primary",
            Summary = "Added web_fetch"
        });

        Assert.NotNull(v2);
        Assert.Equal(2, v2!.CurrentVersion);
        Assert.Contains("web_fetch", v2.AllowedTools);

        var v3 = await orch.RollbackAgentVersionAsync("agent-repo-analyst", 1);
        Assert.NotNull(v3);
        Assert.Equal(3, v3!.CurrentVersion);
        Assert.Equal("Maya", v3.Name);
        Assert.DoesNotContain("web_fetch", v3.AllowedTools);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData("2026-04-01T12:14:59.999Z", "UTC", "2026-04-01T12:15:00Z")]
    [InlineData("2026-04-01T12:15:00Z", "UTC", "2026-04-01T13:15:00Z")]
    [InlineData("2026-04-01T23:39:49Z", "UTC", "2026-04-02T00:15:00Z")]
    [InlineData("2026-11-01T05:45:23Z", "America/New_York", "2026-11-01T06:15:00Z")]
    public void Hourly_Schedule_Uses_Next_Local_Minute_Even_For_Legacy_Times(string now, string zone, string expected)
    {
        var next = TaskOrchestratorService.ComputeNextOccurrence("hourly", "07:15", zone, DateTimeOffset.Parse(now));
        Assert.Equal(DateTimeOffset.Parse(expected), DateTimeOffset.Parse(next));
    }

    [Fact]
    public async Task Hourly_Schedule_Uses_Workspace_Timezone_On_Creation_And_Advance()
    {
        var clock = new Clock { Now = DateTimeOffset.Parse("2026-04-01T12:22:15Z") };
        var (orch, store) = await CreateOrchestratorAsync(clock: clock);
        var schedule = await orch.CreateScheduleAsync(new()
        {
            Name = "Hourly check", Objective = "Report", AgentId = "agent-repo-analyst",
            RuntimeId = "rt-local-primary", Frequency = "hourly", RunAt = "00:15", Timezone = "Asia/Kathmandu"
        });
        Assert.Equal(DateTimeOffset.Parse("2026-04-01T12:30:00Z"), DateTimeOffset.Parse(schedule.NextOccurrenceAt));

        clock.Now = DateTimeOffset.Parse("2026-04-01T12:30:07Z");
        var result = await orch.TriggerScheduleNowAsync(schedule.Id);
        Assert.True(result.Ok, result.Error);
        var updated = await store.GetScheduleAsync(schedule.Id);
        Assert.Equal(DateTimeOffset.Parse("2026-04-01T13:30:00Z"), DateTimeOffset.Parse(updated!.NextOccurrenceAt));
    }

    [Theory]
    [InlineData("00:60", "UTC")]
    [InlineData("", "UTC")]
    [InlineData("00:15", "Unknown/Zone")]
    public void Hourly_Schedule_Rejects_Invalid_Recurrence(string runAt, string timezone)
    {
        Assert.Throws<ArgumentException>(() => TaskOrchestratorService.ComputeNextOccurrence("hourly", runAt, timezone));
    }

    [Theory]
    [InlineData("2026-04-01T12:59:59Z", 3, "2026-04-01T13:00:00Z")]
    [InlineData("2026-04-01T13:00:00Z", 3, "2026-04-08T13:00:00Z")]
    [InlineData("2026-04-05T02:00:00Z", 0, "2026-04-05T13:00:00Z")]
    [InlineData("2026-03-06T12:00:00Z", 1, "2026-03-09T13:00:00Z")]
    public void Weekly_Schedule_Uses_The_Selected_Local_Weekday(string now, int weekday, string expected)
    {
        var next = TaskOrchestratorService.ComputeNextOccurrence("weekly", "09:00", "America/New_York",
            DateTimeOffset.Parse(now), weekday);
        Assert.Equal(DateTimeOffset.Parse(expected), DateTimeOffset.Parse(next));
    }

    [Fact]
    public async Task Schedule_Edit_Preserves_History_And_Pause_And_Does_Not_Recreate_Deleted_Work()
    {
        var clock = new Clock { Now = DateTimeOffset.Parse("2026-04-01T12:22:15Z") };
        var (orch, store) = await CreateOrchestratorAsync(clock: clock);
        var input = new CreateScheduleRequest
        {
            Name = "Review", Objective = "Report", AgentId = "agent-repo-analyst",
            RuntimeId = "rt-local-primary", Frequency = "weekly", RunAt = "08:00", DayOfWeek = 5
        };
        var schedule = await orch.CreateScheduleAsync(input);
        var run = await orch.TriggerScheduleNowAsync(schedule.Id);
        Assert.True(run.Ok, run.Error);
        var paused = await orch.ToggleScheduleAsync(schedule.Id);
        Assert.Equal(DateTimeOffset.Parse("2026-04-03T08:00:00Z"), DateTimeOffset.Parse(paused!.NextOccurrenceAt));
        clock.Now = clock.Now.AddHours(1);
        await Assert.ThrowsAsync<ArgumentException>(() => orch.UpdateScheduleAsync(schedule.Id, input with { DayOfWeek = 7 }));
        var edited = await orch.UpdateScheduleAsync(schedule.Id, input with { DayOfWeek = 1, Name = "Weekly review" });
        Assert.NotNull(edited);
        Assert.Equal(schedule.Id, edited.Id);
        Assert.Equal(schedule.CreatedAt, edited.CreatedAt);
        Assert.False(edited.Enabled);
        Assert.Equal(run.Run!.Id, edited.LastRunId);
        Assert.Equal(paused.LastTriggeredAt, edited.LastTriggeredAt);
        Assert.Equal(DateTimeOffset.Parse("2026-04-06T08:00:00Z"), DateTimeOffset.Parse(edited.NextOccurrenceAt));
        Assert.Equal(edited, await store.GetScheduleAsync(schedule.Id));
        await orch.DeleteScheduleAsync(schedule.Id);
        Assert.Null(await orch.UpdateScheduleAsync(schedule.Id, input));
        Assert.Null(await store.GetScheduleAsync(schedule.Id));
    }

    private static WebApplication BuildWorkspaceApi(TaskOrchestratorService orch, SqliteDataStore store)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(orch);
        builder.Services.AddSingleton<AgentTeam.Core.Contracts.IDataStore>(store);
        builder.Services.AddSingleton<AgentTeam.Core.Contracts.IEventBus>(new InMemoryEventBus());
        var app = builder.Build();
        var api = app.MapGroup("/api");
        api.MapWorkspaceEndpoints();
        api.MapRuntimeEndpoints();
        api.MapScheduleEndpoints();
        api.MapTaskAndRunEndpoints();
        return app;
    }

    [Fact]
    public async Task Standup_Reads_Are_Independent_Durable_And_Do_Not_Remove_History()
    {
        var (orch, store) = await CreateOrchestratorAsync();
        await using var app = BuildWorkspaceApi(orch, store);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/api/") };
        var run = (await store.GetRunsAsync()).First(r => r.State == "completed" && r.AttentionNote != null);
        var path = $"runs/{run.Id}/standup";
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"{path}/result/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"{path}/result/read", null)).StatusCode);
        var snapshot = await client.GetFromJsonAsync<WorkspaceSnapshot>("state");
        var saved = snapshot!.Runs.Single(r => r.Id == run.Id);
        Assert.True(saved.StandupResultRead);
        Assert.False(saved.StandupFollowUpRead);

        await Task.WhenAll(
            client.PutAsync($"{path}/follow-up/read", null),
            client.PutAsJsonAsync($"runs/{run.Id}/rating", new { rating = 5 }));
        var (reopened, _) = await CreateOrchestratorAsync();
        var restored = (await reopened.GetSnapshotAsync()).Runs.Single(r => r.Id == run.Id);
        Assert.True(restored.StandupResultRead);
        Assert.True(restored.StandupFollowUpRead);
        Assert.Equal(5, restored.ManagerRating);
        Assert.Equal(run.Output, restored.Output);
        Assert.Equal(run.AttentionNote, restored.AttentionNote);
        Assert.Equal(run.Artifacts, restored.Artifacts);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsync("runs/missing/standup/result/read", null)).StatusCode);
    }

    [Fact]
    public async Task Standup_Does_Not_Dismiss_Live_Work_As_Results_Or_Nonexistent_FollowUps()
    {
        var (orch, store) = await CreateOrchestratorAsync();
        var failed = (await store.GetRunsAsync()).First(r => r.State == "failed");
        var waiting = failed with { Id = "waiting", State = "waiting", EndedAt = null };
        await store.UpsertRunAsync(waiting);
        await using var app = BuildWorkspaceApi(orch, store);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/api/runs/") };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync("waiting/standup/result/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync($"{failed.Id}/standup/follow-up/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync($"{failed.Id}/standup/invalid/read", null)).StatusCode);
        Assert.False((await store.GetRunAsync(waiting.Id))!.StandupResultRead);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"{failed.Id}/standup/result/read", null)).StatusCode);
        var result = (await store.GetRunAsync(failed.Id))!;
        Assert.True(result.StandupResultRead);
        Assert.False(result.StandupFollowUpRead);
        Assert.Equal("failed", result.State);
    }

    [Fact]
    public async Task Standup_Activity_Read_Is_Bound_To_The_Exact_Watched_Update()
    {
        var clock = new Clock();
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        var (box, request) = await EnrollAsync(orch, Profile);
        Assert.True((await orch.StartTaskAsync(request)).Ok);
        var attempt = (await orch.PulseAsync(box.RuntimeId, new(Profile, [], true), default))!.Job!.Attempt;
        await orch.ReportAsync(box.RuntimeId, new(attempt, 1, [new("started", "Ready")]), default);
        var run = (await store.GetRunAsync(attempt.RunId))!;
        await using var app = BuildWorkspaceApi(orch, store);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/api/runs/") };
        var path = $"{run.Id}/standup/activity/read";
        var update = $"running:{run.Events[^1].Id}";
        var mark = $"{path}?update={Uri.EscapeDataString(update)}";
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync(path, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(mark, null)).StatusCode);
        clock.Now = clock.Now.AddSeconds(10);
        Assert.Contains(attempt, (await orch.PulseAsync(box.RuntimeId, new(Profile, [attempt], false), default))!.Renewed);
        var read = (await store.GetRunAsync(run.Id))!;
        Assert.Equal(update, read.StandupActivityRead);
        Assert.Equal(run.Events.Count, read.Events.Count);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(mark, null)).StatusCode);
        await orch.ReportAsync(box.RuntimeId, new(attempt, 2, [new("message", "Progress")]), default);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync(mark, null)).StatusCode);
        var progress = (await store.GetRunAsync(run.Id))!;
        Assert.Equal("Progress", progress.Events[^1].Summary);
        Assert.NotEqual($"running:{progress.Events[^1].Id}", progress.StandupActivityRead);
        await orch.ReportAsync(box.RuntimeId, new(attempt, 3, [new("completed", "Done", "Report")]), default);
        var done = (await store.GetRunAsync(run.Id))!;
        Assert.Equal("completed", done.State);
        Assert.False(done.StandupResultRead);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsync($"{path}?update=completed:{done.Events[^1].Id}", null)).StatusCode);
    }

    [Fact]
    public async Task Schedule_Api_Exposes_Browser_Timezone_And_Updates_In_Place()
    {
        var (orch, store) = await CreateOrchestratorAsync();
        await using var app = BuildWorkspaceApi(orch, store);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/api/") };
        var input = new CreateScheduleRequest
        {
            Name = "Legacy", Objective = "Report", AgentId = "agent-repo-analyst", RuntimeId = "rt-local-primary",
            Frequency = "daily", RunAt = "09:00", Timezone = "Eastern Standard Time"
        };
        var original = await orch.CreateScheduleAsync(input);
        var snapshot = await client.GetFromJsonAsync<WorkspaceSnapshot>("state");
        var zone = snapshot!.Schedules.Single(s => s.Id == original.Id).Timezone;
        Assert.Equal("America/New_York", zone);
        var path = $"schedules/{original.Id}";
        using var response = await client.PutAsJsonAsync(path, input with { Frequency = "weekly", DayOfWeek = 0, Timezone = zone });
        response.EnsureSuccessStatusCode();
        var saved = await response.Content.ReadFromJsonAsync<ScheduleRecord>();
        Assert.Equal(original.Id, saved!.Id);
        Assert.Equal(0, (await store.GetScheduleAsync(original.Id))!.DayOfWeek);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(path, input with { DayOfWeek = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync("schedules/missing", input)).StatusCode);
    }

    private static readonly RunnerProfile Profile = new("devbox", ["demo"], true, true, "Windows", "test", true);

    private static async Task<(DeviceGrant Grant, CreateTaskRequest Task)> EnrollAsync(
        TaskOrchestratorService orch, RunnerProfile profile)
    {
        var invitation = await orch.InviteDeviceAsync(new("Demo", profile.Type), default);
        var grant = await orch.PairDeviceAsync(invitation.Code, profile, default);
        Assert.NotNull(grant);
        Assert.NotNull(await orch.ManageDeviceAsync(grant.RuntimeId, "approve", grant.Fingerprint, default));
        var agent = await orch.CreateAgentAsync(new()
        {
            Name = "Analyst", Instructions = "First", Role = "Analyst", AllowedTools = [],
            RuntimeType = profile.Type, DefaultRuntimeId = grant.RuntimeId, Lifecycle = "active"
        });
        return (grant, new() { AgentId = agent.Id, Objective = "Report", RuntimeId = grant.RuntimeId, Workspace = "demo" });
    }

    private static async Task<RunnerJob> StartClarifyingAsync(TaskOrchestratorService orch, RunnerProfile profile)
    {
        var (grant, template) = await EnrollAsync(orch, profile);
        var started = await orch.StartTaskAsync(template with
        {
            Workspace = profile.Delegated ? RunnerProfile.Scratch : "demo", DelegatedReport = profile.Delegated ? "local" : null,
            Inputs = "Report by region", Priority = "high"
        });
        Assert.True(started.Ok, started.Error);
        var job = (await orch.PulseAsync(grant.RuntimeId, new(profile, [], true), default))!.Job!;
        Assert.True(job.SupportsClarification);
        Assert.NotNull(await orch.ReportAsync(grant.RuntimeId, new(job.Attempt, 1, [new("started", "Ready")]), default));
        return job;
    }

    [Fact]
    public async Task Clarification_Is_Durable_Attempt_Bound_And_Independent_Of_Permission_Decisions()
    {
        var clock = new Clock();
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        var profile = (Profile with { Type = "local_pc" }).AsDelegated(false);
        var attempt = (await StartClarifyingAsync(orch, profile)).Attempt;
        var runId = attempt.RunId;
        var id = (await store.GetRunAsync(runId))!.RuntimeId;
        var question = new ClarificationRequest(attempt, 1, "Which scope?", ["All", "One"], clock.Now.AddMinutes(15));
        var action = new ActionRequest(attempt, 1, RunnerActions.CopilotPermission, "Publish", new string('A', 64));
        Assert.Null(await orch.RequestClarificationAsync(id, question with { Choices = ["One", "one"] }, default));
        Assert.Null(await orch.RequestClarificationAsync(id, question with { Number = 2 }, default));
        Assert.Null((await orch.RequestClarificationAsync(id, question, default))!.Answer);
        var waiting = (await store.GetRunAsync(runId))!;
        Assert.Equal("waiting", waiting.State);
        Assert.Equal(question.Choices, Assert.Single(waiting.Dispatch!.Clarifications!).Request.Choices);
        Assert.Null(await orch.RequestApprovalAsync(id, action, default));
        Assert.Null(await orch.ReportAsync(id, new(attempt, 2, [new("completed", "Done")]), default));
        Assert.Null(await orch.ReportAsync(id, new(attempt, 2, [new("blocked", "Other")]), default));
        await Assert.ThrowsAsync<ArgumentException>(() => orch.MarkStandupReadAsync(runId, "activity", $"waiting:{waiting.Events[^1].Id}"));
        var (restarted, _) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        Assert.Null((await restarted.RequestClarificationAsync(id, question, default))!.Answer);
        Assert.Equal(waiting.Revision, (await store.GetRunAsync(runId))!.Revision);
        Assert.Null(await restarted.RequestClarificationAsync(id, question with { Choices = ["Other"] }, default));
        for (var minute = 0; minute < 11; minute++)
        {
            clock.Now = clock.Now.AddMinutes(1);
            await restarted.PulseAsync(id, new(profile, [attempt], false), default);
            await restarted.ReconcileDevicesAsync(default);
        }
        var answer = new ClarificationAnswer(attempt, 1, "All except draft");
        Assert.False(await restarted.AnswerClarificationAsync(runId, answer with { Answer = " " }, default));
        Assert.False(await restarted.AnswerClarificationAsync(runId, answer with { Attempt = attempt with { AttemptId = "old" } }, default));
        Assert.True(await restarted.AnswerClarificationAsync(runId, answer, default));
        Assert.False(await restarted.AnswerClarificationAsync(runId, answer, default));
        Assert.Null(await restarted.RequestClarificationAsync("other", question, default));
        Assert.Equal(answer.Answer, (await restarted.RequestClarificationAsync(id, question, default))!.Answer);
        Assert.Equal(answer.Answer, (await restarted.RequestClarificationAsync(id, question, default))!.Answer);
        var resumed = (await store.GetRunAsync(runId))!;
        Assert.Equal("running", resumed.State);
        Assert.Single(resumed.Events, e => e.Type == "clarification_consumed");
        Assert.DoesNotContain(resumed.Logs, log => log.Contains(answer.Answer));
        var next = question with { Number = 2, Question = "What format?", Choices = [] };
        Assert.Null((await restarted.RequestApprovalAsync(id, action, default))!.Approved);
        Assert.Null(await restarted.RequestClarificationAsync(id, next, default));
        Assert.Null(await restarted.ReportAsync(id, new(attempt, 2, [new("blocked", ClarificationRequest.TimeoutMessage)]), default));
        Assert.True(await restarted.DecideApprovalAsync(runId, new(action, true), default));
        Assert.True((await restarted.RequestApprovalAsync(id, action, default))!.Approved);
        Assert.Null((await restarted.RequestClarificationAsync(id, next, default))!.Answer);
        Assert.False(await restarted.AnswerClarificationAsync(runId, answer, default));
        Assert.Null(await restarted.RequestClarificationAsync(id, question, default));
        Assert.True(await restarted.AnswerClarificationAsync(runId, new(attempt, 2, "Summary"), default));
        Assert.Equal("Summary", (await restarted.RequestClarificationAsync(id, next, default))!.Answer);
        Assert.Null(await restarted.RequestApprovalAsync(id, action, default));
        Assert.Null(await restarted.ReportAsync(id, new(attempt, 2, [new("completed", "Done", "PRIVATE")]), default));
        Assert.NotNull(await restarted.ReportAsync(id, new(attempt, 2, [new("completed", "Done")]), default));
        Assert.Null(await restarted.RequestClarificationAsync(id, next, default));
        Assert.Empty((await store.GetRunAsync(runId))!.Artifacts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task Clarification_Deadline_Blocks_And_Retry_Adds_Context_Only_To_A_New_Run(bool workCenter)
    {
        var clock = new Clock();
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        var profile = Profile with { ManagedTools = [], ExecutionProtocol = "acp" };
        if (workCenter) profile = (profile with { Type = "local_pc" }).AsDelegated(true, workCenter: true);
        var job = await StartClarifyingAsync(orch, profile);
        var attempt = job.Attempt;
        var runId = attempt.RunId;
        var id = (await store.GetRunAsync(runId))!.RuntimeId;
        var question = new ClarificationRequest(attempt, 1, "Which regions?", [], clock.Now.AddMinutes(1));
        Assert.NotNull(await orch.RequestClarificationAsync(id, question, default));
        Assert.False((await orch.RetryRunAsync(runId, clarification: "East")).Ok);
        clock.Now = question.ExpiresAt;
        Assert.False(await orch.AnswerClarificationAsync(runId, new(attempt, 1, "Late"), default));
        var report = $"## Blocked: {ClarificationRequest.TimeoutMessage}";
        var note = Worker.TaskReport(job, report, null, AgencyAcp.BlockedReason(report));
        Assert.NotNull(await orch.ReportAsync(id, new(attempt, 2, [note]), default));
        var blocked = (await store.GetRunAsync(runId))!;
        Assert.Equal("blocked", blocked.State);
        Assert.Equal(question.Question, Assert.Single(blocked.Dispatch!.Clarifications!).Request.Question);
        Assert.Equal(workCenter, blocked.Artifacts.Count == 0);
        Assert.False((await orch.RetryRunAsync(runId, clarification: " ")).Ok);
        Assert.False((await orch.RetryRunAsync(runId, clarification: new string('x', 4001))).Ok);
        var retry = await orch.RetryRunAsync(runId, clarification: " East and West ");
        Assert.True(retry.Ok, retry.Error);
        Assert.Equal(runId, retry.Run!.RetryOf);
        Assert.NotEqual(runId, retry.Run.Id);
        Assert.Null(retry.Run.Dispatch!.Clarifications);
        Assert.Equal(workCenter, retry.Run.Dispatch.LocalReportOnly);
        Assert.Equal(job.RepositoryBinding, retry.Task!.RepositoryBinding);
        Assert.Equal("high", retry.Task.Priority);
        Assert.Equal("Report by region\n\nOwner clarification: East and West", retry.Task.Inputs);
        Assert.Equal("Report by region", (await store.GetTaskAsync(blocked.TaskId))!.Inputs);
        Assert.Equal(blocked.Revision, (await store.GetRunAsync(runId))!.Revision);
        Assert.True((await orch.CancelRunAsync(retry.Run.Id)).Ok);
        var unchanged = await orch.RetryRunAsync(runId);
        Assert.True(unchanged.Ok, unchanged.Error);
        Assert.Equal(job.Inputs, unchanged.Task!.Inputs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Clarification_Cannot_Resume_After_Stop_Or_Lease_Loss(bool stop)
    {
        var clock = new Clock();
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        var profile = Profile with { ExecutionProtocol = "acp", ManagedTools = [] };
        var attempt = (await StartClarifyingAsync(orch, profile)).Attempt;
        var id = (await store.GetRunAsync(attempt.RunId))!.RuntimeId;
        var question = new ClarificationRequest(attempt, 1, "Which task?", [], clock.Now.AddMinutes(10));
        Assert.NotNull(await orch.RequestClarificationAsync(id, question, default));
        if (stop)
        {
            Assert.True((await orch.CancelRunAsync(attempt.RunId)).Ok);
            Assert.True((await orch.RequestClarificationAsync(id, question, default))!.Cancel);
        }
        else
        {
            clock.Now = clock.Now.AddSeconds(91);
            Assert.Null(await orch.RequestClarificationAsync(id, question, default));
            await orch.ReconcileDevicesAsync(default);
        }
        Assert.False(await orch.AnswerClarificationAsync(attempt.RunId, new(attempt, 1, "All"), default));
        Assert.Equal(stop ? "cancelling" : "interrupted", (await store.GetRunAsync(attempt.RunId))!.State);
    }

    [Fact]
    public async Task Delegated_Upgrade_Preserves_Agent_And_Requires_Owner_And_Device_Agreement()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var managed = Profile with { Type = "local_pc", ManagedTools = [], ExecutionProtocol = "acp" };
        var (grant, request) = await EnrollAsync(orch, managed);
        var id = grant.RuntimeId;
        var agent = await orch.UpdateAgentAsync(request.AgentId, new() { Name = "Alex", Role = "PM", Instructions = "Review",
            DefaultRuntimeId = id, AllowedTools = ["fs_read"] });
        var schedule = await orch.CreateScheduleAsync(new()
        {
            Name = "Review", AgentId = request.AgentId, RuntimeId = id, Objective = "Review",
            Workspace = request.Workspace, Frequency = "daily", RunAt = "09:00"
        });
        var delegated = managed.AsDelegated(false);
        Assert.Null(await orch.PulseAsync(id, new(delegated, [], true), default));
        var queued = await orch.StartTaskAsync(request);
        Assert.True(queued.Ok, queued.Error);
        Assert.Null(await orch.ManageDeviceAsync(id, "delegate", grant.Fingerprint, default));
        await orch.CancelRunAsync(queued.Run!.Id);
        Assert.Null(await orch.ManageDeviceAsync(id, "delegate", "wrong", default));
        Assert.NotNull(await orch.ManageDeviceAsync(id, "delegate", grant.Fingerprint, default));
        Assert.Null(await orch.PulseAsync(id, new(managed, [], true), default));
        Assert.Null(await orch.PulseAsync(id, new(delegated with { ShareReports = true }, [], true), default));
        Assert.Null(await orch.PulseAsync(id, new(delegated with { ExecutionProtocol = "jsonl" }, [], true), default));
        Assert.NotNull(await orch.PulseAsync(id, new(delegated, [], false), default));
        Assert.False((await orch.TriggerScheduleNowAsync(schedule.Id)).Ok);
        Assert.False((await orch.RetryRunAsync(queued.Run.Id)).Ok);
        Assert.False((await orch.StartTaskAsync(request with { DelegatedReport = "shared" })).Ok);
        var started = await orch.StartTaskAsync(request with { DelegatedReport = "local" });
        Assert.True(started.Ok, started.Error);
        Assert.True(started.Run!.Dispatch!.LocalReportOnly);
        var job = (await orch.PulseAsync(id, new(delegated, [], true), default))!.Job!;
        Assert.True(job.Delegated);
        Assert.Equal(agent!.CurrentVersion, job.Version);
        Assert.Empty(job.Tools);
        var attempt = job.Attempt;
        Assert.NotNull(await orch.ReportAsync(id, new(attempt, 1, [new("started", "Ready")]), default));
        var action = new ActionRequest(attempt, 1, RunnerActions.CopilotPermission, "Verify on device", new string('F', 64));
        Assert.Null(await orch.RequestApprovalAsync(id, action with { Tool = "git_commit" }, default));
        Assert.Null((await orch.RequestApprovalAsync(id, action, default))!.Approved);
        Assert.True(await orch.DecideApprovalAsync(attempt.RunId, new(action, true), default));
        Assert.Null(await orch.RequestApprovalAsync(id, action with { Digest = new string('A', 64) }, default));
        Assert.True((await orch.RequestApprovalAsync(id, action, default))!.Approved);
        Assert.Null(await orch.RequestApprovalAsync(id, action, default));
        Assert.Null(await orch.ReportAsync(id, new(attempt, 2, [new("completed", "Done", "private")]), default));
        Assert.NotNull(await orch.ReportAsync(id, new(attempt, 2, [new("blocked", "Review locally")]), default));
        Assert.Empty((await store.GetRunAsync(attempt.RunId))!.Artifacts);
        var book = await orch.GetNotebookAsync(request.AgentId);
        Assert.Contains(book!.Entries, e => e.SourceRunIds.Contains(attempt.RunId) && e.Text.Contains("Local-only"));
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task WorkCenter_Upgrade_Pins_Privacy_And_Delivers_An_Entire_Redacted_Scratch_Report()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var classic = (Profile with { Type = "local_pc" }).AsDelegated(false);
        var (grant, template) = await EnrollAsync(orch, classic);
        var id = grant.RuntimeId;
        var request = template with { Workspace = RunnerProfile.Scratch, DelegatedReport = "local" };
        var old = await orch.StartTaskAsync(request);
        Assert.True(old.Ok, old.Error);
        var center = classic.AsDelegated(true, workCenter: true);
        Assert.Null(await orch.PulseAsync(id, new(center, [], true), default));
        Assert.Null(await orch.ManageDeviceAsync(id, "work-center", grant.Fingerprint, default));
        await orch.CancelRunAsync(old.Run!.Id);
        Assert.Null(await orch.ManageDeviceAsync(id, "work-center", "wrong", default));
        Assert.NotNull(await orch.ManageDeviceAsync(id, "work-center", grant.Fingerprint, default));
        Assert.Null(await orch.PulseAsync(id, new(classic, [], true), default));
        Assert.NotNull(await orch.PulseAsync(id, new(center, [], false), default));
        Assert.False((await orch.RetryRunAsync(old.Run.Id)).Ok);
        var shared = request with { DelegatedReport = "shared" };
        Assert.False((await orch.StartTaskAsync(shared)).Ok);
        await orch.UpdateAgentAsync(request.AgentId, new() { Name = "Alex", Role = "PM", Instructions = "Review",
            DefaultRuntimeId = id, AllowedTools = [RunnerActions.ShareReport] });

        var schedule = await orch.CreateScheduleAsync(new() { Name = "Review", AgentId = request.AgentId,
            RuntimeId = id, Objective = "Review", Workspace = request.Workspace, DelegatedReport = "local",
            Frequency = "daily", RunAt = "09:00" });
        Assert.True((await orch.TriggerScheduleNowAsync(schedule.Id)).Ok);
        var local = (await orch.PulseAsync(id, new(center, [], true), default))!.Job!;
        Assert.Empty(local.Tools);
        Assert.Null(Worker.TaskReport(local, "PRIVATE", null, null).Report);
        Assert.NotNull(await orch.ReportAsync(id, new(local.Attempt, 1, [new("started", "Ready")]), default));
        Assert.Null(await orch.ReportAsync(id, new(local.Attempt, 2, [new("completed", "Bad", "PRIVATE")]), default));
        Assert.NotNull(await orch.ReportAsync(id, new(local.Attempt, 2, [new("completed", "Local")]), default));

        var queued = await orch.StartTaskAsync(shared);
        Assert.True(queued.Ok, queued.Error);
        Assert.False(queued.Run!.Dispatch!.LocalReportOnly);
        var job = (await orch.PulseAsync(id, new(center, [], true), default))!.Job!;
        Assert.True(center.AllowsScratch(job.Tools, job.Repositories));
        var attempt = job.Attempt;
        Assert.NotNull(await orch.ReportAsync(id, new(attempt, 1, [new("started", "Ready")]), default));
        var action = new ActionRequest(attempt, 1, RunnerActions.CopilotPermission, "Review command",
            new string('A', 64), Details: "git status");
        Assert.Null((await orch.RequestApprovalAsync(id, action, default))!.Approved);
        Assert.False(await orch.DecideApprovalAsync(attempt.RunId, new(action with { Details = "changed" }, true), default));
        Assert.True(await orch.DecideApprovalAsync(attempt.RunId, new(action, true), default));
        Assert.True((await orch.RequestApprovalAsync(id, action, default))!.Approved);
        var body = "## Blocked: Missing connection\nAuthorization: Basic PRIVATE\n" +
            new string('x', RunnerNote.MaxReportBytes) + "\nNext: reconnect.";
        var result = Worker.TaskReport(job, body, null, AgencyAcp.BlockedReason(body));
        Assert.NotNull(await orch.ReportAsync(id, new(attempt, 2, [result]), default));
        var saved = (await store.GetRunAsync(attempt.RunId))!;
        Assert.Equal("blocked", saved.State);
        Assert.Equal("Missing connection", saved.ErrorMessage);
        var report = Assert.Single(saved.Artifacts).Content;
        Assert.EndsWith("Next: reconnect.", report);
        Assert.DoesNotContain("PRIVATE", report);
        var book = await orch.GetNotebookAsync(request.AgentId);
        Assert.Contains(book!.Entries, e => e.SourceRunIds.Contains(attempt.RunId) && e.Text.Contains("Missing connection"));
    }

    [Fact]
    public async Task Delegated_Sharing_Requires_Both_Opt_Ins_And_Never_Upgrades_Private_Work()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var profile = (Profile with { Type = "local_pc" }).AsDelegated(true);
        var (grant, request) = await EnrollAsync(orch, profile);
        var id = grant.RuntimeId;
        var shared = request with { DelegatedReport = "shared" };
        Assert.False((await orch.StartTaskAsync(shared)).Ok);
        var schedule = await orch.CreateScheduleAsync(new()
        {
            Name = "Review", AgentId = request.AgentId, RuntimeId = id, Objective = "Review",
            Workspace = "demo", DelegatedReport = "local", Frequency = "daily", RunAt = "09:00"
        });
        Assert.True((await orch.TriggerScheduleNowAsync(schedule.Id)).Ok);
        await orch.UpdateAgentAsync(request.AgentId, new() { Name = "Alex", Role = "PM", Instructions = "Review",
            DefaultRuntimeId = id, AllowedTools = [RunnerActions.ShareReport] });
        var copy = await orch.DuplicateAgentAsync(request.AgentId);
        Assert.Empty(copy!.AllowedTools);
        var job = (await orch.PulseAsync(id, new(profile, [], true), default))!.Job!;
        Assert.Empty(job.Tools);
        Assert.NotNull(await orch.ReportAsync(id, new(job.Attempt, 1, [new("started", "Ready"), new("completed", "Local")]), default));
        Assert.False((await orch.RetryRunAsync(job.Attempt.RunId)).Ok);
        Assert.False((await orch.TriggerScheduleNowAsync(schedule.Id)).Ok);
        Assert.False((await orch.StartTaskAsync(shared with { Workspace = RunnerProfile.Scratch })).Ok);
        var started = await orch.StartTaskAsync(shared);
        Assert.True(started.Ok, started.Error);
        var approved = (await orch.PulseAsync(id, new(profile, [], true), default))!.Job!;
        Assert.Equal([RunnerActions.ShareReport], approved.Tools);
        Assert.NotNull(await orch.ReportAsync(id, new(approved.Attempt, 1,
            [new("started", "Ready"), new("completed", "Done", "Redacted report")]), default));
        Assert.Equal("Redacted report", Assert.Single((await store.GetRunAsync(approved.Attempt.RunId))!.Artifacts).Content);
        var waiting = await orch.StartTaskAsync(shared);
        Assert.True(waiting.Ok, waiting.Error);
        await orch.UpdateAgentAsync(request.AgentId, new() { Name = "Alex", Role = "PM", Instructions = "Review",
            DefaultRuntimeId = id, AllowedTools = [] });
        Assert.Null((await orch.PulseAsync(id, new(profile, [], true), default))!.Job);
        Assert.Equal("failed", (await store.GetRunAsync(waiting.Run!.Id))!.State);
    }

    [Fact]
    public async Task Notebook_Corrections_Followups_And_Forget_Survive_Restarts_Without_Sharing_With_Copies()
    {
        var (orch, store) = await CreateOrchestratorAsync();
        var failed = (await store.GetRunsAsync()).First(r => r.State == "failed");
        var id = failed.AgentId;
        var initial = (await orch.GetNotebookAsync(id))!;
        var experience = Assert.Single(initial.Entries, e => e.SourceRunIds.Contains(failed.Id));
        Assert.Contains("failed", experience.Text);
        var edited = (await orch.ChangeNotebookAsync(id, new("save", initial.Revision, experience.Id,
            "Project Juniper: retry succeeded after a clean build.", "experience", "Juniper", true)))!;
        Assert.Equal(experience.Text, Assert.Single(edited.Entries[0].Revisions).Text);
        await Assert.ThrowsAsync<ArgumentException>(() => orch.ChangeNotebookAsync(id, new("forget", initial.Revision, experience.Id)));
        var asked = (await orch.ChangeNotebookAsync(id, new("ask", edited.Revision, Text: "Why did Juniper need a retry?")))!;
        var thread = Assert.Single(asked.Threads);
        Assert.Equal([experience.Id], Assert.Single(thread.Turns).EvidenceIds);
        var (again, _) = await CreateOrchestratorAsync();
        var followed = (await again.ChangeNotebookAsync(id, new("ask", asked.Revision, thread.Id, "What happened then?")))!;
        Assert.Contains(experience.Id, followed.Threads[0].Turns[1].EvidenceIds);
        var saved = (await again.ChangeNotebookAsync(id, new("save", followed.Revision,
            Text: "Check the release branch.", Kind: "procedural", SourceRunIds: [failed.Id])))!;
        var copy = (await again.DuplicateAgentAsync(id))!;
        var empty = (await again.GetNotebookAsync(copy.Id))!;
        Assert.Empty(empty.Entries);
        Assert.Empty(empty.Threads);
        await Assert.ThrowsAsync<ArgumentException>(() => again.ChangeNotebookAsync(copy.Id,
            new("save", "", Text: "Borrowed", Kind: "semantic", SourceRunIds: [failed.Id])));
        await again.ChangeNotebookAsync(id, new("forget", saved.Revision, experience.Id));
        var (reopened, _) = await CreateOrchestratorAsync();
        var retained = (await reopened.GetNotebookAsync(id))!;
        Assert.DoesNotContain(retained.Entries, m => m.Id == experience.Id);
        Assert.Empty(retained.Threads[0].Turns[0].EvidenceIds);
        Assert.NotNull(await store.GetRunAsync(failed.Id));
        var unknown = await reopened.ChangeNotebookAsync(id, new("ask", retained.Revision, Text: "Zirconium?"));
        Assert.Empty(unknown!.Threads[0].Turns[0].EvidenceIds);
        Assert.Equal(DeleteAgentResult.Deleted, await reopened.DeleteAgentAsync(id));
        Assert.Null(await store.GetNotebookAsync(id, default));
        Assert.False(await store.TrySaveNotebookAsync(id, new(), "", default));
    }

    [Fact]
    public async Task Direct_Acp_Blocked_Turn_Preserves_The_Explanation_Alongside_Partial_Deliverables()
    {
        var (orch, _) = await CreateOrchestratorAsync();
        var snapshot = await orch.GetSnapshotAsync();
        var run = snapshot.Runs.First(r => r.RuntimeType == "local_pc");
        var task = snapshot.Tasks.Single(t => t.Id == run.TaskId);
        var agent = snapshot.Agents.Single(a => a.Id == run.AgentId) with { AllowedTools = ["fs_write"] };
        var runtime = snapshot.Runtimes.Single(r => r.Id == run.RuntimeId) with
        {
            ExecutionProtocol = "acp", LauncherCommand = "node direct.cjs", McpPolicy = "explicit_only"
        };
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "direct.cjs"), """
            const emit = m => console.log(JSON.stringify({jsonrpc:'2.0', ...m}));
            require('node:readline').createInterface({input:process.stdin}).on('line', line => {
              const {id,method,params} = JSON.parse(line);
              if (method === 'initialize') return emit({id,result:{protocolVersion:1}});
              if (method === 'session/new') return emit({id,result:{sessionId:'local'}});
              if (!params.prompt[0].text.includes('## Blocked:')) process.exit(1);
              require('node:fs').writeFileSync(require('node:path').join(process.env.AGENT_TEAM_ARTIFACT_DIR,'partial.md'),'Draft');
              emit({method:'session/update',params:{sessionId:'local',update:{sessionUpdate:'agent_message_chunk',
                content:{type:'text',text:'## Blocked: missing approval\n\nOnly a draft was prepared.'}}}});
              emit({id,result:{stopReason:'end_turn'}});
            });
            """);
        var adapter = new LocalPcRuntimeAdapter(Options.Create(new RunnerOptions { ExecutionMode = RunnerExecutionMode.AgencyCopilot }),
            Options.Create(new LocalResourceOptions { DataDirectory = _tempDir }), NullLogger<LocalPcRuntimeAdapter>.Instance);
        var updates = new List<RunProgressUpdate>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await adapter.StartRunAsync(new(run, task, agent, runtime,
            (update, _) => { updates.Add(update); return Task.CompletedTask; }, _tempDir), timeout.Token);
        Assert.Equal("blocked", updates[^1].NextRunState);
        Assert.Equal("idle", updates[^1].NextAgentExecutionState);
        Assert.Equal("missing approval", updates[^1].ErrorMessage);
        Assert.Contains(updates, u => u.NewArtifact?.Name == "partial.md");
        Assert.Contains(updates, u => u.NewArtifact?.Content.Contains("Only a draft was prepared.") == true);
    }

    [Fact]
    public async Task Acp_Blocked_Report_Is_Terminal_Retryable_And_Breaks_Consecutive_Successes()
    {
        if (!OperatingSystem.IsWindows()) return;
        var clock = new Clock();
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        var profile = Profile with { SupportsMemory = true, ExecutionProtocol = "acp" };
        var (device, request) = await EnrollAsync(orch, profile);
        async Task<RunnerJob> Claim()
        {
            clock.Now = clock.Now.AddMinutes(1);
            Assert.True((await orch.StartTaskAsync(request)).Ok);
            return (await orch.PulseAsync(device.RuntimeId, new(profile, [], true), default))!.Job!;
        }
        for (var i = 0; i < 2; i++)
        {
            var success = await Claim();
            Assert.NotNull(await orch.ReportAsync(device.RuntimeId, new(success.Attempt, 1,
                [new("started", "Ready"), new("completed", "Done", "Report")]), default));
        }
        Assert.True(Assert.Single((await orch.GetNotebookAsync(request.AgentId))!.Lessons).Automatic);

        var job = await Claim();
        const string report = "## Blocked: missing project access\r\n\r\nNo changes made.\r\npassword=synthetic";
        var note = Worker.TaskReport(job, report, null, AgencyAcp.BlockedReason(report));
        var batch = new RunnerBatch(job.Attempt, 1, [new("started", "Ready"), note]);
        Assert.Null(await orch.ReportAsync(device.RuntimeId, batch with { Notes = [new("started", "Ready"), note with { Report = null }] }, default));
        Assert.Equal(2, (await orch.ReportAsync(device.RuntimeId, batch, default))!.Sequence);
        Assert.Equal(2, (await orch.ReportAsync(device.RuntimeId, batch, default))!.Sequence);
        var run = (await store.GetRunAsync(job.Attempt.RunId))!;
        Assert.Equal("blocked", run.State);
        Assert.Equal("blocked", run.Events[^1].Type);
        Assert.NotNull(run.EndedAt);
        Assert.Equal("missing project access", run.ErrorMessage);
        Assert.Null(run.Output);
        var artifact = Assert.Single(run.Artifacts);
        Assert.Contains("No changes made.", artifact.Content);
        Assert.DoesNotContain("synthetic", artifact.Content);
        var agent = (await store.GetAgentAsync(request.AgentId))!;
        Assert.Equal("idle", agent.ExecutionState);
        Assert.Null(agent.CurrentTaskId);
        var notebook = (await orch.GetNotebookAsync(agent.Id))!;
        Assert.Empty(notebook.Lessons);
        Assert.Contains(notebook.Entries, m => m.Id == $"run:{run.Id}" && m.Text.Contains("missing project access"));
        Assert.False((await orch.CancelRunAsync(run.Id)).Ok);
        Assert.True(await orch.MarkStandupReadAsync(run.Id, "result", null));
        Assert.True((await orch.RetryRunAsync(run.Id)).Ok);
    }

    [Fact]
    public async Task Learning_Requires_Consecutive_Independent_Successes_And_Stops_On_Contradictory_Evidence()
    {
        var clock = new Clock();
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        var profile = Profile with { SupportsMemory = true, ExecutionProtocol = "acp", Workspaces = ["demo", "other"] };
        var (device, request) = await EnrollAsync(orch, profile);
        var pulse = new RunnerPulse(profile, [], true);
        var id = request.AgentId;
        async Task<RunnerJob> Run(string workspace, bool success = true)
        {
            clock.Now = clock.Now.AddMinutes(1);
            Assert.True((await orch.StartTaskAsync(request with { Workspace = workspace })).Ok);
            var job = (await orch.PulseAsync(device.RuntimeId, pulse, default))!.Job!;
            var done = success ? new RunnerNote("completed", "Ready", "untrusted deliverable") : new RunnerNote("failed", "Stopped");
            Assert.NotNull(await orch.ReportAsync(device.RuntimeId, new(job.Attempt, 1, [new("started", "Test"), done]), default));
            return job;
        }
        await Run("demo");
        await Run("other");
        Assert.Empty((await orch.GetNotebookAsync(id))!.Lessons);
        var second = await Run("demo");
        var lesson = Assert.Single((await orch.GetNotebookAsync(id))!.Lessons);
        Assert.True(lesson.Automatic);
        Assert.DoesNotContain("untrusted", lesson.Text);
        Assert.DoesNotContain(lesson.Text, second.MemoryContext);
        var third = await Run("demo", false);
        Assert.Contains("Compare the previous successful runs", third.MemoryContext);
        Assert.Contains((await store.GetRunAsync(third.Attempt.RunId))!.MemoryUsed!, use => use.Id == lesson.Id);
        var failed = Assert.Single((await orch.GetNotebookAsync(id))!.Lessons);
        Assert.False(failed.Automatic);
        Assert.Equal("failure", failed.Origin);
        var after = await Run("demo");
        Assert.DoesNotContain("Compare the previous successful runs", after.MemoryContext);
        Assert.DoesNotContain(failed.Text, after.MemoryContext);
        Assert.NotNull(await orch.RateRunAsync(after.Attempt.RunId, new() { Rating = 1 }));
        Assert.Empty((await orch.GetNotebookAsync(id))!.Lessons);
        Assert.Equal("acp", (await store.GetRuntimeAsync(device.RuntimeId))!.ExecutionProtocol);
    }

    [Fact]
    public async Task Learning_Feedback_Requires_Review_And_Expires_Even_When_Pinned()
    {
        var clock = new Clock();
        var (orch, _) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        var profile = Profile with { SupportsMemory = true };
        var (device, request) = await EnrollAsync(orch, profile);
        var id = request.AgentId;
        Assert.True((await orch.StartTaskAsync(request)).Ok);
        var job = (await orch.PulseAsync(device.RuntimeId, new(profile, [], true), default))!.Job!;
        await orch.ReportAsync(device.RuntimeId, new(job.Attempt, 1, [new("started", "Test"), new("completed", "Ok", "Report")]), default);
        await orch.RateRunAsync(job.Attempt.RunId, new() { Rating = 2, Feedback = "Include source links." });
        await orch.AddCoachingNoteAsync(id, new() { Category = "coaching", Text = "Shorter summaries." });
        var book = (await orch.GetNotebookAsync(id))!;
        var lesson = Assert.Single(book.Lessons, l => l.Origin == "feedback");
        Assert.False(lesson.Automatic);
        var coaching = Assert.Single(book.Lessons, l => l.Origin == "coaching");
        book = (await orch.ChangeNotebookAsync(id, new("dismiss", book.Revision, coaching.Id)))!;
        book = (await orch.ChangeNotebookAsync(id, new("save", book.Revision, Text: "Cite sources.", Kind: "preference",
            Pinned: true, SourceRunIds: lesson.SourceRunIds, LessonId: lesson.Id)))!;
        Assert.Empty(book.Lessons);
        var memory = Assert.Single(book.Entries, m => m.LessonId != null);
        Assert.False(memory.NeedsReview);
        clock.Now = clock.Now.AddDays(91);
        Assert.True(Assert.Single((await orch.GetNotebookAsync(id))!.Entries, m => m.Id == memory.Id).NeedsReview);
        Assert.True((await orch.StartTaskAsync(request)).Ok);
        var next = (await orch.PulseAsync(device.RuntimeId, new(profile, [], true), default))!.Job!;
        Assert.DoesNotContain("Cite sources.", next.MemoryContext);
        book = (await orch.ChangeNotebookAsync(id, new("save", book.Revision, memory.Id, "Verify links.", "preference")))!;
        Assert.False(Assert.Single(book.Entries, m => m.Id == memory.Id).NeedsReview);
        Assert.Empty(book.Lessons);
    }

    [Fact]
    public async Task Memory_Recall_At_Claim_Respects_Workspace_Project_And_Forget_Without_Changing_Granted_Tools()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var profile = Profile with { Type = "local_pc", ManagedTools = [], SupportsMemory = true, Workspaces = ["demo", "other"] };
        var (device, request) = await EnrollAsync(orch, profile);
        var id = device.RuntimeId;
        var pulse = new RunnerPulse(profile, [], true);
        var work = request with { Objective = "Juniper SDK upgrade" };
        Assert.True((await orch.StartTaskAsync(work)).Ok);
        var first = (await orch.PulseAsync(id, pulse, default))!.Job!;
        Assert.Null(first.MemoryContext);
        await orch.ReportAsync(id, new(first.Attempt, 1, [new("started", "Accepted"),
            new("completed", "Ready", "Juniper generated three ZIP archives.")]), default);
        var book = (await orch.ChangeNotebookAsync(request.AgentId, new("save", "", Text: "Keep PRs small.",
            Kind: "preference", Pinned: true)))!;
        var pin = book.Entries[0];
        book = (await orch.ChangeNotebookAsync(request.AgentId, new("save", book.Revision, Text: "Unrelated instruction",
            Kind: "procedural", Project: "OtherProject", Pinned: true)))!;
        var retry = await orch.RetryRunAsync(first.Attempt.RunId);
        Assert.True(retry.Ok, retry.Error);
        var job = (await orch.PulseAsync(id, pulse, default))!.Job!;
        Assert.Empty(job.Tools);
        Assert.Contains("Keep PRs small", job.MemoryContext);
        Assert.Contains("ZIP archives", job.MemoryContext);
        Assert.DoesNotContain("Unrelated", job.MemoryContext);
        Assert.Equal(2, (await store.GetRunAsync(job.Attempt.RunId))!.MemoryUsed!.Length);
        var (info, input) = LocalPcRuntimeAdapter.PairedStartInfo(job, _tempDir, false);
        Assert.Contains("ZIP archives", input);
        Assert.DoesNotContain("-p", info.ArgumentList);
        await orch.ReportAsync(id, new(job.Attempt, 1, [new("failed", "Stopped")]), default);
        Assert.True((await orch.StartTaskAsync(work with { Workspace = "other" })).Ok);
        await orch.ChangeNotebookAsync(request.AgentId, new("forget", book.Revision, pin.Id));
        Assert.Null((await orch.PulseAsync(id, pulse, default))!.Job!.MemoryContext);
    }

    [Fact]
    public async Task Notebook_Backfill_Excludes_Private_Diagnostics_And_Mismatched_Repository_Identities()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var profile = Profile with
        {
            Type = "local_pc", ManagedTools = [], SupportsMemory = true, DiscoverRepositories = true,
            ExecutionProfile = "workspace", Actions = ["git_read"], Dependencies = [new("git", "found")],
            Repositories = [new("api", "github", ["git_read"], new string('B', 64))]
        };
        var (device, request) = await EnrollAsync(orch, profile with { Repositories = [] });
        var id = device.RuntimeId;
        Assert.NotNull(await orch.PulseAsync(id, new(profile, [], false), default));
        Assert.True(await orch.ReviewRepositoryAsync(id, new("api", new string('B', 64), true), default));
        var work = request with { Objective = "Review Juniper", Repositories = ["api"] };
        var queued = await orch.StartTaskAsync(work);
        Assert.True(queued.Ok, queued.Error);
        var stamp = DateTimeOffset.UtcNow.AddDays(-7).ToString("O");
        foreach (var key in new[] { "scratch", "previous", "current" })
        {
            var task = queued.Task! with
            {
                Id = key, LatestRunId = key, Inputs = "PRIVATE input", CreatedAt = stamp,
                Workspace = key == "scratch" ? RunnerProfile.Scratch : "demo",
                Repositories = key == "scratch" ? null : ["api"],
                RepositoryBinding = key switch { "scratch" => null, "previous" => new string('A', 64), _ => new string('B', 64) }
            };
            var artifact = new ArtifactRecord
            {
                RunId = key, Id = "transcript", Name = "session-transcript.md", MimeType = "text/markdown",
                CreatedAt = stamp, Content = "PRIVATE transcript", SizeBytes = 18
            };
            var run = queued.Run! with
            {
                Id = key, TaskId = key, StartedAt = stamp, EndedAt = stamp, State = "completed", Dispatch = null,
                Output = key == "scratch" ? "PRIVATE scratch" : $"{key} checkout",
                Logs = ["PRIVATE log"], Artifacts = [artifact]
            };
            await store.UpsertTaskAsync(task);
            await store.UpsertRunAsync(run);
        }
        var book = (await orch.ChangeNotebookAsync(request.AgentId, new("ask", "", Text: "Juniper last week")))!;
        Assert.Equal(3, book.Threads[0].Turns[0].EvidenceIds.Length);
        Assert.All(book.Entries, m => Assert.DoesNotContain("PRIVATE", m.Text));
        var today = await orch.ChangeNotebookAsync(request.AgentId, new("ask", book.Revision, Text: "Juniper today"));
        Assert.Empty(today!.Threads[0].Turns[0].EvidenceIds);
        var job = (await orch.PulseAsync(id, new(profile, [], true), default))!.Job!;
        Assert.Contains("current checkout", job.MemoryContext);
        Assert.DoesNotContain("previous checkout", job.MemoryContext);
        Assert.DoesNotContain("Local-only", job.MemoryContext);
        Assert.DoesNotContain("PRIVATE", job.MemoryContext);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task Ask_Agent_Uses_A_Separate_Read_Only_Channel_And_Never_Creates_Work(bool proposesAction)
    {
        if (!OperatingSystem.IsWindows()) return;
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var profile = Profile with { Type = "local_pc", ManagedTools = [], SupportsMemory = true };
        var (grant, request) = await EnrollAsync(orch, profile);
        var id = grant.RuntimeId;
        var agent = request.AgentId;
        var saved = await orch.ChangeNotebookAsync(agent, new("save", "", Text: "Juniper uses unit tests.", Kind: "semantic"));
        var asked = (await orch.ChangeNotebookAsync(agent, new("ask", saved!.Revision, Text: "What tests for Juniper?")))!;
        var turn = asked.Threads[0].Turns[0];
        var summarize = new NotebookRequest("synthesize", asked.Revision, turn.Id);
        await Assert.ThrowsAsync<ArgumentException>(() => orch.ChangeNotebookAsync(agent, summarize));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var pulse = new RunnerPulse(profile, [], true);
        await orch.PulseAsync(id, pulse, default);
        var response = orch.ChangeNotebookAsync(agent, summarize, timeout.Token);
        await orch.WaitForWorkAsync(id, timeout.Token);
        var reply = (await orch.PulseAsync(id, pulse, default))!;
        Assert.Null(reply.Job);
        Assert.NotNull(reply.Question);
        Assert.Null((await orch.PulseAsync(id, pulse, default))!.Question);
        Assert.False(orch.AcceptAnswer("other", new(reply.Question.Id, "Wrong runner")));
        Assert.False(orch.AcceptAnswer(id, new("different", "Wrong request")));
        var device = new Registration(new("https://example.invalid/"), profile.Type,
            new() { ["demo"] = _tempDir }, true, 1, 1, grant);
        using var client = new HttpClient(new RunnerTransport(async (req, ct) =>
        {
            Assert.Equal("/answer", req.RequestUri!.AbsolutePath);
            Assert.True(orch.AcceptAnswer(id, (await req.Content!.ReadFromJsonAsync<RunnerAnswer>(ct))!));
            return new(HttpStatusCode.OK);
        })) { BaseAddress = device.Api };
        string? scratch = null;
        var worker = new Worker(device, client, _tempDir, () => profile, (job, path, read, _, prompt, _) =>
        {
            scratch = path;
            Assert.Empty(job.Tools);
            Assert.False(read);
            Assert.NotEqual(_tempDir, path);
            Assert.Contains("Juniper uses unit tests", prompt!.LocalContext);
            Assert.DoesNotContain("-p", LocalPcRuntimeAdapter.PairedStartInfo(job, path, read, prompt).Info.ArgumentList);
            return Task.FromResult(proposesAction
                ? """{"action":"mcp","tool":"boards/update","arguments":{"item":7}}"""
                : """{"action":"answer","report":"Unit tests [1]."}""");
        });
        await worker.AnswerAsync(reply.Question, timeout.Token);
        Assert.NotNull(scratch);
        Assert.False(Directory.Exists(scratch));
        if (proposesAction)
        {
            await Assert.ThrowsAsync<ArgumentException>(() => response);
            var recorded = (await orch.GetNotebookAsync(agent))!.Threads[0].Turns[0];
            Assert.Null(recorded.Answer);
            Assert.Single(recorded.EvidenceIds);
        }
        else Assert.Equal("Unit tests [1].", (await response)!.Threads[0].Turns[0].Answer);
        Assert.False(orch.AcceptAnswer(id, new(reply.Question.Id, "Replay")));
        Assert.Empty(await store.GetRunsAsync());
        Assert.Empty(await store.GetTasksAsync());
    }

    [Fact]
    public async Task Hosted_Migration_Preserves_Ids_And_Only_Changes_Simulator_Bindings()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var simulator = await orch.RegisterLocalRunnerAsync(new() { Name = "Sandbox" });
        var agent = await orch.CreateAgentAsync(new()
        {
            Name = "Demo", Role = "Test", Instructions = "Report", AllowedTools = [],
            RuntimeType = simulator.Type, DefaultRuntimeId = simulator.Id
        });
        var original = agent.Versions[0] with { RuntimeType = "local_pc" };
        await store.UpsertAgentAsync(agent with
        {
            RuntimeType = "local_pc",
            Versions = [original, original with { Version = 0, DefaultRuntimeId = "rt-pc" }]
        });
        await store.UpsertRuntimeAsync(simulator with { Type = "local_pc" });
        await store.UpsertRuntimeAsync(simulator with { Id = "rt-pc", Type = "local_pc" });
        var history = SeedDataFactory.CreateDefaultSeed().Runs.First(r => r.Artifacts.Count != 0);
        await store.UpsertRunAsync(history with { RuntimeId = simulator.Id, AgentId = agent.Id });
        await orch.InitializeAndSeedAsync();
        await orch.InitializeAndSeedAsync();
        Assert.Equal("hosted_simulator", (await store.GetRuntimeAsync(simulator.Id))!.Type);
        Assert.Equal("local_pc", (await store.GetRuntimeAsync("rt-pc"))!.Type);
        var updated = await store.GetAgentAsync(agent.Id);
        Assert.Equal("hosted_simulator", updated!.RuntimeType);
        Assert.Equal(["hosted_simulator", "local_pc"], updated.Versions.Select(v => v.RuntimeType));
        var run = await store.GetRunAsync(history.Id);
        Assert.Equal("hosted_simulator", run!.RuntimeType);
        Assert.Equal(history.Artifacts[0].Content, run.Artifacts[0].Content);
    }

    [Fact]
    public async Task Hosted_One_Time_Pairing_Requires_Owner_Approval_And_Honors_Revocation()
    {
        var clock = new Clock();
        var (orch, _) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        var invitation = await orch.InviteDeviceAsync(new("Box", "devbox"), default);
        Assert.Null(await orch.PairDeviceAsync(invitation.Code, Profile with { Type = "local_pc" }, default));
        Assert.Null(await orch.PairDeviceAsync(invitation.Code, Profile with { Workspaces = [@"C:\private"] }, default));
        Assert.Null(await orch.PairDeviceAsync(invitation.Code, Profile with { ShareReports = false }, default));
        var grant = await orch.PairDeviceAsync(invitation.Code, Profile, default);
        Assert.NotNull(grant);
        Assert.Null(await orch.PairDeviceAsync(invitation.Code, Profile, default));
        var json = System.Text.Json.JsonSerializer.Serialize(await orch.GetSnapshotAsync());
        Assert.DoesNotContain(invitation.Code, json);
        Assert.DoesNotContain(grant.Token, json);
        var id = grant.RuntimeId;
        Assert.False(await orch.AuthenticateDeviceAsync(id, grant.Token, default));
        Assert.Null(await orch.ManageDeviceAsync(id, "approve", "mismatch", default));
        await orch.ManageDeviceAsync(id, "approve", grant.Fingerprint, default);
        Assert.True(await orch.AuthenticateDeviceAsync(id, grant.Token, default));
        Assert.False(await orch.AuthenticateDeviceAsync(id, grant.Fingerprint, default));
        await orch.ManageDeviceAsync(id, "disable", null, default);
        Assert.False(await orch.AuthenticateDeviceAsync(id, grant.Token, default));
        await orch.ManageDeviceAsync(id, "enable", null, default);
        Assert.True(await orch.AuthenticateDeviceAsync(id, grant.Token, default));
        await orch.ManageDeviceAsync(id, "revoke", null, default);
        Assert.False(await orch.AuthenticateDeviceAsync(id, grant.Token, default));
        Assert.Null(await orch.ManageDeviceAsync(id, "enable", null, default));
        var expiring = await orch.InviteDeviceAsync(new("Another box", "devbox"), default);
        clock.Now = expiring.ExpiresAt;
        Assert.Null(await orch.PairDeviceAsync(expiring.Code, Profile, default));
    }

    [Fact]
    public async Task Hosted_Runner_Removal_Requires_Expiry_Or_Revocation_And_Survives_Restart()
    {
        var clock = new Clock();
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        await using var app = BuildWorkspaceApi(orch, store);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/api/runtimes/") };
        var invite = await orch.InviteDeviceAsync(new("Laptop", "local_pc"), default);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync(invite.RuntimeId)).StatusCode);
        var box = await orch.InviteDeviceAsync(new("Box", "devbox"), default);
        var grant = (await orch.PairDeviceAsync(box.Code, Profile, default))!;
        var id = grant.RuntimeId;
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync(id)).StatusCode);
        await orch.ManageDeviceAsync(id, "approve", grant.Fingerprint, default);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync(id)).StatusCode);
        await orch.ManageDeviceAsync(id, "disable", null, default);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync(id)).StatusCode);
        await orch.ManageDeviceAsync(id, "revoke", null, default);
        clock.Now = invite.ExpiresAt;
        await orch.ReconcileDevicesAsync(default);
        Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync(invite.RuntimeId)).StatusCode);
        Assert.Equal("revoked", (await store.GetRuntimeAsync(id))!.Device!.Status);
        Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync(id)).StatusCode);
        var (restarted, _) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        var snapshot = await restarted.GetSnapshotAsync();
        Assert.DoesNotContain(snapshot.Runtimes, r => r.Id == id || r.Id == invite.RuntimeId);
        Assert.Contains(snapshot.AuditEvents, e => e.TargetId == id && e.Action == "runtime.unregistered");
        Assert.False(await restarted.AuthenticateDeviceAsync(id, grant.Token, default));
    }

    [Fact]
    public async Task Revoked_Runner_Removal_Protects_Agents_And_Schedules_But_Keeps_Run_History()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var (grant, task) = await EnrollAsync(orch, Profile);
        var id = grant.RuntimeId;
        var schedule = await orch.CreateScheduleAsync(new()
        {
            Name = "Daily review", AgentId = task.AgentId, RuntimeId = id, Workspace = task.Workspace,
            Objective = task.Objective, Frequency = "daily", RunAt = "09:00"
        });
        var run = (await orch.StartTaskAsync(task)).Run!;
        await orch.ManageDeviceAsync(id, "revoke", null, default);
        Assert.Contains("Analyst", (await orch.UnregisterRuntimeAsync(id)).Error);
        await orch.SetAgentLifecycleAsync(task.AgentId, "archived");
        Assert.Contains(schedule.Name, (await orch.UnregisterRuntimeAsync(id)).Error);
        await orch.DeleteScheduleAsync(schedule.Id);
        Assert.True((await orch.UnregisterRuntimeAsync(id)).Ok);
        Assert.Null(await store.GetRuntimeAsync(id));
        Assert.Equal(id, (await store.GetRunAsync(run.Id))!.RuntimeId);
        Assert.NotNull(await store.GetTaskAsync(run.TaskId));
    }

    [Fact]
    public async Task Hosted_Legacy_Runner_Upgrades_Report_Sharing_Without_Changing_Grants_Or_Pairing()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var (grant, request) = await EnrollAsync(orch, Profile);
        var id = grant.RuntimeId;
        var rt = (await store.GetRuntimeAsync(id))!;
        var legacy = Profile with { ShareReports = false };
        await store.UpsertRuntimeAsync(rt with { Device = rt.Device! with { Profile = legacy } });

        Assert.False((await orch.StartTaskAsync(request)).Ok);
        Assert.Null(await orch.PulseAsync(id, new(legacy, [], true), default));
        Assert.Null(await orch.PulseAsync(id, new(Profile with { AllowWrite = true }, [], true), default));
        Assert.NotNull(await orch.PulseAsync(id, new(Profile, [], false), default));
        Assert.True((await store.GetRuntimeAsync(id))!.Device!.Profile!.ShareReports);
        Assert.True(await orch.AuthenticateDeviceAsync(id, grant.Token, default));
        Assert.True((await orch.StartTaskAsync(request)).Ok);
        Assert.Null(await orch.PulseAsync(id, new(legacy, [], true), default));
        Assert.NotNull((await orch.PulseAsync(id, new(Profile, [], true), default))!.Job);
    }

    [Fact]
    public async Task Hosted_Offline_Queue_Claims_Once_And_Uses_Frozen_Version_Through_Restart()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var (box, request) = await EnrollAsync(orch, Profile);
        var (pc, _) = await EnrollAsync(orch, Profile with { Type = "local_pc" });
        Assert.False((await orch.StartTaskAsync(request with { RuntimeId = pc.RuntimeId })).Ok);
        Assert.False((await orch.StartTaskAsync(request with { Workspace = "../demo" })).Ok);
        var queued = await orch.StartTaskAsync(request);
        Assert.True(queued.Ok, queued.Error);
        Assert.False((await orch.StartTaskAsync(request)).Ok);
        Assert.Equal("waiting", (await store.GetAgentAsync(request.AgentId))!.ExecutionState);
        var edit = new UpdateAgentRequest
        {
            Name = "Renamed", Instructions = "Second", Role = "Analyst", AllowedTools = [], DefaultRuntimeId = box.RuntimeId
        };
        await Assert.ThrowsAsync<ArgumentException>(() => orch.UpdateAgentAsync(request.AgentId, edit with { AllowedTools = ["shell_exec"] }));
        await orch.UpdateAgentAsync(request.AgentId, edit);
        var (restarted, _) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var pulse = new RunnerPulse(Profile, [], true);
        var replies = await Task.WhenAll(orch.PulseAsync(box.RuntimeId, pulse, default),
            restarted.PulseAsync(box.RuntimeId, pulse, default));
        var job = Assert.Single(replies.Select(r => r?.Job).OfType<RunnerJob>());
        Assert.Equal("First", job.Instructions);
        Assert.Equal("demo", job.Workspace);
        var start = new RunnerBatch(job.Attempt, 1, [new("started", "Accepted")]);
        Assert.Null(await orch.ReportAsync(pc.RuntimeId, start, default));
        Assert.Null(await orch.ReportAsync(box.RuntimeId, start with { FirstSequence = 2 }, default));
        Assert.Null(await orch.ReportAsync(box.RuntimeId, start with { Attempt = job.Attempt with { AttemptId = "other" } }, default));
        Assert.Equal(1, (await orch.ReportAsync(box.RuntimeId, start, default))!.Sequence);
        Assert.Equal(1, (await orch.ReportAsync(box.RuntimeId, start, default))!.Sequence);
        Assert.Contains(job.Attempt, (await restarted.PulseAsync(box.RuntimeId, new(Profile, [job.Attempt], false), default))!.Renewed);
        foreach (var invalid in new[] { new RunnerNote("completed", "Missing"), new("completed", "Empty", " \n"),
            new("completed", "Oversized", new string('x', RunnerNote.MaxReportBytes + 1)), new("message", "Not final", "Early"),
            new("failed", "Empty", " \n"), new("failed", "Oversized", new string('x', RunnerNote.MaxReportBytes + 1)),
            new("interrupted", "Interrupted", "Not a final report") })
            Assert.Null(await restarted.ReportAsync(box.RuntimeId, new(job.Attempt, 2, [invalid]), default));
        var end = new RunnerBatch(job.Attempt, 2, [new("message", "Preparing"), new("completed", "Done", "Demo report")]);
        Assert.Equal(3, (await restarted.ReportAsync(box.RuntimeId, end, default))!.Sequence);
        Assert.Equal(3, (await restarted.ReportAsync(box.RuntimeId, end, default))!.Sequence);
        var run = await store.GetRunAsync(job.Attempt.RunId);
        Assert.Equal("completed", run!.State);
        Assert.Single(run.Events, e => e.Type == "started");
        var artifact = Assert.Single(run.Artifacts);
        var (_, bytes) = await orch.DownloadArtifactAsync(run.Id, artifact.Id);
        Assert.Equal("Demo report", System.Text.Encoding.UTF8.GetString(bytes!));
        Assert.Equal("idle", (await store.GetAgentAsync(request.AgentId))!.ExecutionState);
    }

    [Fact]
    public async Task Hosted_Schedules_Queue_Expiry_And_Cancellation_Are_Durable()
    {
        var clock = new Clock();
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        var (box, request) = await EnrollAsync(orch, Profile);
        var schedule = await orch.CreateScheduleAsync(new()
        {
            Name = "Routine", Objective = "Sample", AgentId = request.AgentId, RuntimeId = box.RuntimeId,
            Frequency = "once", RunAt = clock.Now.ToString("O"), Workspace = "demo"
        });
        var queued = await orch.TriggerScheduleNowAsync(schedule.Id);
        Assert.True(queued.Ok, queued.Error);
        Assert.False((await store.GetScheduleAsync(schedule.Id))!.Enabled);
        Assert.Equal("demo", queued.Task!.Workspace);
        Assert.True((await orch.CancelRunAsync(queued.Run!.Id)).Ok);
        Assert.Equal("cancelled", (await store.GetRunAsync(queued.Run.Id))!.State);
        Assert.False((await orch.TriggerScheduleNowAsync(schedule.Id, default, schedule)).Ok);
        var retry = await orch.RetryRunAsync(queued.Run.Id);
        Assert.True(retry.Ok, retry.Error);
        var pulse = new RunnerPulse(Profile, [], true);
        var attempt = (await orch.PulseAsync(box.RuntimeId, pulse, default))!.Job!.Attempt;
        Assert.True((await orch.CancelRunAsync(attempt.RunId)).Ok);
        var cancelling = (await store.GetRunAsync(attempt.RunId))!;
        Assert.Equal("cancelling", cancelling.State);
        Assert.True(await orch.MarkStandupReadAsync(cancelling.Id, "activity", $"cancelling:{cancelling.Events[^1].Id}"));
        Assert.Contains(attempt, (await orch.PulseAsync(box.RuntimeId, new(Profile, [attempt], false), default))!.Cancel);
        await orch.ReportAsync(box.RuntimeId, new(attempt, 1, [new("cancelled", "Stopped")]), default);
        var cancelled = (await store.GetRunAsync(attempt.RunId))!;
        Assert.Equal("cancelled", cancelled.State);
        Assert.False(cancelled.StandupResultRead);
        var stale = await orch.StartTaskAsync(request);
        var claim = (await orch.PulseAsync(box.RuntimeId, pulse, default))!.Job!;
        clock.Now = clock.Now.AddSeconds(55);
        await orch.ReconcileDevicesAsync(default);
        Assert.Equal("Reconnecting", (await store.GetRuntimeAsync(box.RuntimeId))!.AvailabilityLabel);
        clock.Now = clock.Now.AddSeconds(36);
        Assert.Null(await orch.ReportAsync(box.RuntimeId, new(claim.Attempt, 1, [new("started", "Late")]), default));
        await orch.ReconcileDevicesAsync(default);
        Assert.Equal("offline", (await store.GetRuntimeAsync(box.RuntimeId))!.Connectivity);
        Assert.Equal("interrupted", (await store.GetRunAsync(stale.Run!.Id))!.State);
        Assert.Null((await orch.PulseAsync(box.RuntimeId, pulse, default))!.Job);
        var expires = await orch.StartTaskAsync(request);
        clock.Now = clock.Now.AddHours(25);
        await orch.ReconcileDevicesAsync(default);
        Assert.Equal("failed", (await store.GetRunAsync(expires.Run!.Id))!.State);
        Assert.Empty(await store.GetOpenDispatchesAsync(default));
    }

    [Fact]
    public async Task Discovered_Checkouts_Require_Owner_Trust_And_Work_Cannot_Follow_A_Replaced_Clone()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var actions = RunnerActions.WorkspaceActions(true, true, true);
        var profile = Profile with
        {
            AllowWrite = true, DiscoverRepositories = true, ExecutionProfile = "workspace", Repositories = [],
            Actions = actions, Dependencies = RunnerActions.WorkspaceTools(actions).Select(t => new RunnerDependency(t, "found")).ToArray()
        };
        var (box, request) = await EnrollAsync(orch, profile);
        var id = box.RuntimeId;
        var api = new RunnerRepository("api", "github", actions, new string('A', 64), "main");
        var web = new RunnerRepository("web", "azure_devops", actions, new string('B', 64), "master");
        var inventory = profile with { Repositories = [api] };
        var selected = request with { Repositories = ["api"] };
        Assert.False((await orch.StartTaskAsync(request)).Ok);
        Assert.Null(await orch.PulseAsync(id, new(inventory with { DiscoverRepositories = false }, [], true), default));
        Assert.Null(await orch.PulseAsync(id, new(inventory with { Repositories = [api with { Actions = ["deploy"] }] }, [], true), default));
        Assert.NotNull(await orch.PulseAsync(id, new(inventory, [], true), default));
        Assert.False((await orch.StartTaskAsync(selected)).Ok);
        Assert.False(await orch.ReviewRepositoryAsync(id, new("api", web.Identity!, true), default));
        Assert.True(await orch.ReviewRepositoryAsync(id, new("api", api.Identity!, true), default));
        Assert.NotNull(await orch.PulseAsync(id, new(profile with { Ready = false }, [], false), default));
        var paused = (await store.GetRuntimeAsync(id))!.Device!;
        Assert.False(paused.Profile!.Ready);
        Assert.True(paused.AllowsRepositories(["api"]));
        inventory = profile with { Repositories = [api, web] };
        Assert.NotNull(await orch.PulseAsync(id, new(inventory, [], false), default));
        Assert.False((await orch.StartTaskAsync(selected with { Repositories = ["api", "web"] })).Ok);
        var schedule = await orch.CreateScheduleAsync(new()
        {
            Name = "Review", AgentId = request.AgentId, RuntimeId = id, Workspace = "demo", Objective = "Check",
            Frequency = "once", RunAt = DateTimeOffset.UtcNow.ToString("O"), Repositories = ["api"]
        });
        var queued = await orch.StartTaskAsync(selected);
        Assert.True(queued.Ok, queued.Error);
        var replacement = api with { Identity = new string('C', 64) };
        inventory = profile with { Repositories = [replacement, web] };
        Assert.Null((await orch.PulseAsync(id, new(inventory, [], true), default))!.Job);
        Assert.Equal("failed", (await store.GetRunAsync(queued.Run!.Id))!.State);
        Assert.False((await orch.StartTaskAsync(selected)).Ok);
        Assert.True(await orch.ReviewRepositoryAsync(id, new("api", replacement.Identity!, true), default));
        Assert.False((await orch.TriggerScheduleNowAsync(schedule.Id)).Ok);
        await Assert.ThrowsAsync<ArgumentException>(() => orch.UpdateScheduleAsync(schedule.Id, new()
        {
            Name = "Renamed", AgentId = request.AgentId, RuntimeId = id, Workspace = "demo", Objective = "Check",
            Frequency = "weekly", DayOfWeek = 1, RunAt = "09:00", Repositories = ["api"]
        }));
        Assert.False((await orch.RetryRunAsync(queued.Run.Id)).Ok);
        Assert.True(await orch.ReviewRepositoryAsync(id, new("api", replacement.Identity!, false), default));
        Assert.False((await orch.StartTaskAsync(selected)).Ok);
        Assert.True(await orch.ReviewRepositoryAsync(id, new("web", web.Identity!, true), default));
        Assert.True((await orch.StartTaskAsync(selected with { Repositories = ["web"] })).Ok);
        var job = (await orch.PulseAsync(id, new(inventory, [], true), default))!.Job;
        Assert.Equal(web.Identity, job!.RepositoryBinding);
        Assert.False(await orch.ReviewRepositoryAsync(id, new("web", web.Identity!, false), default));
        Assert.Null(await orch.PulseAsync(id, new(profile, [job.Attempt], false), default));
        var restarting = await orch.PulseAsync(id, new(profile, [], true), default);
        Assert.NotNull(restarting);
        Assert.Empty(restarting.Renewed);
        Assert.Null(restarting.Job);
        Assert.True((await store.GetRuntimeAsync(id))!.Device!.AllowsRepositories(["web"]));
    }

    [Fact]
    public async Task Scratch_Dispatch_Enforces_Managed_Grants_Approval_And_Local_Reporting_On_Discovery_Runners()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var legacy = Profile with
        {
            Type = "local_pc", DiscoverRepositories = true, ExecutionProfile = "workspace", Repositories = [],
            Actions = ["git_read"], Dependencies = [new("git", "found")]
        };
        var (device, request) = await EnrollAsync(orch, legacy);
        var id = device.RuntimeId;
        var scratch = request with { Workspace = RunnerProfile.Scratch };
        Assert.False((await orch.StartTaskAsync(scratch)).Ok);
        var read = "mcp:boards:lookup:read:" + new string('A', 64);
        var write = "mcp:boards:update:approve:" + new string('B', 64);
        var skill = "skill:coordinator:" + new string('C', 64);
        var profile = legacy with { ManagedTools = [read, write, skill] };
        Assert.Null(await orch.PulseAsync(id, new(profile with { ManagedTools = ["fs_read"] }, [], false), default));
        Assert.NotNull(await orch.PulseAsync(id, new(profile, [], false), default));
        Assert.Null(await orch.PulseAsync(id, new(legacy, [], false), default));
        Task Configure(params string[] tools) => orch.UpdateAgentAsync(request.AgentId, new()
        {
            Name = "Alex", Role = "PM", Instructions = "Review", DefaultRuntimeId = id, AllowedTools = [.. tools]
        });
        await Assert.ThrowsAsync<ArgumentException>(() => Configure("mcp:unavailable"));
        await Configure(read, "fs_read");
        Assert.False((await orch.StartTaskAsync(scratch)).Ok);
        await Configure(read, skill, write);
        Assert.False((await orch.StartTaskAsync(request)).Ok);
        Assert.False((await orch.StartTaskAsync(scratch with { Repositories = ["api"] })).Ok);
        var schedule = await orch.CreateScheduleAsync(new()
        {
            Name = "Review", AgentId = request.AgentId, RuntimeId = id, Objective = "Review",
            Workspace = RunnerProfile.Scratch, Frequency = "weekly", DayOfWeek = 1, RunAt = "09:00"
        });
        var started = await orch.TriggerScheduleNowAsync(schedule.Id);
        Assert.True(started.Ok, started.Error);
        var job = (await orch.PulseAsync(id, new(profile, [], true), default))!.Job!;
        Assert.Equal(RunnerProfile.Scratch, job.Workspace);
        Assert.Null(job.Repositories);
        Assert.Equal([read, skill, write], job.Tools);
        var attempt = job.Attempt;
        await orch.ReportAsync(id, new(attempt, 1, [new("started", "Ready")]), default);
        var action = new ActionRequest(attempt, 1, write, "Call boards/update. Verify arguments on the runner.", new string('F', 64));
        Assert.Null(await orch.RequestApprovalAsync(id, action with { Tool = read }, default));
        Assert.Null(await orch.RequestApprovalAsync(id, action with { Repository = "api" }, default));
        Assert.Null((await orch.RequestApprovalAsync(id, action, default))!.Approved);
        Assert.True(await orch.DecideApprovalAsync(attempt.RunId, new(action, true), default));
        Assert.Null(await orch.RequestApprovalAsync(id, action with { Digest = new string('D', 64) }, default));
        Assert.True((await orch.RequestApprovalAsync(id, action, default))!.Approved);
        Assert.Null(await orch.RequestApprovalAsync(id, action, default));
        Assert.Null(await orch.ReportAsync(id, new(attempt, 2, [new("completed", "Not allowed", "private")]), default));
        Assert.NotNull(await orch.ReportAsync(id, new(attempt, 2, [new("completed", "Local only")]), default));
        Assert.Empty((await store.GetRunAsync(attempt.RunId))!.Artifacts);
        var retry = await orch.RetryRunAsync(attempt.RunId);
        Assert.True(retry.Ok, retry.Error);
        var changed = profile with { ManagedTools = [read, skill, "mcp:boards:update:approve:" + new string('D', 64)] };
        Assert.Null((await orch.PulseAsync(id, new(changed, [], true), default))!.Job);
        Assert.Equal("failed", (await store.GetRunAsync(retry.Run!.Id))!.State);
        Assert.False((await orch.TriggerScheduleNowAsync(schedule.Id)).Ok);
    }

    [Fact]
    public async Task Queued_Scratch_Work_Cannot_Inherit_A_New_Write_Grant_But_A_Retry_Can_Request_It()
    {
        var (orch, _) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var write = "mcp:boards:update:approve:" + new string('B', 64);
        var profile = Profile with { Type = "local_pc", ManagedTools = [write] };
        var (device, request) = await EnrollAsync(orch, profile);
        var id = device.RuntimeId;
        var queued = await orch.StartTaskAsync(request with { Workspace = RunnerProfile.Scratch });
        Assert.True(queued.Ok, queued.Error);
        await orch.UpdateAgentAsync(request.AgentId, new()
        {
            Name = "Analyst", Role = "Analyst", Instructions = "Review", DefaultRuntimeId = id, AllowedTools = [write]
        });

        var (restarted, _) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var pulse = new RunnerPulse(profile, [], true);
        var first = (await restarted.PulseAsync(id, pulse, default))!.Job!;
        Assert.Empty(first.Tools);
        Assert.NotNull(await restarted.ReportAsync(id, new(first.Attempt, 1, [new("started", "Ready")]), default));
        var action = new ActionRequest(first.Attempt, 1, write, "Call boards/update", new string('F', 64));
        Assert.Null(await restarted.RequestApprovalAsync(id, action, default));
        Assert.NotNull(await restarted.ReportAsync(id, new(first.Attempt, 2, [new("failed", "Missing grant")]), default));

        var retry = await restarted.RetryRunAsync(first.Attempt.RunId);
        Assert.True(retry.Ok, retry.Error);
        var next = (await restarted.PulseAsync(id, pulse, default))!.Job!;
        Assert.Equal(RunnerProfile.Scratch, next.Workspace);
        Assert.Equal([write], next.Tools);
        Assert.NotNull(await restarted.ReportAsync(id, new(next.Attempt, 1, [new("started", "Ready")]), default));
        var pending = await restarted.RequestApprovalAsync(id, action with { Attempt = next.Attempt }, default);
        Assert.NotNull(pending);
        Assert.Null(pending.Approved);
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("interrupted")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task Scratch_Worker_Isolates_Progress_Output_And_Cleanup_From_Engineering(string outcome)
    {
        if (!OperatingSystem.IsWindows()) return;
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var profile = Profile with { Type = "local_pc", ManagedTools = [], DiscoverRepositories = true,
            ExecutionProfile = "workspace", Repositories = [], Actions = ["git_read"], Dependencies = [new("git", "found")] };
        var (grant, request) = await EnrollAsync(orch, profile);
        var queued = await orch.StartTaskAsync(request with { Workspace = RunnerProfile.Scratch });
        Assert.True(queued.Ok, queued.Error);
        var job = (await orch.PulseAsync(grant.RuntimeId, new(profile, [], true), default))!.Job!;
        var workspace = Directory.CreateDirectory(Path.Combine(_tempDir, "source")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(_tempDir, "runner")).FullName;
        var device = new Registration(new("https://example.invalid/"), profile.Type, new() { ["demo"] = workspace },
            true, 1, 1, grant, Discovery: new WorkspaceDiscovery(false, false));
        using var client = new HttpClient(new RunnerTransport(async (req, ct) =>
        {
            Assert.DoesNotContain("PRIVATE", await req.Content!.ReadAsStringAsync(ct));
            var batch = (await req.Content.ReadFromJsonAsync<RunnerBatch>(ct))!;
            var ack = await orch.ReportAsync(grant.RuntimeId, batch, ct);
            Assert.NotNull(ack);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(ack) };
        })) { BaseAddress = device.Api };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var active = new Worker.Active(stop.Token) { Attempt = job.Attempt };
        string? temp = null;
        var worker = new Worker(device, client, data, () => profile, async (cli, path, read, notify, _, ct) =>
        {
            Assert.False(read);
            Assert.Empty(cli.Tools);
            Assert.False(path.StartsWith(workspace, StringComparison.OrdinalIgnoreCase));
            Assert.Empty(Directory.GetFileSystemEntries(path));
            temp = path;
            File.WriteAllText(Path.Combine(path, "temporary.txt"), "PRIVATE");
            notify(new("message", "PRIVATE"));
            notify(new("tool_called", "PRIVATE arguments"));
            if (outcome == "failed") throw new ActionDeniedException("PRIVATE diagnostic");
            if (outcome == "cancelled")
            {
                await orch.CancelRunAsync(job.Attempt.RunId, ct);
                active.Cancel.Cancel();
            }
            if (outcome == "interrupted") active.Lease.Cancel();
            ct.ThrowIfCancellationRequested();
            return "PRIVATE report";
        });
        await worker.ExecuteAsync(active, job, profile);
        Assert.NotNull(temp);
        Assert.False(Directory.Exists(temp));
        var run = (await store.GetRunAsync(job.Attempt.RunId))!;
        Assert.Equal(outcome, run.State);
        Assert.Empty(run.Artifacts);
        Assert.Empty(Directory.EnumerateFiles(data, "*.pending"));
        var local = Path.Combine(data, "ScratchReports", $"{run.Id}.md");
        if (outcome is "cancelled" or "interrupted")
        {
            Assert.False(File.Exists(local));
            return;
        }
        Assert.Contains(outcome == "failed" ? "PRIVATE diagnostic" : "PRIVATE report", File.ReadAllText(local));
        var engineering = Path.Combine(data, $"{Guid.NewGuid():D}.md");
        File.WriteAllText(engineering, "keep");
        worker.PruneScratchReports(DateTime.UtcNow.AddDays(29));
        Assert.True(File.Exists(local));
        worker.PruneScratchReports(DateTime.UtcNow.AddDays(31));
        Assert.False(File.Exists(local));
        Assert.True(File.Exists(engineering));
    }

    [Fact]
    public async Task Hosted_Group_Selection_Survives_Schedule_And_Retry_And_Scopes_Each_Approval()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var profile = Profile with
        {
            AllowWrite = true, ExecutionProfile = "group", Actions = ["git_read", "script:check"],
            Dependencies = [new("dotnet", "found"), new("git", "found")],
            Repositories = [new("api", "azure_devops", ["git_read", "script:check"]),
                new("web", "github", ["git_read"]), new("other", "github", ["git_read", "script:check"])]
        };
        var (box, request) = await EnrollAsync(orch, profile);
        var id = box.RuntimeId;
        await orch.UpdateAgentAsync(request.AgentId, new()
        {
            Role = "Engineer", Name = "Dev", Instructions = "Check", DefaultRuntimeId = id,
            AllowedTools = ["fs_read", "script:check"]
        });
        Assert.False((await orch.StartTaskAsync(request)).Ok);
        Assert.False((await orch.StartTaskAsync(request with { Repositories = ["api", "api"] })).Ok);
        Assert.False((await orch.StartTaskAsync(request with { Repositories = ["unknown"] })).Ok);
        var changed = profile with { Repositories = [profile.Repositories[0] with { Provider = "github" }, .. profile.Repositories[1..]] };
        Assert.Null(await orch.PulseAsync(id, new(changed, [], true), default));
        var input = new CreateScheduleRequest
        {
            Name = "Review", Objective = "Check", AgentId = request.AgentId, RuntimeId = id, Workspace = "demo",
            Frequency = "once", RunAt = DateTimeOffset.UtcNow.ToString("O")
        };
        await Assert.ThrowsAsync<ArgumentException>(() => orch.CreateScheduleAsync(input));
        var schedule = await orch.CreateScheduleAsync(input with { Repositories = ["web", "api"] });
        Assert.False((await orch.TriggerScheduleNowAsync(schedule.Id, default, schedule with { Repositories = ["other"] })).Ok);
        var queued = await orch.TriggerScheduleNowAsync(schedule.Id, default, schedule);
        Assert.True(queued.Ok, queued.Error);
        Assert.Equal(schedule.Repositories, (await store.GetTaskAsync(queued.Task!.Id))!.Repositories);
        Assert.True((await orch.CancelRunAsync(queued.Run!.Id)).Ok);
        Assert.True((await orch.RetryRunAsync(queued.Run.Id)).Ok);
        var job = (await orch.PulseAsync(id, new(profile, [], true), default))!.Job!;
        Assert.NotNull(job.Repositories);
        Assert.Equal(["web", "api"], job.Repositories);
        Assert.NotNull(await orch.ReportAsync(id, new(job.Attempt, 1, [new("started", "Ready")]), default));
        var action = new ActionRequest(job.Attempt, 1, "script:check", "Check", new string('A', 64), "api");
        foreach (var alias in new string?[] { null, "web", "other" })
            Assert.Null(await orch.RequestApprovalAsync(id, action with { Repository = alias }, default));
        Assert.Null((await orch.RequestApprovalAsync(id, action, default))!.Approved);
        Assert.False(await orch.DecideApprovalAsync(job.Attempt.RunId, new(action with { Repository = "web" }, true), default));
        Assert.True(await orch.DecideApprovalAsync(job.Attempt.RunId, new(action, true), default));
        Assert.True((await orch.RequestApprovalAsync(id, action, default))!.Approved);
    }

    [Fact]
    public async Task Hosted_Removing_A_Workspace_Or_Revoking_A_Runner_Stops_Dispatch()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var profile = Profile with { Type = "local_pc" };
        var (pc, request) = await EnrollAsync(orch, profile);
        var queued = await orch.StartTaskAsync(request);
        var pulse = new RunnerPulse(profile with { Workspaces = ["other"] }, [], true);
        Assert.Null((await orch.PulseAsync(pc.RuntimeId, pulse, default))!.Job);
        Assert.Equal("failed", (await store.GetRunAsync(queued.Run!.Id))!.State);
        Assert.False((await orch.StartTaskAsync(request)).Ok);
        Assert.True((await orch.StartTaskAsync(request with { Workspace = "other" })).Ok);
        var attempt = (await orch.PulseAsync(pc.RuntimeId, pulse, default))!.Job!.Attempt;
        Assert.NotNull(await orch.ReportAsync(pc.RuntimeId, new(attempt, 1, [new("started", "Accepted")]), default));
        Assert.Null(await orch.ReportAsync(pc.RuntimeId, new(attempt, 2, [new("completed", "Done")]), default));
        await orch.ManageDeviceAsync(pc.RuntimeId, "revoke", null, default);
        Assert.Null(await orch.ReportAsync(pc.RuntimeId, new(attempt, 2, [new("completed", "Done", "Report")]), default));
        var run = await store.GetRunAsync(attempt.RunId);
        Assert.Equal("interrupted", run!.State);
        Assert.Empty(run.Artifacts);
    }

    [Fact]
    public async Task DevBox_Tracks_Registered_Native_Tools_And_Waits_For_Readiness_Before_Claiming()
    {
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var profile = Profile with
        {
            ExecutionProfile = "dev", Actions = ["run_tests", "deploy"], Ready = false,
            Dependencies = [new("dotnet", "missing"), new("git", "found"), new("gh", "found")]
        };
        var invite = await orch.InviteDeviceAsync(new("Invalid", profile.Type), default);
        Assert.Null(await orch.PairDeviceAsync(invite.Code, profile with { Dependencies = null }, default));
        Assert.Null(await orch.PairDeviceAsync(invite.Code, profile with
        {
            Dependencies = [new("unknown", "found"), new("git", "found"), new("gh", "found")]
        }, default));
        var (box, request) = await EnrollAsync(orch, profile);
        Assert.True((await orch.StartTaskAsync(request)).Ok);
        var id = box.RuntimeId;
        Assert.Null(await orch.PulseAsync(id, new(profile with { Ready = true }, [], true), default));
        Assert.Null(await orch.PulseAsync(id, new(profile with { Dependencies = [new("dotnet", "found")] }, [], true), default));
        Assert.Null(await orch.PulseAsync(id, new(profile with
        {
            Dependencies = [new("npm", "found"), new("git", "found"), new("gh", "found")]
        }, [], true), default));
        Assert.Null((await orch.PulseAsync(id, new(profile, [], true), default))!.Job);
        var degraded = await store.GetRuntimeAsync(id);
        Assert.Equal("Degraded", degraded!.AvailabilityLabel);
        Assert.Equal(profile.Dependencies, degraded.Device!.Profile!.Dependencies);
        var restored = profile with { Ready = true, Dependencies = [new("dotnet", "found"), new("git", "found"), new("gh", "found")] };
        Assert.NotNull((await orch.PulseAsync(id, new(restored, [], true), default))!.Job);
        Assert.Equal("online", (await store.GetRuntimeAsync(id))!.Connectivity);
    }

    [Fact]
    public async Task Hosted_Approval_Is_Bound_To_Live_Attempt_Grant_And_Exact_Inputs()
    {
        var clock = new Clock();
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        var profile = Profile with
        {
            AllowWrite = true, ExecutionProfile = "dev", Actions = ["run_tests", "script:check", "deploy"],
            Dependencies = [new("dotnet", "found"), new("pwsh", "found"), new("git", "found"), new("gh", "found")]
        };
        var (box, request) = await EnrollAsync(orch, profile);
        var id = box.RuntimeId;
        Assert.Null(await orch.PulseAsync(id, new(profile with { Actions = ["git_push"] }, [], false), default));
        Assert.Null(await orch.PulseAsync(id, new(profile with { Workspaces = ["other"] }, [], false), default));
        var edit = new UpdateAgentRequest { Role = "Dev", Name = "Dev", Instructions = "Check", DefaultRuntimeId = id,
            AllowedTools = ["fs_read", "fs_write", "run_tests", "script:check"] };
        await Assert.ThrowsAsync<ArgumentException>(() => orch.UpdateAgentAsync(request.AgentId, edit with { AllowedTools = ["fs_write"] }));
        await Assert.ThrowsAsync<ArgumentException>(() => orch.UpdateAgentAsync(request.AgentId, edit with { AllowedTools = ["fs_read", "git_push"] }));
        await orch.UpdateAgentAsync(request.AgentId, edit);
        Assert.True((await orch.StartTaskAsync(request)).Ok);
        var job = (await orch.PulseAsync(id, new(profile, [], true), default))!.Job!;
        var attempt = job.Attempt;
        var action = new ActionRequest(attempt, 1, "script:check", "Reviewed native command", new string('A', 64));
        Assert.Null(await orch.RequestApprovalAsync(id, action, default));
        await orch.ReportAsync(id, new(attempt, 1, [new("started", "Ready")]), default);
        Assert.Null(await orch.RequestApprovalAsync(id, action with { Tool = "deploy" }, default));
        Assert.Null(await orch.RequestApprovalAsync(id, action with { Attempt = attempt with { AttemptId = "other" } }, default));
        Assert.Null((await orch.RequestApprovalAsync(id, action, default))!.Approved);
        var waiting = await store.GetRunAsync(attempt.RunId);
        Assert.Equal("waiting", waiting!.State);
        Assert.Equal("waiting", (await store.GetAgentAsync(request.AgentId))!.ExecutionState);
        Assert.Equal(action, waiting.Dispatch!.Approval!.Request);
        await Assert.ThrowsAsync<ArgumentException>(() => orch.MarkStandupReadAsync(waiting.Id, "activity", $"waiting:{waiting.Events[^1].Id}"));
        Assert.Null(await orch.ReportAsync(id, new(attempt, 2, [new("completed", "Too early", "Report")]), default));
        var changed = action with { Digest = new string('B', 64) };
        Assert.False(await orch.DecideApprovalAsync(attempt.RunId, new(changed, true), default));
        Assert.True(await orch.DecideApprovalAsync(attempt.RunId, new(action, true), default));
        var approved = (await store.GetRunAsync(attempt.RunId))!;
        Assert.True(await orch.MarkStandupReadAsync(approved.Id, "activity", $"waiting:{approved.Events[^1].Id}"));
        Assert.False(await orch.DecideApprovalAsync(attempt.RunId, new(action, false), default));
        Assert.Null(await orch.RequestApprovalAsync(id, changed, default));
        var (restarted, _) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        Assert.True((await restarted.RequestApprovalAsync(id, action, default))!.Approved);
        Assert.Null(await restarted.RequestApprovalAsync(id, action, default));
        Assert.Equal("running", (await store.GetRunAsync(attempt.RunId))!.State);
        var second = action with { Number = 2 };
        Assert.Null((await restarted.RequestApprovalAsync(id, second, default))!.Approved);
        var next = (await store.GetRunAsync(attempt.RunId))!;
        await Assert.ThrowsAsync<ArgumentException>(() => restarted.MarkStandupReadAsync(next.Id, "activity", $"waiting:{next.Events[^1].Id}"));
        Assert.False(await restarted.DecideApprovalAsync(attempt.RunId, new(action, true), default));
        Assert.True(await restarted.DecideApprovalAsync(attempt.RunId, new(second, false), default));
        var rejected = (await store.GetRunAsync(attempt.RunId))!;
        Assert.True(await restarted.MarkStandupReadAsync(rejected.Id, "activity", $"waiting:{rejected.Events[^1].Id}"));
        Assert.False((await restarted.RequestApprovalAsync(id, second, default))!.Approved);
        Assert.Null(await restarted.ReportAsync(id, new(attempt, 2, [new("completed", "Rejected", "Report")]), default));
        await restarted.ReportAsync(id, new(attempt, 2, [new("failed", "Rejected")]), default);
        Assert.Contains((await store.GetRunAsync(attempt.RunId))!.Events, e => e.Type == "approval_rejected" && e.Actor == "owner");
    }

    [Theory]
    [InlineData("expire", false)]
    [InlineData("cancel", false)]
    [InlineData("revoke", false)]
    [InlineData("expire", true)]
    [InlineData("cancel", true)]
    public async Task Hosted_Waiting_Action_Cannot_Outlive_Approval_Or_Run(string end, bool delegated)
    {
        var clock = new Clock();
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        var profile = delegated ? Profile.AsDelegated(false) : Profile with { ExecutionProfile = "release", Actions = ["deploy"] };
        var (box, request) = await EnrollAsync(orch, profile);
        var id = box.RuntimeId;
        if (delegated) request = request with { DelegatedReport = "local" };
        else await orch.UpdateAgentAsync(request.AgentId, new() { Name = "Release", Role = "Ops", Instructions = "Release",
            DefaultRuntimeId = id, AllowedTools = ["fs_read", "deploy"] });
        await orch.StartTaskAsync(request);
        var attempt = (await orch.PulseAsync(id, new(profile, [], true), default))!.Job!.Attempt;
        await orch.ReportAsync(id, new(attempt, 1, [new("started", "Ready")]), default);
        var action = new ActionRequest(attempt, 1, delegated ? RunnerActions.CopilotPermission : "deploy", "Verify operation", new string('F', 64));
        Assert.Null((await orch.RequestApprovalAsync(id, action, default))!.Approved);
        if (end == "expire")
        {
            for (var i = 0; i < 10; i++)
            {
                clock.Now = clock.Now.AddMinutes(1);
                Assert.Contains(attempt, (await orch.PulseAsync(id, new(profile, [attempt], false), default))!.Renewed);
            }
        }
        else if (end == "cancel") await orch.CancelRunAsync(attempt.RunId);
        else await orch.ManageDeviceAsync(id, "revoke", null, default);
        Assert.False(await orch.DecideApprovalAsync(attempt.RunId, new(action, true), default));
        Assert.Null(await orch.RequestApprovalAsync(id, action, default));
        await orch.ReconcileDevicesAsync(default);
        Assert.Null((await store.GetRunAsync(attempt.RunId))!.Dispatch!.Approval);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Hosted_Gateway_Isolates_Runner_And_Executes_With_Acknowledged_Progress(bool edit, bool discover)
    {
        if (!OperatingSystem.IsWindows()) return;
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        foreach (var key in new[] { "TenantId", "ApiClientId", "SpaClientId", "OwnerObjectId" })
            builder.Configuration["Entra:" + key] = Guid.NewGuid().ToString();
        builder.Configuration["Entra:WebOrigin"] = "https://example.invalid";
        builder.Services.AddHostedAccess(builder.Configuration);
        builder.Services.AddSingleton(orch);
        builder.Services.AddSingleton<AgentTeam.Core.Contracts.IDataStore>(store);
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        var api = app.MapGroup("/api");
        api.MapRunnerEndpoints();
        api.MapAgentEndpoints();
        api.MapGet("/state", () => "owner only");
        await app.StartAsync();
        var baseUri = new Uri(app.Urls.Single() + "/api/");
        using var owner = new HttpClient { BaseAddress = baseUri };
        var invite = await orch.InviteDeviceAsync(new("Test", "devbox"), default);
        owner.DefaultRequestHeaders.Authorization = new("Pair", invite.Code);
        var profile = Profile with { AllowWrite = edit };
        if (discover) profile = profile with
        {
            DiscoverRepositories = true, Repositories = [], ExecutionProfile = "workspace",
            Actions = RunnerActions.WorkspaceActions(false, edit, false), Dependencies = [new("git", "found")]
        };
        using var paired = await owner.PostAsJsonAsync("runner/pair", profile);
        paired.EnsureSuccessStatusCode();
        var grant = await paired.Content.ReadFromJsonAsync<DeviceGrant>();
        Assert.NotNull(grant);
        using var runner = new HttpClient { BaseAddress = new(baseUri, $"runner/{grant.RuntimeId}/") };
        runner.DefaultRequestHeaders.Authorization = new("Runner", grant.Token);
        var pulse = new RunnerPulse(profile, [], false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await runner.PostAsJsonAsync("pulse", pulse)).StatusCode);
        await orch.ManageDeviceAsync(grant.RuntimeId, "approve", grant.Fingerprint, default);
        Assert.Equal(HttpStatusCode.Unauthorized, (await runner.GetAsync(new Uri(baseUri, "state"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await runner.GetAsync(new Uri(baseUri, "agents/other/notebook"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await runner.PostAsJsonAsync(new Uri(baseUri, "agents/other/notebook"),
            new NotebookRequest("ask", "", Text: "Show previous work"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await runner.PostAsJsonAsync(new Uri(baseUri, "runners/invitations"), new PairRequest("Other", "devbox"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await runner.PostAsJsonAsync(new Uri(baseUri, $"runners/{grant.RuntimeId}/repositories"),
            new RepositoryDecision("api", new string('A', 64), true))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await runner.PostAsJsonAsync(new Uri(baseUri, "runs/any/approval"), new { approve = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await runner.PostAsJsonAsync(new Uri(baseUri, "runner/other/pulse"), pulse)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await runner.PostAsJsonAsync("pulse", pulse)).StatusCode);

        var agent = await orch.CreateAgentAsync(new()
        {
            Name = "Test", Instructions = "Summarize", Role = "Analyst", AllowedTools = edit ? ["fs_read", "fs_write"] : ["fs_read"],
            RuntimeType = Profile.Type, DefaultRuntimeId = grant.RuntimeId, Lifecycle = "active"
        });
        var workspace = Directory.CreateDirectory(Path.Combine(_tempDir, "source")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(_tempDir, "runner")).FullName;
        var config = Path.Combine(data, "device.bin");
        AgentTeam.Runner.Program.Write(config, new
        {
            Api = baseUri, Profile.Type, Workspaces = new Dictionary<string, string> { ["demo"] = workspace },
            AllowRead = true, ShareReports = false, Slots = 1, TimeoutMinutes = 1, Grant = grant, AllowWrite = edit,
            Discovery = discover ? new WorkspaceDiscovery(false, false) : null
        });
        var registration = AgentTeam.Runner.Program.Read<Registration>(config);
        Assert.True(registration.Profile().ShareReports);
        var checkout = discover ? Path.Combine(workspace, "api") : workspace;
        var calls = 0;
        var worker = new Worker(registration, runner, data, () => profile, async (job, path, read, notify, prompt, token) =>
        {
            calls++;
            Assert.Equal(checkout, path);
            Assert.True(read);
            Assert.Equal(["fs_read"], job.Tools);
            Assert.Equal("running", Assert.Single(await store.GetOpenDispatchesAsync(token)).State);
            Assert.Throws<ArgumentException>(() => LocalPcRuntimeAdapter.PairedStartInfo(job, path, false));
            Assert.Throws<ArgumentException>(() => LocalPcRuntimeAdapter.PairedStartInfo(job with { Tools = ["shell_exec"] }, path, true));
            notify(new("message", "Preparing"));
            if (edit)
            {
                Assert.NotNull(prompt);
                if (calls == 1) return """{"action":"fs_write","edit":{"path":"report.txt","oldText":"","newText":"done"}}""";
                Assert.Equal("done", await File.ReadAllTextAsync(Path.Combine(path, "report.txt"), token));
                return """{"action":"finish","report":"Final report\npassword=synthetic"}""";
            }
            return "Final report\npassword=synthetic";
        });
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(discover ? 50 : 12));
        var loop = worker.RunAsync(stop.Token);
        if (discover)
        {
            Directory.CreateDirectory(checkout);
            Assert.Equal(0, (await ActionProcess.RunAsync(checkout, "git", ["-C", checkout, "init"], stop.Token)).ExitCode);
            Assert.Equal(0, (await ActionProcess.RunAsync(checkout, "git", ["-C", checkout, "remote", "add", "origin",
                "https://github.com/example/api.git"], stop.Token)).ExitCode);
            RunnerRepository? candidate;
            while ((candidate = (await store.GetRuntimeAsync(grant.RuntimeId))!.Device!.Profile!.Repositories!.SingleOrDefault()) == null)
            {
                if (loop.IsCompleted) await loop;
                await Task.Delay(100, stop.Token);
            }
            Assert.Equal(0, calls);
            Assert.True(await orch.ReviewRepositoryAsync(grant.RuntimeId, new("api", candidate.Identity!, true), stop.Token));
        }
        var queued = await orch.StartTaskAsync(new()
        {
            AgentId = agent.Id, Objective = "Test", Inputs = @"C:\not-a-workspace",
            Workspace = "demo", RuntimeId = grant.RuntimeId, Repositories = discover ? ["api"] : null
        });
        Assert.True(queued.Ok, queued.Error);
        var id = queued.Run!.Id;
        while (!loop.IsCompleted && !stop.IsCancellationRequested &&
               ((await store.GetRunAsync(id))?.EndedAt == null || Directory.EnumerateFiles(data, "*.pending").Any()))
            await Task.Delay(30);
        await stop.CancelAsync();
        try { await loop; }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Assert.Equal(edit ? 2 : 1, calls);
        var run = await store.GetRunAsync(id);
        Assert.Equal("completed", run!.State);
        Assert.Contains(run.Events, e => e.Summary == "Preparing");
        Assert.StartsWith("Final report\n[redacted]", Assert.Single(run.Artifacts).Content);
        Assert.Contains("password=synthetic", await File.ReadAllTextAsync(Path.Combine(data, $"{id}.md")));
        Assert.Empty(Directory.EnumerateFiles(data, "*.pending"));
        await orch.ManageDeviceAsync(grant.RuntimeId, "revoke", null, default);
        Assert.Equal(HttpStatusCode.Unauthorized, (await runner.PostAsJsonAsync("pulse", pulse)).StatusCode);
    }

    private sealed class RunnerTransport(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            send(request, ct);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task Mixed_Native_And_Mcp_Work_Requires_Separate_Permits_And_Never_Replays_A_Lost_Write(bool losePermit)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var fixture = new ManagedToolFixture();
        var catalog = await fixture.LoadAsync(timeout.Token);
        var write = Assert.Single(catalog.Grants, RunnerActions.IsMcpApproval);
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var policy = new ExecutionPolicy("review", [new("script:verify",
            ["node", "-e", "require('node:fs').appendFileSync('checked.txt','checked')"])]);
        var profile = Profile with
        {
            Type = "local_pc", ManagedTools = catalog.Grants, ExecutionProfile = policy.Name,
            Actions = policy.Actions(), Dependencies = [new("node", "found")]
        };
        var (grant, task) = await EnrollAsync(orch, profile);
        var id = grant.RuntimeId;
        await orch.UpdateAgentAsync(task.AgentId, new()
        {
            Name = "Engineer", Role = "Dev", Instructions = "Verify then update", DefaultRuntimeId = id,
            AllowedTools = ["fs_read", "script:verify", write]
        });
        var queued = await orch.StartTaskAsync(task);
        Assert.True(queued.Ok, queued.Error);
        var job = (await orch.PulseAsync(id, new(profile, [], true), default))!.Job!;
        var workspace = Directory.CreateDirectory(Path.Combine(_tempDir, "source")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(_tempDir, "runner")).FullName;
        var checkedFile = Path.Combine(workspace, "checked.txt");
        var device = new Registration(new("https://example.invalid/"), profile.Type,
            new() { ["demo"] = workspace }, true, 1, 1, grant, Policy: policy);
        var approvals = new List<ActionRequest>();
        using var client = new HttpClient(new RunnerTransport(async (req, ct) =>
        {
            Assert.DoesNotContain("PRIVATE", await req.Content!.ReadAsStringAsync(ct));
            if (req.RequestUri!.AbsolutePath == "/approval")
            {
                var action = (await req.Content.ReadFromJsonAsync<ActionRequest>(ct))!;
                Assert.False(File.Exists(fixture.Calls));
                var pending = await orch.RequestApprovalAsync(id, action, ct);
                if (approvals.Count == 2)
                {
                    Assert.True(losePermit);
                    Assert.Equal(approvals[1], action);
                    Assert.Null(pending);
                    return new(HttpStatusCode.Conflict);
                }
                Assert.NotNull(pending);
                Assert.Null(pending.Approved);
                Assert.Equal(approvals.Count != 0, File.Exists(checkedFile));
                approvals.Add(action);
                Assert.True(await orch.DecideApprovalAsync(job.Attempt.RunId, new(action, true), ct));
                var permit = await orch.RequestApprovalAsync(id, action, ct);
                Assert.True(permit!.Approved);
                if (losePermit && action.Tool == write) return new(HttpStatusCode.RequestTimeout);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(permit) };
            }
            var batch = (await req.Content.ReadFromJsonAsync<RunnerBatch>(ct))!;
            var ack = await orch.ReportAsync(id, batch, ct);
            Assert.NotNull(ack);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(ack) };
        })) { BaseAddress = device.Api };
        var replies = new Queue<string>([
            """{"action":"script:verify"}""",
            """{"action":"mcp","tool":"boards/update","arguments":{"item":7,"note":"PRIVATE"}}""",
            """{"action":"finish","report":"Verification complete."}"""
        ]);
        var worker = new Worker(device, client, data, () => profile, (cli, _, _, _, prompt, _) =>
        {
            Assert.Equal(["fs_read"], cli.Tools);
            Assert.Contains("boards/update", prompt!.LocalContext);
            Assert.DoesNotContain("boards/query", prompt.LocalContext);
            if (replies.Count == 1) Assert.Contains("private result", prompt.LocalContext);
            return Task.FromResult(replies.Dequeue());
        }, catalog);
        using var active = new Worker.Active(timeout.Token) { Attempt = job.Attempt };
        await worker.ExecuteAsync(active, job, profile);

        Assert.Equal([(1, "script:verify"), (2, write)], approvals.Select(a => (a.Number, a.Tool)));
        Assert.Equal("checked", File.ReadAllText(checkedFile));
        var run = (await store.GetRunAsync(job.Attempt.RunId))!;
        Assert.Equal(losePermit ? "failed" : "completed", run.State);
        var report = Assert.Single(run.Artifacts);
        if (losePermit)
        {
            Assert.False(File.Exists(fixture.Calls));
            Assert.Single(replies);
        }
        else
        {
            Assert.Equal(["update:7"], File.ReadAllLines(fixture.Calls));
            Assert.Contains("Verification complete.", report.Content);
            Assert.Empty(replies);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Paired_Failure_Saves_The_Report_And_Uploads_One_Redacted_Artifact(bool malformed)
    {
        if (!OperatingSystem.IsWindows()) return;
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation);
        var policy = new ExecutionPolicy("checks", [new("run_tests", ["node", "-e", "console.log('raw output'); process.exit(1)"])]);
        var profile = Profile with
        {
            AllowWrite = true, ExecutionProfile = policy.Name, Actions = policy.Actions(), Dependencies = [new("node", "found")]
        };
        var (grant, request) = await EnrollAsync(orch, profile);
        await orch.UpdateAgentAsync(request.AgentId, new()
        {
            Name = "Dev", Role = "Engineer", Instructions = "Test", DefaultRuntimeId = grant.RuntimeId,
            AllowedTools = ["fs_read", "fs_write", "run_tests"]
        });
        Assert.True((await orch.StartTaskAsync(request)).Ok);
        var job = (await orch.PulseAsync(grant.RuntimeId, new(profile, [], true), default))!.Job!;
        var workspace = Directory.CreateDirectory(Path.Combine(_tempDir, "source")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(_tempDir, "runner")).FullName;
        var device = new Registration(new("https://example.invalid/"), profile.Type, new() { ["demo"] = workspace },
            true, 1, 1, grant, AllowWrite: true, Policy: policy);
        using var client = new HttpClient(new RunnerTransport(async (req, ct) =>
        {
            var batch = (await req.Content!.ReadFromJsonAsync<RunnerBatch>(ct))!;
            var ack = await orch.ReportAsync(grant.RuntimeId, batch, ct);
            Assert.NotNull(ack);
            if (batch.Notes.Single().Kind == "failed")
                Assert.Equal(ack.Sequence, (await orch.ReportAsync(grant.RuntimeId, batch, ct))!.Sequence);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(ack) };
        })) { BaseAddress = device.Api };
        var replies = new Queue<string>([
            """{"action":"fs_write","edit":{"path":"edit.txt","oldText":"","newText":"updated"}}""",
            """{"action":"run_tests"}"""
        ]);
        if (malformed)
        {
            replies.Enqueue("""{"action":"run_tests","args":["private proposal"]}""");
            replies.Enqueue("private proposal");
        }
        else replies.Enqueue("""{"action":"finish","report":"Endpoint timed out.\npassword=synthetic"}""");
        var worker = new Worker(device, client, data, () => profile, (_, _, _, _, _, _) => Task.FromResult(replies.Dequeue()));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var active = new Worker.Active(stop.Token) { Attempt = job.Attempt };
        await worker.ExecuteAsync(active, job, profile);

        var run = (await store.GetRunAsync(job.Attempt.RunId))!;
        Assert.Equal("failed", run.State);
        Assert.Empty(replies);
        if (malformed) Assert.Contains("valid JSON action", run.ErrorMessage);
        else Assert.Equal("Unresolved failures: run_tests.", run.ErrorMessage);
        Assert.Null(run.Output);
        Assert.Equal("failed", (await store.GetAgentAsync(request.AgentId))!.ExecutionState);
        Assert.Equal(["artifact_created", "failed"], run.Events.TakeLast(2).Select(e => e.Type));
        var local = await File.ReadAllTextAsync(Path.Combine(data, $"{run.Id}.md"));
        if (malformed)
        {
            Assert.Contains("Runner diagnostic", local);
            Assert.Contains(run.ErrorMessage!, local);
            Assert.DoesNotContain("private proposal", local);
        }
        else Assert.Contains("Endpoint timed out.\npassword=synthetic", local);
        Assert.Contains("run_tests: exit 1", local);
        Assert.Contains("Workspace files edited: 1", local);
        Assert.DoesNotContain("edit.txt", local);
        Assert.DoesNotContain("raw output", local);
        var artifact = Assert.Single(run.Artifacts);
        Assert.Equal(local.Replace("password=synthetic", "[redacted]"), artifact.Content);
        var (_, bytes) = await orch.DownloadArtifactAsync(run.Id, artifact.Id);
        Assert.Equal(artifact.Content, Encoding.UTF8.GetString(bytes!));
        Assert.Empty(Directory.EnumerateFiles(data, "*.pending"));
    }

    [Theory]
    [InlineData("failed", false)]
    [InlineData("cancelled", false)]
    [InlineData("completed", true)]
    [InlineData("failed", true)]
    [InlineData("cancelled", true)]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task Paired_Commit_Task_Preserves_Outcome_During_Cleanup(string outcome, bool lockDirectory)
    {
        if (!OperatingSystem.IsWindows()) return;
        var workspace = Directory.CreateDirectory(Path.Combine(_tempDir, "source")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(_tempDir, "runner")).FullName;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        Task<string> Git(params string[] args) => GitTestDirectory.RunAsync(workspace, stop.Token, args);
        await Git("init", "-b", "main");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "test@example.invalid");
        await Git("commit", "--no-gpg-sign",
            "--allow-empty", "-m", "Fixture\n\nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>");
        var worktrees = await Git("worktree", "list", "--porcelain");
        var policy = new ExecutionPolicy("local", Git: ["git_commit"]);
        var profile = Profile with { AllowWrite = true, ExecutionProfile = policy.Name, Actions = policy.Actions() };
        var job = new RunnerJob(new(Guid.NewGuid().ToString(), Guid.NewGuid().ToString("N")), Profile.Type, "demo",
            "Dev", "Engineer", 1, "Edit", ["fs_read", "fs_write", "git_commit"], "Test", "", 1);
        var device = new Registration(new("https://example.invalid/"), profile.Type, new() { ["demo"] = workspace },
            true, 1, 1, new("device", "", ""), AllowWrite: true, Policy: policy);
        using var active = new Worker.Active(stop.Token) { Attempt = job.Attempt };
        var notes = new List<RunnerNote>();
        var approved = false;
        using var client = new HttpClient(new RunnerTransport(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/approval")
            {
                Assert.Equal("completed", outcome);
                Assert.False(approved);
                Assert.Equal("git_commit", (await req.Content!.ReadFromJsonAsync<ActionRequest>(ct))!.Tool);
                approved = true;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new ApprovalReply(true)) };
            }
            var batch = (await req.Content!.ReadFromJsonAsync<RunnerBatch>(ct))!;
            Assert.Equal(notes.Count + 1, batch.FirstSequence);
            notes.AddRange(batch.Notes);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new RunnerReceipt(notes.Count, false)) };
        })) { BaseAddress = device.Api };
        string? isolated = null;
        string? locked = null;
        IDisposable? handle = null;
        var worker = new Worker(device, client, data, () => profile, (_, path, _, _, _, ct) =>
        {
            Assert.False(WorkspaceFiles.Within(workspace, path));
            if (isolated == null)
            {
                isolated = path;
                if (lockDirectory)
                {
                    locked = outcome == "completed" ? path : Path.GetDirectoryName(path)!;
                    handle = GitTestDirectory.HoldDirectory(locked);
                }
                return Task.FromResult("""{"action":"fs_write","edit":{"path":"edit.txt","oldText":"","newText":"temporary"}}""");
            }
            Assert.Equal(isolated, path);
            Assert.Equal("temporary", File.ReadAllText(Path.Combine(path, "edit.txt")));
            if (outcome == "completed")
                return Task.FromResult(approved ? """{"action":"finish","report":"Commit complete."}""" : """{"action":"git_commit"}""");
            if (outcome == "cancelled") active.Cancel.Cancel();
            ct.ThrowIfCancellationRequested();
            throw new ActionDeniedException("Stop before commit.");
        });
        try
        {
            await worker.ExecuteAsync(active, job, profile);
            if (locked != null) Assert.Empty(Directory.EnumerateFileSystemEntries(locked));
        }
        finally
        {
            handle?.Dispose();
            if (locked != null)
            {
                Directory.Delete(locked);
                if (locked == isolated) Directory.Delete(Path.GetDirectoryName(locked)!);
            }
        }
        Assert.NotNull(isolated);
        Assert.False(Directory.Exists(isolated));
        Assert.Equal(worktrees, await Git("worktree", "list", "--porcelain"));
        Assert.Empty(await Git("status", "--porcelain"));
        Assert.Equal(outcome, notes.Last().Kind);
        Assert.Equal(lockDirectory, notes.Any(n => n.Kind == "message" && n.Message.Contains("Cleanup warning")));
        Assert.Empty(Directory.EnumerateFiles(data, "*.pending"));
        if (outcome != "cancelled")
        {
            var report = await File.ReadAllTextAsync(Path.Combine(data, $"{job.Attempt.RunId}.md"));
            Assert.Equal(report, notes.Last().Report);
            Assert.Equal(lockDirectory, report.Contains("Cleanup warning"));
            Assert.DoesNotContain(isolated, report);
            if (outcome == "completed")
            {
                Assert.Contains("Commit complete.", report);
                Assert.Equal("temporary", await Git("show", $"agentteam/{job.Attempt.RunId}:edit.txt"));
            }
            else
            {
                Assert.Equal("Stop before commit.", notes.Last().Message);
                Assert.Contains("temporary only; no commit created", report);
            }
        }
    }

    [Theory]
    [InlineData(true, 67, "failed")]
    [InlineData(false, 67, "interrupted")]
    [InlineData(true, 85, "interrupted")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task Paired_Lease_Cutoff_Stops_Work_But_Drains_Known_Results_Only_Within_The_Margin(
        bool outcomeKnown, int elapsed, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        var clock = new Clock();
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        var (grant, request) = await EnrollAsync(orch, Profile);
        Assert.True((await orch.StartTaskAsync(request)).Ok);
        var job = (await orch.PulseAsync(grant.RuntimeId, new(Profile, [], true), default))!.Job!;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var active = new Worker.Active(stop.Token) { Attempt = job.Attempt };
        active.Renew(TimeSpan.Zero);
        var data = Directory.CreateDirectory(Path.Combine(_tempDir, "runner")).FullName;
        var device = new Registration(new("https://example.invalid/"), Profile.Type, new() { ["demo"] = _tempDir }, true, 1, 1, grant);
        using var client = new HttpClient(new RunnerTransport(async (req, ct) =>
        {
            var batch = (await req.Content!.ReadFromJsonAsync<RunnerBatch>(ct))!;
            var delayed = batch.FirstSequence == 2 && !active.Lease.IsCancellationRequested;
            if (delayed)
            {
                // A progress receipt is still outstanding when the local execution deadline passes.
                clock.Now = clock.Now.AddSeconds(elapsed);
                active.Renew(TimeSpan.FromSeconds(elapsed));
                active.Renew(TimeSpan.Zero);
                Assert.True(active.Lease.IsCancellationRequested);
                ct.ThrowIfCancellationRequested();
            }
            var ack = await orch.ReportAsync(grant.RuntimeId, batch, ct);
            Assert.NotNull(ack);
            // The server recorded this message, but its acknowledgement was lost.
            if (delayed && outcomeKnown) return new(HttpStatusCode.RequestTimeout);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(ack) };
        })) { BaseAddress = device.Api };
        var calls = 0;
        var worker = new Worker(device, client, data, () => Profile, async (_, _, _, notify, _, ct) =>
        {
            calls++;
            notify(new("message", "Checking"));
            if (!outcomeKnown) await Task.Delay(Timeout.Infinite, ct);
            throw new ActionDeniedException("Unresolved failures: build_project, run_tests.");
        });
        await worker.ExecuteAsync(active, job, Profile);
        Assert.Equal(1, calls);
        clock.Now = clock.Now.AddMinutes(2);
        await orch.ReconcileDevicesAsync(default);
        var run = (await store.GetRunAsync(job.Attempt.RunId))!;
        Assert.Equal(expected, run.State);
        if (expected == "failed") Assert.Equal("Unresolved failures: build_project, run_tests.", run.ErrorMessage);
        if (elapsed == 85)
        {
            Assert.Contains("Execution lease expired", run.ErrorMessage);
            Assert.Single(Directory.EnumerateFiles(data, "*.pending"));
        }
        else
        {
            string[] ending = expected == "failed" ? ["started", "message", "artifact_created", "failed"]
                : ["started", "message", "interrupted"];
            Assert.Equal(ending, run.Events.TakeLast(ending.Length).Select(e => e.Type));
            if (expected == "failed") Assert.Contains("Runner diagnostic", Assert.Single(run.Artifacts).Content);
            else Assert.Empty(run.Artifacts);
            Assert.Single(run.Events, e => e.Summary == "Checking");
            Assert.Empty(Directory.EnumerateFiles(data, "*.pending"));
        }
    }

    [Fact]
    public async Task Paired_Runner_Retries_A_Stalled_Heartbeat_Before_The_Normal_Http_Timeout()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(_tempDir);
        var device = new Registration(new("https://example.invalid/"), Profile.Type, new() { ["demo"] = _tempDir },
            true, 1, 1, new("test", "synthetic", "test"));
        var job = new RunnerJob(new(Guid.NewGuid().ToString(), Guid.NewGuid().ToString("N")), Profile.Type, "demo",
            "Test", "Engineer", 1, "Test", [], "Test", "", 1);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(23));
        var renewed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renewals = 0;
        using var client = new HttpClient(new RunnerTransport(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/pulse")
            {
                var pulse = (await req.Content!.ReadFromJsonAsync<RunnerPulse>(ct))!;
                if (pulse.RequestWork) return new(HttpStatusCode.OK) { Content = JsonContent.Create(new RunnerReply([], [], job)) };
                Assert.Equal(job.Attempt, Assert.Single(pulse.Active));
                if (++renewals == 1) await Task.Delay(Timeout.Infinite, ct);
                if (renewals == 2) return new(HttpStatusCode.RequestTimeout);
                renewed.TrySetResult();
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new RunnerReply([job.Attempt], [], null)) };
            }
            var batch = (await req.Content!.ReadFromJsonAsync<RunnerBatch>(ct))!;
            if (batch.Notes.Single().Kind == "completed") completed.TrySetResult();
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new RunnerReceipt(batch.FirstSequence, false)) };
        })) { BaseAddress = device.Api, Timeout = TimeSpan.FromSeconds(30) };
        var calls = 0;
        var worker = new Worker(device, client, _tempDir, () => Profile, async (_, _, _, _, _, ct) =>
        {
            calls++;
            await renewed.Task.WaitAsync(ct);
            return "Done";
        });
        var loop = worker.RunAsync(stop.Token);
        await Task.WhenAny(loop, completed.Task);
        await stop.CancelAsync();
        try { await loop; }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Assert.True(completed.Task.IsCompletedSuccessfully);
        Assert.Equal(3, renewals);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Paired_Reports_Redact_Before_Limiting_And_Keep_Whole_Utf8_Characters()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal("failed", Worker.FinalReport(" \n").Kind);
        var exact = new string('a', RunnerNote.MaxReportBytes);
        Assert.Equal(exact, Worker.FinalReport(exact).Report);
        Assert.Equal("[Report withheld: possible private key material.]",
            Worker.FinalReport(exact + "PRIVATE KEY-----").Report);

        var report = "password=synthetic\n" + string.Concat(Enumerable.Repeat("\U0001F680", 33000));
        var large = Worker.FinalReport(report);
        Assert.Equal("completed", large.Kind);
        Assert.StartsWith("[redacted]\n", large.Report);
        Assert.EndsWith(large.Message, large.Report);
        Assert.Contains("truncated", large.Message);
        Assert.InRange(new UTF8Encoding(false, true).GetByteCount(large.Report!), RunnerNote.MaxReportBytes - 3, RunnerNote.MaxReportBytes);
        var failed = Worker.FinalReport(report, "Tests failed.");
        Assert.Equal("failed", failed.Kind);
        Assert.Equal("Tests failed.", failed.Message);
        Assert.Equal(large.Report, failed.Report);
    }

    [Fact]
    public async Task Paired_Broker_Uses_Only_The_First_Standalone_Decision_Per_Process()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(_tempDir);
        var job = new RunnerJob(new(Guid.NewGuid().ToString(), "attempt"), "local_pc", "demo",
            "Test", "Engineer", 1, "Propose one step", ["fs_read"], "Test", "", 1);
        var info = LocalPcRuntimeAdapter.PairedStartInfo(job, _tempDir, true, new("Next broker action")).Info;
        var limit = info.ArgumentList.IndexOf("--max-autopilot-continues");
        Assert.True(limit >= 0);
        Assert.Equal("0", info.ArgumentList[limit + 1]);
        var adapter = new LocalPcRuntimeAdapter(Options.Create(new RunnerOptions()),
            Options.Create(new LocalResourceOptions()), NullLogger<LocalPcRuntimeAdapter>.Instance);
        info.FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        info.ArgumentList.Clear();
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command", """
            Write-Output '{"type":"assistant.message_delta","data":{"deltaContent":"{\"action\":\"git_push\"}"}}'
            Write-Output '{"type":"tool.execution_complete","data":{"result":{"content":"{\"action\":\"git_push\"}"}}}'
            Write-Output '{"type":"assistant.message","agentId":"child","data":{"phase":"final_answer","content":"{\"action\":\"git_push\"}"}}'
            Write-Output '{"type":"session.task_complete","data":{"parentToolCallId":"subtask","summary":"{\"action\":\"git_push\"}"}}'
            Write-Output '{"type":"assistant.message","data":{"phase":"commentary","content":"{\"action\":\"git_push\"}"}}'
            Write-Output '{"type":"assistant.message","data":{"phase":"final_answer","toolRequests":[{"name":"view"}],"content":"{\"action\":\"git_push\"}"}}'
            Write-Output '{"type":"assistant.message","data":{"phase":"final_answer","content":"Example: {\"action\":\"git_push\"}"}}'
            Write-Output '{"type":"assistant.message","data":{"phase":"final_answer","content":"{\"example\":{\"action\":\"git_push\"}}"}}'
            Write-Output '{"type":"assistant.message","data":{"phase":"final_answer","toolRequests":[],"content":"{\"action\":\"git_read\"}"}}'
            Write-Output '{"type":"user.message","data":{"content":"Continue automatically."}}'
            Write-Output '{"type":"assistant.message","data":{"phase":"final_answer","content":"{\"action\":\"select_targets\",\"targets\":[\"Demo.sln\"]}"}}'
            Write-Output '{"type":"user.message","data":{"content":"Continue automatically."}}'
            Write-Output '{"type":"assistant.message","data":{"phase":"final_answer","content":"{\"action\":\"fs_write\",\"edit\":{\"path\":\"demo.txt\",\"oldText\":\"a\",\"newText\":\"b\"}}"}}'
            Write-Output '{"type":"session.task_complete","data":{"summary":"{\"action\":\"finish\",\"report\":\"Blocked: inspection, target selection and edit returned no execution results. No files changed.\"}"}}'
            """ }) info.ArgumentList.Add(arg);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task<string> ReadTurn() => adapter.RunPairedProcessAsync(info, job.Attempt.RunId, _ => { }, timeout.Token, brokerTurn: true);
        Assert.Equal("""{"action":"git_read"}""", await ReadTurn());

        info.ArgumentList[^1] = """
            Write-Output '{"type":"session.task_complete","data":{"summary":"{\"action\":\"build_project\"}"}}'
            """;
        Assert.Equal("""{"action":"build_project"}""", await ReadTurn());

        info.ArgumentList[^1] = """
            Write-Output '{"type":"assistant.message","data":{"phase":"commentary","content":"{\"action\":\"git_push\"}"}}'
            Write-Output '{"type":"session.task_complete","data":{"summary":"No action proposed."}}'
            """;
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(ReadTurn);

        info.ArgumentList[^1] = """
            $inputText = [Console]::In.ReadToEnd()
            if ($inputText -ne 'private managed context') { exit 1 }
            Write-Output '{"type":"assistant.turn_start","data":{"turnId":"t1"}}'
            Write-Output '{"type":"assistant.message","data":{"turnId":"t1","toolRequests":[],"content":"{\"action\":\"finish\",\"report\":\"ok\"}"}}'
            Write-Output '{"type":"assistant.turn_end","data":{"turnId":"t1"}}'
            Write-Output '{"type":"result","exitCode":0}'
            """;
        Task<string> Piped() => adapter.RunPairedProcessAsync(info, job.Attempt.RunId, _ => { }, timeout.Token,
            brokerTurn: true, standardInput: "private managed context");
        Assert.Equal("""{"action":"finish","report":"ok"}""", await Piped());
        info.ArgumentList[^1] = info.ArgumentList[^1].Replace("turn_end\",\"data\":{\"turnId\":\"t1", "turn_end\",\"data\":{\"turnId\":\"t2");
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(Piped);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "Return one JSON action.")]
    public void Paired_Cli_Denies_Ambient_Skills_And_Mcp_Without_Expanding_Native_Tools(bool read, string? actionPrompt)
    {
        Directory.CreateDirectory(_tempDir);
        var job = new RunnerJob(new(Guid.NewGuid().ToString(), "attempt"), "local_pc", "demo",
            "Test", "Analyst", 1, "Summarize", read ? ["fs_read"] : [], "Test", "--restricted --allow-all", 1);
        var info = LocalPcRuntimeAdapter.PairedStartInfo(job, _tempDir, true, actionPrompt == null ? null : new(actionPrompt)).Info;
        var args = info.ArgumentList;
        var visible = args.Skip(args.IndexOf("--available-tools") + 1).TakeWhile(arg => !arg.StartsWith("--"));
        Assert.Equal(read ? ["task_complete", "view", "glob", "grep"] : new[] { "task_complete" }, visible);
        Assert.DoesNotContain(args, arg => arg is "--allow-all-tools" or "--enable-all-github-mcp-tools"
            or "--allow-all" or "--allow-all-paths" or "--allow-all-urls" or "--trust-folder" or "--restricted");
        var denied = args.Where((_, i) => i > 0 && args[i - 1] == "--deny-tool").ToArray();
        foreach (var rule in new[] { "shell", "write", "memory", "url" }) Assert.Contains(rule, denied);
        Assert.Equal(!read, denied.Contains("read"));
        Assert.False(info.Environment.ContainsKey("COPILOT_ALLOW_ALL"));
        Assert.False(info.Environment.ContainsKey("COPILOT_ASSISTED_APPROVAL"));
        Assert.Contains(job.Inputs, args[^1]);
        Assert.DoesNotContain("skills and MCP tools", args[^1]);
        Assert.Contains(actionPrompt ?? "standalone Markdown report", args[^1]);
        var managed = LocalPcRuntimeAdapter.PairedStartInfo(job, _tempDir, true, new("Next step", "Private MCP result"));
        Assert.DoesNotContain("-p", managed.Info.ArgumentList);
        Assert.DoesNotContain(managed.Info.ArgumentList, arg => arg.Contains("Private MCP result"));
        Assert.Contains("Next step", managed.Input);
        Assert.Contains("Private MCP result", managed.Input);
    }

    [Theory]
    [InlineData("local_pc")]
    [InlineData("devbox")]
    public void Paired_Cli_Ignores_Prompt_Requests_To_Enable_Tools(string type)
    {
        Directory.CreateDirectory(_tempDir);
        var job = new RunnerJob(new(Guid.NewGuid().ToString(), "attempt"), type, "demo",
            "Test", "Analyst", 1, "Summarize", ["fs_read"], "Use MCP", "--allow-all-tools --available-tools skill mcp:*", 1);
        var args = LocalPcRuntimeAdapter.PairedStartInfo(job, _tempDir, true).Info.ArgumentList;
        Assert.Contains("--no-aec", args);
        Assert.Contains("--no-config-plugins", args);
        Assert.Contains("--no-default-mcps", args);
        Assert.Contains("--disable-builtin-mcps", args);
        Assert.DoesNotContain(args, arg => arg is "--allow-all-tools" or "--allow-all" or "--allow-tool" or "--enable-all-github-mcp-tools");
        Assert.Equal(["task_complete", "view", "glob", "grep"],
            args.Skip(args.IndexOf("--available-tools") + 1).TakeWhile(arg => !arg.StartsWith("--")));
        Assert.Contains(job.Inputs, args[^1]);
        Assert.DoesNotContain("skills and MCP tools", args[^1]);
    }

    [Fact]
    public async Task Paired_Cli_Restricts_Tools_Redacts_Progress_And_Stops_The_Actual_Process()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(_tempDir);
        var job = new RunnerJob(new(Guid.NewGuid().ToString(), "attempt"), "local_pc", "demo",
            "Test", "Analyst", 1, "Return a report", [], "Test", @"C:\not-the-workspace", 1);
        var info = LocalPcRuntimeAdapter.PairedStartInfo(job, _tempDir, true).Info;
        Assert.Equal(_tempDir, info.WorkingDirectory);
        Assert.DoesNotContain("view", info.ArgumentList);
        Assert.DoesNotContain("--allow-all-paths", info.ArgumentList);
        Assert.DoesNotContain("--max-autopilot-continues", info.ArgumentList);
        var readOnly = LocalPcRuntimeAdapter.PairedStartInfo(job with { Tools = ["fs_read"] }, _tempDir, true).Info;
        Assert.Contains("view", readOnly.ArgumentList);
        Assert.DoesNotContain("--allow-tool", readOnly.ArgumentList);

        // Use a fixed local JSONL emitter instead of signing in to Agency or spending a Copilot request.
        var adapter = new LocalPcRuntimeAdapter(Options.Create(new RunnerOptions()),
            Options.Create(new LocalResourceOptions()), NullLogger<LocalPcRuntimeAdapter>.Instance);
        info.FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        info.ArgumentList.Clear();
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command", """
            Write-Output '{"type":"session.start","data":{}}'
            Write-Output '{"type":"tool.execution_start","data":{"toolTitle":"PRIVATE"}}'
            Write-Output '{"type":"assistant.message","data":{"content":"Final report"}}'
            Write-Output '{"type":"session.task_complete","data":{"summary":"Done"}}'
            """ }) info.ArgumentList.Add(arg);
        var events = new List<RunnerNote>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var result = await adapter.RunPairedProcessAsync(info, job.Attempt.RunId, events.Add, timeout.Token);
        Assert.Equal("Final report", result);
        Assert.Contains(events, e => e.Kind == "tool_called");
        Assert.DoesNotContain(events, e => e.Message.Contains("PRIVATE") || e.Message.Contains("Final report"));

        info.ArgumentList[^1] = """
            [IO.File]::WriteAllText('test.pid', [string]$PID)
            Write-Output '{"type":"session.start","data":{}}'
            Start-Sleep -Seconds 30
            """;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            adapter.RunPairedProcessAsync(info, job.Attempt.RunId, _ => timeout.Cancel(), timeout.Token));
        var pid = int.Parse(await File.ReadAllTextAsync(Path.Combine(_tempDir, "test.pid")));
        Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(pid));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            GitTestDirectory.Delete(_tempDir);
        }
    }
}
