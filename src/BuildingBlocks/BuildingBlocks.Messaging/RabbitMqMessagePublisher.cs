using System.Text;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace BuildingBlocks.Messaging;

/// <summary>
/// Publishes to the topic exchange declared in <see cref="RabbitMqOptions"/>, using
/// the event's Type as the routing key so consumers (Notification, Audit) can bind
/// on exactly the events they care about. Connection/channel are created lazily on
/// first publish and reused - see ADR-0001 in docs/adr/ for why RabbitMQ.
/// </summary>
public sealed class RabbitMqMessagePublisher : IMessagePublisher, IAsyncDisposable
{
    private readonly RabbitMqOptions _options;
    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private IConnection? _connection;
    private IChannel? _channel;

    public RabbitMqMessagePublisher(IOptions<RabbitMqOptions> options)
    {
        _options = options.Value;
    }

    public async Task PublishAsync(Guid messageId, string type, string payload, string? correlationId, string? traceParent, CancellationToken cancellationToken)
    {
        var channel = await GetChannelAsync(cancellationToken);

        // A producer span, child of the request that enqueued the event; its context is what travels in the header. With no
        // listener (tracing off) there is no span, and the stored context is forwarded unchanged so the chain is not broken.
        using var activity = MessagingTelemetry.StartPublish(_options.ExchangeName, type, messageId, traceParent);
        var outgoingTraceParent = activity?.Id ?? traceParent;

        var body = Encoding.UTF8.GetBytes(payload);
        var properties = new BasicProperties
        {
            Persistent = true,
            Type = type,
            MessageId = messageId.ToString(),
            CorrelationId = correlationId,
            Headers = outgoingTraceParent is null
                ? null
                : new Dictionary<string, object?> { [MessagingTelemetry.TraceParentHeader] = outgoingTraceParent }
        };

        await channel.BasicPublishAsync(
            exchange: _options.ExchangeName,
            routingKey: type,
            mandatory: false,
            basicProperties: properties,
            body: body,
            cancellationToken: cancellationToken);
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken cancellationToken)
    {
        if (_channel is { IsOpen: true })
            return _channel;

        await _connectionLock.WaitAsync(cancellationToken);
        try
        {
            if (_channel is { IsOpen: true })
                return _channel;

            _connection ??= await new ConnectionFactory
            {
                HostName = _options.HostName,
                Port = _options.Port,
                UserName = _options.UserName,
                Password = _options.Password
            }.CreateConnectionAsync(cancellationToken);

            _channel = await _connection.CreateChannelAsync(cancellationToken: cancellationToken);
            await _channel.ExchangeDeclareAsync(
                _options.ExchangeName, ExchangeType.Topic, durable: true, cancellationToken: cancellationToken);

            return _channel;
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_channel is not null)
            await _channel.CloseAsync();
        if (_connection is not null)
            await _connection.CloseAsync();
        _connectionLock.Dispose();
    }
}
