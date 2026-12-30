using Domain.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

internal sealed class PaymentAttemptConfiguration : IEntityTypeConfiguration<PaymentAttempt>
{
    public void Configure(EntityTypeBuilder<PaymentAttempt> builder)
    {
        builder.ToTable("payment_attempts", table => table.UseSqlOutputClause(false));
        builder.HasKey(attempt => attempt.Id);
        builder.Property(attempt => attempt.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(attempt => attempt.TenantId).HasColumnName("tenant_id");
        builder.Property(attempt => attempt.ConsumerReference).HasColumnName("consumer_reference");
        builder.Property(attempt => attempt.Amount).HasColumnName("amount").HasPrecision(18, 2);
        builder.Property(attempt => attempt.Currency).HasColumnName("currency").HasMaxLength(3);
        builder.Property(attempt => attempt.Environment).HasColumnName("environment").HasMaxLength(32);
        builder.Property(attempt => attempt.AccountId).HasColumnName("account_id").HasMaxLength(128);
        builder.Property(attempt => attempt.SellerAssociationId).HasColumnName("seller_association_id");
        builder.Property(attempt => attempt.ProviderPreferenceId).HasColumnName("provider_preference_id").HasColumnType("nvarchar(max)");
        builder.Property(attempt => attempt.CheckoutUrl).HasColumnName("checkout_url").HasColumnType("nvarchar(max)");
        builder.Property(attempt => attempt.State).HasColumnName("state").HasMaxLength(32);
        builder.Property(attempt => attempt.CreatedAt).HasColumnName("created_at");
        builder.Property(attempt => attempt.UpdatedAt).HasColumnName("updated_at");
        builder.Property(attempt => attempt.RecoveryStatus).HasColumnName("recovery_status").HasMaxLength(16);
        builder.Property(attempt => attempt.LastVerifiedAt).HasColumnName("last_verified_at");
        builder.Property(attempt => attempt.NextRecoveryAt).HasColumnName("next_recovery_at");
        builder.Property(attempt => attempt.FailureStartedAt).HasColumnName("failure_started_at");
        builder.Property(attempt => attempt.ConsecutiveFailures).HasColumnName("consecutive_failures");
        builder.Property(attempt => attempt.LastCoverageError).HasColumnName("last_coverage_error").HasColumnType("nvarchar(max)");
        builder.Property(attempt => attempt.AcknowledgedProviderPaymentId).HasColumnName("acknowledged_provider_payment_id").HasColumnType("nvarchar(max)");
        builder.Property(attempt => attempt.AcknowledgedBy).HasColumnName("acknowledged_by").HasMaxLength(256);
        builder.Property(attempt => attempt.AcknowledgedAt).HasColumnName("acknowledged_at");
        builder.Property(attempt => attempt.RowVersion).HasColumnName("row_version").IsRowVersion();
        builder.HasIndex(attempt => new { attempt.TenantId, attempt.ConsumerReference }).IsUnique();
        builder.HasIndex(attempt => new { attempt.TenantId, attempt.NextRecoveryAt });
    }
}
