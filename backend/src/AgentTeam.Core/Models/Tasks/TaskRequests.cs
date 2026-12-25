namespace AgentTeam.Core.Models;

public sealed record CreateTaskRequest
{
    public required string Objective { get; init; }
    public string Inputs { get; init; } = "";
    public string? Workspace { get; init; }
    public string? DelegatedReport { get; init; }
    public string[]? Repositories { get; init; }
    public required string AgentId { get; init; }
    public required string RuntimeId { get; init; }
    public string Priority { get; init; } = "normal";
    public string? ScheduleId { get; init; }
}

public sealed record StartTaskResult
{
    public required bool Ok { get; init; }
    public RunRecord? Run { get; init; }
    public TaskRecord? Task { get; init; }
    public string? Error { get; init; }
}
