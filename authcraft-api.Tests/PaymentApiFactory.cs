using Domain.Entities;
using Application.Services;
using Domain.Payments;
using Infrastructure.Data;
using Infrastructure.Payments;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Authentication;
using System.Net.Http.Headers;

namespace authcraft_api.Tests;

public sealed class PaymentApiFactory : WebApplicationFactory<Program>
{
    public const long TenantId = 42;
    public const string WebhookSecret = "webhook-secret-test-0123456789";
    public FakeMercadoPagoClient MercadoPago { get; } = new();
    public FakeSellerAccountValidator SellerValidator { get; } = new();
    public InMemorySellerAccountSecretStore SellerSecretStore { get; } = new();
    public bool FailNextSellerSave { get; set; }
    private readonly string _databaseName = Guid.NewGuid().ToString();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("DatabaseConnectionString", "Server=unused;Database=unused");
        builder.UseSetting("Testing:AllowInMemoryDatabase", "true");
        builder.UseSetting("Jwt:Key", "integration-tests-signing-key-0123456789-abcdef");
        builder.UseSetting("SuperadminBootstrap:Enabled", "false");
        builder.UseSetting("MercadoPago:Enabled", "true");
        builder.UseSetting("MercadoPago:AccessToken", "test-access-token");
        builder.UseSetting("MercadoPago:ServiceSecret", "service-secret-at-least-32-characters");
        builder.UseSetting("MercadoPago:AccountId", "collector-1");
        builder.UseSetting("MercadoPago:Environment", "test");
        builder.UseSetting("MercadoPago:TenantId", TenantId.ToString());
        builder.UseSetting("MercadoPago:ReturnUrl", "https://cekide.test/payments/return");
        builder.UseSetting("MercadoPago:NotificationUrl", "https://authcraft.test/api/payments/mercadopago/webhook");
        builder.UseSetting("MercadoPago:ServiceIdentities:0:Subject", "seller-service");
        builder.UseSetting("MercadoPago:ServiceIdentities:0:Secret", "service-secret-at-least-32-characters");
        builder.UseSetting("MercadoPago:ServiceIdentities:0:TenantId", TenantId.ToString());
        builder.UseSetting("MercadoPago:ServiceIdentities:0:Environment", "test");
        builder.UseSetting("MercadoPago:ServiceIdentities:1:Subject", "other-service");
        builder.UseSetting("MercadoPago:ServiceIdentities:1:Secret", "other-service-secret-at-least-32-characters");
        builder.UseSetting("MercadoPago:ServiceIdentities:1:TenantId", "43");
        builder.UseSetting("MercadoPago:ServiceIdentities:1:Environment", "test");

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            foreach (var descriptor in services
                .Where(service => service.ServiceType.IsGenericType &&
                    service.ServiceType.GetGenericArguments().SequenceEqual(new[] { typeof(AppDbContext) }) &&
                    service.ServiceType.Name.StartsWith("IDbContextOptionsConfiguration"))
                .ToList())
            {
                services.Remove(descriptor);
            }
            services.AddDbContext<AppDbContext>(
                options => options.UseInMemoryDatabase(_databaseName));
            services.RemoveAll<IMercadoPagoClient>();
            services.AddSingleton<IMercadoPagoClient>(MercadoPago);
            services.RemoveAll<MercadoPagoAccountValidator.IValidator>();
            services.AddSingleton<MercadoPagoAccountValidator.IValidator>(SellerValidator);
            services.RemoveAll<SellerAccountSecretStore.IStore>();
            services.AddSingleton<SellerAccountSecretStore.IStore>(SellerSecretStore);
            services.RemoveAll<SellerAccountAdministrationOptions>();
            services.RemoveAll<global::Infrastructure.Data.IUnitOfWork>();
            services.AddScoped<global::Infrastructure.Data.IUnitOfWork>(provider =>
                new FailingSellerUnitOfWork(
                    provider.GetRequiredService<AppDbContext>(),
                    () => FailNextSellerSave,
                    () => FailNextSellerSave = false));
            services.AddSingleton(new SellerAccountAdministrationOptions
            {
                ReturnUrls = new Dictionary<string, Dictionary<string, string>>
                {
                    [TenantId.ToString()] = new()
                    {
                        ["test"] = "https://cekide.test/payments/return"
                    }
                }
            });
            services.AddAuthentication().AddScheme<
                AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.Scheme, _ => { });
            services.Configure<AuthenticationOptions>(options =>
            {
                options.DefaultAuthenticateScheme = TestAuthHandler.Scheme;
                options.DefaultChallengeScheme = TestAuthHandler.Scheme;
                options.DefaultForbidScheme = TestAuthHandler.Scheme;
            });
            services.RemoveAll<IHostedService>();
        });
    }

    public HttpClient CreateServiceClient()
        => CreateServiceClient("service-secret-at-least-32-characters");

    public HttpClient CreateServiceClient(string secret)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(
            authcraft_api.Authentication.PaymentServiceAuthenticationHandler.HeaderName,
            secret);
        return client;
    }

    public HttpClient CreateAdminClient(string role, string subject = "admin-test")
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.RolesHeader, role);
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubjectHeader, subject);
        return client;
    }

    public void SeedTenant()
        => SeedTenant(TenantId);

    public void SeedTenant(long tenantId)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!db.Tenants.Any(tenant => tenant.Id == tenantId))
        {
            db.Tenants.Add(new Tenant
            {
                Id = tenantId,
                ClientId = $"seller-tenant-{tenantId}",
                Slug = $"seller-tenant-{tenantId}",
                Name = $"Seller tenant {tenantId}",
                Status = "active"
            });
            db.SaveChanges();
        }
    }

    public void SeedActiveSeller(
        long tenantId = TenantId,
        string environment = "test",
        string providerAccountId = "collector-1",
        string accessToken = "seller-access-token",
        string webhookSecret = "seller-webhook-secret")
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (db.SellerAccounts.Any(account =>
                account.TenantId == tenantId &&
                account.Environment == environment &&
                account.Status == "active"))
        {
            return;
        }
        var secrets = SellerSecretStore.PrepareAsync(
            Guid.NewGuid(), environment, accessToken, webhookSecret)
            .GetAwaiter().GetResult();
        var now = DateTimeOffset.UtcNow;
        var seller = new SellerAccount
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Environment = environment,
            ProviderAccountId = providerAccountId,
            Status = "active",
            CreatedAt = now,
            CreatedBy = "test",
            AccessTokenSecretRef = secrets.AccessTokenReference,
            WebhookSecretRef = secrets.WebhookSecretReference,
            WebhookRouteKey = Guid.NewGuid(),
            ReturnUrl = "https://seller-return.test/payments",
            Version = 1,
            UpdatedAt = now
        };
        db.SellerAccounts.Add(seller);
        db.SaveChanges();
        SellerSecretStore.MarkReferenced(secrets);
    }

    public SellerAccount ActiveSeller(long tenantId = TenantId)
    {
        using var scope = Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .SellerAccounts.AsNoTracking()
            .Single(account => account.TenantId == tenantId &&
                account.Environment == "test" &&
                account.Status == "active");
    }

    public void ResetSellerAccountFakes()
    {
        SellerValidator.Reset();
        SellerSecretStore.Reset();
        FailNextSellerSave = false;
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.SellerAccountOperations.RemoveRange(db.SellerAccountOperations);
        db.SellerAccountSecretVersions.RemoveRange(db.SellerAccountSecretVersions);
        db.SellerAccounts.RemoveRange(db.SellerAccounts);
        db.AuditLogs.RemoveRange(db.AuditLogs);
        db.SaveChanges();
    }

    public PaymentAttempt SeedAttempt(long tenantId = TenantId)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTimeOffset.UtcNow;
        var attempt = new PaymentAttempt
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ConsumerReference = Guid.NewGuid(),
            Amount = 100,
            Currency = "ARS",
            Environment = "test",
            AccountId = "collector-1",
            SellerAssociationId = db.SellerAccounts
                .Where(account => account.TenantId == tenantId &&
                    account.Environment == "test" &&
                    account.Status == "active")
                .Select(account => (Guid?)account.Id)
                .SingleOrDefault(),
            State = "open",
            CreatedAt = now,
            UpdatedAt = now,
            RecoveryStatus = "incomplete",
            NextRecoveryAt = now
        };
        db.PaymentAttempts.Add(attempt);
        db.SaveChanges();
        return attempt;
    }

    public async Task SaveProviderResult(PaymentProviderResult result)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.PaymentProviderResults.Add(result);
        await db.SaveChangesAsync();
    }

    public int NotificationCount()
    {
        using var scope = Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .PaymentNotifications.Count();
    }

    public IReadOnlyList<PaymentNotification> PaymentNotifications()
    {
        using var scope = Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .PaymentNotifications.AsNoTracking().ToList();
    }

    public IReadOnlyList<PaymentVerification> Verifications()
    {
        using var scope = Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .PaymentVerifications.AsNoTracking().ToList();
    }

    public void ResetFakes()
    {
        MercadoPago.Reset();
        SellerValidator.Reset();
        SellerSecretStore.Reset();
        FailNextSellerSave = false;
        using (var scope = Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.PaymentProviderResults.RemoveRange(db.PaymentProviderResults);
            db.PaymentNotifications.RemoveRange(db.PaymentNotifications);
            db.PaymentVerifications.RemoveRange(db.PaymentVerifications);
            db.PaymentAttempts.RemoveRange(db.PaymentAttempts);
            db.SellerAccountOperations.RemoveRange(db.SellerAccountOperations);
            db.SellerAccountSecretVersions.RemoveRange(db.SellerAccountSecretVersions);
            db.SellerAccounts.RemoveRange(db.SellerAccounts);
            db.AuditLogs.RemoveRange(db.AuditLogs);
            db.SaveChanges();
        }
        SeedTenant();
        SeedActiveSeller();
    }
}

public sealed class FakeMercadoPagoClient : IMercadoPagoClient
{
    public List<Guid> CreatedAttempts { get; } = [];
    public List<MercadoPagoPreference> CreatedPreferences { get; } = [];
    public List<MercadoPagoConnection> Connections { get; } = [];
    public Func<Guid, CancellationToken, Task<MercadoPagoPreference>>? OnCreate { get; set; }
    public List<MercadoPagoSearchPage> SearchPages { get; set; } = [];
    public Dictionary<string, MercadoPagoPayment> Payments { get; } = new(StringComparer.Ordinal);
    public HashSet<string> FailPaymentIds { get; } = new(StringComparer.Ordinal);
    public List<string> PaymentQueries { get; } = [];
    private int _searchPageIndex;

    public async Task<MercadoPagoPreference> CreatePreferenceAsync(
        Guid attemptId, decimal amount, string currency, CancellationToken cancellationToken = default)
    {
        CreatedAttempts.Add(attemptId);
        var preference = OnCreate is null
            ? new MercadoPagoPreference($"pref-{attemptId}", $"https://checkout.test/{attemptId}")
            : await OnCreate(attemptId, cancellationToken);
        CreatedPreferences.Add(preference);
        return preference;
    }

    public async Task<MercadoPagoPreference> CreatePreferenceAsync(
        MercadoPagoConnection connection,
        Guid attemptId,
        decimal amount,
        string currency,
        CancellationToken cancellationToken = default)
    {
        Connections.Add(connection);
        return await CreatePreferenceAsync(
            attemptId, amount, currency, cancellationToken);
    }

    public Task<MercadoPagoSearchPage> SearchAsync(
        Guid externalReference,
        DateTimeOffset begin,
        DateTimeOffset end,
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (offset == 0)
        {
            _searchPageIndex = 0;
        }
        var pageIndex = _searchPageIndex++;
        var page = pageIndex < SearchPages.Count
            ? SearchPages[pageIndex]
            : new MercadoPagoSearchPage([], SearchPages.Sum(item => item.Results.Count));
        return Task.FromResult(page);
    }

    public Task<MercadoPagoSearchPage> SearchAsync(
        MercadoPagoConnection connection,
        Guid externalReference,
        DateTimeOffset begin,
        DateTimeOffset end,
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        Connections.Add(connection);
        return SearchAsync(externalReference, begin, end, offset, limit, cancellationToken);
    }

    public Task<MercadoPagoPayment> GetPaymentAsync(
        string paymentId, CancellationToken cancellationToken = default)
    {
        PaymentQueries.Add(paymentId);
        if (FailPaymentIds.Contains(paymentId) ||
            !Payments.TryGetValue(paymentId, out var payment))
        {
            throw new HttpRequestException($"No se pudo consultar {paymentId}.");
        }

        return Task.FromResult(payment);
    }

    public Task<MercadoPagoPayment> GetPaymentAsync(
        MercadoPagoConnection connection,
        string paymentId,
        CancellationToken cancellationToken = default)
    {
        Connections.Add(connection);
        return GetPaymentAsync(paymentId, cancellationToken);
    }

    public void Reset()
    {
        CreatedAttempts.Clear();
        CreatedPreferences.Clear();
        OnCreate = null;
        SearchPages = [];
        Payments.Clear();
        FailPaymentIds.Clear();
        PaymentQueries.Clear();
        Connections.Clear();
        _searchPageIndex = 0;
    }
}

public sealed class FakeSellerAccountValidator : MercadoPagoAccountValidator.IValidator
{
    public string AccountId { get; set; } = "seller-123";
    public List<string> ValidatedTokens { get; } = [];
    public System.Net.HttpStatusCode? FailureStatus { get; set; }

    public Task<string> GetAccountIdAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        ValidatedTokens.Add(accessToken);
        if (FailureStatus is not null)
        {
            throw new MercadoPagoProviderException(
                "Provider failure.", FailureStatus);
        }
        return Task.FromResult(AccountId);
    }

    public void Reset()
    {
        AccountId = "seller-123";
        ValidatedTokens.Clear();
        FailureStatus = null;
    }
}

public sealed class FailingSellerUnitOfWork(
    AppDbContext context,
    Func<bool> shouldFail,
    Action clearFailure) : global::Infrastructure.Data.IUnitOfWork
{
    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        if (!shouldFail())
        {
            return await context.SaveChangesAsync(cancellationToken);
        }
        clearFailure();
        throw new DbUpdateException("Synthetic seller transaction failure.");
    }

    public Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default)
        => operation(cancellationToken);
}
