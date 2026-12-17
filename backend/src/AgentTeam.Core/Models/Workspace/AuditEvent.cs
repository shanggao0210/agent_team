namespace AgentTeam.Core.Models;

public sealed record AuditEvent
{
    public required string Id { get; init; }
    public required string Timestamp { get; init; }
    public required string Actor { get; init; }
    public required string Action { get; init; }
    public required string TargetType { get; init; } // agent | task | run | schedule | runtime
    public required string TargetId { get; init; }
    public required string Details { get; init; }
}
