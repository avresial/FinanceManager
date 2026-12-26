using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinanceManager.Api.Migrations;

/// <summary>Adds the time of the last password reset or change. Existing users stay null, which means not since then.</summary>
public partial class AddUserPasswordChangedAt : Migration
{
    private bool IsSqlServer => ActiveProvider switch
    {
        "Microsoft.EntityFrameworkCore.SqlServer" => true,
        "Npgsql.EntityFrameworkCore.PostgreSQL" => false,
        _ => throw new NotSupportedException($"Unsupported migration provider: {ActiveProvider}")
    };

    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<DateTime>(
            name: "PasswordChangedAt",
            table: "Users",
            type: IsSqlServer ? "datetime2" : "timestamp with time zone",
            nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "PasswordChangedAt", table: "Users");
}