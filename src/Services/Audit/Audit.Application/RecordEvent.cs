using BuildingBlocks.Common;

namespace Audit.Application;

public record RecordEventCommand(Guid MessageId, string EventType, string Payload, string? CorrelationId = null);

/// <summary>
/// Records one received event in the audit log. Idempotent per message id: the same
/// message delivered again (RabbitMQ is at-least-once) is recognised by the repository and
/// recorded once. Unlike Notification, no separate ProcessedEvents table is needed - the
/// audit entry itself is the record that the message was processed, protected by a unique
/// index on its source message id, so "recorded" and "marked processed" cannot diverge.
/// </summary>
public class RecordEventCommandHandler
{
    private readonly IAuditRepository _audit;

    public RecordEventCommandHandler(IAuditRepository audit) => _audit = audit;

    /// <returns>Success(true) if a new entry was written, Success(false) for a duplicate.</returns>
    public async Task<Result<bool>> HandleAsync(RecordEventCommand command, CancellationToken cancellationToken)
    {
        var descriptor = AuditEventDescriptorReader.Read(command.Payload);

        var recorded = await _audit.AppendAsync(
            command.MessageId,
            command.EventType,
            descriptor.EntityId,
            command.Payload,
            command.CorrelationId,
            // No usable timestamp in the payload: fall back to receipt time rather than rejecting.
            descriptor.OccurredAtUtc ?? DateTime.UtcNow,
            cancellationToken);

        return Result<bool>.Success(recorded);
    }
}
