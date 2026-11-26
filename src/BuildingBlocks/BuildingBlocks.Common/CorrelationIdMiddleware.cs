using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace BuildingBlocks.Common;

public class CorrelationIdMiddleware
{
    public const string HeaderName = "X-Correlation-Id";

    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = ResolveCorrelationId(context.Request.Headers);

        context.TraceIdentifier = correlationId;
        // Write the resolved id back onto the request: when the client sent none and one was generated here,
        // anything that forwards the request headers (the gateway's reverse proxy) then passes the SAME id on
        // downstream instead of leaving each service to mint its own.
        context.Request.Headers[HeaderName] = correlationId;
        context.Response.Headers[HeaderName] = correlationId;

        using (CorrelationContext.Begin(correlationId))
        {
            await _next(context);
        }
    }

    private static string ResolveCorrelationId(IHeaderDictionary headers)
    {
        return headers.TryGetValue(HeaderName, out var values) && !StringValues.IsNullOrEmpty(values)
            ? values.ToString()
            : Guid.NewGuid().ToString();
    }
}

public static class CorrelationIdMiddlewareExtensions
{
    /// <summary>
    /// Must run before <see cref="ProblemDetailsMiddlewareExtensions.UseProblemDetailsExceptionHandler"/> so
    /// error responses carry the same correlation ID as everything else in the request.
    /// </summary>
    public static IApplicationBuilder UseCorrelationId(this IApplicationBuilder app)
        => app.UseMiddleware<CorrelationIdMiddleware>();
}
