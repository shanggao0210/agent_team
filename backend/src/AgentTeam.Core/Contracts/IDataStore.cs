using AgentTeam.Core.Models;

namespace AgentTeam.Core.Contracts;

/// <summary>
/// Persistence abstraction implemented by Local SQLite and Azure Database for PostgreSQL.
/// </summary>
public interface IDataStore
{
    string ProviderName { get; }

    Task InitializeAsync(CancellationToken ct = default);
    Task<WorkspaceSnapshot> GetSnapshotAsync(CancellationToken ct = default);

    // Agents
    Task<List<AgentDefinition>> GetAgentsAsync(CancellationToken ct = default);
    Task<AgentDefinition?> GetAgentAsync(string id, CancellationToken ct = default);
    Task UpsertAgentAsync(AgentDefinition agent, CancellationToken ct = default);
    Task<bool> TryUpdateAgentAsync(AgentDefinition agent, CancellationToken ct);
    Task DeleteAgentAsync(string id, CancellationToken ct);
    Task<AgentNotebook?> GetNotebookAsync(string id, CancellationToken ct);
    Task<bool> TrySaveNotebookAsync(string id, AgentNotebook notebook, string expectedRevision, CancellationToken ct);
    Task<List<MemorySource>> GetMemorySourcesAsync(string id, CancellationToken ct);

    // Runtimes
    Task<List<RuntimeInstance>> GetRuntimesAsync(CancellationToken ct = default);
    Task<RuntimeInstance?> GetRuntimeAsync(string id, CancellationToken ct = default);
    Task UpsertRuntimeAsync(RuntimeInstance runtime, CancellationToken ct = default);
    Task DeleteRuntimeAsync(string id, CancellationToken ct = default);
    Task<bool> TryUpdateDeviceAsync(RuntimeInstance device, string expectedRevision, CancellationToken ct);

    // Tasks
    Task<List<TaskRecord>> GetTasksAsync(CancellationToken ct = default);
    Task<TaskRecord?> GetTaskAsync(string id, CancellationToken ct = default);
    Task UpsertTaskAsync(TaskRecord task, CancellationToken ct = default);

    // Runs
    Task<List<RunRecord>> GetRunsAsync(CancellationToken ct = default);
    Task<RunRecord?> GetRunAsync(string id, CancellationToken ct = default);
    Task UpsertRunAsync(RunRecord run, CancellationToken ct = default);
    Task<bool> TryUpdateRunAsync(RunRecord run, CancellationToken ct);
    Task<List<RunRecord>> GetOpenDispatchesAsync(CancellationToken ct);
    Task<bool> TryQueueAsync(TaskRecord task, RunRecord run, AgentDefinition agent,
        ScheduleRecord? previous, ScheduleRecord? advanced, CancellationToken ct);
    Task<bool> TryUpdateDispatchAsync(RunRecord run, string expectedRevision, CancellationToken ct);

    // Schedules
    Task<List<ScheduleRecord>> GetSchedulesAsync(CancellationToken ct = default);
    Task<ScheduleRecord?> GetScheduleAsync(string id, CancellationToken ct = default);
    Task UpsertScheduleAsync(ScheduleRecord schedule, CancellationToken ct = default);
    Task DeleteScheduleAsync(string id, CancellationToken ct = default);

    // Audit Events
    Task<List<AuditEvent>> GetAuditEventsAsync(int limit = 200, CancellationToken ct = default);
    Task AppendAuditEventAsync(AuditEvent auditEvent, CancellationToken ct = default);

    // Reset & Seed
    Task ResetAllAsync(WorkspaceSnapshot seed, CancellationToken ct = default);
}
