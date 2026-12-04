using Auction.Api.Data;
using Microsoft.EntityFrameworkCore;
using AuctionEntity = global::Auction.Api.Models.Auction;

namespace Auction.Api.Tests;

public sealed class AuctionDbContextModelTests
{
    [Fact]
    public void Model_MapsAuctionTablesAndBidSequenceConstraint()
    {
        var options = new DbContextOptionsBuilder<AuctionDbContext>()
            .UseNpgsql(
                "Host=localhost;Database=auction;Username=unused;Password=unused")
            .Options;

        using var database = new AuctionDbContext(options);
        var auction = database.Model.FindEntityType(typeof(AuctionEntity));
        var bid = database.Model.FindEntityType(typeof(global::Auction.Api.Models.Bid));
        var bidRequest = database.Model.FindEntityType(typeof(global::Auction.Api.Models.BidRequest));
        var outboxMessage = database.Model.FindEntityType(typeof(global::Auction.Api.Models.OutboxMessage));

        Assert.Equal("auctions", auction?.GetTableName());
        Assert.Equal("bids", bid?.GetTableName());
        Assert.Equal("bid_requests", bidRequest?.GetTableName());
        Assert.Equal("outbox_messages", outboxMessage?.GetTableName());
        Assert.Contains(
            bid!.GetIndexes(),
            index => index.IsUnique &&
                     index.Properties.Select(property => property.Name)
                         .SequenceEqual(["AuctionId", "BidSequence"]));
        Assert.Contains(bid.GetIndexes(), index =>
            index.IsUnique && index.Properties.Select(property => property.Name)
                .SequenceEqual(["EventId"]));
        Assert.Equal(["EventId"], outboxMessage!.FindPrimaryKey()!.Properties
            .Select(property => property.Name));
        Assert.Equal(
            ["AuctionId", "BidderId", "IdempotencyKey"],
            bidRequest!.FindPrimaryKey()!.Properties.Select(property => property.Name));
    }
}
