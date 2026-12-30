namespace Domain.Payments;

public sealed record PaymentProviderResult
{
    public Guid Id { get; init; }
    public Guid PaymentAttemptId { get; init; }
    public long TenantId { get; init; }
    public PaymentAttempt? PaymentAttempt { get; init; }
    public string AccountId { get; init; } = string.Empty;
    public string Environment { get; init; } = string.Empty;
    public string ProviderPaymentId { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string? StatusDetail { get; init; }
    public decimal Amount { get; init; }
    public decimal? RefundedAmount { get; init; }
    public string Currency { get; init; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; init; }
    public DateTimeOffset VerifiedAt { get; init; }
    public string VerificationEvidence { get; init; } = string.Empty;
}
