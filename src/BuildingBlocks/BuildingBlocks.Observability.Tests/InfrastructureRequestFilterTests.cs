using Microsoft.AspNetCore.Http;

namespace BuildingBlocks.Observability.Tests;

public class InfrastructureRequestFilterTests
{
    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    [InlineData("/health")]
    [InlineData("/metrics")]
    public void Health_probes_and_the_metrics_scrape_are_infrastructure_requests(string path) =>
        Assert.True(OpenTelemetryServiceCollectionExtensions.IsInfrastructureRequest(new PathString(path)));

    [Theory]
    [InlineData("/api/v1/payments")]
    [InlineData("/api/v1/accounts/abc/fund")]
    [InlineData("/")]
    // A path that merely starts with the same letters is a real request: the match is on whole path segments.
    [InlineData("/healthcheck")]
    [InlineData("/metrics-export")]
    public void Real_requests_are_traced(string path) =>
        Assert.False(OpenTelemetryServiceCollectionExtensions.IsInfrastructureRequest(new PathString(path)));
}
