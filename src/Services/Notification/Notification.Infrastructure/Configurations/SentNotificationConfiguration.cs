using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Notification.Domain;

namespace Notification.Infrastructure.Configurations;

public class SentNotificationConfiguration : IEntityTypeConfiguration<SentNotification>
{
    public void Configure(EntityTypeBuilder<SentNotification> builder)
    {
        builder.ToTable("SentNotifications");
        builder.HasKey(n => n.Id);

        builder.Property(n => n.EventType).IsRequired();
        builder.Property(n => n.Channel).IsRequired();
        builder.Property(n => n.Subject).IsRequired();
        builder.Property(n => n.Body).IsRequired();

        builder.HasIndex(n => n.EventMessageId);
    }
}
