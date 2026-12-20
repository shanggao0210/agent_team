using Azure.Identity;
using Npgsql;

namespace AgentTeam.Infrastructure.Azure.Database;

public static class AzurePostgresBootstrap
{
    public static async Task RunAsync()
    {
        var clientId = RequiredId("AZURE_CLIENT_ID");
        var principalId = RequiredId("API_PRINCIPAL_ID");
        var credential = new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(clientId));
        var settings = new NpgsqlConnectionStringBuilder
        {
            Host = Required("POSTGRES_HOST"),
            Username = Required("POSTGRES_ADMIN"),
            Database = "postgres",
            SslMode = SslMode.VerifyFull,
            Pooling = false
        };

        // The Entra principal functions are available in postgres, not the application database.
        await using var admin = AzurePostgresDataStore.BuildDataSource(settings.ConnectionString, credential);
        await using var connection = await admin.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var create = new NpgsqlCommand("""
            SELECT pg_catalog.pgaadauth_create_principal_with_oid('agentteam_api', $1, 'service', false, false)
            WHERE NOT EXISTS (SELECT FROM pg_catalog.pg_roles WHERE rolname = 'agentteam_api')
            """, connection, transaction);
        create.Parameters.AddWithValue(principalId);
        await create.ExecuteNonQueryAsync();

        await using var verify = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT FROM pg_catalog.pgaadauth_list_principals(false)
                    AS p(role_name, principal_type, object_id, tenant_id, is_mfa, is_admin)
                WHERE role_name = 'agentteam_api' AND principal_type = 'service'
                    AND object_id = $1 AND is_admin = 0
            )
            """, connection, transaction);
        verify.Parameters.AddWithValue(principalId);
        if (await verify.ExecuteScalarAsync() is not true)
        {
            throw new InvalidOperationException("agentteam_api is not mapped to the expected non-admin managed identity.");
        }

        await using var connect = new NpgsqlCommand("GRANT CONNECT ON DATABASE agentteam TO agentteam_api", connection, transaction);
        await connect.ExecuteNonQueryAsync();
        await transaction.CommitAsync();

        settings.Database = "agentteam";
        await using var workspace = AzurePostgresDataStore.BuildDataSource(settings.ConnectionString, credential);
        await using var schema = workspace.CreateCommand("GRANT USAGE, CREATE ON SCHEMA public TO agentteam_api");
        await schema.ExecuteNonQueryAsync();
        Console.WriteLine("Verified the API managed identity and granted database access.");
    }

    private static string Required(string key) =>
        Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Database initialization requires {key}.");

    private static string RequiredId(string key) =>
        Guid.TryParse(Required(key), out var id) && id != Guid.Empty
            ? id.ToString("D")
            : throw new InvalidOperationException($"Database initialization requires a valid {key}.");
}
