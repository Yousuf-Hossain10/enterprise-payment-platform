using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Common;

public static class ForwardedHeadersSetup
{
    /// <summary>
    /// Lets the service see the real client address behind the proxy in front of it (X-Forwarded-For), but ONLY when the request
    /// arrives from a proxy we trust. Trusting the header from anyone would let any client choose its own address and
    /// walk straight around the per-address login rate limit.
    ///
    /// Loopback is always trusted (local development, where the gateway runs beside the service). Anything else comes
    /// from configuration: "ForwardedHeaders:TrustedProxies" (addresses) and "ForwardedHeaders:TrustedNetworks"
    /// (CIDR ranges) - in the Compose stack, the private network the proxy shares with this service.
    /// </summary>
    public static IServiceCollection AddTrustedForwardedHeaders(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

            foreach (var proxy in configuration.GetSection("ForwardedHeaders:TrustedProxies").Get<string[]>() ?? [])
            {
                options.KnownProxies.Add(System.Net.IPAddress.Parse(proxy));
            }

            foreach (var network in configuration.GetSection("ForwardedHeaders:TrustedNetworks").Get<string[]>() ?? [])
            {
                var parts = network.Split('/', 2);
                options.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(
                    System.Net.IPAddress.Parse(parts[0]), int.Parse(parts[1])));
            }
        });

        return services;
    }
}
