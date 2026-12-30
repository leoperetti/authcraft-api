
using System.Text.Json;
using Domain.Payments;
using Infrastructure.Payments;
using Infrastructure.Repositories.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace authcraft_api.Controllers;

[ApiController]
[Route("api/payments/mercadopago")]
public sealed class MercadoPagoWebhookController : ControllerBase
{
    private readonly MercadoPagoOptions _options;
    private readonly IPaymentNotificationRepository _notificationRepository;
    private readonly TimeProvider _timeProvider;
    private readonly SellerAccountCredentialResolver _sellerCredentials;
    private readonly ILogger<MercadoPagoWebhookController> _logger;

    public MercadoPagoWebhookController(
        MercadoPagoOptions options,
        IPaymentNotificationRepository notificationRepository,
        TimeProvider timeProvider,
        SellerAccountCredentialResolver sellerCredentials,
        ILogger<MercadoPagoWebhookController> logger)
    {
        _options = options;
        _notificationRepository = notificationRepository;
        _timeProvider = timeProvider;
        _sellerCredentials = sellerCredentials;
        _logger = logger;
    }

    [AllowAnonymous]
    [HttpPost("webhook")]
    public async Task<IActionResult> Receive(
        [FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var requestId = Request.Headers["x-request-id"].ToString();
        var signature = Request.Headers["x-signature"].ToString();
        var eventType = body.TryGetProperty("type", out var typeElement)
            ? typeElement.GetString()
            : null;
        if (!body.TryGetProperty("data", out var dataElement) ||
            !dataElement.TryGetProperty("id", out var idElement))
        {
            return Problem("Notificación inválida.", statusCode: StatusCodes.Status400BadRequest);
        }

        var bodyPaymentId = idElement.ValueKind == JsonValueKind.String
            ? idElement.GetString()
            : idElement.GetRawText();
        var paymentId = FirstNonEmpty(
            Request.Query["data_id"].ToString(),
            Request.Query["data.id"].ToString(),
            bodyPaymentId);
        MercadoPagoConnection legacyConnection;
        try
        {
            var resolved = await _sellerCredentials.ResolveLegacyAsync(
                _options.TenantId,
                _options.Environment,
                _options.AccountId,
                cancellationToken);
            legacyConnection = resolved.Connection;
        }
        catch (MercadoPagoProviderException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        var legacySecrets = await _sellerCredentials.ResolveLegacyWebhookSecretsAsync(
            legacyConnection, cancellationToken);
        if (string.IsNullOrWhiteSpace(paymentId) ||
            !legacySecrets.Any(secret => MercadoPagoWebhookSignature.Verify(
                secret,
                paymentId,
                requestId,
                signature,
                TimeSpan.FromMinutes(10),
                _timeProvider.GetUtcNow())))
        {
            return Unauthorized();
        }

        var deliveryId = requestId;
        var inserted = await _notificationRepository.AddIfNewAsync(
            new PaymentNotification
            {
                Id = Guid.NewGuid(),
                TenantId = legacyConnection.TenantId,
                SellerAssociationId = legacyConnection.SellerAssociationId,
                DeliveryId = deliveryId,
                ProviderPaymentId = paymentId,
                EventType = eventType,
                ReceivedAt = _timeProvider.GetUtcNow(),
                ProcessingStatus = "pending"
            },
            cancellationToken);

        return inserted ? Ok() : Ok(new { duplicate = true });
    }

    [AllowAnonymous]
    [HttpPost("webhook/{routeKey:guid}")]
    public async Task<IActionResult> ReceiveForSeller(
        Guid routeKey,
        [FromBody] JsonElement body,
        CancellationToken cancellationToken)
    {
        MercadoPagoConnection connection;
        IReadOnlyList<string> webhookSecrets;
        try
        {
            var resolved = await _sellerCredentials.ResolveByRouteAsync(
                routeKey, _options.Environment, cancellationToken);
            connection = resolved.Connection;
            webhookSecrets = resolved.WebhookSecrets;
        }
        catch (MercadoPagoProviderException)
        {
            return NotFound();
        }

        var requestId = Request.Headers["x-request-id"].ToString();
        var signature = Request.Headers["x-signature"].ToString();
        var eventType = body.TryGetProperty("type", out var typeElement)
            ? typeElement.GetString()
            : null;
        if (!body.TryGetProperty("data", out var dataElement) ||
            !dataElement.TryGetProperty("id", out var idElement))
        {
            return Problem("Notificación inválida.", statusCode: StatusCodes.Status400BadRequest);
        }

        var bodyPaymentId = idElement.ValueKind == JsonValueKind.String
            ? idElement.GetString()
            : idElement.GetRawText();
        var paymentId = FirstNonEmpty(
            Request.Query["data_id"].ToString(),
            Request.Query["data.id"].ToString(),
            bodyPaymentId);
        var verification = webhookSecrets
            .Select(secret => MercadoPagoWebhookSignature.Diagnose(
                secret,
                paymentId,
                requestId,
                signature,
                TimeSpan.FromMinutes(10),
                _timeProvider.GetUtcNow()))
            .ToList();
        if (string.IsNullOrWhiteSpace(paymentId) ||
            !verification.Contains("valid", StringComparer.Ordinal))
        {
            _logger.LogWarning(
                "Mercado Pago webhook rejected for seller association {SellerAssociationId}: {Reason}. HeaderNames={HeaderNames}; RequestIdLength={RequestIdLength}; SignatureLength={SignatureLength}; QueryHasDataId={QueryHasDataId}; QueryHasDotDataId={QueryHasDotDataId}.",
                connection.SellerAssociationId,
                verification.Distinct().Order().FirstOrDefault() ?? "invalid_resource",
                string.Join(",", Request.Headers.Keys.Order()),
                requestId.Length,
                signature.Length,
                Request.Query.ContainsKey("data_id"),
                Request.Query.ContainsKey("data.id"));
            return Unauthorized();
        }

        var inserted = await _notificationRepository.AddIfNewAsync(
            new PaymentNotification
            {
                Id = Guid.NewGuid(),
                TenantId = connection.TenantId,
                SellerAssociationId = connection.SellerAssociationId,
                DeliveryId = requestId,
                ProviderPaymentId = paymentId,
                EventType = eventType,
                ReceivedAt = _timeProvider.GetUtcNow(),
                ProcessingStatus = "pending"
            },
            cancellationToken);
        return inserted ? Ok() : Ok(new { duplicate = true });
    }

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}
