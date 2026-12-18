namespace AgentTeam.Core.Options;

public enum ResourceProviderKind
{
    Local,
    Azure
}

public enum RunnerExecutionMode
{
    /// <summary>
    /// Runs truthful simulated step-by-step execution persisted through the real DB, artifact storage, and SSE bus.
    /// Ideal for safe demos, CI, and UI testing without incurring Copilot CLI requests.
    /// </summary>
    Simulated,

    /// <summary>
    /// Spawns the real local `agency copilot` CLI process in headless JSONL mode with --session-id,
    /// --no-ask-user, --no-auto-update, tool/MCP policies, artifact capture, and Windows process-tree cancellation.
    /// </summary>
    AgencyCopilot,

    // Unlike a local simulation, a hosted simulation must never probe or launch a workstation CLI.
    HostedSimulation
}

/// <summary>
/// Controls switching between Local and Azure implementations globally (Mode) or per resource.
/// Example env vars:
///   Resources__Mode=Azure
///   Resources__Database=Azure
///   Resources__Storage=Local
/// </summary>
public sealed class ResourceProviderOptions
{
    public const string SectionName = "Resources";

    public ResourceProviderKind Mode { get; set; } = ResourceProviderKind.Local;
    public ResourceProviderKind? Database { get; set; }
    public ResourceProviderKind? Storage { get; set; }
    public ResourceProviderKind? Secrets { get; set; }
    public ResourceProviderKind? EventBus { get; set; }

    /// <summary>
    /// When false (default for Local and Remote/Azure modes), first-boot initialization creates only
    /// the default runtime registry with zero demo agents/tasks/runs.
    /// </summary>
    public bool SeedDemoData { get; set; } = false;

    public ResourceProviderKind EffectiveDatabase => Database ?? Mode;
    public ResourceProviderKind EffectiveStorage => Storage ?? Mode;
    public ResourceProviderKind EffectiveSecrets => Secrets ?? Mode;
    public ResourceProviderKind EffectiveEventBus => EventBus ?? Mode;
}

public sealed class RunnerOptions
{
    public const string SectionName = "Runner";

    public RunnerExecutionMode ExecutionMode { get; set; } = RunnerExecutionMode.Simulated;
    public int SchedulerPollSeconds { get; set; } = 15;
}
