using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Services;
using Domain.Payments;
using Infrastructure.Data;
using Infrastructure.Payments;
using Microsoft.Extensions.DependencyInjection;

namespace authcraft_api.Tests;

public sealed class SellerAccountAdministrationTests : IClassFixture<PaymentApiFactory>
{
    private readonly PaymentApiFactory _factory;

    public SellerAccountAdministrationTests(PaymentApiFactory factory)
    {
        _factory = factory;
        _factory.ResetSellerAccountFakes();
        _factory.SeedTenant();
    }

    [Fact]
    public async Task RequiresSuperadminForGetAndPut()
    {
        var anonymous = _factory.CreateClient();
        var member = _factory.CreateAdminClient("member");

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync(Endpoint)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await member.GetAsync(Endpoint)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await member.PutAsJsonAsync(Endpoint, ValidRequest())).StatusCode);
    }

    [Fact]
    public async Task EmptyAccountReturnsOnlyTenantAndServerEnvironment()
    {
        var response = await _factory.CreateAdminClient("superadmin").GetAsync(Endpoint);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(PaymentApiFactory.TenantId, json.RootElement.GetProperty("tenantId").GetInt64());
        Assert.Equal("test", json.RootElement.GetProperty("environment").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("account").ValueKind);
        Assert.DoesNotContain("secret", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreatesAccountWithVerifiedProviderIdentityAndSanitizedResponse()
    {
        var client = _factory.CreateAdminClient("superadmin", "admin-17");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        _factory.SellerValidator.AccountId = "seller-123";

        var response = await client.PutAsJsonAsync(
            Endpoint, ValidRequest(providerAccountId: "seller-123"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("access-token", body, StringComparison.Ordinal);
        Assert.DoesNotContain("webhook-secret", body, StringComparison.Ordinal);
        Assert.DoesNotContain("memory-", body, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(body);
        var account = json.RootElement.GetProperty("account");
        Assert.Equal("seller-123", account.GetProperty("providerAccountId").GetString());
        Assert.Equal("active", account.GetProperty("status").GetString());
        Assert.Equal(1, account.GetProperty("version").GetInt32());
        Assert.Equal("admin-17", (await GetPersistedAsync()).CreatedBy);
    }

    [Fact]
    public async Task TrimsAccidentalWhitespaceFromCredentialsAndProviderId()
    {
        _factory.SellerValidator.AccountId = "seller-trimmed";
        var client = _factory.CreateAdminClient("superadmin");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await client.PutAsJsonAsync(
            Endpoint,
            new SaveSellerAccountRequest(
                " seller-trimmed ",
                " access-token ",
                " webhook-secret ",
                null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("access-token", _factory.SellerValidator.ValidatedTokens.Single());
        var persisted = await GetPersistedAsync();
        Assert.Equal("seller-trimmed", persisted.ProviderAccountId);
    }

    [Fact]
    public async Task RepeatsCompletedOperationByKeyWithoutPreparingAgain()
    {
        var request = ValidRequest(providerAccountId: "seller-repeat");
        _factory.SellerValidator.AccountId = "seller-repeat";
        var key = Guid.NewGuid().ToString();
        var client = _factory.CreateAdminClient("superadmin");
        client.DefaultRequestHeaders.Add("Idempotency-Key", key);

        var first = await client.PutAsJsonAsync(Endpoint, request);
        var repeated = await client.PutAsJsonAsync(Endpoint, request);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(
            JsonDocument.Parse(await first.Content.ReadAsStringAsync()).RootElement
                .GetProperty("account").GetProperty("id").GetGuid(),
            JsonDocument.Parse(await repeated.Content.ReadAsStringAsync()).RootElement
                .GetProperty("account").GetProperty("id").GetGuid());
        Assert.Single(_factory.SellerValidator.ValidatedTokens);
        Assert.Equal(1, _factory.SellerSecretStore.PrepareCount);
    }

    [Fact]
    public async Task SameIdempotencyKeyWithDifferentContentConflicts()
    {
        var key = Guid.NewGuid().ToString();
        var client = _factory.CreateAdminClient("superadmin");
        client.DefaultRequestHeaders.Add("Idempotency-Key", key);
        _factory.SellerValidator.AccountId = "seller-a";
        await client.PutAsJsonAsync(Endpoint, ValidRequest(providerAccountId: "seller-a"));

        var conflict = await client.PutAsJsonAsync(
            Endpoint, ValidRequest(providerAccountId: "seller-a", accessToken: "different-token"));

        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.DoesNotContain("different-token", await conflict.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task StaleExpectedVersionDoesNotReplaceActiveAccount()
    {
        var original = ValidRequest(providerAccountId: "seller-original");
        _factory.SellerValidator.AccountId = "seller-original";
        var firstClient = _factory.CreateAdminClient("superadmin");
        firstClient.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        await firstClient.PutAsJsonAsync(Endpoint, original);

        _factory.SellerValidator.AccountId = "seller-replacement";
        var conflictClient = _factory.CreateAdminClient("superadmin");
        conflictClient.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await conflictClient.PutAsJsonAsync(
            Endpoint, ValidRequest(
                providerAccountId: "seller-replacement",
                expectedVersion: 0));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("seller-original", (await GetPersistedAsync()).ProviderAccountId);
    }

    [Fact]
    public async Task ReplacesAccountAndRetainsThePreviousAssociation()
    {
        _factory.SellerValidator.AccountId = "seller-old";
        var first = _factory.CreateAdminClient("superadmin");
        first.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        await first.PutAsJsonAsync(Endpoint, ValidRequest("seller-old"));
        var original = await GetPersistedAsync();

        _factory.SellerValidator.AccountId = "seller-new";
        var replacement = _factory.CreateAdminClient("superadmin");
        replacement.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await replacement.PutAsJsonAsync(
            Endpoint, ValidRequest("seller-new", expectedVersion: 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var current = await GetPersistedAsync();
        Assert.Equal("seller-new", current.ProviderAccountId);
        Assert.Equal(2, current.Version);
        Assert.NotEqual(original.Id, current.Id);
        using var scope = _factory.Services.CreateScope();
        var retained = scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .SellerAccounts.Single(account => account.Id == original.Id);
        Assert.Equal("retained", retained.Status);
    }

    [Fact]
    public async Task RotatesCredentialsWithoutChangingAccountIdentity()
    {
        _factory.SellerValidator.AccountId = "seller-rotate";
        var first = _factory.CreateAdminClient("superadmin");
        first.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        await first.PutAsJsonAsync(Endpoint, ValidRequest("seller-rotate"));
        var original = await GetPersistedAsync();

        var rotate = _factory.CreateAdminClient("superadmin");
        rotate.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await rotate.PutAsJsonAsync(
            Endpoint, ValidRequest(
                "seller-rotate",
                accessToken: "rotated-access-token",
                expectedVersion: 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await GetPersistedAsync();
        Assert.Equal(original.Id, updated.Id);
        Assert.Equal(2, updated.Version);
        Assert.NotEqual(original.AccessTokenSecretRef, updated.AccessTokenSecretRef);
        Assert.NotEqual(original.WebhookRouteKey, Guid.Empty);
    }

    [Fact]
    public async Task ProviderIdentityMismatchDoesNotActivateOrPrepareSecrets()
    {
        _factory.SellerValidator.AccountId = "seller-other";
        var client = _factory.CreateAdminClient("superadmin");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await client.PutAsJsonAsync(
            Endpoint, ValidRequest(providerAccountId: "seller-requested"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _factory.SellerSecretStore.PrepareCount);
        Assert.Null(await GetPersistedOrDefaultAsync());
    }

    [Fact]
    public async Task SecretStoreFailureReturnsUnavailableWithoutActivating()
    {
        _factory.SellerValidator.AccountId = "seller-store-failure";
        _factory.SellerSecretStore.FailPrepare = true;
        var client = _factory.CreateAdminClient("superadmin");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await client.PutAsJsonAsync(
            Endpoint, ValidRequest(providerAccountId: "seller-store-failure"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("access-token", await response.Content.ReadAsStringAsync());
        Assert.Null(await GetPersistedOrDefaultAsync());
    }

    [Fact]
    public async Task SqlFailureAfterSecretPreparationDoesNotActivateAndCleansSecrets()
    {
        _factory.SellerValidator.AccountId = "seller-sql-failure";
        _factory.FailNextSellerSave = true;
        var client = _factory.CreateAdminClient("superadmin");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await client.PutAsJsonAsync(
            Endpoint, ValidRequest(providerAccountId: "seller-sql-failure"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Null(await GetPersistedOrDefaultAsync());
        Assert.Equal(0, _factory.SellerSecretStore.ActiveSecretCount);
    }

    [Fact]
    public async Task RecordsSanitizedAuditMetadataWithoutCredentials()
    {
        _factory.SellerValidator.AccountId = "seller-audit";
        var client = _factory.CreateAdminClient("superadmin", "17");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await client.PutAsJsonAsync(
            Endpoint, ValidRequest(providerAccountId: "seller-audit"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scope = _factory.Services.CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .AuditLogs.Single(entry => entry.Action == "SellerAccountCreated");
        Assert.Equal(17, audit.ActorId);
        Assert.DoesNotContain("access-token", audit.NewValues ?? string.Empty);
        Assert.DoesNotContain("webhook-secret", audit.NewValues ?? string.Empty);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable)]
    public async Task ProviderValidationFailureUsesSanitizedContractStatus(
        HttpStatusCode providerStatus, HttpStatusCode expectedStatus)
    {
        _factory.SellerValidator.FailureStatus = providerStatus;
        var client = _factory.CreateAdminClient("superadmin");
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await client.PutAsJsonAsync(Endpoint, ValidRequest());

        Assert.Equal(expectedStatus, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("access-token", body);
        Assert.DoesNotContain("Provider failure", body);
    }

    [Fact]
    public async Task MissingTenantAndMalformedIdempotencyKeyAreExplicit()
    {
        var client = _factory.CreateAdminClient("superadmin");
        client.DefaultRequestHeaders.Add("Idempotency-Key", "not-a-guid");
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await client.PutAsJsonAsync(Endpoint, ValidRequest())).StatusCode);

        var missing = _factory.CreateAdminClient("superadmin");
        missing.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await missing.GetAsync("/api/tenants/999999/mercado-pago/account")).StatusCode);
    }

    private async Task<SellerAccount> GetPersistedAsync()
        => await GetPersistedOrDefaultAsync()
            ?? throw new InvalidOperationException("Expected an active seller account.");

    private async Task<SellerAccount?> GetPersistedOrDefaultAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await Task.FromResult(db.SellerAccounts.SingleOrDefault(
            account => account.TenantId == PaymentApiFactory.TenantId
                && account.Environment == "test"
                && account.Status == "active"));
    }

    private static readonly string Endpoint =
        $"/api/tenants/{PaymentApiFactory.TenantId}/mercado-pago/account";

    private static SaveSellerAccountRequest ValidRequest(
        string providerAccountId = "seller-123",
        string accessToken = "access-token",
        int? expectedVersion = null)
        => new(providerAccountId, accessToken, "webhook-secret", expectedVersion);
}
