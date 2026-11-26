using System.Diagnostics;
using Audit.Application;
using Audit.Domain;
using Audit.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit.Abstractions;

namespace Audit.Tests;

/// <summary>One Postgres, seeded once with 50,000 chained entries, shared by every test in the class.</summary>
public class AuditPerfFixture : IAsyncLifetime
{
    public const int TotalEntries = 50_000;
    public const int EntityCount = 2_000;
    public static readonly string[] EventTypes = ["WalletDebited", "WalletCredited", "PaymentCaptured", "PaymentFailed", "RefundIssued"];
    public static readonly DateTime Start = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();
    public string OwnerConnectionString { get; private set; } = default!;
    public string WriterConnectionString { get; private set; } = default!;
    public TimeSpan SeedDuration { get; private set; }

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        OwnerConnectionString = _postgres.GetConnectionString();

        await using (var connection = new NpgsqlConnection(OwnerConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("CREATE ROLE audit_writer LOGIN PASSWORD 'test-audit-writer';", connection);
            await command.ExecuteNonQueryAsync();
        }

        await using (var db = new AuditDbContext(new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(OwnerConnectionString).Options))
            await db.Database.MigrateAsync();

        WriterConnectionString = new NpgsqlConnectionStringBuilder(OwnerConnectionString)
        {
            Username = "audit_writer",
            Password = "test-audit-writer"
        }.ConnectionString;

        await SeedAsync();
    }

    public async Task DisposeAsync() => await _postgres.DisposeAsync();

    private async Task SeedAsync()
    {
        var stopwatch = Stopwatch.StartNew();
        var random = new Random(42);
        var step = TimeSpan.FromDays(90).Ticks / TotalEntries;
        string? previousHash = null;

        // Binary COPY streams rows in exactly the order written, so the identity Sequence the database
        // assigns equals chain order. (EF's AddRange + SaveChanges gives no insert-order guarantee, which
        // would put Sequence and the hash chain out of step - production appends one entry per
        // transaction under an advisory lock, see AuditRepository, so it is unaffected.) Runs as
        // audit_writer: COPY needs only INSERT, and Sequence is omitted from the column list.
        await using (var writer = new NpgsqlConnection(WriterConnectionString))
        {
            await writer.OpenAsync();
            await using var import = await writer.BeginBinaryImportAsync(
                "COPY \"AuditEntries\" (\"Id\",\"EventMessageId\",\"EventType\",\"EntityId\",\"Payload\",\"CorrelationId\"," +
                "\"OccurredAtUtc\",\"RecordedAtUtc\",\"PreviousHash\",\"Hash\") FROM STDIN (FORMAT BINARY)");

            for (var i = 0; i < TotalEntries; i++)
            {
                var occurred = Start.AddTicks(step * i);
                var entry = AuditEntry.Create(
                    Guid.NewGuid(),
                    EventTypes[i % EventTypes.Length],
                    $"entity-{random.Next(EntityCount)}",
                    "{\"Amount\":40.0,\"Reference\":\"order-" + i + "\"}",
                    i % 4 == 0 ? $"corr-{i / 4}" : null,
                    occurred, occurred, previousHash);
                previousHash = entry.Hash;

                await import.StartRowAsync();
                await import.WriteAsync(entry.Id, NpgsqlTypes.NpgsqlDbType.Uuid);
                await import.WriteAsync(entry.EventMessageId, NpgsqlTypes.NpgsqlDbType.Uuid);
                await import.WriteAsync(entry.EventType, NpgsqlTypes.NpgsqlDbType.Varchar);
                await import.WriteAsync(entry.EntityId, NpgsqlTypes.NpgsqlDbType.Varchar);
                await import.WriteAsync(entry.Payload, NpgsqlTypes.NpgsqlDbType.Text);
                await import.WriteAsync(entry.CorrelationId, NpgsqlTypes.NpgsqlDbType.Varchar);
                await import.WriteAsync(entry.OccurredAtUtc, NpgsqlTypes.NpgsqlDbType.TimestampTz);
                await import.WriteAsync(entry.RecordedAtUtc, NpgsqlTypes.NpgsqlDbType.TimestampTz);
                await import.WriteAsync(entry.PreviousHash, NpgsqlTypes.NpgsqlDbType.Char);
                await import.WriteAsync(entry.Hash, NpgsqlTypes.NpgsqlDbType.Char);
            }

            await import.CompleteAsync();
        }

        // Statistics, as a real database would have after autovacuum - the planner's choices in the
        // tests below are only meaningful against them.
        await using var connection = new NpgsqlConnection(OwnerConnectionString);
        await connection.OpenAsync();
        await using var analyze = new NpgsqlCommand("ANALYZE \"AuditEntries\";", connection);
        await analyze.ExecuteNonQueryAsync();

        SeedDuration = stopwatch.Elapsed;
    }
}

/// <summary>
/// Phase 9's volume check ("seed 50k+ rows and check response times"): 50,000 chained entries
/// spread over 2,000 entities, 5 event types and 90 days are written through the real
/// AuditRepository-shaped insert path (hash chain intact), then every query shape the API offers
/// is timed against the real handlers and a real Postgres, and the plans are inspected so the
/// result does not depend on a lucky small table. Thresholds are deliberately generous (a CI box
/// is not a tuned server) - they exist to catch an accidental sequential scan or O(n) page, not to
/// benchmark; the measured numbers are written to the test output.
/// </summary>
public class AuditQueryPerformanceTests : IClassFixture<AuditPerfFixture>
{
    private const int TotalEntries = AuditPerfFixture.TotalEntries;
    private static readonly DateTime Start = AuditPerfFixture.Start;

    private readonly ITestOutputHelper _output;
    private readonly AuditPerfFixture _fixture;
    private string _ownerConnectionString => _fixture.OwnerConnectionString;
    private string _writerConnectionString => _fixture.WriterConnectionString;

    public AuditQueryPerformanceTests(AuditPerfFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
        _output.WriteLine($"(seeded {TotalEntries:N0} chained entries once, in {fixture.SeedDuration.TotalSeconds:F1}s)");
    }

    private AuditDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(_writerConnectionString).Options);

    private async Task<TimeSpan> TimeQueryAsync(string name, QueryAuditEntriesQuery query, int expectedAtLeast = 1)
    {
        TimeSpan worst = TimeSpan.Zero;
        var times = new List<double>();

        for (var run = 0; run < 7; run++)
        {
            await using var db = NewContext();
            var handler = new QueryAuditEntriesQueryHandler(new AuditQueryRepository(db));

            var stopwatch = Stopwatch.StartNew();
            var result = await handler.HandleAsync(query, CancellationToken.None);
            stopwatch.Stop();

            Assert.True(result.IsSuccess, result.Error);
            Assert.True(result.Value!.Items.Count >= expectedAtLeast, $"{name}: expected at least {expectedAtLeast} rows");
            if (run > 0) // run 0 is the cold run (connection + plan cache); report it but judge the warm ones
            {
                times.Add(stopwatch.Elapsed.TotalMilliseconds);
                if (stopwatch.Elapsed > worst) worst = stopwatch.Elapsed;
            }
        }

        times.Sort();
        _output.WriteLine($"{name,-46} median {times[times.Count / 2],7:F1} ms   worst {worst.TotalMilliseconds,7:F1} ms");
        return worst;
    }

    [Fact]
    public async Task Every_query_shape_stays_fast_over_fifty_thousand_entries()
    {
        var limit = TimeSpan.FromMilliseconds(500);
        var anyEntity = "entity-7";

        var timings = new[]
        {
            await TimeQueryAsync("first page, newest first (limit 50)", new(null, null, null, null, null, null)),
            await TimeQueryAsync("first page, oldest first", new(null, null, null, null, null, null, 50, AuditOrder.OldestFirst)),
            await TimeQueryAsync("deep page, newest first (cursor near start)", new(null, null, null, null, null, AuditCursor.Encode(150))),
            await TimeQueryAsync("deep page, oldest first (cursor near end)", new(null, null, null, null, null, AuditCursor.Encode(TotalEntries - 100), 50, AuditOrder.OldestFirst)),
            await TimeQueryAsync("by entity", new(anyEntity, null, null, null, null, null)),
            await TimeQueryAsync("by entity, oldest first", new(anyEntity, null, null, null, null, null, 50, AuditOrder.OldestFirst)),
            await TimeQueryAsync("by event type (20% of rows)", new(null, "PaymentFailed", null, null, null, null)),
            await TimeQueryAsync("by event type + 1-day range", new(null, "PaymentCaptured", null, Start.AddDays(40), Start.AddDays(41), null)),
            await TimeQueryAsync("by time range only (1 day)", new(null, null, null, Start.AddDays(10), Start.AddDays(11), null)),
            await TimeQueryAsync("by correlation id", new(null, null, "corr-2500", null, null, null)),
            await TimeQueryAsync("entity + type + range", new(anyEntity, "WalletDebited", null, Start, Start.AddDays(90), null)),
        };

        Assert.All(timings, t => Assert.True(t < limit, $"a query took {t.TotalMilliseconds:F0} ms (limit {limit.TotalMilliseconds:F0} ms)"));
    }

    [Fact]
    public async Task Walking_the_entire_log_page_by_page_takes_constant_time_per_page()
    {
        // The keyset-pagination claim in numbers: the last page must cost about what the first does.
        // (With OFFSET, page N costs O(N) and this would grow roughly linearly.)
        var perPage = new List<double>();
        string? cursor = null;
        var seen = 0;

        do
        {
            await using var db = NewContext();
            var handler = new QueryAuditEntriesQueryHandler(new AuditQueryRepository(db));
            var stopwatch = Stopwatch.StartNew();
            var result = await handler.HandleAsync(
                new QueryAuditEntriesQuery(null, null, null, null, null, cursor, QueryAuditEntriesQueryHandler.MaxLimit, AuditOrder.OldestFirst),
                CancellationToken.None);
            stopwatch.Stop();

            perPage.Add(stopwatch.Elapsed.TotalMilliseconds);
            seen += result.Value!.Items.Count;
            cursor = result.Value.NextCursor;
        } while (cursor is not null);

        var firstFive = perPage.Take(5).Average();
        var lastFive = perPage.TakeLast(5).Average();
        _output.WriteLine($"{perPage.Count} pages of {QueryAuditEntriesQueryHandler.MaxLimit}: first-5 avg {firstFive:F1} ms, last-5 avg {lastFive:F1} ms");

        Assert.Equal(TotalEntries, seen);
        // Generous: last pages may not cost more than 5x the first (plus an absolute floor for noise).
        Assert.True(lastFive < Math.Max(firstFive * 5, 50), $"deep pages are slower: {firstFive:F1} ms -> {lastFive:F1} ms");
    }

    [Fact]
    public async Task Verifying_the_whole_fifty_thousand_entry_chain_succeeds()
    {
        await using var db = NewContext();
        var handler = new VerifyAuditChainQueryHandler(new AuditQueryRepository(db));

        var stopwatch = Stopwatch.StartNew();
        var result = await handler.HandleAsync(new VerifyAuditChainQuery(), CancellationToken.None);
        stopwatch.Stop();
        _output.WriteLine($"Full chain verification of {TotalEntries:N0} entries: {stopwatch.Elapsed.TotalSeconds:F2}s");

        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.Verification.IsValid, result.Value.Verification.Reason);
        Assert.Equal(TotalEntries, result.Value.EntriesChecked);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(60), $"verification took {stopwatch.Elapsed.TotalSeconds:F1}s");
    }

    [Theory]
    [InlineData("newest page", "WHERE TRUE ORDER BY \"Sequence\" DESC LIMIT 51")]
    [InlineData("deep keyset page", "WHERE \"Sequence\" < 150 ORDER BY \"Sequence\" DESC LIMIT 51")]
    [InlineData("by entity", "WHERE \"EntityId\" = 'entity-7' ORDER BY \"Sequence\" DESC LIMIT 51")]
    [InlineData("by correlation id", "WHERE \"CorrelationId\" = 'corr-2500' ORDER BY \"Sequence\" DESC LIMIT 51")]
    [InlineData("type + time range", "WHERE \"EventType\" = 'PaymentCaptured' AND \"OccurredAtUtc\" >= '2026-09-10' AND \"OccurredAtUtc\" < '2026-09-11' ORDER BY \"Sequence\" DESC LIMIT 51")]
    public async Task The_query_plan_uses_an_index_rather_than_scanning_the_table(string name, string clause)
    {
        await using var connection = new NpgsqlConnection(_ownerConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"EXPLAIN SELECT * FROM \"AuditEntries\" {clause}", connection);

        var plan = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
                plan.Add(reader.GetString(0));

        _output.WriteLine($"{name}:\n  " + string.Join("\n  ", plan));
        Assert.DoesNotContain(plan, line => line.Contains("Seq Scan"));
    }
}
