using System.ComponentModel.DataAnnotations;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Identity.Api;

/// <summary>Bound from the "LoginRateLimit" configuration section; the defaults are the production setting.</summary>
public class LoginRateLimitOptions
{
    /// <summary>Login attempts allowed per client address per <see cref="Window"/>.</summary>
    [Range(1, 100_000)]
    public int PermitLimit { get; set; } = LoginRateLimiting.PermitLimit;

    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan Window { get; set; } = LoginRateLimiting.Window;
}

public static class LoginRateLimiting
{
    public const string PolicyName = "LoginPolicy";
    public const int PermitLimit = 5;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    /// <summary>The production defaults: 5 attempts per minute per client address.</summary>
    public static void Configure(RateLimiterOptions options) => Configure(options, new LoginRateLimitOptions());

    /// <summary>
    /// Limits login attempts per CLIENT address. "Client address" is only meaningful if the forwarded-headers
    /// middleware ran first and the request came through a trusted proxy (see ForwardedHeadersSetup): behind the
    /// gateway the TCP peer is always the gateway, so without that every user on the platform would share a single
    /// budget. Only trusted proxies' X-Forwarded-For is honoured, so a client cannot dodge the limit by inventing one.
    /// </summary>
    public static void Configure(RateLimiterOptions options, LoginRateLimitOptions limits)
    {
        options.AddPolicy(PolicyName, httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = limits.PermitLimit,
                    Window = limits.Window,
                    QueueLimit = 0
                }));

        options.OnRejected = async (context, cancellationToken) =>
        {
            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            await context.HttpContext.Response.WriteAsJsonAsync(
                new ProblemDetails
                {
                    Status = StatusCodes.Status429TooManyRequests,
                    Title = "Too many login attempts",
                    Detail = $"Rate limit exceeded ({limits.PermitLimit} attempts per {limits.Window.TotalMinutes:0.##} minute). Try again later.",
                    Instance = context.HttpContext.TraceIdentifier
                },
                options: null,
                contentType: "application/problem+json",
                cancellationToken: cancellationToken);
        };
    }
}
