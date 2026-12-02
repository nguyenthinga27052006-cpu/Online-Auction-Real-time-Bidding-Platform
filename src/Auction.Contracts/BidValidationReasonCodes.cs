namespace Auction.Contracts;

public static class BidValidationReasonCodes
{
    public const string InvalidBidRequest = "INVALID_BID_REQUEST";
    public const string InvalidBidAmount = "INVALID_BID_AMOUNT";
    public const string InvalidAuctionRules = "INVALID_AUCTION_RULES";
    public const string InvalidAuctionWindow = "INVALID_AUCTION_WINDOW";
    public const string AuctionNotOpen = "AUCTION_NOT_OPEN";
    public const string BidOutsideWindow = "BID_OUTSIDE_WINDOW";
    public const string BidTooLow = "BID_TOO_LOW";
}
