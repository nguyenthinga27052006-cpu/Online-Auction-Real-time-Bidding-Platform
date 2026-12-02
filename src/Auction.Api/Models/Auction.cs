namespace Auction.Api.Models;

public sealed class Auction
{
    public Guid Id { get; set; }

    public string ProductName { get; set; } = string.Empty;

    public string? Description { get; set; }

    public long StartingPriceVnd { get; set; }

    public long CurrentPriceVnd { get; set; }

    public long? MinimumIncrementVnd { get; set; }

    public DateTimeOffset StartAtUtc { get; set; }

    public DateTimeOffset EndAtUtc { get; set; }

    public AuctionStatus Status { get; set; }

    public string CreatedBy { get; set; } = string.Empty;

    public Guid? WinnerBidId { get; set; }

    public long Version { get; set; } = 1;

    public long LastBidSequence { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public List<Bid> Bids { get; set; } = [];
}
