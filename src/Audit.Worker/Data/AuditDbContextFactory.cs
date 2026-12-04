using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Audit.Worker.Data;

public sealed class AuditDbContextFactory : IDesignTimeDbContextFactory<AuditDbContext>
{
    public AuditDbContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable("ConnectionStrings__AuctionDb") ??
            "Host=localhost;Port=5432;Database=online_auction;Username=postgres";
        var options = new DbContextOptionsBuilder<AuditDbContext>()
            .UseNpgsql(connectionString,
                postgres => postgres.MigrationsHistoryTable("__AuditMigrationsHistory"))
            .Options;
        return new AuditDbContext(options);
    }
}
