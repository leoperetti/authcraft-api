using Domain.Payments;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Repositories.Payments;

public sealed class SellerAccountSecretVersionRepository(AppDbContext dbContext)
    : SellerAccountSecretVersionRepository.IRepository
{
    public interface IRepository
    {
        Task<SellerAccountSecretVersion?> GetCurrentTrackedAsync(
            Guid associationId,
            string webhookSecretReference,
            CancellationToken cancellationToken = default);
        Task<IReadOnlyList<SellerAccountSecretVersion>> ListValidAsync(
            Guid associationId,
            DateTimeOffset now,
            CancellationToken cancellationToken = default);
        void Add(SellerAccountSecretVersion version);
        void Update(SellerAccountSecretVersion version);
    }

    public Task<SellerAccountSecretVersion?> GetCurrentTrackedAsync(
        Guid associationId,
        string webhookSecretReference,
        CancellationToken cancellationToken = default)
        => dbContext.SellerAccountSecretVersions.SingleOrDefaultAsync(
            version => version.SellerAssociationId == associationId
                && version.WebhookSecretReference == webhookSecretReference,
            cancellationToken);

    public async Task<IReadOnlyList<SellerAccountSecretVersion>> ListValidAsync(
        Guid associationId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
        => await dbContext.SellerAccountSecretVersions.AsNoTracking()
            .Where(version => version.SellerAssociationId == associationId
                && version.ValidUntil != null && version.ValidUntil > now)
            .ToListAsync(cancellationToken);

    public void Add(SellerAccountSecretVersion version)
        => dbContext.SellerAccountSecretVersions.Add(version);

    public void Update(SellerAccountSecretVersion version)
    {
        var tracked = dbContext.SellerAccountSecretVersions.Local.SingleOrDefault(
            existing => existing.Id == version.Id);
        if (tracked is null)
        {
            dbContext.SellerAccountSecretVersions.Attach(version);
            tracked = version;
        }
        else if (!ReferenceEquals(tracked, version))
        {
            dbContext.Entry(tracked).CurrentValues.SetValues(version);
        }
        dbContext.Entry(tracked).State = EntityState.Modified;
    }
}
