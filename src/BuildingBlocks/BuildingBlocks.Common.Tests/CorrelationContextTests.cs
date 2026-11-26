using BuildingBlocks.Common;

namespace BuildingBlocks.Common.Tests;

public class CorrelationContextTests
{
    private sealed class CapturingHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Received { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Received = request;
            return Task.FromResult(new HttpResponseMessage());
        }
    }

    private static (HttpClient Client, CapturingHandler Inner) CreateClient()
    {
        var inner = new CapturingHandler();
        return (new HttpClient(new CorrelationIdForwardingHandler { InnerHandler = inner }), inner);
    }

    [Fact]
    public void Current_is_null_when_nothing_is_in_scope()
    {
        Assert.Null(CorrelationContext.Current);
    }

    [Fact]
    public void Begin_makes_the_id_current_and_disposing_restores_the_previous_value()
    {
        using (CorrelationContext.Begin("outer"))
        {
            Assert.Equal("outer", CorrelationContext.Current);
            using (CorrelationContext.Begin("inner"))
                Assert.Equal("inner", CorrelationContext.Current);
            Assert.Equal("outer", CorrelationContext.Current);
        }

        Assert.Null(CorrelationContext.Current);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_id_leaves_the_current_value_untouched(string? blank)
    {
        using (CorrelationContext.Begin("keep-me"))
        {
            using (CorrelationContext.Begin(blank))
                Assert.Equal("keep-me", CorrelationContext.Current);
            Assert.Equal("keep-me", CorrelationContext.Current);
        }
    }

    [Fact]
    public async Task The_id_flows_through_awaits_but_not_into_unrelated_concurrent_flows()
    {
        async Task<string?> ReadAfterAwait(string id)
        {
            using (CorrelationContext.Begin(id))
            {
                await Task.Delay(20);
                return CorrelationContext.Current;
            }
        }

        var results = await Task.WhenAll(ReadAfterAwait("a"), ReadAfterAwait("b"), ReadAfterAwait("c"));

        Assert.Equal(["a", "b", "c"], results);
        Assert.Null(CorrelationContext.Current);
    }

    [Fact]
    public async Task An_outgoing_request_carries_the_current_correlation_id()
    {
        var (client, inner) = CreateClient();

        using (CorrelationContext.Begin("corr-out-1"))
            await client.GetAsync("http://wallet/api/v1/accounts");

        Assert.Equal("corr-out-1", Assert.Single(inner.Received!.Headers.GetValues(CorrelationIdMiddleware.HeaderName)));
    }

    [Fact]
    public async Task With_no_current_id_the_request_goes_out_without_the_header()
    {
        var (client, inner) = CreateClient();

        await client.GetAsync("http://wallet/api/v1/accounts");

        Assert.False(inner.Received!.Headers.Contains(CorrelationIdMiddleware.HeaderName));
    }

    [Fact]
    public async Task A_header_the_caller_set_explicitly_is_not_overwritten()
    {
        var (client, inner) = CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "http://wallet/api/v1/accounts");
        request.Headers.Add(CorrelationIdMiddleware.HeaderName, "explicit");

        using (CorrelationContext.Begin("ambient"))
            await client.SendAsync(request);

        Assert.Equal("explicit", Assert.Single(inner.Received!.Headers.GetValues(CorrelationIdMiddleware.HeaderName)));
    }
}
