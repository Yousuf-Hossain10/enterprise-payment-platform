using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Notification.Infrastructure;

/// <summary>
/// Lets `dotnet ef migrations add` run against this project directly, without
/// spinning up the full Notification.Api host. Only used at migration-authoring
/// time - Notification.Api wires the real connection string via configuration
/// (ConnectionStrings:NotificationDb) at runtime. Defaults to the standard
/// `kubectl port-forward svc/postgres-postgresql 5432:5432` port; override
/// with NOTIFICATION_DB_CONNECTION if that port is unavailable locally.
/// </summary>
public class NotificationDbContextFactory : IDesignTimeDbContextFactory<NotificationDbContext>
{
    public NotificationDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("NOTIFICATION_DB_CONNECTION")
            ?? "Host=localhost;Port=5432;Database=notification;Username=payment_platform;Password=local-dev-payment-platform";

        var optionsBuilder = new DbContextOptionsBuilder<NotificationDbContext>();
        optionsBuilder.UseNpgsql(connectionString);

        return new NotificationDbContext(optionsBuilder.Options);
    }
}
