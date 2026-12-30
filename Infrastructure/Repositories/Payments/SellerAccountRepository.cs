using Domain.Payments;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Repositories.Payments;

public sealed class SellerAccountRepository(AppDbContext dbContext) : SellerAccountRepository.IRepository
{
    public interface IRepository
    {
        Task<SellerAccount?> GetActiveAsync(long tenantId, string environment, CancellationToken cancellationToken = default);
        Task<SellerAccount?> GetByIdAsync(long tenantId, string environment, Guid id, CancellationToken cancellationToken = default);
        Task<SellerAccount?> GetActiveTrackedAsync(long tenantId, string environment, CancellationToken cancellationToken = default);
        Task<SellerAccount?> GetByWebhookRouteAsync(Guid routeKey, string environment, CancellationToken cancellationToken = default);
        Task<SellerAccount?> GetByProviderAccountAsync(
            long tenantId, string environment, string providerAccountId,
            CancellationToken cancellationToken = default);
        void Add(SellerAccount account);
        void Update(SellerAccount account);
    }

    public Task<SellerAccount?> GetActiveAsync(
        long tenantId, string environment, CancellationToken cancellationToken = default)
        => dbContext.SellerAccounts.AsNoTracking().SingleOrDefaultAsync(
            account => account.TenantId == tenantId
                && account.Environment == environment
                && account.Status == "active",
            cancellationToken);

    public Task<SellerAccount?> GetByIdAsync(
        long tenantId, string environment, Guid id, CancellationToken cancellationToken = default)
        => dbContext.SellerAccounts.AsNoTracking().SingleOrDefaultAsync(
            account => account.TenantId == tenantId
                && account.Environment == environment
                && account.Id == id,
            cancellationToken);

    public Task<SellerAccount?> GetActiveTrackedAsync(
        long tenantId, string environment, CancellationToken cancellationToken = default)
        => dbContext.SellerAccounts.SingleOrDefaultAsync(
            account => account.TenantId == tenantId
                && account.Environment == environment
                && account.Status == "active",
            cancellationToken);

    public Task<SellerAccount?> GetByWebhookRouteAsync(
        Guid routeKey, string environment, CancellationToken cancellationToken = default)
        => dbContext.SellerAccounts.AsNoTracking().SingleOrDefaultAsync(
            account => account.WebhookRouteKey == routeKey
                && account.Environment == environment,
            cancellationToken);

    public Task<SellerAccount?> GetByProviderAccountAsync(
        long tenantId,
        string environment,
        string providerAccountId,
        CancellationToken cancellationToken = default)
        => dbContext.SellerAccounts.AsNoTracking().SingleOrDefaultAsync(
            account => account.TenantId == tenantId
                && account.Environment == environment
                && account.ProviderAccountId == providerAccountId,
            cancellationToken);

    public void Add(SellerAccount account) => dbContext.SellerAccounts.Add(account);

    public void Update(SellerAccount account)
    {
        var tracked = dbContext.SellerAccounts.Local.SingleOrDefault(
            existing => existing.Id == account.Id);
        if (tracked is null)
        {
            dbContext.SellerAccounts.Attach(account);
            tracked = account;
        }
        else if (!ReferenceEquals(tracked, account))
        {
            dbContext.Entry(tracked).CurrentValues.SetValues(account);
        }
        dbContext.Entry(tracked).State = EntityState.Modified;
    }
}

public sealed class SellerAccountOperationRepository(AppDbContext dbContext)
    : SellerAccountOperationRepository.IRepository
{
    public interface IRepository
    {
        Task<SellerAccountOperation?> GetAsync(
            Guid id, long tenantId, string environment, CancellationToken cancellationToken = default);
        void Add(SellerAccountOperation operation);
    }

    public Task<SellerAccountOperation?> GetAsync(
        Guid id, long tenantId, string environment, CancellationToken cancellationToken = default)
        => dbContext.SellerAccountOperations.SingleOrDefaultAsync(
            operation => operation.Id == id
                && operation.TenantId == tenantId
                && operation.Environment == environment,
            cancellationToken);

    public void Add(SellerAccountOperation operation)
        => dbContext.SellerAccountOperations.Add(operation);
}
