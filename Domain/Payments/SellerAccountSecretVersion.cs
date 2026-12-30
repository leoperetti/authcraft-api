namespace Domain.Payments;

public sealed record SellerAccountSecretVersion
{
    public Guid Id { get; init; }
    public Guid SellerAssociationId { get; init; }
    public string WebhookSecretReference { get; init; } = string.Empty;
    public DateTimeOffset ValidFrom { get; init; }
    public DateTimeOffset? ValidUntil { get; init; }
}
