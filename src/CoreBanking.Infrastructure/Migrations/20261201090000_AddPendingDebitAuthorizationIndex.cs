using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CoreBanking.Infrastructure.Migrations;

[DbContext(typeof(BankingDbContext))]
[Migration("20261201090000_AddPendingDebitAuthorizationIndex")]
public sealed class AddPendingDebitAuthorizationIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE INDEX "IX_DebitAuthorizations_Account_Status_CreatedAt_Id"
                ON "DebitAuthorizations" ("AccountId", "Status", "CreatedAt", "Id")
                WHERE "Status" = 'Authorized';
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP INDEX "IX_DebitAuthorizations_Account_Status_CreatedAt_Id";
            """);
    }
}
