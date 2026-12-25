namespace AgentTeam.Core.Models;

public sealed record ScheduleRecord
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Objective { get; init; }
    public required string Inputs { get; init; }
    public string? Workspace { get; init; }
    public string? DelegatedReport { get; init; }
    public string[]? Repositories { get; init; }
    public string? RepositoryBinding { get; init; }
    public required string AgentId { get; init; }
    public required string RuntimeId { get; init; }
    public required string Priority { get; init; }
    public required string Frequency { get; init; } // once | daily | weekly | hourly
    public int? DayOfWeek { get; init; } // Weekly only, Sunday = 0
    public required string RunAt { get; init; }
    public required string Timezone { get; init; }
    public required bool Enabled { get; init; }
    public required string NextOccurrenceAt { get; init; }
    public string? LastRunId { get; init; }
    public string? LastTriggeredAt { get; init; }
    public required string CreatedAt { get; init; }
}
