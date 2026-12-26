using Microsoft.EntityFrameworkCore.Migrations;
using System;

#nullable disable

namespace FinanceManager.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddExchangeRateMisses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            var sqlServer = ActiveProvider switch
            {
                "Microsoft.EntityFrameworkCore.SqlServer" => true,
                "Npgsql.EntityFrameworkCore.PostgreSQL" => false,
                _ => throw new NotSupportedException($"Unsupported migration provider: {ActiveProvider}")
            };
            var currencyType = sqlServer ? "nvarchar(8)" : "character varying(8)";
            migrationBuilder.CreateTable(
                name: "ExchangeRateMisses",
                columns: table => new
                {
                    FromCurrency = table.Column<string>(type: currencyType, maxLength: 8, nullable: false),
                    ToCurrency = table.Column<string>(type: currencyType, maxLength: 8, nullable: false),
                    Date = table.Column<DateTime>(type: sqlServer ? "datetime2" : "timestamp with time zone", nullable: false),
                    ConfirmedAtUtc = table.Column<DateTime>(type: sqlServer ? "datetime2" : "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExchangeRateMisses", x => new { x.FromCurrency, x.ToCurrency, x.Date });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExchangeRateMisses");
        }
    }
}