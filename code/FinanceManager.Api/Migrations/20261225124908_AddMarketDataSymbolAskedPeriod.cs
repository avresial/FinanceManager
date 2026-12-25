using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinanceManager.Api.Migrations;

/// <summary>Adds the period each price source has already answered for. Existing rows stay null, which means never asked.</summary>
public partial class AddMarketDataSymbolAskedPeriod : Migration
{
    private const string _table = "MarketDataSymbols";

    private bool IsSqlServer => ActiveProvider switch
    {
        "Microsoft.EntityFrameworkCore.SqlServer" => true,
        "Npgsql.EntityFrameworkCore.PostgreSQL" => false,
        _ => throw new NotSupportedException($"Unsupported migration provider: {ActiveProvider}")
    };

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PricesAskedAt",
            table: _table,
            type: IsSqlServer ? "datetimeoffset" : "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateOnly>(
            name: "PricesAskedFrom",
            table: _table,
            type: "date",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "PricesAskedAt", table: _table);
        migrationBuilder.DropColumn(name: "PricesAskedFrom", table: _table);
    }
}