namespace Domain.Payments;

public sealed record SellerAccount
{
    public Guid Id { get; init; }
    public long TenantId { get; init; }
    public string Environment { get; init; } = string.Empty;
    public string ProviderAccountId { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public DateTimeOffset CreatedAt { get; init; }
    public string CreatedBy { get; init; } = string.Empty;
    public string AccessTokenSecretRef { get; init; } = string.Empty;
    public string WebhookSecretRef { get; init; } = string.Empty;
    public Guid WebhookRouteKey { get; init; }
    public string ReturnUrl { get; init; } = string.Empty;
    public byte[] RowVersion { get; init; } = [];
    public int Version { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public sealed record SellerAccountOperation
{
    public Guid Id { get; init; }
    public long TenantId { get; init; }
    public string Environment { get; init; } = string.Empty;
    public byte[] RequestHash { get; init; } = [];
    public Guid SellerAssociationId { get; init; }
    public string ResponseJson { get; init; } = string.Empty;
    public string Actor { get; init; } = string.Empty;
    public DateTimeOffset CompletedAt { get; init; }
}
