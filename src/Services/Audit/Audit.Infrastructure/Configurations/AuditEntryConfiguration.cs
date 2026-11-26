using Audit.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Audit.Infrastructure.Configurations;

public class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("AuditEntries");
        builder.HasKey(e => e.Id);

        // Database-assigned, monotonic position in the hash chain. ALWAYS identity so a
        // client can never supply (and so reorder or forge) a sequence value.
        builder.Property(e => e.Sequence).UseIdentityAlwaysColumn();
        builder.HasIndex(e => e.Sequence).IsUnique();

        // One audit entry per source event message: the idempotency guarantee for
        // at-least-once delivery, enforced by the database rather than by a check-then-insert.
        builder.HasIndex(e => e.EventMessageId).IsUnique();

        // A chain cannot fork: two entries may never claim the same predecessor. Appends are
        // serialised by an advisory lock (AuditRepository); this index is the backstop that
        // would reject a fork if that lock were ever bypassed. (Nulls are distinct in Postgres,
        // so it does not constrain the genesis entry - the lock does.)
        builder.HasIndex(e => e.PreviousHash).IsUnique();

        builder.Property(e => e.EventType).HasMaxLength(200).IsRequired();
        builder.Property(e => e.EntityId).HasMaxLength(200).IsRequired();
        builder.Property(e => e.CorrelationId).HasMaxLength(200);
        builder.Property(e => e.Payload).HasColumnType("text").IsRequired();
        builder.Property(e => e.PreviousHash).HasMaxLength(64).IsFixedLength();
        builder.Property(e => e.Hash).HasMaxLength(64).IsFixedLength().IsRequired();

        // Query API (Day 45) filters: entity history, type over time, and correlation lookups.
        builder.HasIndex(e => new { e.EntityId, e.OccurredAtUtc });
        builder.HasIndex(e => new { e.EventType, e.OccurredAtUtc });
        builder.HasIndex(e => e.CorrelationId);
    }
}
