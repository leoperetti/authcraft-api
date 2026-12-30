using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Services;
using Domain.Payments;
using Infrastructure.Payments;
using Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;

namespace authcraft_api.Tests;

public sealed class PaymentAttemptsTests : IClassFixture<PaymentApiFactory>
{
    private readonly PaymentApiFactory _factory;

    public PaymentAttemptsTests(PaymentApiFactory factory)
    {
        _factory = factory;
        _factory.ResetFakes();
    }

    [Fact]
    public async Task Creates_once_and_reuses_the_logical_request_with_camel_case_json()
    {
        var request = ValidRequest();
        var client = _factory.CreateServiceClient();

        var created = await client.PostAsJsonAsync("/api/payments/attempts", request);
        var repeated = await client.PostAsJsonAsync("/api/payments/attempts", request);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        using var firstJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        using var secondJson = JsonDocument.Parse(await repeated.Content.ReadAsStringAsync());
        Assert.True(firstJson.RootElement.TryGetProperty("attemptId", out _));
        Assert.True(firstJson.RootElement.TryGetProperty("checkoutUrl", out _));
        Assert.False(firstJson.RootElement.TryGetProperty("AttemptId", out _));
        Assert.Equal(
            firstJson.RootElement.GetProperty("attemptId").GetGuid(),
            secondJson.RootElement.GetProperty("attemptId").GetGuid());
        Assert.Single(_factory.MercadoPago.CreatedPreferences);
        Assert.Equal("seller-access-token", _factory.MercadoPago.Connections.Single().AccessToken);
        Assert.Equal("collector-1", _factory.MercadoPago.Connections.Single().AccountId);
        Assert.Equal(
            "https://seller-return.test/payments",
            _factory.MercadoPago.Connections.Single().ReturnUrl);
        var persisted = await GetAttemptService().GetAsync(
            PaymentApiFactory.TenantId,
            firstJson.RootElement.GetProperty("attemptId").GetGuid());
        Assert.NotNull(persisted?.SellerAssociationId);
    }

    [Fact]
    public async Task Missing_active_seller_account_fails_without_creating_a_preference()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.SellerAccounts.RemoveRange(db.SellerAccounts);
        db.SaveChanges();

        var response = await _factory.CreateServiceClient()
            .PostAsJsonAsync("/api/payments/attempts", ValidRequest());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Empty(_factory.MercadoPago.CreatedPreferences);
    }

    [Fact]
    public async Task Replacement_only_affects_new_attempts_and_preserves_the_historical_association()
    {
        var firstRequest = ValidRequest();
        var serviceClient = _factory.CreateServiceClient();
        var first = await serviceClient.PostAsJsonAsync(
            "/api/payments/attempts", firstRequest);
        var firstId = JsonDocument.Parse(await first.Content.ReadAsStringAsync())
            .RootElement.GetProperty("attemptId").GetGuid();
        var historical = await GetAttemptService()
            .GetAsync(PaymentApiFactory.TenantId, firstId);

        _factory.SellerValidator.AccountId = "collector-2";
        var admin = _factory.CreateAdminClient("superadmin");
        admin.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var replacement = await admin.PutAsJsonAsync(
            $"/api/tenants/{PaymentApiFactory.TenantId}/mercado-pago/account",
            new SaveSellerAccountRequest(
                "collector-2", "second-access-token", "second-webhook-secret", 1));
        Assert.Equal(HttpStatusCode.OK, replacement.StatusCode);

        var repeated = await serviceClient.PostAsJsonAsync(
            "/api/payments/attempts", firstRequest);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        var second = await serviceClient.PostAsJsonAsync(
            "/api/payments/attempts", ValidRequest());
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var secondId = JsonDocument.Parse(await second.Content.ReadAsStringAsync())
            .RootElement.GetProperty("attemptId").GetGuid();
        var afterReplacement = await GetAttemptService()
            .GetAsync(PaymentApiFactory.TenantId, firstId);
        var current = await GetAttemptService()
            .GetAsync(PaymentApiFactory.TenantId, secondId);

        Assert.Equal(historical!.SellerAssociationId, afterReplacement!.SellerAssociationId);
        Assert.NotEqual(historical.SellerAssociationId, current!.SellerAssociationId);
        Assert.Equal("collector-1", historical.AccountId);
        Assert.Equal("collector-2", current.AccountId);
        Assert.Equal(
            new[] { "seller-access-token", "second-access-token" },
            _factory.MercadoPago.Connections.Select(connection => connection.AccessToken));
    }

    [Fact]
    public async Task In_flight_creation_returns_creating_without_a_second_preference()
    {
        var completion = new TaskCompletionSource<MercadoPagoPreference>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _factory.MercadoPago.OnCreate = (_, _) => completion.Task;
        var request = ValidRequest();
        var client = _factory.CreateServiceClient();

        var first = client.PostAsJsonAsync("/api/payments/attempts", request);
        await WaitForCreateAsync();
        var creating = await client.PostAsJsonAsync("/api/payments/attempts", request);
        Assert.Equal(HttpStatusCode.OK, creating.StatusCode);
        using var creatingJson = JsonDocument.Parse(
            await creating.Content.ReadAsStringAsync());
        Assert.Equal("creating", creatingJson.RootElement.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null,
            creatingJson.RootElement.GetProperty("checkoutUrl").ValueKind);

        completion.SetResult(new MercadoPagoPreference(
            "preference-1", "https://checkout.test/preference-1"));
        Assert.Equal(HttpStatusCode.Created, (await first).StatusCode);
        Assert.Single(_factory.MercadoPago.CreatedAttempts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100.001)]
    public async Task Invalid_amounts_are_rejected(decimal amount)
    {
        var request = ValidRequest() with { Amount = amount };

        var response = await _factory.CreateServiceClient()
            .PostAsJsonAsync("/api/payments/attempts", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Same_reference_with_different_data_conflicts()
    {
        var request = ValidRequest();
        var client = _factory.CreateServiceClient();
        await client.PostAsJsonAsync("/api/payments/attempts", request);

        var response = await client.PostAsJsonAsync(
            "/api/payments/attempts",
            request with { Amount = request.Amount + 1 });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Creating_and_creation_unknown_are_reported_without_parallel_creation()
    {
        _factory.MercadoPago.OnCreate = static (_, _) =>
            Task.FromException<MercadoPagoPreference>(
                new TimeoutException("provider response lost"));
        var request = ValidRequest();
        var client = _factory.CreateServiceClient();

        var first = await client.PostAsJsonAsync("/api/payments/attempts", request);
        var repeated = await client.PostAsJsonAsync("/api/payments/attempts", request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        using var body = JsonDocument.Parse(await repeated.Content.ReadAsStringAsync());
        Assert.Equal("creation_unknown", body.RootElement.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("checkoutUrl").ValueKind);
        Assert.Single(_factory.MercadoPago.CreatedAttempts);
    }

    [Fact]
    public async Task Acknowledge_is_idempotent_and_does_not_change_financial_state()
    {
        var create = await _factory.CreateServiceClient()
            .PostAsJsonAsync("/api/payments/attempts", ValidRequest());
        var document = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var attemptId = document.RootElement.GetProperty("attemptId").GetGuid();
        var attempt = await GetAttemptService().GetAsync(PaymentApiFactory.TenantId, attemptId);
        var result = new PaymentProviderResult
        {
            Id = Guid.NewGuid(),
            PaymentAttemptId = attemptId,
            AccountId = "collector-1",
            Environment = "test",
            ProviderPaymentId = "payment-1",
            Status = "approved",
            Amount = attempt!.Amount,
            Currency = attempt.Currency,
            RefundedAmount = 0,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        await _factory.SaveProviderResult(result);
        var request = new { consumerReference = attempt.ConsumerReference, providerPaymentId = result.ProviderPaymentId };

        var first = await _factory.CreateServiceClient().PostAsJsonAsync(
            $"/api/payments/attempts/{attemptId}/acknowledge", request);
        var second = await _factory.CreateServiceClient().PostAsJsonAsync(
            $"/api/payments/attempts/{attemptId}/acknowledge", request);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        var persisted = await GetAttemptService().GetAsync(PaymentApiFactory.TenantId, attemptId);
        Assert.Equal("open", persisted!.State);
    }

    private static CreatePaymentAttemptRequest ValidRequest() => new(
        Guid.NewGuid(), 100m, "ARS");

    private PaymentAttemptService GetAttemptService()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<PaymentAttemptService>();
    }

    private async Task WaitForCreateAsync()
    {
        for (var attempt = 0; attempt < 100 &&
             _factory.MercadoPago.CreatedAttempts.Count == 0; attempt++)
        {
            await Task.Delay(10);
        }

        Assert.NotEmpty(_factory.MercadoPago.CreatedAttempts);
    }
}
