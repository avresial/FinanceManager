using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinanceManager.Api.Migrations;

/// <summary>
/// Makes the database refuse to delete a bond that has transactions. No row is changed: transactions that already lost their bond
/// stay as they are, and the key then covers only new and changed rows. Without such transactions it covers all rows.
/// </summary>
public partial class AddBondEntryBondForeignKey : Migration
{
    private const string _index = "IX_BondEntries_BondDetailsId";
    private const string _foreignKey = "FK_BondEntries_Bonds_BondDetailsId";

    private bool IsSqlServer => ActiveProvider switch
    {
        "Microsoft.EntityFrameworkCore.SqlServer" => true,
        "Npgsql.EntityFrameworkCore.PostgreSQL" => false,
        _ => throw new NotSupportedException($"Unsupported migration provider: {ActiveProvider}")
    };

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(name: _index, table: "BondEntries", column: "BondDetailsId");

        // AddForeignKey would check the existing rows and fail on a transaction without its bond.
        migrationBuilder.Sql(IsSqlServer
            ? $"""
              ALTER TABLE [BondEntries] WITH NOCHECK ADD CONSTRAINT [{_foreignKey}]
                  FOREIGN KEY ([BondDetailsId]) REFERENCES [Bonds] ([Id]);

              IF NOT EXISTS (SELECT 1 FROM [BondEntries] e WHERE NOT EXISTS (SELECT 1 FROM [Bonds] b WHERE b.[Id] = e.[BondDetailsId]))
                  ALTER TABLE [BondEntries] WITH CHECK CHECK CONSTRAINT [{_foreignKey}];
              """
            : $"""
              ALTER TABLE "BondEntries" ADD CONSTRAINT "{_foreignKey}"
                  FOREIGN KEY ("BondDetailsId") REFERENCES "Bonds" ("Id") ON DELETE RESTRICT NOT VALID;

              DO $validate$
              BEGIN
                  IF NOT EXISTS (SELECT 1 FROM "BondEntries" e WHERE NOT EXISTS (SELECT 1 FROM "Bonds" b WHERE b."Id" = e."BondDetailsId")) THEN
                      ALTER TABLE "BondEntries" VALIDATE CONSTRAINT "{_foreignKey}";
                  END IF;
              END $validate$;
              """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(name: _foreignKey, table: "BondEntries");
        migrationBuilder.DropIndex(name: _index, table: "BondEntries");
    }
}