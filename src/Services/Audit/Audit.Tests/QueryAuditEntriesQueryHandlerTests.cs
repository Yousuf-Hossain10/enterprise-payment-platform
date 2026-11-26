using Audit.Application;
using Audit.Domain;

namespace Audit.Tests;

public class QueryAuditEntriesQueryHandlerTests
{
    private sealed class FakeQueryRepository : IAuditQueryRepository
    {
        private readonly List<AuditEntry> _entries;
        public AuditEntryFilter? LastFilter { get; private set; }

        public FakeQueryRepository(int count)
        {
            // Sequence is database-assigned and has a private setter; reflection stands in for the database here.
            _entries = Enumerable.Range(1, count).Select(i =>
            {
                var entry = AuditEntry.Create(Guid.NewGuid(), "PaymentCaptured", "p", "{}", null, DateTime.UtcNow, DateTime.UtcNow, null);
                typeof(AuditEntry).GetProperty(nameof(AuditEntry.Sequence))!.SetValue(entry, (long)i);
                return entry;
            }).ToList();
        }

        public Task<IReadOnlyList<AuditEntry>> QueryAsync(AuditEntryFilter filter, CancellationToken cancellationToken)
        {
            LastFilter = filter;
            IEnumerable<AuditEntry> rows = filter.Order == AuditOrder.NewestFirst
                ? _entries.OrderByDescending(e => e.Sequence).Where(e => filter.AfterSequence is null || e.Sequence < filter.AfterSequence)
                : _entries.OrderBy(e => e.Sequence).Where(e => filter.AfterSequence is null || e.Sequence > filter.AfterSequence);
            return Task.FromResult<IReadOnlyList<AuditEntry>>(rows.Take(filter.Take).ToList());
        }
    }

    private static QueryAuditEntriesQuery Query(
        string? cursor = null, int limit = 50, AuditOrder order = AuditOrder.NewestFirst,
        DateTime? from = null, DateTime? to = null, string? entityId = null) =>
        new(entityId, null, null, from, to, cursor, limit, order);

    [Fact]
    public async Task A_full_page_with_more_rows_beyond_it_returns_a_next_cursor()
    {
        var handler = new QueryAuditEntriesQueryHandler(new FakeQueryRepository(count: 25));

        var result = await handler.HandleAsync(Query(limit: 10), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(10, result.Value!.Items.Count);
        Assert.NotNull(result.Value.NextCursor);
    }

    [Fact]
    public async Task Exactly_a_page_of_rows_returns_no_next_cursor()
    {
        var handler = new QueryAuditEntriesQueryHandler(new FakeQueryRepository(count: 10));

        var result = await handler.HandleAsync(Query(limit: 10), CancellationToken.None);

        Assert.Equal(10, result.Value!.Items.Count);
        Assert.Null(result.Value.NextCursor);
    }

    [Theory]
    [InlineData(AuditOrder.NewestFirst)]
    [InlineData(AuditOrder.OldestFirst)]
    public async Task Following_cursors_visits_every_row_exactly_once(AuditOrder order)
    {
        var handler = new QueryAuditEntriesQueryHandler(new FakeQueryRepository(count: 47));
        var seen = new List<long>();
        string? cursor = null;

        do
        {
            var result = await handler.HandleAsync(Query(cursor, limit: 10, order: order), CancellationToken.None);
            seen.AddRange(result.Value!.Items.Select(e => e.Sequence));
            cursor = result.Value.NextCursor;
        } while (cursor is not null);

        Assert.Equal(47, seen.Count);
        Assert.Equal(47, seen.Distinct().Count());
        Assert.Equal(order == AuditOrder.NewestFirst ? seen.OrderByDescending(s => s) : seen.OrderBy(s => s), seen);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(QueryAuditEntriesQueryHandler.MaxLimit + 1)]
    public async Task An_out_of_range_limit_is_rejected(int limit)
    {
        var handler = new QueryAuditEntriesQueryHandler(new FakeQueryRepository(1));

        var result = await handler.HandleAsync(Query(limit: limit), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Contains("limit", result.Error);
    }

    [Fact]
    public async Task A_time_range_whose_from_is_not_before_its_to_is_rejected()
    {
        var handler = new QueryAuditEntriesQueryHandler(new FakeQueryRepository(1));
        var t = new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc);

        Assert.False((await handler.HandleAsync(Query(from: t, to: t), CancellationToken.None)).IsSuccess);
        Assert.False((await handler.HandleAsync(Query(from: t.AddHours(1), to: t), CancellationToken.None)).IsSuccess);
    }

    [Theory]
    [InlineData("not-a-cursor!!")]
    [InlineData("%%%")]
    public async Task A_malformed_cursor_is_rejected(string cursor)
    {
        var handler = new QueryAuditEntriesQueryHandler(new FakeQueryRepository(1));

        var result = await handler.HandleAsync(Query(cursor), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Contains("cursor", result.Error);
    }

    [Fact]
    public async Task Blank_filters_are_treated_as_absent_and_values_are_trimmed()
    {
        var repository = new FakeQueryRepository(1);
        var handler = new QueryAuditEntriesQueryHandler(repository);

        await handler.HandleAsync(new QueryAuditEntriesQuery("  ", " PaymentCaptured ", "", null, null, null), CancellationToken.None);

        Assert.Null(repository.LastFilter!.EntityId);
        Assert.Equal("PaymentCaptured", repository.LastFilter.EventType);
        Assert.Null(repository.LastFilter.CorrelationId);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(123456789012L)]
    public void A_cursor_round_trips(long sequence)
    {
        Assert.True(AuditCursor.TryDecode(AuditCursor.Encode(sequence), out var decoded));
        Assert.Equal(sequence, decoded);
    }

    [Fact]
    public void An_encoded_cursor_is_url_safe()
    {
        var cursor = AuditCursor.Encode(long.MaxValue);

        Assert.DoesNotContain('+', cursor);
        Assert.DoesNotContain('/', cursor);
        Assert.DoesNotContain('=', cursor);
    }
}
