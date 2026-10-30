using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using campusfix.Models;

namespace campusfix.Data;

public class HostelFixContext : IdentityDbContext<HostelFixUser>
{
    public HostelFixContext(DbContextOptions<HostelFixContext> options)
        : base(options)
    {
    }

    public DbSet<Issue> Issues => Set<Issue>();
    public DbSet<IssueStatusHistory> IssueStatusHistories => Set<IssueStatusHistory>();
    public DbSet<HostelFixNotification> Notifications => Set<HostelFixNotification>();
}
