namespace AgentTeam.Core.Models;

public sealed record CancelRunResult
{
    public required bool Ok { get; init; }
    public required string Message { get; init; }
}

public sealed record RateRunRequest
{
    public required int Rating { get; init; }
    public string? Feedback { get; init; }
}
