using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Auction.Api.Data;
using Auction.Api.Models;
using Auction.Api.Security;
using Auction.Contracts;
using Auction.Contracts.Events;
using Auction.Contracts.Grpc;
using Auction.Contracts.Messaging;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using AuctionEntity = Auction.Api.Models.Auction;
using Timestamp = Google.Protobuf.WellKnownTypes.Timestamp;

namespace Auction.Api.Endpoints;

public static class AuctionEndpoints
{
    private const int MaximumPageSize = 100;
    private const int MaximumIdempotencyKeyLength = 128;
    private static readonly TimeSpan BidValidationTimeout = TimeSpan.FromSeconds(2);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void MapAuctionEndpoints(this WebApplication app)
    {
        app.MapPost("/auctions", CreateAuctionAsync);
        app.MapGet("/auctions", GetAuctionsAsync);
        app.MapGet("/auctions/{id:guid}", GetAuctionAsync);
        app.MapPost("/auctions/{id:guid}/bids", PlaceBidAsync);
        app.MapGet("/auctions/{id:guid}/bids", GetBidsAsync);
    }

    private static async Task<IResult> CreateAuctionAsync(
        CreateAuctionRequest request,
        HttpContext context,
        AuctionDbContext database,
        DemoIdentityResolver identities,
        CancellationToken cancellationToken)
    {
        var identity = identities.Resolve(context.Request);
        if (identity is null)
        {
            return Error(StatusCodes.Status401Unauthorized, "DEMO_IDENTITY_REQUIRED",
                "Provide a configured demo identity using the X-Demo-User header.");
        }

        if (!string.Equals(identity.Role, "Organizer", StringComparison.Ordinal))
        {
            return Error(StatusCodes.Status403Forbidden, "ORGANIZER_REQUIRED",
                "Only an Organizer can create an auction.");
        }

        var productName = request.ProductName?.Trim();
        if (string.IsNullOrWhiteSpace(productName) || productName.Length > 200)
        {
            return Error(StatusCodes.Status422UnprocessableEntity, "INVALID_PRODUCT_NAME",
                "ProductName is required and must be at most 200 characters.");
        }

        if (request.Description?.Length > 2000)
        {
            return Error(StatusCodes.Status422UnprocessableEntity, "DESCRIPTION_TOO_LONG",
                "Description must be at most 2000 characters.");
        }

        if (request.StartingPriceVnd is null or <= 0)
        {
            return Error(StatusCodes.Status422UnprocessableEntity, "INVALID_STARTING_PRICE",
                "StartingPriceVnd must be a positive integer.");
        }

        if (request.MinimumIncrementVnd is < 0)
        {
            return Error(StatusCodes.Status422UnprocessableEntity, "INVALID_MINIMUM_INCREMENT",
                "MinimumIncrementVnd cannot be negative.");
        }

        if (request.StartAtUtc is null || request.EndAtUtc is null ||
            request.EndAtUtc <= request.StartAtUtc)
        {
            return Error(StatusCodes.Status422UnprocessableEntity, "INVALID_AUCTION_WINDOW",
                "EndAtUtc must be later than StartAtUtc.");
        }

        var now = DateTimeOffset.UtcNow;
        if (request.EndAtUtc <= now)
        {
            return Error(StatusCodes.Status422UnprocessableEntity, "AUCTION_ALREADY_ENDED",
                "EndAtUtc must be in the future.");
        }

        var auction = new AuctionEntity
        {
            Id = Guid.NewGuid(),
            ProductName = productName,
            Description = string.IsNullOrWhiteSpace(request.Description)
                ? null
                : request.Description.Trim(),
            StartingPriceVnd = request.StartingPriceVnd.Value,
            CurrentPriceVnd = request.StartingPriceVnd.Value,
            MinimumIncrementVnd = request.MinimumIncrementVnd,
            StartAtUtc = request.StartAtUtc.Value.ToUniversalTime(),
            EndAtUtc = request.EndAtUtc.Value.ToUniversalTime(),
            Status = request.StartAtUtc <= now ? AuctionStatus.Open : AuctionStatus.Scheduled,
            CreatedBy = identity.Id,
            Version = 1,
            LastBidSequence = 0,
            CreatedAtUtc = now
        };

        database.Auctions.Add(auction);
        await database.SaveChangesAsync(cancellationToken);

        return Results.Created($"/auctions/{auction.Id}", ToResponse(auction));
    }

    private static async Task<IResult> GetAuctionsAsync(
        AuctionDbContext database,
        int page = 1,
        int pageSize = 20,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidPagination(page, pageSize))
        {
            return Error(StatusCodes.Status400BadRequest, "INVALID_PAGINATION",
                $"Page must be positive, PageSize must be between 1 and {MaximumPageSize}, and the offset must fit in a 32-bit integer.");
        }

        var query = database.Auctions.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<AuctionStatus>(status, ignoreCase: true, out var parsedStatus) ||
                !Enum.IsDefined(parsedStatus))
            {
                return Error(StatusCodes.Status400BadRequest, "INVALID_AUCTION_STATUS",
                    "Status must be Scheduled, Open, or Closed.");
            }

            query = query.Where(auction => auction.Status == parsedStatus);
        }

        var items = await query
            .OrderByDescending(auction => auction.CreatedAtUtc)
            .ThenBy(auction => auction.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(auction => new AuctionResponse(
                auction.Id,
                auction.ProductName,
                auction.Description,
                auction.StartingPriceVnd,
                auction.CurrentPriceVnd,
                auction.MinimumIncrementVnd,
                auction.StartAtUtc,
                auction.EndAtUtc,
                auction.Status.ToString(),
                auction.Version,
                auction.LastBidSequence,
                auction.CreatedAtUtc))
            .ToListAsync(cancellationToken);

        return Results.Ok(items);
    }

    private static async Task<IResult> GetAuctionAsync(
        Guid id,
        AuctionDbContext database,
        CancellationToken cancellationToken)
    {
        var auction = await database.Auctions
            .AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => new AuctionResponse(
                item.Id,
                item.ProductName,
                item.Description,
                item.StartingPriceVnd,
                item.CurrentPriceVnd,
                item.MinimumIncrementVnd,
                item.StartAtUtc,
                item.EndAtUtc,
                item.Status.ToString(),
                item.Version,
                item.LastBidSequence,
                item.CreatedAtUtc))
            .SingleOrDefaultAsync(cancellationToken);

        return auction is null
            ? Error(StatusCodes.Status404NotFound, "AUCTION_NOT_FOUND", "Auction was not found.")
            : Results.Ok(auction);
    }

    private static async Task<IResult> GetBidsAsync(
        Guid id,
        AuctionDbContext database,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidPagination(page, pageSize))
        {
            return Error(StatusCodes.Status400BadRequest, "INVALID_PAGINATION",
                $"Page must be positive, PageSize must be between 1 and {MaximumPageSize}, and the offset must fit in a 32-bit integer.");
        }

        if (!await database.Auctions.AnyAsync(auction => auction.Id == id, cancellationToken))
        {
            return Error(StatusCodes.Status404NotFound, "AUCTION_NOT_FOUND", "Auction was not found.");
        }

        var bids = await database.Bids
            .AsNoTracking()
            .Where(bid => bid.AuctionId == id)
            .OrderBy(bid => bid.BidSequence)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(bid => new BidResponse(
                bid.Id,
                bid.AuctionId,
                bid.BidderId,
                bid.AmountVnd,
                bid.BidSequence,
                bid.AcceptedAtUtc))
            .ToListAsync(cancellationToken);

        return Results.Ok(bids);
    }

    private static async Task<IResult> PlaceBidAsync(
        Guid id,
        PlaceBidRequest request,
        HttpContext context,
        AuctionDbContext database,
        DemoIdentityResolver identities,
        BidValidationService.BidValidationServiceClient bidValidator,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var identity = identities.Resolve(context.Request);
        if (identity is null)
        {
            return Error(StatusCodes.Status401Unauthorized, "DEMO_IDENTITY_REQUIRED",
                "Provide a configured demo identity using the X-Demo-User header.");
        }

        if (!string.Equals(identity.Role, "Bidder", StringComparison.Ordinal))
        {
            return Error(StatusCodes.Status403Forbidden, "BIDDER_REQUIRED",
                "Only a Bidder can place a bid.");
        }

        if (request.AmountVnd is null or <= 0)
        {
            return Error(StatusCodes.Status422UnprocessableEntity, "INVALID_BID_AMOUNT",
                "AmountVnd must be a positive integer.");
        }

        if (!context.Request.Headers.TryGetValue("Idempotency-Key", out var keyValues) ||
            keyValues.Count != 1)
        {
            return Error(StatusCodes.Status400BadRequest, "IDEMPOTENCY_KEY_REQUIRED",
                "Provide exactly one Idempotency-Key header.");
        }

        var idempotencyKey = keyValues[0]?.Trim();
        if (string.IsNullOrWhiteSpace(idempotencyKey) ||
            idempotencyKey.Length > MaximumIdempotencyKeyLength)
        {
            return Error(StatusCodes.Status400BadRequest, "INVALID_IDEMPOTENCY_KEY",
                $"Idempotency-Key must contain 1 to {MaximumIdempotencyKeyLength} characters.");
        }

        var amountVnd = request.AmountVnd.Value;
        var requestHash = ComputeRequestHash(amountVnd);
        var previousRequest = await database.BidRequests
            .AsNoTracking()
            .SingleOrDefaultAsync(item =>
                item.AuctionId == id &&
                item.BidderId == identity.Id &&
                item.IdempotencyKey == idempotencyKey,
                cancellationToken);
        if (previousRequest is not null)
        {
            return ReplayBidRequest(previousRequest, requestHash);
        }

        var auctionSnapshot = await database.Auctions
            .AsNoTracking()
            .SingleOrDefaultAsync(auction => auction.Id == id, cancellationToken);
        if (auctionSnapshot is null)
        {
            return Error(StatusCodes.Status404NotFound, "AUCTION_NOT_FOUND", "Auction was not found.");
        }

        var minimumIncrement = auctionSnapshot.MinimumIncrementVnd.GetValueOrDefault();
        if (minimumIncrement <= 0)
        {
            minimumIncrement = 1;
        }

        BidValidationReply validationReply;
        var logger = loggerFactory.CreateLogger("Auction.Api.Endpoints.AuctionEndpoints");
        try
        {
            validationReply = await bidValidator.ValidateBidAsync(
                new BidValidationRequest
                {
                    AuctionId = id.ToString("D"),
                    BidderId = identity.Id,
                    AmountVnd = amountVnd,
                    CurrentPriceVnd = auctionSnapshot.CurrentPriceVnd,
                    MinimumIncrementVnd = minimumIncrement,
                    AuctionIsOpen = auctionSnapshot.Status == AuctionStatus.Open,
                    StartAtUtc = Timestamp.FromDateTime(auctionSnapshot.StartAtUtc.UtcDateTime),
                    EndAtUtc = Timestamp.FromDateTime(auctionSnapshot.EndAtUtc.UtcDateTime),
                    NowUtc = Timestamp.FromDateTime(DateTime.UtcNow)
                },
                deadline: DateTime.UtcNow.Add(BidValidationTimeout),
                cancellationToken: cancellationToken);
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.DeadlineExceeded)
        {
            logger.LogWarning(exception, "Bid validation timed out for auction {AuctionId}.", id);
            return Error(
                StatusCodes.Status504GatewayTimeout,
                "BID_VALIDATION_TIMEOUT",
                "The bid validation service did not respond before the deadline.");
        }
        catch (RpcException exception)
        {
            logger.LogError(exception, "Bid validation is unavailable for auction {AuctionId}.", id);
            return Error(
                StatusCodes.Status503ServiceUnavailable,
                "BID_VALIDATION_UNAVAILABLE",
                "The bid validation service is unavailable. Retry with the same Idempotency-Key.");
        }

        await using var transaction = await database.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var reservationCreated = await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO bid_requests
                (auction_id, bidder_id, idempotency_key, request_hash, http_status,
                 response_json, created_at_utc, completed_at_utc, bid_id)
            VALUES
                ({id}, {identity.Id}, {idempotencyKey}, {requestHash}, 0,
                 jsonb_build_object(), {now}, NULL, NULL)
            ON CONFLICT (auction_id, bidder_id, idempotency_key) DO NOTHING
            """,
            cancellationToken);

        if (reservationCreated == 0)
        {
            var previous = await database.BidRequests
                .AsNoTracking()
                .SingleAsync(item =>
                    item.AuctionId == id &&
                    item.BidderId == identity.Id &&
                    item.IdempotencyKey == idempotencyKey,
                    cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return ReplayBidRequest(previous, requestHash);
        }

        var auction = await database.Auctions
            .FromSqlInterpolated($"SELECT * FROM auctions WHERE id = {id} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

        if (auction is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Error(StatusCodes.Status404NotFound, "AUCTION_NOT_FOUND", "Auction was not found.");
        }

        var decisionAtUtc = await ReadDatabaseClockAsync(database, cancellationToken);
        if (auction.Version != auctionSnapshot.Version)
        {
            return await CompleteDomainOutcomeAsync(
                database,
                transaction,
                id,
                identity.Id,
                idempotencyKey,
                StatusCodes.Status409Conflict,
                new ApiError(
                    "AUCTION_CHANGED",
                    "The auction changed after preliminary validation. Submit a new bid request."),
                decisionAtUtc,
                cancellationToken);
        }

        if (auction.Status == AuctionStatus.Closed)
        {
            return await CompleteDomainOutcomeAsync(
                database,
                transaction,
                id,
                identity.Id,
                idempotencyKey,
                StatusCodes.Status409Conflict,
                new ApiError("AUCTION_NOT_OPEN", "The auction is closed."),
                decisionAtUtc,
                cancellationToken);
        }

        if (decisionAtUtc < auction.StartAtUtc || decisionAtUtc >= auction.EndAtUtc)
        {
            return await CompleteDomainOutcomeAsync(
                database,
                transaction,
                id,
                identity.Id,
                idempotencyKey,
                StatusCodes.Status422UnprocessableEntity,
                new ApiError("BID_OUTSIDE_WINDOW", "The auction is outside its bidding window."),
                decisionAtUtc,
                cancellationToken);
        }

        if (auction.Status != AuctionStatus.Open)
        {
            return await CompleteDomainOutcomeAsync(
                database,
                transaction,
                id,
                identity.Id,
                idempotencyKey,
                StatusCodes.Status409Conflict,
                new ApiError("AUCTION_NOT_OPEN", "The auction is not open for bidding."),
                decisionAtUtc,
                cancellationToken);
        }

        if (!AuctionBidRules.IsValidAmount(
                amountVnd,
                auction.CurrentPriceVnd,
                auction.MinimumIncrementVnd))
        {
            return await CompleteDomainOutcomeAsync(
                database,
                transaction,
                id,
                identity.Id,
                idempotencyKey,
                StatusCodes.Status422UnprocessableEntity,
                new ApiError("BID_TOO_LOW", "The bid does not meet the minimum increase."),
                decisionAtUtc,
                cancellationToken);
        }

        if (!validationReply.IsValid)
        {
            var validationError = ToValidationError(validationReply);
            var statusCode = validationReply.ReasonCode == BidValidationReasonCodes.AuctionNotOpen
                ? StatusCodes.Status409Conflict
                : StatusCodes.Status422UnprocessableEntity;
            return await CompleteDomainOutcomeAsync(
                database,
                transaction,
                id,
                identity.Id,
                idempotencyKey,
                statusCode,
                validationError,
                decisionAtUtc,
                cancellationToken);
        }

        auction.CurrentPriceVnd = amountVnd;
        auction.Version = checked(auction.Version + 1);
        auction.LastBidSequence = checked(auction.LastBidSequence + 1);

        var bid = new Bid
        {
            Id = Guid.NewGuid(),
            EventId = Guid.NewGuid(),
            AuctionId = auction.Id,
            Auction = auction,
            BidderId = identity.Id,
            AmountVnd = amountVnd,
            BidSequence = auction.LastBidSequence,
            AcceptedAtUtc = decisionAtUtc
        };
        database.Bids.Add(bid);

        var acceptedEvent = new BidAcceptedEvent(
            bid.EventId,
            AuctionEventTypes.BidAccepted,
            EventVersion: 1,
            decisionAtUtc,
            context.TraceIdentifier,
            auction.Id,
            bid.Id,
            bid.BidderId,
            bid.AmountVnd,
            auction.CurrentPriceVnd,
            bid.BidSequence);
        var eventJson = JsonSerializer.Serialize(acceptedEvent, JsonOptions);
        database.OutboxMessages.Add(new OutboxMessage
        {
            EventId = bid.EventId,
            AggregateId = auction.Id,
            EventType = AuctionEventTypes.BidAccepted,
            EventVersion = acceptedEvent.EventVersion,
            RoutingKey = AuctionEventTopology.BidAcceptedRoutingKey,
            Payload = eventJson,
            OccurredAtUtc = decisionAtUtc,
            NextAttemptAtUtc = decisionAtUtc,
            RetryCount = 0
        });

        var responseJson = JsonSerializer.Serialize(
            new BidResponse(
                bid.Id,
                bid.AuctionId,
                bid.BidderId,
                bid.AmountVnd,
                bid.BidSequence,
                bid.AcceptedAtUtc),
            JsonOptions);
        await CompleteBidRequestAsync(
            database,
            id,
            identity.Id,
            idempotencyKey,
            StatusCodes.Status201Created,
            responseJson,
            decisionAtUtc,
            bid.Id,
            cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Content(
            responseJson,
            "application/json",
            Encoding.UTF8,
            StatusCodes.Status201Created);
    }

    private static async Task<IResult> CompleteDomainOutcomeAsync(
        AuctionDbContext database,
        IDbContextTransaction transaction,
        Guid auctionId,
        string bidderId,
        string idempotencyKey,
        int statusCode,
        ApiError error,
        DateTimeOffset completedAtUtc,
        CancellationToken cancellationToken)
    {
        var responseJson = JsonSerializer.Serialize(error, JsonOptions);
        await CompleteBidRequestAsync(
            database,
            auctionId,
            bidderId,
            idempotencyKey,
            statusCode,
            responseJson,
            completedAtUtc,
            null,
            cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Content(responseJson, "application/json", Encoding.UTF8, statusCode);
    }

    private static async Task CompleteBidRequestAsync(
        AuctionDbContext database,
        Guid auctionId,
        string bidderId,
        string idempotencyKey,
        int statusCode,
        string responseJson,
        DateTimeOffset completedAtUtc,
        Guid? bidId,
        CancellationToken cancellationToken)
    {
        var bidRequest = await database.BidRequests.SingleAsync(item =>
            item.AuctionId == auctionId &&
            item.BidderId == bidderId &&
            item.IdempotencyKey == idempotencyKey,
            cancellationToken);

        bidRequest.HttpStatus = checked((short)statusCode);
        bidRequest.ResponseJson = responseJson;
        bidRequest.CompletedAtUtc = completedAtUtc;
        bidRequest.BidId = bidId;
    }

    private static IResult ReplayBidRequest(BidRequest previous, string requestHash)
    {
        if (!string.Equals(previous.RequestHash, requestHash, StringComparison.Ordinal))
        {
            return Error(StatusCodes.Status409Conflict, "IDEMPOTENCY_KEY_REUSED",
                "This Idempotency-Key was already used with a different request.");
        }

        if (previous.HttpStatus is < 200 or > 599 ||
            string.IsNullOrWhiteSpace(previous.ResponseJson))
        {
            return Error(StatusCodes.Status500InternalServerError,
                "IDEMPOTENCY_OUTCOME_MISSING",
                "The stored idempotency outcome is incomplete.");
        }

        return Results.Content(
            previous.ResponseJson,
            "application/json",
            Encoding.UTF8,
            previous.HttpStatus);
    }

    private static ApiError ToValidationError(BidValidationReply validationReply)
    {
        var knownReason = validationReply.ReasonCode switch
        {
            BidValidationReasonCodes.InvalidBidRequest => BidValidationReasonCodes.InvalidBidRequest,
            BidValidationReasonCodes.InvalidBidAmount => BidValidationReasonCodes.InvalidBidAmount,
            BidValidationReasonCodes.InvalidAuctionRules => BidValidationReasonCodes.InvalidAuctionRules,
            BidValidationReasonCodes.InvalidAuctionWindow => BidValidationReasonCodes.InvalidAuctionWindow,
            BidValidationReasonCodes.AuctionNotOpen => BidValidationReasonCodes.AuctionNotOpen,
            BidValidationReasonCodes.BidOutsideWindow => BidValidationReasonCodes.BidOutsideWindow,
            BidValidationReasonCodes.BidTooLow => BidValidationReasonCodes.BidTooLow,
            _ => "BID_VALIDATION_REJECTED"
        };
        var message = string.IsNullOrWhiteSpace(validationReply.Message)
            ? "The bid validation service rejected the request."
            : validationReply.Message;

        return new ApiError(knownReason, message);
    }

    private static async Task<DateTimeOffset> ReadDatabaseClockAsync(
        AuctionDbContext database,
        CancellationToken cancellationToken)
    {
        await using var command = database.Database.GetDbConnection().CreateCommand();
        command.Transaction = database.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = "SELECT clock_timestamp()";
        var value = await command.ExecuteScalarAsync(cancellationToken);
        if (value is not DateTime timestamp)
        {
            throw new InvalidOperationException("PostgreSQL did not return a timestamp.");
        }

        return new DateTimeOffset(DateTime.SpecifyKind(timestamp, DateTimeKind.Utc));
    }

    private static string ComputeRequestHash(long amountVnd)
    {
        var canonicalRequest = amountVnd.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)));
    }

    private static bool IsValidPagination(int page, int pageSize) =>
        page >= 1 &&
        pageSize >= 1 &&
        pageSize <= MaximumPageSize &&
        (long)(page - 1) * pageSize <= int.MaxValue;

    private static AuctionResponse ToResponse(AuctionEntity auction) =>
        new(
            auction.Id,
            auction.ProductName,
            auction.Description,
            auction.StartingPriceVnd,
            auction.CurrentPriceVnd,
            auction.MinimumIncrementVnd,
            auction.StartAtUtc,
            auction.EndAtUtc,
            auction.Status.ToString(),
            auction.Version,
            auction.LastBidSequence,
            auction.CreatedAtUtc);

    private static IResult Error(int statusCode, string code, string message) =>
        Results.Json(new ApiError(code, message), statusCode: statusCode);
}
