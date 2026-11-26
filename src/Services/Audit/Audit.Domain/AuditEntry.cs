using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Audit.Domain;

/// <summary>
/// One immutable record of something that happened anywhere in the platform.
/// Immutable in the model (init-only, created through <see cref="Create"/>) and in the
/// database (see the AddAuditEntries migration: the application role has no UPDATE or
/// DELETE grant, and triggers reject both even for the table owner).
///
/// Entries form a hash chain: <see cref="Hash"/> covers this entry's content plus
/// <see cref="PreviousHash"/>, so altering or removing any historical row breaks every
/// later hash. That makes tampering detectable, not impossible - appropriate for a
/// simulation without an external anchor (e.g. a notarised head hash).
/// </summary>
public sealed class AuditEntry
{
    private AuditEntry()
    {
    }

    public Guid Id { get; init; }

    /// <summary>
    /// Position in the chain, assigned by the database on insert. The chain is defined
    /// by this order, not by timestamps - two events can share an OccurredAtUtc.
    /// </summary>
    public long Sequence { get; private set; }

    /// <summary>
    /// The AMQP MessageId (the publisher's OutboxMessage.Id) of the event that produced
    /// this entry. Unique, so a redelivered message can never be recorded twice.
    /// </summary>
    public Guid EventMessageId { get; init; }

    public string EventType { get; init; } = default!;

    /// <summary>The entity the event is about (payment id, account id, ...), for lookups.</summary>
    public string EntityId { get; init; } = default!;

    /// <summary>
    /// The event body exactly as received. Stored as text, not jsonb, because jsonb
    /// normalises whitespace and key order - the stored bytes must be the hashed bytes.
    /// </summary>
    public string Payload { get; init; } = default!;

    /// <summary>
    /// The request correlation id the event was published under, or null when the publisher
    /// did not carry one. Null is recorded as null rather than a made-up value: the log is
    /// immutable, so a fabricated id could never be corrected later.
    /// </summary>
    public string? CorrelationId { get; init; }

    /// <summary>When the event happened, according to the publishing service.</summary>
    public DateTime OccurredAtUtc { get; init; }

    /// <summary>When the Audit Service recorded it.</summary>
    public DateTime RecordedAtUtc { get; init; }

    /// <summary>Hash of the preceding entry, or null for the first entry in the chain.</summary>
    public string? PreviousHash { get; init; }

    /// <summary>Lowercase hex SHA-256 over this entry's content and <see cref="PreviousHash"/>.</summary>
    public string Hash { get; init; } = default!;

    public static AuditEntry Create(
        Guid eventMessageId,
        string eventType,
        string entityId,
        string payload,
        string? correlationId,
        DateTime occurredAtUtc,
        DateTime recordedAtUtc,
        string? previousHash)
    {
        if (eventMessageId == Guid.Empty)
            throw new ArgumentException("An audit entry must reference the event message that produced it.", nameof(eventMessageId));
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        ArgumentNullException.ThrowIfNull(payload);
        correlationId = string.IsNullOrWhiteSpace(correlationId) ? null : correlationId;

        // Postgres timestamptz stores microseconds; .NET DateTime carries 100ns ticks. Truncate
        // up front so what is hashed is exactly what the database will hand back later.
        occurredAtUtc = TruncateToMicroseconds(occurredAtUtc);
        recordedAtUtc = TruncateToMicroseconds(recordedAtUtc);

        var id = Guid.NewGuid();
        return new AuditEntry
        {
            Id = id,
            EventMessageId = eventMessageId,
            EventType = eventType,
            EntityId = entityId,
            Payload = payload,
            CorrelationId = correlationId,
            OccurredAtUtc = occurredAtUtc,
            RecordedAtUtc = recordedAtUtc,
            PreviousHash = previousHash,
            Hash = ComputeHash(id, eventMessageId, eventType, entityId, payload, correlationId, occurredAtUtc, previousHash)
        };
    }

    /// <summary>
    /// Recomputes this entry's hash from its stored fields - used by chain verification
    /// to detect an entry whose content no longer matches the hash it was recorded with.
    /// </summary>
    public string RecomputeHash() =>
        ComputeHash(Id, EventMessageId, EventType, EntityId, Payload, CorrelationId, OccurredAtUtc, PreviousHash);

    /// <summary>Drops sub-microsecond ticks (1 microsecond = 10 ticks) and normalises to UTC.</summary>
    public static DateTime TruncateToMicroseconds(DateTime value)
    {
        var utc = value.ToUniversalTime();
        return new DateTime(utc.Ticks - utc.Ticks % 10, DateTimeKind.Utc);
    }

    public static string ComputeHash(
        Guid id,
        Guid eventMessageId,
        string eventType,
        string entityId,
        string payload,
        string? correlationId,
        DateTime occurredAtUtc,
        string? previousHash)
    {
        // Fields are joined with the ASCII unit separator (0x1F), which cannot appear in
        // an event type, id or hex hash, so field boundaries are unambiguous ("ab"+"c"
        // can never collide with "a"+"bc"). RecordedAtUtc is deliberately excluded: it is
        // operational metadata. OccurredAtUtc is normalised to UTC at microsecond precision (what
        // Postgres stores) so a value that survives a database round trip hashes identically.
        const char separator = '\u001f';
        var canonical = string.Join(separator,
            id.ToString("D"),
            eventMessageId.ToString("D"),
            eventType,
            entityId,
            payload,
            correlationId ?? string.Empty,
            TruncateToMicroseconds(occurredAtUtc).ToString("O", CultureInfo.InvariantCulture),
            previousHash ?? string.Empty);

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }
}
