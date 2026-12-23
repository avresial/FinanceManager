using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinanceManager.Api.Migrations;

/// <summary>
/// Adds the currency of a stored subscription and makes it part of the unique key. No row is changed: a row without a currency
/// was saved before currencies were told apart and gets its currency when the application next reads it.
/// </summary>
public partial class AddRecurringSubscriptionCurrency : Migration
{
    private const string _table = "RecurringSubscriptions";
    private const string _amountIndex = "IX_RecurringSubscriptions_UserId_MerchantKey_ReferenceAmount";
    private const string _currencyIndex = "IX_RecurringSubscriptions_UserId_Merchant_Amount_Currency";
    private static readonly string[] _amountColumns = ["UserId", "MerchantKey", "ReferenceAmount"];

    private bool IsSqlServer => ActiveProvider switch
    {
        "Microsoft.EntityFrameworkCore.SqlServer" => true,
        "Npgsql.EntityFrameworkCore.PostgreSQL" => false,
        _ => throw new NotSupportedException($"Unsupported migration provider: {ActiveProvider}")
    };

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: _amountIndex, table: _table);

        migrationBuilder.AddColumn<string>(
            name: "Currency",
            table: _table,
            type: IsSqlServer ? "nvarchar(8)" : "character varying(8)",
            maxLength: 8,
            nullable: true);

        // Rows without a currency stay as unique as the dropped index made them. The index below cannot do that: PostgreSQL
        // treats nulls as different from each other.
        migrationBuilder.CreateIndex(
            name: _amountIndex,
            table: _table,
            columns: _amountColumns,
            unique: true,
            filter: "\"Currency\" IS NULL AND \"ReferenceAmount\" IS NOT NULL");

        // SQL Server treats nulls as equal, so there it leaves them out, as EF does by default for a unique index.
        migrationBuilder.CreateIndex(
            name: _currencyIndex,
            table: _table,
            columns: [.. _amountColumns, "Currency"],
            unique: true,
            filter: IsSqlServer ? "[ReferenceAmount] IS NOT NULL AND [Currency] IS NOT NULL" : null);
    }

    /// <summary>
    /// Keeps every row with its id and its muted, cancelled and flagged state, but loses the currencies. Rows that differ only by
    /// currency would break the previous unique index, so all but one of them lose their reference amount. The previous version
    /// then treats those as saved before amounts were recorded.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: _currencyIndex, table: _table);
        migrationBuilder.DropIndex(name: _amountIndex, table: _table);

        migrationBuilder.Sql("""
            UPDATE "RecurringSubscriptions"
            SET "ReferenceAmount" = NULL
            WHERE EXISTS (
                SELECT 1
                FROM "RecurringSubscriptions" AS kept
                WHERE kept."UserId" = "RecurringSubscriptions"."UserId"
                  AND kept."MerchantKey" = "RecurringSubscriptions"."MerchantKey"
                  AND kept."ReferenceAmount" = "RecurringSubscriptions"."ReferenceAmount"
                  AND kept."Id" < "RecurringSubscriptions"."Id");
            """);

        migrationBuilder.DropColumn(name: "Currency", table: _table);

        migrationBuilder.CreateIndex(
            name: _amountIndex,
            table: _table,
            columns: _amountColumns,
            unique: true,
            filter: IsSqlServer ? "[ReferenceAmount] IS NOT NULL" : null);
    }
}