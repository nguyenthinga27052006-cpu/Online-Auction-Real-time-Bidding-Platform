using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Auction.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboxMessaging : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid?>(
                name: "event_id",
                table: "bids",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("UPDATE bids SET event_id = gen_random_uuid() WHERE event_id IS NULL;");

            migrationBuilder.AlterColumn<Guid>(
                name: "event_id",
                table: "bids",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateTable(
                name: "outbox_messages",
                columns: table => new
                {
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    aggregate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    event_version = table.Column<int>(type: "integer", nullable: false),
                    routing_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    published_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    next_attempt_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    retry_count = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outbox_messages", x => x.event_id);
                    table.CheckConstraint("ck_outbox_event_version_positive", "event_version >= 1");
                    table.CheckConstraint("ck_outbox_retry_count_nonnegative", "retry_count >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_bids_event_id",
                table: "bids",
                column: "event_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_published_at_utc_next_attempt_at_utc",
                table: "outbox_messages",
                columns: new[] { "published_at_utc", "next_attempt_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "outbox_messages");

            migrationBuilder.DropIndex(
                name: "IX_bids_event_id",
                table: "bids");

            migrationBuilder.DropColumn(
                name: "event_id",
                table: "bids");
        }
    }
}
