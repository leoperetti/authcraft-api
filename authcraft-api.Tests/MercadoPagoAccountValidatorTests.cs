using System.Net;
using System.Text;
using Infrastructure.Payments;

namespace authcraft_api.Tests;

public sealed class MercadoPagoAccountValidatorTests
{
    [Theory]
    [InlineData("""{"id":3914527960}""")]
    [InlineData("""{"id":"3914527960"}""")]
    public async Task AcceptsNumericOrStringAccountIdentifier(string json)
    {
        var handler = new StubHandler(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        var validator = new MercadoPagoAccountValidator(
            new HttpClient(handler),
            new MercadoPagoOptions { BaseUrl = "https://mercadopago.test" });

        var accountId = await validator.GetAccountIdAsync("sensitive-token");

        Assert.Equal("3914527960", accountId);
        Assert.Equal("Bearer sensitive-token",
            handler.Request?.Headers.Authorization?.ToString());
    }

    [Fact]
    public async Task InvalidProviderBodyFailsWithoutReturningProviderPayload()
    {
        const string providerPayload = "{\"id\":{\"unexpected\":\"payload\"}}";
        var handler = new StubHandler(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(providerPayload, Encoding.UTF8, "application/json")
            });
        var validator = new MercadoPagoAccountValidator(
            new HttpClient(handler),
            new MercadoPagoOptions { BaseUrl = "https://mercadopago.test" });

        var error = await Assert.ThrowsAsync<MercadoPagoProviderException>(
            () => validator.GetAccountIdAsync("sensitive-token"));

        Assert.DoesNotContain(providerPayload, error.Message);
        Assert.DoesNotContain("sensitive-token", error.Message);
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
    }

    private sealed class StubHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(response);
        }
    }
}
