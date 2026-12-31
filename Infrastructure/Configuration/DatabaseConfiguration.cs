using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Configuration;

public static class DatabaseConfiguration
{
    private const string AzureSqlServer = "authcraftdbbrasil.database.windows.net";
    private const string StagingDatabase = "authcraft-db-staging";
    private const string ProductionDatabase = "authcraft-db";

    public static string ResolveAndValidate(
        IConfiguration configuration,
        string? connectionStringOverride,
        string environmentName)
    {
        var connectionString = configuration["DatabaseConnectionString"];
        if (environmentName.Equals("Testing", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(configuration["Testing:AllowInMemoryDatabase"], "true", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Testing requires an explicit in-memory test host.");
            }

            return connectionString;
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"DatabaseConnectionString is required for the {environmentName} environment.");
        }

        SqlConnectionStringBuilder connection;
        try
        {
            connection = new SqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException("DatabaseConnectionString is not a valid SQL Server connection string.");
        }

        var actualServer = NormalizeServer(connection.DataSource);

        if (environmentName.Equals("Development", StringComparison.OrdinalIgnoreCase))
        {
            if (!IsLocalServer(actualServer))
            {
                throw new InvalidOperationException("Development requires a dedicated local SQL database.");
            }

            return connectionString;
        }

        var approvedDatabase = environmentName.Equals("Staging", StringComparison.OrdinalIgnoreCase)
            ? StagingDatabase
            : environmentName.Equals("Production", StringComparison.OrdinalIgnoreCase)
                ? ProductionDatabase
                : null;
        if (approvedDatabase is null ||
            !string.Equals(actualServer, AzureSqlServer, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(connection.InitialCatalog, approvedDatabase, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"DatabaseConnectionString does not match the approved {environmentName} SQL target.");
        }

        return connectionString;
    }

    private static string NormalizeServer(string server)
    {
        var normalized = server.Trim();
        if (normalized.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[4..];
        }

        var portSeparator = normalized.IndexOf(',');
        if (portSeparator >= 0)
        {
            normalized = normalized[..portSeparator];
        }

        return normalized.TrimEnd('.').ToLowerInvariant();
    }

    private static bool IsLocalServer(string server)
    {
        return server.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || server.Equals(".", StringComparison.Ordinal)
            || server.Equals("(local)", StringComparison.OrdinalIgnoreCase)
            || server.StartsWith("(localdb)\\", StringComparison.OrdinalIgnoreCase)
            || server.Equals("127.0.0.1", StringComparison.Ordinal)
            || server.Equals("::1", StringComparison.Ordinal)
            || server.Equals("[::1]", StringComparison.Ordinal);
    }
}
