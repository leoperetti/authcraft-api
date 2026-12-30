using Domain.Payments;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Repositories.Payments;

public interface IPaymentProviderResultRepository
{
    Task<PaymentProviderResult?> GetByProviderIdAsync(
        string environment, string accountId, string providerPaymentId,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PaymentProviderResult>> ListAsync(
        Guid attemptId, CancellationToken cancellationToken = default);
    Task UpsertAsync(PaymentProviderResult result, CancellationToken cancellationToken = default);
}

public sealed class PaymentProviderResultRepository : IPaymentProviderResultRepository
{
    private readonly AppDbContext _dbContext;

    public PaymentProviderResultRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<PaymentProviderResult?> GetByProviderIdAsync(
        string environment, string accountId, string providerPaymentId,
        CancellationToken cancellationToken = default)
        => _dbContext.PaymentProviderResults.SingleOrDefaultAsync(
            result => result.Environment == environment
                && result.AccountId == accountId
                && result.ProviderPaymentId == providerPaymentId,
            cancellationToken);

    public async Task<IReadOnlyList<PaymentProviderResult>> ListAsync(
        Guid attemptId, CancellationToken cancellationToken = default)
        => await _dbContext.PaymentProviderResults
            .AsNoTracking()
            .Where(result => result.PaymentAttemptId == attemptId)
            .OrderBy(result => result.ProviderPaymentId)
            .ToListAsync(cancellationToken);

    public async Task UpsertAsync(PaymentProviderResult result, CancellationToken cancellationToken = default)
    {
        var existing = await GetByProviderIdAsync(
            result.Environment, result.AccountId, result.ProviderPaymentId, cancellationToken);
        if (existing is null)
        {
            _dbContext.PaymentProviderResults.Add(result);
        }
        else
        {
            if (existing.UpdatedAt > result.UpdatedAt ||
                existing.UpdatedAt == result.UpdatedAt && existing.VerifiedAt >= result.VerifiedAt)
            {
                return;
            }

            _dbContext.Entry(existing).CurrentValues.SetValues(result with
            {
                Id = existing.Id,
                PaymentAttemptId = existing.PaymentAttemptId
            });
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
