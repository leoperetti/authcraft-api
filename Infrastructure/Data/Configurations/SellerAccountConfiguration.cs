using Domain.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Data.Configurations;

internal sealed class SellerAccountConfiguration : IEntityTypeConfiguration<SellerAccount>
{
    public void Configure(EntityTypeBuilder<SellerAccount> builder)
    {
        builder.ToTable("seller_accounts", table => table.UseSqlOutputClause(false));
        builder.HasKey(account => account.Id);
        builder.Property(account => account.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(account => account.TenantId).HasColumnName("tenant_id");
        builder.Property(account => account.Environment).HasColumnName("environment").HasMaxLength(32);
        builder.Property(account => account.ProviderAccountId).HasColumnName("provider_account_id").HasColumnType("nvarchar(max)");
        builder.Property(account => account.Status).HasColumnName("status").HasMaxLength(16);
        builder.Property(account => account.CreatedAt).HasColumnName("created_at");
        builder.Property(account => account.CreatedBy).HasColumnName("created_by").HasMaxLength(256);
        builder.Property(account => account.AccessTokenSecretRef).HasColumnName("access_token_secret_ref").HasColumnType("nvarchar(max)");
        builder.Property(account => account.WebhookSecretRef).HasColumnName("webhook_secret_ref").HasColumnType("nvarchar(max)");
        builder.Property(account => account.WebhookRouteKey).HasColumnName("webhook_route_key");
        builder.Property(account => account.ReturnUrl).HasColumnName("return_url").HasColumnType("nvarchar(max)");
        builder.Property(account => account.RowVersion).HasColumnName("row_version").IsRowVersion();
        builder.Property(account => account.Version).HasColumnName("version");
        builder.Property(account => account.UpdatedAt).HasColumnName("updated_at");
    }
}

internal sealed class SellerAccountOperationConfiguration
    : IEntityTypeConfiguration<SellerAccountOperation>
{
    public void Configure(EntityTypeBuilder<SellerAccountOperation> builder)
    {
        builder.ToTable("seller_account_operations");
        builder.HasKey(operation => operation.Id);
        builder.Property(operation => operation.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(operation => operation.TenantId).HasColumnName("tenant_id");
        builder.Property(operation => operation.Environment).HasColumnName("environment").HasMaxLength(32);
        builder.Property(operation => operation.RequestHash).HasColumnName("request_hash");
        builder.Property(operation => operation.SellerAssociationId).HasColumnName("seller_association_id");
        builder.Property(operation => operation.ResponseJson).HasColumnName("response_json").HasColumnType("nvarchar(max)");
        builder.Property(operation => operation.Actor).HasColumnName("actor").HasMaxLength(256);
        builder.Property(operation => operation.CompletedAt).HasColumnName("completed_at");
    }
}
