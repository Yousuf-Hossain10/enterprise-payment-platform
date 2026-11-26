using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Identity.Tests;

/// <summary>
/// The real Identity.Api HTTP pipeline: error responses must be RFC 7807 problem+json as
/// docs/API-Guidelines.md requires. A class-level [Produces("application/json")] on AuthController
/// used to force ProblemDetails responses to application/json; this keeps that from coming back.
/// A malformed body is rejected by model validation before any database call.
/// </summary>
public class IdentityApiProblemDetailsTests : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureServices(services => services.RemoveAll<IHostedService>());
    });

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task A_register_request_with_a_missing_body_is_a_400_with_a_problem_json_body()
    {
        var response = await _factory.CreateClient().PostAsync(
            "/api/v1/auth/register", JsonContent.Create(new { }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(400, body.GetProperty("status").GetInt32());
    }
}
