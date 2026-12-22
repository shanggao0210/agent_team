namespace AgentTeam.Core.Models;

public sealed record AgentVersion
{
    public required int Version { get; init; }
    public required string CreatedAt { get; init; }
    public required string Summary { get; init; }
    public required string Name { get; init; }
    public required string Role { get; init; }
    public required string Instructions { get; init; }
    public required List<string> AllowedTools { get; init; }
    public required string RuntimeType { get; init; }
    public string? DefaultRuntimeId { get; init; }
}

public sealed record CoachingNote
{
    public required string Id { get; init; }
    public required string CreatedAt { get; init; }
    public required string Category { get; init; } // praise | coaching | goal
    public required string Text { get; init; }
}

public sealed record AgentDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string AvatarInitials { get; init; }
    public string? AvatarStyle { get; init; }
    public required string AccentColor { get; init; }
    public required string Role { get; init; }
    public string? TeamGroup { get; init; }
    public string? Tagline { get; init; }
    public required string Instructions { get; init; }
    public required List<string> AllowedTools { get; init; }
    public required string RuntimeType { get; init; } // local_pc | devbox | hosted_simulator | agenthive | scout
    public required string DefaultRuntimeId { get; init; }
    public required string Lifecycle { get; init; } // draft | active | paused | archived
    public required string ExecutionState { get; init; } // idle | running | waiting | blocked | failed
    public string? CurrentTaskId { get; init; }
    public string? LastRunId { get; init; }
    public string? LastActivityAt { get; init; }
    public required int CurrentVersion { get; init; }
    public required List<AgentVersion> Versions { get; init; }
    public List<CoachingNote>? CoachingNotes { get; init; }
    public required string CreatedAt { get; init; }
    public required string UpdatedAt { get; init; }
}
