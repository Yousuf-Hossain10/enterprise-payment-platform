using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace Gateway.Tests;

/// <summary>What a downstream stub saw: enough to prove the gateway forwarded the request faithfully.</summary>
public sealed record ReceivedRequest(
    string Method, string Path, string Query, string? Authorization, string? CorrelationId, string Body);

/// <summary>
/// A real Kestrel server standing in for one downstream service (Identity, Wallet, ...) on a random
/// local port. It records every request it receives and answers 200 with a small JSON body naming
/// itself, so a test can tell which service the gateway routed to and what arrived there.
/// </summary>
public sealed class DownstreamStub : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly List<ReceivedRequest> _received = [];

    public string Name { get; }
    public string Address { get; }
    public IReadOnlyList<ReceivedRequest> Received { get { lock (_received) return _received.ToList(); } }

    private DownstreamStub(string name, WebApplication app, string address)
    {
        Name = name;
        _app = app;
        Address = address;
    }

    public static async Task<DownstreamStub> StartAsync(string name)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();

        DownstreamStub? stub = null;
        app.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync();
            var received = new ReceivedRequest(
                context.Request.Method, context.Request.Path, context.Request.QueryString.Value ?? "",
                context.Request.Headers.Authorization.ToString() is { Length: > 0 } a ? a : null,
                context.Request.Headers["X-Correlation-Id"].ToString() is { Length: > 0 } c ? c : null,
                body);
            lock (stub!._received)
                stub._received.Add(received);

            context.Response.StatusCode = StatusCodes.Status200OK;
            await context.Response.WriteAsJsonAsync(new { stub = name });
        });

        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        stub = new DownstreamStub(name, app, address);
        return stub;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>
/// The real Gateway.Api pipeline (JWT validation, route authorization, YARP, correlation ids, problem
/// responses) with each cluster pointed at a <see cref="DownstreamStub"/> instead of a real service.
/// </summary>
public sealed class GatewayTestHost : IAsyncDisposable
{
    // Must match Gateway.Api/appsettings.json's Jwt section - the host runs the real configuration.
    private const string Issuer = "identity-service";
    private const string Audience = "payment-platform";
    private const string SigningKey = "local-dev-only-signing-key-replace-in-real-deployment";

    public static readonly string[] Services = ["identity", "wallet", "payment", "notification", "audit"];

    private readonly WebApplicationFactory<Program> _factory;

    public IReadOnlyDictionary<string, DownstreamStub> Stubs { get; }

    private GatewayTestHost(WebApplicationFactory<Program> factory, Dictionary<string, DownstreamStub> stubs)
    {
        _factory = factory;
        Stubs = stubs;
    }

    /// <param name="unreachable">Services whose cluster should point at a port nothing listens on.</param>
    public static async Task<GatewayTestHost> StartAsync(params string[] unreachable)
    {
        var stubs = new Dictionary<string, DownstreamStub>();
        var config = new Dictionary<string, string?>();
        foreach (var service in Services)
        {
            var stub = await DownstreamStub.StartAsync(service);
            stubs[service] = stub;
            config[$"ReverseProxy:Clusters:{service}:Destinations:primary:Address"] =
                unreachable.Contains(service) ? "http://127.0.0.1:1" : stub.Address;
        }

        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(config));
        });

        return new GatewayTestHost(factory, stubs);
    }

    public HttpClient CreateClient(string? token = null)
    {
        var client = _factory.CreateClient();
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public static string Token(
        string key = SigningKey, string issuer = Issuer, string audience = Audience, DateTime? expires = null)
    {
        var jwt = new JwtSecurityToken(
            issuer, audience, [new Claim(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString())],
            notBefore: DateTime.UtcNow.AddMinutes(-10),
            expires: expires ?? DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        foreach (var stub in Stubs.Values)
            await stub.DisposeAsync();
    }

    public static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
}
