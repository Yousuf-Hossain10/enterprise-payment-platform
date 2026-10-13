using BuildingBlocks.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Notification.Infrastructure;

public class NotificationDbContext : DbContext
{
    public NotificationDbContext(DbContextOptions<NotificationDbContext> options) : base(options)
    {
    }

    public DbSet<Domain.SentNotification> SentNotifications => Set<Domain.SentNotification>();

    /// <summary>
    /// BuildingBlocks.Messaging.ProcessedEvent - mapped here (Infrastructure)
    /// rather than in Notification.Domain, since it's shared shape owned by the
    /// messaging library, not this service's own domain model.
    /// </summary>
    public DbSet<ProcessedEvent> ProcessedEvents => Set<ProcessedEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(NotificationDbContext).Assembly);
    }
}
