namespace Payment.Application;

/// <summary>
/// Failure messages the API must tell apart (compared by equality, so a message cannot drift from the status
/// code it maps to).
/// </summary>
public static class PaymentErrors
{
    /// <summary>
    /// Also returned when the payment exists but belongs to someone else: answering "forbidden" would confirm
    /// that the id exists, which is itself information a caller should not get.
    /// </summary>
    public const string PaymentNotFound = "Payment not found.";

    public const string IdempotencyKeyInUse = "This idempotency key has already been used for a different request.";
}
