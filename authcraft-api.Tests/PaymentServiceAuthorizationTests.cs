using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.Payments;

namespace authcraft_api.Tests;

public sealed class PaymentServiceAuthorizationTests : IClassFixture<PaymentApiFactory>
{
    private readonly PaymentApiFactory _factory;

    public PaymentServiceAuthorizationTests(PaymentApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Separate_service_identities_cannot_access_another_tenants_attempts()
    {
        _factory.SeedTenant(43);
        _factory.SeedActiveSeller(43, providerAccountId: "collector-2");
        var secondClient = _factory.CreateServiceClient(
            "other-service-secret-at-least-32-characters");
        var created = await secondClient.PostAsJsonAsync(
            "/api/payments/attempts",
            new CreatePaymentAttemptRequest(Guid.NewGuid(), 100, "ARS"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = JsonDocument.Parse(await created.Content.ReadAsStringAsync())
            .RootElement.GetProperty("attemptId").GetGuid();

        var crossTenantGet = await _factory.CreateServiceClient()
            .GetAsync($"/api/payments/attempts/{id}");

        Assert.Equal(HttpStatusCode.NotFound, crossTenantGet.StatusCode);
    }

    [Fact]
    public async Task Missing_or_invalid_service_secret_is_rejected()
    {
        var anonymous = _factory.CreateClient();
        var invalid = _factory.CreateClient();
        invalid.DefaultRequestHeaders.Add("X-Payment-Service-Key", "wrong-secret");

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/api/payments/attempts/" + Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await invalid.GetAsync("/api/payments/attempts/" + Guid.NewGuid())).StatusCode);
    }

    [Fact]
    public async Task Service_identity_cannot_read_an_attempt_from_another_tenant()
    {
        var client = _factory.CreateServiceClient();
        var foreign = _factory.SeedAttempt(tenantId: 99);

        var response = await client.GetAsync($"/api/payments/attempts/{foreign.Id}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
