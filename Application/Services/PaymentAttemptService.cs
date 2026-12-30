using System.Globalization;
using System.Text.Json;
using Domain.Payments;
using Infrastructure.Payments;
using Infrastructure.Repositories.Payments;
using Microsoft.EntityFrameworkCore;

namespace Application.Services;

public sealed class PaymentAttemptService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IPaymentAttemptRepository _attemptRepository;
    private readonly IPaymentVerificationRepository _verificationRepository;
    private readonly IMercadoPagoClient _mercadoPago;
    private readonly MercadoPagoOptions _options;
    private readonly PaymentRecoveryWorker _recoveryWorker;
    private readonly TimeProvider _timeProvider;
    private readonly SellerAccountCredentialResolver _sellerCredentials;

    public PaymentAttemptService(
        IPaymentAttemptRepository attemptRepository,
        IPaymentVerificationRepository verificationRepository,
        IMercadoPagoClient mercadoPago,
        MercadoPagoOptions options,
        PaymentRecoveryWorker recoveryWorker,
        TimeProvider timeProvider,
        SellerAccountCredentialResolver sellerCredentials)
    {
        _attemptRepository = attemptRepository;
        _verificationRepository = verificationRepository;
        _mercadoPago = mercadoPago;
        _options = options;
        _recoveryWorker = recoveryWorker;
        _timeProvider = timeProvider;
        _sellerCredentials = sellerCredentials;
    }

    public async Task<(CreatePaymentAttemptResponse Response, bool Created)> CreateAsync(
        long tenantId,
        CreatePaymentAttemptRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateCreateRequest(request);
        var existing = await _attemptRepository.GetByConsumerReferenceAsync(
            tenantId, request.ConsumerReference, cancellationToken);
        if (existing is not null)
        {
            if (existing.Amount != request.Amount ||
                !string.Equals(existing.Currency, request.Currency, StringComparison.Ordinal))
            {
                throw new PaymentConflictException(
                    "La referencia ya existe con importe o moneda diferentes.");
            }

            if (existing.State == "creating")
            {
                return (MapCreate(existing), false);
            }

            if (existing.State == "creation_unknown")
            {
                await _recoveryWorker.RecoverAttemptAsync(
                    tenantId, existing.Id, force: true, cancellationToken);
                existing = await _attemptRepository.GetAsync(
                    tenantId, existing.Id, cancellationToken)
                    ?? throw new InvalidOperationException("No se pudo recuperar el intento.");
            }

            return (MapCreate(existing), false);
        }

        var resolvedSeller = await _sellerCredentials.ResolveActiveAsync(
            tenantId, _options.Environment, cancellationToken);
        var now = _timeProvider.GetUtcNow();
        var attempt = new PaymentAttempt
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ConsumerReference = request.ConsumerReference,
            Amount = request.Amount,
            Currency = request.Currency,
            Environment = _options.Environment,
            AccountId = resolvedSeller.Connection.AccountId,
            SellerAssociationId = resolvedSeller.AssociationId,
            State = "creating",
            CreatedAt = now,
            UpdatedAt = now,
            RecoveryStatus = "incomplete",
            NextRecoveryAt = now.AddSeconds(30)
        };

        try
        {
            await _attemptRepository.AddAsync(attempt, cancellationToken);
        }
        catch (DbUpdateException)
        {
            var persisted = await _attemptRepository.GetByConsumerReferenceAsync(
                tenantId, request.ConsumerReference, cancellationToken);
            if (persisted is null)
            {
                throw;
            }

            if (persisted.Amount != request.Amount ||
                !string.Equals(persisted.Currency, request.Currency, StringComparison.Ordinal))
            {
                throw new PaymentConflictException(
                    "La referencia ya existe con importe o moneda diferentes.");
            }

            return (MapCreate(persisted), false);
        }

        try
        {
            var preference = await _mercadoPago.CreatePreferenceAsync(
                resolvedSeller.Connection,
                attempt.Id,
                attempt.Amount,
                attempt.Currency,
                cancellationToken);
            var createdAt = _timeProvider.GetUtcNow();
            var opened = attempt with
            {
                ProviderPreferenceId = preference.Id,
                CheckoutUrl = preference.CheckoutUrl,
                State = "open",
                UpdatedAt = createdAt,
                NextRecoveryAt = _recoveryWorker.ScheduleNext(attempt, createdAt)
            };
            await _attemptRepository.UpdateAsync(opened, cancellationToken);
            return (MapCreate(opened), true);
        }
        catch (MercadoPagoProviderException exception) when (exception.StatusCode.HasValue)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is TimeoutException or HttpRequestException or TaskCanceledException)
        {
            var unknownAt = _timeProvider.GetUtcNow();
            var unknown = attempt with
            {
                State = "creation_unknown",
                UpdatedAt = unknownAt,
                RecoveryStatus = "failed",
                FailureStartedAt = unknownAt,
                LastCoverageError = exception.Message,
                NextRecoveryAt = unknownAt.AddSeconds(30)
            };
            await _attemptRepository.UpdateAsync(unknown, cancellationToken);
            throw new MercadoPagoProviderException(
                "No se pudo confirmar si Mercado Pago creó la preferencia.",
                System.Net.HttpStatusCode.ServiceUnavailable,
                innerException: exception);
        }
    }

    public async Task<PaymentAttempt?> GetAsync(
        long tenantId, Guid attemptId, CancellationToken cancellationToken = default)
        => await _attemptRepository.GetAsync(tenantId, attemptId, cancellationToken);

    public async Task<PaymentAttemptResponse?> GetResponseAsync(
        long tenantId, Guid attemptId, CancellationToken cancellationToken = default)
    {
        var attempt = await _attemptRepository.GetAsync(tenantId, attemptId, cancellationToken);
        return attempt is null ? null : Map(attempt);
    }

    public async Task<VerifyPaymentAttemptResponse?> VerifyAsync(
        long tenantId,
        Guid attemptId,
        VerifyPaymentAttemptRequest request,
        CancellationToken cancellationToken = default)
    {
        var attempt = await _attemptRepository.GetAsync(tenantId, attemptId, cancellationToken);
        if (attempt is null)
        {
            return null;
        }

        if (request.ExternalReference.HasValue && request.ExternalReference != attempt.Id)
        {
            throw new PaymentConflictException("La referencia externa no pertenece al intento.");
        }

        if (!request.ExternalReference.HasValue && string.IsNullOrWhiteSpace(request.ProviderPaymentId))
        {
            throw new PaymentValidationException(
                "Se requiere providerPaymentId o externalReference.");
        }

        RecoveryCycleResult cycle;
        try
        {
            cycle = await _recoveryWorker.RecoverAttemptAsync(
                tenantId, attemptId, force: true, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var failedAt = _timeProvider.GetUtcNow();
            var audit = new PaymentVerification
            {
                Id = Guid.NewGuid(),
                PaymentAttemptId = attemptId,
                TenantId = tenantId,
                AccountId = attempt.AccountId,
                Environment = attempt.Environment,
                Outcome = "unverified",
                RecoveryStatus = "failed",
                VerifiedAt = failedAt,
                LastVerifiedAt = attempt.LastVerifiedAt,
                AssociatedReferences = JsonSerializer.Serialize(
                    new { request.ProviderPaymentId, request.ExternalReference }, JsonOptions),
                Evidence = exception.Message
            };
            await _verificationRepository.AddAsync(audit, cancellationToken);
            throw;
        }

        var refreshed = await _attemptRepository.GetAsync(
            tenantId, attemptId, cancellationToken)
            ?? throw new InvalidOperationException("El intento desapareció durante la verificación.");
        if (!string.IsNullOrWhiteSpace(request.ProviderPaymentId) &&
            refreshed.Payments.All(
                result => result.ProviderPaymentId != request.ProviderPaymentId))
        {
            throw new PaymentConflictException("El pago no está asociado al intento.");
        }
        var outcome = DetermineVerificationOutcome(refreshed, cycle);
        var now = _timeProvider.GetUtcNow();
        var verification = new PaymentVerification
        {
            Id = Guid.NewGuid(),
            PaymentAttemptId = attemptId,
            TenantId = tenantId,
            AccountId = refreshed.AccountId,
            Environment = refreshed.Environment,
            Outcome = outcome,
            RecoveryStatus = cycle.RecoveryStatus,
            VerifiedAt = now,
            LastVerifiedAt = refreshed.LastVerifiedAt,
            AssociatedReferences = JsonSerializer.Serialize(
                new { request.ProviderPaymentId, request.ExternalReference }, JsonOptions),
            Evidence = JsonSerializer.Serialize(cycle.Payments, JsonOptions)
        };
        await _verificationRepository.AddAsync(verification, cancellationToken);
        if (cycle.ProviderFailed)
        {
            throw new MercadoPagoProviderException(
                cycle.Error ?? "Mercado Pago no pudo completar la verificación.",
                System.Net.HttpStatusCode.ServiceUnavailable,
                cycle.RetryAfter);
        }

        return new VerifyPaymentAttemptResponse(
            verification.Id,
            outcome,
            now,
            cycle.RecoveryStatus,
            refreshed.LastVerifiedAt,
            cycle.Payments.Select(MapResult).ToList());
    }

    public async Task<AcknowledgePaymentAttemptResponse?> AcknowledgeAsync(
        long tenantId,
        Guid attemptId,
        AcknowledgePaymentAttemptRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var attempt = await _attemptRepository.GetAsync(tenantId, attemptId, cancellationToken);
        if (attempt is null)
        {
            return null;
        }

        if (request.ConsumerReference != attempt.ConsumerReference ||
            !attempt.Payments.Any(result => result.ProviderPaymentId == request.ProviderPaymentId))
        {
            throw new PaymentConflictException(
                "La referencia de consumidor o el pago no pertenecen al intento.");
        }

        if (attempt.AcknowledgedAt.HasValue)
        {
            if (attempt.AcknowledgedProviderPaymentId != request.ProviderPaymentId ||
                attempt.ConsumerReference != request.ConsumerReference)
            {
                throw new PaymentConflictException("El intento ya fue acusado con otros datos.");
            }

            return MapAcknowledge(attempt);
        }

        var now = _timeProvider.GetUtcNow();
        var acknowledged = attempt with
        {
            AcknowledgedProviderPaymentId = request.ProviderPaymentId,
            AcknowledgedBy = actor,
            AcknowledgedAt = now,
            UpdatedAt = now,
            NextRecoveryAt = now.AddHours(24)
        };
        await _attemptRepository.UpdateAsync(acknowledged, cancellationToken);
        return MapAcknowledge(acknowledged);
    }

    internal static void ValidateCreateRequest(CreatePaymentAttemptRequest request)
    {
        if (request.ConsumerReference == Guid.Empty)
        {
            throw new PaymentValidationException("consumerReference debe ser UUID no vacío.");
        }

        var amountScale = (decimal.GetBits(request.Amount)[3] >> 16) & 0xFF;
        if (request.Amount <= 0 ||
            amountScale > 2 ||
            decimal.Round(request.Amount, 2, MidpointRounding.AwayFromZero) != request.Amount)
        {
            throw new PaymentValidationException("amount debe ser positivo con escala máxima de 2.");
        }

        if (request.Currency.Length != 3 ||
            !request.Currency.All(char.IsLetter) ||
            request.Currency != request.Currency.ToUpperInvariant())
        {
            throw new PaymentValidationException("currency debe ser ISO de 3 letras mayúsculas.");
        }
    }

    private static string DetermineVerificationOutcome(
        PaymentAttempt attempt, RecoveryCycleResult cycle)
    {
        if (cycle.RecoveryStatus != "complete")
        {
            return "unverified";
        }

        var approved = cycle.Payments.Where(result => result.Status == "approved").ToList();
        var validApproved = approved.Where(result =>
            result.ExternalReference == attempt.Id &&
            result.AccountId == attempt.AccountId &&
            result.Amount == attempt.Amount &&
            result.Currency == attempt.Currency &&
            result.RefundedAmount == 0).ToList();
        if (validApproved.Count == 1 &&
            approved.Count == 1 &&
            !cycle.Payments.Any(result =>
                (result.Amount != attempt.Amount || result.Currency != attempt.Currency) ||
                result.RefundedAmount is null ||
                result.RefundedAmount > 0))
        {
            return "approved";
        }

        return cycle.Payments.Any(result => result.Status == "pending") &&
            !cycle.Payments.Any(result => result.Status == "approved")
                ? "pending"
                : "unverified";
    }

    private static PaymentAttemptResponse Map(PaymentAttempt attempt)
        => new(
            attempt.Id,
            attempt.ConsumerReference,
            attempt.State,
            attempt.CheckoutUrl,
            attempt.RecoveryStatus,
            attempt.LastVerifiedAt,
            attempt.Payments.Select(MapResult).ToList());

    private static PaymentProviderResultResponse MapResult(PaymentProviderResult result)
        => new(
            result.ProviderPaymentId,
            result.Status,
            result.StatusDetail,
            result.Amount,
            result.RefundedAmount,
            result.Currency,
            result.UpdatedAt);

    private static PaymentProviderResultResponse MapResult(MercadoPagoPayment result)
        => new(
            result.Id,
            result.Status,
            result.StatusDetail,
            result.Amount,
            result.RefundedAmount,
            result.Currency,
            result.UpdatedAt);

    private static CreatePaymentAttemptResponse MapCreate(PaymentAttempt attempt)
        => new(attempt.Id, attempt.State, attempt.CheckoutUrl);

    private static AcknowledgePaymentAttemptResponse MapAcknowledge(PaymentAttempt attempt)
        => new(
            attempt.Id,
            attempt.AcknowledgedProviderPaymentId!,
            attempt.AcknowledgedAt!.Value);
}

public sealed class PaymentConflictException : Exception
{
    public PaymentConflictException(string message) : base(message) { }
}

public sealed class PaymentValidationException : Exception
{
    public PaymentValidationException(string message) : base(message) { }
}
