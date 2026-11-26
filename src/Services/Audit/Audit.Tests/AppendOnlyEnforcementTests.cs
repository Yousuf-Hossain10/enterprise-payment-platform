using Audit.Domain;
using Audit.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Audit.Tests;

/// <summary>
/// Proves, against a real Postgres, that AuditEntries is append-only at the DATABASE level -
/// the Day 43 requirement ("not just application-level convention"). Three layers are
/// checked independently:
///   1. the restricted `audit_writer` role the service runs as can only SELECT and INSERT
///      (UPDATE/DELETE/TRUNCATE -> 42501 insufficient_privilege);
///   2. triggers reject UPDATE/DELETE/TRUNCATE even for the table OWNER (23001 restrict_violation),
///      which privileges alone cannot do since an owner can re-grant itself anything;
///   3. the unique indexes that make recording idempotent and the chain order unforgeable.
/// Migrations run as the container's superuser (the "owner"); the service identity is audit_writer.
/// </summary>
public class AppendOnlyEnforcementTests : IAsyncLifetime
{
    private const string WriterPassword = "test-audit-writer";
    private const string InsufficientPrivilege = "42501";
    private const string RestrictViolation = "23001";
    private const string UniqueViolation = "23505";
    private const string GeneratedAlwaysViolation = "428C9";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();
    private string _ownerConnectionString = default!;
    private string _writerConnectionString = default!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        _ownerConnectionString = _postgres.GetConnectionString();

        // Mirrors infra/postgres-init: the role exists BEFORE the migration so the migration's
        // conditional grant applies.
        await ExecuteAsync(_ownerConnectionString, $"CREATE ROLE audit_writer LOGIN PASSWORD '{WriterPassword}';");

        var options = new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(_ownerConnectionString).Options;
        await using (var db = new AuditDbContext(options))
            await db.Database.MigrateAsync();

        _writerConnectionString = new NpgsqlConnectionStringBuilder(_ownerConnectionString)
        {
            Username = "audit_writer",
            Password = WriterPassword
        }.ConnectionString;
    }

    public async Task DisposeAsync() => await _postgres.DisposeAsync();

    private static async Task<int> ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> SqlStateOfFailureAsync(string connectionString, string sql)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connectionString, sql));
        return ex.SqlState;
    }

    private async Task<AuditEntry> InsertAsWriterAsync(string? previousHash = null)
    {
        var entry = AuditEntry.Create(
            Guid.NewGuid(), "PaymentCaptured", "payment-1", "{\"Amount\":40}", "corr-1",
            DateTime.UtcNow, DateTime.UtcNow, previousHash);

        var options = new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(_writerConnectionString).Options;
        await using var db = new AuditDbContext(options);
        db.AuditEntries.Add(entry);
        await db.SaveChangesAsync();
        return entry;
    }

    [Fact]
    public async Task The_writer_role_can_insert_and_read_back_an_entry_with_a_database_assigned_sequence()
    {
        var entry = await InsertAsWriterAsync();

        var options = new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(_writerConnectionString).Options;
        await using var db = new AuditDbContext(options);
        var stored = await db.AuditEntries.SingleAsync(e => e.Id == entry.Id);

        Assert.True(stored.Sequence > 0);
        Assert.Equal(entry.Hash, stored.Hash);
        // The whole point of storing payload as text: the stored entry still verifies after a round trip.
        Assert.Equal(stored.Hash, stored.RecomputeHash());
    }

    [Fact]
    public async Task Sequence_increases_with_each_insert()
    {
        var first = await InsertAsWriterAsync();
        var second = await InsertAsWriterAsync(previousHash: first.Hash);

        var options = new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(_writerConnectionString).Options;
        await using var db = new AuditDbContext(options);
        var firstSeq = await db.AuditEntries.Where(e => e.Id == first.Id).Select(e => e.Sequence).SingleAsync();
        var secondSeq = await db.AuditEntries.Where(e => e.Id == second.Id).Select(e => e.Sequence).SingleAsync();

        Assert.True(secondSeq > firstSeq);
    }

    [Theory]
    [InlineData("UPDATE \"AuditEntries\" SET \"Payload\" = 'tampered'")]
    [InlineData("DELETE FROM \"AuditEntries\"")]
    [InlineData("TRUNCATE TABLE \"AuditEntries\"")]
    public async Task The_writer_role_cannot_update_delete_or_truncate(string statement)
    {
        await InsertAsWriterAsync();

        Assert.Equal(InsufficientPrivilege, await SqlStateOfFailureAsync(_writerConnectionString, statement));
    }

    [Theory]
    [InlineData("UPDATE \"AuditEntries\" SET \"Payload\" = 'tampered'")]
    [InlineData("DELETE FROM \"AuditEntries\"")]
    [InlineData("TRUNCATE TABLE \"AuditEntries\"")]
    public async Task Even_the_table_owner_is_blocked_by_the_triggers(string statement)
    {
        await InsertAsWriterAsync();

        Assert.Equal(RestrictViolation, await SqlStateOfFailureAsync(_ownerConnectionString, statement));
    }

    [Fact]
    public async Task A_blocked_mutation_leaves_the_stored_entry_unchanged()
    {
        var entry = await InsertAsWriterAsync();

        await SqlStateOfFailureAsync(_ownerConnectionString, "UPDATE \"AuditEntries\" SET \"Payload\" = 'tampered'");
        await SqlStateOfFailureAsync(_ownerConnectionString, "DELETE FROM \"AuditEntries\"");

        var options = new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(_writerConnectionString).Options;
        await using var db = new AuditDbContext(options);
        var stored = await db.AuditEntries.SingleAsync(e => e.Id == entry.Id);
        Assert.Equal(entry.Payload, stored.Payload);
        Assert.Equal(stored.Hash, stored.RecomputeHash());
    }

    [Fact]
    public async Task The_same_event_message_cannot_be_recorded_twice()
    {
        var messageId = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(_writerConnectionString).Options;

        await using (var db = new AuditDbContext(options))
        {
            db.AuditEntries.Add(AuditEntry.Create(messageId, "T", "e", "{}", "c", DateTime.UtcNow, DateTime.UtcNow, null));
            await db.SaveChangesAsync();
        }

        await using (var db = new AuditDbContext(options))
        {
            db.AuditEntries.Add(AuditEntry.Create(messageId, "T", "e", "{}", "c", DateTime.UtcNow, DateTime.UtcNow, null));
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal(UniqueViolation, ((PostgresException)ex.InnerException!).SqlState);
        }
    }

    [Fact]
    public async Task A_client_cannot_supply_its_own_sequence_value()
    {
        // GENERATED ALWAYS identity: an explicit value is rejected, so the chain order cannot be forged.
        var sql = $"""
            INSERT INTO "AuditEntries"
              ("Id","Sequence","EventMessageId","EventType","EntityId","Payload","CorrelationId","OccurredAtUtc","RecordedAtUtc","Hash")
            VALUES ('{Guid.NewGuid()}', 999, '{Guid.NewGuid()}', 'T', 'e', 'x', 'c', now(), now(), '{new string('a', 64)}');
            """;

        Assert.Equal(GeneratedAlwaysViolation, await SqlStateOfFailureAsync(_writerConnectionString, sql));
    }
}
