using System.Net;
using System.Text;

namespace Gateway.Tests;

/// <summary>
/// The real Gateway.Api pipeline in front of real stub servers (see <see cref="GatewayTestHost"/>):
/// every route reaches the right service with the request intact, unauthenticated traffic is stopped at
/// the edge, and errors are RFC 7807 problem+json. Phase 10's first Definition-of-Done line - the frontend
/// talks only to the gateway - rests on this routing table being right.
/// </summary>
public class GatewayRoutingTests : IAsyncLifetime
{
    private GatewayTestHost _host = default!;

    public async Task InitializeAsync() => _host = await GatewayTestHost.StartAsync();

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Theory]
    [InlineData("/api/v1/accounts", "wallet")]
    [InlineData("/api/v1/accounts/5a1f2c3e-0000-0000-0000-000000000000", "wallet")]
    [InlineData("/api/v1/payments", "payment")]
    [InlineData("/api/v1/payments/5a1f2c3e-0000-0000-0000-000000000000", "payment")]
    [InlineData("/api/v1/notifications/recent", "notification")]
    [InlineData("/api/v1/audit?limit=5", "audit")]
    public async Task An_authenticated_request_is_routed_to_the_owning_service_unchanged(string pathAndQuery, string service)
    {
        var client = _host.CreateClient(GatewayTestHost.Token());

        var response = await client.GetAsync(pathAndQuery);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(service, (await GatewayTestHost.ReadJsonAsync(response)).GetProperty("stub").GetString());
        var received = Assert.Single(_host.Stubs[service].Received);
        var uri = new Uri("http://x" + pathAndQuery);
        Assert.Equal(uri.AbsolutePath, received.Path);
        Assert.Equal(uri.Query, received.Query);
        // No other service saw it.
        Assert.All(_host.Stubs.Where(s => s.Key != service), s => Assert.Empty(s.Value.Received));
    }

    [Theory]
    [InlineData("/api/v1/auth/register")]
    [InlineData("/api/v1/auth/login")]
    [InlineData("/api/v1/auth/refresh")]
    public async Task The_auth_routes_are_public_and_go_to_identity_without_a_token(string path)
    {
        var response = await _host.CreateClient().PostAsync(
            path, new StringContent("{\"email\":\"a@b.c\"}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var received = Assert.Single(_host.Stubs["identity"].Received);
        Assert.Equal(path, received.Path);
        Assert.Equal("POST", received.Method);
        Assert.Equal("{\"email\":\"a@b.c\"}", received.Body);
    }

    [Theory]
    [InlineData("/api/v1/accounts")]
    [InlineData("/api/v1/accounts/5a1f2c3e-0000-0000-0000-000000000000")]
    [InlineData("/api/v1/payments")]
    [InlineData("/api/v1/notifications/recent")]
    [InlineData("/api/v1/audit")]
    public async Task A_protected_route_without_a_token_is_rejected_at_the_gateway_and_never_reaches_a_service(string path)
    {
        var response = await _host.CreateClient().GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.All(_host.Stubs.Values, s => Assert.Empty(s.Received));
    }

    [Fact]
    public async Task A_rejected_request_carries_a_problem_json_body()
    {
        var response = await _host.CreateClient().GetAsync("/api/v1/payments");

        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(401, (await GatewayTestHost.ReadJsonAsync(response)).GetProperty("status").GetInt32());
    }

    [Theory]
    [InlineData("wrong-signature")]
    [InlineData("wrong-issuer")]
    [InlineData("wrong-audience")]
    [InlineData("expired")]
    [InlineData("garbage")]
    public async Task A_token_that_does_not_validate_is_rejected(string flaw)
    {
        var token = flaw switch
        {
            "wrong-signature" => GatewayTestHost.Token(key: "a-completely-different-signing-key-of-sufficient-length"),
            "wrong-issuer" => GatewayTestHost.Token(issuer: "someone-else"),
            "wrong-audience" => GatewayTestHost.Token(audience: "another-app"),
            "expired" => GatewayTestHost.Token(expires: DateTime.UtcNow.AddMinutes(-5)),
            _ => "not.a.jwt"
        };

        var response = await _host.CreateClient(token).GetAsync("/api/v1/payments");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_host.Stubs["payment"].Received);
    }

    [Fact]
    public async Task The_bearer_token_body_and_method_are_forwarded_so_services_can_validate_for_themselves()
    {
        var token = GatewayTestHost.Token();
        var client = _host.CreateClient(token);

        var response = await client.PostAsync(
            "/api/v1/payments", new StringContent("{\"amount\":10}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var received = Assert.Single(_host.Stubs["payment"].Received);
        Assert.Equal("POST", received.Method);
        Assert.Equal("{\"amount\":10}", received.Body);
        Assert.Equal($"Bearer {token}", received.Authorization);
    }

    [Fact]
    public async Task Opening_and_funding_an_account_are_routed_to_the_wallet_with_their_methods_and_bodies()
    {
        var client = _host.CreateClient(GatewayTestHost.Token());
        const string account = "5a1f2c3e-0000-0000-0000-000000000000";

        var open = await client.PostAsync("/api/v1/accounts", new StringContent("{\"currency\":\"USD\"}", Encoding.UTF8, "application/json"));
        var fund = await client.PostAsync($"/api/v1/accounts/{account}/fund", new StringContent("{\"amount\":50}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        Assert.Equal(HttpStatusCode.OK, fund.StatusCode);
        var received = _host.Stubs["wallet"].Received;
        Assert.Equal(["POST /api/v1/accounts", $"POST /api/v1/accounts/{account}/fund"], received.Select(r => $"{r.Method} {r.Path}"));
        Assert.Equal("{\"amount\":50}", received[1].Body);
    }

    [Theory]
    [InlineData("POST", "/api/v1/accounts/5a1f2c3e-0000-0000-0000-000000000000/debit")]
    [InlineData("POST", "/api/v1/accounts/5a1f2c3e-0000-0000-0000-000000000000/credit")]
    [InlineData("DELETE", "/api/v1/accounts/5a1f2c3e-0000-0000-0000-000000000000")]
    [InlineData("PUT", "/api/v1/accounts/5a1f2c3e-0000-0000-0000-000000000000")]
    [InlineData("GET", "/api/v1/accounts/5a1f2c3e-0000-0000-0000-000000000000/debit")]
    public async Task Money_movement_and_other_unlisted_wallet_operations_are_not_reachable_through_the_gateway(string method, string path)
    {
        // Debit is for the Payment service, which calls Wallet directly. Even an authenticated user must not be
        // able to remove money from an account except by capturing a payment, so the gateway simply has no route.
        var response = await _host.CreateClient(GatewayTestHost.Token()).SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

        // 404 where no route matches the path at all, 405 where the path is routed but not for that method.
        Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"got {response.StatusCode}");
        Assert.Empty(_host.Stubs["wallet"].Received);
    }

    [Fact]
    public async Task A_path_that_matches_no_route_is_a_404_and_is_not_proxied()
    {
        var response = await _host.CreateClient(GatewayTestHost.Token()).GetAsync("/api/v1/unknown/thing");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.All(_host.Stubs.Values, s => Assert.Empty(s.Received));
    }

    [Fact]
    public async Task The_health_endpoints_answer_without_authentication()
    {
        var client = _host.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
    }
}
