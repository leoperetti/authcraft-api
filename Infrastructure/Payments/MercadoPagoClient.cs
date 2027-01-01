using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Infrastructure.Payments;

public sealed class MercadoPagoOptions
{
    public const string SectionName = "MercadoPago";
    public bool Enabled { get; set; }
    public string AccessToken { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public string Environment { get; set; } = "test";
    public string BaseUrl { get; set; } = "https://api.mercadopago.com";
    public string ReturnUrl { get; set; } = string.Empty;
    public string NotificationUrl { get; set; } = string.Empty;
    public long TenantId { get; set; }
    public string ServiceSecret { get; set; } = string.Empty;
    public string ServiceSubject { get; set; } = "cekide";
    public int SearchPageSize { get; set; } = 100;
    public int PreventiveSearchLimit { get; set; } = 10000;
    public List<PaymentServiceIdentityOptions> ServiceIdentities { get; set; } = [];
}

public sealed class PaymentServiceIdentityOptions
{
    public string Subject { get; set; } = string.Empty;
    public string Secret { get; set; } = string.Empty;
    public long TenantId { get; set; }
    public string Environment { get; set; } = "test";
}

public sealed record MercadoPagoPreference(string Id, string CheckoutUrl);

public sealed record MercadoPagoPaymentSummary(string Id);

public sealed record MercadoPagoSearchPage(
    IReadOnlyList<MercadoPagoPaymentSummary> Results,
    int Total);

public sealed record MercadoPagoPayment(
    string Id,
    string AccountId,
    Guid ExternalReference,
    string Status,
    string? StatusDetail,
    decimal Amount,
    decimal? RefundedAmount,
    string Currency,
    DateTimeOffset UpdatedAt);

public sealed record MercadoPagoConnection(
    Guid SellerAssociationId,
    long TenantId,
    string AccessToken,
    string WebhookSecret,
    string AccountId,
    string ReturnUrl,
    string NotificationUrl);

public interface IMercadoPagoClient
{
    Task<MercadoPagoPreference> CreatePreferenceAsync(
        MercadoPagoConnection connection,
        Guid attemptId,
        decimal amount,
        string currency,
        CancellationToken cancellationToken = default)
        => CreatePreferenceAsync(attemptId, amount, currency, cancellationToken);
    Task<MercadoPagoPreference> CreatePreferenceAsync(
        Guid attemptId,
        decimal amount,
        string currency,
        CancellationToken cancellationToken = default);
    Task<MercadoPagoSearchPage> SearchAsync(
        MercadoPagoConnection connection,
        Guid externalReference,
        DateTimeOffset begin,
        DateTimeOffset end,
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
        => SearchAsync(externalReference, begin, end, offset, limit, cancellationToken);
    Task<MercadoPagoPayment> GetPaymentAsync(
        MercadoPagoConnection connection,
        string paymentId,
        CancellationToken cancellationToken = default)
        => GetPaymentAsync(paymentId, cancellationToken);
    Task<MercadoPagoSearchPage> SearchAsync(
        Guid externalReference,
        DateTimeOffset begin,
        DateTimeOffset end,
        int offset,
        int limit,
        CancellationToken cancellationToken = default);
    Task<MercadoPagoPayment> GetPaymentAsync(
        string paymentId, CancellationToken cancellationToken = default);
}

public sealed class MercadoPagoProviderException : Exception
{
    public MercadoPagoProviderException(
        string message, HttpStatusCode? statusCode = null, TimeSpan? retryAfter = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        RetryAfter = retryAfter;
    }

    public HttpStatusCode? StatusCode { get; }
    public TimeSpan? RetryAfter { get; }
}

public sealed class MercadoPagoClient : IMercadoPagoClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _httpClient;
    private readonly MercadoPagoOptions _options;

    public MercadoPagoClient(HttpClient httpClient, MercadoPagoOptions options)
    {
        _httpClient = httpClient;
        _options = options;
        _httpClient.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
        if (!string.IsNullOrWhiteSpace(options.AccessToken))
        {
            _httpClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", options.AccessToken);
        }
    }

    private string? SelectCheckoutUrl(PreferenceResponse? preference)
    {
        if (preference is null)
        {
            return null;
        }

        var checkoutUrl = _options.Environment.Equals(
            "test", StringComparison.OrdinalIgnoreCase)
            ? preference.SandboxInitPoint
            : preference.InitPoint;
        return string.IsNullOrWhiteSpace(checkoutUrl) ? null : checkoutUrl;
    }

    public async Task<MercadoPagoPreference> CreatePreferenceAsync(
        Guid attemptId, decimal amount, string currency,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var request = new
        {
            items = new[]
            {
                new
                {
                    id = attemptId.ToString(),
                    title = "Pago",
                    quantity = 1,
                    unit_price = amount,
                    currency_id = currency
                }
            },
            external_reference = attemptId.ToString(),
            back_urls = new
            {
                success = _options.ReturnUrl,
                pending = _options.ReturnUrl,
                failure = _options.ReturnUrl
            },
            auto_return = "approved",
            notification_url = _options.NotificationUrl
        };

        using var response = await _httpClient.PostAsJsonAsync(
            "checkout/preferences", request, JsonOptions, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var preference = await response.Content.ReadFromJsonAsync<PreferenceResponse>(
            JsonOptions, cancellationToken);
        var checkoutUrl = SelectCheckoutUrl(preference);
        if (preference is null ||
            string.IsNullOrWhiteSpace(preference.Id) ||
            checkoutUrl is null)
        {
            throw new MercadoPagoProviderException(
                "Mercado Pago devolvió una preferencia sin identificador o URL.");
        }

        return new MercadoPagoPreference(preference.Id, checkoutUrl);
    }

    public async Task<MercadoPagoPreference> CreatePreferenceAsync(
        MercadoPagoConnection connection,
        Guid attemptId,
        decimal amount,
        string currency,
        CancellationToken cancellationToken = default)
    {
        if (connection.SellerAssociationId == Guid.Empty ||
            string.IsNullOrWhiteSpace(connection.AccessToken) ||
            !Uri.TryCreate(connection.ReturnUrl, UriKind.Absolute, out var returnUri) ||
            returnUri.Scheme != Uri.UriSchemeHttps ||
            !Uri.TryCreate(connection.NotificationUrl, UriKind.Absolute, out var notificationUri) ||
            notificationUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new MercadoPagoProviderException(
                "La cuenta vendedora o sus URLs no son válidas.",
                HttpStatusCode.ServiceUnavailable);
        }

        var request = new
        {
            items = new[]
            {
                new
                {
                    id = attemptId.ToString(),
                    title = "Pago",
                    quantity = 1,
                    unit_price = amount,
                    currency_id = currency
                }
            },
            external_reference = attemptId.ToString(),
            back_urls = new
            {
                success = connection.ReturnUrl,
                pending = connection.ReturnUrl,
                failure = connection.ReturnUrl
            },
            auto_return = "approved",
            notification_url = connection.NotificationUrl
        };
        using var message = new HttpRequestMessage(
            HttpMethod.Post, "checkout/preferences")
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        message.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", connection.AccessToken);
        using var response = await _httpClient.SendAsync(message, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var preference = await response.Content.ReadFromJsonAsync<PreferenceResponse>(
            JsonOptions, cancellationToken);
        var checkoutUrl = SelectCheckoutUrl(preference);
        if (preference is null ||
            string.IsNullOrWhiteSpace(preference.Id) ||
            checkoutUrl is null)
        {
            throw new MercadoPagoProviderException(
                "Mercado Pago devolvió una preferencia sin identificador o URL.");
        }

        return new MercadoPagoPreference(preference.Id, checkoutUrl);
    }

    public async Task<MercadoPagoSearchPage> SearchAsync(
        Guid externalReference,
        DateTimeOffset begin,
        DateTimeOffset end,
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var encodedReference = Uri.EscapeDataString(externalReference.ToString());
        var encodedBegin = Uri.EscapeDataString(
            begin.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"));
        var encodedEnd = Uri.EscapeDataString(
            end.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"));
        var path = "v1/payments/search" +
            $"?external_reference={encodedReference}" +
            "&sort=date_created&criteria=asc&range=date_created" +
            $"&begin_date={encodedBegin}&end_date={encodedEnd}" +
            $"&offset={offset}&limit={limit}";
        using var response = await _httpClient.GetAsync(path, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var body = await response.Content.ReadFromJsonAsync<SearchResponse>(
            JsonOptions, cancellationToken)
            ?? throw new MercadoPagoProviderException("Respuesta de búsqueda inválida.");
        return new MercadoPagoSearchPage(
            (body.Results ?? []).Select(item => new MercadoPagoPaymentSummary(
                ReadIdentifier(item.Id)))
                .Where(item => !string.IsNullOrWhiteSpace(item.Id))
                .ToList(),
            body.Paging?.Total ?? 0);
    }

    public async Task<MercadoPagoSearchPage> SearchAsync(
        MercadoPagoConnection connection,
        Guid externalReference,
        DateTimeOffset begin,
        DateTimeOffset end,
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ValidateScopedConnection(connection);
        var encodedReference = Uri.EscapeDataString(externalReference.ToString());
        var encodedBegin = Uri.EscapeDataString(
            begin.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"));
        var encodedEnd = Uri.EscapeDataString(
            end.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"));
        var path = "v1/payments/search" +
            $"?external_reference={encodedReference}" +
            "&sort=date_created&criteria=asc&range=date_created" +
            $"&begin_date={encodedBegin}&end_date={encodedEnd}" +
            $"&offset={offset}&limit={limit}";
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", connection.AccessToken);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var body = await response.Content.ReadFromJsonAsync<SearchResponse>(
            JsonOptions, cancellationToken)
            ?? throw new MercadoPagoProviderException("Respuesta de búsqueda inválida.");
        return new MercadoPagoSearchPage(
            (body.Results ?? []).Select(item => new MercadoPagoPaymentSummary(ReadIdentifier(item.Id)))
                .Where(item => !string.IsNullOrWhiteSpace(item.Id)).ToList(),
            body.Paging?.Total ?? 0);
    }

    public async Task<MercadoPagoPayment> GetPaymentAsync(
        string paymentId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var response = await _httpClient.GetAsync(
            $"v1/payments/{Uri.EscapeDataString(paymentId)}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var body = await response.Content.ReadFromJsonAsync<PaymentResponse>(
            JsonOptions, cancellationToken)
            ?? throw new MercadoPagoProviderException("Respuesta de pago inválida.");
        if (!Guid.TryParse(body.ExternalReference, out var externalReference))
        {
            throw new MercadoPagoProviderException("El pago no contiene una referencia externa válida.");
        }

        return new MercadoPagoPayment(
            ReadIdentifier(body.Id),
            body.CollectorId.HasValue
                ? ReadIdentifier(body.CollectorId.Value)
                :
                body.AccountId ?? string.Empty,
            externalReference,
            body.Status ?? string.Empty,
            body.StatusDetail,
            body.TransactionAmount,
            body.TransactionAmountRefunded,
            body.CurrencyId ?? string.Empty,
            (body.DateLastUpdated ?? body.DateCreated ?? DateTimeOffset.UtcNow).ToUniversalTime());
    }

    public async Task<MercadoPagoPayment> GetPaymentAsync(
        MercadoPagoConnection connection,
        string paymentId,
        CancellationToken cancellationToken = default)
    {
        ValidateScopedConnection(connection);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"v1/payments/{Uri.EscapeDataString(paymentId)}");
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", connection.AccessToken);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var body = await response.Content.ReadFromJsonAsync<PaymentResponse>(
            JsonOptions, cancellationToken)
            ?? throw new MercadoPagoProviderException("Respuesta de pago inválida.");
        if (!Guid.TryParse(body.ExternalReference, out var externalReference))
        {
            throw new MercadoPagoProviderException(
                "El pago no contiene una referencia externa válida.");
        }
        var payment = new MercadoPagoPayment(
            ReadIdentifier(body.Id),
            body.CollectorId.HasValue
                ? ReadIdentifier(body.CollectorId.Value)
                : body.AccountId ?? string.Empty,
            externalReference,
            body.Status ?? string.Empty,
            body.StatusDetail,
            body.TransactionAmount,
            body.TransactionAmountRefunded,
            body.CurrencyId ?? string.Empty,
            (body.DateLastUpdated ?? body.DateCreated ?? DateTimeOffset.UtcNow).ToUniversalTime());
        if (!string.Equals(payment.AccountId, connection.AccountId, StringComparison.Ordinal))
        {
            throw new MercadoPagoProviderException(
                "El pago devuelto pertenece a otra cuenta vendedora.",
                HttpStatusCode.Conflict);
        }
        return payment;
    }

    private static void ValidateScopedConnection(MercadoPagoConnection connection)
    {
        if (connection.SellerAssociationId == Guid.Empty ||
            string.IsNullOrWhiteSpace(connection.AccessToken) ||
            string.IsNullOrWhiteSpace(connection.AccountId))
        {
            throw new MercadoPagoProviderException(
                "La cuenta vendedora histórica no está disponible.",
                HttpStatusCode.ServiceUnavailable);
        }
    }

    private void EnsureConfigured()
    {
        if (!_options.Enabled || string.IsNullOrWhiteSpace(_options.AccessToken))
        {
            throw new MercadoPagoProviderException(
                "La integración Mercado Pago no está habilitada.", HttpStatusCode.ServiceUnavailable);
        }
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var detail = await response.Content.ReadAsStringAsync(cancellationToken);
        TimeSpan? retryAfter = null;
        if (response.Headers.RetryAfter?.Delta is { } delta)
        {
            retryAfter = delta;
        }
        else if (response.Headers.RetryAfter?.Date is { } date)
        {
            retryAfter = date - DateTimeOffset.UtcNow;
            if (retryAfter < TimeSpan.Zero)
            {
                retryAfter = TimeSpan.Zero;
            }
        }

        throw new MercadoPagoProviderException(
            $"Mercado Pago respondió {(int)response.StatusCode}: {detail}",
            response.StatusCode,
            retryAfter);
    }

    private sealed record PreferenceResponse(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("init_point")] string? InitPoint,
        [property: JsonPropertyName("sandbox_init_point")] string? SandboxInitPoint);

    private sealed record SearchResponse(
        [property: JsonPropertyName("paging")] PagingResponse? Paging,
        [property: JsonPropertyName("results")] List<SearchResultResponse>? Results);

    private sealed record PagingResponse([property: JsonPropertyName("total")] int Total);
    private sealed record SearchResultResponse([property: JsonPropertyName("id")] JsonElement Id);

    private sealed record PaymentResponse(
        [property: JsonPropertyName("id")] JsonElement Id,
        [property: JsonPropertyName("collector_id")] JsonElement? CollectorId,
        [property: JsonPropertyName("account_id")] string? AccountId,
        [property: JsonPropertyName("external_reference")] string? ExternalReference,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("status_detail")] string? StatusDetail,
        [property: JsonPropertyName("transaction_amount")] decimal TransactionAmount,
        [property: JsonPropertyName("transaction_amount_refunded")] decimal? TransactionAmountRefunded,
        [property: JsonPropertyName("currency_id")] string? CurrencyId,
        [property: JsonPropertyName("date_created")] DateTimeOffset? DateCreated,
        [property: JsonPropertyName("date_last_updated")] DateTimeOffset? DateLastUpdated);

    private static string ReadIdentifier(JsonElement identifier)
        => identifier.ValueKind == JsonValueKind.String
            ? identifier.GetString() ?? string.Empty
            : identifier.GetRawText();
}
