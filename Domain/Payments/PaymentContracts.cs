namespace Domain.Payments;

public sealed record CreatePaymentAttemptRequest(
    Guid ConsumerReference,
    decimal Amount,
    string Currency);

public sealed record CreatePaymentAttemptResponse(
    Guid AttemptId,
    string State,
    string? CheckoutUrl);

public sealed record PaymentAttemptResponse(
    Guid AttemptId,
    Guid ConsumerReference,
    string State,
    string? CheckoutUrl,
    string RecoveryStatus,
    DateTimeOffset? LastVerifiedAt,
    IReadOnlyList<PaymentProviderResultResponse> Payments);

public sealed record PaymentProviderResultResponse(
    string ProviderPaymentId,
    string Status,
    string? StatusDetail,
    decimal Amount,
    decimal? RefundedAmount,
    string Currency,
    DateTimeOffset UpdatedAt);

public sealed record VerifyPaymentAttemptRequest(
    string? ProviderPaymentId,
    Guid? ExternalReference);

public sealed record VerifyPaymentAttemptResponse(
    Guid VerificationId,
    string Outcome,
    DateTimeOffset VerifiedAt,
    string RecoveryStatus,
    DateTimeOffset? LastVerifiedAt,
    IReadOnlyList<PaymentProviderResultResponse> Payments);

public sealed record AcknowledgePaymentAttemptRequest(
    Guid ConsumerReference,
    string ProviderPaymentId);

public sealed record AcknowledgePaymentAttemptResponse(
    Guid AttemptId,
    string ProviderPaymentId,
    DateTimeOffset AcknowledgedAt);
