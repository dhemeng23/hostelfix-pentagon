using Microsoft.EntityFrameworkCore;

namespace campusfix.Data;

/// <summary>
/// PostgreSQL-specific context type. It inherits the HostelFix model while keeping
/// PostgreSQL migrations isolated from the existing SQLite migration set.
/// </summary>
public sealed class PostgresHostelFixContext : HostelFixContext
{
    public PostgresHostelFixContext(DbContextOptions<PostgresHostelFixContext> options)
        : base(options)
    {
    }
}
