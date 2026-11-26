using Audit.Application;

namespace Audit.Tests;

public class RecordEventCommandHandlerTests
{
    private sealed class FakeAuditRepository : IAuditRepository
    {
        public List<(Guid MessageId, string Type, string EntityId, string Payload, string? CorrelationId, DateTime OccurredAtUtc)> Appended { get; } = [];

        public Task<bool> AppendAsync(Guid eventMessageId, string eventType, string entityId, string payload,
            string? correlationId, DateTime occurredAtUtc, CancellationToken cancellationToken)
        {
            if (Appended.Any(a => a.MessageId == eventMessageId))
                return Task.FromResult(false);

            Appended.Add((eventMessageId, eventType, entityId, payload, correlationId, occurredAtUtc));
            return Task.FromResult(true);
        }
    }

    [Fact]
    public async Task Records_the_event_with_the_entity_and_timestamp_read_from_the_payload()
    {
        var repository = new FakeAuditRepository();
        var handler = new RecordEventCommandHandler(repository);
        var messageId = Guid.NewGuid();
        var payload = """{"PaymentId":"p-1","OccurredAtUtc":"2026-11-27T10:30:00Z"}""";

        var result = await handler.HandleAsync(new RecordEventCommand(messageId, "PaymentCaptured", payload, "corr-9"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value);
        var recorded = Assert.Single(repository.Appended);
        Assert.Equal(messageId, recorded.MessageId);
        Assert.Equal("PaymentCaptured", recorded.Type);
        Assert.Equal("p-1", recorded.EntityId);
        Assert.Equal(payload, recorded.Payload);
        Assert.Equal("corr-9", recorded.CorrelationId);
        Assert.Equal(new DateTime(2026, 11, 27, 10, 30, 0, DateTimeKind.Utc), recorded.OccurredAtUtc);
    }

    [Fact]
    public async Task A_redelivered_message_is_reported_as_not_recorded_and_written_once()
    {
        var repository = new FakeAuditRepository();
        var handler = new RecordEventCommandHandler(repository);
        var command = new RecordEventCommand(Guid.NewGuid(), "WalletDebited", """{"AccountId":"a"}""");

        var first = await handler.HandleAsync(command, CancellationToken.None);
        var second = await handler.HandleAsync(command, CancellationToken.None);

        Assert.True(first.Value);
        Assert.False(second.Value);
        Assert.Single(repository.Appended);
    }

    [Fact]
    public async Task An_event_with_a_malformed_payload_is_still_recorded_with_the_raw_payload_and_receipt_time()
    {
        var repository = new FakeAuditRepository();
        var handler = new RecordEventCommandHandler(repository);
        var before = DateTime.UtcNow;

        var result = await handler.HandleAsync(new RecordEventCommand(Guid.NewGuid(), "Mystery", "<<not json>>"), CancellationToken.None);

        Assert.True(result.Value);
        var recorded = Assert.Single(repository.Appended);
        Assert.Equal(AuditEventDescriptorReader.UnknownEntityId, recorded.EntityId);
        Assert.Equal("<<not json>>", recorded.Payload);
        Assert.True(recorded.OccurredAtUtc >= before);
    }
}
