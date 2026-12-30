using System.Net;
using Infrastructure.Payments;

namespace authcraft_api.Tests;

public sealed class MercadoPagoClientTests
{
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

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly string _response;

        public RecordingHandler(string response)
        {
            _response = response;
        }

        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_response)
            });
        }
    }
}
