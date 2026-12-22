using System.Net;
using System.Net.Http.Json;
using AgentTeam.Api;
using AgentTeam.Api.Endpoints;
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
        Assert.Equal("cancelling", (await store.GetRunAsync(attempt.RunId))!.State);
        Assert.Contains(attempt, (await orch.PulseAsync(box.RuntimeId, new(Profile, [attempt], false), default))!.Cancel);
        await orch.ReportAsync(box.RuntimeId, new(attempt, 1, [new("cancelled", "Stopped")]), default);
        Assert.Equal("cancelled", (await store.GetRunAsync(attempt.RunId))!.State);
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
        var profile = Profile with { Type = "local_pc", ShareReports = false };
        var (pc, request) = await EnrollAsync(orch, profile);
        var queued = await orch.StartTaskAsync(request);
        var pulse = new RunnerPulse(profile with { Workspaces = ["other"] }, [], true);
        Assert.Null((await orch.PulseAsync(pc.RuntimeId, pulse, default))!.Job);
        Assert.Equal("failed", (await store.GetRunAsync(queued.Run!.Id))!.State);
        Assert.False((await orch.StartTaskAsync(request)).Ok);
        Assert.True((await orch.StartTaskAsync(request with { Workspace = "other" })).Ok);
        var attempt = (await orch.PulseAsync(pc.RuntimeId, pulse, default))!.Job!.Attempt;
        Assert.NotNull(await orch.ReportAsync(pc.RuntimeId, new(attempt, 1, [new("started", "Accepted")]), default));
        Assert.Null(await orch.ReportAsync(pc.RuntimeId, new(attempt, 2, [new("completed", "Done", "Private")]), default));
        await orch.ManageDeviceAsync(pc.RuntimeId, "revoke", null, default);
        Assert.Null(await orch.ReportAsync(pc.RuntimeId, new(attempt, 2, [new("completed", "Done")]), default));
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
        Assert.Null(await orch.ReportAsync(id, new(attempt, 2, [new("completed", "Too early")]), default));
        var changed = action with { Digest = new string('B', 64) };
        Assert.False(await orch.DecideApprovalAsync(attempt.RunId, new(changed, true), default));
        Assert.True(await orch.DecideApprovalAsync(attempt.RunId, new(action, true), default));
        Assert.False(await orch.DecideApprovalAsync(attempt.RunId, new(action, false), default));
        Assert.Null(await orch.RequestApprovalAsync(id, changed, default));
        var (restarted, _) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        Assert.True((await restarted.RequestApprovalAsync(id, action, default))!.Approved);
        Assert.Null(await restarted.RequestApprovalAsync(id, action, default));
        Assert.Equal("running", (await store.GetRunAsync(attempt.RunId))!.State);
        var second = action with { Number = 2 };
        Assert.Null((await restarted.RequestApprovalAsync(id, second, default))!.Approved);
        Assert.False(await restarted.DecideApprovalAsync(attempt.RunId, new(action, true), default));
        Assert.True(await restarted.DecideApprovalAsync(attempt.RunId, new(second, false), default));
        Assert.False((await restarted.RequestApprovalAsync(id, second, default))!.Approved);
        Assert.Null(await restarted.ReportAsync(id, new(attempt, 2, [new("completed", "Rejected")]), default));
        await restarted.ReportAsync(id, new(attempt, 2, [new("failed", "Rejected")]), default);
        Assert.Contains((await store.GetRunAsync(attempt.RunId))!.Events, e => e.Type == "approval_rejected" && e.Actor == "owner");
    }

    [Theory]
    [InlineData("expire")]
    [InlineData("cancel")]
    [InlineData("revoke")]
    public async Task Hosted_Waiting_Action_Cannot_Outlive_Approval_Or_Run(string end)
    {
        var clock = new Clock();
        var (orch, store) = await CreateOrchestratorAsync(false, RunnerExecutionMode.HostedSimulation, clock);
        var profile = Profile with { ExecutionProfile = "release", Actions = ["deploy"] };
        var (box, request) = await EnrollAsync(orch, profile);
        var id = box.RuntimeId;
        await orch.UpdateAgentAsync(request.AgentId, new() { Name = "Release", Role = "Ops", Instructions = "Release",
            DefaultRuntimeId = id, AllowedTools = ["fs_read", "deploy"] });
        await orch.StartTaskAsync(request);
        var attempt = (await orch.PulseAsync(id, new(profile, [], true), default))!.Job!.Attempt;
        await orch.ReportAsync(id, new(attempt, 1, [new("started", "Ready")]), default);
        var action = new ActionRequest(attempt, 1, "deploy", "Base commit", new string('F', 64));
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
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        var api = app.MapGroup("/api");
        api.MapRunnerEndpoints();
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
        var registration = new Registration(baseUri, Profile.Type, new() { ["demo"] = workspace }, true, true, 1, 1, grant, edit,
            Discovery: discover ? new WorkspaceDiscovery(false, false) : null);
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
        Assert.True(File.Exists(Path.Combine(data, $"{id}.md")));
        Assert.Empty(Directory.EnumerateFiles(data, "*.pending"));
        await orch.ManageDeviceAsync(grant.RuntimeId, "revoke", null, default);
        Assert.Equal(HttpStatusCode.Unauthorized, (await runner.PostAsJsonAsync("pulse", pulse)).StatusCode);
    }

    [Fact]
    public async Task Paired_Cli_Restricts_Tools_Redacts_Progress_And_Stops_The_Actual_Process()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(_tempDir);
        var job = new RunnerJob(new(Guid.NewGuid().ToString(), "attempt"), "local_pc", "demo",
            "Test", "Analyst", 1, "Return a report", [], "Test", @"C:\not-the-workspace", 1);
        var info = LocalPcRuntimeAdapter.PairedStartInfo(job, _tempDir, true);
        Assert.Equal(_tempDir, info.WorkingDirectory);
        Assert.DoesNotContain("view", info.ArgumentList);
        Assert.DoesNotContain("--allow-all-paths", info.ArgumentList);
        var readOnly = LocalPcRuntimeAdapter.PairedStartInfo(job with { Tools = ["fs_read"] }, _tempDir, true);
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
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
