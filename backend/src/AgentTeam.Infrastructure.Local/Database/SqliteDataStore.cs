using System.Text.Json;
using AgentTeam.Core.Contracts;
using AgentTeam.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace AgentTeam.Infrastructure.Local.Database;

/// <summary>
/// Local SQLite implementation of IDataStore.
/// Persists all agents, runtimes, tasks, runs, schedules, and audit logs durably on local disk.
/// </summary>
public sealed class SqliteDataStore : IDataStore
{
    private readonly string _connectionString;
    private readonly string _dbPath;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public string ProviderName => $"Local SQLite ({Path.GetFileName(_dbPath)})";

    public SqliteDataStore(IOptions<LocalResourceOptions> options)
    {
        var opts = options.Value;
        Directory.CreateDirectory(opts.GetResolvedDataDirectory());
        _dbPath = opts.GetSqlitePath();
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            ForeignKeys = true,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        return conn;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;

                CREATE TABLE IF NOT EXISTS agents (
                    id TEXT PRIMARY KEY,
                    sort_ts TEXT NOT NULL,
                    payload TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS agent_notebooks (
                    id TEXT PRIMARY KEY REFERENCES agents(id) ON DELETE CASCADE,
                    payload TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS runtimes (
                    id TEXT PRIMARY KEY,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    payload TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS tasks (
                    id TEXT PRIMARY KEY,
                    created_at TEXT NOT NULL,
                    payload TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS runs (
                    id TEXT PRIMARY KEY,
                    started_at TEXT NOT NULL,
                    payload TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS runs_by_agent ON runs ((payload ->> 'agentId'), started_at DESC);

                CREATE TABLE IF NOT EXISTS schedules (
                    id TEXT PRIMARY KEY,
                    created_at TEXT NOT NULL,
                    payload TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS audit_events (
                    id TEXT PRIMARY KEY,
                    timestamp TEXT NOT NULL,
                    payload TEXT NOT NULL
                );
                """;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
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
        => QueryListAsync<AgentDefinition>("SELECT payload FROM agents ORDER BY sort_ts DESC;", ct);

    public Task<AgentDefinition?> GetAgentAsync(string id, CancellationToken ct = default)
        => QuerySingleAsync<AgentDefinition>("SELECT payload FROM agents WHERE id = $id;", id, ct);

    public Task UpsertAgentAsync(AgentDefinition agent, CancellationToken ct = default)
        => ExecuteUpsertAsync(
            "INSERT INTO agents (id, sort_ts, payload) VALUES ($id, $ts, $payload) ON CONFLICT(id) DO UPDATE SET sort_ts = excluded.sort_ts, payload = excluded.payload;",
            agent.Id, agent.CreatedAt, agent, ct);

    public Task<bool> TryUpdateAgentAsync(AgentDefinition agent, CancellationToken ct) =>
        TryUpdateAsync("UPDATE agents SET payload = $payload WHERE id = $id;", agent.Id, agent, null, ct);

    public Task<AgentNotebook?> GetNotebookAsync(string id, CancellationToken ct) =>
        QuerySingleAsync<AgentNotebook>("SELECT payload FROM agent_notebooks WHERE id = $id;", id, ct);

    public Task<bool> TrySaveNotebookAsync(string id, AgentNotebook notebook, string expectedRevision, CancellationToken ct) =>
        TryUpdateAsync(expectedRevision == ""
            ? "INSERT INTO agent_notebooks SELECT id, $payload FROM agents WHERE id = $id ON CONFLICT(id) DO NOTHING;"
            : "UPDATE agent_notebooks SET payload = $payload WHERE id = $id AND payload ->> 'revision' = $revision;",
            id, notebook, expectedRevision == "" ? null : expectedRevision, ct);

    public Task<List<MemorySource>> GetMemorySourcesAsync(string id, CancellationToken ct) =>
        QueryListAsync<MemorySource>("""
            SELECT json_object('task', json_set(t.payload, '$.inputs', ''),
                'run', json_set(r.payload, '$.logs', json('[]'), '$.events', json('[]')))
            FROM runs r JOIN tasks t ON t.id = r.payload ->> 'taskId'
            WHERE r.payload ->> 'agentId' = $id AND t.payload ->> 'agentId' = $id
                AND r.payload ->> 'state' IN ('completed', 'blocked', 'failed', 'cancelled', 'interrupted')
            ORDER BY r.started_at DESC;
            """, ct, id);

    public async Task DeleteAgentAsync(string id, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                DELETE FROM audit_events WHERE
                    (payload ->> 'targetType' = 'agent' AND payload ->> 'targetId' = $id) OR
                    (payload ->> 'targetType' = 'task' AND payload ->> 'targetId' IN (SELECT id FROM tasks WHERE payload ->> 'agentId' = $id)) OR
                    (payload ->> 'targetType' = 'run' AND payload ->> 'targetId' IN (SELECT id FROM runs WHERE payload ->> 'agentId' = $id)) OR
                    (payload ->> 'targetType' = 'schedule' AND payload ->> 'targetId' IN (SELECT id FROM schedules WHERE payload ->> 'agentId' = $id));
                DELETE FROM schedules WHERE payload ->> 'agentId' = $id;
                UPDATE schedules SET payload = json_remove(payload, '$.lastRunId')
                    WHERE payload ->> 'lastRunId' IN (SELECT id FROM runs WHERE payload ->> 'agentId' = $id);
                DELETE FROM runs WHERE payload ->> 'agentId' = $id;
                DELETE FROM tasks WHERE payload ->> 'agentId' = $id;
                DELETE FROM agents WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }
        finally { _writeLock.Release(); }
    }

    // ---------- Runtimes ----------

    public Task<List<RuntimeInstance>> GetRuntimesAsync(CancellationToken ct = default)
        => QueryListAsync<RuntimeInstance>("SELECT payload FROM runtimes ORDER BY sort_order ASC, rowid ASC;", ct);

    public Task<RuntimeInstance?> GetRuntimeAsync(string id, CancellationToken ct = default)
        => QuerySingleAsync<RuntimeInstance>("SELECT payload FROM runtimes WHERE id = $id;", id, ct);

    public async Task UpsertRuntimeAsync(RuntimeInstance runtime, CancellationToken ct = default)
    {
        var sortOrder = runtime.IsMvpSupported ? 0 : 10;
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO runtimes (id, sort_order, payload) VALUES ($id, $order, $payload)
                ON CONFLICT(id) DO UPDATE SET sort_order = excluded.sort_order, payload = excluded.payload;
                """;
            cmd.Parameters.AddWithValue("$id", runtime.Id);
            cmd.Parameters.AddWithValue("$order", sortOrder);
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(runtime, DomainJson.Options));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task DeleteRuntimeAsync(string id, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM runtimes WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // ---------- Tasks ----------

    public Task<List<TaskRecord>> GetTasksAsync(CancellationToken ct = default)
        => QueryListAsync<TaskRecord>("SELECT payload FROM tasks ORDER BY created_at DESC;", ct);

    public Task<TaskRecord?> GetTaskAsync(string id, CancellationToken ct = default)
        => QuerySingleAsync<TaskRecord>("SELECT payload FROM tasks WHERE id = $id;", id, ct);

    public Task UpsertTaskAsync(TaskRecord task, CancellationToken ct = default)
        => ExecuteUpsertAsync(
            "INSERT INTO tasks (id, created_at, payload) VALUES ($id, $ts, $payload) ON CONFLICT(id) DO UPDATE SET created_at = excluded.created_at, payload = excluded.payload;",
            task.Id, task.CreatedAt, task, ct);

    // ---------- Runs ----------

    public Task<List<RunRecord>> GetRunsAsync(CancellationToken ct = default)
        => QueryListAsync<RunRecord>("SELECT payload FROM runs ORDER BY started_at DESC;", ct);

    public Task<RunRecord?> GetRunAsync(string id, CancellationToken ct = default)
        => QuerySingleAsync<RunRecord>("SELECT payload FROM runs WHERE id = $id;", id, ct);

    public Task UpsertRunAsync(RunRecord run, CancellationToken ct = default)
        => ExecuteUpsertAsync(
            "INSERT INTO runs (id, started_at, payload) VALUES ($id, $ts, $payload) ON CONFLICT(id) DO UPDATE SET started_at = excluded.started_at, payload = excluded.payload;",
            run.Id, run.StartedAt, run, ct);

    public Task<bool> TryUpdateRunAsync(RunRecord run, CancellationToken ct) =>
        TryUpdateAsync("UPDATE runs SET payload = $payload WHERE id = $id;", run.Id, run, null, ct);

    // ---------- Paired dispatch ----------

    public async Task<bool> TryQueueAsync(TaskRecord task, RunRecord run, AgentDefinition agent,
        ScheduleRecord? previous, ScheduleRecord? advanced, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
            await using var update = conn.CreateCommand();
            update.Transaction = tx;
            update.CommandText = """
                UPDATE agents SET payload = $payload WHERE id = $id AND payload ->> 'currentTaskId' IS NULL
                AND payload ->> 'lifecycle' = 'active' AND payload ->> 'currentVersion' = $version;
                """;
            update.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(agent, DomainJson.Options));
            update.Parameters.AddWithValue("$id", agent.Id);
            update.Parameters.AddWithValue("$version", agent.CurrentVersion);
            if (await update.ExecuteNonQueryAsync(ct) != 1) return false;
            if (previous != null && advanced != null)
            {
                update.Parameters.Clear();
                update.CommandText = "UPDATE schedules SET payload = $next WHERE id = $id AND payload = $prev;";
                update.Parameters.AddWithValue("$next", JsonSerializer.Serialize(advanced, DomainJson.Options));
                update.Parameters.AddWithValue("$prev", JsonSerializer.Serialize(previous, DomainJson.Options));
                update.Parameters.AddWithValue("$id", previous.Id);
                if (await update.ExecuteNonQueryAsync(ct) != 1) return false;
            }
            await InsertRowAsync(conn, tx, "INSERT INTO tasks (id,created_at,payload) VALUES ($id,$ts,$payload);", task.Id, task.CreatedAt, task, ct);
            await InsertRowAsync(conn, tx, "INSERT INTO runs (id,started_at,payload) VALUES ($id,$ts,$payload);", run.Id, run.StartedAt, run, ct);
            await tx.CommitAsync(ct);
            return true;
        }
        finally { _writeLock.Release(); }
    }

    public Task<List<RunRecord>> GetOpenDispatchesAsync(CancellationToken ct) =>
        QueryListAsync<RunRecord>("SELECT payload FROM runs WHERE payload ->> 'dispatch' IS NOT NULL AND payload ->> 'endedAt' IS NULL ORDER BY started_at;", ct);

    public Task<bool> TryUpdateDeviceAsync(RuntimeInstance device, string expectedRevision, CancellationToken ct) =>
        TryUpdateAsync("UPDATE runtimes SET payload = $payload WHERE id = $id AND payload ->> 'revision' = $revision;",
            device.Id, device, expectedRevision, ct);

    public Task<bool> TryUpdateDispatchAsync(RunRecord run, string expectedRevision, CancellationToken ct) =>
        TryUpdateAsync("UPDATE runs SET payload = $payload WHERE id = $id AND payload ->> 'revision' = $revision;",
            run.Id, run, expectedRevision, ct);

    private async Task<bool> TryUpdateAsync<T>(string sql, string id, T value, string? revision, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(value, DomainJson.Options));
            cmd.Parameters.AddWithValue("$id", id);
            if (revision != null) cmd.Parameters.AddWithValue("$revision", revision);
            return await cmd.ExecuteNonQueryAsync(ct) == 1;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // ---------- Schedules ----------

    public Task<List<ScheduleRecord>> GetSchedulesAsync(CancellationToken ct = default)
        => QueryListAsync<ScheduleRecord>("SELECT payload FROM schedules ORDER BY created_at DESC;", ct);

    public Task<ScheduleRecord?> GetScheduleAsync(string id, CancellationToken ct = default)
        => QuerySingleAsync<ScheduleRecord>("SELECT payload FROM schedules WHERE id = $id;", id, ct);

    public Task UpsertScheduleAsync(ScheduleRecord schedule, CancellationToken ct = default)
        => ExecuteUpsertAsync(
            "INSERT INTO schedules (id, created_at, payload) VALUES ($id, $ts, $payload) ON CONFLICT(id) DO UPDATE SET created_at = excluded.created_at, payload = excluded.payload;",
            schedule.Id, schedule.CreatedAt, schedule, ct);

    public async Task DeleteScheduleAsync(string id, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM schedules WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // ---------- Audit ----------

    public async Task<List<AuditEvent>> GetAuditEventsAsync(int limit = 200, CancellationToken ct = default)
    {
        var results = new List<AuditEvent>();
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT payload FROM audit_events ORDER BY timestamp DESC LIMIT $limit;";
        cmd.Parameters.AddWithValue("$limit", limit);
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
            "INSERT INTO audit_events (id, timestamp, payload) VALUES ($id, $ts, $payload) ON CONFLICT(id) DO NOTHING;",
            auditEvent.Id, auditEvent.Timestamp, auditEvent, ct);

    // ---------- Reset ----------

    public async Task ResetAllAsync(WorkspaceSnapshot seed, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

            await using (var clear = conn.CreateCommand())
            {
                clear.Transaction = tx;
                clear.CommandText = """
                    DELETE FROM agents;
                    DELETE FROM runtimes;
                    DELETE FROM tasks;
                    DELETE FROM runs;
                    DELETE FROM schedules;
                    DELETE FROM audit_events;
                    """;
                await clear.ExecuteNonQueryAsync(ct);
            }

            foreach (var agent in seed.Agents)
                await InsertRowAsync(conn, tx, "INSERT INTO agents (id, sort_ts, payload) VALUES ($id, $ts, $payload);", agent.Id, agent.CreatedAt, agent, ct);

            for (var i = 0; i < seed.Runtimes.Count; i++)
            {
                var rt = seed.Runtimes[i];
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO runtimes (id, sort_order, payload) VALUES ($id, $order, $payload);";
                cmd.Parameters.AddWithValue("$id", rt.Id);
                cmd.Parameters.AddWithValue("$order", rt.IsMvpSupported ? i : 10 + i);
                cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(rt, DomainJson.Options));
                await cmd.ExecuteNonQueryAsync(ct);
            }

            foreach (var task in seed.Tasks)
                await InsertRowAsync(conn, tx, "INSERT INTO tasks (id, created_at, payload) VALUES ($id, $ts, $payload);", task.Id, task.CreatedAt, task, ct);

            foreach (var run in seed.Runs)
                await InsertRowAsync(conn, tx, "INSERT INTO runs (id, started_at, payload) VALUES ($id, $ts, $payload);", run.Id, run.StartedAt, run, ct);

            foreach (var sched in seed.Schedules)
                await InsertRowAsync(conn, tx, "INSERT INTO schedules (id, created_at, payload) VALUES ($id, $ts, $payload);", sched.Id, sched.CreatedAt, sched, ct);

            foreach (var aud in seed.AuditEvents)
                await InsertRowAsync(conn, tx, "INSERT INTO audit_events (id, timestamp, payload) VALUES ($id, $ts, $payload);", aud.Id, aud.Timestamp, aud, ct);

            await tx.CommitAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // ---------- Internal SQL helpers ----------

    private async Task<List<T>> QueryListAsync<T>(string sql, CancellationToken ct, string? id = null)
    {
        var results = new List<T>();
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (id != null) cmd.Parameters.AddWithValue("$id", id);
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
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$id", id);
        var raw = await cmd.ExecuteScalarAsync(ct) as string;
        return raw is null ? default : JsonSerializer.Deserialize<T>(raw, DomainJson.Options);
    }

    private async Task ExecuteUpsertAsync<T>(string sql, string id, string ts, T value, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$ts", ts);
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(value, DomainJson.Options));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static async Task InsertRowAsync<T>(
        SqliteConnection conn,
        SqliteTransaction tx,
        string sql,
        string id,
        string ts,
        T value,
        CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$ts", ts);
        cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(value, DomainJson.Options));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
