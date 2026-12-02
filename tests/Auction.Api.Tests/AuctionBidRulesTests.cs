using Auction.Api.Models;

namespace Auction.Api.Tests;

public sealed class AuctionBidRulesTests
{
    public static TheoryData<long, long, long?, bool> AmountCases =>
        new()
        {
            { 110, 100, 10, true },
            { 109, 100, 10, false },
            { 100, 100, 10, false },
            { 101, 100, 0, true },
            { 101, 100, null, true },
            { 0, 100, 1, false }
        };

    [Theory]
    [MemberData(nameof(AmountCases))]
    public void IsValidAmount_AppliesMinimumIncrement(
        long amountVnd,
        long currentPriceVnd,
        long? minimumIncrementVnd,
        bool expected)
    {
        var result = AuctionBidRules.IsValidAmount(
            amountVnd,
            currentPriceVnd,
            minimumIncrementVnd);

        Assert.Equal(expected, result);
    }
}
