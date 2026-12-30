using Domain.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

internal sealed class PaymentProviderResultConfiguration : IEntityTypeConfiguration<PaymentProviderResult>
{
    public void Configure(EntityTypeBuilder<PaymentProviderResult> builder)
    {
        builder.ToTable("payment_provider_results");
        builder.HasKey(result => result.Id);
        builder.Property(result => result.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(result => result.PaymentAttemptId).HasColumnName("payment_attempt_id");
        builder.Property(result => result.TenantId).HasColumnName("tenant_id");
        builder.Property(result => result.AccountId).HasColumnName("account_id").HasMaxLength(128);
        builder.Property(result => result.Environment).HasColumnName("environment").HasMaxLength(32);
        builder.Property(result => result.ProviderPaymentId).HasColumnName("provider_payment_id").HasColumnType("nvarchar(450)");
        builder.Property(result => result.Status).HasColumnName("status").HasMaxLength(32);
        builder.Property(result => result.StatusDetail).HasColumnName("status_detail").HasColumnType("nvarchar(max)");
        builder.Property(result => result.Amount).HasColumnName("amount").HasPrecision(18, 2);
        builder.Property(result => result.RefundedAmount).HasColumnName("refunded_amount").HasPrecision(18, 2);
        builder.Property(result => result.Currency).HasColumnName("currency").HasMaxLength(3);
        builder.Property(result => result.UpdatedAt).HasColumnName("updated_at");
        builder.Property(result => result.VerifiedAt).HasColumnName("verified_at");
        builder.Property(result => result.VerificationEvidence).HasColumnName("verification_evidence").HasColumnType("nvarchar(max)");
        builder.HasIndex(result => new { result.Environment, result.AccountId, result.ProviderPaymentId }).IsUnique();
        builder.HasOne(result => result.PaymentAttempt)
            .WithMany(attempt => attempt.Payments)
            .HasForeignKey(result => result.PaymentAttemptId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
