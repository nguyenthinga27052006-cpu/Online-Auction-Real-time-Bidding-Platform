using Auction.Api.Data;
using Auction.Api.Security;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Auction.Api.Hubs;

public sealed class AuctionHub(
    AuctionDbContext database,
    DemoIdentityResolver identities,
    ILogger<AuctionHub> logger) : Hub
{
    public async Task WatchAuction(Guid auctionId)
    {
        var identity = ResolveBidder();
        EnsureAuctionId(auctionId);

        var auctionExists = await database.Auctions
            .AsNoTracking()
            .AnyAsync(auction => auction.Id == auctionId, Context.ConnectionAborted);
        if (!auctionExists)
        {
            throw new HubException("AUCTION_NOT_FOUND");
        }

        var groupName = GetGroupName(auctionId);
        await Groups.AddToGroupAsync(Context.ConnectionId, groupName, Context.ConnectionAborted);
        logger.LogInformation(
            "Bidder {BidderId} joined realtime group for auction {AuctionId} on connection {ConnectionId}.",
            identity.Id,
            auctionId,
            Context.ConnectionId);
    }

    public async Task StopWatchingAuction(Guid auctionId)
    {
        var identity = ResolveBidder();
        EnsureAuctionId(auctionId);

        await Groups.RemoveFromGroupAsync(
            Context.ConnectionId,
            GetGroupName(auctionId),
            Context.ConnectionAborted);
        logger.LogInformation(
            "Bidder {BidderId} left realtime group for auction {AuctionId} on connection {ConnectionId}.",
            identity.Id,
            auctionId,
            Context.ConnectionId);
    }

    internal static string GetGroupName(Guid auctionId) => $"auction:{auctionId:D}";

    private DemoIdentity ResolveBidder()
    {
        var request = Context.GetHttpContext()?.Request;
        var identity = request is null ? null : identities.Resolve(request);
        if (identity is null)
        {
            throw new HubException("DEMO_IDENTITY_REQUIRED");
        }

        if (!string.Equals(identity.Role, "Bidder", StringComparison.Ordinal))
        {
            throw new HubException("BIDDER_REQUIRED");
        }

        return identity;
    }

    private static void EnsureAuctionId(Guid auctionId)
    {
        if (auctionId == Guid.Empty)
        {
            throw new HubException("INVALID_AUCTION_ID");
        }
    }
}
