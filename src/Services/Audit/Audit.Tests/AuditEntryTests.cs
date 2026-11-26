using Audit.Domain;

namespace Audit.Tests;

public class AuditEntryTests
{
    private static readonly DateTime Occurred = new(2026, 11, 27, 10, 30, 0, DateTimeKind.Utc);

    private static AuditEntry NewEntry(
        Guid? messageId = null,
        string eventType = "PaymentCaptured",
        string entityId = "payment-1",
        string payload = "{\"Amount\":40}",
        string? correlationId = "corr-1",
        string? previousHash = null) =>
        AuditEntry.Create(messageId ?? Guid.NewGuid(), eventType, entityId, payload, correlationId, Occurred, Occurred, previousHash);

    [Fact]
    public void Create_computes_a_64_character_lowercase_hex_hash()
    {
        var entry = NewEntry();

        Assert.Equal(64, entry.Hash.Length);
        Assert.Matches("^[0-9a-f]{64}$", entry.Hash);
    }

    [Fact]
    public void Recomputing_the_hash_of_an_untouched_entry_matches_the_stored_hash()
    {
        var entry = NewEntry(previousHash: new string('a', 64));

        Assert.Equal(entry.Hash, entry.RecomputeHash());
    }

    [Fact]
    public void ComputeHash_is_deterministic_for_identical_input()
    {
        var id = Guid.NewGuid();
        var messageId = Guid.NewGuid();

        var first = AuditEntry.ComputeHash(id, messageId, "WalletDebited", "acct-1", "{}", "corr", Occurred, null);
        var second = AuditEntry.ComputeHash(id, messageId, "WalletDebited", "acct-1", "{}", "corr", Occurred, null);

        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData("eventType")]
    [InlineData("entityId")]
    [InlineData("payload")]
    [InlineData("correlationId")]
    [InlineData("occurredAt")]
    [InlineData("previousHash")]
    [InlineData("messageId")]
    [InlineData("id")]
    public void Changing_any_hashed_field_changes_the_hash(string field)
    {
        var id = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var baseline = AuditEntry.ComputeHash(id, messageId, "WalletDebited", "acct-1", "{}", "corr", Occurred, "prev");

        var changed = field switch
        {
            "eventType" => AuditEntry.ComputeHash(id, messageId, "WalletCredited", "acct-1", "{}", "corr", Occurred, "prev"),
            "entityId" => AuditEntry.ComputeHash(id, messageId, "WalletDebited", "acct-2", "{}", "corr", Occurred, "prev"),
            "payload" => AuditEntry.ComputeHash(id, messageId, "WalletDebited", "acct-1", "{ }", "corr", Occurred, "prev"),
            "correlationId" => AuditEntry.ComputeHash(id, messageId, "WalletDebited", "acct-1", "{}", "corr2", Occurred, "prev"),
            "occurredAt" => AuditEntry.ComputeHash(id, messageId, "WalletDebited", "acct-1", "{}", "corr", Occurred.AddTicks(10), "prev"),
            "previousHash" => AuditEntry.ComputeHash(id, messageId, "WalletDebited", "acct-1", "{}", "corr", Occurred, "other"),
            "messageId" => AuditEntry.ComputeHash(id, Guid.NewGuid(), "WalletDebited", "acct-1", "{}", "corr", Occurred, "prev"),
            _ => AuditEntry.ComputeHash(Guid.NewGuid(), messageId, "WalletDebited", "acct-1", "{}", "corr", Occurred, "prev"),
        };

        Assert.NotEqual(baseline, changed);
    }

    [Fact]
    public void Adjacent_fields_cannot_be_shifted_to_collide()
    {
        // "ab"|"c" vs "a"|"bc" - a naive concatenation without a separator would collide.
        var id = Guid.NewGuid();
        var messageId = Guid.NewGuid();

        var left = AuditEntry.ComputeHash(id, messageId, "ab", "c", "{}", "corr", Occurred, null);
        var right = AuditEntry.ComputeHash(id, messageId, "a", "bc", "{}", "corr", Occurred, null);

        Assert.NotEqual(left, right);
    }

    [Fact]
    public void A_null_previous_hash_is_distinct_from_a_present_one()
    {
        var id = Guid.NewGuid();
        var messageId = Guid.NewGuid();

        var genesis = AuditEntry.ComputeHash(id, messageId, "T", "e", "{}", "c", Occurred, null);
        var chained = AuditEntry.ComputeHash(id, messageId, "T", "e", "{}", "c", Occurred, "x");

        Assert.NotEqual(genesis, chained);
    }

    [Fact]
    public void Hash_is_independent_of_the_local_time_zone_representation_of_the_timestamp()
    {
        var id = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var utc = new DateTime(2026, 11, 27, 10, 30, 0, DateTimeKind.Utc);

        var fromUtc = AuditEntry.ComputeHash(id, messageId, "T", "e", "{}", "c", utc, null);
        var fromLocal = AuditEntry.ComputeHash(id, messageId, "T", "e", "{}", "c", utc.ToLocalTime(), null);

        Assert.Equal(fromUtc, fromLocal);
    }

    [Fact]
    public void Sub_microsecond_ticks_do_not_affect_the_hash_because_the_database_cannot_store_them()
    {
        var id = Guid.NewGuid();
        var messageId = Guid.NewGuid();

        var withExtraTicks = AuditEntry.ComputeHash(id, messageId, "T", "e", "{}", "c", Occurred.AddTicks(7), null);
        var truncated = AuditEntry.ComputeHash(id, messageId, "T", "e", "{}", "c", Occurred, null);

        Assert.Equal(truncated, withExtraTicks);
    }

    [Fact]
    public void Create_stores_timestamps_at_microsecond_precision()
    {
        var entry = AuditEntry.Create(Guid.NewGuid(), "T", "e", "{}", "c", Occurred.AddTicks(7), Occurred.AddTicks(3), null);

        Assert.Equal(0, entry.OccurredAtUtc.Ticks % 10);
        Assert.Equal(0, entry.RecordedAtUtc.Ticks % 10);
        Assert.Equal(entry.Hash, entry.RecomputeHash());
    }

    [Fact]
    public void Create_rejects_an_empty_event_message_id()
    {
        Assert.Throws<ArgumentException>(() => NewEntry(messageId: Guid.Empty));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Create_rejects_blank_required_text_fields(string blank)
    {
        Assert.Throws<ArgumentException>(() => NewEntry(eventType: blank));
        Assert.Throws<ArgumentException>(() => NewEntry(entityId: blank));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void A_missing_or_blank_correlation_id_is_recorded_as_null(string? correlationId)
    {
        var entry = NewEntry(correlationId: correlationId!);

        Assert.Null(entry.CorrelationId);
        Assert.Equal(entry.Hash, entry.RecomputeHash());
    }

    [Fact]
    public void Create_accepts_an_empty_payload_but_not_a_null_one()
    {
        Assert.NotNull(NewEntry(payload: string.Empty));
        Assert.Throws<ArgumentNullException>(() => NewEntry(payload: null!));
    }
}
