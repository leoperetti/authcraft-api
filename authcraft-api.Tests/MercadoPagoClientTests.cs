using System.Net;
using Infrastructure.Payments;

namespace authcraft_api.Tests;

public sealed class MercadoPagoClientTests
{
    [Theory]
    [InlineData("test", "https://sandbox.mercadopago.test/checkout/123")]
    [InlineData("production", "https://www.mercadopago.test/checkout/123")]
    public async Task CreatePreference_uses_checkout_url_for_configured_environment(
        string environment,
        string expectedCheckoutUrl)
    {
        var handler = new RecordingHandler(
            """
            {
              "id": "123",
              "init_point": "https://www.mercadopago.test/checkout/123",
              "sandbox_init_point": "https://sandbox.mercadopago.test/checkout/123"
            }
            """,
            HttpStatusCode.Created);
        var client = new MercadoPagoClient(
            new HttpClient(handler),
            new MercadoPagoOptions
            {
                Enabled = true,
                Environment = environment,
                AccessToken = "test-token",
                ReturnUrl = "https://consumer.test/return",
                NotificationUrl = "https://authcraft.test/webhook",
                BaseUrl = "https://mercadopago.test"
            });

        var preference = await client.CreatePreferenceAsync(
            new MercadoPagoConnection(
                Guid.NewGuid(),
                1,
                "scoped-access-token",
                "webhook-secret",
                "12345",
                "https://consumer.test/return",
                "https://authcraft.test/webhook"),
            Guid.NewGuid(),
            100m,
            "ARS");

        Assert.Equal(expectedCheckoutUrl, preference.CheckoutUrl);
    }

    [Fact]
    public async Task CreatePreference_rejects_preference_without_sandbox_url_in_test()
    {
        var handler = new RecordingHandler(
            """
            {
              "id": "123",
              "init_point": "https://www.mercadopago.test/checkout/123"
            }
            """,
            HttpStatusCode.Created);
        var client = new MercadoPagoClient(
            new HttpClient(handler),
            new MercadoPagoOptions
            {
                Enabled = true,
                Environment = "test",
                BaseUrl = "https://mercadopago.test"
            });

        await Assert.ThrowsAsync<MercadoPagoProviderException>(
            () => client.CreatePreferenceAsync(
                new MercadoPagoConnection(
                    Guid.NewGuid(),
                    1,
                    "scoped-access-token",
                    "webhook-secret",
                    "12345",
                    "https://consumer.test/return",
                    "https://authcraft.test/webhook"),
                Guid.NewGuid(),
                100m,
                "ARS"));
    }

    [Fact]
    public async Task Search_uses_provider_date_format_with_milliseconds()
    {
        var handler = new RecordingHandler("""{"paging":{"total":0},"results":[]}""");
        var client = new MercadoPagoClient(
            new HttpClient(handler),
            new MercadoPagoOptions
            {
                Enabled = true,
                AccessToken = "test-token",
                BaseUrl = "https://mercadopago.test"
            });
        var reference = Guid.NewGuid();

        await client.SearchAsync(
            reference,
            new DateTimeOffset(2026, 12, 1, 10, 11, 12, 123, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 2, 13, 14, 15, 456, TimeSpan.Zero),
            0,
            100);

        var query = WebUtility.UrlDecode(handler.RequestUri!.Query);
        Assert.Contains("begin_date=2026-12-01T10:11:12.123Z", query);
        Assert.Contains("end_date=2026-12-02T13:14:15.456Z", query);
        Assert.DoesNotContain("000Z", query);
    }

    [Fact]
    public async Task GetPayment_normalizes_provider_timestamp_to_utc()
    {
        var reference = Guid.NewGuid();
        var handler = new RecordingHandler(
            $$"""
            {
              "id": 12345,
              "collector_id": 98765,
              "external_reference": "{{reference}}",
              "status": "approved",
              "status_detail": "accredited",
              "transaction_amount": 100,
              "transaction_amount_refunded": 0,
              "currency_id": "ARS",
              "date_last_updated": "2026-12-09T23:00:00.000-03:00"
            }
            """);
        var client = new MercadoPagoClient(
            new HttpClient(handler),
            new MercadoPagoOptions
            {
                Enabled = true,
                AccessToken = "test-token",
                BaseUrl = "https://mercadopago.test"
            });

        var payment = await client.GetPaymentAsync("12345");

        Assert.Equal(TimeSpan.Zero, payment.UpdatedAt.Offset);
        Assert.Equal(
            new DateTimeOffset(2026, 12, 10, 2, 0, 0, TimeSpan.Zero),
            payment.UpdatedAt);
    }

    [Fact]
    public async Task Too_many_requests_preserves_retry_after()
    {
        var handler = new RecordingHandler(
            """{"message":"rate limit"}""",
            HttpStatusCode.TooManyRequests,
            TimeSpan.FromSeconds(37));
        var client = new MercadoPagoClient(
            new HttpClient(handler),
            new MercadoPagoOptions
            {
                Enabled = true,
                AccessToken = "test-token",
                BaseUrl = "https://mercadopago.test"
            });

        var exception = await Assert.ThrowsAsync<MercadoPagoProviderException>(
            () => client.GetPaymentAsync("12345"));

        Assert.Equal(HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(37), exception.RetryAfter);
    }

    [Fact]
    public async Task Too_many_requests_preserves_http_date_retry_after()
    {
        var retryAt = DateTimeOffset.UtcNow.AddMinutes(2);
        var handler = new RecordingHandler(
            """{"message":"rate limit"}""",
            HttpStatusCode.TooManyRequests,
            retryAt);
        var client = new MercadoPagoClient(
            new HttpClient(handler),
            new MercadoPagoOptions
            {
                Enabled = true,
                AccessToken = "test-token",
                BaseUrl = "https://mercadopago.test"
            });

        var exception = await Assert.ThrowsAsync<MercadoPagoProviderException>(
            () => client.GetPaymentAsync("12345"));

        Assert.Equal(HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.NotNull(exception.RetryAfter);
        Assert.InRange(exception.RetryAfter.Value, TimeSpan.FromSeconds(100), TimeSpan.FromMinutes(2));
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly string _response;
        private readonly HttpStatusCode _statusCode;
        private readonly TimeSpan? _retryAfter;
        private readonly DateTimeOffset? _retryAt;

        public RecordingHandler(
            string response,
            HttpStatusCode statusCode = HttpStatusCode.OK,
            TimeSpan? retryAfter = null,
            DateTimeOffset? retryAt = null)
        {
            _response = response;
            _statusCode = statusCode;
            _retryAfter = retryAfter;
            _retryAt = retryAt;
        }

        public RecordingHandler(
            string response,
            HttpStatusCode statusCode,
            DateTimeOffset retryAt)
            : this(response, statusCode, null, retryAt)
        {
        }

        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            var response = new HttpResponseMessage(_statusCode)
            {
                Content = new StringContent(_response)
            };
            if (_retryAfter is { } retryAfter)
            {
                response.Headers.RetryAfter =
                    new System.Net.Http.Headers.RetryConditionHeaderValue(retryAfter);
            }
            else if (_retryAt is { } retryAt)
            {
                response.Headers.RetryAfter =
                    new System.Net.Http.Headers.RetryConditionHeaderValue(retryAt);
            }
            return Task.FromResult(response);
        }
    }
}
