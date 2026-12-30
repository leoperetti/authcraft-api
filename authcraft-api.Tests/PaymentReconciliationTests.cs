using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Infrastructure.Payments;
using Application.Services;
using Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;

namespace authcraft_api.Tests;

public sealed class PaymentReconciliationTests : IClassFixture<PaymentApiFactory>
{
    private readonly PaymentApiFactory _factory;

    public PaymentReconciliationTests(PaymentApiFactory factory)
    {
        _factory = factory;
        _factory.ResetFakes();
    }

    [Fact]
    public async Task Verify_preserves_multiple_payments_and_returns_unverified_for_incomplete()
    {
        var attempt = _factory.SeedAttempt();
        _factory.MercadoPago.SearchPages = [new([new("p-1"), new("p-2")], 2)];
        _factory.MercadoPago.Payments["p-1"] = Payment(attempt, "p-1", 0);
        _factory.MercadoPago.Payments["p-2"] = Payment(attempt, "p-2", 50);
        _factory.MercadoPago.FailPaymentIds.Add("p-2");
        var body = new { providerPaymentId = "p-1", externalReference = attempt.Id };

        var response = await _factory.CreateServiceClient().PostAsJsonAsync(
            $"/api/payments/attempts/{attempt.Id}/verify", body);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var persisted = _factory.Verifications().Single(
            verification => verification.PaymentAttemptId == attempt.Id);
        Assert.Equal("unverified", persisted.Outcome);
        Assert.Equal("incomplete", persisted.RecoveryStatus);
        Assert.Contains("p-1", persisted.Evidence);
    }

    [Fact]
    public async Task Partial_or_total_refund_is_verified_but_not_approved()
    {
        foreach (var refund in new[] { 50m, 100m })
        {
            var attempt = _factory.SeedAttempt();
            _factory.MercadoPago.SearchPages = [new([new($"refund-{refund}")], 1)];
            _factory.MercadoPago.Payments[$"refund-{refund}"] = Payment(attempt, $"refund-{refund}", refund);

            var response = await _factory.CreateServiceClient().PostAsJsonAsync(
                $"/api/payments/attempts/{attempt.Id}/verify", new { externalReference = attempt.Id });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("unverified", json.RootElement.GetProperty("outcome").GetString());
            Assert.Equal("complete", json.RootElement.GetProperty("recoveryStatus").GetString());
            Assert.Equal(refund, json.RootElement.GetProperty("payments")[0].GetProperty("refundedAmount").GetDecimal());
        }
    }

    [Fact]
    public async Task One_valid_approved_payment_with_zero_refund_verifies_approved()
    {
        var attempt = _factory.SeedAttempt();
        _factory.MercadoPago.SearchPages = [new([new("approved-1")], 1)];
        _factory.MercadoPago.Payments["approved-1"] = Payment(attempt, "approved-1", 0);

        var response = await _factory.CreateServiceClient().PostAsJsonAsync(
            $"/api/payments/attempts/{attempt.Id}/verify", new { externalReference = attempt.Id });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("approved", json.RootElement.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Replacement_preserves_reconciliation_on_the_original_account()
    {
        var attempt = _factory.SeedAttempt();
        var originalAssociation = attempt.SellerAssociationId;
        _factory.SellerValidator.AccountId = "collector-2";
        var admin = _factory.CreateAdminClient("superadmin");
        admin.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        await admin.PutAsJsonAsync(
            $"/api/tenants/{PaymentApiFactory.TenantId}/mercado-pago/account",
            new SaveSellerAccountRequest(
                "collector-2", "new-access-token", "new-webhook-secret", 1));
        _factory.MercadoPago.SearchPages = [new([new("historical-refund")], 1)];
        _factory.MercadoPago.Payments["historical-refund"] = Payment(
            attempt, "historical-refund", 25);

        var response = await _factory.CreateServiceClient().PostAsJsonAsync(
            $"/api/payments/attempts/{attempt.Id}/verify",
            new { externalReference = attempt.Id });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("unverified", json.RootElement.GetProperty("outcome").GetString());
        Assert.Equal(25m, json.RootElement.GetProperty("payments")[0]
            .GetProperty("refundedAmount").GetDecimal());
        Assert.All(_factory.MercadoPago.Connections,
            connection => Assert.Equal(originalAssociation, connection.SellerAssociationId));
        using var scope = _factory.Services.CreateScope();
        var persisted = scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .PaymentProviderResults.Single(result =>
                result.ProviderPaymentId == "historical-refund");
        Assert.Equal(originalAssociation, attempt.SellerAssociationId);
        Assert.Equal(attempt.TenantId, persisted.TenantId);
        Assert.Equal("collector-1", persisted.AccountId);
    }

    [Fact]
    public async Task Foreign_reference_or_account_never_becomes_an_approved_reconciliation()
    {
        var attempt = _factory.SeedAttempt();
        var foreignReference = Guid.NewGuid();
        var foreign = Payment(attempt, "foreign-reference", 0) with
        {
            ExternalReference = foreignReference
        };
        _factory.MercadoPago.SearchPages = [new([new("foreign-reference")], 1)];
        _factory.MercadoPago.Payments["foreign-reference"] = foreign;

        var response = await _factory.CreateServiceClient().PostAsJsonAsync(
            $"/api/payments/attempts/{attempt.Id}/verify",
            new { externalReference = attempt.Id });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("unverified", json.RootElement.GetProperty("outcome").GetString());
        Assert.Equal("incomplete", json.RootElement.GetProperty("recoveryStatus").GetString());
        using var scope = _factory.Services.CreateScope();
        Assert.Empty(scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .PaymentProviderResults.Where(result =>
                result.PaymentAttemptId == attempt.Id));
    }

    private static MercadoPagoPayment Payment(
        Domain.Payments.PaymentAttempt attempt, string id, decimal refund) =>
        new(id, "collector-1", attempt.Id, "approved", "accredited",
            attempt.Amount, refund, attempt.Currency, DateTimeOffset.UtcNow);
}
