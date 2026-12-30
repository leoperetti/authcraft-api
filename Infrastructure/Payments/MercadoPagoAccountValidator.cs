using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Infrastructure.Payments;

public sealed class MercadoPagoAccountValidator : MercadoPagoAccountValidator.IValidator
{
    public interface IValidator
    {
        Task<string> GetAccountIdAsync(
            string accessToken, CancellationToken cancellationToken = default);
    }

    private readonly HttpClient _httpClient;

    public MercadoPagoAccountValidator(HttpClient httpClient, MercadoPagoOptions options)
    {
        _httpClient = httpClient;
        _httpClient.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
    }

    public async Task<string> GetAccountIdAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "users/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new MercadoPagoProviderException(
                "No se pudo validar la identidad de la cuenta.",
                response.StatusCode == HttpStatusCode.Unauthorized
                    ? HttpStatusCode.BadRequest
                    : HttpStatusCode.ServiceUnavailable);
        }

        string? identifier;
        try
        {
            var account = await response.Content.ReadFromJsonAsync<AccountResponse>(
                cancellationToken: cancellationToken);
            identifier = account?.Id;
        }
        catch (JsonException exception)
        {
            throw new MercadoPagoProviderException(
                "Mercado Pago devolvió una identidad de cuenta inválida.",
                HttpStatusCode.BadRequest,
                innerException: exception);
        }
        if (string.IsNullOrWhiteSpace(identifier))
        {
            throw new MercadoPagoProviderException(
                "Mercado Pago no devolvió una identidad de cuenta válida.",
                HttpStatusCode.BadRequest);
        }

        return identifier;
    }

    private sealed record AccountResponse(
        [property: JsonPropertyName("id")]
        [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
        long? IdValue)
    {
        [JsonIgnore]
        public string? Id => IdValue?.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
    }
}

public sealed class SellerAccountAdministrationOptions
{
    public const string SectionName = "SellerAccounts";
    public Dictionary<string, Dictionary<string, string>> ReturnUrls { get; init; } = [];
    public TimeSpan WebhookSignatureTransition { get; init; } = TimeSpan.FromDays(7);

    public string? GetReturnUrl(long tenantId, string environment)
        => ReturnUrls.TryGetValue(tenantId.ToString(), out var environments) &&
            environments.TryGetValue(environment, out var returnUrl)
                ? returnUrl
                : null;
}
