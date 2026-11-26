using System.Text.Json;
using BuildingBlocks.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Notification.Application;
using Notification.Domain;
using Notification.Infrastructure;
using RabbitMQ.Client;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

namespace Notification.Tests;

/// <summary>
/// Day 42's Definition-of-Done check, end to end with no mocks: the same event
/// published to a real RabbitMQ broker more than once travels through the real
/// RabbitMqConsumerBackgroundService, NotificationEventHandler and Postgres, and
/// still produces exactly one SentNotification. Complements
/// NotificationIntegrationTests (which calls the handler directly) by covering the
/// transport and the concurrent-delivery race, where two deliveries of one message
/// both pass the "already processed?" check before either commits.
/// </summary>
public class DuplicateEventDeliveryTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();
    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder("rabbitmq:3.13-management-alpine").Build();

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _rabbitMq.StartAsync());

        var options = new DbContextOptionsBuilder<NotificationDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options;
        await using var db = new NotificationDbContext(options);
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await _postgres.DisposeAsync();
        await _rabbitMq.DisposeAsync();
    }

    private (IOptions<RabbitMqOptions> Options, string Host, int Port, string User, string Password) RabbitMqConnection()
    {
        // RabbitMqBuilder generates random credentials - parse them from the connection string.
        var uri = new Uri(_rabbitMq.GetConnectionString());
        var userInfo = uri.UserInfo.Split(':', 2);
        var user = Uri.UnescapeDataString(userInfo[0]);
        var password = Uri.UnescapeDataString(userInfo[1]);
        return (Options.Create(new RabbitMqOptions { HostName = uri.Host, Port = uri.Port, UserName = user, Password = password }),
            uri.Host, uri.Port, user, password);
    }

    private ServiceProvider BuildNotificationServices()
    {
        var services = new ServiceCollection();
        services.AddDbContext<NotificationDbContext>(o => o.UseNpgsql(_postgres.GetConnectionString()));
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<ProcessEventCommandHandler>();
        services.AddScoped<IEventHandler, NotificationEventHandler>();
        return services.BuildServiceProvider();
    }

    private async Task<uint> DeadLetterDepthAsync(string dlqName)
    {
        var c = RabbitMqConnection();
        await using var connection = await new ConnectionFactory
        {
            HostName = c.Host, Port = c.Port, UserName = c.User, Password = c.Password
        }.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        return (await channel.QueueDeclarePassiveAsync(dlqName)).MessageCount;
    }

    private async Task<int> CountSentAsync(Guid messageId)
    {
        var options = new DbContextOptionsBuilder<NotificationDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options;
        await using var db = new NotificationDbContext(options);
        return await db.SentNotifications.CountAsync(n => n.EventMessageId == messageId);
    }

    [Theory]
    [InlineData(2, false)] // one delivery fully settles before the next arrives
    [InlineData(5, true)]  // burst: deliveries race each other in the consumer
    public async Task Publishing_the_same_event_repeatedly_produces_exactly_one_notification(int deliveries, bool burst)
    {
        var rabbit = RabbitMqConnection();
        await using var publisher = new RabbitMqMessagePublisher(rabbit.Options);
        await using var provider = BuildNotificationServices();

        var consumerOptions = new RabbitMqConsumerOptions
        {
            QueueName = $"notification-test-{Guid.NewGuid():N}",
            RoutingKeys = ["PaymentCaptured"],
            MaxHandlerAttempts = 3,
            RetryBaseDelay = TimeSpan.FromMilliseconds(100)
        };
        var consumer = new RabbitMqConsumerBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(), rabbit.Options,
            Options.Create(consumerOptions), NullLogger<RabbitMqConsumerBackgroundService>.Instance);

        await consumer.StartAsync(CancellationToken.None);
        await Task.Delay(1000); // let the queue declare/bind before publishing
        try
        {
            var messageId = Guid.NewGuid();
            var payload = JsonSerializer.Serialize(
                new PaymentCapturedEvent(Guid.NewGuid(), Guid.NewGuid(), 40m, "order-dup", DateTime.UtcNow));

            if (burst)
            {
                await Task.WhenAll(Enumerable.Range(0, deliveries)
                    .Select(_ => publisher.PublishAsync(messageId, "PaymentCaptured", payload, null, CancellationToken.None)));
            }
            else
            {
                for (var i = 0; i < deliveries; i++)
                {
                    await publisher.PublishAsync(messageId, "PaymentCaptured", payload, null, CancellationToken.None);
                    var settle = DateTime.UtcNow.AddSeconds(10);
                    while (await CountSentAsync(messageId) == 0 && DateTime.UtcNow < settle)
                        await Task.Delay(100);
                }
            }

            // Wait until every delivery has been consumed (work queue drained), then a
            // moment more so a wrongly-created second notification could still land.
            var drain = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < drain)
            {
                var rc = RabbitMqConnection();
                await using var conn = await new ConnectionFactory
                { HostName = rc.Host, Port = rc.Port, UserName = rc.User, Password = rc.Password }.CreateConnectionAsync();
                await using var ch = await conn.CreateChannelAsync();
                var q = await ch.QueueDeclarePassiveAsync(consumerOptions.QueueName);
                if (q.MessageCount == 0) break;
                await Task.Delay(200);
            }
            await Task.Delay(1500);

            Assert.Equal(1, await CountSentAsync(messageId));
            // A lost race is retried and then recognised as a duplicate - never dead-lettered.
            Assert.Equal(0u, await DeadLetterDepthAsync(consumerOptions.DeadLetterQueueName));
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
        }
    }
}
