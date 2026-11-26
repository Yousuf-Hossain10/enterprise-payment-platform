using System.Net;

namespace Gateway.Tests;

public class GatewayCorrelationTests : IAsyncLifetime
{
    private GatewayTestHost _host = default!;

    public async Task InitializeAsync() => _host = await GatewayTestHost.StartAsync();

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_correlation_id_sent_by_the_client_reaches_the_service_and_comes_back_on_the_response()
    {
        var client = _host.CreateClient(GatewayTestHost.Token());
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/payments");
        request.Headers.Add("X-Correlation-Id", "client-corr-1");

        var response = await client.SendAsync(request);

        Assert.Equal("client-corr-1", Assert.Single(response.Headers.GetValues("X-Correlation-Id")));
        Assert.Equal("client-corr-1", Assert.Single(_host.Stubs["payment"].Received).CorrelationId);
    }

    [Fact]
    public async Task When_the_client_sends_none_the_gateway_generates_one_and_the_service_receives_that_same_id()
    {
        var response = await _host.CreateClient(GatewayTestHost.Token()).GetAsync("/api/v1/payments");

        var returned = Assert.Single(response.Headers.GetValues("X-Correlation-Id"));
        Assert.True(Guid.TryParse(returned, out _), "a generated id is a GUID");
        // The id the client sees is the id the service logged and will stamp on its events.
        Assert.Equal(returned, Assert.Single(_host.Stubs["payment"].Received).CorrelationId);
    }

    [Fact]
    public async Task Each_request_gets_its_own_generated_id()
    {
        var client = _host.CreateClient(GatewayTestHost.Token());

        var first = (await client.GetAsync("/api/v1/payments")).Headers.GetValues("X-Correlation-Id").Single();
        var second = (await client.GetAsync("/api/v1/payments")).Headers.GetValues("X-Correlation-Id").Single();

        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task A_public_auth_request_also_carries_a_correlation_id_to_identity()
    {
        var response = await _host.CreateClient().PostAsync("/api/v1/auth/login", new StringContent("{}"));

        Assert.Equal(
            Assert.Single(response.Headers.GetValues("X-Correlation-Id")),
            Assert.Single(_host.Stubs["identity"].Received).CorrelationId);
    }
}

public class GatewayFailureTests : IAsyncLifetime
{
    private GatewayTestHost _host = default!;

    public async Task InitializeAsync() => _host = await GatewayTestHost.StartAsync(unreachable: "payment");

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task An_unreachable_service_is_a_502_with_a_problem_json_body_not_a_hang_or_a_blank_page()
    {
        var response = await _host.CreateClient(GatewayTestHost.Token()).GetAsync("/api/v1/payments");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(502, (await GatewayTestHost.ReadJsonAsync(response)).GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task One_service_being_down_does_not_affect_routes_to_the_others()
    {
        var client = _host.CreateClient(GatewayTestHost.Token());

        var down = await client.GetAsync("/api/v1/payments");
        var up = await client.GetAsync("/api/v1/audit");

        Assert.Equal(HttpStatusCode.BadGateway, down.StatusCode);
        Assert.Equal(HttpStatusCode.OK, up.StatusCode);
    }
}
