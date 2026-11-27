using System.Collections.Concurrent;
using System.Diagnostics;
using BuildingBlocks.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Testcontainers.RabbitMq;

namespace BuildingBlocks.Messaging.Tests;

/// <summary>
/// Exercises RabbitMqMessagePublisher and RabbitMqConsumerBackgroundService
/// together against a real, throwaway RabbitMQ broker - no mocks - per
/// docs/Coding-Standards.md. In particular proves the Day 39 fix: before this,
/// IMessagePublisher.PublishAsync never set the AMQP MessageId property, leaving a
/// consumer with no stable identifier to key an idempotent-consumer check on at
/// all. This test proves that identifier now actually round-trips from publish to
/// delivery, not just that the code compiles.
/// </summary>
public class RabbitMqConsumerIntegrationTests : IAsyncLifetime
{
    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder("rabbitmq:3.13-management-alpine").Build();

    public async Task InitializeAsync() => await _rabbitMq.StartAsync();

    public async Task DisposeAsync() => await _rabbitMq.DisposeAsync();

    private class RecordingEventHandler : IEventHandler
    {
        public ConcurrentBag<(Guid MessageId, string Type, string Payload)> Received { get; } = [];

        public Task HandleAsync(Guid messageId, string type, string payload, CancellationToken cancellationToken)
        {
            Received.Add((messageId, type, payload));
            return Task.CompletedTask;
        }
    }

    private IOptions<RabbitMqOptions> BuildRabbitMqOptions()
    {
        // RabbitMqBuilder generates random credentials by default (not guest/guest) -
        // the connection string carries them, e.g. amqp://user:pass@host:port/.
        var uri = new Uri(_rabbitMq.GetConnectionString());
        var userInfo = uri.UserInfo.Split(':', 2);
        return Options.Create(new RabbitMqOptions
        {
            HostName = uri.Host,
            Port = uri.Port,
            UserName = Uri.UnescapeDataString(userInfo[0]),
            Password = Uri.UnescapeDataString(userInfo[1])
        });
    }

    [Fact]
    public async Task Consumer_receives_a_published_message_with_the_correct_messageId_type_and_payload()
    {
        var rabbitMqOptions = BuildRabbitMqOptions();
        await using var publisher = new RabbitMqMessagePublisher(rabbitMqOptions);

        var handler = new RecordingEventHandler();
        var services = new ServiceCollection();
        services.AddSingleton<IEventHandler>(handler);
        await using var provider = services.BuildServiceProvider();

        var consumerOptions = Options.Create(new RabbitMqConsumerOptions
        {
            QueueName = $"test-queue-{Guid.NewGuid():N}",
            RoutingKeys = ["TestEvent"]
        });

        var consumer = new RabbitMqConsumerBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            rabbitMqOptions,
            consumerOptions,
            NullLogger<RabbitMqConsumerBackgroundService>.Instance);

        await consumer.StartAsync(CancellationToken.None);
        // BackgroundService.StartAsync returns once ExecuteAsync begins running, not
        // once it finishes declaring/binding the queue and registering the consumer -
        // give that setup a moment to actually complete before publishing, or the
        // message has nothing bound to land on yet and is simply dropped.
        await Task.Delay(1000);
        try
        {
            var messageId = Guid.NewGuid();
            await publisher.PublishAsync(messageId, "TestEvent", "{\"hello\":\"world\"}", null, null, CancellationToken.None);

            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (handler.Received.IsEmpty && DateTime.UtcNow < deadline)
                await Task.Delay(100);

            var received = Assert.Single(handler.Received);
            Assert.Equal(messageId, received.MessageId);
            Assert.Equal("TestEvent", received.Type);
            Assert.Equal("{\"hello\":\"world\"}", received.Payload);
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Consumer_only_receives_messages_matching_its_bound_routing_keys()
    {
        var rabbitMqOptions = BuildRabbitMqOptions();
        await using var publisher = new RabbitMqMessagePublisher(rabbitMqOptions);

        var handler = new RecordingEventHandler();
        var services = new ServiceCollection();
        services.AddSingleton<IEventHandler>(handler);
        await using var provider = services.BuildServiceProvider();

        var consumerOptions = Options.Create(new RabbitMqConsumerOptions
        {
            QueueName = $"test-queue-{Guid.NewGuid():N}",
            RoutingKeys = ["WantedEvent"]
        });

        var consumer = new RabbitMqConsumerBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            rabbitMqOptions,
            consumerOptions,
            NullLogger<RabbitMqConsumerBackgroundService>.Instance);

        await consumer.StartAsync(CancellationToken.None);
        // BackgroundService.StartAsync returns once ExecuteAsync begins running, not
        // once it finishes declaring/binding the queue and registering the consumer -
        // give that setup a moment to actually complete before publishing, or the
        // message has nothing bound to land on yet and is simply dropped.
        await Task.Delay(1000);
        try
        {
            await publisher.PublishAsync(Guid.NewGuid(), "UnwantedEvent", "{}", null, null, CancellationToken.None);
            var wantedId = Guid.NewGuid();
            await publisher.PublishAsync(wantedId, "WantedEvent", "{}", null, null, CancellationToken.None);

            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (handler.Received.IsEmpty && DateTime.UtcNow < deadline)
                await Task.Delay(100);

            // Give any (incorrect) delivery of the unwanted event a moment to
            // arrive too, so this isn't just a timing-lucky pass.
            await Task.Delay(500);

            var received = Assert.Single(handler.Received);
            Assert.Equal(wantedId, received.MessageId);
            Assert.Equal("WantedEvent", received.Type);
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
        }
    }

    private sealed class CorrelationCapturingHandler : IEventHandler
    {
        public ConcurrentBag<string?> Seen { get; } = [];

        public Task HandleAsync(Guid messageId, string type, string payload, CancellationToken cancellationToken)
        {
            Seen.Add(CorrelationContext.Current);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task The_publishers_correlation_id_is_restored_around_the_handler_and_cleared_afterwards()
    {
        var rabbitMqOptions = BuildRabbitMqOptions();
        await using var publisher = new RabbitMqMessagePublisher(rabbitMqOptions);
        var handler = new CorrelationCapturingHandler();
        await using var provider = new ServiceCollection().AddSingleton<IEventHandler>(handler).BuildServiceProvider();

        var consumer = new RabbitMqConsumerBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            rabbitMqOptions,
            Options.Create(new RabbitMqConsumerOptions { QueueName = $"test-queue-{Guid.NewGuid():N}", RoutingKeys = ["CorrEvent"] }),
            NullLogger<RabbitMqConsumerBackgroundService>.Instance);

        await consumer.StartAsync(CancellationToken.None);
        await Task.Delay(1000);
        try
        {
            await publisher.PublishAsync(Guid.NewGuid(), "CorrEvent", "{}", "corr-from-publisher", null, CancellationToken.None);
            await publisher.PublishAsync(Guid.NewGuid(), "CorrEvent", "{}", null, null, CancellationToken.None);

            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (handler.Seen.Count < 2 && DateTime.UtcNow < deadline)
                await Task.Delay(100);

            Assert.Equal(2, handler.Seen.Count);
            Assert.Contains("corr-from-publisher", handler.Seen);
            // A message published without one is handled with no correlation id, and the first
            // message's value does not leak into it.
            Assert.Contains(null, handler.Seen);
            Assert.Null(CorrelationContext.Current);
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
        }
    }

    private sealed class TraceCapturingHandler : IEventHandler
    {
        public ConcurrentBag<(ActivityTraceId? TraceId, ActivityKind? Kind, ActivitySpanId? ParentSpanId)> Seen { get; } = [];

        public Task HandleAsync(Guid messageId, string type, string payload, CancellationToken cancellationToken)
        {
            var activity = Activity.Current;
            Seen.Add((activity?.TraceId, activity?.Kind, activity?.ParentSpanId));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task The_publishers_trace_continues_through_the_broker_into_the_handler()
    {
        // Spans only exist while something listens to the source; the platform's OpenTelemetry setup does in production.
        var recorded = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MessagingTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = recorded.Add
        };
        ActivitySource.AddActivityListener(listener);

        var rabbitMqOptions = BuildRabbitMqOptions();
        await using var publisher = new RabbitMqMessagePublisher(rabbitMqOptions);
        var handler = new TraceCapturingHandler();
        await using var provider = new ServiceCollection().AddSingleton<IEventHandler>(handler).BuildServiceProvider();

        var consumer = new RabbitMqConsumerBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            rabbitMqOptions,
            Options.Create(new RabbitMqConsumerOptions { QueueName = $"test-queue-{Guid.NewGuid():N}", RoutingKeys = ["TraceEvent"] }),
            NullLogger<RabbitMqConsumerBackgroundService>.Instance);

        await consumer.StartAsync(CancellationToken.None);
        await Task.Delay(1000);
        try
        {
            // The context of the request that caused the event, as stored on the outbox row when it was enqueued.
            const string storedTraceParent = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01";
            await publisher.PublishAsync(Guid.NewGuid(), "TraceEvent", "{}", null, storedTraceParent, CancellationToken.None);
            await publisher.PublishAsync(Guid.NewGuid(), "TraceEvent", "{}", null, null, CancellationToken.None);

            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (handler.Seen.Count < 2 && DateTime.UtcNow < deadline)
                await Task.Delay(100);
            Assert.Equal(2, handler.Seen.Count);

            // Same trace id on the far side of the broker, inside a consumer span.
            var continued = Assert.Single(handler.Seen, s => s.TraceId?.ToHexString() == "4bf92f3577b34da6a3ce929d0e0e4736");
            Assert.Equal(ActivityKind.Consumer, continued.Kind);

            // The producer span is a child of the stored context, and the consumer span is a child of the producer span:
            // a connected chain, not three unrelated spans that merely share an id.
            var producer = Assert.Single(recorded, a => a.Kind == ActivityKind.Producer && a.TraceId.ToHexString() == "4bf92f3577b34da6a3ce929d0e0e4736");
            Assert.Equal("00f067aa0ba902b7", producer.ParentSpanId.ToHexString());
            Assert.Equal(producer.SpanId, continued.ParentSpanId);

            // A message with no context starts its own trace rather than inheriting another message's.
            var other = Assert.Single(handler.Seen, s => s.TraceId?.ToHexString() != "4bf92f3577b34da6a3ce929d0e0e4736");
            Assert.Equal(ActivityKind.Consumer, other.Kind);
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
        }
    }
}
