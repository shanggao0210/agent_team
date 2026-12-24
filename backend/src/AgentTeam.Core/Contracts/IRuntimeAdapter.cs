using AgentTeam.Core.Models;

namespace AgentTeam.Core.Contracts;

public sealed record RunProgressUpdate
{
    public string? RunId { get; init; }
    public RunEvent? Event { get; init; }
    public string? LogLine { get; init; }
    public string? NextRunState { get; init; }
    public string? NextAgentExecutionState { get; init; }
    public string? Output { get; init; }
    public string? ErrorMessage { get; init; }
    public string? AttentionNote { get; init; }
    public string? EndedAt { get; init; }
    public ArtifactRecord? NewArtifact { get; init; }
}

public sealed record RuntimeExecutionContext(
    RunRecord Run,
    TaskRecord Task,
    AgentDefinition Agent,
    RuntimeInstance Runtime,
    Func<RunProgressUpdate, CancellationToken, Task> OnProgressAsync,
    string? WorkingDirectory = null,
    string? MemoryContext = null
);

/// <summary>
/// Runtime adapter contract (Local PC in MVP; DevBox, AgentHive, Scout post-MVP).
/// </summary>
public interface IRuntimeAdapter
{
    string RuntimeType { get; }

    Task<VerifyLocalRunnerResult> ProbeAsync(
        VerifyLocalRunnerRequest request,
        CancellationToken ct = default);

    Task<TestAgentConfigResult> ValidateAsync(
        RuntimeInstance runtime,
        List<string> allowedTools,
        string agentName,
        CancellationToken ct = default);

    Task StartRunAsync(RuntimeExecutionContext context, CancellationToken ct = default);

    Task<CancelRunResult> CancelRunAsync(RunRecord run, RuntimeInstance runtime, CancellationToken ct = default);
}
