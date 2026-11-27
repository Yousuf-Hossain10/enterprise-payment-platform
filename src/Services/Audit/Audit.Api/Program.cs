using Audit.Application;
using Audit.Infrastructure;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging;
using BuildingBlocks.Observability;
using BuildingBlocks.Security;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Host.UsePlatformSerilog();
builder.Services.AddPlatformObservability(serviceName: "audit-service");

// Runs as the restricted `audit_writer` Postgres role (SELECT + INSERT only), never the
// database owner - see the AddAuditEntries migration. Migrations are applied separately,
// as the owner (AuditDbContextFactory / AUDIT_DB_CONNECTION).
builder.Services.AddDbContext<AuditDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("AuditDb")));

builder.Services.AddScoped<IAuditRepository, AuditRepository>();
builder.Services.AddScoped<RecordEventCommandHandler>();

// Read side: the cursor-paginated query API (AuditController, requires the audit:read permission).
builder.Services.AddScoped<IAuditQueryRepository, AuditQueryRepository>();
builder.Services.AddScoped<QueryAuditEntriesQueryHandler>();
builder.Services.AddScoped<VerifyAuditChainQueryHandler>();

builder.Services.AddPlatformJwtAuthentication();

// Publishes the chain head to the log on an interval - the external anchor that lets verification
// prove history was not rewritten wholesale (see AuditAnchorBackgroundService).
builder.Services.AddValidatedOptions<AuditAnchorOptions>("AuditAnchor");
builder.Services.AddHostedService<AuditAnchorBackgroundService>();

// Audit records EVERYTHING published to the platform exchange: the "#" routing key matches
// every routing key on the topic exchange, so event types added to any service later are
// audited without touching this service (see appsettings "RabbitMqConsumer").
builder.Services.AddRabbitMqConsumer();
builder.Services.AddScoped<IEventHandler, AuditEventHandler>();

builder.Services.AddHealthChecks()
    .AddNpgSql(builder.Configuration.GetConnectionString("AuditDb")!, tags: [HealthCheckEndpointExtensions.ReadyTag]);

builder.Services.AddControllers();
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// No HTTPS redirection here: services speak plain HTTP inside the private network and TLS terminates at the
// edge (docs/Security-Model.md section 4). In a container there is no HTTPS port to redirect to, so the middleware
// only logged a warning on every request.

app.UseCorrelationId();
app.UseProblemDetailsExceptionHandler();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapPlatformHealthChecks();
app.UseOpenTelemetryPrometheusScrapingEndpoint();

app.Run();

// Exposes the entry point to WebApplicationFactory-based tests.
public partial class Program;
