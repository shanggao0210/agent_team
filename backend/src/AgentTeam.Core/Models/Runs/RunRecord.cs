namespace AgentTeam.Core.Models;

public sealed record RunEvent
{
    public required string Id { get; init; }
    public required string RunId { get; init; }
    public required int Sequence { get; init; }
    public required string Timestamp { get; init; }
    public required string Type { get; init; } // queued | started | step_started | message | tool_called | artifact_created | blocked | completed | failed | cancelled
    public required string Actor { get; init; }
    public required string Summary { get; init; }
    public required Dictionary<string, object?> RawPayload { get; init; }
}

public sealed record ArtifactRecord
{
    public required string Id { get; init; }
    public required string RunId { get; init; }
    public required string Name { get; init; }
    public required string MimeType { get; init; }
    public required long SizeBytes { get; init; }
    public required string CreatedAt { get; init; }
    public string? StorageKey { get; init; }
    public required string Content { get; init; }
}

public sealed record RunRecord
{
    public required string Id { get; init; }
    public required string TaskId { get; init; }
    public required string AgentId { get; init; }
    public required int AgentVersion { get; init; }
    public required string RuntimeId { get; init; }
    public required string RuntimeType { get; init; }
    public required string State { get; init; } // queued | running | waiting | cancelling | completed | blocked | failed | cancelled | interrupted
    public static bool IsTerminal(string state) => state is "completed" or "blocked" or "failed" or "cancelled" or "interrupted";
    public Dispatch? Dispatch { get; init; }
    public string? Revision { get; init; }
    public required string StartedAt { get; init; }
    public string? EndedAt { get; init; }
    public string? ErrorMessage { get; init; }
    public string? Output { get; init; }
    public string? AttentionNote { get; init; }
    public bool StandupResultRead { get; init; }
    public bool StandupFollowUpRead { get; init; }
    public string? StandupActivityRead { get; init; }
    public required List<string> Logs { get; init; }
    public required List<RunEvent> Events { get; init; }
    public required List<ArtifactRecord> Artifacts { get; init; }
    public string? CancelRequestedAt { get; init; }
    public int? ManagerRating { get; init; }
    public string? ReviewedAt { get; init; }
    public string? ManagerFeedback { get; init; }
    public MemoryUse[]? MemoryUsed { get; init; }
    public string? RetryOf { get; init; }
    public string[]? PassedChecks { get; init; }
}
