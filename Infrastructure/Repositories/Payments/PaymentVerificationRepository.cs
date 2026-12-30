using Domain.Payments;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Repositories.Payments;

public interface IPaymentVerificationRepository
{
    Task AddAsync(PaymentVerification verification, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PaymentVerification>> ListAsync(
        Guid attemptId, CancellationToken cancellationToken = default);
}

public sealed class PaymentVerificationRepository : IPaymentVerificationRepository
{
    private readonly AppDbContext _dbContext;

    public PaymentVerificationRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task AddAsync(PaymentVerification verification, CancellationToken cancellationToken = default)
    {
        _dbContext.PaymentVerifications.Add(verification);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PaymentVerification>> ListAsync(
        Guid attemptId, CancellationToken cancellationToken = default)
        => await _dbContext.PaymentVerifications
            .AsNoTracking()
            .Where(verification => verification.PaymentAttemptId == attemptId)
            .OrderByDescending(verification => verification.VerifiedAt)
            .ToListAsync(cancellationToken);
}
