using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Observability.Tests;

public class PrometheusScrapingEndpointTests
{
    [Fact]
    public async Task MetricsEndpoint_ReturnsPrometheusExpositionFormat()
    {
        var builder = new WebHostBuilder()
            .ConfigureServices(services =>
            {
                services.AddRouting();
                services.AddPlatformObservability("test-service");
            })
            .Configure(app =>
            {
                app.UseRouting();
                app.UseOpenTelemetryPrometheusScrapingEndpoint();
            });

        using var server = new TestServer(builder);
        using var client = server.CreateClient();

        var response = await client.GetAsync("/metrics");
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(response.IsSuccessStatusCode);
        Assert.Contains("# TYPE", body);
    }

    [Fact]
    public async Task MetricsEndpoint_IncludesNpgsqlConnectionPoolMetrics()
    {
        // Npgsql publishes its pool metrics on a Meter named "Npgsql". If the platform stops subscribing to that meter the
        // pool-saturation panel on the platform dashboard (and the alert built on it) goes silently empty - so prove an
        // instrument on that meter reaches the scrape output, using the same instrument name Npgsql itself uses.
        using var meter = new Meter("Npgsql");
        var poolMax = meter.CreateObservableGauge("db.client.connections.max", () => 100);

        var builder = new WebHostBuilder()
            .ConfigureServices(services =>
            {
                services.AddRouting();
                services.AddPlatformObservability("test-service");
            })
            .Configure(app =>
            {
                app.UseRouting();
                app.UseOpenTelemetryPrometheusScrapingEndpoint();
            });

        using var server = new TestServer(builder);
        using var client = server.CreateClient();

        var body = await (await client.GetAsync("/metrics")).Content.ReadAsStringAsync();

        Assert.Contains("db_client_connections_max", body);
        GC.KeepAlive(poolMax);
    }
}
