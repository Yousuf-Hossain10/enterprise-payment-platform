using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Audit.Application;
using Audit.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Audit.Tests;

/// <summary>
/// The real Audit.Api HTTP pipeline (routing, JWT authentication, the audit:read permission
/// policy, the controller, problem+json errors) against a real Postgres, connecting as the
/// restricted audit_writer role. Only the RabbitMQ consumer is removed - the read side does not
/// need a broker. Entries are written through the real AuditRepository so the hash chain is real.
/// </summary>
public class AuditQueryApiTests : IAsyncLifetime
{
    // Must match Audit.Api/appsettings.json's Jwt section - the factory runs the real configuration.
    private const string Issuer = "identity-service";
    private const string Audience = "payment-platform";
    private const string SigningKey = "local-dev-only-signing-key-replace-in-real-deployment";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();
    private WebApplicationFactory<Program> _factory = default!;
    private string _writerConnectionString = default!;

    private static readonly DateTime Day = new(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc);
    private readonly Guid _paymentA = Guid.NewGuid();
    private readonly Guid _paymentB = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        var ownerConnectionString = _postgres.GetConnectionString();

        await using (var connection = new NpgsqlConnection(ownerConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("CREATE ROLE audit_writer LOGIN PASSWORD 'test-audit-writer';", connection);
            await command.ExecuteNonQueryAsync();
        }

        await using (var db = new AuditDbContext(new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(ownerConnectionString).Options))
            await db.Database.MigrateAsync();

        _writerConnectionString = new NpgsqlConnectionStringBuilder(ownerConnectionString)
        {
            Username = "audit_writer",
            Password = "test-audit-writer"
        }.ConnectionString;

        // 3 events for payment A (day 0, 1, 2) and 2 for payment B, plus 55 filler entries,
        // so pagination has to span several pages.
        await SeedAsync(_paymentA.ToString(), "PaymentCaptured", Day, correlationId: "corr-a");
        await SeedAsync(_paymentA.ToString(), "WalletDebited", Day.AddDays(1), correlationId: "corr-a");
        await SeedAsync(_paymentA.ToString(), "PaymentFailed", Day.AddDays(2));
        await SeedAsync(_paymentB.ToString(), "PaymentCaptured", Day.AddDays(1));
        await SeedAsync(_paymentB.ToString(), "WalletCredited", Day.AddDays(3));
        for (var i = 0; i < 55; i++)
            await SeedAsync($"filler-{i}", "WalletDebited", Day.AddHours(i));

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:AuditDb"] = _writerConnectionString
            }));
            // No broker in this test: drop the RabbitMQ consumer hosted service.
            builder.ConfigureServices(services => services.RemoveAll<IHostedService>());
        });
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    private async Task SeedAsync(string entityId, string type, DateTime occurredAtUtc, string? correlationId = null)
    {
        await using var db = new AuditDbContext(new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(_writerConnectionString).Options);
        await new AuditRepository(db).AppendAsync(
            Guid.NewGuid(), type, entityId, "{\"seed\":true}", correlationId, occurredAtUtc, CancellationToken.None);
    }

    private static string Token(params string[] permissions)
    {
        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString()) };
        claims.AddRange(permissions.Select(p => new Claim("permission", p)));
        var token = new JwtSecurityToken(
            Issuer, Audience, claims, expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private HttpClient ClientWithPermission()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("audit:read"));
        return client;
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    [Fact]
    public async Task A_request_without_a_token_is_unauthorized()
    {
        var response = await _factory.CreateClient().GetAsync("/api/v1/audit");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_valid_token_without_the_audit_read_permission_is_forbidden()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("wallet:debit"));

        var response = await client.GetAsync("/api/v1/audit");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_token_with_the_permission_can_query_and_gets_camelCase_json_newest_first()
    {
        var response = await ClientWithPermission().GetAsync("/api/v1/audit?limit=5");
        var body = await ReadAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = body.GetProperty("items");
        Assert.Equal(5, items.GetArrayLength());
        Assert.True(items[0].GetProperty("sequence").GetInt64() > items[1].GetProperty("sequence").GetInt64());
        Assert.NotEqual(JsonValueKind.Null, body.GetProperty("nextCursor").ValueKind);
        Assert.Equal(64, items[0].GetProperty("hash").GetString()!.Length);
    }

    [Fact]
    public async Task Filtering_by_entity_returns_only_that_entitys_events()
    {
        var response = await ClientWithPermission().GetAsync($"/api/v1/audit?entityId={_paymentA}&order=asc");
        var items = (await ReadAsync(response)).GetProperty("items");

        Assert.Equal(3, items.GetArrayLength());
        Assert.All(items.EnumerateArray(), i => Assert.Equal(_paymentA.ToString(), i.GetProperty("entityId").GetString()));
        Assert.Equal(
            ["PaymentCaptured", "WalletDebited", "PaymentFailed"],
            items.EnumerateArray().Select(i => i.GetProperty("eventType").GetString()));
    }

    [Fact]
    public async Task Filtering_by_type_and_by_correlation_id_each_narrow_the_result()
    {
        var client = ClientWithPermission();

        var byType = (await ReadAsync(await client.GetAsync($"/api/v1/audit?type=PaymentFailed"))).GetProperty("items");
        var byCorrelation = (await ReadAsync(await client.GetAsync("/api/v1/audit?correlationId=corr-a"))).GetProperty("items");

        Assert.Equal(1, byType.GetArrayLength());
        Assert.Equal(2, byCorrelation.GetArrayLength());
    }

    [Fact]
    public async Task Filters_combine_and_the_time_range_is_inclusive_of_from_and_exclusive_of_to()
    {
        var client = ClientWithPermission();
        var from = Uri.EscapeDataString(Day.AddDays(1).ToString("O"));
        var to = Uri.EscapeDataString(Day.AddDays(2).ToString("O"));

        var response = await client.GetAsync($"/api/v1/audit?entityId={_paymentA}&from={from}&to={to}");
        var items = (await ReadAsync(response)).GetProperty("items");

        // payment A has events at day 0, 1, 2 -> only day 1 falls in [day1, day2).
        var only = Assert.Single(items.EnumerateArray());
        Assert.Equal("WalletDebited", only.GetProperty("eventType").GetString());
    }

    [Theory]
    [InlineData("asc")]
    [InlineData("desc")]
    public async Task Walking_every_page_returns_each_of_the_sixty_entries_exactly_once(string order)
    {
        var client = ClientWithPermission();
        var sequences = new List<long>();
        string? cursor = null;
        var pages = 0;

        do
        {
            var url = $"/api/v1/audit?limit=7&order={order}" + (cursor is null ? "" : $"&cursor={cursor}");
            var body = await ReadAsync(await client.GetAsync(url));
            sequences.AddRange(body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("sequence").GetInt64()));
            cursor = body.GetProperty("nextCursor").GetString();
            pages++;
        } while (cursor is not null && pages < 50);

        Assert.Equal(60, sequences.Count);
        Assert.Equal(60, sequences.Distinct().Count());
        Assert.Equal(9, pages); // ceil(60 / 7)
        Assert.Equal(order == "asc" ? sequences.OrderBy(s => s) : sequences.OrderByDescending(s => s), sequences);
    }

    [Fact]
    public async Task A_cursor_stays_valid_while_new_entries_are_appended_between_pages()
    {
        var client = ClientWithPermission();
        var first = await ReadAsync(await client.GetAsync("/api/v1/audit?limit=10&order=asc"));
        var cursor = first.GetProperty("nextCursor").GetString();
        var lastSeenSequence = first.GetProperty("items").EnumerateArray().Last().GetProperty("sequence").GetInt64();

        await SeedAsync("late-arrival", "WalletDebited", Day.AddDays(10));

        var second = await ReadAsync(await client.GetAsync($"/api/v1/audit?limit=10&order=asc&cursor={cursor}"));
        var secondSequences = second.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("sequence").GetInt64()).ToList();

        // With OFFSET pagination a concurrent insert shifts rows and repeats/skips; with a keyset
        // cursor the second page continues exactly where the first stopped.
        Assert.Equal(lastSeenSequence + 1, secondSequences[0]);
        Assert.Equal(10, secondSequences.Distinct().Count());
    }

    [Theory]
    [InlineData("limit=0")]
    [InlineData("limit=201")]
    [InlineData("limit=abc")]
    [InlineData("order=sideways")]
    [InlineData("cursor=!!!")]
    [InlineData("from=2026-11-21T00:00:00Z&to=2026-11-20T00:00:00Z")]
    public async Task Invalid_parameters_are_rejected_with_a_400(string query)
    {
        var response = await ClientWithPermission().GetAsync($"/api/v1/audit?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Invalid_parameters_return_a_problem_json_body()
    {
        var response = await ClientWithPermission().GetAsync("/api/v1/audit?limit=0");
        var body = await ReadAsync(response);

        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(400, body.GetProperty("status").GetInt32());
        Assert.Contains("limit", body.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task The_audit_resource_has_no_write_routes(string method)
    {
        var response = await ClientWithPermission().SendAsync(new HttpRequestMessage(new HttpMethod(method), "/api/v1/audit"));

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    // ---- chain verification endpoint ----

    [Fact]
    public async Task Verifying_an_intact_chain_reports_valid_and_counts_every_entry()
    {
        var response = await ClientWithPermission().GetAsync("/api/v1/audit/verify");
        var body = await ReadAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(body.GetProperty("isValid").GetBoolean());
        Assert.Equal(60, body.GetProperty("entriesChecked").GetInt64());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("brokenAtSequence").ValueKind);
    }

    [Fact]
    public async Task Verifying_requires_the_audit_read_permission()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync("/api/v1/audit/verify")).StatusCode);

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("wallet:debit"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/audit/verify")).StatusCode);
    }

    [Fact]
    public async Task A_tampered_row_is_located_exactly_and_earlier_entries_still_count_as_verified()
    {
        var client = ClientWithPermission();
        var all = (await ReadAsync(await client.GetAsync("/api/v1/audit?limit=200&order=asc"))).GetProperty("items");
        var tamperedSequence = all[29].GetProperty("sequence").GetInt64(); // the 30th entry

        // A privileged operator who got past the role grants disables the trigger and edits history.
        await using (var connection = new NpgsqlConnection(_postgres.GetConnectionString()))
        {
            await connection.OpenAsync();
            foreach (var sql in new[]
            {
                "ALTER TABLE \"AuditEntries\" DISABLE TRIGGER audit_entries_no_update_delete;",
                $"UPDATE \"AuditEntries\" SET \"Payload\" = 'forged' WHERE \"Sequence\" = {tamperedSequence};",
                "ALTER TABLE \"AuditEntries\" ENABLE TRIGGER audit_entries_no_update_delete;"
            })
            {
                await using var command = new NpgsqlCommand(sql, connection);
                await command.ExecuteNonQueryAsync();
            }
        }

        var body = await ReadAsync(await client.GetAsync("/api/v1/audit/verify"));

        Assert.False(body.GetProperty("isValid").GetBoolean());
        Assert.Equal(tamperedSequence, body.GetProperty("brokenAtSequence").GetInt64());
        Assert.Equal(29, body.GetProperty("entriesChecked").GetInt64());
        Assert.Contains("modified", body.GetProperty("reason").GetString());

        // Starting after the forged row, the rest of the chain is still internally consistent.
        var after = await ReadAsync(await client.GetAsync($"/api/v1/audit/verify?fromSequence={tamperedSequence + 1}"));
        Assert.True(after.GetProperty("isValid").GetBoolean());
    }

    [Fact]
    public async Task Verifying_from_a_later_sequence_checks_only_that_suffix()
    {
        var client = ClientWithPermission();
        var all = (await ReadAsync(await client.GetAsync("/api/v1/audit?limit=200&order=asc"))).GetProperty("items");
        var from = all[40].GetProperty("sequence").GetInt64();

        var body = await ReadAsync(await client.GetAsync($"/api/v1/audit/verify?fromSequence={from}"));

        Assert.True(body.GetProperty("isValid").GetBoolean());
        Assert.Equal(20, body.GetProperty("entriesChecked").GetInt64());
    }

    [Fact]
    public async Task A_negative_from_sequence_is_rejected()
    {
        var response = await ClientWithPermission().GetAsync("/api/v1/audit/verify?fromSequence=-1");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- external anchor ----

    [Fact]
    public async Task Verification_reports_the_current_head_so_it_can_be_recorded_as_the_next_anchor()
    {
        var client = ClientWithPermission();
        var all = (await ReadAsync(await client.GetAsync("/api/v1/audit?limit=200&order=desc"))).GetProperty("items");
        var newest = all[0];

        var body = await ReadAsync(await client.GetAsync("/api/v1/audit/verify"));

        Assert.Equal(newest.GetProperty("sequence").GetInt64(), body.GetProperty("headSequence").GetInt64());
        Assert.Equal(newest.GetProperty("hash").GetString(), body.GetProperty("headHash").GetString());
    }

    [Fact]
    public async Task A_matching_anchor_verifies_and_survives_new_entries_being_appended_after_it()
    {
        var client = ClientWithPermission();
        var head = await ReadAsync(await client.GetAsync("/api/v1/audit/verify"));
        var sequence = head.GetProperty("headSequence").GetInt64();
        var hash = head.GetProperty("headHash").GetString();

        await SeedAsync("after-anchor", "WalletDebited", Day.AddDays(20));

        var body = await ReadAsync(await client.GetAsync($"/api/v1/audit/verify?anchorSequence={sequence}&anchorHash={hash}"));

        Assert.True(body.GetProperty("isValid").GetBoolean());
        Assert.Equal(61, body.GetProperty("entriesChecked").GetInt64());
    }

    [Fact]
    public async Task A_full_rewrite_with_recomputed_hashes_passes_the_chain_check_but_not_the_anchor()
    {
        var client = ClientWithPermission();
        var head = await ReadAsync(await client.GetAsync("/api/v1/audit/verify"));
        var anchorSequence = head.GetProperty("headSequence").GetInt64();
        var anchorHash = head.GetProperty("headHash").GetString();

        // An attacker with full database control rewrites an early entry AND recomputes every later hash,
        // so the chain is perfectly self-consistent. Triggers disabled, as a superuser can.
        await using (var db = new AuditDbContext(new DbContextOptionsBuilder<AuditDbContext>().UseNpgsql(_postgres.GetConnectionString()).Options))
        {
            var entries = await db.AuditEntries.AsNoTracking().OrderBy(e => e.Sequence).ToListAsync();
            await using var connection = new NpgsqlConnection(_postgres.GetConnectionString());
            await connection.OpenAsync();
            await ExecAsync(connection, "ALTER TABLE \"AuditEntries\" DISABLE TRIGGER audit_entries_no_update_delete;");

            string? previousHash = null;
            for (var i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                var payload = i == 5 ? "{\"forged\":true}" : e.Payload;
                var hash = Audit.Domain.AuditEntry.ComputeHash(
                    e.Id, e.EventMessageId, e.EventType, e.EntityId, payload, e.CorrelationId, e.OccurredAtUtc, previousHash);
                await using var update = new NpgsqlCommand(
                    "UPDATE \"AuditEntries\" SET \"Payload\" = @p, \"PreviousHash\" = @prev, \"Hash\" = @h WHERE \"Sequence\" = @s", connection);
                update.Parameters.AddWithValue("p", payload);
                update.Parameters.AddWithValue("prev", (object?)previousHash ?? DBNull.Value);
                update.Parameters.AddWithValue("h", hash);
                update.Parameters.AddWithValue("s", e.Sequence);
                await update.ExecuteNonQueryAsync();
                previousHash = hash;
            }

            await ExecAsync(connection, "ALTER TABLE \"AuditEntries\" ENABLE TRIGGER audit_entries_no_update_delete;");
        }

        // The forgery is undetectable from inside the database...
        var withoutAnchor = await ReadAsync(await client.GetAsync("/api/v1/audit/verify"));
        Assert.True(withoutAnchor.GetProperty("isValid").GetBoolean());

        // ...but the hash published before the attack no longer matches.
        var withAnchor = await ReadAsync(await client.GetAsync($"/api/v1/audit/verify?anchorSequence={anchorSequence}&anchorHash={anchorHash}"));
        Assert.False(withAnchor.GetProperty("isValid").GetBoolean());
        Assert.Contains("rewritten", withAnchor.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task An_anchor_for_an_entry_that_no_longer_exists_fails_verification()
    {
        var body = await ReadAsync(await ClientWithPermission().GetAsync($"/api/v1/audit/verify?anchorSequence=999999&anchorHash={new string('a', 64)}"));

        Assert.False(body.GetProperty("isValid").GetBoolean());
    }

    [Theory]
    [InlineData("anchorSequence=5")]
    [InlineData("anchorHash=abc")]
    public async Task An_anchor_must_supply_both_the_sequence_and_the_hash(string query)
    {
        var response = await ClientWithPermission().GetAsync($"/api/v1/audit/verify?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task ExecAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
