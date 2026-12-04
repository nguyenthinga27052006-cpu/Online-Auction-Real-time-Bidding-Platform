using Auction.Api.Data;
using Auction.Api.Endpoints;
using Auction.Api.Hubs;
using Auction.Api.Messaging;
using Auction.Api.Security;
using Auction.Contracts.Grpc;
using Auction.Contracts.Messaging;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("AuctionDb");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Configure ConnectionStrings:AuctionDb before starting Auction.Api.");
}

var bidValidationUrl = builder.Configuration["Grpc:BidValidationUrl"];
if (!Uri.TryCreate(bidValidationUrl, UriKind.Absolute, out var bidValidationAddress) ||
    (bidValidationAddress.Scheme != Uri.UriSchemeHttp &&
     bidValidationAddress.Scheme != Uri.UriSchemeHttps))
{
    throw new InvalidOperationException(
        "Configure Grpc:BidValidationUrl with an absolute HTTP or HTTPS URL before starting Auction.Api.");
}

builder.Services.AddDbContext<AuctionDbContext>(options =>
    options.UseNpgsql(connectionString));
builder.Services.AddGrpcClient<BidValidationService.BidValidationServiceClient>(options =>
    options.Address = bidValidationAddress);
builder.Services.AddSignalR();
builder.Services.Configure<DemoIdentityOptions>(
    builder.Configuration.GetSection(DemoIdentityOptions.SectionName));
builder.Services.AddSingleton<DemoIdentityResolver>();
builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddHostedService<OutboxPublisherService>();
builder.Services.AddHostedService<RealtimeEventConsumerService>();

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var database = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
    await database.Database.MigrateAsync();
}

app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }));
app.MapAuctionEndpoints();
app.MapHub<AuctionHub>("/hubs/auction");

app.Run();

public partial class Program { }
