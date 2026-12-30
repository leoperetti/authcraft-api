using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Infrastructure.Payments;
using Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace authcraft_api.Tests;

public sealed class MercadoPagoWebhookTests : IClassFixture<PaymentApiFactory>
{
    private readonly PaymentApiFactory _factory;

    public MercadoPagoWebhookTests(PaymentApiFactory factory)
    {
        _factory = factory;
        _factory.ResetFakes();
    }

    [Fact]
    public async Task Invalid_signature_is_rejected_without_persistence()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/payments/mercadopago/webhook");
        request.Content = JsonContent.Create(new { type = "payment", data = new { id = "100" } });
        request.Headers.Add("x-request-id", "request-1");
        request.Headers.Add("x-signature", "ts=1,v1=invalid");

        var initialNotifications = _factory.NotificationCount();
        var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(initialNotifications, _factory.NotificationCount());
    }

    [Fact]
    public async Task Valid_duplicate_notification_is_acknowledged_only_after_durable_write()
    {
        var body = """{"type":"payment","data":{"id":"101"}}""";
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signature = MercadoPagoWebhookSignature.Compute(
            "seller-webhook-secret", "101", "request-2", timestamp);
        var initialNotifications = _factory.NotificationCount();

        var first = await SendAsync(body, timestamp, signature, "request-2");
        var second = await SendAsync(body, timestamp, signature, "request-2");

        Assert.Contains(first.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Created });
        Assert.Contains(second.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Created });
        Assert.Equal(initialNotifications + 1, _factory.NotificationCount());
    }

    [Fact]
    public async Task Valid_notification_is_queried_and_linked_durably_before_completion()
    {
        var attempt = _factory.SeedAttempt();
        _factory.MercadoPago.Payments["102"] = new MercadoPagoPayment(
            "102", "collector-1", attempt.Id, "approved", "accredited",
            attempt.Amount, 0, attempt.Currency, DateTimeOffset.UtcNow);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signature = MercadoPagoWebhookSignature.Compute(
            PaymentApiFactory.WebhookSecret, "102", "request-3", timestamp);
        await SendScopedAsync(
            """{"type":"payment","data":{"id":"102"}}""",
            timestamp, signature, "request-3");

        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<MercadoPagoWebhookProcessor>()
            .ProcessPendingAsync();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var persistedNotification = await db.PaymentNotifications
            .SingleAsync(notification => notification.DeliveryId == "request-3");
        Assert.Equal("processed", persistedNotification.ProcessingStatus);
        Assert.Equal(attempt.Id, persistedNotification.PaymentAttemptId);
        Assert.Equal("102", persistedNotification.ProviderPaymentId);
        Assert.True(db.PaymentProviderResults.Any(
            result => result.PaymentAttemptId == attempt.Id &&
                      result.ProviderPaymentId == "102"));
    }

    [Fact]
    public async Task Seller_route_rejects_signature_from_another_association()
    {
        var seller = _factory.ActiveSeller();
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signature = MercadoPagoWebhookSignature.Compute(
            PaymentApiFactory.WebhookSecret, "103", "request-foreign", timestamp);

        var response = await SendScopedAsync(
            """{"type":"payment","data":{"id":"103"}}""",
            timestamp, signature, "request-foreign",
            seller.WebhookRouteKey);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain(_factory.MercadoPago.PaymentQueries, query => query == "103");
    }

    [Fact]
    public void Signature_diagnostics_distinguish_expiration_and_mismatch()
    {
        var timestamp = DateTimeOffset.UtcNow
            .AddMinutes(-15)
            .ToUnixTimeSeconds()
            .ToString();
        var signature = MercadoPagoWebhookSignature.Compute(
            "secret", "payment", "request", timestamp);

        Assert.Equal(
            "expired_timestamp",
            MercadoPagoWebhookSignature.Diagnose(
                "secret", "payment", "request", $"ts={timestamp},v1={signature}",
                TimeSpan.FromMinutes(10), DateTimeOffset.UtcNow));
        Assert.Equal(
            "signature_mismatch",
            MercadoPagoWebhookSignature.Diagnose(
                "different-secret", "payment", "request",
                $"ts={DateTimeOffset.UtcNow.ToUnixTimeSeconds()},v1=invalid",
                TimeSpan.FromMinutes(10), DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Signature_supports_manifest_without_request_id()
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signature = MercadoPagoWebhookSignature.Compute(
                "secret", "ABC123", null, timestamp);

        Assert.True(MercadoPagoWebhookSignature.Verify(
                "secret", "abc123", "transport-request-id",
                $"ts={timestamp},v1={signature}",
                TimeSpan.FromMinutes(10),
                DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Seller_route_uses_signed_query_data_id_for_payment_reference()
    {
        var seller = _factory.ActiveSeller();
        var attempt = _factory.SeedAttempt();
        _factory.MercadoPago.Payments["196993044545"] = new MercadoPagoPayment(
            "196993044545", seller.ProviderAccountId, attempt.Id,
            "approved", "accredited", attempt.Amount, 0, attempt.Currency,
            DateTimeOffset.UtcNow);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var requestId = "query-resource-id";
        var signature = MercadoPagoWebhookSignature.Compute(
            "seller-webhook-secret", "196993044545", requestId, timestamp);
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/payments/mercadopago/webhook/{seller.WebhookRouteKey}?data.id=196993044545");
        request.Content = JsonContent.Create(new
        {
            type = "payment",
            data = new { id = "different-body-id" }
        });
        request.Headers.Add("x-request-id", requestId);
        request.Headers.Add(
            "x-signature", $"ts={timestamp},v1={signature}");

        var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(
            _factory.PaymentNotifications(),
            notification => notification.ProviderPaymentId == "196993044545");
    }

    [Fact]
    public async Task Unknown_seller_route_is_not_authenticated_or_persisted()
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signature = MercadoPagoWebhookSignature.Compute(
            "seller-webhook-secret", "104", "unknown-route", timestamp);

        var response = await SendScopedAsync(
            """{"type":"payment","data":{"id":"104"}}""",
            timestamp, signature, "unknown-route", Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain(_factory.PaymentNotifications(), item =>
            item.DeliveryId == "unknown-route");
    }

    [Fact]
    public async Task Same_account_rotation_accepts_signature_from_previous_version_during_transition()
    {
        var seller = _factory.ActiveSeller();
        var previousSignatureTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var previousSignature = MercadoPagoWebhookSignature.Compute(
            "seller-webhook-secret", "105", "old-signature", previousSignatureTime);
        _factory.SellerValidator.AccountId = seller.ProviderAccountId;
        var admin = _factory.CreateAdminClient("superadmin");
        admin.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var rotation = await admin.PutAsJsonAsync(
            $"/api/tenants/{PaymentApiFactory.TenantId}/mercado-pago/account",
            new SaveSellerAccountRequest(
                seller.ProviderAccountId,
                "rotated-access-token",
                "rotated-webhook-secret",
                1));
        Assert.Equal(HttpStatusCode.OK, rotation.StatusCode);

        var response = await SendScopedAsync(
            """{"type":"payment","data":{"id":"105"}}""",
            previousSignatureTime,
            previousSignature,
            "old-signature",
            seller.WebhookRouteKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Late_webhook_after_replacement_uses_the_original_association()
    {
        var attempt = _factory.SeedAttempt();
        var original = _factory.ActiveSeller();
        _factory.SellerValidator.AccountId = "collector-2";
        var admin = _factory.CreateAdminClient("superadmin");
        admin.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        await admin.PutAsJsonAsync(
            $"/api/tenants/{PaymentApiFactory.TenantId}/mercado-pago/account",
            new SaveSellerAccountRequest(
                "collector-2", "second-access-token", "second-webhook-secret", 1));
        _factory.MercadoPago.Payments["106"] = new MercadoPagoPayment(
            "106", original.ProviderAccountId, attempt.Id, "approved", "accredited",
            attempt.Amount, 0, attempt.Currency, DateTimeOffset.UtcNow);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signature = MercadoPagoWebhookSignature.Compute(
            "seller-webhook-secret", "106", "late-old", timestamp);

        var received = await SendScopedAsync(
            """{"type":"payment","data":{"id":"106"}}""",
            timestamp, signature, "late-old", original.WebhookRouteKey);
        Assert.Equal(HttpStatusCode.OK, received.StatusCode);
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<MercadoPagoWebhookProcessor>()
            .ProcessPendingAsync();
        var notification = scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .PaymentNotifications.Single(item => item.DeliveryId == "late-old");
        Assert.Equal(original.Id, notification.SellerAssociationId);
        Assert.Equal(attempt.Id, notification.PaymentAttemptId);
        Assert.Equal(original.Id, _factory.MercadoPago.Connections.Single().SellerAssociationId);
    }

    [Fact]
    public async Task Expired_previous_signature_is_rejected_after_the_transition()
    {
        var seller = _factory.ActiveSeller();
        _factory.SellerValidator.AccountId = seller.ProviderAccountId;
        var admin = _factory.CreateAdminClient("superadmin");
        admin.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        await admin.PutAsJsonAsync(
            $"/api/tenants/{PaymentApiFactory.TenantId}/mercado-pago/account",
            new SaveSellerAccountRequest(
                seller.ProviderAccountId,
                "rotated-access-token",
                "rotated-webhook-secret",
                1));
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var expired = db.SellerAccountSecretVersions.Single(version =>
                version.SellerAssociationId == seller.Id &&
                version.ValidUntil != null);
            db.Entry(expired).CurrentValues.SetValues(expired with
            {
                ValidFrom = DateTimeOffset.UtcNow.AddMinutes(-2),
                ValidUntil = DateTimeOffset.UtcNow.AddMinutes(-1)
            });
            db.SaveChanges();
        }
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var oldSignature = MercadoPagoWebhookSignature.Compute(
            "seller-webhook-secret", "107", "expired-old", timestamp);

        var response = await SendScopedAsync(
            """{"type":"payment","data":{"id":"107"}}""",
            timestamp, oldSignature, "expired-old", seller.WebhookRouteKey);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Missing_historical_transition_secret_does_not_block_current_signature()
    {
        var seller = _factory.ActiveSeller();
        _factory.SellerValidator.AccountId = seller.ProviderAccountId;
        var admin = _factory.CreateAdminClient("superadmin");
        admin.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        await admin.PutAsJsonAsync(
            $"/api/tenants/{PaymentApiFactory.TenantId}/mercado-pago/account",
            new SaveSellerAccountRequest(
                seller.ProviderAccountId,
                "rotated-access-token",
                "rotated-webhook-secret",
                1));
        _factory.SellerSecretStore.Revoke(new SellerAccountSecretReferences(
            seller.AccessTokenSecretRef,
            seller.WebhookSecretRef));
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var currentSignature = MercadoPagoWebhookSignature.Compute(
            "rotated-webhook-secret", "107-current", "current-signature", timestamp);

        var response = await SendScopedAsync(
            """{"type":"payment","data":{"id":"107-current"}}""",
            timestamp,
            currentSignature,
            "current-signature",
            seller.WebhookRouteKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Webhook_route_cannot_credit_an_attempt_from_another_tenant()
    {
        _factory.SeedTenant(43);
        _factory.SeedActiveSeller(
            43,
            providerAccountId: "collector-2",
            accessToken: "tenant-2-access-token",
            webhookSecret: "tenant-2-webhook-secret");
        var attempt = _factory.SeedAttempt();
        var second = _factory.ActiveSeller(43);
        _factory.MercadoPago.Payments["108"] = new MercadoPagoPayment(
            "108", "collector-2", attempt.Id, "approved", "accredited",
            attempt.Amount, 0, attempt.Currency, DateTimeOffset.UtcNow);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signature = MercadoPagoWebhookSignature.Compute(
            "tenant-2-webhook-secret", "108", "tenant-cross", timestamp);

        var received = await SendScopedAsync(
            """{"type":"payment","data":{"id":"108"}}""",
            timestamp, signature, "tenant-cross", second.WebhookRouteKey);
        Assert.Equal(HttpStatusCode.OK, received.StatusCode);
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<MercadoPagoWebhookProcessor>()
            .ProcessPendingAsync();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(db.PaymentProviderResults.Where(result =>
            result.PaymentAttemptId == attempt.Id));
        Assert.Equal("pending", db.PaymentNotifications
            .Single(notification => notification.DeliveryId == "tenant-cross")
            .ProcessingStatus);
    }

    private Task<HttpResponseMessage> SendAsync(
        string body, string timestamp, string signature, string requestId)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/payments/mercadopago/webhook");
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.Add("x-request-id", requestId);
        request.Headers.Add("x-signature", $"ts={timestamp},v1={signature}");
        return _factory.CreateClient().SendAsync(request);
    }

    private Task<HttpResponseMessage> SendScopedAsync(
        string body, string timestamp, string signature, string requestId, Guid? routeKey = null)
    {
        routeKey ??= _factory.ActiveSeller().WebhookRouteKey;
        var scopedSignature = MercadoPagoWebhookSignature.Compute(
            "seller-webhook-secret", "102", requestId, timestamp);
        var actualSignature = signature == MercadoPagoWebhookSignature.Compute(
            PaymentApiFactory.WebhookSecret, "102", requestId, timestamp)
            ? scopedSignature
            : signature;
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/payments/mercadopago/webhook/{routeKey}");
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.Add("x-request-id", requestId);
        request.Headers.Add("x-signature", $"ts={timestamp},v1={actualSignature}");
        return _factory.CreateClient().SendAsync(request);
    }
}
