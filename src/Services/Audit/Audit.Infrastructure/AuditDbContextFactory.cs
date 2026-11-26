using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Audit.Infrastructure;

/// <summary>
/// Lets `dotnet ef migrations add` / `database update` run against this project
/// directly, without spinning up Audit.Api. Migrations must run as the database OWNER
/// (they create tables, triggers and grants) - never as the restricted `audit_writer`
/// role the running service uses. Defaults to the Docker Compose Postgres
/// (host port 34567); override with AUDIT_DB_CONNECTION.
/// </summary>
public class AuditDbContextFactory : IDesignTimeDbContextFactory<AuditDbContext>
{
    public AuditDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("AUDIT_DB_CONNECTION")
            ?? "Host=localhost;Port=34567;Database=audit;Username=payment_platform;Password=local-dev-payment-platform";

        var optionsBuilder = new DbContextOptionsBuilder<AuditDbContext>();
        optionsBuilder.UseNpgsql(connectionString);

        return new AuditDbContext(optionsBuilder.Options);
    }
}
