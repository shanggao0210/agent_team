using AgentTeam.Core.Models;
using AgentTeam.Core.Options;
using AgentTeam.Core.Services;
using AgentTeam.Infrastructure.Local;
using AgentTeam.Infrastructure.Local.Database;
using AgentTeam.Infrastructure.Local.EventBus;
using AgentTeam.Infrastructure.Local.Runners;
using AgentTeam.Infrastructure.Local.Secrets;
using AgentTeam.Infrastructure.Local.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AgentTeam.Tests;

public sealed class OrchestratorBehaviorTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"at-orch-{Guid.NewGuid():N}");

    private async Task<(TaskOrchestratorService Orchestrator, SqliteDataStore Store)> CreateOrchestratorAsync(
        bool seedDemoData = true, RunnerExecutionMode executionMode = RunnerExecutionMode.Simulated)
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
            NullLogger<TaskOrchestratorService>.Instance);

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

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
