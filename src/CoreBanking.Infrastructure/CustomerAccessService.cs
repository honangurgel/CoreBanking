using CoreBanking.Application;
using Microsoft.EntityFrameworkCore;

namespace CoreBanking.Infrastructure;

public sealed class CustomerAccessService(BankingDbContext db) : ICustomerAccess, IAsyncDisposable
{
    private readonly AccessGrantLock accessLock = new(db, "|CoreBanking.CustomerAccess", """
        SELECT 1 FROM "CustomerAccessGrants"
        WHERE "CustomerId" = @id AND "Issuer" = @issuer AND "Subject" = @subject
        FOR SHARE
        """);

    public Task<bool> HasAccessAsync(AuditActor actor, Guid customerId, CancellationToken cancellationToken) =>
        accessLock.HasAccessAsync(actor, customerId, cancellationToken);

    public ValueTask DisposeAsync() => accessLock.DisposeAsync();

    public async Task<bool> ChangeAsync(AuditActor actor, Guid customerId, string issuer, string subject,
        bool grant, CancellationToken cancellationToken)
    {
        if (actor.Kind != "Oidc") throw new InvalidOperationException("Gestão de acesso exige identidade OIDC.");
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await db.Customers.AsNoTracking().AnyAsync(item => item.Id == customerId, cancellationToken)) return false;
        await ChangeWithinTransactionAsync(db, actor, customerId, issuer, subject, grant, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return true;
    }

    internal static async Task ChangeWithinTransactionAsync(BankingDbContext db, AuditActor actor, Guid customerId,
        string issuer, string subject, bool grant, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null || actor.Kind != "Oidc")
            throw new InvalidOperationException("Identidade OIDC e transação são necessárias.");
        var affected = grant
            ? await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "CustomerAccessGrants" ("CustomerId", "Issuer", "Subject")
                VALUES ({customerId}, {issuer}, {subject}) ON CONFLICT DO NOTHING
                """, cancellationToken)
            : await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM "CustomerAccessGrants"
                WHERE "CustomerId" = {customerId} AND "Issuer" = {issuer} AND "Subject" = {subject}
                """, cancellationToken);
        if (affected == 0) return;
        var action = grant ? "Grant" : "Revoke";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "CustomerAccessAudit"
                ("Id", "OccurredAt", "CustomerId", "Action", "TargetIssuer", "TargetSubject", "ActorIssuer", "ActorSubject", "RequestId")
            VALUES ({Guid.NewGuid()}, clock_timestamp(), {customerId}, {action}, {issuer}, {subject},
                {actor.Issuer}, {actor.Subject}, {actor.RequestId})
            """, cancellationToken);
    }
}
