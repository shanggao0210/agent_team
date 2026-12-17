using AgentTeam.Core.Contracts;
using AgentTeam.Infrastructure.Local.Database;
using AgentTeam.Infrastructure.Local.EventBus;
using AgentTeam.Infrastructure.Local.Runners;
using AgentTeam.Infrastructure.Local.Secrets;
using AgentTeam.Infrastructure.Local.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AgentTeam.Infrastructure.Local;

public static class LocalServiceCollectionExtensions
{
    public static IServiceCollection ConfigureLocalResourceOptions(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<LocalResourceOptions>(configuration.GetSection(LocalResourceOptions.SectionName));
        return services;
    }

    public static IServiceCollection AddLocalDatabase(this IServiceCollection services)
    {
        services.AddSingleton<IDataStore, SqliteDataStore>();
        return services;
    }

    public static IServiceCollection AddLocalArtifactStorage(this IServiceCollection services)
    {
        services.AddSingleton<IArtifactStorage, LocalFileArtifactStorage>();
        return services;
    }

    public static IServiceCollection AddLocalSecretProvider(this IServiceCollection services)
    {
        services.AddSingleton<ISecretProvider, LocalFileSecretProvider>();
        return services;
    }

    public static IServiceCollection AddLocalEventBus(this IServiceCollection services)
    {
        services.AddSingleton<IEventBus, InMemoryEventBus>();
        return services;
    }

    public static IServiceCollection AddLocalPcRuntimeAdapter(this IServiceCollection services)
    {
        services.AddSingleton<IRuntimeAdapter, LocalPcRuntimeAdapter>();
        return services;
    }
}
