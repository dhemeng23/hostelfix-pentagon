using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace campusfix.Data;

public sealed class HostelFixContextFactory
    : IDesignTimeDbContextFactory<HostelFixContext>
{
    public HostelFixContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable("HOSTELFIX_CONNECTION_STRING")
            ?? "Data Source=hostelfix-pentagon.db";

        var options = new DbContextOptionsBuilder<HostelFixContext>()
            .UseSqlite(connectionString)
            .Options;

        return new HostelFixContext(options);
    }
}
