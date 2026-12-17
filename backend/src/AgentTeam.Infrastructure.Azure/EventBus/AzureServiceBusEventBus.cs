using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using AgentTeam.Core.Contracts;
using AgentTeam.Core.Models;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentTeam.Infrastructure.Azure.EventBus;

/// <summary>
/// Azure Service Bus implementation of IEventBus.
/// Publishes DomainNotification messages to a Service Bus Topic and fans out received messages
/// from the configured Subscription to connected local SSE subscribers.
/// </summary>
public sealed class AzureServiceBusEventBus : IEventBus, IAsyncDisposable
{
    private readonly AzureServiceBusOptions _options;
    private readonly ILogger<AzureServiceBusEventBus> _logger;
    private readonly Lazy<ServiceBusClient> _client;
    private readonly Lazy<ServiceBusSender> _sender;
    private readonly ConcurrentDictionary<Guid, Channel<DomainNotification>> _subscribers = new();
    private ServiceBusProcessor? _processor;
    private readonly SemaphoreSlim _processorInitLock = new(1, 1);

    public string ProviderName => $"Azure Service Bus ({_options.TopicName})";

    public AzureServiceBusEventBus(
        IOptions<AzureResourceOptions> options,
        ILogger<AzureServiceBusEventBus> logger)
    {
        _options = options.Value.ServiceBus;
        _logger = logger;
        _client = new Lazy<ServiceBusClient>(CreateClient);
        _sender = new Lazy<ServiceBusSender>(() => _client.Value.CreateSender(_options.TopicName));
    }

    private ServiceBusClient CreateClient()
    {
        if (!string.IsNullOrWhiteSpace(_options.ConnectionString))
        {
            return new ServiceBusClient(_options.ConnectionString);
        }
        if (!string.IsNullOrWhiteSpace(_options.FullyQualifiedNamespace))
        {
            return new ServiceBusClient(_options.FullyQualifiedNamespace, new DefaultAzureCredential());
        }
        throw new InvalidOperationException(
            "Configure AzureResources:ServiceBus:FullyQualifiedNamespace or ConnectionString when using Azure Service Bus.");
    }

    public async Task PublishAsync(DomainNotification notification, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(notification, DomainJson.Options);
        var msg = new ServiceBusMessage(json)
        {
            ContentType = "application/json",
            Subject = notification.Kind
        };
        await _sender.Value.SendMessageAsync(msg, ct);
    }

    public async IAsyncEnumerable<DomainNotification> SubscribeAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await EnsureProcessorStartedAsync(ct);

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

    private async Task EnsureProcessorStartedAsync(CancellationToken ct)
    {
        if (_processor is not null) return;
        await _processorInitLock.WaitAsync(ct);
        try
        {
            if (_processor is not null) return;

            _processor = _client.Value.CreateProcessor(
                _options.TopicName,
                _options.SubscriptionName,
                new ServiceBusProcessorOptions
                {
                    AutoCompleteMessages = true,
                    MaxConcurrentCalls = 4
                });

            _processor.ProcessMessageAsync += args =>
            {
                var body = args.Message.Body.ToString();
                var notification = JsonSerializer.Deserialize<DomainNotification>(body, DomainJson.Options);
                if (notification is not null)
                {
                    foreach (var (_, ch) in _subscribers)
                    {
                        ch.Writer.TryWrite(notification);
                    }
                }
                return Task.CompletedTask;
            };

            _processor.ProcessErrorAsync += args =>
            {
                _logger.LogError(args.Exception, "Azure Service Bus processor error ({Source})", args.ErrorSource);
                return Task.CompletedTask;
            };

            await _processor.StartProcessingAsync(ct);
        }
        finally
        {
            _processorInitLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_processor is not null)
        {
            await _processor.StopProcessingAsync();
            await _processor.DisposeAsync();
        }
        if (_sender.IsValueCreated)
        {
            await _sender.Value.DisposeAsync();
        }
        if (_client.IsValueCreated)
        {
            await _client.Value.DisposeAsync();
        }
    }
}
