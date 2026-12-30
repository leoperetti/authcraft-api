using Domain.Audit;
using Domain.Entities;
using Domain.Payments;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Data
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
        {
        }

        public DbSet<Identity> Identities { get; set; } = null!;
        public DbSet<Role> Roles { get; set; } = null!;
        public DbSet<MembershipRole> MembershipRoles { get; set; } = null!;
        public DbSet<Membership> Memberships { get; set; } = null!;
        public DbSet<Tenant> Tenants { get; set; } = null!;
        public DbSet<TenantApiKey> TenantApiKeys { get; set; } = null!;
        public DbSet<Invitation> Invitations { get; set; } = null!;
        public DbSet<OAuthAccount> OAuthAccounts { get; set; } = null!;
        public DbSet<Provider> Providers { get; set; } = null!;
        public DbSet<LocalAccount> LocalAccounts { get; set; } = null!;
        public DbSet<AuditLog> AuditLogs { get; set; } = null!;
        public DbSet<PasswordResetToken> PasswordResetTokens { get; set; } = null!;
        public DbSet<PaymentAttempt> PaymentAttempts { get; set; } = null!;
        public DbSet<PaymentProviderResult> PaymentProviderResults { get; set; } = null!;
        public DbSet<PaymentNotification> PaymentNotifications { get; set; } = null!;
        public DbSet<PaymentVerification> PaymentVerifications { get; set; } = null!;
        public DbSet<SellerAccount> SellerAccounts { get; set; } = null!;
        public DbSet<SellerAccountOperation> SellerAccountOperations { get; set; } = null!;
        public DbSet<SellerAccountSecretVersion> SellerAccountSecretVersions { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            // Aplicar todas las configuraciones definidas en este assembly (Infrastructure)
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

            base.OnModelCreating(modelBuilder);
        }
    }
}
