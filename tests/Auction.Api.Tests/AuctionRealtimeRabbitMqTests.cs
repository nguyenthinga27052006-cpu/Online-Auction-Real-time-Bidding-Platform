using System.Net;
using System.Net.Http.Json;
using System.Threading.Channels;
using Auction.Api.Data;
using Auction.Api.Endpoints;
using Auction.Api.Hubs;
using Auction.Api.Models;
using Auction.Api.Messaging;
using Auction.Api.Security;
using Auction.Contracts.Grpc;
using Auction.Contracts.Events;
using Auction.Contracts.Messaging;
using BidValidation.GrpcService.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using AuctionEntity = Auction.Api.Models.Auction;

namespace Auction.Api.Tests;

[Collection(Stage4RabbitMqIntegrationCollection.Name)]
public sealed class AuctionRealtimeRabbitMqTests
{
    [RabbitMqIntegrationFact]
    public async Task SendsBidAcceptedOnlyToAuthorizedConnectionsWatchingThatAuction()
    {
        var connectionString = RabbitMqIntegrationTestSupport.DatabaseConnectionString;
        var rabbitOptions = RabbitMqIntegrationTestSupport.CreateRabbitMqOptions();
        var firstAuctionId = Guid.NewGuid();
        var secondAuctionId = Guid.NewGuid();
        await using var databaseProvider =
            RabbitMqIntegrationTestSupport.CreateAuctionDatabaseProvider();
        await using (var scope = databaseProvider.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
            await database.Database.MigrateAsync();
            var now = DateTimeOffset.UtcNow;
            database.Auctions.AddRange(
                CreateAuction(firstAuctionId, now),
                CreateAuction(secondAuctionId, now));
            await database.SaveChangesAsync();
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(AuctionHub).Assembly.GetName().Name,
            EnvironmentName = Environments.Development
        });
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSignalR();
        builder.Services.AddDbContext<AuctionDbContext>(options =>
            options.UseNpgsql(connectionString));
        builder.Services.AddSingleton<DemoIdentityResolver>(services =>
        {
            var identityOptions = new DemoIdentityOptions
            {
                Enabled = true,
                HeaderName = "X-Demo-User",
                Users =
                [
                    new DemoUserOptions { Key = "bidder", Id = "test-bidder", Role = "Bidder" },
                    new DemoUserOptions { Key = "organizer", Id = "test-organizer", Role = "Organizer" }
                ]
            };
            return new DemoIdentityResolver(
                Options.Create(identityOptions),
                services.GetRequiredService<IWebHostEnvironment>());
        });

        var app = builder.Build();
        RealtimeEventConsumerService? consumer = null;
        var connections = new List<HubConnection>();
        var receivers = new List<Channel<BidAcceptedEvent>>();
        try
        {
            app.MapHub<AuctionHub>("/hubs/auction");
            await app.StartAsync();
            var server = app.Services.GetRequiredService<IServer>();
            var address = server.Features.Get<IServerAddressesFeature>()!.Addresses.Single();

            var firstBidder = CreateClient(address, "bidder");
            var secondBidder = CreateClient(address, "bidder");
            var otherAuctionBidder = CreateClient(address, "bidder");
            var organizer = CreateClient(address, "organizer");
            connections.AddRange(
                [firstBidder.Connection, secondBidder.Connection,
                    otherAuctionBidder.Connection, organizer.Connection]);
            receivers.AddRange(
                [firstBidder.Events, secondBidder.Events,
                    otherAuctionBidder.Events, organizer.Events]);

            await Task.WhenAll(connections.Select(connection => connection.StartAsync()));
            await Task.WhenAll(
                firstBidder.Connection.InvokeAsync("WatchAuction", firstAuctionId),
                secondBidder.Connection.InvokeAsync("WatchAuction", firstAuctionId),
                otherAuctionBidder.Connection.InvokeAsync("WatchAuction", secondAuctionId));

            await Assert.ThrowsAsync<HubException>(
                () => organizer.Connection.InvokeAsync("WatchAuction", firstAuctionId));
            await Assert.ThrowsAsync<HubException>(
                () => otherAuctionBidder.Connection.InvokeAsync("WatchAuction", Guid.NewGuid()));
            await Assert.ThrowsAsync<HubException>(
                () => otherAuctionBidder.Connection.InvokeAsync("WatchAuction", Guid.Empty));

            consumer = new RealtimeEventConsumerService(
                app.Services.GetRequiredService<IHubContext<AuctionHub>>(),
                Options.Create(rabbitOptions),
                NullLogger<RealtimeEventConsumerService>.Instance);
            await consumer.StartAsync(CancellationToken.None);

            var firstEvent = CreateEvent(firstAuctionId, bidSequence: 1);
            await RabbitMqIntegrationTestSupport.PublishEventsAsync(
                rabbitOptions, CancellationToken.None, firstEvent);
            Assert.Equal(firstEvent, await ReadEventAsync(firstBidder.Events));
            Assert.Equal(firstEvent, await ReadEventAsync(secondBidder.Events));
            await AssertNoEventAsync(otherAuctionBidder.Events);

            var secondEvent = CreateEvent(secondAuctionId, bidSequence: 1);
            await RabbitMqIntegrationTestSupport.PublishEventsAsync(
                rabbitOptions, CancellationToken.None, secondEvent);
            Assert.Equal(secondEvent, await ReadEventAsync(otherAuctionBidder.Events));
            await AssertNoEventAsync(firstBidder.Events);
            await AssertNoEventAsync(secondBidder.Events);

            await firstBidder.Connection.InvokeAsync("StopWatchingAuction", firstAuctionId);
            var thirdEvent = CreateEvent(firstAuctionId, bidSequence: 2);
            await RabbitMqIntegrationTestSupport.PublishEventsAsync(
                rabbitOptions, CancellationToken.None, thirdEvent);
            Assert.Equal(thirdEvent, await ReadEventAsync(secondBidder.Events));
            await AssertNoEventAsync(firstBidder.Events);
        }
        finally
        {
            if (consumer is not null)
            {
                using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await consumer.StopAsync(stopTimeout.Token);
            }

            foreach (var connection in connections)
            {
                if (connection.State != HubConnectionState.Disconnected)
                {
                    await connection.StopAsync();
                }

                await connection.DisposeAsync();
            }

            foreach (var receiver in receivers)
            {
                receiver.Writer.TryComplete();
            }

            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [RabbitMqIntegrationFact]
    public async Task AcceptsHttpBidAndStreamsItThroughOutboxToWatchingClient()
    {
        var connectionString = RabbitMqIntegrationTestSupport.DatabaseConnectionString;
        var rabbitOptions = RabbitMqIntegrationTestSupport.CreateRabbitMqOptions();
        await using var databaseProvider =
            RabbitMqIntegrationTestSupport.CreateAuctionDatabaseProvider();
        await using (var scope = databaseProvider.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
            await database.Database.MigrateAsync();
        }

        var validatorBuilder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(BidValidationGrpcService).Assembly.GetName().Name,
            EnvironmentName = Environments.Development
        });
        validatorBuilder.WebHost.ConfigureKestrel(options =>
            options.Listen(IPAddress.Loopback, 0, endpoint =>
                endpoint.Protocols = HttpProtocols.Http2));
        validatorBuilder.Services.AddGrpc();

        WebApplication? validator = null;
        WebApplication? api = null;
        HubConnection? bidder = null;
        var receivedEvents = Channel.CreateUnbounded<BidAcceptedEvent>();
        try
        {
            validator = validatorBuilder.Build();
            validator.MapGrpcService<BidValidationGrpcService>();
            await validator.StartAsync();
            var validatorAddress = validator.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single();

            var apiBuilder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ApplicationName = typeof(AuctionHub).Assembly.GetName().Name,
                EnvironmentName = Environments.Development
            });
            apiBuilder.WebHost.ConfigureKestrel(options =>
                options.Listen(IPAddress.Loopback, 0));
            apiBuilder.Services.AddSignalR();
            apiBuilder.Services.AddDbContext<AuctionDbContext>(options =>
                options.UseNpgsql(connectionString));
            apiBuilder.Services.AddGrpcClient<BidValidationService.BidValidationServiceClient>(
                options => options.Address = new Uri(validatorAddress));
            apiBuilder.Services.AddSingleton<DemoIdentityResolver>(services =>
                new DemoIdentityResolver(
                    Options.Create(new DemoIdentityOptions
                    {
                        Enabled = true,
                        HeaderName = "X-Demo-User",
                        Users =
                        [
                            new DemoUserOptions
                            {
                                Key = "bidder",
                                Id = "test-bidder",
                                Role = "Bidder"
                            },
                            new DemoUserOptions
                            {
                                Key = "organizer",
                                Id = "test-organizer",
                                Role = "Organizer"
                            }
                        ]
                    }),
                    services.GetRequiredService<IWebHostEnvironment>()));
            apiBuilder.Services.Configure<RabbitMqOptions>(options =>
            {
                options.HostName = rabbitOptions.HostName;
                options.Port = rabbitOptions.Port;
                options.VirtualHost = rabbitOptions.VirtualHost;
                options.UserName = rabbitOptions.UserName;
                options.Password = rabbitOptions.Password;
                options.PollIntervalMilliseconds = rabbitOptions.PollIntervalMilliseconds;
                options.ConsumerPrefetchCount = rabbitOptions.ConsumerPrefetchCount;
                options.MaximumRetryDelaySeconds = rabbitOptions.MaximumRetryDelaySeconds;
            });
            apiBuilder.Services.AddHostedService<OutboxPublisherService>();
            apiBuilder.Services.AddHostedService<RealtimeEventConsumerService>();

            api = apiBuilder.Build();
            api.MapAuctionEndpoints();
            api.MapHub<AuctionHub>("/hubs/auction");
            await api.StartAsync();
            var apiAddress = api.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single();

            using var organizerClient = new HttpClient { BaseAddress = new Uri(apiAddress) };
            organizerClient.DefaultRequestHeaders.Add("X-Demo-User", "organizer");
            var now = DateTimeOffset.UtcNow;
            using var createResponse = await organizerClient.PostAsJsonAsync(
                "/auctions",
                new CreateAuctionRequest(
                    "Realtime end-to-end test",
                    "Auction created through the public endpoint.",
                    StartingPriceVnd: 100000,
                    MinimumIncrementVnd: 10000,
                    StartAtUtc: now.AddMinutes(-1),
                    EndAtUtc: now.AddHours(1)));
            Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
            var auction = await createResponse.Content.ReadFromJsonAsync<AuctionResponse>();
            Assert.NotNull(auction);

            bidder = new HubConnectionBuilder()
                .WithUrl($"{apiAddress}/hubs/auction", options =>
                    options.Headers.Add("X-Demo-User", "bidder"))
                .Build();
            bidder.On<BidAcceptedEvent>("BidAccepted", acceptedEvent =>
                receivedEvents.Writer.TryWrite(acceptedEvent));
            await bidder.StartAsync();
            await bidder.InvokeAsync("WatchAuction", auction.Id);

            using var bidderClient = new HttpClient { BaseAddress = new Uri(apiAddress) };
            using var bidRequest = new HttpRequestMessage(
                HttpMethod.Post,
                $"/auctions/{auction.Id}/bids");
            bidRequest.Headers.Add("X-Demo-User", "bidder");
            bidRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
            bidRequest.Content = JsonContent.Create(new PlaceBidRequest(110000));
            using var bidResponse = await bidderClient.SendAsync(bidRequest);
            Assert.Equal(HttpStatusCode.Created, bidResponse.StatusCode);
            var bid = await bidResponse.Content.ReadFromJsonAsync<BidResponse>();
            Assert.NotNull(bid);

            var acceptedEvent = await ReadEventAsync(receivedEvents);
            Assert.Equal(auction.Id, acceptedEvent.AuctionId);
            Assert.Equal(bid.Id, acceptedEvent.BidId);
            Assert.Equal("test-bidder", acceptedEvent.BidderId);
            Assert.Equal(110000, acceptedEvent.AmountVnd);
            Assert.Equal(110000, acceptedEvent.CurrentPriceVnd);
            Assert.Equal(1, acceptedEvent.BidSequence);

            await RabbitMqIntegrationTestSupport.WaitForAsync(async () =>
            {
                await using var scope = databaseProvider.CreateAsyncScope();
                var database = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
                return await database.OutboxMessages.AnyAsync(message =>
                    message.EventId == acceptedEvent.EventId &&
                    message.PublishedAtUtc != null);
            }, "The accepted bid event was not marked as published from the outbox.");

            using var rejectedBidRequest = new HttpRequestMessage(
                HttpMethod.Post,
                $"/auctions/{auction.Id}/bids");
            rejectedBidRequest.Headers.Add("X-Demo-User", "bidder");
            rejectedBidRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
            rejectedBidRequest.Content = JsonContent.Create(new PlaceBidRequest(115000));
            using var rejectedBidResponse = await bidderClient.SendAsync(rejectedBidRequest);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, rejectedBidResponse.StatusCode);
            await AssertNoEventAsync(receivedEvents);

            await using (var scope = databaseProvider.CreateAsyncScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<AuctionDbContext>();
                Assert.Equal(1, await database.Bids.CountAsync(bidItem =>
                    bidItem.AuctionId == auction.Id));
                Assert.Equal(1, await database.OutboxMessages.CountAsync(message =>
                    message.AggregateId == auction.Id));
            }
        }
        finally
        {
            if (bidder is not null)
            {
                if (bidder.State != HubConnectionState.Disconnected)
                {
                    await bidder.StopAsync();
                }

                await bidder.DisposeAsync();
            }

            receivedEvents.Writer.TryComplete();
            if (api is not null)
            {
                await api.StopAsync();
                await api.DisposeAsync();
            }

            if (validator is not null)
            {
                await validator.StopAsync();
                await validator.DisposeAsync();
            }
        }
    }

    private static AuctionEntity CreateAuction(Guid id, DateTimeOffset now) => new()
    {
        Id = id,
        ProductName = "SignalR integration test",
        StartingPriceVnd = 100000,
        CurrentPriceVnd = 100000,
        MinimumIncrementVnd = 10000,
        StartAtUtc = now.AddMinutes(-1),
        EndAtUtc = now.AddHours(1),
        Status = AuctionStatus.Open,
        CreatedBy = "test-organizer",
        Version = 1,
        LastBidSequence = 0,
        CreatedAtUtc = now
    };

    private static (HubConnection Connection, Channel<BidAcceptedEvent> Events) CreateClient(
        string baseAddress,
        string identity)
    {
        var events = Channel.CreateUnbounded<BidAcceptedEvent>();
        var connection = new HubConnectionBuilder()
            .WithUrl($"{baseAddress}/hubs/auction", options =>
                options.Headers.Add("X-Demo-User", identity))
            .WithAutomaticReconnect()
            .Build();
        connection.On<BidAcceptedEvent>("BidAccepted", acceptedEvent =>
            events.Writer.TryWrite(acceptedEvent));
        return (connection, events);
    }

    private static async Task<BidAcceptedEvent> ReadEventAsync(
        Channel<BidAcceptedEvent> events)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        return await events.Reader.ReadAsync(timeout.Token);
    }

    private static async Task AssertNoEventAsync(Channel<BidAcceptedEvent> events)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.False(events.Reader.TryRead(out _));
    }

    private static BidAcceptedEvent CreateEvent(Guid auctionId, long bidSequence) => new(
        Guid.NewGuid(),
        AuctionEventTypes.BidAccepted,
        EventVersion: 1,
        DateTimeOffset.UtcNow,
        Guid.NewGuid().ToString("D"),
        auctionId,
        Guid.NewGuid(),
        "test-bidder",
        AmountVnd: 100000 + 10000 * bidSequence,
        CurrentPriceVnd: 100000 + 10000 * bidSequence,
        BidSequence: bidSequence);
}
