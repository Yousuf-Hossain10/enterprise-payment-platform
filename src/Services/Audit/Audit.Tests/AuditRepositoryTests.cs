using Audit.Domain;
using Audit.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Audit.Tests;

/// <summary>
/// AuditRepository against a real Postgres, connecting as the restricted audit_writer role
/// exactly as the running service does. Proves the hash chain is built correctly, stays a
/// single unforked chain under heavy concurrency (the advisory lock), that a duplicate
/// message is recorded once, and that tampering is detectable by AuditChain.Verify.
/// </summary>
public class AuditRepositoryTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();
    private string _ownerConnectionString = default!;
    private string _writerConnectionString = default!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        _ownerConnectionString = _postgres.GetConnectionString();

        await using (var connection = new NpgsqlConnection(_ownerConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("CREATE ROLE audit_writer LOGIN PASSWORD 'test-audit-writer';", connection);
            await command.ExecuteNonQueryAsync();
        }

        var options = new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(_ownerConnectionString).Options;
        await using (var db = new AuditDbContext(options))
            await db.Database.MigrateAsync();

        _writerConnectionString = new NpgsqlConnectionStringBuilder(_ownerConnectionString)
        {
            Username = "audit_writer",
            Password = "test-audit-writer"
        }.ConnectionString;
    }

    public async Task DisposeAsync() => await _postgres.DisposeAsync();

    private AuditDbContext NewWriterContext() =>
        new(new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(_writerConnectionString).Options);

    private async Task<bool> AppendAsync(Guid messageId, string entityId = "entity", string? correlationId = null)
    {
        await using var db = NewWriterContext();
        return await new AuditRepository(db).AppendAsync(
            messageId, "PaymentCaptured", entityId, "{\"Amount\":40}", correlationId, DateTime.UtcNow, CancellationToken.None);
    }

    private async Task<List<AuditEntry>> ReadChainAsync()
    {
        await using var db = NewWriterContext();
        return await db.AuditEntries.AsNoTracking().OrderBy(e => e.Sequence).ToListAsync();
    }

    [Fact]
    public async Task The_first_entry_has_no_previous_hash_and_each_later_entry_links_to_its_predecessor()
    {
        await AppendAsync(Guid.NewGuid());
        await AppendAsync(Guid.NewGuid());
        await AppendAsync(Guid.NewGuid());

        var chain = await ReadChainAsync();

        Assert.Equal(3, chain.Count);
        Assert.Null(chain[0].PreviousHash);
        Assert.Equal(chain[0].Hash, chain[1].PreviousHash);
        Assert.Equal(chain[1].Hash, chain[2].PreviousHash);
        Assert.True(AuditChain.Verify(chain).IsValid);
    }

    [Fact]
    public async Task Appending_the_same_message_twice_records_it_once_and_reports_the_duplicate()
    {
        var messageId = Guid.NewGuid();

        var first = await AppendAsync(messageId);
        var second = await AppendAsync(messageId);

        Assert.True(first);
        Assert.False(second);
        Assert.Single(await ReadChainAsync());
    }

    [Fact]
    public async Task A_missing_correlation_id_is_stored_as_null()
    {
        await AppendAsync(Guid.NewGuid(), correlationId: null);
        await AppendAsync(Guid.NewGuid(), correlationId: "corr-7");

        var chain = await ReadChainAsync();

        Assert.Null(chain[0].CorrelationId);
        Assert.Equal("corr-7", chain[1].CorrelationId);
        Assert.True(AuditChain.Verify(chain).IsValid);
    }

    [Fact]
    public async Task Sixty_concurrent_appends_produce_one_unforked_valid_chain()
    {
        var messageIds = Enumerable.Range(0, 60).Select(_ => Guid.NewGuid()).ToList();

        var results = await Task.WhenAll(messageIds.Select(id => Task.Run(() => AppendAsync(id))));

        Assert.All(results, Assert.True);
        var chain = await ReadChainAsync();
        Assert.Equal(60, chain.Count);
        Assert.Equal(messageIds.OrderBy(i => i), chain.Select(e => e.EventMessageId).OrderBy(i => i));
        // No two entries share a predecessor (no fork), and the whole chain verifies in sequence order.
        Assert.Equal(60, chain.Select(e => e.PreviousHash).Distinct().Count());
        Assert.True(AuditChain.Verify(chain).IsValid);
    }

    [Fact]
    public async Task Concurrent_duplicate_deliveries_of_one_message_record_exactly_one_entry()
    {
        var messageId = Guid.NewGuid();

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => AppendAsync(messageId))));

        Assert.Equal(1, results.Count(r => r));
        Assert.Single(await ReadChainAsync());
    }

    [Fact]
    public async Task Tampering_with_a_stored_row_is_detected_by_chain_verification()
    {
        for (var i = 0; i < 4; i++)
            await AppendAsync(Guid.NewGuid(), entityId: $"entity-{i}");
        Assert.True(AuditChain.Verify(await ReadChainAsync()).IsValid);

        // Simulate a privileged attacker/operator who disables the guard trigger, edits history, and
        // re-enables it. The triggers and role grants stop accidents; the hash chain is what makes
        // deliberate tampering by someone who got past them visible.
        var tamperedSequence = (await ReadChainAsync())[1].Sequence;
        await using (var connection = new NpgsqlConnection(_ownerConnectionString))
        {
            await connection.OpenAsync();
            foreach (var sql in new[]
            {
                "ALTER TABLE \"AuditEntries\" DISABLE TRIGGER audit_entries_no_update_delete;",
                $"UPDATE \"AuditEntries\" SET \"Payload\" = '{{\"Amount\":1000000}}' WHERE \"Sequence\" = {tamperedSequence};",
                "ALTER TABLE \"AuditEntries\" ENABLE TRIGGER audit_entries_no_update_delete;"
            })
            {
                await using var command = new NpgsqlCommand(sql, connection);
                await command.ExecuteNonQueryAsync();
            }
        }

        var verification = AuditChain.Verify(await ReadChainAsync());

        Assert.False(verification.IsValid);
        Assert.Equal(tamperedSequence, verification.BrokenAtSequence);
        Assert.Contains("modified", verification.Reason);
    }
}
