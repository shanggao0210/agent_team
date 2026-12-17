using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AgentTeam.Core.Contracts;
using AgentTeam.Core.Models;

namespace AgentTeam.Infrastructure.Local.EventBus;

/// <summary>
/// Local in-process pub/sub event bus using bounded Channels to fan out live updates to SSE clients.
/// </summary>
public sealed class InMemoryEventBus : IEventBus
{
    private readonly ConcurrentDictionary<Guid, Channel<DomainNotification>> _subscribers = new();

    public string ProviderName => "Local In-Memory Event Bus";

    public Task PublishAsync(DomainNotification notification, CancellationToken ct = default)
    {
        foreach (var (_, channel) in _subscribers)
        {
            channel.Writer.TryWrite(notification);
        }
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<DomainNotification> SubscribeAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var subId = Guid.NewGuid();
        var channel = Channel.CreateBounded<DomainNotification>(new BoundedChannelOptions(128)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        _subscribers[subId] = channel;
        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(ct))
            {
                yield return item;
            }
        }
        finally
        {
            _subscribers.TryRemove(subId, out _);
            channel.Writer.TryComplete();
        }
    }
}
