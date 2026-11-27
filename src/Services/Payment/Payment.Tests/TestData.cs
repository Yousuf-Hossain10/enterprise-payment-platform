namespace Payment.Tests;

internal static class TestData
{
    /// <summary>The user who creates and captures payments in tests that are not about ownership.</summary>
    public static readonly Guid Owner = Guid.Parse("0a0a0a0a-0000-0000-0000-000000000001");

    /// <summary>A different user, for tests about ownership.</summary>
    public static readonly Guid Stranger = Guid.Parse("0b0b0b0b-0000-0000-0000-000000000002");
}
