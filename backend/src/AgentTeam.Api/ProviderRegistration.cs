using AgentTeam.Core.Options;
using AgentTeam.Infrastructure.Azure;
using AgentTeam.Infrastructure.Local;

namespace AgentTeam.Api;

/// <summary>
/// Central composition switchboard that binds each resource contract (Database, Artifact Storage,
/// Secrets, Event Bus) to either the Local implementation or the Azure implementation based on configuration.
/// </summary>
public static class ProviderRegistration
{
    public static IServiceCollection AddConfiguredResourceProviders(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<ResourceProviderOptions>(configuration.GetSection(ResourceProviderOptions.SectionName));
        services.Configure<RunnerOptions>(configuration.GetSection(RunnerOptions.SectionName));
        services.ConfigureLocalResourceOptions(configuration);
        services.ConfigureAzureResourceOptions(configuration);

        var resourceOptions = new ResourceProviderOptions();
        configuration.GetSection(ResourceProviderOptions.SectionName).Bind(resourceOptions);

        // 1. Database (IDataStore): Local SQLite <-> Azure Database for PostgreSQL
        if (resourceOptions.EffectiveDatabase == ResourceProviderKind.Azure)
            services.AddAzureDatabase();
        else
            services.AddLocalDatabase();

        // 2. Artifact Storage (IArtifactStorage): Local Filesystem <-> Azure Blob Storage
        if (resourceOptions.EffectiveStorage == ResourceProviderKind.Azure)
            services.AddAzureArtifactStorage();
        else
            services.AddLocalArtifactStorage();

        // 3. Secrets (ISecretProvider): Local Secret Store <-> Azure Key Vault
        if (resourceOptions.EffectiveSecrets == ResourceProviderKind.Azure)
            services.AddAzureSecretProvider();
        else
            services.AddLocalSecretProvider();

        // 4. Event Bus (IEventBus): Local In-Memory Channel <-> Azure Service Bus
        if (resourceOptions.EffectiveEventBus == ResourceProviderKind.Azure)
            services.AddAzureEventBus();
        else
            services.AddLocalEventBus();

        // 5. Runtime Adapters (Local PC in MVP; DevBox/AgentHive/Scout post-MVP)
        services.AddLocalPcRuntimeAdapter();

        return services;
    }
}
