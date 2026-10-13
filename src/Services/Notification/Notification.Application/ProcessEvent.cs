using BuildingBlocks.Common;
using Notification.Domain;

namespace Notification.Application;

public record ProcessEventCommand(Guid MessageId, string EventType, string Payload);

/// <summary>
/// The idempotent-consumer pattern (docs/Enterprise_Payment_Platform_Tutorial.md
/// Phase 8), implemented directly here rather than via
/// BuildingBlocks.Messaging.IdempotentEventDispatcher (Phase 4). That dispatcher
/// calls the handler, then separately calls IProcessedEventStore.MarkProcessedAsync
/// - two independent SaveChangesAsync calls, not one transaction. If the process
/// crashed between them, a redelivery would find "not yet marked processed" and
/// resend a notification that was already sent - exactly the duplicate this pattern
/// exists to prevent. The tutorial's own reference snippet avoids this by adding the
/// ProcessedEvent row to the *same* DbContext as the business write and calling
/// SaveChangesAsync once; this handler does the same (see HandleAsync).
/// </summary>
public class ProcessEventCommandHandler
{
    private readonly INotificationRepository _notifications;

    public ProcessEventCommandHandler(INotificationRepository notifications) => _notifications = notifications;

    public async Task<Result<bool>> HandleAsync(ProcessEventCommand command, CancellationToken cancellationToken)
    {
        if (await _notifications.IsProcessedAsync(command.MessageId, cancellationToken))
            return Result<bool>.Success(false); // already handled - RabbitMQ at-least-once redelivery

        var rendered = NotificationTemplates.TryRender(command.EventType, command.Payload);
        if (rendered is not null)
        {
            _notifications.AddSentNotification(new SentNotification
            {
                Id = Guid.NewGuid(),
                EventMessageId = command.MessageId,
                EventType = command.EventType,
                Channel = rendered.Channel,
                Subject = rendered.Subject,
                Body = rendered.Body,
                SentAtUtc = DateTime.UtcNow
            });
        }

        // Marked processed even for an event type this service is bound to but
        // doesn't render a notification for - "processed" means "looked at and
        // decided," not "necessarily sent something."
        _notifications.MarkProcessed(command.MessageId);
        await _notifications.SaveChangesAsync(cancellationToken);

        return Result<bool>.Success(rendered is not null);
    }
}
