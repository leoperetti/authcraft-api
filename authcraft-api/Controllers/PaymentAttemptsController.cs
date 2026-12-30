using Application.Services;
using authcraft_api.Authentication;
using Domain.Payments;
using Infrastructure.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace authcraft_api.Controllers;

[ApiController]
[Route("api/payments/attempts")]
[Authorize(
    AuthenticationSchemes = PaymentServiceAuthenticationHandler.Scheme,
    Policy = "PaymentServiceOnly")]
public sealed class PaymentAttemptsController : ControllerBase
{
    private readonly PaymentAttemptService _service;

    public PaymentAttemptsController(PaymentAttemptService service)
    {
        _service = service;
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] CreatePaymentAttemptRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _service.CreateAsync(
                ResolveTenantId(), request, cancellationToken);
            return result.Created
                ? CreatedAtAction(
                    nameof(Get), new { attemptId = result.Response.AttemptId }, result.Response)
                : Ok(result.Response);
        }

        catch (PaymentValidationException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (PaymentConflictException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (MercadoPagoProviderException exception)
        {
            AddRetryAfter(exception);
            return Problem(
                exception.Message,
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    [HttpGet("{attemptId:guid}")]
    public async Task<ActionResult<PaymentAttemptResponse>> Get(
        Guid attemptId, CancellationToken cancellationToken)
    {
        var response = await _service.GetResponseAsync(
            ResolveTenantId(), attemptId, cancellationToken);
        return response is null ? NotFound() : Ok(response);
    }

    [HttpPost("{attemptId:guid}/verify")]
    public async Task<IActionResult> Verify(
        Guid attemptId,
        [FromBody] VerifyPaymentAttemptRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await _service.VerifyAsync(
                ResolveTenantId(), attemptId, request, cancellationToken);
            return response is null ? NotFound() : Ok(response);
        }
        catch (PaymentValidationException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (PaymentConflictException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (MercadoPagoProviderException exception)
        {
            AddRetryAfter(exception);
            return Problem(
                exception.Message,
                statusCode: exception.StatusCode == System.Net.HttpStatusCode.TooManyRequests
                    ? StatusCodes.Status429TooManyRequests
                    : StatusCodes.Status503ServiceUnavailable);
        }
    }

    [HttpPost("{attemptId:guid}/acknowledge")]
    public async Task<IActionResult> Acknowledge(
        Guid attemptId,
        [FromBody] AcknowledgePaymentAttemptRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await _service.AcknowledgeAsync(
                ResolveTenantId(),
                attemptId,
                request,
                User.Identity?.Name ?? "service",
                cancellationToken);
            return response is null ? NotFound() : Ok(response);
        }
        catch (PaymentConflictException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }

    private long ResolveTenantId()
    {
        var rawTenantId = User.FindFirst("tenant_id")?.Value;
        return long.TryParse(rawTenantId, out var tenantId) && tenantId > 0
            ? tenantId
            : throw new InvalidOperationException(
                "La identidad de servicio no tiene un tenant autorizado.");
    }

    private void AddRetryAfter(MercadoPagoProviderException exception)
    {
        if (exception.RetryAfter is { } retryAfter)
        {
            Response.Headers.RetryAfter =
                Math.Max(0, Math.Ceiling(retryAfter.TotalSeconds)).ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
