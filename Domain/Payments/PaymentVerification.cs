namespace Domain.Payments;

public sealed record PaymentVerification
{
    public Guid Id { get; init; }
    public Guid PaymentAttemptId { get; init; }
    public long TenantId { get; init; }
    public PaymentAttempt? PaymentAttempt { get; init; }
    public string AccountId { get; init; } = string.Empty;
    public string Environment { get; init; } = string.Empty;
    public string Outcome { get; init; } = "unverified";
    public string RecoveryStatus { get; init; } = "incomplete";
    public DateTimeOffset VerifiedAt { get; init; }
    public DateTimeOffset? LastVerifiedAt { get; init; }
    public string AssociatedReferences { get; init; } = string.Empty;
    public string Evidence { get; init; } = string.Empty;
}
