using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Testcontainers.PostgreSql;
using Wallet.Infrastructure;

namespace Wallet.Tests;

/// <summary>
/// The real Wallet.Api HTTP pipeline (routing, JWT authentication, controller, handlers, repository) against a
/// real Postgres. This is where the authorization rules are proven: every route needs a token, every account
/// operation is scoped to the caller's own accounts, and someone else's account is indistinguishable from a
/// missing one. Only the outbox dispatcher hosted service is removed (no broker needed).
/// </summary>
public class AccountsApiTests : IAsyncLifetime
{
    // Must match Wallet.Api/appsettings.json's Jwt section.
    private const string Issuer = "identity-service";
    private const string Audience = "payment-platform";
    private const string SigningKey = "local-dev-only-signing-key-replace-in-real-deployment";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();
    private WebApplicationFactory<Program> _factory = default!;

    private readonly Guid _alice = Guid.NewGuid();
    private readonly Guid _bob = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        await using (var db = new WalletDbContext(new DbContextOptionsBuilder<WalletDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options))
            await db.Database.MigrateAsync();

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:WalletDb"] = _postgres.GetConnectionString()
            }));
            builder.ConfigureServices(services => services.RemoveAll<IHostedService>());
        });
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    private static string Token(Guid userId)
    {
        var jwt = new JwtSecurityToken(
            Issuer, Audience, [new Claim(JwtRegisteredClaimNames.Sub, userId.ToString())],
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private HttpClient As(Guid userId)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(userId));
        return client;
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static HttpRequestMessage Post(string url, object body, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (idempotencyKey is not null)
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        return request;
    }

    private async Task<Guid> OpenAccountAs(Guid user, string currency = "USD")
    {
        var response = await As(user).PostAsJsonAsync("/api/v1/accounts", new { currency });
        return (await JsonOf(response)).GetProperty("id").GetGuid();
    }

    private async Task FundAs(Guid user, Guid account, decimal amount)
    {
        var response = await As(user).SendAsync(Post($"/api/v1/accounts/{account}/fund", new { amount }, Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---- authentication ----

    [Theory]
    [InlineData("GET", "/api/v1/accounts")]
    [InlineData("POST", "/api/v1/accounts")]
    [InlineData("GET", "/api/v1/accounts/5a1f2c3e-0000-0000-0000-000000000000")]
    [InlineData("POST", "/api/v1/accounts/5a1f2c3e-0000-0000-0000-000000000000/fund")]
    [InlineData("POST", "/api/v1/accounts/5a1f2c3e-0000-0000-0000-000000000000/debit")]
    public async Task Every_route_requires_a_token(string method, string url)
    {
        var response = await _factory.CreateClient().SendAsync(new HttpRequestMessage(new HttpMethod(method), url));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---- open / list / get ----

    [Fact]
    public async Task Opening_an_account_creates_it_with_a_zero_balance()
    {
        var response = await As(_alice).PostAsJsonAsync("/api/v1/accounts", new { currency = "USD" });
        var body = await JsonOf(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("USD", body.GetProperty("currency").GetString());
        Assert.Equal(0m, body.GetProperty("balance").GetDecimal());
        Assert.EndsWith($"/api/v1/accounts/{body.GetProperty("id").GetGuid()}", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Opening_again_returns_the_same_account_instead_of_a_second()
    {
        var first = await As(_alice).PostAsJsonAsync("/api/v1/accounts", new { currency = "USD" });
        var second = await As(_alice).PostAsJsonAsync("/api/v1/accounts", new { currency = "USD" });

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal((await JsonOf(first)).GetProperty("id").GetGuid(), (await JsonOf(second)).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Concurrent_opens_by_the_same_owner_leave_exactly_one_account()
    {
        // The real unique index decides the race; the losers must get the winner back, not a 500.
        var responses = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => As(_alice).PostAsJsonAsync("/api/v1/accounts", new { currency = "USD" }))));

        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"got {r.StatusCode}"));
        var ids = (await Task.WhenAll(responses.Select(async r => (await JsonOf(r)).GetProperty("id").GetGuid()))).Distinct().ToList();
        Assert.Single(ids);
        var list = await JsonOf(await As(_alice).GetAsync("/api/v1/accounts"));
        Assert.Equal(1, list.GetArrayLength());
    }

    [Fact]
    public async Task Different_currencies_are_different_accounts()
    {
        await OpenAccountAs(_alice, "USD");
        await OpenAccountAs(_alice, "EUR");

        var list = await JsonOf(await As(_alice).GetAsync("/api/v1/accounts"));

        Assert.Equal(["USD", "EUR"], list.EnumerateArray().Select(a => a.GetProperty("currency").GetString()));
    }

    [Theory]
    [InlineData("usd")]
    [InlineData("US")]
    [InlineData("")]
    public async Task A_malformed_currency_is_a_400_with_a_problem_json_body(string currency)
    {
        var response = await As(_alice).PostAsJsonAsync("/api/v1/accounts", new { currency });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Listing_shows_only_the_callers_own_accounts()
    {
        await OpenAccountAs(_alice);
        await OpenAccountAs(_bob);

        var alices = await JsonOf(await As(_alice).GetAsync("/api/v1/accounts"));
        var nobody = await JsonOf(await As(Guid.NewGuid()).GetAsync("/api/v1/accounts"));

        Assert.Equal(1, alices.GetArrayLength());
        Assert.Equal(0, nobody.GetArrayLength());
    }

    [Fact]
    public async Task Reading_someone_elses_account_is_a_404_identical_to_a_missing_account()
    {
        var bobs = await OpenAccountAs(_bob);

        var forbidden = await As(_alice).GetAsync($"/api/v1/accounts/{bobs}");
        var missing = await As(_alice).GetAsync($"/api/v1/accounts/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal((await JsonOf(missing)).GetProperty("detail").GetString(), (await JsonOf(forbidden)).GetProperty("detail").GetString());
        Assert.Equal("application/problem+json", forbidden.Content.Headers.ContentType?.MediaType);
    }

    // ---- fund ----

    [Fact]
    public async Task Funding_adds_to_the_balance_which_the_account_then_reports()
    {
        var account = await OpenAccountAs(_alice);

        var response = await As(_alice).SendAsync(Post($"/api/v1/accounts/{account}/fund", new { amount = 250m }, "fund-1"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(250m, (await JsonOf(response)).GetProperty("balance").GetDecimal());
        var read = await JsonOf(await As(_alice).GetAsync($"/api/v1/accounts/{account}"));
        Assert.Equal(250m, read.GetProperty("balance").GetDecimal());
    }

    [Fact]
    public async Task Replaying_a_fund_request_with_the_same_idempotency_key_does_not_credit_twice()
    {
        var account = await OpenAccountAs(_alice);

        await As(_alice).SendAsync(Post($"/api/v1/accounts/{account}/fund", new { amount = 100m }, "same-key"));
        var replay = await As(_alice).SendAsync(Post($"/api/v1/accounts/{account}/fund", new { amount = 100m }, "same-key"));

        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(100m, (await JsonOf(replay)).GetProperty("balance").GetDecimal());
    }

    [Fact]
    public async Task Funding_without_an_idempotency_key_is_a_400()
    {
        var account = await OpenAccountAs(_alice);

        var response = await As(_alice).SendAsync(Post($"/api/v1/accounts/{account}/fund", new { amount = 10m }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1000.01)]
    public async Task Funding_outside_the_per_request_limit_is_a_400_and_changes_nothing(double amount)
    {
        var account = await OpenAccountAs(_alice);

        var response = await As(_alice).SendAsync(Post($"/api/v1/accounts/{account}/fund", new { amount }, Guid.NewGuid().ToString()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0m, (await JsonOf(await As(_alice).GetAsync($"/api/v1/accounts/{account}"))).GetProperty("balance").GetDecimal());
    }

    [Fact]
    public async Task Funding_someone_elses_account_is_a_404_and_changes_nothing()
    {
        var bobs = await OpenAccountAs(_bob);

        var response = await As(_alice).SendAsync(Post($"/api/v1/accounts/{bobs}/fund", new { amount = 500m }, "k"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0m, (await JsonOf(await As(_bob).GetAsync($"/api/v1/accounts/{bobs}"))).GetProperty("balance").GetDecimal());
    }

    // ---- debit ----

    [Fact]
    public async Task Debiting_reduces_the_balance_and_reports_the_new_one()
    {
        var account = await OpenAccountAs(_alice);
        await FundAs(_alice, account, 100m);

        var response = await As(_alice).SendAsync(Post($"/api/v1/accounts/{account}/debit", new { amount = 30m, reference = "pay-1" }, "debit-1"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(70m, (await JsonOf(response)).GetProperty("balance").GetDecimal());
    }

    [Fact]
    public async Task Insufficient_funds_is_a_422_problem_and_leaves_the_balance_alone()
    {
        var account = await OpenAccountAs(_alice);
        await FundAs(_alice, account, 20m);

        var response = await As(_alice).SendAsync(Post($"/api/v1/accounts/{account}/debit", new { amount = 50m, reference = "pay-1" }, "debit-1"));
        var body = await JsonOf(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        // Payment's WalletClient shows this detail to the user as the failure reason.
        Assert.Equal("Insufficient funds.", body.GetProperty("detail").GetString());
        Assert.Equal(20m, (await JsonOf(await As(_alice).GetAsync($"/api/v1/accounts/{account}"))).GetProperty("balance").GetDecimal());
    }

    [Fact]
    public async Task Debiting_someone_elses_account_is_refused_as_not_found_and_moves_no_money()
    {
        var bobs = await OpenAccountAs(_bob);
        await FundAs(_bob, bobs, 100m);

        var response = await As(_alice).SendAsync(Post($"/api/v1/accounts/{bobs}/debit", new { amount = 100m, reference = "theft" }, "steal-1"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(100m, (await JsonOf(await As(_bob).GetAsync($"/api/v1/accounts/{bobs}"))).GetProperty("balance").GetDecimal());
    }

    [Fact]
    public async Task Replaying_a_debit_with_the_same_idempotency_key_debits_once()
    {
        var account = await OpenAccountAs(_alice);
        await FundAs(_alice, account, 100m);

        await As(_alice).SendAsync(Post($"/api/v1/accounts/{account}/debit", new { amount = 40m, reference = "p" }, "once"));
        var replay = await As(_alice).SendAsync(Post($"/api/v1/accounts/{account}/debit", new { amount = 40m, reference = "p" }, "once"));

        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(60m, (await JsonOf(replay)).GetProperty("balance").GetDecimal());
    }

    [Fact]
    public async Task Debiting_without_an_idempotency_key_is_a_400()
    {
        var account = await OpenAccountAs(_alice);

        var response = await As(_alice).SendAsync(Post($"/api/v1/accounts/{account}/debit", new { amount = 1m, reference = "p" }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- correlation ----

    [Fact]
    public async Task The_correlation_id_of_a_request_is_stamped_on_the_outbox_event_it_causes()
    {
        var account = await OpenAccountAs(_alice);
        await FundAs(_alice, account, 100m);
        var request = Post($"/api/v1/accounts/{account}/debit", new { amount = 10m, reference = "p" }, "corr-debit");
        request.Headers.Add("X-Correlation-Id", "wallet-corr-9");

        await As(_alice).SendAsync(request);

        await using var db = new WalletDbContext(new DbContextOptionsBuilder<WalletDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options);
        var debited = await db.OutboxMessages.SingleAsync(m => m.Type == "WalletDebited");
        Assert.Equal("wallet-corr-9", debited.CorrelationId);
    }
}
