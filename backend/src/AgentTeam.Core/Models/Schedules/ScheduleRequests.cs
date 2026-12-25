namespace AgentTeam.Core.Models;

public sealed record CreateScheduleRequest
{
    public required string Name { get; init; }
    public required string Objective { get; init; }
    public string Inputs { get; init; } = "";
    public string? Workspace { get; init; }
    public string? DelegatedReport { get; init; }
    public string[]? Repositories { get; init; }
    public required string AgentId { get; init; }
    public required string RuntimeId { get; init; }
    public string Priority { get; init; } = "normal";
    public required string Frequency { get; init; }
    public int? DayOfWeek { get; init; }
    public required string RunAt { get; init; }
    public string Timezone { get; init; } = "UTC";
}
