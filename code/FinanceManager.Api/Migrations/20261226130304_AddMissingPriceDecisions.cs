using Microsoft.EntityFrameworkCore.Migrations;
using System;

#nullable disable

namespace FinanceManager.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddMissingPriceDecisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AcceptedPriceDays",
                columns: table => new
                {
                    ListingId = table.Column<long>(type: "bigint", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcceptedPriceDays", x => new { x.Day, x.ListingId });
                    table.ForeignKey(
                        name: "FK_AcceptedPriceDays_AssetListings_ListingId",
                        column: x => x.ListingId,
                        principalTable: "AssetListings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExchangePriceClosures",
                columns: table => new
                {
                    ExchangeMic = table.Column<string>(maxLength: 16, nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExchangePriceClosures", x => new { x.Day, x.ExchangeMic });
                });

            migrationBuilder.CreateIndex(
                name: "IX_PriceQuotes_PriceTime",
                table: "PriceQuotes",
                column: "PriceTime");

            migrationBuilder.CreateIndex(
                name: "IX_AcceptedPriceDays_ListingId",
                table: "AcceptedPriceDays",
                column: "ListingId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AcceptedPriceDays");

            migrationBuilder.DropTable(
                name: "ExchangePriceClosures");

            migrationBuilder.DropIndex(
                name: "IX_PriceQuotes_PriceTime",
                table: "PriceQuotes");
        }
    }
}