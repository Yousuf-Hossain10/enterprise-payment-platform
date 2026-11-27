using BuildingBlocks.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Payment.Infrastructure.Configurations;

public class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("OutboxMessages");
        builder.HasKey(m => m.Id);

        builder.Property(m => m.Type).IsRequired();
        builder.Property(m => m.Payload).IsRequired();
        builder.Property(m => m.CorrelationId).HasMaxLength(200);
        // A W3C traceparent is always exactly 55 characters (00-<32 hex>-<16 hex>-<2 hex>).
        builder.Property(m => m.TraceParent).HasMaxLength(55);

        // OutboxDispatcherBackgroundService polls for unprocessed messages on this
        // filter - an index keeps that query cheap as the table grows.
        builder.HasIndex(m => m.ProcessedAtUtc);
    }
}
