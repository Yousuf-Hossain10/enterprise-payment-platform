using Audit.Domain;
using BuildingBlocks.Common;

namespace Audit.Application;

/// <summary>A chain head recorded somewhere the audit database's operator cannot rewrite (see AuditAnchorBackgroundService).</summary>
public record AuditAnchor(long Sequence, string Hash);

/// <param name="FromSequence">First sequence to verify (inclusive); null verifies from the very start of the chain.</param>
/// <param name="Anchor">
/// A previously published head. When supplied, the entry at that sequence must still exist with exactly that
/// hash - which catches a rewrite that recomputed every later hash and so looks internally consistent.
/// </param>
public record VerifyAuditChainQuery(long? FromSequence = null, AuditAnchor? Anchor = null);

/// <summary>
/// Outcome of walking the chain; <see cref="Verification"/> says where it broke, if it did.
/// <see cref="HeadSequence"/>/<see cref="HeadHash"/> are the current end of the chain, i.e. the next anchor.
/// </summary>
public record AuditChainReport(
    ChainVerification Verification, long EntriesChecked, long? LastCheckedSequence,
    long? HeadSequence = null, string? HeadHash = null);

/// <summary>
/// Walks the hash chain in sequence order, a page at a time, and reports the first entry where
/// it stops being valid (an edited row, or a removed/inserted/reordered one). This is what turns
/// the stored hashes into tamper EVIDENCE: nothing prevents a sufficiently privileged operator
/// from editing history, but this check finds it. Paged so verifying a large log never loads it
/// all into memory.
/// </summary>
public class VerifyAuditChainQueryHandler
{
    public const int PageSize = 1000;

    private readonly IAuditQueryRepository _entries;

    public VerifyAuditChainQueryHandler(IAuditQueryRepository entries) => _entries = entries;

    public async Task<Result<AuditChainReport>> HandleAsync(VerifyAuditChainQuery query, CancellationToken cancellationToken)
    {
        if (query.FromSequence is < 0)
            return Result<AuditChainReport>.Failure("fromSequence must not be negative.");
        if (query.Anchor is { } a && (a.Sequence < 1 || string.IsNullOrWhiteSpace(a.Hash)))
            return Result<AuditChainReport>.Failure("an anchor needs both a positive sequence and a hash.");

        // Verifying from the middle needs the hash the first checked entry should link to: that is
        // the hash of its predecessor. The predecessor is looked up, not assumed, so a partial
        // verification still checks the link into the range.
        string? expectedPreviousHash = null;
        var afterSequence = query.FromSequence is > 0 ? query.FromSequence - 1 : null;
        if (afterSequence is { } previousSequence and > 0)
        {
            var predecessor = await _entries.QueryAsync(
                new AuditEntryFilter(null, null, null, null, null, previousSequence + 1, 1, AuditOrder.NewestFirst),
                cancellationToken);
            expectedPreviousHash = predecessor.Count == 1 ? predecessor[0].Hash : null;
        }

        long checkedCount = 0;
        long? lastSequence = null;

        while (true)
        {
            var page = await _entries.QueryAsync(
                new AuditEntryFilter(null, null, null, null, null, afterSequence, PageSize, AuditOrder.OldestFirst),
                cancellationToken);
            if (page.Count == 0)
                break;

            var verification = AuditChain.Verify(page, expectedPreviousHash);
            if (!verification.IsValid)
            {
                // Entries up to the break were fine; report how far the walk got.
                var breakIndex = page.ToList().FindIndex(e => e.Sequence == verification.BrokenAtSequence);
                return Result<AuditChainReport>.Success(new AuditChainReport(
                    verification, checkedCount + Math.Max(breakIndex, 0), lastSequence));
            }

            checkedCount += page.Count;
            lastSequence = page[^1].Sequence;
            expectedPreviousHash = page[^1].Hash;
            afterSequence = lastSequence;

            if (page.Count < PageSize)
                break;
        }

        var head = await _entries.QueryAsync(
            new AuditEntryFilter(null, null, null, null, null, null, 1, AuditOrder.NewestFirst), cancellationToken);
        var headSequence = head.Count == 1 ? head[0].Sequence : (long?)null;
        var headHash = head.Count == 1 ? head[0].Hash : null;

        if (query.Anchor is { } anchor)
        {
            var anchored = await _entries.QueryAsync(
                new AuditEntryFilter(null, null, null, null, null, anchor.Sequence - 1, 1, AuditOrder.OldestFirst), cancellationToken);
            var matches = anchored.Count == 1
                && anchored[0].Sequence == anchor.Sequence
                && string.Equals(anchored[0].Hash, anchor.Hash, StringComparison.Ordinal);

            if (!matches)
            {
                return Result<AuditChainReport>.Success(new AuditChainReport(
                    ChainVerification.Broken(anchor.Sequence,
                        "The anchored entry no longer exists with the anchored hash (history was rewritten or truncated)."),
                    checkedCount, lastSequence, headSequence, headHash));
            }
        }

        return Result<AuditChainReport>.Success(new AuditChainReport(ChainVerification.Valid, checkedCount, lastSequence, headSequence, headHash));
    }
}
