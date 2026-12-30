using System.Collections.Concurrent;
using System.Text.Json;
using Domain.Payments;
using Infrastructure.Repositories.Payments;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Payments;

public sealed record RecoveryCycleResult(
    string RecoveryStatus,
    DateTimeOffset? LastVerifiedAt,
    string State,
    IReadOnlyList<MercadoPagoPayment> Payments,
    string? Error,
    bool ProviderFailed = false,
    TimeSpan? RetryAfter = null);

public sealed class PaymentRecoveryWorker
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> AttemptLocks = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> AccountLocks = new();
    private readonly IPaymentAttemptRepository _attemptRepository;
    private readonly IPaymentProviderResultRepository _resultRepository;
    private readonly IMercadoPagoClient _client;
    private readonly MercadoPagoOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PaymentRecoveryWorker> _logger;
    private readonly SellerAccountCredentialResolver _sellerCredentials;

    public PaymentRecoveryWorker(
        IPaymentAttemptRepository attemptRepository,
        IPaymentProviderResultRepository resultRepository,
        IMercadoPagoClient client,
        MercadoPagoOptions options,
        TimeProvider timeProvider,
        ILogger<PaymentRecoveryWorker> logger,
        SellerAccountCredentialResolver sellerCredentials)
    {
        _attemptRepository = attemptRepository;
        _resultRepository = resultRepository;
        _client = client;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
        _sellerCredentials = sellerCredentials;
    }

    public async Task<RecoveryCycleResult> RecoverAttemptAsync(
        long tenantId,
        Guid attemptId,
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        var attemptLock = AttemptLocks.GetOrAdd(attemptId, _ => new SemaphoreSlim(1, 1));
        await attemptLock.WaitAsync(cancellationToken);
        try
        {
            var attempt = await _attemptRepository.GetAsync(tenantId, attemptId, cancellationToken)
                ?? throw new InvalidOperationException($"No existe el intento {attemptId}.");
            var now = _timeProvider.GetUtcNow();
            if (!force && attempt.NextRecoveryAt > now)
            {
                return ToResult(attempt, attempt.Payments.Select(ToProviderPayment).ToList());
            }
            var connection = await ResolveConnectionAsync(attempt, cancellationToken);

            var incomplete = attempt with
            {
                RecoveryStatus = "incomplete",
                UpdatedAt = now
            };
            await _attemptRepository.UpdateAsync(incomplete, cancellationToken);

            var accountLock = AccountLocks.GetOrAdd(
                $"{attempt.Environment}:{attempt.AccountId}", _ => new SemaphoreSlim(1, 1));
            await accountLock.WaitAsync(cancellationToken);
            try
            {
                var payments = attempt.Payments.Select(ToProviderPayment).ToList();
                var paymentIds = new HashSet<string>(
                    payments.Select(payment => payment.Id), StringComparer.Ordinal);
                var successfulCalls = 0;
                var providerFailed = false;
                TimeSpan? providerRetryAfter = null;
                var errors = new List<string>();
                var intervalStart = attempt.CreatedAt;
                var earliestAllowed = now.AddMonths(-12);
                var completeCoverage = true;
                if (intervalStart < earliestAllowed)
                {
                    intervalStart = earliestAllowed;
                    completeCoverage = false;
                    errors.Add("La búsqueda requerida excede el horizonte recuperable de doce meses.");
                }

                try
                {
                    var discovered = await SearchWindowAsync(
                        attempt, connection, intervalStart, now, errors, cancellationToken);
                    successfulCalls++;
                    foreach (var paymentId in discovered)
                    {
                        paymentIds.Add(paymentId);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    providerFailed = true;
                    providerRetryAfter = exception is MercadoPagoProviderException providerException
                        ? providerException.RetryAfter
                        : null;
                    errors.Add(exception.Message);
                }

                var verified = new List<MercadoPagoPayment>();
                foreach (var paymentId in paymentIds)
                {
                    try
                    {
                        var payment = await _client.GetPaymentAsync(
                            connection, paymentId, cancellationToken);
                        successfulCalls++;
                        if (TryValidateAndPersist(attempt, payment, out var validationError))
                        {
                            await PersistResultAsync(attempt, payment, "verified", cancellationToken);
                            verified.Add(payment);
                        }
                        else
                        {
                            verified.Add(payment);
                            errors.Add(validationError!);
                            if (payment.ExternalReference == attempt.Id)
                            {
                                await PersistResultAsync(attempt, payment, validationError!, cancellationToken);
                            }
                        }
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        providerFailed = true;
                        if (exception is MercadoPagoProviderException providerException &&
                            providerException.RetryAfter > providerRetryAfter)
                        {
                            providerRetryAfter = providerException.RetryAfter;
                        }
                        errors.Add($"{paymentId}: {exception.Message}");
                        var stale = attempt.Payments.FirstOrDefault(
                            result => result.ProviderPaymentId == paymentId);
                        if (stale is not null)
                        {
                            verified.Add(ToProviderPayment(stale));
                        }
                    }
                }

                var persistedResults = await _resultRepository.ListAsync(attempt.Id, cancellationToken);
                var finalPayments = persistedResults.Select(ToProviderPayment).ToList();
                var status = successfulCalls == 0
                    ? "failed"
                    : completeCoverage && errors.Count == 0
                        ? "complete"
                        : "incomplete";
                var finishedAt = _timeProvider.GetUtcNow();
                var state = DetermineState(attempt, finalPayments, status);
                var warnings = new List<string>();
                if (attempt.NextRecoveryAt.HasValue &&
                    finishedAt - attempt.NextRecoveryAt.Value >= TimeSpan.FromMinutes(15))
                {
                    warnings.Add("Recuperación vencida por más de 15 minutos.");
                    _logger.LogWarning(
                        "El intento {PaymentAttemptId} excedió 15 minutos desde la recuperación programada.",
                        attempt.Id);
                }

                var coverageEndsAt = attempt.CreatedAt.AddMonths(12);
                if (coverageEndsAt - finishedAt <= TimeSpan.FromDays(30))
                {
                    warnings.Add("Cobertura de búsqueda próxima o fuera del horizonte de doce meses.");
                    _logger.LogWarning(
                        "El intento {PaymentAttemptId} está próximo o fuera del horizonte de recuperación.",
                        attempt.Id);
                }

                var nextRecoveryAt = status == "complete"
                    ? ScheduleNext(attempt, finishedAt)
                    : ScheduleAfterFailure(
                        attempt, attempt.ConsecutiveFailures, providerRetryAfter, finishedAt);
                var completed = attempt with
                {
                    State = state,
                    RecoveryStatus = status,
                    LastVerifiedAt = status == "complete"
                        ? finishedAt
                        : attempt.LastVerifiedAt,
                    UpdatedAt = finishedAt,
                    NextRecoveryAt = nextRecoveryAt,
                    FailureStartedAt = status == "complete"
                        ? null
                        : attempt.FailureStartedAt ?? finishedAt,
                    ConsecutiveFailures = status == "complete"
                        ? 0
                        : attempt.ConsecutiveFailures + 1,
                    LastCoverageError = errors.Concat(warnings).Distinct().Count() == 0
                        ? null
                        : string.Join(Environment.NewLine, errors.Concat(warnings).Distinct())
                };
                await _attemptRepository.UpdateAsync(completed, cancellationToken);

                return new RecoveryCycleResult(
                    status,
                    completed.LastVerifiedAt,
                    state,
                    finalPayments,
                    completed.LastCoverageError,
                    providerFailed,
                    providerRetryAfter);
            }
            finally
            {
                accountLock.Release();
            }
        }
        finally
        {
            attemptLock.Release();
        }
    }

    public DateTimeOffset ScheduleNext(PaymentAttempt attempt, DateTimeOffset now)
    {
        if (attempt.AcknowledgedAt.HasValue)
        {
            return now.AddHours(24);
        }

        return now < attempt.CreatedAt.AddMinutes(15)
            ? now.AddSeconds(30)
            : now.AddMinutes(5);
    }

    public DateTimeOffset ScheduleAfterFailure(
        PaymentAttempt attempt,
        int failureIndex,
        TimeSpan? retryAfter,
        DateTimeOffset now)
    {
        var delaySeconds = 30d * Math.Pow(2, Math.Clamp(failureIndex, 0, 6));
        var jitteredSeconds = delaySeconds * (1 + Random.Shared.NextDouble() * 0.2);
        var delay = TimeSpan.FromSeconds(Math.Min(900, jitteredSeconds));
        if (retryAfter.HasValue && retryAfter.Value > delay)
        {
            delay = retryAfter.Value;
        }

        return now.Add(delay);
    }

    private async Task<IReadOnlyList<string>> SearchWindowAsync(
        PaymentAttempt attempt,
        MercadoPagoConnection connection,
        DateTimeOffset begin,
        DateTimeOffset end,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        var identifiers = new HashSet<string>(StringComparer.Ordinal);
        var window = end - begin;
        if (window <= TimeSpan.Zero)
        {
            return identifiers.ToList();
        }

        if (window >= TimeSpan.FromDays(365))
        {
            var midpoint = begin.AddTicks(window.Ticks / 2);
            identifiers.UnionWith(await SearchWindowAsync(
                attempt, connection, begin, midpoint, errors, cancellationToken));
            identifiers.UnionWith(await SearchWindowAsync(
                attempt, connection, midpoint, end, errors, cancellationToken));
            return identifiers.ToList();
        }

        var offset = 0;
        int? total = null;
        var pageSize = Math.Clamp(_options.SearchPageSize, 1, 1000);
        while (total is null || offset < total)
        {
            var page = await _client.SearchAsync(
                connection, attempt.Id, begin, end, offset, pageSize, cancellationToken);
            total = page.Total;
            if (page.Total >= _options.PreventiveSearchLimit)
            {
                if (end - begin <= TimeSpan.FromSeconds(1))
                {
                    errors.Add(
                        "La ventana mínima alcanza el techo preventivo de búsqueda.");
                    return identifiers.ToList();
                }

                var midpoint = begin.AddTicks((end - begin).Ticks / 2);
                identifiers.UnionWith(await SearchWindowAsync(
                    attempt, connection, begin, midpoint, errors, cancellationToken));
                identifiers.UnionWith(await SearchWindowAsync(
                    attempt, connection, midpoint, end, errors, cancellationToken));
                return identifiers.ToList();
            }

            foreach (var result in page.Results)
            {
                identifiers.Add(result.Id);
            }

            if (page.Results.Count == 0)
            {
                if (offset < page.Total)
                {
                    throw new MercadoPagoProviderException(
                        "La búsqueda devolvió una página vacía antes del total esperado.");
                }

                break;
            }

            offset += page.Results.Count;
        }

        return identifiers.ToList();
    }

    private async Task<MercadoPagoConnection> ResolveConnectionAsync(
        PaymentAttempt attempt, CancellationToken cancellationToken)
    {
        if (!attempt.SellerAssociationId.HasValue)
        {
            throw new MercadoPagoProviderException(
                "El intento no tiene una asociación histórica de vendedor.",
                System.Net.HttpStatusCode.ServiceUnavailable);
        }

        var resolved = await _sellerCredentials.ResolveAsync(
            attempt.TenantId,
            attempt.Environment,
            attempt.SellerAssociationId.Value,
            cancellationToken);
        if (resolved.AssociationId != attempt.SellerAssociationId.Value ||
            !string.Equals(resolved.Connection.AccountId, attempt.AccountId,
                StringComparison.Ordinal))
        {
            throw new MercadoPagoProviderException(
                "La asociación histórica no coincide con el intento.",
                System.Net.HttpStatusCode.ServiceUnavailable);
        }

        return resolved.Connection;
    }

    private bool TryValidateAndPersist(
        PaymentAttempt attempt,
        MercadoPagoPayment payment,
        out string? validationError)
    {
        var errors = new List<string>();
        if (payment.ExternalReference != attempt.Id)
        {
            errors.Add("referencia externa discrepante");
        }
        if (!string.Equals(payment.AccountId, attempt.AccountId, StringComparison.Ordinal))
        {
            errors.Add("cuenta receptora discrepante");
        }
        if (payment.Amount != attempt.Amount)
        {
            errors.Add("importe discrepante");
        }
        if (!string.Equals(payment.Currency, attempt.Currency, StringComparison.Ordinal))
        {
            errors.Add("moneda discrepante");
        }
        if (payment.RefundedAmount is null)
        {
            errors.Add("monto reembolsado no verificado");
        }
        else if (payment.RefundedAmount < 0 || payment.RefundedAmount > payment.Amount)
        {
            errors.Add("monto reembolsado inválido");
        }

        validationError = errors.Count == 0 ? null : string.Join(", ", errors);
        return validationError is null;
    }

    private async Task PersistResultAsync(
        PaymentAttempt attempt,
        MercadoPagoPayment payment,
        string evidence,
        CancellationToken cancellationToken)
    {
        if (payment.RefundedAmount < 0 || payment.RefundedAmount > payment.Amount)
        {
            throw new MercadoPagoProviderException(
                "El proveedor devolvió un monto reembolsado inválido.");
        }

        await _resultRepository.UpsertAsync(new PaymentProviderResult
        {
            Id = Guid.NewGuid(),
            PaymentAttemptId = attempt.Id,
            TenantId = attempt.TenantId,
            AccountId = payment.AccountId,
            Environment = attempt.Environment,
            ProviderPaymentId = payment.Id,
            Status = payment.Status,
            StatusDetail = payment.StatusDetail,
            Amount = payment.Amount,
            RefundedAmount = payment.RefundedAmount,
            Currency = payment.Currency,
            UpdatedAt = payment.UpdatedAt,
            VerifiedAt = _timeProvider.GetUtcNow(),
            VerificationEvidence = evidence
        }, cancellationToken);
    }

    private static string DetermineState(
        PaymentAttempt attempt, IReadOnlyList<MercadoPagoPayment> payments, string recoveryStatus)
    {
        if (recoveryStatus != "complete")
        {
            return attempt.State;
        }

        var approved = payments
            .Where(payment =>
                payment.Status == "approved" &&
                payment.ExternalReference == attempt.Id &&
                payment.AccountId == attempt.AccountId &&
                payment.Amount == attempt.Amount &&
                payment.Currency == attempt.Currency)
            .ToList();
        if (approved.Any(payment => payment.RefundedAmount is null or > 0) ||
            approved.Count > 1 ||
            payments.Any(payment =>
                payment.ExternalReference != attempt.Id ||
                payment.AccountId != attempt.AccountId ||
                payment.Amount != attempt.Amount ||
                payment.Currency != attempt.Currency ||
                payment.RefundedAmount is > 0))
        {
            return "review";
        }

        return approved.Count == 1 ? "approved" : attempt.State == "creation_unknown" ? "creation_unknown" : "open";
    }

    private static MercadoPagoPayment ToProviderPayment(PaymentProviderResult result)
        => new(
            result.ProviderPaymentId,
            result.AccountId,
            result.PaymentAttemptId,
            result.Status,
            result.StatusDetail,
            result.Amount,
            result.RefundedAmount,
            result.Currency,
            result.UpdatedAt);

    private static RecoveryCycleResult ToResult(
        PaymentAttempt attempt, IReadOnlyList<MercadoPagoPayment> payments)
        => new(
            attempt.RecoveryStatus,
            attempt.LastVerifiedAt,
            attempt.State,
            payments,
            attempt.LastCoverageError);

}

public sealed class PaymentRecoveryBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PaymentRecoveryBackgroundService> _logger;

    public PaymentRecoveryBackgroundService(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<PaymentRecoveryBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var timer = new PeriodicTimer(TimeSpan.FromSeconds(10), _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                using var scope = _scopeFactory.CreateScope();
                var webhookProcessor =
                    scope.ServiceProvider.GetRequiredService<MercadoPagoWebhookProcessor>();
                await webhookProcessor.ProcessPendingAsync(stoppingToken);
                var attempts = scope.ServiceProvider.GetRequiredService<IPaymentAttemptRepository>();
                var worker = scope.ServiceProvider.GetRequiredService<PaymentRecoveryWorker>();
                var due = await attempts.ListDueAsync(
                    _timeProvider.GetUtcNow(), 25, stoppingToken);
                foreach (var attempt in due)
                {
                    try
                    {
                        await worker.RecoverAttemptAsync(
                            attempt.TenantId, attempt.Id, cancellationToken: stoppingToken);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        _logger.LogError(
                            exception,
                            "No se pudo recuperar el intento de pago {PaymentAttemptId}.",
                            attempt.Id);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
