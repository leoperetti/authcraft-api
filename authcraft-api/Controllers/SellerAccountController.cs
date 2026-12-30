using System.Security.Claims;
using System.Text.Json;
using Application.Services;
using Infrastructure.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace authcraft_api.Controllers;

[ApiController]
[Route("api/tenants/{tenantId:long}/mercado-pago/account")]
[Authorize(Policy = "SuperadminOnly")]
public sealed class SellerAccountController : ControllerBase
{
    private readonly SellerAccountService _service;

    public SellerAccountController(SellerAccountService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<ActionResult<SellerAccountResponse>> Get(
        long tenantId, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _service.GetAsync(tenantId, cancellationToken));
        }
        catch (SellerAccountNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpPut]
    public async Task<ActionResult<SellerAccountResponse>> Put(
        long tenantId,
        [FromBody] SaveSellerAccountRequest request,
        CancellationToken cancellationToken)
    {
        if (!Request.Headers.TryGetValue("Idempotency-Key", out var rawKey) ||
            !Guid.TryParse(rawKey.ToString(), out var idempotencyKey))
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Solicitud inválida",
                Detail = "Idempotency-Key debe ser un UUID."
            });
        }

        try
        {
            var actor = User.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? User.FindFirstValue("sub")
                ?? string.Empty;
            return Ok(await _service.SaveAsync(
                tenantId, idempotencyKey, request, actor, cancellationToken));
        }
        catch (SellerAccountNotFoundException)
        {
            return NotFound();
        }
        catch (SellerAccountConflictException exception)
        {
            return Conflict(new ProblemDetails
            {
                Title = "Conflicto de cuenta",
                Detail = exception.Message
            });
        }
        catch (SellerAccountValidationException exception)
        {
            return BadRequest(new ProblemDetails
            {
                Title = "Solicitud inválida",
                Detail = exception.Message
            });
        }
        catch (MercadoPagoProviderException exception)
        {
            if (exception.StatusCode is System.Net.HttpStatusCode.BadRequest
                or System.Net.HttpStatusCode.Unauthorized
                or System.Net.HttpStatusCode.Forbidden)
            {
                return BadRequest(new ProblemDetails
                {
                    Title = "Credenciales inválidas",
                    Detail = "No se pudo validar la cuenta vendedora con las credenciales indicadas."
                });
            }
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails
            {
                Title = "Proveedor no disponible",
                Detail = "No se pudo validar la cuenta vendedora."
            });
        }
        catch (SellerAccountSecretStoreException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails
            {
                Title = "Almacén de secretos no disponible",
                Detail = "No se pudieron preparar las credenciales."
            });
        }
        catch (JsonException)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new ProblemDetails
            {
                Title = "Respuesta del proveedor inválida",
                Detail = "Mercado Pago devolvió una respuesta que no pudo validarse."
            });
        }
    }
}
