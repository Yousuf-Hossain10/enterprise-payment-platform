using Audit.Application;
using Audit.Domain;
using Microsoft.EntityFrameworkCore;

namespace Audit.Infrastructure;

public class AuditQueryRepository : IAuditQueryRepository
{
    private readonly AuditDbContext _db;

    public AuditQueryRepository(AuditDbContext db) => _db = db;

    public async Task<IReadOnlyList<AuditEntry>> QueryAsync(AuditEntryFilter filter, CancellationToken cancellationToken)
    {
        var query = _db.AuditEntries.AsNoTracking().AsQueryable();

        if (filter.EntityId is not null)
            query = query.Where(e => e.EntityId == filter.EntityId);
        if (filter.EventType is not null)
            query = query.Where(e => e.EventType == filter.EventType);
        if (filter.CorrelationId is not null)
            query = query.Where(e => e.CorrelationId == filter.CorrelationId);
        if (filter.FromUtc is { } from)
            query = query.Where(e => e.OccurredAtUtc >= from);
        if (filter.ToUtc is { } to)
            query = query.Where(e => e.OccurredAtUtc < to);

        // Keyset ("seek") pagination on the unique, monotonic Sequence: "everything after the
        // last row you saw", which Postgres answers from the index no matter how deep the page is.
        // OFFSET would re-scan and discard every skipped row, getting slower with each page.
        if (filter.Order == AuditOrder.NewestFirst)
        {
            if (filter.AfterSequence is { } before)
                query = query.Where(e => e.Sequence < before);
            query = query.OrderByDescending(e => e.Sequence);
        }
        else
        {
            if (filter.AfterSequence is { } after)
                query = query.Where(e => e.Sequence > after);
            query = query.OrderBy(e => e.Sequence);
        }

        return await query.Take(filter.Take).ToListAsync(cancellationToken);
    }
}
