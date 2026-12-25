using System.Text.Json;
using AgentTeam.Core.Contracts;
using AgentTeam.Core.Models;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AgentTeam.Infrastructure.Azure.Database;

/// <summary>
/// Azure Database for PostgreSQL implementation of IDataStore using Npgsql.
/// Supports both Entra ID Managed Identity token authentication (DefaultAzureCredential)
/// and standard PostgreSQL connection strings.
/// </summary>
public sealed class AzurePostgresDataStore : IDataStore, IAsyncDisposable
{
    private static readonly TokenRequestContext PostgresTokenScope =
        new(["https://ossrdbms-aad.database.windows.net/.default"]);

    private readonly AzurePostgresOptions _options;
    private readonly Lazy<NpgsqlDataSource> _dataSource;

    public string ProviderName => "Azure Database for PostgreSQL";

    public AzurePostgresDataStore(IOptions<AzureResourceOptions> options)
    {
        _options = options.Value.Postgres;
        _dataSource = new Lazy<NpgsqlDataSource>(CreateDataSource);
    }

    private NpgsqlDataSource CreateDataSource()
    {
        if (string.IsNullOrWhiteSpace(_options.ConnectionString))
        {
            throw new InvalidOperationException(
                "AzureResources:Postgres:ConnectionString must be configured when using the Azure Database provider.");
        }

        return BuildDataSource(_options.ConnectionString, _options.UseManagedIdentity ? new DefaultAzureCredential() : null);
    }

    internal static NpgsqlDataSource BuildDataSource(string connectionString, TokenCredential? credential)
    {
        var builder = new NpgsqlDataSourceBuilder(connectionString);
        if (credential is not null)
        {
            builder.UsePeriodicPasswordProvider(
                async (_, ct) =>
                {
                    var token = await credential.GetTokenAsync(PostgresTokenScope, ct);
                    return token.Token;
                },
                TimeSpan.FromMinutes(45),
                TimeSpan.FromSeconds(10));
        }
        return builder.Build();
    }

    private NpgsqlDataSource DataSource => _dataSource.Value;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var cmd = DataSource.CreateCommand("""
            CREATE TABLE IF NOT EXISTS agents (
                id TEXT PRIMARY KEY,
                sort_ts TEXT NOT NULL,
                payload JSONB NOT NULL
            );

            CREATE TABLE IF NOT EXISTS agent_notebooks (
                id TEXT PRIMARY KEY REFERENCES agents(id) ON DELETE CASCADE,
                payload JSONB NOT NULL
            );

            CREATE TABLE IF NOT EXISTS runtimes (
                id TEXT PRIMARY KEY,
                sort_order INTEGER NOT NULL DEFAULT 0,
                payload JSONB NOT NULL
            );

            CREATE TABLE IF NOT EXISTS tasks (
                id TEXT PRIMARY KEY,
                created_at TEXT NOT NULL,
                payload JSONB NOT NULL
            );

            CREATE TABLE IF NOT EXISTS runs (
                id TEXT PRIMARY KEY,
                started_at TEXT NOT NULL,
                payload JSONB NOT NULL
            );

            CREATE INDEX IF NOT EXISTS runs_by_agent ON runs ((payload ->> 'agentId'), started_at DESC);

            CREATE TABLE IF NOT EXISTS schedules (
                id TEXT PRIMARY KEY,
                created_at TEXT NOT NULL,
                payload JSONB NOT NULL
            );

            CREATE TABLE IF NOT EXISTS audit_events (
                id TEXT PRIMARY KEY,
                timestamp TEXT NOT NULL,
                payload JSONB NOT NULL
            );
            """);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<WorkspaceSnapshot> GetSnapshotAsync(CancellationToken ct = default)
    {
        return new WorkspaceSnapshot
        {
            Agents = await GetAgentsAsync(ct),
            Runtimes = await GetRuntimesAsync(ct),
            Tasks = await GetTasksAsync(ct),
            Runs = await GetRunsAsync(ct),
            Schedules = await GetSchedulesAsync(ct),
            AuditEvents = await GetAuditEventsAsync(200, ct)
        };
    }

    // ---------- Agents ----------

    public Task<List<AgentDefinition>> GetAgentsAsync(CancellationToken ct = default)
        => QueryListAsync<AgentDefinition>("SELECT payload::text FROM agents ORDER BY sort_ts DESC;", ct);

    public Task<AgentDefinition?> GetAgentAsync(string id, CancellationToken ct = default)
        => QuerySingleAsync<AgentDefinition>("SELECT payload::text FROM agents WHERE id = @id;", id, ct);

    public Task UpsertAgentAsync(AgentDefinition agent, CancellationToken ct = default)
        => ExecuteUpsertAsync(
            "INSERT INTO agents (id, sort_ts, payload) VALUES (@id, @ts, @payload::jsonb) ON CONFLICT (id) DO UPDATE SET sort_ts = EXCLUDED.sort_ts, payload = EXCLUDED.payload;",
            agent.Id, agent.CreatedAt, agent, ct);

    public Task<bool> TryUpdateAgentAsync(AgentDefinition agent, CancellationToken ct) =>
        TryUpdateAsync("UPDATE agents SET payload = @payload::jsonb WHERE id = @id;", agent.Id, agent, null, ct);

    public Task<AgentNotebook?> GetNotebookAsync(string id, CancellationToken ct) =>
        QuerySingleAsync<AgentNotebook>("SELECT payload::text FROM agent_notebooks WHERE id = @id;", id, ct);

    public Task<bool> TrySaveNotebookAsync(string id, AgentNotebook notebook, string expectedRevision, CancellationToken ct) =>
        TryUpdateAsync(expectedRevision == ""
            ? "INSERT INTO agent_notebooks SELECT id, @payload::jsonb FROM agents WHERE id = @id ON CONFLICT(id) DO NOTHING;"
            : "UPDATE agent_notebooks SET payload = @payload::jsonb WHERE id = @id AND payload ->> 'revision' = @revision;",
            id, notebook, expectedRevision == "" ? null : expectedRevision, ct);

    public Task<List<MemorySource>> GetMemorySourcesAsync(string id, CancellationToken ct) =>
        QueryListAsync<MemorySource>("""
            SELECT jsonb_build_object('task', t.payload || '{"inputs":""}'::jsonb,
                'run', r.payload || '{"logs":[],"events":[]}'::jsonb)::text
            FROM runs r JOIN tasks t ON t.id = r.payload ->> 'taskId'
            WHERE r.payload ->> 'agentId' = @id AND t.payload ->> 'agentId' = @id
                AND r.payload ->> 'state' IN ('completed', 'blocked', 'failed', 'cancelled', 'interrupted')
            ORDER BY r.started_at DESC;
            """, ct, id);

    public async Task DeleteAgentAsync(string id, CancellationToken ct)
    {
        await using var conn = await DataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            DELETE FROM audit_events WHERE
                (payload ->> 'targetType' = 'agent' AND payload ->> 'targetId' = @id) OR
                (payload ->> 'targetType' = 'task' AND payload ->> 'targetId' IN (SELECT id FROM tasks WHERE payload ->> 'agentId' = @id)) OR
                (payload ->> 'targetType' = 'run' AND payload ->> 'targetId' IN (SELECT id FROM runs WHERE payload ->> 'agentId' = @id)) OR
                (payload ->> 'targetType' = 'schedule' AND payload ->> 'targetId' IN (SELECT id FROM schedules WHERE payload ->> 'agentId' = @id));
            DELETE FROM schedules WHERE payload ->> 'agentId' = @id;
            UPDATE schedules SET payload = payload - 'lastRunId'
                WHERE payload ->> 'lastRunId' IN (SELECT id FROM runs WHERE payload ->> 'agentId' = @id);
            DELETE FROM runs WHERE payload ->> 'agentId' = @id;
            DELETE FROM tasks WHERE payload ->> 'agentId' = @id;
            DELETE FROM agents WHERE id = @id;
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    // ---------- Runtimes ----------

    public Task<List<RuntimeInstance>> GetRuntimesAsync(CancellationToken ct = default)
        => QueryListAsync<RuntimeInstance>("SELECT payload::text FROM runtimes ORDER BY sort_order ASC, id ASC;", ct);

    public Task<RuntimeInstance?> GetRuntimeAsync(string id, CancellationToken ct = default)
        => QuerySingleAsync<RuntimeInstance>("SELECT payload::text FROM runtimes WHERE id = @id;", id, ct);

    public async Task UpsertRuntimeAsync(RuntimeInstance runtime, CancellationToken ct = default)
    {
        var sortOrder = runtime.IsMvpSupported ? 0 : 10;
        await using var cmd = DataSource.CreateCommand("""
            INSERT INTO runtimes (id, sort_order, payload) VALUES (@id, @order, @payload::jsonb)
            ON CONFLICT (id) DO UPDATE SET sort_order = EXCLUDED.sort_order, payload = EXCLUDED.payload;
            """);
        cmd.Parameters.AddWithValue("id", runtime.Id);
        cmd.Parameters.AddWithValue("order", sortOrder);
        cmd.Parameters.AddWithValue("payload", JsonSerializer.Serialize(runtime, DomainJson.Options));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteRuntimeAsync(string id, CancellationToken ct = default)
    {
        await using var cmd = DataSource.CreateCommand("DELETE FROM runtimes WHERE id = @id;");
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---------- Tasks ----------

    public Task<List<TaskRecord>> GetTasksAsync(CancellationToken ct = default)
        => QueryListAsync<TaskRecord>("SELECT payload::text FROM tasks ORDER BY created_at DESC;", ct);

    public Task<TaskRecord?> GetTaskAsync(string id, CancellationToken ct = default)
        => QuerySingleAsync<TaskRecord>("SELECT payload::text FROM tasks WHERE id = @id;", id, ct);

    public Task UpsertTaskAsync(TaskRecord task, CancellationToken ct = default)
        => ExecuteUpsertAsync(
            "INSERT INTO tasks (id, created_at, payload) VALUES (@id, @ts, @payload::jsonb) ON CONFLICT (id) DO UPDATE SET created_at = EXCLUDED.created_at, payload = EXCLUDED.payload;",
            task.Id, task.CreatedAt, task, ct);

    // ---------- Runs ----------

    public Task<List<RunRecord>> GetRunsAsync(CancellationToken ct = default)
        => QueryListAsync<RunRecord>("SELECT payload::text FROM runs ORDER BY started_at DESC;", ct);

    public Task<RunRecord?> GetRunAsync(string id, CancellationToken ct = default)
        => QuerySingleAsync<RunRecord>("SELECT payload::text FROM runs WHERE id = @id;", id, ct);

    public Task UpsertRunAsync(RunRecord run, CancellationToken ct = default)
        => ExecuteUpsertAsync(
            "INSERT INTO runs (id, started_at, payload) VALUES (@id, @ts, @payload::jsonb) ON CONFLICT (id) DO UPDATE SET started_at = EXCLUDED.started_at, payload = EXCLUDED.payload;",
            run.Id, run.StartedAt, run, ct);

    public Task<bool> TryUpdateRunAsync(RunRecord run, CancellationToken ct) =>
        TryUpdateAsync("UPDATE runs SET payload = @payload::jsonb WHERE id = @id;", run.Id, run, null, ct);

    // ---------- Paired dispatch ----------

    public async Task<bool> TryQueueAsync(TaskRecord task, RunRecord run, AgentDefinition agent,
        ScheduleRecord? previous, ScheduleRecord? advanced, CancellationToken ct)
    {
        await using var conn = await DataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var update = new NpgsqlCommand("""
            UPDATE agents SET payload = @payload::jsonb WHERE id = @id AND payload ->> 'currentTaskId' IS NULL
            AND payload ->> 'lifecycle' = 'active' AND (payload ->> 'currentVersion')::int = @version;
            """, conn, tx);
        update.Parameters.AddWithValue("payload", JsonSerializer.Serialize(agent, DomainJson.Options));
        update.Parameters.AddWithValue("id", agent.Id);
        update.Parameters.AddWithValue("version", agent.CurrentVersion);
        if (await update.ExecuteNonQueryAsync(ct) != 1) return false;
        if (previous != null && advanced != null)
        {
            update.Parameters.Clear();
            update.CommandText = "UPDATE schedules SET payload = @next::jsonb WHERE id = @id AND payload = @prev::jsonb;";
            update.Parameters.AddWithValue("next", JsonSerializer.Serialize(advanced, DomainJson.Options));
            update.Parameters.AddWithValue("prev", JsonSerializer.Serialize(previous, DomainJson.Options));
            update.Parameters.AddWithValue("id", previous.Id);
            if (await update.ExecuteNonQueryAsync(ct) != 1) return false;
        }
        await InsertAsync(conn, tx, "INSERT INTO tasks (id,created_at,payload) VALUES (@id,@ts,@payload::jsonb);", task.Id, task.CreatedAt, task, ct);
        await InsertAsync(conn, tx, "INSERT INTO runs (id,started_at,payload) VALUES (@id,@ts,@payload::jsonb);", run.Id, run.StartedAt, run, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public Task<List<RunRecord>> GetOpenDispatchesAsync(CancellationToken ct) =>
        QueryListAsync<RunRecord>("SELECT payload::text FROM runs WHERE payload ->> 'dispatch' IS NOT NULL AND payload ->> 'endedAt' IS NULL ORDER BY started_at;", ct);

    public Task<bool> TryUpdateDeviceAsync(RuntimeInstance device, string expectedRevision, CancellationToken ct) =>
        TryUpdateAsync("UPDATE runtimes SET payload = @payload::jsonb WHERE id = @id AND payload ->> 'revision' = @revision;",
            device.Id, device, expectedRevision, ct);

    public Task<bool> TryUpdateDispatchAsync(RunRecord run, string expectedRevision, CancellationToken ct) =>
        TryUpdateAsync("UPDATE runs SET payload = @payload::jsonb WHERE id = @id AND payload ->> 'revision' = @revision;",
            run.Id, run, expectedRevision, ct);

    private async Task<bool> TryUpdateAsync<T>(string sql, string id, T value, string? revision, CancellationToken ct)
    {
        await using var cmd = DataSource.CreateCommand(sql);
        cmd.Parameters.AddWithValue("payload", JsonSerializer.Serialize(value, DomainJson.Options));
        cmd.Parameters.AddWithValue("id", id);
        if (revision != null) cmd.Parameters.AddWithValue("revision", revision);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    // ---------- Schedules ----------

    public Task<List<ScheduleRecord>> GetSchedulesAsync(CancellationToken ct = default)
        => QueryListAsync<ScheduleRecord>("SELECT payload::text FROM schedules ORDER BY created_at DESC;", ct);

    public Task<ScheduleRecord?> GetScheduleAsync(string id, CancellationToken ct = default)
        => QuerySingleAsync<ScheduleRecord>("SELECT payload::text FROM schedules WHERE id = @id;", id, ct);

    public Task UpsertScheduleAsync(ScheduleRecord schedule, CancellationToken ct = default)
        => ExecuteUpsertAsync(
            "INSERT INTO schedules (id, created_at, payload) VALUES (@id, @ts, @payload::jsonb) ON CONFLICT (id) DO UPDATE SET created_at = EXCLUDED.created_at, payload = EXCLUDED.payload;",
            schedule.Id, schedule.CreatedAt, schedule, ct);

    public async Task DeleteScheduleAsync(string id, CancellationToken ct = default)
    {
        await using var cmd = DataSource.CreateCommand("DELETE FROM schedules WHERE id = @id;");
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---------- Audit ----------

    public async Task<List<AuditEvent>> GetAuditEventsAsync(int limit = 200, CancellationToken ct = default)
    {
        var results = new List<AuditEvent>();
        await using var cmd = DataSource.CreateCommand("SELECT payload::text FROM audit_events ORDER BY timestamp DESC LIMIT @limit;");
        cmd.Parameters.AddWithValue("limit", limit);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var item = JsonSerializer.Deserialize<AuditEvent>(reader.GetString(0), DomainJson.Options);
            if (item is not null) results.Add(item);
        }
        return results;
    }

    public Task AppendAuditEventAsync(AuditEvent auditEvent, CancellationToken ct = default)
        => ExecuteUpsertAsync(
            "INSERT INTO audit_events (id, timestamp, payload) VALUES (@id, @ts, @payload::jsonb) ON CONFLICT (id) DO NOTHING;",
            auditEvent.Id, auditEvent.Timestamp, auditEvent, ct);

    // ---------- Reset ----------

    public async Task ResetAllAsync(WorkspaceSnapshot seed, CancellationToken ct = default)
    {
        await using var conn = await DataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var clear = new NpgsqlCommand(
            "TRUNCATE TABLE agents, agent_notebooks, runtimes, tasks, runs, schedules, audit_events;", conn, tx))
        {
            await clear.ExecuteNonQueryAsync(ct);
        }

        foreach (var agent in seed.Agents)
            await InsertAsync(conn, tx, "INSERT INTO agents (id, sort_ts, payload) VALUES (@id, @ts, @payload::jsonb);", agent.Id, agent.CreatedAt, agent, ct);

        for (var i = 0; i < seed.Runtimes.Count; i++)
        {
            var rt = seed.Runtimes[i];
            await using var cmd = new NpgsqlCommand(
                "INSERT INTO runtimes (id, sort_order, payload) VALUES (@id, @order, @payload::jsonb);", conn, tx);
            cmd.Parameters.AddWithValue("id", rt.Id);
            cmd.Parameters.AddWithValue("order", rt.IsMvpSupported ? i : 10 + i);
            cmd.Parameters.AddWithValue("payload", JsonSerializer.Serialize(rt, DomainJson.Options));
            await cmd.ExecuteNonQueryAsync(ct);
        }

        foreach (var task in seed.Tasks)
            await InsertAsync(conn, tx, "INSERT INTO tasks (id, created_at, payload) VALUES (@id, @ts, @payload::jsonb);", task.Id, task.CreatedAt, task, ct);

        foreach (var run in seed.Runs)
            await InsertAsync(conn, tx, "INSERT INTO runs (id, started_at, payload) VALUES (@id, @ts, @payload::jsonb);", run.Id, run.StartedAt, run, ct);

        foreach (var sched in seed.Schedules)
            await InsertAsync(conn, tx, "INSERT INTO schedules (id, created_at, payload) VALUES (@id, @ts, @payload::jsonb);", sched.Id, sched.CreatedAt, sched, ct);

        foreach (var aud in seed.AuditEvents)
            await InsertAsync(conn, tx, "INSERT INTO audit_events (id, timestamp, payload) VALUES (@id, @ts, @payload::jsonb);", aud.Id, aud.Timestamp, aud, ct);

        await tx.CommitAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_dataSource.IsValueCreated)
        {
            await _dataSource.Value.DisposeAsync();
        }
    }

    // ---------- Helpers ----------

    private async Task<List<T>> QueryListAsync<T>(string sql, CancellationToken ct, string? id = null)
    {
        var results = new List<T>();
        await using var cmd = DataSource.CreateCommand(sql);
        if (id != null) cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var item = JsonSerializer.Deserialize<T>(reader.GetString(0), DomainJson.Options);
            if (item is not null) results.Add(item);
        }
        return results;
    }

    private async Task<T?> QuerySingleAsync<T>(string sql, string id, CancellationToken ct)
    {
        await using var cmd = DataSource.CreateCommand(sql);
        cmd.Parameters.AddWithValue("id", id);
        var raw = await cmd.ExecuteScalarAsync(ct) as string;
        return raw is null ? default : JsonSerializer.Deserialize<T>(raw, DomainJson.Options);
    }

    private async Task ExecuteUpsertAsync<T>(string sql, string id, string ts, T value, CancellationToken ct)
    {
        await using var cmd = DataSource.CreateCommand(sql);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("ts", ts);
        cmd.Parameters.AddWithValue("payload", JsonSerializer.Serialize(value, DomainJson.Options));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task InsertAsync<T>(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string sql,
        string id,
        string ts,
        T value,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("ts", ts);
        cmd.Parameters.AddWithValue("payload", JsonSerializer.Serialize(value, DomainJson.Options));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
