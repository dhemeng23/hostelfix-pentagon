using Npgsql;

namespace campusfix.Data;

internal static class PostgresConnectionString
{
    public static string Resolve(IConfiguration configuration)
    {
        var explicitConnectionString =
            configuration["HOSTELFIX_POSTGRES_CONNECTION_STRING"]
            ?? configuration.GetConnectionString("HostelFixPostgres");

        if (!string.IsNullOrWhiteSpace(explicitConnectionString))
            return explicitConnectionString;

        var databaseUrl = configuration["DATABASE_URL"];
        if (string.IsNullOrWhiteSpace(databaseUrl))
        {
            throw new InvalidOperationException(
                "PostgreSQL is enabled, but no connection string was supplied. Set " +
                "HOSTELFIX_POSTGRES_CONNECTION_STRING or DATABASE_URL.");
        }

        if (!Uri.TryCreate(databaseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "postgres" && uri.Scheme != "postgresql"))
        {
            throw new InvalidOperationException(
                "DATABASE_URL must be a valid postgres:// or postgresql:// URL.");
        }

        var credentials = uri.UserInfo.Split(':', 2);
        if (credentials.Length != 2 || string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new InvalidOperationException(
                "DATABASE_URL must include a hostname, username, and password.");
        }

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort ? 5432 : uri.Port,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(credentials[0]),
            Password = Uri.UnescapeDataString(credentials[1]),
            SslMode = SslMode.Require,
            TrustServerCertificate = true,
            Pooling = true
        };

        if (string.IsNullOrWhiteSpace(builder.Database))
            throw new InvalidOperationException("DATABASE_URL does not contain a database name.");

        return builder.ConnectionString;
    }
}
