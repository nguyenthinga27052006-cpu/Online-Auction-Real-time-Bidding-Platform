using Auction.Contracts;
using Auction.Contracts.Grpc;
using Grpc.Core;

namespace BidValidation.GrpcService.Services;

public sealed class BidValidationGrpcService : BidValidationService.BidValidationServiceBase
{
    public override Task<BidValidationReply> ValidateBid(
        BidValidationRequest request,
        ServerCallContext context)
    {
        var result = Validate(request);
        return Task.FromResult(result);
    }

    private static BidValidationReply Validate(BidValidationRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.AuctionId) ||
            string.IsNullOrWhiteSpace(request.BidderId) ||
            request.StartAtUtc is null ||
            request.EndAtUtc is null ||
            request.NowUtc is null)
        {
            return Invalid(
                BidValidationReasonCodes.InvalidBidRequest,
                "The bid validation request is incomplete.");
        }

        if (request.AmountVnd <= 0)
        {
            return Invalid(
                BidValidationReasonCodes.InvalidBidAmount,
                "AmountVnd must be a positive integer.");
        }

        if (request.CurrentPriceVnd < 0 || request.MinimumIncrementVnd < 0)
        {
            return Invalid(
                BidValidationReasonCodes.InvalidAuctionRules,
                "The auction price rules are invalid.");
        }

        var startAtUtc = request.StartAtUtc.ToDateTime();
        var endAtUtc = request.EndAtUtc.ToDateTime();
        var nowUtc = request.NowUtc.ToDateTime();
        if (endAtUtc <= startAtUtc)
        {
            return Invalid(
                BidValidationReasonCodes.InvalidAuctionWindow,
                "EndAtUtc must be later than StartAtUtc.");
        }

        if (!request.AuctionIsOpen)
        {
            return Invalid(
                BidValidationReasonCodes.AuctionNotOpen,
                "The auction is not open for bidding.");
        }

        if (nowUtc < startAtUtc || nowUtc >= endAtUtc)
        {
            return Invalid(
                BidValidationReasonCodes.BidOutsideWindow,
                "The auction is outside its bidding window.");
        }

        var minimumIncrement = request.MinimumIncrementVnd <= 0
            ? 1
            : request.MinimumIncrementVnd;
        if (request.AmountVnd <= request.CurrentPriceVnd ||
            request.AmountVnd - request.CurrentPriceVnd < minimumIncrement)
        {
            return Invalid(
                BidValidationReasonCodes.BidTooLow,
                "The bid does not meet the minimum increase.");
        }

        return new BidValidationReply
        {
            IsValid = true,
            Message = "The bid passed preliminary validation."
        };
    }

    private static BidValidationReply Invalid(string reasonCode, string message) =>
        new()
        {
            IsValid = false,
            ReasonCode = reasonCode,
            Message = message
        };
}
