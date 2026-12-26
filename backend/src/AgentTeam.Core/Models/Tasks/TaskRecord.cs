namespace AgentTeam.Core.Models;

public sealed record TaskRecord
{
    public required string Id { get; init; }
    public required string Objective { get; init; }
    public required string Inputs { get; init; }
    public string? LocalDirectoryInput { get; init; }
    public string? Workspace { get; init; }
    public string? DelegatedReport { get; init; }
    public string[]? Repositories { get; init; }
    public string? RepositoryBinding { get; init; }
    public required string AgentId { get; init; }
    public required string RuntimeId { get; init; }
    public required string RuntimeType { get; init; }
    public required string Priority { get; init; } // low | normal | high
    public string? ScheduleId { get; init; }
    public required string LatestRunId { get; init; }
    public required string CreatedAt { get; init; }
}
