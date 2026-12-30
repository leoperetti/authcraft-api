using Domain.Payments;
using Infrastructure.Repositories.Payments;

namespace Infrastructure.Payments;

public sealed class MercadoPagoWebhookProcessor
{
    private readonly IPaymentNotificationRepository _notificationRepository;
    private readonly IPaymentAttemptRepository _attemptRepository;
    private readonly IPaymentProviderResultRepository _resultRepository;
    private readonly IMercadoPagoClient _client;
    private readonly MercadoPagoOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly SellerAccountCredentialResolver _sellerCredentials;

    public MercadoPagoWebhookProcessor(
        IPaymentNotificationRepository notificationRepository,
        IPaymentAttemptRepository attemptRepository,
        IPaymentProviderResultRepository resultRepository,
        IMercadoPagoClient client,
        MercadoPagoOptions options,
        TimeProvider timeProvider,
        SellerAccountCredentialResolver sellerCredentials)
    {
        _notificationRepository = notificationRepository;
        _attemptRepository = attemptRepository;
        _resultRepository = resultRepository;
        _client = client;
        _options = options;
        _timeProvider = timeProvider;
        _sellerCredentials = sellerCredentials;
    }

    public async Task ProcessPendingAsync(CancellationToken cancellationToken = default)
    {
        var pending = await _notificationRepository.ListPendingAsync(
            50, cancellationToken);
        foreach (var notification in pending)
        {
            try
            {
                if (!notification.SellerAssociationId.HasValue)
                {
                    throw new MercadoPagoProviderException(
                        "La notificación no tiene una asociación de vendedor inequívoca.",
                        System.Net.HttpStatusCode.ServiceUnavailable);
                }
                var resolved = await _sellerCredentials.ResolveAsync(
                    notification.TenantId,
                    _options.Environment,
                    notification.SellerAssociationId.Value,
                    cancellationToken);
                var payment = await _client.GetPaymentAsync(
                    resolved.Connection,
                    notification.ProviderPaymentId,
                    cancellationToken);
                var attempt = await _attemptRepository.GetAsync(
                    notification.TenantId, payment.ExternalReference, cancellationToken);
                if (attempt is null ||
                    attempt.SellerAssociationId != notification.SellerAssociationId ||
                    payment.AccountId != attempt.AccountId ||
                    payment.Currency != attempt.Currency ||
                    payment.Amount != attempt.Amount ||
                    payment.RefundedAmount < 0 ||
                    payment.RefundedAmount > payment.Amount)
                {
                    throw new MercadoPagoProviderException(
                        "La notificación no corresponde al tenant, cuenta o moneda configurados.");
                }

                await _resultRepository.UpsertAsync(new PaymentProviderResult
                {
                    Id = Guid.NewGuid(),
                    PaymentAttemptId = attempt.Id,
                    TenantId = attempt.TenantId,
                    AccountId = payment.AccountId,
                    Environment = _options.Environment,
                    ProviderPaymentId = payment.Id,
                    Status = payment.Status,
                    StatusDetail = payment.StatusDetail,
                    Amount = payment.Amount,
                    RefundedAmount = payment.RefundedAmount,
                    Currency = payment.Currency,
                    UpdatedAt = payment.UpdatedAt,
                    VerifiedAt = _timeProvider.GetUtcNow(),
                    VerificationEvidence = "webhook signature verified; provider resource queried"
                }, cancellationToken);
                await _attemptRepository.UpdateAsync(attempt with
                {
                    RecoveryStatus = "incomplete",
                    UpdatedAt = _timeProvider.GetUtcNow(),
                    NextRecoveryAt = _timeProvider.GetUtcNow()
                }, cancellationToken);
                await _notificationRepository.UpdateAsync(notification with
                {
                    PaymentAttemptId = attempt.Id,
                    ProcessedAt = _timeProvider.GetUtcNow(),
                    ProcessingStatus = "processed"
                }, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await _notificationRepository.UpdateAsync(notification with
                {
                    ProcessingStatus = "pending",
                    ProcessingError = exception.Message,
                    ProcessedAt = _timeProvider.GetUtcNow()
                }, cancellationToken);
            }
        }
    }
}
