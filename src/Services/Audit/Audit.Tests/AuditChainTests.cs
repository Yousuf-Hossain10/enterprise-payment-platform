using Audit.Domain;

namespace Audit.Tests;

public class AuditChainTests
{
    private static readonly DateTime Now = new(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc);

    /// <summary>Builds a correctly linked chain of the given length (Sequence is database-assigned, so left at 0 here).</summary>
    private static List<AuditEntry> BuildChain(int length)
    {
        var chain = new List<AuditEntry>();
        string? previous = null;
        for (var i = 0; i < length; i++)
        {
            var entry = AuditEntry.Create(Guid.NewGuid(), "WalletDebited", $"acct-{i}", "{}", null, Now, Now, previous);
            chain.Add(entry);
            previous = entry.Hash;
        }

        return chain;
    }

    [Fact]
    public void An_empty_chain_is_valid()
    {
        Assert.True(AuditChain.Verify([]).IsValid);
    }

    [Fact]
    public void A_correctly_linked_chain_is_valid()
    {
        Assert.True(AuditChain.Verify(BuildChain(25)).IsValid);
    }

    [Fact]
    public void A_removed_middle_entry_is_detected()
    {
        var chain = BuildChain(5);
        chain.RemoveAt(2);

        var result = AuditChain.Verify(chain);

        Assert.False(result.IsValid);
        Assert.Contains("PreviousHash", result.Reason);
    }

    [Fact]
    public void A_removed_first_entry_is_detected_when_verifying_from_the_start()
    {
        var chain = BuildChain(3);
        chain.RemoveAt(0);

        Assert.False(AuditChain.Verify(chain).IsValid);
    }

    [Fact]
    public void Reordered_entries_are_detected()
    {
        var chain = BuildChain(4);
        (chain[1], chain[2]) = (chain[2], chain[1]);

        Assert.False(AuditChain.Verify(chain).IsValid);
    }

    [Fact]
    public void A_later_page_verifies_against_the_hash_the_previous_page_ended_on()
    {
        var chain = BuildChain(6);
        var secondPage = chain.Skip(3).ToList();

        Assert.True(AuditChain.Verify(secondPage, expectedPreviousHash: chain[2].Hash).IsValid);
        Assert.False(AuditChain.Verify(secondPage, expectedPreviousHash: "wrong").IsValid);
    }
}
