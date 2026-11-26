namespace Audit.Application;

public interface IAuditRepository
{
    /// <summary>
    /// Appends one entry to the end of the hash chain and returns true, or returns false
    /// without writing anything if an entry for <paramref name="eventMessageId"/> already
    /// exists (a redelivered message). Implementations must serialise appends so the chain
    /// cannot fork under concurrent consumers.
    /// </summary>
    Task<bool> AppendAsync(
        Guid eventMessageId,
        string eventType,
        string entityId,
        string payload,
        string? correlationId,
        DateTime occurredAtUtc,
        CancellationToken cancellationToken);
}
