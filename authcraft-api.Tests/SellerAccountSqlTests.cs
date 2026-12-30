using Infrastructure.Data;
using Domain.Payments;
using Infrastructure.Repositories.Payments;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace authcraft_api.Tests;

public sealed class SellerAccountSqlTests
{
    private const string ConnectionVariable = "AUTHCRAFT_SELLER_TEST_SQL_CONNECTION";

    [SellerAccountSqlFact]
    public async Task ActiveAccountIsUniquePerTenantAndEnvironment()
    {
        await using var connection = await OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        var tenantId = await InsertTenantAsync(connection, transaction);
        await InsertSellerAsync(connection, transaction, tenantId, "test", "seller-a", "active");

        var duplicate = await Assert.ThrowsAsync<SqlException>(() =>
            InsertSellerAsync(connection, transaction, tenantId, "test", "seller-b", "active"));
        Assert.Contains(duplicate.Number, new[] { 2601, 2627 });

        await InsertSellerAsync(connection, transaction, tenantId, "production", "seller-b", "active");
        await transaction.RollbackAsync();
    }

    [SellerAccountSqlFact]
    public async Task RetainedAccountCannotBeAssignedToAnotherTenant()
    {
        await using var connection = await OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        var firstTenantId = await InsertTenantAsync(connection, transaction);
        var secondTenantId = await InsertTenantAsync(connection, transaction);
        await InsertSellerAsync(connection, transaction, firstTenantId, "test", "seller-a", "retained");

        var duplicate = await Assert.ThrowsAsync<SqlException>(() =>
            InsertSellerAsync(connection, transaction, secondTenantId, "test", "seller-a", "active"));
        Assert.Contains(duplicate.Number, new[] { 2601, 2627 });

        await InsertSellerAsync(connection, transaction, secondTenantId, "production", "seller-a", "active");
        await transaction.RollbackAsync();
    }

    [SellerAccountSqlFact]
    public async Task LongProviderIdsAreComparedWithoutTruncation()
    {
        await using var connection = await OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        var firstTenantId = await InsertTenantAsync(connection, transaction);
        var secondTenantId = await InsertTenantAsync(connection, transaction);
        var sharedPrefix = new string('1', 4096);
        await InsertSellerAsync(connection, transaction, firstTenantId, "test", sharedPrefix + "1", "active");
        await InsertSellerAsync(connection, transaction, secondTenantId, "test", sharedPrefix + "2", "active");

        var duplicate = await Assert.ThrowsAsync<SqlException>(() =>
            InsertSellerAsync(connection, transaction, secondTenantId, "test", sharedPrefix + "1", "retained"));
        Assert.Contains(duplicate.Number, new[] { 2601, 2627 });
        await transaction.RollbackAsync();
    }

    [SellerAccountSqlFact]
    public async Task ConcurrentActivationsAllowOnlyOneAccount()
    {
        await using var connection = await OpenAsync();
        long tenantId;
        await using (var setup = (SqlTransaction)await connection.BeginTransactionAsync())
        {
            tenantId = await InsertTenantAsync(connection, setup);
            await setup.CommitAsync();
        }

        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> ActivateAsync(Guid id, string accountId)
        {
            await using var candidate = await OpenAsync();
            await using var transaction = (SqlTransaction)await candidate.BeginTransactionAsync();
            await start.Task;
            try
            {
                await InsertSellerAsync(candidate, transaction, tenantId, "test", accountId, "active", id);
                await transaction.CommitAsync();
                return true;
            }
            catch (SqlException error) when (error.Number is 2601 or 2627)
            {
                return false;
            }
        }

        try
        {
            var first = ActivateAsync(firstId, "concurrent-a");
            var second = ActivateAsync(secondId, "concurrent-b");
            start.SetResult();
            var results = await Task.WhenAll(first, second);
            Assert.Single(results, result => result);
        }
        finally
        {
            await using var cleanup = new SqlCommand("""
                DELETE dbo.seller_accounts WHERE id IN (@firstId, @secondId);
                DELETE dbo.tenants WHERE id = @tenantId;
                """, connection);
            cleanup.Parameters.AddWithValue("@firstId", firstId);
            cleanup.Parameters.AddWithValue("@secondId", secondId);
            cleanup.Parameters.AddWithValue("@tenantId", tenantId);
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    [SellerAccountSqlFact]
    public async Task AssociationIdentityCannotBeChanged()
    {
        await using var connection = await OpenAsync();
        foreach (var update in new[]
        {
            "UPDATE dbo.seller_accounts SET tenant_id = @tenantId WHERE id = @id",
            "UPDATE dbo.seller_accounts SET environment = N'production' WHERE id = @id",
            "UPDATE dbo.seller_accounts SET provider_account_id = N'seller-b' WHERE id = @id",
        })
        {
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
            var firstTenantId = await InsertTenantAsync(connection, transaction);
            var secondTenantId = await InsertTenantAsync(connection, transaction);
            var associationId = await InsertSellerAsync(
                connection, transaction, firstTenantId, "test", "seller-a", "active");
            await using var command = new SqlCommand(update, connection, transaction);
            command.Parameters.AddWithValue("@id", associationId);
            command.Parameters.AddWithValue("@tenantId", secondTenantId);
            var error = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync());
            Assert.Equal(51020, error.Number);
        }
    }

    [SellerAccountSqlFact]
    public async Task AccountMayBeRetainedWithoutChangingItsIdentity()
    {
        await using var connection = await OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        var tenantId = await InsertTenantAsync(connection, transaction);
        var associationId = await InsertSellerAsync(connection, transaction, tenantId, "test", "seller-a", "active");
        await using var retain = new SqlCommand(
            "UPDATE dbo.seller_accounts SET status = N'retained' WHERE id = @id", connection, transaction);
        retain.Parameters.AddWithValue("@id", associationId);
        Assert.Equal(1, await retain.ExecuteNonQueryAsync());
        await transaction.RollbackAsync();
    }

    [SellerAccountSqlFact]
    public async Task AssociationConstraintsAreEnabledAndTrusted()
    {
        await using var connection = await OpenAsync();
        await using var command = new SqlCommand("""
            SELECT COUNT(*) FROM (
                SELECT is_disabled, is_not_trusted FROM sys.check_constraints
                    WHERE parent_object_id IN (
                        OBJECT_ID(N'dbo.seller_accounts'),
                        OBJECT_ID(N'dbo.seller_account_secret_versions'))
                UNION ALL
                SELECT is_disabled, is_not_trusted FROM sys.foreign_keys
                    WHERE parent_object_id IN (
                        OBJECT_ID(N'dbo.seller_accounts'),
                        OBJECT_ID(N'dbo.seller_account_secret_versions'))
            ) constraints WHERE is_disabled = 1 OR is_not_trusted = 1;
            """, connection);
        Assert.Equal(0, (int)(await command.ExecuteScalarAsync())!);
        await using var table = new SqlCommand(
            "SELECT OBJECT_ID(N'dbo.seller_accounts', N'U')", connection);
        Assert.NotEqual(DBNull.Value, await table.ExecuteScalarAsync());
    }

    [SellerAccountSqlFact]
    public async Task SellerSecretVersionsAreUniqueAndTimeBound()
    {
        await using var connection = await OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        var tenantId = await InsertTenantAsync(connection, transaction);
        var sellerId = await InsertSellerAsync(
            connection, transaction, tenantId, "test", "seller-history", "active");
        var reference = "opaque-history-reference";
        await InsertSecretVersionAsync(
            connection, transaction, sellerId, reference,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(7));

        var duplicate = await Assert.ThrowsAsync<SqlException>(() =>
            InsertSecretVersionAsync(
                connection, transaction, sellerId, reference,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(7)));
        Assert.Contains(duplicate.Number, new[] { 2601, 2627 });
        await transaction.RollbackAsync();
    }

    [SellerAccountSqlFact]
    public async Task NotificationDeliveryIsUniquePerSellerAssociation()
    {
        await using var connection = await OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        var tenantId = await InsertTenantAsync(connection, transaction);
        var first = await InsertSellerAsync(
            connection, transaction, tenantId, "test", "notification-seller-1", "retained");
        var second = await InsertSellerAsync(
            connection, transaction, tenantId, "test", "notification-seller-2", "active");
        await InsertNotificationAsync(connection, transaction, tenantId, first, "shared-delivery");
        await InsertNotificationAsync(connection, transaction, tenantId, second, "shared-delivery");

        var duplicate = await Assert.ThrowsAsync<SqlException>(() =>
            InsertNotificationAsync(
                connection, transaction, tenantId, first, "shared-delivery"));
        Assert.Contains(duplicate.Number, new[] { 2601, 2627 });
        await transaction.RollbackAsync();
    }

    [SellerAccountSqlFact]
    public async Task PaymentAttemptRepositoryCanInsertAndUpdateTablesWithTriggers()
    {
        await using var connection = await OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        var tenantId = await InsertTenantAsync(connection, transaction);
        var sellerId = await InsertSellerAsync(
            connection, transaction, tenantId, "test", "trigger-seller", "active");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connection)
            .Options;
        await using var context = new AppDbContext(options);
        await context.Database.UseTransactionAsync(transaction);
        var repository = new PaymentAttemptRepository(context);
        var attempt = new PaymentAttempt
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            SellerAssociationId = sellerId,
            ConsumerReference = Guid.NewGuid(),
            Amount = 100,
            Currency = "ARS",
            Environment = "test",
            AccountId = "trigger-seller",
            State = "creating",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            NextRecoveryAt = DateTimeOffset.UtcNow
        };

        await repository.AddAsync(attempt);
        await repository.UpdateAsync(attempt with { State = "open" });

        Assert.Equal("open", (await repository.GetAsync(tenantId, attempt.Id))?.State);
        await transaction.RollbackAsync();
    }

    [SellerAccountSqlFact]
    public async Task RepositoryOnlyReturnsActiveAccountWithinTenantAndEnvironment()
    {
        await using var connection = await OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        var firstTenantId = await InsertTenantAsync(connection, transaction);
        var secondTenantId = await InsertTenantAsync(connection, transaction);
        var activeId = await InsertSellerAsync(connection, transaction, firstTenantId, "test", "seller-a", "active");
        await InsertSellerAsync(connection, transaction, firstTenantId, "production", "seller-b", "active");
        await InsertSellerAsync(connection, transaction, secondTenantId, "test", "seller-c", "retained");
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(connection).Options;
        await using var context = new AppDbContext(options);
        await context.Database.UseTransactionAsync(transaction);
        var repository = new SellerAccountRepository(context);

        var account = await repository.GetActiveAsync(firstTenantId, "test");

        Assert.NotNull(account);
        Assert.Equal(activeId, account.Id);
        Assert.Equal("seller-a", account.ProviderAccountId);
        Assert.Null(await repository.GetActiveAsync(secondTenantId, "test"));
        Assert.Null(await repository.GetByIdAsync(secondTenantId, "test", activeId));
        Assert.Null(await repository.GetByIdAsync(firstTenantId, "production", activeId));
        await transaction.RollbackAsync();
    }

    [SellerAccountSqlFact]
    public async Task LegacyAttemptBackfillRequiresOneExactAssociationAndPreservesIdentity()
    {
        await using var connection = await OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        var tenantId = await InsertTenantAsync(connection, transaction);
        var associationId = await InsertSellerAsync(
            connection, transaction, tenantId, "test", "legacy-seller", "retained");
        var attemptId = await InsertLegacyAttemptAsync(
            connection, transaction, tenantId, "test", "legacy-seller");

        await using (var backfill = new SqlCommand(
            "EXEC dbo.BackfillPaymentAttemptSellerAssociations;", connection, transaction))
        {
            await backfill.ExecuteNonQueryAsync();
        }
        await using (var verify = new SqlCommand(
            "SELECT seller_association_id FROM dbo.payment_attempts WHERE id = @id",
            connection, transaction))
        {
            verify.Parameters.AddWithValue("@id", attemptId);
            Assert.Equal(associationId, (Guid)(await verify.ExecuteScalarAsync())!);
        }

        await using var change = new SqlCommand(
            "UPDATE dbo.payment_attempts SET seller_association_id = @other WHERE id = @id",
            connection, transaction);
        change.Parameters.AddWithValue("@id", attemptId);
        change.Parameters.AddWithValue("@other", Guid.NewGuid());
        var error = await Assert.ThrowsAsync<SqlException>(() => change.ExecuteNonQueryAsync());
        Assert.Contains(error.Number, new[] { 51021, 547 });
        await transaction.RollbackAsync();
    }

    [SellerAccountSqlFact]
    public async Task LegacyAttemptBackfillBlocksMissingOrMismatchedAssociation()
    {
        await using var connection = await OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        var firstTenantId = await InsertTenantAsync(connection, transaction);
        var secondTenantId = await InsertTenantAsync(connection, transaction);
        await InsertSellerAsync(connection, transaction, firstTenantId, "test", "seller-a", "active");
        await InsertLegacyAttemptAsync(connection, transaction, secondTenantId, "test", "seller-a");

        await using var backfill = new SqlCommand(
            "EXEC dbo.BackfillPaymentAttemptSellerAssociations;", connection, transaction);
        var error = await Assert.ThrowsAsync<SqlException>(() => backfill.ExecuteNonQueryAsync());
        Assert.Equal(51022, error.Number);
        await transaction.RollbackAsync();
    }

    [Fact]
    public void TestConnectionMustPointToAnIsolatedLocalDatabase()
    {
        Assert.Throws<InvalidOperationException>(() => ValidateConnectionString(null));
        Assert.Throws<InvalidOperationException>(() =>
            ValidateConnectionString("Server=remote.example.test;Database=authcraft_seller_test_x;Integrated Security=True"));
        Assert.Throws<InvalidOperationException>(() =>
            ValidateConnectionString("Server=localhost;Database=authcraft_development;Integrated Security=True"));
        Assert.Contains("authcraft_seller_test_x", ValidateConnectionString(
            "Server=(localdb)\\MSSQLLocalDB;Database=authcraft_seller_test_x;Integrated Security=True"));
    }

    private static async Task<SqlConnection> OpenAsync()
    {
        var connection = new SqlConnection(ValidateConnectionString(
            Environment.GetEnvironmentVariable(ConnectionVariable)));
        await connection.OpenAsync();
        return connection;
    }

    private static string ValidateConnectionString(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"Set {ConnectionVariable} to a dedicated local test database.");

        var builder = new SqlConnectionStringBuilder(value);
        var local = string.Equals(builder.DataSource, "localhost", StringComparison.OrdinalIgnoreCase)
            || builder.DataSource.StartsWith("(localdb)\\", StringComparison.OrdinalIgnoreCase);
        var prefix = "authcraft_seller_test_";
        if (!local || !builder.InitialCatalog.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || builder.InitialCatalog.Length == prefix.Length)
            throw new InvalidOperationException(
                $"{ConnectionVariable} must target localhost or LocalDB and authcraft_seller_test_<suffix>.");

        return builder.ConnectionString;
    }

    private static async Task<long> InsertTenantAsync(SqlConnection connection, SqlTransaction transaction)
    {
        await using var command = new SqlCommand("""
            INSERT dbo.tenants (client_id, slug, name)
            OUTPUT INSERTED.id
            VALUES (@name, @name, @name);
            """, connection, transaction);
        command.Parameters.AddWithValue("@name", $"seller-test-{Guid.NewGuid():N}");
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<Guid> InsertSellerAsync(
        SqlConnection connection, SqlTransaction transaction, long tenantId,
        string environment, string accountId, string status, Guid? id = null)
    {
        var associationId = id ?? Guid.NewGuid();
        await using var command = new SqlCommand("""
            INSERT dbo.seller_accounts
                (id, tenant_id, environment, provider_account_id, status, created_at, created_by,
                 access_token_secret_ref, webhook_secret_ref, webhook_route_key, return_url)
            VALUES
                (@id, @tenantId, @environment, @accountId, @status, SYSDATETIMEOFFSET() AT TIME ZONE 'UTC',
                 N'test-actor', N'test-access-version', N'test-webhook-version', @routeKey, N'https://example.test/return');
            """, connection, transaction);
        command.Parameters.AddWithValue("@id", associationId);
        command.Parameters.AddWithValue("@tenantId", tenantId);
        command.Parameters.AddWithValue("@environment", environment);
        command.Parameters.AddWithValue("@accountId", accountId);
        command.Parameters.AddWithValue("@status", status);
        command.Parameters.AddWithValue("@routeKey", Guid.NewGuid());
        await command.ExecuteNonQueryAsync();
        return associationId;
    }

    private static async Task<Guid> InsertLegacyAttemptAsync(
        SqlConnection connection, SqlTransaction transaction, long tenantId,
        string environment, string accountId)
    {
        var attemptId = Guid.NewGuid();
        await using var command = new SqlCommand("""
            INSERT dbo.payment_attempts
                (id, tenant_id, consumer_reference, amount, currency, environment, account_id,
                 state, created_at, updated_at, recovery_status, next_recovery_at)
            VALUES
                (@id, @tenantId, @reference, 100, N'ARS', @environment, @accountId, N'open',
                 SYSDATETIMEOFFSET() AT TIME ZONE 'UTC', SYSDATETIMEOFFSET() AT TIME ZONE 'UTC',
                 N'incomplete', SYSDATETIMEOFFSET() AT TIME ZONE 'UTC');
            """, connection, transaction);
        command.Parameters.AddWithValue("@id", attemptId);
        command.Parameters.AddWithValue("@tenantId", tenantId);
        command.Parameters.AddWithValue("@reference", Guid.NewGuid());
        command.Parameters.AddWithValue("@environment", environment);
        command.Parameters.AddWithValue("@accountId", accountId);
        await command.ExecuteNonQueryAsync();
        return attemptId;
    }

    private static async Task InsertSecretVersionAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        Guid sellerId,
        string reference,
        DateTimeOffset validFrom,
        DateTimeOffset validUntil)
    {
        await using var command = new SqlCommand("""
            INSERT dbo.seller_account_secret_versions
                (id, seller_association_id, webhook_secret_ref, valid_from, valid_until)
            VALUES (NEWID(), @sellerId, @reference, @validFrom, @validUntil);
            """, connection, transaction);
        command.Parameters.AddWithValue("@sellerId", sellerId);
        command.Parameters.AddWithValue("@reference", reference);
        command.Parameters.AddWithValue("@validFrom", validFrom);
        command.Parameters.AddWithValue("@validUntil", validUntil);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task InsertNotificationAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        long tenantId,
        Guid sellerId,
        string deliveryId)
    {
        await using var command = new SqlCommand("""
            INSERT dbo.payment_notifications
                (id, tenant_id, seller_association_id, delivery_id, provider_payment_id,
                 received_at, processing_status)
            VALUES
                (NEWID(), @tenantId, @sellerId, @deliveryId, N'payment-id',
                 SYSDATETIMEOFFSET() AT TIME ZONE 'UTC', N'pending');
            """, connection, transaction);
        command.Parameters.AddWithValue("@tenantId", tenantId);
        command.Parameters.AddWithValue("@sellerId", sellerId);
        command.Parameters.AddWithValue("@deliveryId", deliveryId);
        await command.ExecuteNonQueryAsync();
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class SellerAccountSqlFactAttribute : FactAttribute
{
    public SellerAccountSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AUTHCRAFT_SELLER_TEST_SQL_CONNECTION")))
            Skip = "Set AUTHCRAFT_SELLER_TEST_SQL_CONNECTION to a dedicated local seller test database.";
    }
}
