using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreBanking.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDebitCardBlocking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsBlocked",
                table: "DebitCards",
                type: "boolean",
                nullable: false,
                defaultValue: false);
            migrationBuilder.Sql("""
                ALTER TABLE "OperationAuditEvents"
                    DROP CONSTRAINT "OperationAuditEvents_Action_check",
                    DROP CONSTRAINT "OperationAuditEvents_check",
                    ADD CONSTRAINT "OperationAuditEvents_Action_check"
                        CHECK ("Action" IN ('Deposit', 'Transfer', 'PixCreate', 'PixRetry',
                            'CardIssue', 'CardAuthorize', 'CardSettle', 'CardCancel', 'CardBlock', 'CardUnblock')),
                    ADD CONSTRAINT "OperationAuditEvents_check"
                        CHECK (("Action" = 'Deposit' AND "Outcome" = 'Completed')
                            OR ("Action" = 'Transfer' AND "Outcome" IN ('Completed', 'InsufficientFunds'))
                            OR ("Action" = 'PixCreate' AND "Outcome" IN ('Pending', 'InsufficientFunds'))
                            OR ("Action" = 'PixRetry' AND "Outcome" = 'Pending')
                            OR ("Action" = 'CardIssue' AND "Outcome" = 'Created')
                            OR ("Action" = 'CardAuthorize' AND "Outcome" IN ('Authorized', 'InsufficientFunds'))
                            OR ("Action" = 'CardSettle' AND "Outcome" = 'Settled')
                            OR ("Action" = 'CardCancel' AND "Outcome" = 'Cancelled')
                            OR ("Action" = 'CardBlock' AND "Outcome" = 'Blocked')
                            OR ("Action" = 'CardUnblock' AND "Outcome" = 'Active'));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE "DebitCards", "OperationAuditEvents" IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "DebitCards" WHERE "IsBlocked")
                        OR EXISTS (SELECT 1 FROM "OperationAuditEvents" WHERE "Action" IN ('CardBlock', 'CardUnblock')) THEN
                        RAISE EXCEPTION 'Cannot remove debit card blocking history';
                    END IF;
                END;
                $$;
                ALTER TABLE "OperationAuditEvents"
                    DROP CONSTRAINT "OperationAuditEvents_Action_check",
                    DROP CONSTRAINT "OperationAuditEvents_check",
                    ADD CONSTRAINT "OperationAuditEvents_Action_check"
                        CHECK ("Action" IN ('Deposit', 'Transfer', 'PixCreate', 'PixRetry',
                            'CardIssue', 'CardAuthorize', 'CardSettle', 'CardCancel')),
                    ADD CONSTRAINT "OperationAuditEvents_check"
                        CHECK (("Action" = 'Deposit' AND "Outcome" = 'Completed')
                            OR ("Action" = 'Transfer' AND "Outcome" IN ('Completed', 'InsufficientFunds'))
                            OR ("Action" = 'PixCreate' AND "Outcome" IN ('Pending', 'InsufficientFunds'))
                            OR ("Action" = 'PixRetry' AND "Outcome" = 'Pending')
                            OR ("Action" = 'CardIssue' AND "Outcome" = 'Created')
                            OR ("Action" = 'CardAuthorize' AND "Outcome" IN ('Authorized', 'InsufficientFunds'))
                            OR ("Action" = 'CardSettle' AND "Outcome" = 'Settled')
                            OR ("Action" = 'CardCancel' AND "Outcome" = 'Cancelled'));
                """);
            migrationBuilder.DropColumn(
                name: "IsBlocked",
                table: "DebitCards");
        }
    }
}
