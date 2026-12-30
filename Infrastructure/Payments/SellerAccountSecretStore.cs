using System.Collections.Concurrent;
using System.Security.Cryptography;
using Azure;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Payments;

public sealed record SellerAccountSecretReferences(
    string AccessTokenReference,
    string WebhookSecretReference);

public sealed record SellerAccountSecrets(string AccessToken, string WebhookSecret);

public sealed class SellerAccountSecretStoreException : Exception
{
    public SellerAccountSecretStoreException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

public sealed class SellerAccountSecretStore : SellerAccountSecretStore.IStore
{
    public interface IStore
    {
        Task<SellerAccountSecretReferences> PrepareAsync(
            Guid operationId,
            string environment,
            string accessToken,
            string webhookSecret,
            CancellationToken cancellationToken = default);
        Task<SellerAccountSecrets> ReadAsync(
            SellerAccountSecretReferences references,
            CancellationToken cancellationToken = default);
        Task<string> ReadWebhookSecretAsync(
            string reference,
            CancellationToken cancellationToken = default);
        Task DeleteOrphanAsync(
            SellerAccountSecretReferences references,
            CancellationToken cancellationToken = default);
        Task DeleteOrphansForOperationAsync(
            Guid operationId,
            CancellationToken cancellationToken = default);
    }

    private readonly SecretClient _client;

    public SellerAccountSecretStore(SecretClient client)
    {
        _client = client;
    }

    public async Task<SellerAccountSecretReferences> PrepareAsync(
        Guid operationId,
        string environment,
        string accessToken,
        string webhookSecret,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var accessName = Name(operationId, environment, "access");
            var webhookName = Name(operationId, environment, "webhook");
            var access = await _client.SetSecretAsync(
                new KeyVaultSecret(accessName, accessToken), cancellationToken);
            var webhook = await _client.SetSecretAsync(
                new KeyVaultSecret(webhookName, webhookSecret), cancellationToken);
            return new SellerAccountSecretReferences(
                Reference(access.Value),
                Reference(webhook.Value));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new SellerAccountSecretStoreException(
                "No se pudieron preparar las credenciales en el almacén seguro.", exception);
        }
    }

    public async Task<SellerAccountSecrets> ReadAsync(
        SellerAccountSecretReferences references,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var (accessName, accessVersion) = ParseReference(references.AccessTokenReference);
            var (webhookName, webhookVersion) = ParseReference(references.WebhookSecretReference);
            var access = await _client.GetSecretAsync(accessName, accessVersion, cancellationToken);
            var webhook = await _client.GetSecretAsync(webhookName, webhookVersion, cancellationToken);
            return new SellerAccountSecrets(access.Value.Value, webhook.Value.Value);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new SellerAccountSecretStoreException(
                "No se pudieron leer las credenciales desde el almacén seguro.", exception);
        }
    }

    public async Task<string> ReadWebhookSecretAsync(
        string reference,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var (name, version) = ParseReference(reference);
            var secret = await _client.GetSecretAsync(name, version, cancellationToken);
            return secret.Value.Value;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new SellerAccountSecretStoreException(
                "No se pudo leer la versión de firma del webhook.", exception);
        }
    }

    public async Task DeleteOrphanAsync(
        SellerAccountSecretReferences references,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await DeleteAsync(ParseReference(references.AccessTokenReference).Name, cancellationToken);
            await DeleteAsync(ParseReference(references.WebhookSecretReference).Name, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new SellerAccountSecretStoreException(
                "No se pudieron reconciliar credenciales preparadas.", exception);
        }
    }

    public async Task DeleteOrphansForOperationAsync(
        Guid operationId, CancellationToken cancellationToken = default)
    {
        var prefix = $"seller-{operationId:N}-";
        try
        {
            await foreach (var secret in _client.GetPropertiesOfSecretsAsync(cancellationToken))
            {
                if (secret.Name.StartsWith(prefix, StringComparison.Ordinal))
                {
                    await DeleteAsync(secret.Name, cancellationToken);
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new SellerAccountSecretStoreException(
                "No se pudieron reconciliar credenciales huérfanas.", exception);
        }
    }

    public static SellerAccountSecretStore.IStore ForConfiguration(
        IConfiguration configuration, string environmentName)
    {
        if (environmentName == "Development")
        {
            var directory = configuration["SellerAccounts:LocalSecretDirectory"];
            if (string.IsNullOrWhiteSpace(directory))
            {
                directory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AuthCraft",
                    "seller-secrets-development");
            }
            return new LocalProtectedSellerAccountSecretStore(directory);
        }
        if (environmentName == "Testing")
        {
            return new InMemorySellerAccountSecretStore();
        }

        var vaultName = configuration["KeyVault:Name"];
        if (string.IsNullOrWhiteSpace(vaultName))
        {
            throw new InvalidOperationException(
                "KeyVault:Name es obligatorio para almacenar credenciales de vendedores.");
        }

        return new SellerAccountSecretStore(new SecretClient(
            new Uri($"https://{vaultName}.vault.azure.net/"),
            new DefaultAzureCredential()));
    }

    private async Task DeleteAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            var deletion = await _client.StartDeleteSecretAsync(name, cancellationToken);
            await deletion.WaitForCompletionAsync(cancellationToken);
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
        }
    }

    private static string Name(Guid operationId, string environment, string kind)
        => $"seller-{operationId:N}-{NormalizeEnvironment(environment)}-{kind}";

    private static string NormalizeEnvironment(string environment)
    {
        return environment is "test" or "production"
            ? environment
            : throw new ArgumentException("Entorno de vendedor inválido.", nameof(environment));
    }

    private static string Reference(KeyVaultSecret secret)
        => $"{secret.Name}/{secret.Properties.Version}";

    private static (string Name, string Version) ParseReference(string reference)
    {
        var separator = reference.LastIndexOf('/');
        if (separator <= 0 || separator == reference.Length - 1)
        {
            throw new SellerAccountSecretStoreException("La referencia de credencial no es válida.");
        }

        return (reference[..separator], reference[(separator + 1)..]);
    }
}

public sealed class LocalProtectedSellerAccountSecretStore(
    string directory) : SellerAccountSecretStore.IStore
{
    public LocalProtectedSellerAccountSecretStore Initialize()
    {
        Directory.CreateDirectory(directory);
        return this;
    }

    public Task<SellerAccountSecretReferences> PrepareAsync(
        Guid operationId,
        string environment,
        string accessToken,
        string webhookSecret,
        CancellationToken cancellationToken = default)
    {
        if (environment is not ("test" or "production"))
        {
            throw new SellerAccountSecretStoreException(
                "El entorno de credenciales no es válido.");
        }

        Directory.CreateDirectory(directory);
        var accessReference = Write(
            operationId, environment, "access", accessToken);
        try
        {
            var webhookReference = Write(
                operationId, environment, "webhook", webhookSecret);
            return Task.FromResult(new SellerAccountSecretReferences(
                accessReference, webhookReference));
        }
        catch
        {
            DeleteReference(accessReference);
            throw;
        }
    }

    public Task<SellerAccountSecrets> ReadAsync(
        SellerAccountSecretReferences references,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new SellerAccountSecrets(
            ReadReference(references.AccessTokenReference),
            ReadReference(references.WebhookSecretReference)));

    public Task<string> ReadWebhookSecretAsync(
        string reference,
        CancellationToken cancellationToken = default)
        => Task.FromResult(ReadReference(reference));

    public Task DeleteOrphanAsync(
        SellerAccountSecretReferences references,
        CancellationToken cancellationToken = default)
    {
        DeleteReference(references.AccessTokenReference);
        DeleteReference(references.WebhookSecretReference);
        return Task.CompletedTask;
    }

    public Task DeleteOrphansForOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(directory))
        {
            return Task.CompletedTask;
        }
        var prefix = $"seller-{operationId:N}-";
        foreach (var file in Directory.EnumerateFiles(directory, $"{prefix}*.bin"))
        {
            File.Delete(file);
        }
        return Task.CompletedTask;
    }

    private string Write(
        Guid operationId,
        string environment,
        string kind,
        string value)
    {
        var reference = $"seller-{operationId:N}-{environment}-{kind}";
        var plainText = System.Text.Encoding.UTF8.GetBytes(value);
        try
        {
            var protectedBytes = ProtectedData.Protect(
                plainText,
                optionalEntropy: EncodingEntropy(),
                DataProtectionScope.CurrentUser);
            var temporaryPath = Path.Combine(directory, reference + ".tmp");
            var finalPath = Path.Combine(directory, reference + ".bin");
            File.WriteAllBytes(temporaryPath, protectedBytes);
            File.Move(temporaryPath, finalPath, overwrite: true);
            return reference;
        }
        catch (Exception exception) when (
            exception is not SellerAccountSecretStoreException)
        {
            throw new SellerAccountSecretStoreException(
                "No se pudo proteger la credencial local.", exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainText);
        }
    }

    private string ReadReference(string reference)
    {
        if (!reference.StartsWith("seller-", StringComparison.Ordinal) ||
            reference.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new SellerAccountSecretStoreException(
                "La referencia de credencial local no es válida.");
        }
        var path = Path.Combine(directory, reference + ".bin");
        if (!File.Exists(path))
        {
            throw new SellerAccountSecretStoreException(
                "La credencial local no está disponible; volvé a guardarla.");
        }

        try
        {
            var protectedBytes = File.ReadAllBytes(path);
            var plainText = ProtectedData.Unprotect(
                protectedBytes,
                optionalEntropy: EncodingEntropy(),
                DataProtectionScope.CurrentUser);
            try
            {
                return System.Text.Encoding.UTF8.GetString(plainText);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plainText);
            }
        }
        catch (Exception exception) when (
            exception is not SellerAccountSecretStoreException)
        {
            throw new SellerAccountSecretStoreException(
                "No se pudo descifrar la credencial local.", exception);
        }
    }

    private void DeleteReference(string reference)
    {
        if (reference.StartsWith("seller-", StringComparison.Ordinal) &&
            reference.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
        {
            var path = Path.Combine(directory, reference + ".bin");
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private static byte[] EncodingEntropy()
        => System.Text.Encoding.UTF8.GetBytes(
            "AuthCraft:SellerAccounts:Development");
}

public sealed class InMemorySellerAccountSecretStore : SellerAccountSecretStore.IStore
{
    private readonly ConcurrentDictionary<string, string> _secrets = new();
    private readonly ConcurrentDictionary<Guid, HashSet<string>> _operationReferences = new();
    private readonly HashSet<string> _referenced = new(StringComparer.Ordinal);
    private readonly object _referenceLock = new();

    public bool FailAfterAccessToken { get; init; }
    public bool DenyReads { get; init; }
    public bool FailPrepare { get; set; }
    public int PrepareCount { get; private set; }
    public int ActiveSecretCount => _secrets.Count;

    public Task<SellerAccountSecretReferences> PrepareAsync(
        Guid operationId,
        string environment,
        string accessToken,
        string webhookSecret,
        CancellationToken cancellationToken = default)
    {
        PrepareCount++;
        if (FailPrepare)
        {
            throw new SellerAccountSecretStoreException(
                "Se produjo una falla simulada al preparar credenciales.");
        }
        if (environment is not ("test" or "production"))
        {
            throw new SellerAccountSecretStoreException(
                "El entorno de credenciales no es válido.");
        }

        var accessReference = $"memory-{Guid.NewGuid():N}";
        _secrets[accessReference] = accessToken;
        _operationReferences.AddOrUpdate(
            operationId,
            [accessReference],
            (_, references) =>
            {
                lock (references)
                {
                    references.Add(accessReference);
                }
                return references;
            });
        if (FailAfterAccessToken)
        {
            throw new SellerAccountSecretStoreException(
                "Se produjo una falla simulada al preparar credenciales.");
        }

        var webhookReference = $"memory-{Guid.NewGuid():N}";
        _secrets[webhookReference] = webhookSecret;
        lock (_operationReferences[operationId])
        {
            _operationReferences[operationId].Add(webhookReference);
        }
        return Task.FromResult(new SellerAccountSecretReferences(
            accessReference,
            webhookReference));
    }

    public Task<SellerAccountSecrets> ReadAsync(
        SellerAccountSecretReferences references,
        CancellationToken cancellationToken = default)
    {
        if (DenyReads ||
            !_secrets.TryGetValue(references.AccessTokenReference, out var accessToken) ||
            !_secrets.TryGetValue(references.WebhookSecretReference, out var webhookSecret))
        {
            throw new SellerAccountSecretStoreException(
                "No se pudieron leer las credenciales desde el almacén seguro.");
        }

        return Task.FromResult(new SellerAccountSecrets(accessToken, webhookSecret));
    }

    public Task<string> ReadWebhookSecretAsync(
        string reference,
        CancellationToken cancellationToken = default)
    {
        if (DenyReads || !_secrets.TryGetValue(reference, out var secret))
        {
            throw new SellerAccountSecretStoreException(
                "No se pudo leer la versión de firma del webhook.");
        }
        return Task.FromResult(secret);
    }

    public Task DeleteOrphanAsync(
        SellerAccountSecretReferences references,
        CancellationToken cancellationToken = default)
    {
        lock (_referenceLock)
        {
            if (!_referenced.Contains(references.AccessTokenReference))
            {
                _secrets.TryRemove(references.AccessTokenReference, out _);
            }
            if (!_referenced.Contains(references.WebhookSecretReference))
            {
                _secrets.TryRemove(references.WebhookSecretReference, out _);
            }
        }
        return Task.CompletedTask;
    }

    public Task DeleteOrphansForOperationAsync(
        Guid operationId, CancellationToken cancellationToken = default)
    {
        if (_operationReferences.TryRemove(operationId, out var references))
        {
            foreach (var reference in references)
            {
                lock (_referenceLock)
                {
                    if (!_referenced.Contains(reference))
                    {
                        _secrets.TryRemove(reference, out _);
                    }
                }
            }
        }
        return Task.CompletedTask;
    }

    public IReadOnlyList<string> EnumerateReferences(Guid operationId)
        => _operationReferences.TryGetValue(operationId, out var references)
            ? references.ToArray()
            : [];

    public void MarkReferenced(SellerAccountSecretReferences references)
    {
        lock (_referenceLock)
        {
            _referenced.Add(references.AccessTokenReference);
            _referenced.Add(references.WebhookSecretReference);
        }
    }

    public void Revoke(SellerAccountSecretReferences references)
    {
        _secrets.TryRemove(references.AccessTokenReference, out _);
        _secrets.TryRemove(references.WebhookSecretReference, out _);
    }

    public void Reset()
    {
        _secrets.Clear();
        _operationReferences.Clear();
        lock (_referenceLock)
        {
            _referenced.Clear();
        }
        FailPrepare = false;
        PrepareCount = 0;
    }
}
