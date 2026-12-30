using Domain.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

internal sealed class SellerAccountSecretVersionConfiguration
    : IEntityTypeConfiguration<SellerAccountSecretVersion>
{
    public void Configure(EntityTypeBuilder<SellerAccountSecretVersion> builder)
    {
        builder.ToTable("seller_account_secret_versions");
        builder.HasKey(version => version.Id);
        builder.Property(version => version.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(version => version.SellerAssociationId).HasColumnName("seller_association_id");
        builder.Property(version => version.WebhookSecretReference)
            .HasColumnName("webhook_secret_ref")
            .HasColumnType("nvarchar(max)");
        builder.Property(version => version.ValidFrom).HasColumnName("valid_from");
        builder.Property(version => version.ValidUntil).HasColumnName("valid_until");
    }
}
