using BuildingBlocks.Common;
using BuildingBlocks.Observability;
using BuildingBlocks.Security;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UsePlatformSerilog();
builder.Services.AddPlatformObservability(serviceName: "gateway");

// The single origin the Angular app talks to. Routes and clusters (which prefix goes to which
// service, and where that service lives) are configuration, not code - see "ReverseProxy" in
// appsettings.json. No path rewriting: every service already owns /api/v1/<resource>.
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

// Validate the JWT once at the edge, with the same signing key every service uses, so an
// unauthenticated request is rejected before it costs a downstream call. Services still validate
// and authorize for themselves (defence in depth): the gateway authenticates, it does not authorize.
builder.Services.AddPlatformJwtAuthentication();

// Gives empty error responses (the gateway's 401/403, and YARP's 502/504 when a service is
// unreachable) an RFC 7807 problem+json body, per docs/API-Guidelines.md.
builder.Services.AddProblemDetails();

// Behind the frontend's nginx the connecting address is always the proxy's. Trusting X-Forwarded-For from that
// proxy (and only from configured networks - see "ForwardedHeaders" in appsettings.json) restores the real client
// address, which YARP then forwards to the services (Identity's per-client login rate limit depends on it).
builder.Services.AddTrustedForwardedHeaders(builder.Configuration);

builder.Services.AddHealthChecks();
var app = builder.Build();

app.UseForwardedHeaders();
app.UseStatusCodePages();
app.UseCorrelationId();
app.UseAuthentication();
app.UseAuthorization();

app.MapReverseProxy();
app.MapPlatformHealthChecks();
app.UseOpenTelemetryPrometheusScrapingEndpoint();

app.Run();

// Exposes the entry point to WebApplicationFactory-based tests.
public partial class Program;
