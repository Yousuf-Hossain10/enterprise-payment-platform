using BuildingBlocks.Messaging;
using Microsoft.EntityFrameworkCore;
using Notification.Application;
using Notification.Domain;

namespace Notification.Infrastructure;

public class NotificationRepository : INotificationRepository
{
    private readonly NotificationDbContext _db;

    public NotificationRepository(NotificationDbContext db) => _db = db;

    public Task<bool> IsProcessedAsync(Guid messageId, CancellationToken cancellationToken) =>
        _db.ProcessedEvents.AnyAsync(e => e.EventId == messageId, cancellationToken);

    public void MarkProcessed(Guid messageId) => _db.ProcessedEvents.Add(new ProcessedEvent
    {
        EventId = messageId,
        ProcessedAtUtc = DateTime.UtcNow
    });

    public void AddSentNotification(SentNotification notification) => _db.SentNotifications.Add(notification);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => _db.SaveChangesAsync(cancellationToken);
}
