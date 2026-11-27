using BuildingBlocks.Common;
using BuildingBlocks.Messaging;
using BuildingBlocks.Observability;
using Microsoft.EntityFrameworkCore;
using Notification.Application;
using Notification.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Host.UsePlatformSerilog();
builder.Services.AddPlatformObservability(serviceName: "notification-service");

builder.Services.AddDbContext<NotificationDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("NotificationDb")));

builder.Services.AddScoped<INotificationRepository, NotificationRepository>();
builder.Services.AddScoped<ProcessEventCommandHandler>();

// Subscribes to the events this service cares about (Microservice-Responsibilities.md:
// PaymentCaptured, PaymentFailed, WalletDebited, WalletCredited). NotificationEventHandler
// replaces Day 39's LoggingEventHandler scaffold with the real ProcessedEvents-backed,
// template-rendering handler.
builder.Services.AddRabbitMqConsumer();
builder.Services.AddScoped<IEventHandler, NotificationEventHandler>();

builder.Services.AddHealthChecks()
    .AddNpgSql(builder.Configuration.GetConnectionString("NotificationDb")!, tags: [HealthCheckEndpointExtensions.ReadyTag]);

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

app.UseAuthorization();

app.MapControllers();
app.MapPlatformHealthChecks();
app.UseOpenTelemetryPrometheusScrapingEndpoint();

app.Run();
