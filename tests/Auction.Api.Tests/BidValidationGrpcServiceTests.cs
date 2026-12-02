using System.Net;
using Auction.Contracts;
using Auction.Contracts.Grpc;
using BidValidation.GrpcService.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Auction.Api.Tests;

public sealed class BidValidationGrpcServiceTests
{
    [Fact]
    public async Task ValidateBid_OverGrpc_AppliesBidRulesAndTimeWindow()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options =>
            options.Listen(IPAddress.Loopback, 0, endpoint =>
                endpoint.Protocols = HttpProtocols.Http2));
        builder.Services.AddGrpc();

        await using var app = builder.Build();
        app.MapGrpcService<BidValidationGrpcService>();
        await app.StartAsync();

        var server = app.Services.GetRequiredService<IServer>();
        var address = server.Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var channel = GrpcChannel.ForAddress(
            address,
            new GrpcChannelOptions
            {
                HttpHandler = new SocketsHttpHandler { UseProxy = false }
            });
        var client = new BidValidationService.BidValidationServiceClient(channel);

        var now = DateTime.UtcNow;
        var validRequest = CreateRequest(now);
        var validReply = await client.ValidateBidAsync(validRequest);
        Assert.True(validReply.IsValid);

        validRequest.AmountVnd = 0;
        var invalidAmountReply = await client.ValidateBidAsync(validRequest);
        Assert.Equal(BidValidationReasonCodes.InvalidBidAmount, invalidAmountReply.ReasonCode);

        validRequest.AmountVnd = 109;
        var tooLowReply = await client.ValidateBidAsync(validRequest);
        Assert.False(tooLowReply.IsValid);
        Assert.Equal(BidValidationReasonCodes.BidTooLow, tooLowReply.ReasonCode);

        validRequest.AmountVnd = 101;
        validRequest.MinimumIncrementVnd = 0;
        var defaultIncrementReply = await client.ValidateBidAsync(validRequest);
        Assert.True(defaultIncrementReply.IsValid);

        validRequest.AuctionIsOpen = false;
        var closedReply = await client.ValidateBidAsync(validRequest);
        Assert.Equal(BidValidationReasonCodes.AuctionNotOpen, closedReply.ReasonCode);

        validRequest.AuctionIsOpen = true;
        validRequest.EndAtUtc = Timestamp.FromDateTime(now);
        var outsideWindowReply = await client.ValidateBidAsync(validRequest);
        Assert.Equal(BidValidationReasonCodes.BidOutsideWindow, outsideWindowReply.ReasonCode);
    }

    private static BidValidationRequest CreateRequest(DateTime now) =>
        new()
        {
            AuctionId = Guid.NewGuid().ToString("D"),
            BidderId = "test-bidder",
            AmountVnd = 110,
            CurrentPriceVnd = 100,
            MinimumIncrementVnd = 10,
            AuctionIsOpen = true,
            StartAtUtc = Timestamp.FromDateTime(now.AddMinutes(-1)),
            EndAtUtc = Timestamp.FromDateTime(now.AddMinutes(1)),
            NowUtc = Timestamp.FromDateTime(now)
        };
}
