using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Audit.Worker.Data.Migrations
{
    /// <inheritdoc />
    public partial class CreateAuditLogs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "audit_logs",
                columns: table => new
                {
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    auction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bid_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bidder_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    amount_vnd = table.Column<long>(type: "bigint", nullable: false),
                    bid_sequence = table.Column<long>(type: "bigint", nullable: false),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_logs", x => x.event_id);
                    table.CheckConstraint("ck_audit_logs_amount_positive", "amount_vnd > 0");
                    table.CheckConstraint("ck_audit_logs_bid_sequence_positive", "bid_sequence > 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_audit_logs_auction_id_bid_sequence",
                table: "audit_logs",
                columns: new[] { "auction_id", "bid_sequence" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "audit_logs");
        }
    }
}
