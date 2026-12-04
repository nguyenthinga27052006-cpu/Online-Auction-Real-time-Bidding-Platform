namespace Auction.Contracts.Messaging;

public static class AuctionEventTypes
{
    public const string BidAccepted = "BidAccepted";
}

public static class AuctionEventTopology
{
    public const string ExchangeName = "auction.events";
    public const string ExchangeType = "topic";
    public const string BidAcceptedRoutingKey = "auction.bid.accepted";
    public const string RealtimeQueueName = "auction.realtime.q";
    public const string AuditQueueName = "auction.audit.q";
}
