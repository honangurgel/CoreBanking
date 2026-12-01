using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CoreBanking.Infrastructure.Migrations;

[DbContext(typeof(BankingDbContext))]
[Migration("20261201095000_AddCustomerAccess")]
public sealed class AddCustomerAccess : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE "CustomerAccessGrants" (
                "CustomerId" uuid NOT NULL REFERENCES "Customers" ("Id") ON DELETE RESTRICT,
                "Issuer" varchar(512) NOT NULL CHECK (length(trim("Issuer")) > 0),
                "Subject" varchar(256) NOT NULL CHECK (length(trim("Subject")) > 0),
                PRIMARY KEY ("CustomerId", "Issuer", "Subject")
            );
            CREATE TABLE "CustomerAccessAudit" (
                "Id" uuid PRIMARY KEY,
                "OccurredAt" timestamptz NOT NULL,
                "CustomerId" uuid NOT NULL REFERENCES "Customers" ("Id") ON DELETE RESTRICT,
                "Action" varchar(10) NOT NULL CHECK ("Action" IN ('Grant', 'Revoke')),
                "TargetIssuer" varchar(512) NOT NULL,
                "TargetSubject" varchar(256) NOT NULL,
                "ActorIssuer" varchar(512) NOT NULL,
                "ActorSubject" varchar(256) NOT NULL,
                "RequestId" varchar(128) NOT NULL
            );
            CREATE FUNCTION protect_customer_access_audit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Customer access audit cannot be modified or deleted';
            END;
            $$;
            CREATE TRIGGER protect_customer_access_audit_rows
                BEFORE UPDATE OR DELETE ON "CustomerAccessAudit"
                FOR EACH ROW EXECUTE FUNCTION protect_customer_access_audit();
            CREATE TRIGGER protect_customer_access_audit_truncate
                BEFORE TRUNCATE ON "CustomerAccessAudit"
                FOR EACH STATEMENT EXECUTE FUNCTION protect_customer_access_audit();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE "CustomerAccessGrants", "CustomerAccessAudit" IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "CustomerAccessGrants") OR EXISTS (SELECT 1 FROM "CustomerAccessAudit") THEN
                    RAISE EXCEPTION 'Cannot remove customer access data';
                END IF;
            END;
            $$;
            DROP TABLE "CustomerAccessAudit";
            DROP TABLE "CustomerAccessGrants";
            DROP FUNCTION protect_customer_access_audit();
            """);
    }
}
