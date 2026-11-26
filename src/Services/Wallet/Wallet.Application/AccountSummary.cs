namespace Wallet.Application;

/// <summary>An account as a client sees it: identity, currency and the balance derived from its ledger.</summary>
public record AccountSummary(Guid Id, string Currency, decimal Balance, DateTime CreatedAtUtc);

/// <summary>
/// The error strings the Application layer returns in Result failures that callers (the API) must tell
/// apart. Compared by equality, so a message cannot drift from the status code it maps to.
/// </summary>
public static class WalletErrors
{
    /// <summary>
    /// Also returned when the account exists but belongs to someone else: answering "forbidden" would
    /// confirm that an account id exists, which is itself information an attacker should not get.
    /// </summary>
    public const string AccountNotFound = "Account not found.";

    public const string InsufficientFunds = "Insufficient funds.";
}

/// <summary>Raised by the repository when an owner already has an account in that currency (unique index).</summary>
public class DuplicateAccountException(string message, Exception inner) : Exception(message, inner);
