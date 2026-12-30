using Domain.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

internal sealed class PaymentVerificationConfiguration : IEntityTypeConfiguration<PaymentVerification>
{
    public void Configure(EntityTypeBuilder<PaymentVerification> builder)
    {
        builder.ToTable("payment_verifications");
        builder.HasKey(verification => verification.Id);
        builder.Property(verification => verification.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(verification => verification.PaymentAttemptId).HasColumnName("payment_attempt_id");
        builder.Property(verification => verification.TenantId).HasColumnName("tenant_id");
        builder.Property(verification => verification.AccountId).HasColumnName("account_id").HasMaxLength(128);
        builder.Property(verification => verification.Environment).HasColumnName("environment").HasMaxLength(32);
        builder.Property(verification => verification.Outcome).HasColumnName("outcome").HasMaxLength(16);
        builder.Property(verification => verification.RecoveryStatus).HasColumnName("recovery_status").HasMaxLength(16);
        builder.Property(verification => verification.VerifiedAt).HasColumnName("verified_at");
        builder.Property(verification => verification.LastVerifiedAt).HasColumnName("last_verified_at");
        builder.Property(verification => verification.AssociatedReferences).HasColumnName("associated_references").HasColumnType("nvarchar(max)");
        builder.Property(verification => verification.Evidence).HasColumnName("evidence").HasColumnType("nvarchar(max)");
        builder.HasOne(verification => verification.PaymentAttempt)
            .WithMany(attempt => attempt.Verifications)
            .HasForeignKey(verification => verification.PaymentAttemptId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
