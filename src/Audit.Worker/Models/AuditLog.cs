namespace Audit.Worker.Models;

public sealed class AuditLog
{
    public Guid EventId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public Guid AuctionId { get; set; }
    public Guid BidId { get; set; }
    public string BidderId { get; set; } = string.Empty;
    public long AmountVnd { get; set; }
    public long BidSequence { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public DateTimeOffset ReceivedAtUtc { get; set; }
    public string Payload { get; set; } = string.Empty;
}
