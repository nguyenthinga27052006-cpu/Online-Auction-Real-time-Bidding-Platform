namespace Auction.Api.Models;

public sealed record CreateAuctionRequest(
    string? ProductName,
    string? Description,
    long? StartingPriceVnd,
    long? MinimumIncrementVnd,
    DateTimeOffset? StartAtUtc,
    DateTimeOffset? EndAtUtc);

public sealed record PlaceBidRequest(long? AmountVnd);

public sealed record AuctionResponse(
    Guid Id,
    string ProductName,
    string? Description,
    long StartingPriceVnd,
    long CurrentPriceVnd,
    long? MinimumIncrementVnd,
    DateTimeOffset StartAtUtc,
    DateTimeOffset EndAtUtc,
    string Status,
    long Version,
    long LastBidSequence,
    DateTimeOffset CreatedAtUtc);

public sealed record BidResponse(
    Guid Id,
    Guid AuctionId,
    string BidderId,
    long AmountVnd,
    long BidSequence,
    DateTimeOffset AcceptedAtUtc);

public sealed record ApiError(string Code, string Message);
