namespace Domain.Payments;

public sealed record PaymentAttempt
{
    public Guid Id { get; init; }
    public long TenantId { get; init; }
    public Guid ConsumerReference { get; init; }
    public decimal Amount { get; init; }
    public string Currency { get; init; } = string.Empty;
    public string Environment { get; init; } = string.Empty;
    public string AccountId { get; init; } = string.Empty;
    public Guid? SellerAssociationId { get; init; }
    public string? ProviderPreferenceId { get; init; }
    public string? CheckoutUrl { get; init; }
    public string State { get; init; } = "creating";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public string RecoveryStatus { get; init; } = "incomplete";
    public DateTimeOffset? LastVerifiedAt { get; init; }
    public DateTimeOffset? NextRecoveryAt { get; init; }
    public DateTimeOffset? FailureStartedAt { get; init; }
    public int ConsecutiveFailures { get; init; }
    public string? LastCoverageError { get; init; }
    public string? AcknowledgedProviderPaymentId { get; init; }
    public string? AcknowledgedBy { get; init; }
    public DateTimeOffset? AcknowledgedAt { get; init; }
    public byte[] RowVersion { get; init; } = [];
    public ICollection<PaymentProviderResult> Payments { get; init; } = [];
    public ICollection<PaymentNotification> Notifications { get; init; } = [];
    public ICollection<PaymentVerification> Verifications { get; init; } = [];
}
