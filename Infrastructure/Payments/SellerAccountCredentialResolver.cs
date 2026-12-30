using Domain.Payments;
using Infrastructure.Repositories.Payments;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Payments;

public sealed class SellerAccountCredentialResolver
{
    private readonly SellerAccountRepository.IRepository _repository;
    private readonly SellerAccountSecretStore.IStore _secretStore;
    private readonly MercadoPagoOptions _options;
    private readonly SellerAccountSecretVersionRepository.IRepository _secretVersions;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SellerAccountCredentialResolver> _logger;

    public SellerAccountCredentialResolver(
        SellerAccountRepository.IRepository repository,
        SellerAccountSecretStore.IStore secretStore,
        MercadoPagoOptions options,
        SellerAccountSecretVersionRepository.IRepository secretVersions,
        TimeProvider timeProvider,
        ILogger<SellerAccountCredentialResolver> logger)
    {
        _repository = repository;
        _secretStore = secretStore;
        _options = options;
        _secretVersions = secretVersions;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<(MercadoPagoConnection Connection, Guid AssociationId)> ResolveActiveAsync(
        long tenantId, string environment, CancellationToken cancellationToken = default)
    {
        var account = await _repository.GetActiveAsync(
            tenantId, environment, cancellationToken)
            ?? throw new MercadoPagoProviderException(
                "El tenant no tiene una cuenta vendedora activa.",
                System.Net.HttpStatusCode.ServiceUnavailable);
        return await ResolveAsync(tenantId, environment, account.Id, cancellationToken);
    }

    public async Task<(MercadoPagoConnection Connection, Guid AssociationId)> ResolveAsync(
        long tenantId,
        string environment,
        Guid associationId,
        CancellationToken cancellationToken = default)
    {
        var account = await _repository.GetByIdAsync(
            tenantId, environment, associationId, cancellationToken)
            ?? throw new MercadoPagoProviderException(
                "La asociación histórica de la cuenta no está disponible.",
                System.Net.HttpStatusCode.ServiceUnavailable);
        var secrets = await _secretStore.ReadAsync(new SellerAccountSecretReferences(
            account.AccessTokenSecretRef,
            account.WebhookSecretRef), cancellationToken);
        var notificationUrl = BuildNotificationUrl(account.WebhookRouteKey);
        return (
            new MercadoPagoConnection(
                account.Id,
                account.TenantId,
                secrets.AccessToken,
                secrets.WebhookSecret,
                account.ProviderAccountId,
                account.ReturnUrl,
                notificationUrl),
            account.Id);
    }

    public async Task<(MercadoPagoConnection Connection, Guid AssociationId, IReadOnlyList<string> WebhookSecrets)> ResolveByRouteAsync(
        Guid routeKey, string environment, CancellationToken cancellationToken = default)
    {
        var account = await _repository.GetByWebhookRouteAsync(
            routeKey, environment, cancellationToken)
            ?? throw new MercadoPagoProviderException(
                "La ruta de notificación no corresponde a una cuenta conocida.",
                System.Net.HttpStatusCode.NotFound);
        var resolved = await ResolveAsync(
            account.TenantId, environment, account.Id, cancellationToken);
        return (
            resolved.Connection,
            resolved.AssociationId,
            await ResolveWebhookSecretsAsync(account, resolved.Connection, cancellationToken));
    }

    public async Task<(MercadoPagoConnection Connection, Guid AssociationId)>
        ResolveLegacyAsync(
            long tenantId,
            string environment,
            string providerAccountId,
            CancellationToken cancellationToken = default)
    {
        var account = await _repository.GetByProviderAccountAsync(
            tenantId, environment, providerAccountId, cancellationToken)
            ?? throw new MercadoPagoProviderException(
                "No existe una asociación inequívoca para el webhook legado.",
                System.Net.HttpStatusCode.ServiceUnavailable);
        return await ResolveAsync(
            account.TenantId, environment, account.Id, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> ResolveLegacyWebhookSecretsAsync(
        MercadoPagoConnection connection,
        CancellationToken cancellationToken = default)
    {
        var account = await _repository.GetByIdAsync(
            connection.TenantId,
            _options.Environment,
            connection.SellerAssociationId,
            cancellationToken);
        if (account is null)
        {
            return [connection.WebhookSecret];
        }
        return await ResolveWebhookSecretsAsync(account, connection, cancellationToken);
    }

    private string BuildNotificationUrl(Guid routeKey)
    {
        if (!Uri.TryCreate(_options.NotificationUrl, UriKind.Absolute, out var notificationUri) ||
            notificationUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new MercadoPagoProviderException(
                "La URL de notificación no es una URL HTTPS aprobada.",
                System.Net.HttpStatusCode.ServiceUnavailable);
        }

        var basePath = notificationUri.AbsolutePath.TrimEnd('/');
        return $"{notificationUri.Scheme}://{notificationUri.Authority}{basePath}/{routeKey:D}";
    }

    private async Task<IReadOnlyList<string>> ResolveWebhookSecretsAsync(
        SellerAccount account,
        MercadoPagoConnection connection,
        CancellationToken cancellationToken)
    {
        var versions = await _secretVersions.ListValidAsync(
            account.Id, _timeProvider.GetUtcNow(), cancellationToken);
        var references = versions
            .Select(version => version.WebhookSecretReference)
            .Where(reference => reference != account.WebhookSecretRef)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var secrets = new List<string> { connection.WebhookSecret };
        foreach (var reference in references)
        {
            try
            {
                secrets.Add(await _secretStore.ReadWebhookSecretAsync(
                    reference, cancellationToken));
            }
            catch (SellerAccountSecretStoreException exception)
            {
                _logger.LogWarning(
                    exception,
                    "Historical webhook secret unavailable for seller association {SellerAssociationId}.",
                    account.Id);
            }
        }
        return secrets.Distinct(StringComparer.Ordinal).ToList();
    }
}
