using Serilog.Context;

namespace BuildingBlocks.Common;

/// <summary>
/// The correlation id of the work currently executing - one value that follows a request across
/// every boundary it crosses: set from the X-Correlation-Id header by <see cref="CorrelationIdMiddleware"/>,
/// copied onto outbox messages when events are enqueued, carried on the AMQP CorrelationId property
/// by the publisher, and restored around message handlers by the consumer. Logs written anywhere
/// along that path carry the same "CorrelationId" property, which is what makes a single request
/// traceable across services in Loki and in the audit log.
///
/// Ambient (AsyncLocal) rather than passed explicitly because it is genuinely cross-cutting - it
/// flows through ordinary awaits and into scoped services without every method signature carrying it.
/// </summary>
public static class CorrelationContext
{
    private static readonly AsyncLocal<string?> Holder = new();

    /// <summary>The current correlation id, or null when none is in scope (e.g. a background job).</summary>
    public static string? Current => Holder.Value;

    /// <summary>
    /// Makes <paramref name="correlationId"/> current for the caller's async flow and pushes it into
    /// the log context; disposing restores the previous value. A null or blank id leaves the current
    /// value unchanged (the returned scope is then a no-op).
    /// </summary>
    public static IDisposable Begin(string? correlationId)
    {
        if (string.IsNullOrWhiteSpace(correlationId))
            return NoopScope.Instance;

        var previous = Holder.Value;
        Holder.Value = correlationId;
        var logScope = LogContext.PushProperty("CorrelationId", correlationId);
        return new Scope(previous, logScope);
    }

    private sealed class Scope(string? previous, IDisposable logScope) : IDisposable
    {
        public void Dispose()
        {
            Holder.Value = previous;
            logScope.Dispose();
        }
    }

    private sealed class NoopScope : IDisposable
    {
        public static readonly NoopScope Instance = new();

        public void Dispose()
        {
        }
    }
}
