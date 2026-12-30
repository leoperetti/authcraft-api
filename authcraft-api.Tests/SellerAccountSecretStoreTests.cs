using Infrastructure.Payments;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace authcraft_api.Tests;

public sealed class SellerAccountSecretStoreTests
{
    [Fact]
    public void DevelopmentConfigurationHasAnApprovedCekideReturnUrl()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("""
            {
              "SellerAccounts": {
                "ReturnUrls": {
                  "2": {
                    "test": "https://localhost:4222/mis-pagos"
                  }
                }
              }
            }
            """));
        var configuration = new ConfigurationBuilder()
            .AddJsonStream(stream)
            .Build();
        var options = configuration
            .GetSection(SellerAccountAdministrationOptions.SectionName)
            .Get<SellerAccountAdministrationOptions>()!;

        Assert.Equal(
            "https://localhost:4222/mis-pagos",
            options.GetReturnUrl(2, "test"));
    }

    [Fact]
    public async Task DevelopmentUsesProtectedPersistentStorageWithoutKeyVaultConfiguration()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), $"authcraft-seller-local-{Guid.NewGuid():N}");
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["SellerAccounts:LocalSecretDirectory"] = directory
                })
                .Build();

            var first = SellerAccountSecretStore.ForConfiguration(
                configuration, "Development");
            var prepared = await first.PrepareAsync(
                Guid.NewGuid(), "test", "local-access", "local-webhook");

            var restarted = SellerAccountSecretStore.ForConfiguration(
                configuration, "Development");
            var read = await restarted.ReadAsync(prepared);
            Assert.Equal("local-access", read.AccessToken);
            Assert.Equal("local-webhook", read.WebhookSecret);
            Assert.Equal(2, Directory.EnumerateFiles(directory, "*.bin").Count());
            var encrypted = File.ReadAllBytes(Path.Combine(
                directory, prepared.AccessTokenReference + ".bin"));
            Assert.False(encrypted.AsSpan().SequenceEqual(
                System.Text.Encoding.UTF8.GetBytes("local-access")));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task StoresWriteOnlyVersionReferencesAndReadsExactSecrets()
    {
        var store = new InMemorySellerAccountSecretStore();
        var operationId = Guid.NewGuid();

        var prepared = await store.PrepareAsync(
            operationId, "test", "access-token", "webhook-secret");
        var read = await store.ReadAsync(prepared);

        Assert.Equal("access-token", read.AccessToken);
        Assert.Equal("webhook-secret", read.WebhookSecret);
        Assert.DoesNotContain("access-token", prepared.AccessTokenReference);
        Assert.DoesNotContain("webhook-secret", prepared.WebhookSecretReference);
        Assert.NotEqual(prepared.AccessTokenReference, prepared.WebhookSecretReference);
    }

    [Fact]
    public async Task CleanupCannotDeleteAReferencedSecret()
    {
        var store = new InMemorySellerAccountSecretStore();
        var prepared = await store.PrepareAsync(
            Guid.NewGuid(), "production", "access-token", "webhook-secret");
        store.MarkReferenced(prepared);

        await store.DeleteOrphanAsync(prepared);

        var read = await store.ReadAsync(prepared);
        Assert.Equal("access-token", read.AccessToken);
    }

    [Fact]
    public async Task PartialWriteFailureCanBeCleanedWithoutExposingValues()
    {
        var store = new InMemorySellerAccountSecretStore
        {
            FailAfterAccessToken = true
        };
        var operationId = Guid.NewGuid();

        await Assert.ThrowsAsync<SellerAccountSecretStoreException>(() =>
            store.PrepareAsync(operationId, "test", "access-token", "webhook-secret"));
        await store.DeleteOrphansForOperationAsync(operationId);

        Assert.Empty(store.EnumerateReferences(operationId));
    }

    [Fact]
    public async Task MissingOrDeniedSecretFailsExplicitly()
    {
        var store = new InMemorySellerAccountSecretStore { DenyReads = true };
        var prepared = new SellerAccountSecretReferences("opaque-access", "opaque-webhook");

        var error = await Assert.ThrowsAsync<SellerAccountSecretStoreException>(
            () => store.ReadAsync(prepared));
        Assert.DoesNotContain("opaque-access", error.Message);
        Assert.DoesNotContain("opaque-webhook", error.Message);
    }
}
