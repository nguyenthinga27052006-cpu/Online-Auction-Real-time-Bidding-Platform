using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auction.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "auctions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    starting_price_vnd = table.Column<long>(type: "bigint", nullable: false),
                    current_price_vnd = table.Column<long>(type: "bigint", nullable: false),
                    minimum_increment_vnd = table.Column<long>(type: "bigint", nullable: true),
                    start_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    winner_bid_id = table.Column<Guid>(type: "uuid", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    last_bid_sequence = table.Column<long>(type: "bigint", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_auctions", x => x.id);
                    table.CheckConstraint("ck_auctions_end_after_start", "end_at_utc > start_at_utc");
                    table.CheckConstraint("ck_auctions_last_bid_sequence_nonnegative", "last_bid_sequence >= 0");
                    table.CheckConstraint("ck_auctions_minimum_increment_nonnegative", "minimum_increment_vnd IS NULL OR minimum_increment_vnd >= 0");
                    table.CheckConstraint("ck_auctions_starting_price_positive", "starting_price_vnd > 0");
                    table.CheckConstraint("ck_auctions_version_positive", "version >= 1");
                });

            migrationBuilder.CreateTable(
                name: "bids",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    auction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bidder_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    amount_vnd = table.Column<long>(type: "bigint", nullable: false),
                    bid_sequence = table.Column<long>(type: "bigint", nullable: false),
                    accepted_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_bids", x => x.id);
                    table.CheckConstraint("ck_bids_amount_positive", "amount_vnd > 0");
                    table.CheckConstraint("ck_bids_sequence_positive", "bid_sequence > 0");
                    table.ForeignKey(
                        name: "FK_bids_auctions_auction_id",
                        column: x => x.auction_id,
                        principalTable: "auctions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "bid_requests",
                columns: table => new
                {
                    auction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bidder_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    request_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    http_status = table.Column<short>(type: "smallint", nullable: false),
                    response_json = table.Column<string>(type: "jsonb", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    bid_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_bid_requests", x => new { x.auction_id, x.bidder_id, x.idempotency_key });
                    table.ForeignKey(
                        name: "FK_bid_requests_auctions_auction_id",
                        column: x => x.auction_id,
                        principalTable: "auctions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_bid_requests_bids_bid_id",
                        column: x => x.bid_id,
                        principalTable: "bids",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_auctions_start_at_utc_status",
                table: "auctions",
                columns: new[] { "start_at_utc", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_auctions_status_end_at_utc",
                table: "auctions",
                columns: new[] { "status", "end_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_bid_requests_bid_id",
                table: "bid_requests",
                column: "bid_id");

            migrationBuilder.CreateIndex(
                name: "IX_bids_auction_id_bid_sequence",
                table: "bids",
                columns: new[] { "auction_id", "bid_sequence" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bid_requests");

            migrationBuilder.DropTable(
                name: "bids");

            migrationBuilder.DropTable(
                name: "auctions");
        }
    }
}
