using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Infrastructure.Payments;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace authcraft_api.Authentication;

public sealed class PaymentServiceAuthenticationHandler
    : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public new const string Scheme = "PaymentService";
    public const string HeaderName = "X-Payment-Service-Key";
    private readonly MercadoPagoOptions _options;

    public PaymentServiceAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        MercadoPagoOptions paymentOptions)
        : base(options, logger, encoder)
    {
        _options = paymentOptions;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HeaderName, out var suppliedValues))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var supplied = suppliedValues.ToString();
        var identities = _options.ServiceIdentities
            .Where(identity => FixedTimeEquals(supplied, identity.Secret))
            .ToList();
        PaymentServiceIdentityOptions? identity;
        if (identities.Count == 1)
        {
            identity = identities[0];
        }
        else if (identities.Count == 0 && FixedTimeEquals(supplied, _options.ServiceSecret))
        {
            identity = new PaymentServiceIdentityOptions
            {
                Subject = _options.ServiceSubject,
                Secret = _options.ServiceSecret,
                TenantId = _options.TenantId,
                Environment = _options.Environment
            };
        }
        else
        {
            return Task.FromResult(AuthenticateResult.Fail("Identidad de servicio inválida."));
        }

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, identity.Subject),
            new Claim(ClaimTypes.Name, identity.Subject),
            new Claim("payment_service", "true"),
            new Claim("tenant_id", identity.TenantId.ToString()),
            new Claim("payment_environment", identity.Environment)
        };
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(claims, Scheme));
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(principal, Scheme)));
    }

    private static bool FixedTimeEquals(string supplied, string expected)
    {
        var suppliedBytes = Encoding.UTF8.GetBytes(supplied);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        if (suppliedBytes.Length != expectedBytes.Length)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(suppliedBytes, expectedBytes);
    }
}
