using Auction.Api.Models;
using Microsoft.EntityFrameworkCore;
using AuctionEntity = Auction.Api.Models.Auction;

namespace Auction.Api.Data;

public sealed class AuctionDbContext(DbContextOptions<AuctionDbContext> options)
    : DbContext(options)
{
    public DbSet<AuctionEntity> Auctions => Set<AuctionEntity>();

    public DbSet<Bid> Bids => Set<Bid>();

    public DbSet<BidRequest> BidRequests => Set<BidRequest>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var auctions = modelBuilder.Entity<AuctionEntity>();
        auctions.ToTable("auctions", table =>
        {
            table.HasCheckConstraint(
                "ck_auctions_starting_price_positive",
                "starting_price_vnd > 0");
            table.HasCheckConstraint(
                "ck_auctions_end_after_start",
                "end_at_utc > start_at_utc");
            table.HasCheckConstraint("ck_auctions_version_positive", "version >= 1");
            table.HasCheckConstraint(
                "ck_auctions_last_bid_sequence_nonnegative",
                "last_bid_sequence >= 0");
            table.HasCheckConstraint(
                "ck_auctions_minimum_increment_nonnegative",
                "minimum_increment_vnd IS NULL OR minimum_increment_vnd >= 0");
        });
        auctions.HasKey(auction => auction.Id);
        auctions.Property(auction => auction.Id).HasColumnName("id");
        auctions.Property(auction => auction.ProductName)
            .HasColumnName("product_name")
            .HasMaxLength(200)
            .IsRequired();
        auctions.Property(auction => auction.Description)
            .HasColumnName("description")
            .HasMaxLength(2000);
        auctions.Property(auction => auction.StartingPriceVnd)
            .HasColumnName("starting_price_vnd");
        auctions.Property(auction => auction.CurrentPriceVnd)
            .HasColumnName("current_price_vnd");
        auctions.Property(auction => auction.MinimumIncrementVnd)
            .HasColumnName("minimum_increment_vnd");
        auctions.Property(auction => auction.StartAtUtc).HasColumnName("start_at_utc");
        auctions.Property(auction => auction.EndAtUtc).HasColumnName("end_at_utc");
        auctions.Property(auction => auction.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(20);
        auctions.Property(auction => auction.CreatedBy)
            .HasColumnName("created_by")
            .HasMaxLength(100)
            .IsRequired();
        auctions.Property(auction => auction.WinnerBidId).HasColumnName("winner_bid_id");
        auctions.Property(auction => auction.Version).HasColumnName("version");
        auctions.Property(auction => auction.LastBidSequence)
            .HasColumnName("last_bid_sequence");
        auctions.Property(auction => auction.CreatedAtUtc)
            .HasColumnName("created_at_utc");
        auctions.HasIndex(auction => new { auction.Status, auction.EndAtUtc });
        auctions.HasIndex(auction => new { auction.StartAtUtc, auction.Status });

        var bids = modelBuilder.Entity<Bid>();
        bids.ToTable("bids", table =>
        {
            table.HasCheckConstraint("ck_bids_amount_positive", "amount_vnd > 0");
            table.HasCheckConstraint("ck_bids_sequence_positive", "bid_sequence > 0");
        });
        bids.HasKey(bid => bid.Id);
        bids.Property(bid => bid.Id).HasColumnName("id");
        bids.Property(bid => bid.EventId).HasColumnName("event_id");
        bids.Property(bid => bid.AuctionId).HasColumnName("auction_id");
        bids.Property(bid => bid.BidderId)
            .HasColumnName("bidder_id")
            .HasMaxLength(100)
            .IsRequired();
        bids.Property(bid => bid.AmountVnd).HasColumnName("amount_vnd");
        bids.Property(bid => bid.BidSequence).HasColumnName("bid_sequence");
        bids.Property(bid => bid.AcceptedAtUtc).HasColumnName("accepted_at_utc");
        bids.HasIndex(bid => new { bid.AuctionId, bid.BidSequence }).IsUnique();
        bids.HasIndex(bid => bid.EventId).IsUnique();
        bids.HasOne(bid => bid.Auction)
            .WithMany(auction => auction.Bids)
            .HasForeignKey(bid => bid.AuctionId)
            .OnDelete(DeleteBehavior.Cascade);

        var bidRequests = modelBuilder.Entity<BidRequest>();
        bidRequests.ToTable("bid_requests");
        bidRequests.HasKey(request => new
        {
            request.AuctionId,
            request.BidderId,
            request.IdempotencyKey
        });
        bidRequests.Property(request => request.AuctionId).HasColumnName("auction_id");
        bidRequests.Property(request => request.BidderId)
            .HasColumnName("bidder_id")
            .HasMaxLength(100);
        bidRequests.Property(request => request.IdempotencyKey)
            .HasColumnName("idempotency_key")
            .HasMaxLength(128);
        bidRequests.Property(request => request.RequestHash)
            .HasColumnName("request_hash")
            .HasMaxLength(64)
            .IsFixedLength();
        bidRequests.Property(request => request.HttpStatus).HasColumnName("http_status");
        bidRequests.Property(request => request.ResponseJson)
            .HasColumnName("response_json")
            .HasColumnType("jsonb");
        bidRequests.Property(request => request.CreatedAtUtc).HasColumnName("created_at_utc");
        bidRequests.Property(request => request.CompletedAtUtc)
            .HasColumnName("completed_at_utc");
        bidRequests.Property(request => request.BidId).HasColumnName("bid_id");
        bidRequests.HasOne(request => request.Auction)
            .WithMany()
            .HasForeignKey(request => request.AuctionId)
            .OnDelete(DeleteBehavior.Cascade);
        bidRequests.HasOne(request => request.Bid)
            .WithMany()
            .HasForeignKey(request => request.BidId)
            .OnDelete(DeleteBehavior.SetNull);

        var outboxMessages = modelBuilder.Entity<OutboxMessage>();
        outboxMessages.ToTable("outbox_messages", table =>
        {
            table.HasCheckConstraint("ck_outbox_event_version_positive", "event_version >= 1");
            table.HasCheckConstraint("ck_outbox_retry_count_nonnegative", "retry_count >= 0");
        });
        outboxMessages.HasKey(message => message.EventId);
        outboxMessages.Property(message => message.EventId).HasColumnName("event_id");
        outboxMessages.Property(message => message.AggregateId).HasColumnName("aggregate_id");
        outboxMessages.Property(message => message.EventType)
            .HasColumnName("event_type")
            .HasMaxLength(100)
            .IsRequired();
        outboxMessages.Property(message => message.EventVersion).HasColumnName("event_version");
        outboxMessages.Property(message => message.RoutingKey)
            .HasColumnName("routing_key")
            .HasMaxLength(200)
            .IsRequired();
        outboxMessages.Property(message => message.Payload)
            .HasColumnName("payload")
            .HasColumnType("jsonb")
            .IsRequired();
        outboxMessages.Property(message => message.OccurredAtUtc).HasColumnName("occurred_at_utc");
        outboxMessages.Property(message => message.PublishedAtUtc).HasColumnName("published_at_utc");
        outboxMessages.Property(message => message.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc");
        outboxMessages.Property(message => message.RetryCount).HasColumnName("retry_count");
        outboxMessages.Property(message => message.LastError)
            .HasColumnName("last_error")
            .HasMaxLength(2000);
        outboxMessages.HasIndex(message => new { message.PublishedAtUtc, message.NextAttemptAtUtc });
    }
}
