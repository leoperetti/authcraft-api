using Domain.Payments;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Repositories.Payments;

public interface IPaymentNotificationRepository
{
    Task<bool> AddIfNewAsync(PaymentNotification notification, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PaymentNotification>> ListPendingAsync(int limit = 100, CancellationToken cancellationToken = default);
    Task UpdateAsync(PaymentNotification notification, CancellationToken cancellationToken = default);
}

public sealed class PaymentNotificationRepository : IPaymentNotificationRepository
{
    private readonly AppDbContext _dbContext;

    public PaymentNotificationRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<bool> AddIfNewAsync(
        PaymentNotification notification, CancellationToken cancellationToken = default)
    {
        if (await _dbContext.PaymentNotifications.AnyAsync(
                item => item.TenantId == notification.TenantId &&
                    item.SellerAssociationId == notification.SellerAssociationId &&
                    item.DeliveryId == notification.DeliveryId,
                cancellationToken))
        {
            return false;
        }

        _dbContext.PaymentNotifications.Add(notification);
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            _dbContext.Entry(notification).State = EntityState.Detached;
            if (await _dbContext.PaymentNotifications.AnyAsync(
                    item => item.TenantId == notification.TenantId &&
                        item.SellerAssociationId == notification.SellerAssociationId &&
                        item.DeliveryId == notification.DeliveryId,
                    cancellationToken))
            {
                return false;
            }

            throw;
        }
    }

    public async Task<IReadOnlyList<PaymentNotification>> ListPendingAsync(
        int limit = 100, CancellationToken cancellationToken = default)
        => await _dbContext.PaymentNotifications
            .Where(notification => notification.ProcessingStatus == "pending")
            .OrderBy(notification => notification.ReceivedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);

    public async Task UpdateAsync(PaymentNotification notification, CancellationToken cancellationToken = default)
    {
        var tracked = _dbContext.PaymentNotifications.Local.FirstOrDefault(
            item => item.Id == notification.Id);
        if (tracked is null)
        {
            tracked = await _dbContext.PaymentNotifications.FindAsync(
                [notification.Id], cancellationToken)
                ?? throw new InvalidOperationException(
                    $"No se encontró la notificación {notification.Id} para actualizar.");
        }

        _dbContext.Entry(tracked).CurrentValues.SetValues(notification);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
