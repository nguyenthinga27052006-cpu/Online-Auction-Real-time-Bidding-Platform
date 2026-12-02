namespace Auction.Api.Models;

public sealed class BidRequest
{
    public Guid AuctionId { get; set; }

    public Auction Auction { get; set; } = null!;

    public string BidderId { get; set; } = string.Empty;

    public string IdempotencyKey { get; set; } = string.Empty;

    public string RequestHash { get; set; } = string.Empty;

    public short HttpStatus { get; set; }

    public string ResponseJson { get; set; } = "{}";

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset? CompletedAtUtc { get; set; }

    public Guid? BidId { get; set; }

    public Bid? Bid { get; set; }
}
