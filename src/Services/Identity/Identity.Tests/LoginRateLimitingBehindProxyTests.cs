using System.Net;
using BuildingBlocks.Common;
using Identity.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Identity.Tests;

/// <summary>
/// The login rate limit is per CLIENT address, and in production every request reaches Identity through the gateway,
/// so the TCP peer is always the gateway. These tests prove the limit still partitions by the real client (via a
/// trusted proxy's X-Forwarded-For), and that a client cannot escape the limit by inventing that header. A test-only
/// header (X-Test-Peer) stands in for the TCP peer address, which a TestServer cannot otherwise vary per request.
/// </summary>
public class LoginRateLimitingBehindProxyTests : IAsyncLifetime
{
    private const int Limit = 3;
    private IHost _host = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ForwardedHeaders:TrustedNetworks:0"] = "10.0.0.0/8" })
            .Build();

        _host = await new HostBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.ConfigureServices(services =>
                {
                    services.AddRateLimiter(o => LoginRateLimiting.Configure(o, new LoginRateLimitOptions { PermitLimit = Limit }));
                    services.AddTrustedForwardedHeaders(configuration);
                    services.AddRouting();
                });
                web.Configure(app =>
                {
                    // Simulate the TCP peer. Must run before the forwarded-headers middleware, like a real connection would.
                    app.Use((context, next) =>
                    {
                        if (context.Request.Headers.TryGetValue("X-Test-Peer", out var peer))
                            context.Connection.RemoteIpAddress = IPAddress.Parse(peer.ToString());
                        return next();
                    });
                    app.UseForwardedHeaders();
                    app.UseRouting();
                    app.UseRateLimiter();
                    app.UseEndpoints(e => e.MapGet("/login", () => Results.Ok()).RequireRateLimiting(LoginRateLimiting.PolicyName));
                });
            })
            .StartAsync();
        _client = _host.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        _host.Dispose();
    }

    private Task<HttpResponseMessage> Login(string peer, string? forwardedFor = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/login");
        request.Headers.Add("X-Test-Peer", peer);
        if (forwardedFor is not null)
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        return _client.SendAsync(request);
    }

    private async Task Exhaust(string peer, string? forwardedFor = null)
    {
        for (var i = 0; i < Limit; i++)
            Assert.Equal(HttpStatusCode.OK, (await Login(peer, forwardedFor)).StatusCode);
    }

    [Fact]
    public async Task Behind_a_trusted_proxy_each_real_client_gets_its_own_budget()
    {
        const string gateway = "10.1.2.3";

        await Exhaust(gateway, forwardedFor: "203.0.113.10");

        // Client .10 is out of attempts; client .11, arriving through the very same gateway, is not affected.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(gateway, "203.0.113.10")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(gateway, "203.0.113.11")).StatusCode);
    }

    [Fact]
    public async Task One_clients_budget_is_shared_across_its_requests_even_through_the_same_gateway()
    {
        const string gateway = "10.1.2.3";

        for (var i = 0; i < Limit; i++)
            await Login(gateway, "203.0.113.20");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(gateway, "203.0.113.20")).StatusCode);
    }

    [Fact]
    public async Task A_client_that_is_not_a_trusted_proxy_cannot_escape_the_limit_by_inventing_X_Forwarded_For()
    {
        const string attacker = "198.51.100.7"; // not inside the trusted 10.0.0.0/8

        await Exhaust(attacker, forwardedFor: "1.1.1.1");

        // New spoofed addresses make no difference: the header is ignored and the real address is limited.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(attacker, "2.2.2.2")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(attacker, "3.3.3.3")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(attacker)).StatusCode);
    }

    [Fact]
    public async Task A_trusted_proxy_appending_to_a_spoofed_header_still_limits_the_real_client()
    {
        const string gateway = "10.1.2.3";
        // The client sent "1.1.1.1"; the gateway appended the address it really saw. Only the last hop is trusted.
        await Exhaust(gateway, forwardedFor: "1.1.1.1, 203.0.113.30");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(gateway, "9.9.9.9, 203.0.113.30")).StatusCode);
    }

    [Fact]
    public async Task The_limit_and_window_come_from_configuration_and_appear_in_the_429_message()
    {
        await Exhaust("10.1.2.3", "203.0.113.40");

        var rejected = await Login("10.1.2.3", "203.0.113.40");

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Contains($"{Limit} attempts", await rejected.Content.ReadAsStringAsync());
    }
}
