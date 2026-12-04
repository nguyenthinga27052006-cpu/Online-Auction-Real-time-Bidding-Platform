using Audit.Worker.Data;
using Audit.Worker.Models;
using Microsoft.EntityFrameworkCore;

namespace Auction.Api.Tests;

public sealed class AuditDbContextModelTests
{
    [Fact]
    public void Model_MapsAuditLogsWithUniqueEventId()
    {
        var options = new DbContextOptionsBuilder<AuditDbContext>()
            .UseNpgsql("Host=localhost;Database=auction;Username=unused;Password=unused")
            .Options;

        using var database = new AuditDbContext(options);
        var auditLog = database.Model.FindEntityType(typeof(AuditLog));

        Assert.Equal("audit_logs", auditLog?.GetTableName());
        Assert.Equal(["EventId"], auditLog!.FindPrimaryKey()!.Properties
            .Select(property => property.Name));
    }
}
