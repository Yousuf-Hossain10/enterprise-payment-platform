namespace Audit.Domain;

/// <summary>Where, if anywhere, a hash chain stopped being valid.</summary>
public sealed record ChainVerification(bool IsValid, long? BrokenAtSequence, string? Reason)
{
    public static ChainVerification Valid { get; } = new(true, null, null);

    public static ChainVerification Broken(long sequence, string reason) => new(false, sequence, reason);
}

/// <summary>
/// Verifies a run of <see cref="AuditEntry"/> rows in chain order (ascending
/// <see cref="AuditEntry.Sequence"/>). Two things are checked per entry: its stored hash
/// still matches its own content (detects an edited row), and its PreviousHash equals the
/// preceding entry's hash (detects a deleted, inserted or reordered row).
/// </summary>
public static class AuditChain
{
    /// <param name="entries">Entries ordered by ascending sequence.</param>
    /// <param name="expectedPreviousHash">
    /// The hash the first supplied entry must link to: null when the sequence starts at the
    /// beginning of the chain, or the last verified hash when verifying a later page.
    /// </param>
    public static ChainVerification Verify(IEnumerable<AuditEntry> entries, string? expectedPreviousHash = null)
    {
        var expected = expectedPreviousHash;

        foreach (var entry in entries)
        {
            if (!string.Equals(entry.PreviousHash, expected, StringComparison.Ordinal))
                return ChainVerification.Broken(entry.Sequence, "PreviousHash does not match the preceding entry (a row was removed, inserted or reordered).");

            if (!string.Equals(entry.Hash, entry.RecomputeHash(), StringComparison.Ordinal))
                return ChainVerification.Broken(entry.Sequence, "Stored hash does not match the entry's content (the row was modified).");

            expected = entry.Hash;
        }

        return ChainVerification.Valid;
    }
}
