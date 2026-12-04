namespace Auction.Contracts.Events;

public sealed record BidAcceptedEvent(
    Guid EventId,
    string EventType,
    int EventVersion,
    DateTimeOffset OccurredAtUtc,
    string CorrelationId,
    Guid AuctionId,
    Guid BidId,
    string BidderId,
    long AmountVnd,
    long CurrentPriceVnd,
    long BidSequence);
