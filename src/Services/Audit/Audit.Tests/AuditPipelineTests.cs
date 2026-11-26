using System.Text.Json;
using Audit.Application;
using Audit.Domain;
using Audit.Infrastructure;
using BuildingBlocks.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using RabbitMQ.Client;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

namespace Audit.Tests;

/// <summary>
/// Day 44's Definition of Done, end to end with no mocks: events published to a real RabbitMQ
/// exchange reach a real Audit consumer bound with "#", and land in a real Postgres as one valid
/// hash chain. Payloads use the exact shapes Wallet and Payment publish (PascalCase
/// System.Text.Json of their event records), plus an event type that does not exist yet, to prove
/// "every event published anywhere" holds for future events without changing Audit.
/// </summary>
public class AuditPipelineTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();
    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder("rabbitmq:3.13-management-alpine").Build();
    private string _ownerConnectionString = default!;
    private string _writerConnectionString = default!;

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _rabbitMq.StartAsync());
        _ownerConnectionString = _postgres.GetConnectionString();

        await using (var connection = new NpgsqlConnection(_ownerConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("CREATE ROLE audit_writer LOGIN PASSWORD 'test-audit-writer';", connection);
            await command.ExecuteNonQueryAsync();
        }

        var options = new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(_ownerConnectionString).Options;
        await using (var db = new AuditDbContext(options))
            await db.Database.MigrateAsync();

        _writerConnectionString = new NpgsqlConnectionStringBuilder(_ownerConnectionString)
        {
            Username = "audit_writer",
            Password = "test-audit-writer"
        }.ConnectionString;
    }

    public async Task DisposeAsync()
    {
        await _postgres.DisposeAsync();
        await _rabbitMq.DisposeAsync();
    }

    private (IOptions<RabbitMqOptions> Options, string Host, int Port, string User, string Password) RabbitMqConnection()
    {
        var uri = new Uri(_rabbitMq.GetConnectionString());
        var userInfo = uri.UserInfo.Split(':', 2);
        var user = Uri.UnescapeDataString(userInfo[0]);
        var password = Uri.UnescapeDataString(userInfo[1]);
        return (Options.Create(new RabbitMqOptions { HostName = uri.Host, Port = uri.Port, UserName = user, Password = password }),
            uri.Host, uri.Port, user, password);
    }

    private ServiceProvider BuildAuditServices()
    {
        var services = new ServiceCollection();
        services.AddDbContext<AuditDbContext>(o => o.UseNpgsql(_writerConnectionString));
        services.AddScoped<IAuditRepository, AuditRepository>();
        services.AddScoped<RecordEventCommandHandler>();
        services.AddScoped<IEventHandler, AuditEventHandler>();
        return services.BuildServiceProvider();
    }

    private async Task<List<AuditEntry>> ReadChainAsync()
    {
        var options = new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(_writerConnectionString).Options;
        await using var db = new AuditDbContext(options);
        return await db.AuditEntries.AsNoTracking().OrderBy(e => e.Sequence).ToListAsync();
    }

    private async Task WaitForEntriesAsync(int count, int seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline && (await ReadChainAsync()).Count < count)
            await Task.Delay(100);
    }

    private async Task<uint> QueueDepthAsync(string queue)
    {
        var c = RabbitMqConnection();
        await using var connection = await new ConnectionFactory
        { HostName = c.Host, Port = c.Port, UserName = c.User, Password = c.Password }.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        return (await channel.QueueDeclarePassiveAsync(queue)).MessageCount;
    }

    private static string Json(object value) => JsonSerializer.Serialize(value);

    [Fact]
    public async Task Every_published_event_type_including_future_ones_lands_in_one_valid_hash_chain()
    {
        var rabbit = RabbitMqConnection();
        await using var publisher = new RabbitMqMessagePublisher(rabbit.Options);
        await using var provider = BuildAuditServices();

        var consumerOptions = new RabbitMqConsumerOptions
        {
            QueueName = $"audit-test-{Guid.NewGuid():N}",
            RoutingKeys = ["#"],
            MaxHandlerAttempts = 3,
            RetryBaseDelay = TimeSpan.FromMilliseconds(100)
        };
        var consumer = new RabbitMqConsumerBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(), rabbit.Options,
            Options.Create(consumerOptions), NullLogger<RabbitMqConsumerBackgroundService>.Instance);

        var paymentId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var occurred = new DateTime(2026, 11, 27, 10, 30, 0, DateTimeKind.Utc);
        var published = new (Guid Id, string Type, string Payload, string ExpectedEntity)[]
        {
            (Guid.NewGuid(), "WalletDebited", Json(new { AccountId = accountId, Amount = 40m, Reference = "r", IdempotencyKey = "k1", OccurredAtUtc = occurred }), accountId.ToString()),
            (Guid.NewGuid(), "WalletCredited", Json(new { AccountId = accountId, Amount = 40m, Reference = "r", IdempotencyKey = "k2", OccurredAtUtc = occurred }), accountId.ToString()),
            (Guid.NewGuid(), "PaymentCaptured", Json(new { PaymentId = paymentId, AccountId = accountId, Amount = 40m, Reference = "r", OccurredAtUtc = occurred }), paymentId.ToString()),
            (Guid.NewGuid(), "PaymentFailed", Json(new { PaymentId = paymentId, AccountId = accountId, Amount = 40m, Reference = "r", FailureReason = "x", OccurredAtUtc = occurred }), paymentId.ToString()),
            // A type no service publishes today: audited anyway, because Audit binds to "#".
            (Guid.NewGuid(), "RefundIssued", Json(new { PaymentId = paymentId, OccurredAtUtc = occurred }), paymentId.ToString()),
        };

        await consumer.StartAsync(CancellationToken.None);
        await Task.Delay(1000);
        try
        {
            foreach (var message in published)
                await publisher.PublishAsync(message.Id, message.Type, message.Payload, null, CancellationToken.None);

            await WaitForEntriesAsync(published.Length);
            var chain = await ReadChainAsync();

            Assert.Equal(published.Length, chain.Count);
            foreach (var message in published)
            {
                var entry = Assert.Single(chain, e => e.EventMessageId == message.Id);
                Assert.Equal(message.Type, entry.EventType);
                Assert.Equal(message.ExpectedEntity, entry.EntityId);
                Assert.Equal(message.Payload, entry.Payload); // recorded exactly as received
                Assert.Equal(occurred, entry.OccurredAtUtc);
            }

            Assert.True(AuditChain.Verify(chain).IsValid);
            Assert.Equal(0u, await QueueDepthAsync(consumerOptions.DeadLetterQueueName));
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_published_correlation_id_is_recorded_on_the_audit_entry_and_queryable_by_it()
    {
        var rabbit = RabbitMqConnection();
        await using var publisher = new RabbitMqMessagePublisher(rabbit.Options);
        await using var provider = BuildAuditServices();

        var consumerOptions = new RabbitMqConsumerOptions
        {
            QueueName = $"audit-test-{Guid.NewGuid():N}",
            RoutingKeys = ["#"],
            RetryBaseDelay = TimeSpan.FromMilliseconds(100)
        };
        var consumer = new RabbitMqConsumerBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(), rabbit.Options,
            Options.Create(consumerOptions), NullLogger<RabbitMqConsumerBackgroundService>.Instance);

        await consumer.StartAsync(CancellationToken.None);
        await Task.Delay(1000);
        try
        {
            var withId = Guid.NewGuid();
            var withoutId = Guid.NewGuid();
            var payload = Json(new { AccountId = Guid.NewGuid(), Amount = 5m, OccurredAtUtc = DateTime.UtcNow });
            await publisher.PublishAsync(withId, "WalletDebited", payload, "corr-e2e-77", CancellationToken.None);
            await publisher.PublishAsync(withoutId, "WalletDebited", payload, null, CancellationToken.None);

            await WaitForEntriesAsync(2);
            var chain = await ReadChainAsync();

            Assert.Equal("corr-e2e-77", Assert.Single(chain, e => e.EventMessageId == withId).CorrelationId);
            Assert.Null(Assert.Single(chain, e => e.EventMessageId == withoutId).CorrelationId);
            Assert.True(AuditChain.Verify(chain).IsValid);
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_burst_of_duplicate_deliveries_is_audited_once_and_does_not_dead_letter()
    {
        var rabbit = RabbitMqConnection();
        await using var publisher = new RabbitMqMessagePublisher(rabbit.Options);
        await using var provider = BuildAuditServices();

        var consumerOptions = new RabbitMqConsumerOptions
        {
            QueueName = $"audit-test-{Guid.NewGuid():N}",
            RoutingKeys = ["#"],
            RetryBaseDelay = TimeSpan.FromMilliseconds(100)
        };
        var consumer = new RabbitMqConsumerBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(), rabbit.Options,
            Options.Create(consumerOptions), NullLogger<RabbitMqConsumerBackgroundService>.Instance);

        await consumer.StartAsync(CancellationToken.None);
        await Task.Delay(1000);
        try
        {
            var messageId = Guid.NewGuid();
            var payload = Json(new { AccountId = Guid.NewGuid(), Amount = 5m, Reference = "r", IdempotencyKey = "k", OccurredAtUtc = DateTime.UtcNow });
            await Task.WhenAll(Enumerable.Range(0, 6)
                .Select(_ => publisher.PublishAsync(messageId, "WalletDebited", payload, null, CancellationToken.None)));

            await WaitForEntriesAsync(1);
            // Let every duplicate be consumed; none may produce a second entry.
            var drain = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < drain && await QueueDepthAsync(consumerOptions.QueueName) > 0)
                await Task.Delay(200);
            await Task.Delay(1000);

            Assert.Single(await ReadChainAsync());
            Assert.Equal(0u, await QueueDepthAsync(consumerOptions.DeadLetterQueueName));
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
        }
    }
}
