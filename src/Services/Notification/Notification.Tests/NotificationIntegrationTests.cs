using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Notification.Application;
using Notification.Domain;
using Notification.Infrastructure;
using Testcontainers.PostgreSql;

namespace Notification.Tests;

/// <summary>
/// Exercises ProcessEventCommandHandler against a real, throwaway Postgres
/// container (NotificationRepository/NotificationDbContext) - no mocks - per
/// docs/Coding-Standards.md. In particular proves the idempotent-consumer
/// guarantee end-to-end: a redelivered message (same messageId) never produces a
/// second SentNotification row, which is the entire point of Day 40's design.
/// </summary>
public class NotificationIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();
    private NotificationDbContext _db = default!;
    private ProcessEventCommandHandler _handler = default!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        var options = new DbContextOptionsBuilder<NotificationDbContext>()
            .UseNpgsql(_postgres.GetConnectionString())
            .Options;
        _db = new NotificationDbContext(options);
        await _db.Database.MigrateAsync();

        _handler = new ProcessEventCommandHandler(new NotificationRepository(_db));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task Processing_a_recognized_event_persists_a_SentNotification_and_marks_it_processed()
    {
        var messageId = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(
            new PaymentCapturedEvent(Guid.NewGuid(), Guid.NewGuid(), 40m, "order-1", DateTime.UtcNow));

        var result = await _handler.HandleAsync(
            new ProcessEventCommand(messageId, "PaymentCaptured", payload), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value);

        var sent = await _db.SentNotifications.SingleAsync(n => n.EventMessageId == messageId);
        Assert.Equal("PaymentCaptured", sent.EventType);
        var processed = await _db.ProcessedEvents.SingleAsync(e => e.EventId == messageId);
        Assert.NotEqual(default, processed.ProcessedAtUtc);
    }

    [Fact]
    public async Task Redelivering_the_same_message_never_produces_a_second_SentNotification()
    {
        var messageId = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(
            new PaymentCapturedEvent(Guid.NewGuid(), Guid.NewGuid(), 40m, "order-1", DateTime.UtcNow));
        var command = new ProcessEventCommand(messageId, "PaymentCaptured", payload);

        var first = await _handler.HandleAsync(command, CancellationToken.None);
        var redelivered = await _handler.HandleAsync(command, CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(first.Value);
        Assert.True(redelivered.IsSuccess);
        Assert.False(redelivered.Value); // skipped - already processed

        var count = await _db.SentNotifications.CountAsync(n => n.EventMessageId == messageId);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Two_different_events_of_the_same_type_both_produce_their_own_SentNotification()
    {
        var payloadA = JsonSerializer.Serialize(
            new PaymentCapturedEvent(Guid.NewGuid(), Guid.NewGuid(), 10m, "order-a", DateTime.UtcNow));
        var payloadB = JsonSerializer.Serialize(
            new PaymentCapturedEvent(Guid.NewGuid(), Guid.NewGuid(), 20m, "order-b", DateTime.UtcNow));

        await _handler.HandleAsync(new ProcessEventCommand(Guid.NewGuid(), "PaymentCaptured", payloadA), CancellationToken.None);
        await _handler.HandleAsync(new ProcessEventCommand(Guid.NewGuid(), "PaymentCaptured", payloadB), CancellationToken.None);

        var count = await _db.SentNotifications.CountAsync();
        Assert.Equal(2, count);
    }
}
