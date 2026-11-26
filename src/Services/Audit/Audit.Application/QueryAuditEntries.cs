using Audit.Domain;
using BuildingBlocks.Common;

namespace Audit.Application;

public enum AuditOrder
{
    /// <summary>Most recent first (descending chain sequence). The default for browsing an audit trail.</summary>
    NewestFirst,

    /// <summary>Oldest first (ascending chain sequence) - the order the hash chain was written in.</summary>
    OldestFirst
}

/// <param name="EntityId">Exact match on the entity the event is about.</param>
/// <param name="EventType">Exact match on the event type.</param>
/// <param name="CorrelationId">Exact match on the request correlation id.</param>
/// <param name="FromUtc">Inclusive lower bound on OccurredAtUtc.</param>
/// <param name="ToUtc">Exclusive upper bound on OccurredAtUtc.</param>
/// <param name="Cursor">Opaque cursor from a previous page's NextCursor; null for the first page.</param>
/// <param name="Limit">Page size, 1 to <see cref="QueryAuditEntriesQueryHandler.MaxLimit"/>.</param>
public record QueryAuditEntriesQuery(
    string? EntityId,
    string? EventType,
    string? CorrelationId,
    DateTime? FromUtc,
    DateTime? ToUtc,
    string? Cursor,
    int Limit = QueryAuditEntriesQueryHandler.DefaultLimit,
    AuditOrder Order = AuditOrder.NewestFirst);

/// <summary>One page of results plus the cursor for the next, or null when exhausted.</summary>
public record AuditPage(IReadOnlyList<AuditEntry> Items, string? NextCursor);

/// <summary>What the repository is asked for - already validated, cursor already decoded.</summary>
public record AuditEntryFilter(
    string? EntityId,
    string? EventType,
    string? CorrelationId,
    DateTime? FromUtc,
    DateTime? ToUtc,
    long? AfterSequence,
    int Take,
    AuditOrder Order);

public interface IAuditQueryRepository
{
    /// <summary>
    /// Returns up to <see cref="AuditEntryFilter.Take"/> entries matching the filter, in
    /// <see cref="AuditEntryFilter.Order"/>, strictly after <see cref="AuditEntryFilter.AfterSequence"/>
    /// in that order (null = from the start).
    /// </summary>
    Task<IReadOnlyList<AuditEntry>> QueryAsync(AuditEntryFilter filter, CancellationToken cancellationToken);
}

/// <summary>
/// Cursor-paginated, filterable read of the audit log (docs/API-Guidelines.md Pagination:
/// cursors, not offsets, because the table is append-only and offset pagination drifts as new
/// rows arrive). The cursor is the chain Sequence of the last row returned, so a page boundary
/// is stable no matter how many entries are appended while a client is paging.
/// </summary>
public class QueryAuditEntriesQueryHandler
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    private readonly IAuditQueryRepository _entries;

    public QueryAuditEntriesQueryHandler(IAuditQueryRepository entries) => _entries = entries;

    public async Task<Result<AuditPage>> HandleAsync(QueryAuditEntriesQuery query, CancellationToken cancellationToken)
    {
        if (query.Limit is < 1 or > MaxLimit)
            return Result<AuditPage>.Failure($"limit must be between 1 and {MaxLimit}.");

        if (query.FromUtc is { } from && query.ToUtc is { } to && from >= to)
            return Result<AuditPage>.Failure("'from' must be earlier than 'to'.");

        long? afterSequence = null;
        if (!string.IsNullOrEmpty(query.Cursor))
        {
            if (!AuditCursor.TryDecode(query.Cursor, out var decoded))
                return Result<AuditPage>.Failure("cursor is not valid.");
            afterSequence = decoded;
        }

        // Ask for one extra row: its presence is how we know there is a next page, without a
        // COUNT(*) over a table that only grows (API-Guidelines: no total count guaranteed).
        var rows = await _entries.QueryAsync(
            new AuditEntryFilter(
                Normalise(query.EntityId), Normalise(query.EventType), Normalise(query.CorrelationId),
                query.FromUtc?.ToUniversalTime(), query.ToUtc?.ToUniversalTime(),
                afterSequence, query.Limit + 1, query.Order),
            cancellationToken);

        var hasMore = rows.Count > query.Limit;
        var items = hasMore ? rows.Take(query.Limit).ToList() : rows;
        var nextCursor = hasMore ? AuditCursor.Encode(items[^1].Sequence) : null;

        return Result<AuditPage>.Success(new AuditPage(items, nextCursor));
    }

    private static string? Normalise(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
