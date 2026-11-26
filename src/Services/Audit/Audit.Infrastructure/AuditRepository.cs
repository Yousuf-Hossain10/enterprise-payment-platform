using Audit.Application;
using Audit.Domain;
using Microsoft.EntityFrameworkCore;

namespace Audit.Infrastructure;

public class AuditRepository : IAuditRepository
{
    // Arbitrary but fixed: every appender in every process takes the same advisory lock.
    private const long ChainLockKey = 0x4155444954434841; // "AUDITCHA"

    private readonly AuditDbContext _db;

    public AuditRepository(AuditDbContext db) => _db = db;

    public async Task<bool> AppendAsync(
        Guid eventMessageId,
        string eventType,
        string entityId,
        string payload,
        string? correlationId,
        DateTime occurredAtUtc,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        // Appending means "read the current head, then write an entry that links to it". Two
        // concurrent appenders would read the same head and fork the chain, so every append
        // takes a transaction-scoped advisory lock first. It is released automatically on
        // commit or rollback (no cleanup to forget), and being taken before the read means the
        // identity Sequence is assigned in exactly chain order.
        await _db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({ChainLockKey})", cancellationToken);

        // Checked inside the lock so a duplicate delivery racing its twin sees the twin's
        // committed entry rather than also trying to insert.
        if (await _db.AuditEntries.AnyAsync(e => e.EventMessageId == eventMessageId, cancellationToken))
            return false;

        var previousHash = await _db.AuditEntries
            .OrderByDescending(e => e.Sequence)
            .Select(e => e.Hash)
            .FirstOrDefaultAsync(cancellationToken);

        _db.AuditEntries.Add(AuditEntry.Create(
            eventMessageId, eventType, entityId, payload, correlationId,
            occurredAtUtc, DateTime.UtcNow, previousHash));

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
