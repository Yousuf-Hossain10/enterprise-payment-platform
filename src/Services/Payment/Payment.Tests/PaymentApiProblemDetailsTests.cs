using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace Payment.Tests;

/// <summary>
/// The real Payment.Api HTTP pipeline: error responses must be RFC 7807 problem+json as
/// docs/API-Guidelines.md requires. A class-level [Produces("application/json")] on the controller
/// used to force every response - including ProblemDetails - to application/json; these tests keep
/// that from coming back. Validation failures are raised before any database or wallet call, so no
/// infrastructure is needed (the outbox dispatcher hosted service is removed).
/// </summary>
public class PaymentApiProblemDetailsTests : IDisposable
{
    // Must match Payment.Api/appsettings.json's Jwt section.
    private const string Issuer = "identity-service";
    private const string Audience = "payment-platform";
    private const string SigningKey = "local-dev-only-signing-key-replace-in-real-deployment";

    private readonly WebApplicationFactory<Program> _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureServices(services => services.RemoveAll<IHostedService>());
    });

    public void Dispose() => _factory.Dispose();

    private HttpClient AuthenticatedClient()
    {
        var token = new JwtSecurityToken(
            Issuer, Audience, [new Claim(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString())],
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256));
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        return client;
    }

    [Fact]
    public async Task A_missing_idempotency_key_is_a_400_with_a_problem_json_body()
    {
        var response = await AuthenticatedClient().PostAsJsonAsync(
            "/api/v1/payments", new { accountId = Guid.NewGuid(), amount = 10m, reference = "order-1" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(400, body.GetProperty("status").GetInt32());
        Assert.True(body.GetProperty("errors").TryGetProperty("Idempotency-Key", out _));
    }

    [Fact]
    public async Task A_request_without_a_token_is_unauthorized()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync(
            "/api/v1/payments", new { accountId = Guid.NewGuid(), amount = 10m, reference = "order-1" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
