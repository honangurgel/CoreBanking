namespace CoreBanking.Application;

public interface ICustomerAccess
{
    Task<bool> HasAccessAsync(AuditActor actor, Guid customerId, CancellationToken cancellationToken);
    Task<bool> ChangeAsync(AuditActor actor, Guid customerId, string issuer, string subject, bool grant,
        CancellationToken cancellationToken);
}
