namespace Domain.Payments;

public sealed record PaymentNotification
{
    public Guid Id { get; init; }
    public Guid? PaymentAttemptId { get; init; }
    public Guid? SellerAssociationId { get; init; }
    public long TenantId { get; init; }
    public string DeliveryId { get; init; } = string.Empty;
    public string ProviderPaymentId { get; init; } = string.Empty;
    public string? EventType { get; init; }
    public DateTimeOffset ReceivedAt { get; init; }
    public DateTimeOffset? ProcessedAt { get; init; }
    public string ProcessingStatus { get; init; } = "pending";
    public string? ProcessingError { get; init; }
    public PaymentAttempt? PaymentAttempt { get; init; }
}
