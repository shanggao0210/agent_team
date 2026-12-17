using AgentTeam.Api;
using AgentTeam.Core.Contracts;
using AgentTeam.Infrastructure.Azure.Database;
using AgentTeam.Infrastructure.Azure.EventBus;
using AgentTeam.Infrastructure.Azure.Secrets;
using AgentTeam.Infrastructure.Azure.Storage;
using AgentTeam.Infrastructure.Local.Database;
using AgentTeam.Infrastructure.Local.EventBus;
using AgentTeam.Infrastructure.Local.Secrets;
using AgentTeam.Infrastructure.Local.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AgentTeam.Tests;

public sealed class ProviderSwitchingTests
{
    private static ServiceProvider BuildProvider(Dictionary<string, string?> configValues)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(configValues)
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddConfiguredResourceProviders(config);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Mode_Local_Binds_All_Local_Providers()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"at-switch-{Guid.NewGuid():N}");
        try
        {
            using var sp = BuildProvider(new Dictionary<string, string?>
            {
                ["Resources:Mode"] = "Local",
                ["LocalResources:DataDirectory"] = tempDir
            });

            Assert.IsType<SqliteDataStore>(sp.GetRequiredService<IDataStore>());
            Assert.IsType<LocalFileArtifactStorage>(sp.GetRequiredService<IArtifactStorage>());
            Assert.IsType<LocalFileSecretProvider>(sp.GetRequiredService<ISecretProvider>());
            Assert.IsType<InMemoryEventBus>(sp.GetRequiredService<IEventBus>());
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Mode_Azure_Binds_All_Azure_Providers()
    {
        await using var sp = BuildProvider(new Dictionary<string, string?>
        {
            ["Resources:Mode"] = "Azure",
            ["AzureResources:Postgres:ConnectionString"] = "Host=test.postgres.database.azure.com;Database=agentteam",
            ["AzureResources:BlobStorage:ServiceUri"] = "https://test.blob.core.windows.net",
            ["AzureResources:KeyVault:VaultUri"] = "https://test.vault.azure.net/",
            ["AzureResources:ServiceBus:FullyQualifiedNamespace"] = "test.servicebus.windows.net"
        });

        Assert.IsType<AzurePostgresDataStore>(sp.GetRequiredService<IDataStore>());
        Assert.IsType<AzureBlobArtifactStorage>(sp.GetRequiredService<IArtifactStorage>());
        Assert.IsType<AzureKeyVaultSecretProvider>(sp.GetRequiredService<ISecretProvider>());
        Assert.IsType<AzureServiceBusEventBus>(sp.GetRequiredService<IEventBus>());
    }

    [Fact]
    public void PerResource_Override_Allows_Mixing_Local_And_Azure_Providers()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"at-mix-{Guid.NewGuid():N}");
        try
        {
            using var sp = BuildProvider(new Dictionary<string, string?>
            {
                ["Resources:Mode"] = "Local",
                ["Resources:Storage"] = "Azure",
                ["LocalResources:DataDirectory"] = tempDir,
                ["AzureResources:BlobStorage:ServiceUri"] = "https://test.blob.core.windows.net"
            });

            Assert.IsType<SqliteDataStore>(sp.GetRequiredService<IDataStore>());
            Assert.IsType<AzureBlobArtifactStorage>(sp.GetRequiredService<IArtifactStorage>());
            Assert.IsType<LocalFileSecretProvider>(sp.GetRequiredService<ISecretProvider>());
            Assert.IsType<InMemoryEventBus>(sp.GetRequiredService<IEventBus>());
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
