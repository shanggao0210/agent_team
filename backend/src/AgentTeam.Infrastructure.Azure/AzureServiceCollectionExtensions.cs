using AgentTeam.Core.Contracts;
using AgentTeam.Infrastructure.Azure.Database;
using AgentTeam.Infrastructure.Azure.EventBus;
using AgentTeam.Infrastructure.Azure.Secrets;
using AgentTeam.Infrastructure.Azure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AgentTeam.Infrastructure.Azure;

public static class AzureServiceCollectionExtensions
{
    public static IServiceCollection ConfigureAzureResourceOptions(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<AzureResourceOptions>(configuration.GetSection(AzureResourceOptions.SectionName));
        return services;
    }

    public static IServiceCollection AddAzureDatabase(this IServiceCollection services)
    {
        services.AddSingleton<IDataStore, AzurePostgresDataStore>();
        return services;
    }

    public static IServiceCollection AddAzureArtifactStorage(this IServiceCollection services)
    {
        services.AddSingleton<IArtifactStorage, AzureBlobArtifactStorage>();
        return services;
    }

    public static IServiceCollection AddAzureSecretProvider(this IServiceCollection services)
    {
        services.AddSingleton<ISecretProvider, AzureKeyVaultSecretProvider>();
        return services;
    }

    public static IServiceCollection AddAzureEventBus(this IServiceCollection services)
    {
        services.AddSingleton<IEventBus, AzureServiceBusEventBus>();
        return services;
    }
}
