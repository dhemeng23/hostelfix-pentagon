using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace campusfix.Data;

/// <summary>
/// Supplies PostgreSQL provider options when EF tooling creates PostgreSQL migrations.
/// The placeholder connection string is only used to construct the model; migration
/// generation does not connect to a database.
/// </summary>
public sealed class PostgresHostelFixContextFactory
    : IDesignTimeDbContextFactory<PostgresHostelFixContext>
{
    public PostgresHostelFixContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable("HOSTELFIX_POSTGRES_CONNECTION_STRING")
            ?? "Host=localhost;Port=5432;Database=hostelfix_design;Username=postgres;Password=postgres";

        var options = new DbContextOptionsBuilder<PostgresHostelFixContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new PostgresHostelFixContext(options);
    }
}
