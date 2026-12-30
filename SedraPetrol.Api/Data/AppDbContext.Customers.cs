using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Domain.Entities;

namespace SedraPetrol.Api.Data;

/// <summary>Customer mobile app: logins and signed-in devices.</summary>
public partial class AppDbContext
{
    public DbSet<CustomerAccount> CustomerAccounts => Set<CustomerAccount>();
    public DbSet<CustomerSession> CustomerSessions => Set<CustomerSession>();

    private static void ConfigureCustomerApp(ModelBuilder mb)
    {
        mb.Entity<CustomerAccount>().HasOne(e => e.Tenant).WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Restrict);
        mb.Entity<CustomerSession>().HasOne(e => e.Account).WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);
    }
}
