using CoreBanking.Domain.Accounts;
using CoreBanking.Domain.Customers;

namespace CoreBanking.Application;

public interface IBankingRepository
{
    Task<Customer?> FindCustomerAsync(Guid id, CancellationToken cancellationToken);
    Task<AccountDetails?> FindAccountAsync(Guid id, CancellationToken cancellationToken);
    Task AddCustomerAsync(Customer customer, AuditActor actor, CancellationToken cancellationToken);
    Task AddAccountAsync(Account account, AuditActor actor, CancellationToken cancellationToken);
}
