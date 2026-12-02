namespace Auction.Api.Models;

public static class AuctionBidRules
{
    public static bool IsValidAmount(
        long amountVnd,
        long currentPriceVnd,
        long? minimumIncrementVnd)
    {
        if (amountVnd <= 0 || currentPriceVnd < 0 || amountVnd <= currentPriceVnd)
        {
            return false;
        }

        var requiredIncrement = minimumIncrementVnd.GetValueOrDefault();
        if (requiredIncrement <= 0)
        {
            requiredIncrement = 1;
        }

        return amountVnd - currentPriceVnd >= requiredIncrement;
    }
}
