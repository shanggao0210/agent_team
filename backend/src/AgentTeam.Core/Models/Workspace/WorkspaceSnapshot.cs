namespace AgentTeam.Core.Models;

public sealed record WorkspaceSnapshot
{
    public required List<AgentDefinition> Agents { get; init; }
    public required List<RuntimeInstance> Runtimes { get; init; }
    public required List<TaskRecord> Tasks { get; init; }
    public required List<RunRecord> Runs { get; init; }
    public required List<ScheduleRecord> Schedules { get; init; }
    public required List<AuditEvent> AuditEvents { get; init; }
}

public sealed record ProviderStatusInfo
{
    public required string DefaultMode { get; init; }
    public required string Database { get; init; }
    public required string Storage { get; init; }
    public required string Secrets { get; init; }
    public required string EventBus { get; init; }
    public required string RunnerExecutionMode { get; init; }
}

public sealed record DomainNotification(
    string Kind, // state_changed | run_updated | event_appended
    string? EntityId,
    string Timestamp
);
