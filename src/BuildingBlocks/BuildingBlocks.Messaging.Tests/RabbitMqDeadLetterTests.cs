using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;

namespace BuildingBlocks.Messaging.Tests;

/// <summary>
/// Proves the Day 41 dead-letter topology against a real broker: a message whose
/// handler keeps failing is retried MaxHandlerAttempts times and then lands in
/// "{QueueName}.dlq" (not lost, not looping forever), while a transient failure
/// that succeeds on retry is acked and never dead-lettered.
/// </summary>
public class RabbitMqDeadLetterTests : IAsyncLifetime
{
    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder("rabbitmq:3.13-management-alpine").Build();

    public async Task InitializeAsync() => await _rabbitMq.StartAsync();

    public async Task DisposeAsync() => await _rabbitMq.DisposeAsync();

    private class FlakyEventHandler(int failuresBeforeSuccess) : IEventHandler
    {
        private int _calls;
        public int Calls => _calls;

        public Task HandleAsync(Guid messageId, string type, string payload, CancellationToken cancellationToken)
        {
            // failuresBeforeSuccess < 0 means "always fail".
            var call = Interlocked.Increment(ref _calls);
            if (failuresBeforeSuccess < 0 || call <= failuresBeforeSuccess)
                throw new InvalidOperationException("simulated handler failure");
            return Task.CompletedTask;
        }
    }

    private IOptions<RabbitMqOptions> BuildRabbitMqOptions()
    {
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

    private async Task<uint> DeadLetterDepthAsync(IOptions<RabbitMqOptions> options, string dlqName)
    {
        var o = options.Value;
        await using var connection = await new ConnectionFactory
        {
            HostName = o.HostName, Port = o.Port, UserName = o.UserName, Password = o.Password
        }.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        return (await channel.QueueDeclarePassiveAsync(dlqName)).MessageCount;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, int seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task Message_that_always_fails_is_retried_then_lands_in_the_dead_letter_queue()
    {
        var rabbitMqOptions = BuildRabbitMqOptions();
        await using var publisher = new RabbitMqMessagePublisher(rabbitMqOptions);
        var handler = new FlakyEventHandler(failuresBeforeSuccess: -1);
        await using var provider = new ServiceCollection().AddSingleton<IEventHandler>(handler).BuildServiceProvider();

        var consumerOptions = new RabbitMqConsumerOptions
        {
            QueueName = $"test-queue-{Guid.NewGuid():N}",
            RoutingKeys = ["PoisonEvent"],
            MaxHandlerAttempts = 3,
            RetryBaseDelay = TimeSpan.FromMilliseconds(50)
        };
        var consumer = new RabbitMqConsumerBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(), rabbitMqOptions,
            Options.Create(consumerOptions), NullLogger<RabbitMqConsumerBackgroundService>.Instance);

        await consumer.StartAsync(CancellationToken.None);
        await Task.Delay(1000);
        try
        {
            await publisher.PublishAsync(Guid.NewGuid(), "PoisonEvent", "{}", null, null, CancellationToken.None);

            await WaitUntilAsync(async () => await DeadLetterDepthAsync(rabbitMqOptions, consumerOptions.DeadLetterQueueName) > 0);

            Assert.Equal(1u, await DeadLetterDepthAsync(rabbitMqOptions, consumerOptions.DeadLetterQueueName));
            Assert.Equal(3, handler.Calls);
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Message_that_fails_once_then_succeeds_is_acked_and_never_dead_lettered()
    {
        var rabbitMqOptions = BuildRabbitMqOptions();
        await using var publisher = new RabbitMqMessagePublisher(rabbitMqOptions);
        var handler = new FlakyEventHandler(failuresBeforeSuccess: 1);
        await using var provider = new ServiceCollection().AddSingleton<IEventHandler>(handler).BuildServiceProvider();

        var consumerOptions = new RabbitMqConsumerOptions
        {
            QueueName = $"test-queue-{Guid.NewGuid():N}",
            RoutingKeys = ["TransientEvent"],
            MaxHandlerAttempts = 3,
            RetryBaseDelay = TimeSpan.FromMilliseconds(50)
        };
        var consumer = new RabbitMqConsumerBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(), rabbitMqOptions,
            Options.Create(consumerOptions), NullLogger<RabbitMqConsumerBackgroundService>.Instance);

        await consumer.StartAsync(CancellationToken.None);
        await Task.Delay(1000);
        try
        {
            await publisher.PublishAsync(Guid.NewGuid(), "TransientEvent", "{}", null, null, CancellationToken.None);

            await WaitUntilAsync(() => Task.FromResult(handler.Calls >= 2));
            await Task.Delay(500); // let any (incorrect) dead-lettering show up

            Assert.Equal(2, handler.Calls);
            Assert.Equal(0u, await DeadLetterDepthAsync(rabbitMqOptions, consumerOptions.DeadLetterQueueName));
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
        }
    }
}
