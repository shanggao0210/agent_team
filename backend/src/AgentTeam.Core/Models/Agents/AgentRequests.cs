namespace AgentTeam.Core.Models;

public enum DeleteAgentResult { Deleted, NotFound, Busy, ArtifactCleanupFailed }

public sealed record CreateAgentRequest
{
    public required string Name { get; init; }
    public required string Role { get; init; }
    public string? TeamGroup { get; init; }
    public string? Tagline { get; init; }
    public required string Instructions { get; init; }
    public required List<string> AllowedTools { get; init; }
    public string RuntimeType { get; init; } = "local_pc";
    public required string DefaultRuntimeId { get; init; }
    public string AccentColor { get; init; } = "#2563eb";
    public string? AvatarStyle { get; init; }
    public string Lifecycle { get; init; } = "draft"; // draft | active
}

public sealed record UpdateAgentRequest
{
    public required string Name { get; init; }
    public required string Role { get; init; }
    public required string Instructions { get; init; }
    public required List<string> AllowedTools { get; init; }
    public required string DefaultRuntimeId { get; init; }
    public string Summary { get; init; } = "";
}

public sealed record SetLifecycleRequest
{
    public required string Lifecycle { get; init; }
}

public sealed record RollbackVersionRequest
{
    public required int TargetVersion { get; init; }
}

public sealed record TestAgentConfigRequest
{
    public required string RuntimeId { get; init; }
    public required List<string> AllowedTools { get; init; }
    public required string AgentName { get; init; }
}

public sealed record TestAgentConfigResult
{
    public required bool Ok { get; init; }
    public required string CheckedAt { get; init; }
    public required string RuntimeName { get; init; }
    public required string Summary { get; init; }
    public required List<string> Details { get; init; }
}

public sealed record AddCoachingNoteRequest
{
    public required string Category { get; init; } // praise | coaching | goal
    public required string Text { get; init; }
}
