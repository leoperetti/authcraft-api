using Domain.Payments;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Repositories.Payments;

public interface IPaymentAttemptRepository
{
    Task<PaymentAttempt?> GetAsync(long tenantId, Guid id, CancellationToken cancellationToken = default);
    Task<PaymentAttempt?> GetByConsumerReferenceAsync(long tenantId, Guid consumerReference, CancellationToken cancellationToken = default);
    Task AddAsync(PaymentAttempt attempt, CancellationToken cancellationToken = default);
    Task UpdateAsync(PaymentAttempt attempt, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PaymentAttempt>> ListDueAsync(DateTimeOffset dueAt, int limit = 100, CancellationToken cancellationToken = default);
}

public sealed class PaymentAttemptRepository : IPaymentAttemptRepository
{
    private readonly AppDbContext _dbContext;

    public PaymentAttemptRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<PaymentAttempt?> GetAsync(long tenantId, Guid id, CancellationToken cancellationToken = default)
        => _dbContext.PaymentAttempts
            .Include(attempt => attempt.Payments)
            .Include(attempt => attempt.Verifications)
            .SingleOrDefaultAsync(attempt => attempt.TenantId == tenantId && attempt.Id == id, cancellationToken);

    public Task<PaymentAttempt?> GetByConsumerReferenceAsync(
        long tenantId, Guid consumerReference, CancellationToken cancellationToken = default)
        => _dbContext.PaymentAttempts
            .Include(attempt => attempt.Payments)
            .SingleOrDefaultAsync(
                attempt => attempt.TenantId == tenantId && attempt.ConsumerReference == consumerReference,
                cancellationToken);

    public async Task AddAsync(PaymentAttempt attempt, CancellationToken cancellationToken = default)
    {
        _dbContext.PaymentAttempts.Add(attempt);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateAsync(PaymentAttempt attempt, CancellationToken cancellationToken = default)
    {
        var tracked = _dbContext.PaymentAttempts.Local.FirstOrDefault(
            item => item.Id == attempt.Id);
        if (tracked is null)
        {
            tracked = await _dbContext.PaymentAttempts.FindAsync(
                [attempt.Id], cancellationToken)
                ?? throw new InvalidOperationException(
                    $"No se encontró el intento {attempt.Id} para actualizar.");
        }

        _dbContext.Entry(tracked).CurrentValues.SetValues(attempt);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PaymentAttempt>> ListDueAsync(
        DateTimeOffset dueAt, int limit = 100, CancellationToken cancellationToken = default)
        => await _dbContext.PaymentAttempts
            .Where(attempt => attempt.NextRecoveryAt <= dueAt
                && attempt.State != "rejected"
                && attempt.State != "cancelled")
            .OrderBy(attempt => attempt.NextRecoveryAt)
            .Take(limit)
            .AsNoTracking()
            .ToListAsync(cancellationToken);
}
