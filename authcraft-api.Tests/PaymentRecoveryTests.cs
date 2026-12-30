using Application.Services;
using System.Net.Http.Json;
using Domain.Payments;
using Infrastructure.Data;
using Infrastructure.Payments;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

namespace authcraft_api.Tests;

public sealed class PaymentRecoveryTests : IClassFixture<PaymentApiFactory>
{
    private readonly PaymentApiFactory _factory;

    public PaymentRecoveryTests(PaymentApiFactory factory)
    {
        _factory = factory;
        _factory.ResetFakes();
    }

    [Fact]
    public async Task Complete_empty_search_advances_verification_without_closing_attempt()
    {
        var attempt = _factory.SeedAttempt();
        _factory.MercadoPago.SearchPages = [];

        var cycle = await Recover(attempt.Id);

        Assert.Equal("complete", cycle.RecoveryStatus);
        Assert.NotNull(cycle.LastVerifiedAt);
        Assert.Equal("open", cycle.State);
        Assert.Empty(cycle.Payments);
    }

    [Fact]
    public async Task Pagination_deduplicates_boundaries_and_verifies_all_resources()
    {
        var attempt = _factory.SeedAttempt();
        _factory.MercadoPago.SearchPages =
        [
            new([new MercadoPagoPaymentSummary("late-1")], 3),
            new([new MercadoPagoPaymentSummary("late-1"), new MercadoPagoPaymentSummary("late-2")], 3)
        ];
        _factory.MercadoPago.Payments["late-1"] = ValidPayment(attempt, "late-1");
        _factory.MercadoPago.Payments["late-2"] = ValidPayment(attempt, "late-2") with { Status = "pending" };

        var cycle = await Recover(attempt.Id);

        Assert.Equal("complete", cycle.RecoveryStatus);
        Assert.Equal(2, cycle.Payments.Count);
        Assert.Equal(2, _factory.MercadoPago.PaymentQueries.Count(id => id is "late-1" or "late-2"));
    }

    [Fact]
    public async Task Discrepant_or_missing_refunded_amount_is_partial_and_preserves_last_verified()
    {
        var attempt = _factory.SeedAttempt();
        _factory.MercadoPago.SearchPages = [new([new("payment-2")], 1)];
        _factory.MercadoPago.Payments["payment-2"] = ValidPayment(attempt, "payment-2");
        var firstComplete = await Recover(attempt.Id);
        Assert.Equal("complete", firstComplete.RecoveryStatus);
        var lastVerified = firstComplete.LastVerifiedAt;

        _factory.MercadoPago.Payments["missing"] = ValidPayment(attempt, "missing");
        _factory.MercadoPago.SearchPages = [new([new("missing")], 1)];
        _factory.MercadoPago.FailPaymentIds.Add("missing");
        var partial = await Recover(attempt.Id);

        Assert.Equal("incomplete", partial.RecoveryStatus);
        Assert.Equal(lastVerified, partial.LastVerifiedAt);
    }

    [Fact]
    public async Task Retry_backoff_and_acknowledged_daily_schedule_are_persisted()
    {
        var attempt = _factory.SeedAttempt();
        var worker = _factory.Services.GetRequiredService<PaymentRecoveryWorker>();
        var now = DateTimeOffset.UtcNow;
        var failure = worker.ScheduleAfterFailure(attempt, 0, null, now);
        var acknowledged = attempt with { AcknowledgedAt = now, NextRecoveryAt = null };
        var schedule = worker.ScheduleNext(acknowledged, now);

        Assert.InRange(failure - now, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(36));
        Assert.Equal(TimeSpan.FromHours(24), schedule - now);
    }

    [Fact]
    public async Task Provider_retry_after_overrides_the_fifteen_minute_cap()
    {
        var attempt = _factory.SeedAttempt();
        var worker = _factory.Services.GetRequiredService<PaymentRecoveryWorker>();
        var now = DateTimeOffset.UtcNow;

        var scheduled = worker.ScheduleAfterFailure(
            attempt, 5, TimeSpan.FromMinutes(30), now);

        Assert.Equal(TimeSpan.FromMinutes(30), scheduled - now);
    }

    [Fact]
    public async Task Replacement_recovers_with_the_attempts_original_account_and_return_url()
    {
        var attempt = _factory.SeedAttempt();
        var originalAssociation = attempt.SellerAssociationId;
        _factory.SellerValidator.AccountId = "collector-2";
        var admin = _factory.CreateAdminClient("superadmin");
        admin.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var replaced = await admin.PutAsJsonAsync(
            $"/api/tenants/{PaymentApiFactory.TenantId}/mercado-pago/account",
            new SaveSellerAccountRequest(
                "collector-2", "second-access-token", "second-webhook-secret", 1));
        Assert.Equal(System.Net.HttpStatusCode.OK, replaced.StatusCode);
        _factory.MercadoPago.SearchPages = [new([new("historical-1")], 1)];
        _factory.MercadoPago.Payments["historical-1"] = ValidPayment(attempt, "historical-1");

        var cycle = await Recover(attempt.Id);

        Assert.Equal("complete", cycle.RecoveryStatus);
        var connections = _factory.MercadoPago.Connections
            .Where(item => item.AccessToken == "seller-access-token")
            .ToList();
        Assert.NotEmpty(connections);
        var connection = connections[0];
        Assert.All(connections, item =>
            Assert.Equal("seller-access-token", item.AccessToken));
        Assert.Equal(originalAssociation, connection.SellerAssociationId);
        Assert.Equal("seller-access-token", connection.AccessToken);
        Assert.Equal("https://seller-return.test/payments", connection.ReturnUrl);
    }

    [Fact]
    public async Task Missing_historical_secret_fails_without_falling_back_to_replacement()
    {
        var attempt = _factory.SeedAttempt();
        var original = _factory.ActiveSeller();
        _factory.SellerSecretStore.Revoke(new SellerAccountSecretReferences(
            original.AccessTokenSecretRef,
            original.WebhookSecretRef));
        _factory.SellerValidator.AccountId = "collector-2";
        var admin = _factory.CreateAdminClient("superadmin");
        admin.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        await admin.PutAsJsonAsync(
            $"/api/tenants/{PaymentApiFactory.TenantId}/mercado-pago/account",
            new SaveSellerAccountRequest(
                "collector-2", "second-access-token", "second-webhook-secret", 1));

        await Assert.ThrowsAsync<SellerAccountSecretStoreException>(
            () => Recover(attempt.Id));
        Assert.Empty(_factory.MercadoPago.PaymentQueries);
        Assert.Empty(_factory.MercadoPago.Connections);
    }

    private async Task<RecoveryCycleResult> Recover(Guid attemptId)
    {
        using var scope = _factory.Services.CreateScope();
        var worker = scope.ServiceProvider.GetRequiredService<PaymentRecoveryWorker>();
        return await worker.RecoverAttemptAsync(PaymentApiFactory.TenantId, attemptId, force: true);
    }

    private static MercadoPagoPayment ValidPayment(Domain.Payments.PaymentAttempt attempt, string id) =>
        new(id, "collector-1", attempt.Id, "approved", "accredited", attempt.Amount, 0m, attempt.Currency, DateTimeOffset.UtcNow);
}
