namespace AgentTeam.Infrastructure.Azure;

public sealed class AzureResourceOptions
{
    public const string SectionName = "AzureResources";

    public AzurePostgresOptions Postgres { get; set; } = new();
    public AzureBlobStorageOptions BlobStorage { get; set; } = new();
    public AzureKeyVaultOptions KeyVault { get; set; } = new();
    public AzureServiceBusOptions ServiceBus { get; set; } = new();
}

public sealed class AzurePostgresOptions
{
    /// <summary>
    /// Standard Npgsql connection string (e.g., Host=myserver.postgres.database.azure.com;Database=agentteam;Username=...;SSL Mode=Require).
    /// When UseManagedIdentity is true, Password is omitted and Entra ID access tokens are acquired via DefaultAzureCredential.
    /// </summary>
    public string ConnectionString { get; set; } = "";
    public bool UseManagedIdentity { get; set; } = true;
}

public sealed class AzureBlobStorageOptions
{
    /// <summary>
    /// Storage account blob endpoint URI for Managed Identity auth (e.g., https://myaccount.blob.core.windows.net).
    /// </summary>
    public string ServiceUri { get; set; } = "";
    /// <summary>
    /// Optional connection string alternative (e.g., for Azurite or SAS/key access).
    /// </summary>
    public string ConnectionString { get; set; } = "";
    public string ContainerName { get; set; } = "agent-team-artifacts";
}

public sealed class AzureKeyVaultOptions
{
    /// <summary>
    /// Key Vault URI (e.g., https://my-agent-team-kv.vault.azure.net/).
    /// Authenticated via DefaultAzureCredential (Managed Identity in Azure, az login locally).
    /// </summary>
    public string VaultUri { get; set; } = "";
}

public sealed class AzureServiceBusOptions
{
    /// <summary>
    /// Fully qualified Service Bus namespace for Managed Identity auth (e.g., my-agent-team.servicebus.windows.net).
    /// </summary>
    public string FullyQualifiedNamespace { get; set; } = "";
    /// <summary>
    /// Optional connection string alternative.
    /// </summary>
    public string ConnectionString { get; set; } = "";
    public string TopicName { get; set; } = "agent-team-events";
    public string SubscriptionName { get; set; } = "web-bff";
}
