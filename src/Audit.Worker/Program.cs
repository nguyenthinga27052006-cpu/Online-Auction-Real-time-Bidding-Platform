using Audit.Worker.Data;
using Audit.Worker.Messaging;
using Auction.Contracts.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("AuctionDb");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Configure ConnectionStrings:AuctionDb before starting Audit.Worker.");
}

builder.Services.AddDbContext<AuditDbContext>(options =>
    options.UseNpgsql(connectionString,
        postgres => postgres.MigrationsHistoryTable("__AuditMigrationsHistory")));
builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddHostedService<AuditConsumerService>();

using var host = builder.Build();
await using (var scope = host.Services.CreateAsyncScope())
{
    var database = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
    await database.Database.MigrateAsync();
}

await host.RunAsync();
