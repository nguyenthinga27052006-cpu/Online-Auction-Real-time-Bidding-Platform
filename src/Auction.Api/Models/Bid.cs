namespace Auction.Api.Models;

public sealed class Bid
{
    public Guid Id { get; set; }

    public Guid EventId { get; set; }

    public Guid AuctionId { get; set; }

    public Auction Auction { get; set; } = null!;

    public string BidderId { get; set; } = string.Empty;

    public long AmountVnd { get; set; }

    public long BidSequence { get; set; }

    public DateTimeOffset AcceptedAtUtc { get; set; }
}
