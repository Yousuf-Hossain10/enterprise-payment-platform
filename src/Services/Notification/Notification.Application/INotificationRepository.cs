using Notification.Domain;

namespace Notification.Application;

public interface INotificationRepository
{
    Task<bool> IsProcessedAsync(Guid messageId, CancellationToken cancellationToken);

    /// <summary>Tracked, not saved - committed by the same SaveChangesAsync call as
    /// AddSentNotification, so a redelivery can never see "sent" without "marked
    /// processed" or vice versa.</summary>
    void MarkProcessed(Guid messageId);

    void AddSentNotification(SentNotification notification);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
