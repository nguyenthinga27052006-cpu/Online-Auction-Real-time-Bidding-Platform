using Auction.Api.Data;
using Auction.Api.Endpoints;
using Auction.Api.Security;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("AuctionDb");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Configure ConnectionStrings:AuctionDb before starting Auction.Api.");
}

builder.Services.AddDbContext<AuctionDbContext>(options =>
    options.UseNpgsql(connectionString));
builder.Services.Configure<DemoIdentityOptions>(
    builder.Configuration.GetSection(DemoIdentityOptions.SectionName));
builder.Services.AddSingleton<DemoIdentityResolver>();

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var database = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
    await database.Database.MigrateAsync();
}

app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }));
app.MapAuctionEndpoints();

app.Run();

public partial class Program { }
