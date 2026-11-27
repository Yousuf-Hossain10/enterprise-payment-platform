using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Common;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using NSubstitute;
using Payment.Application;
using Payment.Infrastructure;
using Testcontainers.PostgreSql;

namespace Payment.Tests;

/// <summary>
/// The real Payment.Api pipeline - routing, JWT, create and capture, persistence in a real Postgres - with the
/// Wallet service replaced by a fake so the test controls exactly what the wallet answers and can assert exactly
/// what Payment sent it: the paying user's own token forwarded, the idempotency key, and the payment id as the
/// reference. (Payment's real HTTP client against a real Wallet is covered by WalletContractTests and the live
/// end-to-end run.)
/// </summary>
public class PaymentCaptureApiTests : IAsyncLifetime
{
    // Must match Payment.Api/appsettings.json's Jwt section.
    private const string Issuer = "identity-service";
    private const string Audience = "payment-platform";
    private const string SigningKey = "local-dev-only-signing-key-replace-in-real-deployment";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();
    private readonly IWalletClient _wallet = Substitute.For<IWalletClient>();
    private WebApplicationFactory<Program> _factory = default!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        await using (var db = new PaymentDbContext(new DbContextOptionsBuilder<PaymentDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options))
            await db.Database.MigrateAsync();

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PaymentDb"] = _postgres.GetConnectionString()
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IHostedService>();
                services.RemoveAll<IWalletClient>();
                services.AddSingleton(_wallet);
            });
        });
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    private static string NewToken() =>
        new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            Issuer, Audience, [new Claim(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString())],
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256)));

    private (HttpClient Client, string Token) Authenticated()
    {
        var token = NewToken();
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (client, token);
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static HttpRequestMessage PostWithKey(string url, string? key, object? body = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = body is null ? null : JsonContent.Create(body) };
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return request;
    }

    private async Task<(Guid Id, Guid AccountId)> CreatePaymentAsync(HttpClient client, decimal amount = 25m)
    {
        var accountId = Guid.NewGuid();
        var response = await client.SendAsync(PostWithKey(
            "/api/v1/payments", Guid.NewGuid().ToString(), new { accountId, amount, reference = "order-1" }));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return ((await JsonOf(response)).GetProperty("id").GetGuid(), accountId);
    }

    [Fact]
    public async Task Capture_debits_the_wallet_with_the_payers_own_token_and_reports_the_payment_captured()
    {
        var (client, token) = Authenticated();
        var (id, accountId) = await CreatePaymentAsync(client, 25m);
        _wallet.DebitAsync(accountId, 25m, "cap-1", id.ToString(), token, Arg.Any<CancellationToken>())
            .Returns(Result<decimal>.Success(75m));

        var response = await client.SendAsync(PostWithKey($"/api/v1/payments/{id}/capture", "cap-1"));
        var body = await JsonOf(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Captured", body.GetProperty("status").GetString());
        // The exact call: the user's token (so Wallet authorises the debit as them), the key, the payment id.
        await _wallet.Received(1).DebitAsync(accountId, 25m, "cap-1", id.ToString(), token, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_wallet_refusal_is_a_422_problem_with_the_reason_and_the_payment_is_left_failed()
    {
        var (client, _) = Authenticated();
        var (id, _) = await CreatePaymentAsync(client);
        _wallet.DebitAsync(default, default, default!, default!, default, default)
            .ReturnsForAnyArgs(Result<decimal>.Failure("Insufficient funds."));

        var response = await client.SendAsync(PostWithKey($"/api/v1/payments/{id}/capture", "cap-1"));
        var body = await JsonOf(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Insufficient funds.", body.GetProperty("detail").GetString());

        var stored = await JsonOf(await client.GetAsync($"/api/v1/payments/{id}"));
        Assert.Equal("Failed", stored.GetProperty("status").GetString());
        Assert.Equal("Insufficient funds.", stored.GetProperty("failureReason").GetString());
    }

    [Fact]
    public async Task Repeating_a_capture_returns_the_same_outcome_and_debits_the_wallet_only_once()
    {
        var (client, _) = Authenticated();
        var (id, _) = await CreatePaymentAsync(client);
        _wallet.DebitAsync(default, default, default!, default!, default, default)
            .ReturnsForAnyArgs(Result<decimal>.Success(10m));

        var first = await client.SendAsync(PostWithKey($"/api/v1/payments/{id}/capture", "cap-1"));
        var second = await client.SendAsync(PostWithKey($"/api/v1/payments/{id}/capture", "cap-1"));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("Captured", (await JsonOf(second)).GetProperty("status").GetString());
        await _wallet.ReceivedWithAnyArgs(1).DebitAsync(default, default, default!, default!, default, default);
    }

    [Fact]
    public async Task Capturing_a_payment_that_does_not_exist_is_a_404()
    {
        var (client, _) = Authenticated();

        var response = await client.SendAsync(PostWithKey($"/api/v1/payments/{Guid.NewGuid()}/capture", "cap-1"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Capturing_without_an_idempotency_key_is_a_400_and_never_reaches_the_wallet()
    {
        var (client, _) = Authenticated();
        var (id, _) = await CreatePaymentAsync(client);

        var response = await client.SendAsync(PostWithKey($"/api/v1/payments/{id}/capture", key: null));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await _wallet.DidNotReceiveWithAnyArgs().DebitAsync(default, default, default!, default!, default, default);
    }

    [Fact]
    public async Task Capturing_requires_a_token()
    {
        var response = await _factory.CreateClient().SendAsync(PostWithKey($"/api/v1/payments/{Guid.NewGuid()}/capture", "cap-1"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_failed_wallet_call_is_repeatable_as_the_same_failure()
    {
        var (client, _) = Authenticated();
        var (id, _) = await CreatePaymentAsync(client);
        _wallet.DebitAsync(default, default, default!, default!, default, default)
            .ReturnsForAnyArgs(Result<decimal>.Failure("Insufficient funds."));

        await client.SendAsync(PostWithKey($"/api/v1/payments/{id}/capture", "cap-1"));
        var replay = await client.SendAsync(PostWithKey($"/api/v1/payments/{id}/capture", "cap-1"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, replay.StatusCode);
        Assert.Equal("Insufficient funds.", (await JsonOf(replay)).GetProperty("detail").GetString());
        await _wallet.ReceivedWithAnyArgs(1).DebitAsync(default, default, default!, default!, default, default);
    }

    // ---- ownership: a payment belongs to the person who created it ----

    [Fact]
    public async Task Another_user_cannot_read_a_payment_they_did_not_create_and_gets_the_same_answer_as_for_a_missing_one()
    {
        var (owner, _) = Authenticated();
        var (stranger, _) = Authenticated();
        var (id, _) = await CreatePaymentAsync(owner);

        var forbidden = await stranger.GetAsync($"/api/v1/payments/{id}");
        var missing = await stranger.GetAsync($"/api/v1/payments/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal((await JsonOf(missing)).GetProperty("detail").GetString(), (await JsonOf(forbidden)).GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/v1/payments/{id}")).StatusCode);
    }

    [Fact]
    public async Task Another_user_cannot_capture_a_payment_and_the_wallet_is_never_called()
    {
        var (owner, _) = Authenticated();
        var (stranger, _) = Authenticated();
        var (id, _) = await CreatePaymentAsync(owner);

        var response = await stranger.SendAsync(PostWithKey($"/api/v1/payments/{id}/capture", "steal-1"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await _wallet.DidNotReceiveWithAnyArgs().DebitAsync(default, default, default!, default!, default, default);
        // The owner's payment is untouched: it is still capturable by them.
        var stored = await JsonOf(await owner.GetAsync($"/api/v1/payments/{id}"));
        Assert.Equal("Created", stored.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Reusing_someone_elses_idempotency_key_is_a_409_that_reveals_nothing_about_their_payment()
    {
        var (owner, _) = Authenticated();
        var (stranger, _) = Authenticated();
        var accountId = Guid.NewGuid();
        var created = await owner.SendAsync(PostWithKey(
            "/api/v1/payments", "shared-key", new { accountId, amount = 25m, reference = "owners-order" }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var response = await stranger.SendAsync(PostWithKey(
            "/api/v1/payments", "shared-key", new { accountId = Guid.NewGuid(), amount = 1m, reference = "mine" }));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.DoesNotContain("owners-order", body);
        Assert.DoesNotContain(accountId.ToString(), body);
    }

    [Fact]
    public async Task The_owner_replaying_their_own_idempotency_key_gets_their_original_payment_back()
    {
        var (owner, _) = Authenticated();
        var accountId = Guid.NewGuid();
        var first = await owner.SendAsync(PostWithKey("/api/v1/payments", "k", new { accountId, amount = 25m, reference = "r" }));
        var replay = await owner.SendAsync(PostWithKey("/api/v1/payments", "k", new { accountId, amount = 25m, reference = "r" }));

        Assert.Equal((await JsonOf(first)).GetProperty("id").GetGuid(), (await JsonOf(replay)).GetProperty("id").GetGuid());
    }
}
