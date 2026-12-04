using Audit.Worker.Models;
using Microsoft.EntityFrameworkCore;

namespace Audit.Worker.Data;

public sealed class AuditDbContext(DbContextOptions<AuditDbContext> options) : DbContext(options)
{
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var auditLogs = modelBuilder.Entity<AuditLog>();
        auditLogs.ToTable("audit_logs", table =>
        {
            table.HasCheckConstraint("ck_audit_logs_amount_positive", "amount_vnd > 0");
            table.HasCheckConstraint("ck_audit_logs_bid_sequence_positive", "bid_sequence > 0");
        });
        auditLogs.HasKey(log => log.EventId);
        auditLogs.Property(log => log.EventId).HasColumnName("event_id");
        auditLogs.Property(log => log.EventType)
            .HasColumnName("event_type")
            .HasMaxLength(100)
            .IsRequired();
        auditLogs.Property(log => log.AuctionId).HasColumnName("auction_id");
        auditLogs.Property(log => log.BidId).HasColumnName("bid_id");
        auditLogs.Property(log => log.BidderId)
            .HasColumnName("bidder_id")
            .HasMaxLength(100)
            .IsRequired();
        auditLogs.Property(log => log.AmountVnd).HasColumnName("amount_vnd");
        auditLogs.Property(log => log.BidSequence).HasColumnName("bid_sequence");
        auditLogs.Property(log => log.OccurredAtUtc).HasColumnName("occurred_at_utc");
        auditLogs.Property(log => log.ReceivedAtUtc).HasColumnName("received_at_utc");
        auditLogs.Property(log => log.Payload)
            .HasColumnName("payload")
            .HasColumnType("jsonb")
            .IsRequired();
        auditLogs.HasIndex(log => new { log.AuctionId, log.BidSequence });
    }
}
