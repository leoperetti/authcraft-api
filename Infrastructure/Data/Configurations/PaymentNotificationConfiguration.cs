using Domain.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

internal sealed class PaymentNotificationConfiguration : IEntityTypeConfiguration<PaymentNotification>
{
    public void Configure(EntityTypeBuilder<PaymentNotification> builder)
    {
        builder.ToTable("payment_notifications");
        builder.HasKey(notification => notification.Id);
        builder.Property(notification => notification.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(notification => notification.PaymentAttemptId).HasColumnName("payment_attempt_id");
        builder.Property(notification => notification.SellerAssociationId).HasColumnName("seller_association_id");
        builder.Property(notification => notification.TenantId).HasColumnName("tenant_id");
        builder.Property(notification => notification.DeliveryId).HasColumnName("delivery_id").HasMaxLength(256);
        builder.Property(notification => notification.ProviderPaymentId).HasColumnName("provider_payment_id").HasColumnType("nvarchar(450)");
        builder.Property(notification => notification.EventType).HasColumnName("event_type").HasMaxLength(64);
        builder.Property(notification => notification.ReceivedAt).HasColumnName("received_at");
        builder.Property(notification => notification.ProcessedAt).HasColumnName("processed_at");
        builder.Property(notification => notification.ProcessingStatus).HasColumnName("processing_status").HasMaxLength(32);
        builder.Property(notification => notification.ProcessingError).HasColumnName("processing_error").HasColumnType("nvarchar(max)");
        builder.HasIndex(notification => new
        {
            notification.TenantId,
            notification.SellerAssociationId,
            notification.DeliveryId
        }).IsUnique();
        builder.HasOne(notification => notification.PaymentAttempt)
            .WithMany(attempt => attempt.Notifications)
            .HasForeignKey(notification => notification.PaymentAttemptId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
