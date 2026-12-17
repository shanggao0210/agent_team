using AgentTeam.Core.Models;

namespace AgentTeam.Core.Contracts;

/// <summary>
/// Event pub/sub abstraction implemented by In-Memory Channels locally and Azure Service Bus on Azure.
/// </summary>
public interface IEventBus
{
    string ProviderName { get; }

    Task PublishAsync(DomainNotification notification, CancellationToken ct = default);

    IAsyncEnumerable<DomainNotification> SubscribeAsync(CancellationToken ct = default);
}
