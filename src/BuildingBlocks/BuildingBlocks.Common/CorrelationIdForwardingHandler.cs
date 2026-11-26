using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Common;

/// <summary>
/// Copies the current correlation id (<see cref="CorrelationContext"/>) onto every outgoing HTTP
/// request as X-Correlation-Id, so the receiving service's <see cref="CorrelationIdMiddleware"/>
/// continues the same id instead of minting a new one - the HTTP half of the propagation that the
/// outbox/AMQP path provides for events. An id the caller set explicitly is left alone; with no
/// current id the request goes out unchanged (the receiver will generate its own).
/// </summary>
public sealed class CorrelationIdForwardingHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var correlationId = CorrelationContext.Current;
        if (correlationId is not null && !request.Headers.Contains(CorrelationIdMiddleware.HeaderName))
            request.Headers.TryAddWithoutValidation(CorrelationIdMiddleware.HeaderName, correlationId);

        return base.SendAsync(request, cancellationToken);
    }
}

public static class CorrelationIdForwardingExtensions
{
    /// <summary>
    /// Adds <see cref="CorrelationIdForwardingHandler"/> to a typed/named HttpClient. Register it BEFORE
    /// retry/circuit-breaker policies so the header is set once, outside the retry loop.
    /// </summary>
    public static IHttpClientBuilder AddCorrelationIdForwarding(this IHttpClientBuilder builder)
    {
        builder.Services.AddTransient<CorrelationIdForwardingHandler>();
        return builder.AddHttpMessageHandler<CorrelationIdForwardingHandler>();
    }
}
