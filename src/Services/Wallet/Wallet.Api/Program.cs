using BuildingBlocks.Common;
using BuildingBlocks.Messaging;
using BuildingBlocks.Observability;
using BuildingBlocks.Security;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Wallet.Application;
using Wallet.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Host.UsePlatformSerilog();
builder.Services.AddPlatformObservability(serviceName: "wallet-service");

builder.Services.AddDbContext<WalletDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("WalletDb")));

builder.Services.AddScoped<IAccountRepository, AccountRepository>();
builder.Services.AddScoped<IValidator<DebitCommand>, DebitCommandValidator>();
builder.Services.AddScoped<IValidator<CreditCommand>, CreditCommandValidator>();
builder.Services.AddScoped<DebitCommandHandler>();
builder.Services.AddScoped<CreditCommandHandler>();

// The HTTP surface (AccountsController): open/list/read/fund the caller's own accounts, and the
// owner-checked debit Payment calls. Ownership comes from the validated JWT's subject.
builder.Services.AddScoped<IValidator<OpenAccountCommand>, OpenAccountCommandValidator>();
builder.Services.AddScoped<IValidator<FundAccountCommand>, FundAccountCommandValidator>();
builder.Services.AddScoped<OpenAccountCommandHandler>();
builder.Services.AddScoped<GetAccountsQueryHandler>();
builder.Services.AddScoped<GetAccountQueryHandler>();
builder.Services.AddScoped<FundAccountCommandHandler>();
builder.Services.AddScoped<DebitOwnedAccountCommandHandler>();

builder.Services.AddPlatformJwtAuthentication();

builder.Services.AddScoped<IReconciliationRepository, ReconciliationRepository>();
builder.Services.AddScoped<GetReconciliationReportQueryHandler>();

// Outbox dispatch - WalletDebited/WalletCredited events written by
// AccountRepository.EnqueueEvent (same transaction as the ledger write) are picked
// up by the background dispatcher registered here and published to RabbitMQ.
// The dispatcher runs independently of HTTP: it operates purely off what's already
// durably written to WalletDb.
builder.Services.AddOutboxDispatcher();
builder.Services.AddScoped<IOutboxStore, WalletOutboxStore>();

builder.Services.AddHealthChecks()
    .AddNpgSql(builder.Configuration.GetConnectionString("WalletDb")!, tags: [HealthCheckEndpointExtensions.ReadyTag]);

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
