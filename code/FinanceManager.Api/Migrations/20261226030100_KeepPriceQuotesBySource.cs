using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinanceManager.Api.Migrations;

/// <summary>Allows quotes from different sources to coexist without changing any saved row.</summary>
public partial class KeepPriceQuotesBySource : Migration
{
    private const string _table = "PriceQuotes";
    private const string _originalIndex = "IX_PriceQuotes_AssetListingId_Provider_PriceTime_QuoteType";
    private const string _sourceIndex = "IX_PriceQuotes_BySource";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: _originalIndex, table: _table);
        migrationBuilder.CreateIndex(
            name: _originalIndex,
            table: _table,
            columns: ["AssetListingId", "Provider", "PriceTime", "QuoteType"],
            unique: true,
            filter: "\"MarketDataSymbolId\" IS NULL");
        migrationBuilder.CreateIndex(
            name: _sourceIndex,
            table: _table,
            columns: ["AssetListingId", "Provider", "PriceTime", "QuoteType", "MarketDataSymbolId"],
            unique: true,
            filter: "\"MarketDataSymbolId\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: _sourceIndex, table: _table);
        migrationBuilder.DropIndex(name: _originalIndex, table: _table);
        // Rollback fails if quotes now share the previous key. Keep all prices for an explicit operator decision.
        migrationBuilder.CreateIndex(
            name: _originalIndex,
            table: _table,
            columns: ["AssetListingId", "Provider", "PriceTime", "QuoteType"],
            unique: true);
    }
}