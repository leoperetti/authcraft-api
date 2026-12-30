using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Audit;
using Domain.Audit;
using Domain.Payments;
using Infrastructure.Data;
using Infrastructure.Payments;
using Infrastructure.Repositories;
using Infrastructure.Repositories.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Services;

public sealed record SaveSellerAccountRequest(
    string ProviderAccountId,
    string AccessToken,
    string WebhookSecret,
    int? ExpectedVersion);

public sealed record SellerAccountResponse(
    long TenantId,
    string Environment,
    SellerAccountMetadata? Account);

public sealed record SellerAccountMetadata(
    Guid Id,
    string ProviderAccountId,
    string Status,
    int Version,
    DateTimeOffset UpdatedAt);

public sealed class SellerAccountValidationException(string message) : Exception(message);
public sealed class SellerAccountNotFoundException(string message) : Exception(message);
public sealed class SellerAccountConflictException(string message) : Exception(message);

public sealed class SellerAccountService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ITenantRepository _tenantRepository;
    private readonly SellerAccountRepository.IRepository _sellerRepository;
    private readonly SellerAccountOperationRepository.IRepository _operationRepository;
    private readonly SellerAccountSecretVersionRepository.IRepository _secretVersionRepository;
    private readonly SellerAccountSecretStore.IStore _secretStore;
    private readonly MercadoPagoAccountValidator.IValidator _providerValidator;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditService _auditService;
    private readonly SellerAccountAdministrationOptions _options;
    private readonly MercadoPagoOptions _paymentOptions;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SellerAccountService> _logger;

    public SellerAccountService(
        ITenantRepository tenantRepository,
        SellerAccountRepository.IRepository sellerRepository,
        SellerAccountOperationRepository.IRepository operationRepository,
        SellerAccountSecretVersionRepository.IRepository secretVersionRepository,
        SellerAccountSecretStore.IStore secretStore,
        MercadoPagoAccountValidator.IValidator providerValidator,
        IUnitOfWork unitOfWork,
        IAuditService auditService,
        SellerAccountAdministrationOptions options,
        MercadoPagoOptions paymentOptions,
        TimeProvider timeProvider,
        ILogger<SellerAccountService> logger)
    {
        _tenantRepository = tenantRepository;
        _sellerRepository = sellerRepository;
        _operationRepository = operationRepository;
        _secretVersionRepository = secretVersionRepository;
        _secretStore = secretStore;
        _providerValidator = providerValidator;
        _unitOfWork = unitOfWork;
        _auditService = auditService;
        _options = options;
        _paymentOptions = paymentOptions;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<SellerAccountResponse> GetAsync(
        long tenantId, CancellationToken cancellationToken = default)
    {
        await RequireTenantAsync(tenantId, cancellationToken);
        var environment = _paymentOptions.Environment;
        var account = await _sellerRepository.GetActiveAsync(
            tenantId, environment, cancellationToken);
        return Map(tenantId, environment, account);
    }

    public async Task<SellerAccountResponse> SaveAsync(
        long tenantId,
        Guid idempotencyKey,
        SaveSellerAccountRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        Validate(request, actor);
        request = request with
        {
            ProviderAccountId = request.ProviderAccountId.Trim(),
            AccessToken = request.AccessToken.Trim(),
            WebhookSecret = request.WebhookSecret.Trim()
        };
        if (_options.WebhookSignatureTransition <= TimeSpan.Zero)
        {
            throw new InvalidOperationException(
                "SellerAccounts:WebhookSignatureTransition debe ser mayor que cero.");
        }
        await RequireTenantAsync(tenantId, cancellationToken);
        var environment = _paymentOptions.Environment;
        var requestHash = HashRequest(tenantId, environment, request);
        var existingOperation = await _operationRepository.GetAsync(
            idempotencyKey, tenantId, environment, cancellationToken);
        if (existingOperation is not null)
        {
            return ReuseOperation(existingOperation, requestHash);
        }

        var active = await _sellerRepository.GetActiveAsync(
            tenantId, environment, cancellationToken);
        ValidateExpectedVersion(active, request.ExpectedVersion);
        var returnUrl = _options.GetReturnUrl(tenantId, environment);
        if (!Uri.TryCreate(returnUrl, UriKind.Absolute, out var returnUri) ||
            returnUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new SellerAccountValidationException(
                "No existe una URL de retorno HTTPS aprobada para el tenant y entorno.");
        }

        var verifiedAccountId = await _providerValidator.GetAccountIdAsync(
            request.AccessToken, cancellationToken);
        if (!string.Equals(
                verifiedAccountId, request.ProviderAccountId, StringComparison.Ordinal))
        {
            throw new SellerAccountValidationException(
                "La identidad validada del proveedor no coincide con el ID solicitado.");
        }

        SellerAccountSecretReferences? prepared = null;
        var committed = false;
        try
        {
            prepared = await _secretStore.PrepareAsync(
                idempotencyKey,
                environment,
                request.AccessToken,
                request.WebhookSecret,
                cancellationToken);
            var transactionResult = await _unitOfWork.ExecuteInTransactionAsync(async _ =>
            {
                var operation = await _operationRepository.GetAsync(
                    idempotencyKey, tenantId, environment, cancellationToken);
                if (operation is not null)
                {
                    return (ReuseOperation(operation, requestHash), false);
                }

                var current = await _sellerRepository.GetActiveTrackedAsync(
                    tenantId, environment, cancellationToken);
                ValidateExpectedVersion(current, request.ExpectedVersion);
                var now = _timeProvider.GetUtcNow();
                SellerAccount selected;
                if (current is not null &&
                    string.Equals(current.ProviderAccountId, request.ProviderAccountId,
                        StringComparison.Ordinal))
                {
                    var previous = await _secretVersionRepository.GetCurrentTrackedAsync(
                        current.Id, current.WebhookSecretRef, cancellationToken);
                    var transitionEnd = now.Add(_options.WebhookSignatureTransition);
                    if (previous is null)
                    {
                        _secretVersionRepository.Add(new SellerAccountSecretVersion
                        {
                            Id = Guid.NewGuid(),
                            SellerAssociationId = current.Id,
                            WebhookSecretReference = current.WebhookSecretRef,
                            ValidFrom = now,
                            ValidUntil = transitionEnd
                        });
                    }
                    else
                    {
                        _secretVersionRepository.Update(previous with
                        {
                            ValidUntil = transitionEnd
                        });
                    }
                    selected = current with
                    {
                        AccessTokenSecretRef = prepared.AccessTokenReference,
                        WebhookSecretRef = prepared.WebhookSecretReference,
                        Version = current.Version + 1,
                        UpdatedAt = now
                    };
                    _sellerRepository.Update(selected);
                }
                else
                {
                    if (current is not null)
                    {
                        _sellerRepository.Update(current with
                        {
                            Status = "retained",
                            UpdatedAt = now
                        });
                    }

                    selected = new SellerAccount
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        Environment = environment,
                        ProviderAccountId = request.ProviderAccountId.Trim(),
                        Status = "active",
                        CreatedAt = now,
                        CreatedBy = actor,
                        AccessTokenSecretRef = prepared.AccessTokenReference,
                        WebhookSecretRef = prepared.WebhookSecretReference,
                        WebhookRouteKey = Guid.NewGuid(),
                        ReturnUrl = returnUri.AbsoluteUri,
                        Version = (current?.Version ?? 0) + 1,
                        UpdatedAt = now
                    };
                    _sellerRepository.Add(selected);
                }

                var response = Map(tenantId, environment, selected);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                _secretVersionRepository.Add(new SellerAccountSecretVersion
                {
                    Id = Guid.NewGuid(),
                    SellerAssociationId = selected.Id,
                    WebhookSecretReference = prepared.WebhookSecretReference,
                    ValidFrom = now
                });
                _operationRepository.Add(new SellerAccountOperation
                {
                    Id = idempotencyKey,
                    TenantId = tenantId,
                    Environment = environment,
                    RequestHash = requestHash,
                    SellerAssociationId = selected.Id,
                    ResponseJson = JsonSerializer.Serialize(response, JsonOptions),
                    Actor = actor,
                    CompletedAt = now
                });
                await _auditService.LogAsync(new AuditEntry
                {
                    Action = current is null ? "SellerAccountCreated" :
                        selected.Id == current.Id ? "SellerAccountRotated" : "SellerAccountReplaced",
                    EntityType = "SellerAccount",
                    EntityId = selected.Id.ToString(),
                    OldValues = current is null
                        ? null
                        : new
                        {
                            providerAccountId = current.ProviderAccountId,
                            version = current.Version,
                            status = current.Status
                        },
                    NewValues = new
                    {
                        providerAccountId = selected.ProviderAccountId,
                        version = selected.Version,
                        status = selected.Status
                    },
                    Success = true
                }, cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                return (response, true);
            }, cancellationToken);
            committed = true;
            if (!transactionResult.Item2)
            {
                await CleanupAfterRecoveredOperationAsync(
                    idempotencyKey, prepared, cancellationToken);
            }
            return transactionResult.Item1;
        }
        catch (DbUpdateConcurrencyException)
        {
            await CleanupBeforeCommitAsync(idempotencyKey, prepared, cancellationToken);
            throw new SellerAccountConflictException(
                "La cuenta fue modificada por otra operación.");
        }
        catch (DbUpdateException exception)
        {
            await CleanupBeforeCommitAsync(idempotencyKey, prepared, cancellationToken);
            if (exception.InnerException?.Message.Contains(
                    "seller_account_operations", StringComparison.OrdinalIgnoreCase) == true)
            {
                var completed = await _operationRepository.GetAsync(
                    idempotencyKey, tenantId, environment, cancellationToken);
                if (completed is not null)
                {
                    return ReuseOperation(completed, requestHash);
                }
            }
            throw new SellerAccountConflictException(
                "La cuenta, la versión o la reserva del proveedor están en conflicto.");
        }
        finally
        {
            if (!committed && prepared is null)
            {
                try
                {
                    await _secretStore.DeleteOrphansForOperationAsync(
                        idempotencyKey, cancellationToken);
                }
                catch (Exception cleanupException)
                {
                    _logger.LogWarning(
                        cleanupException,
                        "Seller credential orphan cleanup failed for operation {OperationId}.",
                        idempotencyKey);
                }
            }
        }
    }

    private static void Validate(SaveSellerAccountRequest request, string actor)
    {
        if (string.IsNullOrWhiteSpace(actor) ||
            string.IsNullOrWhiteSpace(request.ProviderAccountId) ||
            string.IsNullOrWhiteSpace(request.AccessToken) ||
            string.IsNullOrWhiteSpace(request.WebhookSecret))
        {
            throw new SellerAccountValidationException(
                "El actor, el ID de cuenta y las credenciales son obligatorios.");
        }
        if (request.ExpectedVersion < 0)
        {
            throw new SellerAccountValidationException("La versión esperada no es válida.");
        }
    }

    private static void ValidateExpectedVersion(
        SellerAccount? active, int? expectedVersion)
    {
        if ((active is null && expectedVersion is not null) ||
            (active is not null && active.Version != expectedVersion))
        {
            throw new SellerAccountConflictException(
                "La versión esperada no coincide con la cuenta activa.");
        }
    }

    private async Task CleanupBeforeCommitAsync(
        Guid operationId,
        SellerAccountSecretReferences? references,
        CancellationToken cancellationToken)
    {
        try
        {
            if (references is not null)
            {
                await _secretStore.DeleteOrphanAsync(references, cancellationToken);
            }
            else
            {
                await _secretStore.DeleteOrphansForOperationAsync(operationId, cancellationToken);
            }
        }
        catch (Exception cleanupException)
        {
            _logger.LogWarning(
                cleanupException,
                "Seller credential cleanup failed for operation {OperationId}.",
                operationId);
        }
    }

    private async Task CleanupAfterRecoveredOperationAsync(
        Guid operationId,
        SellerAccountSecretReferences? references,
        CancellationToken cancellationToken)
    {
        try
        {
            if (references is not null)
            {
                await _secretStore.DeleteOrphanAsync(references, cancellationToken);
            }
            else
            {
                await _secretStore.DeleteOrphansForOperationAsync(operationId, cancellationToken);
            }
        }
        catch (Exception cleanupException)
        {
            _logger.LogWarning(
                cleanupException,
                "Seller credential cleanup after idempotent recovery failed for operation {OperationId}.",
                operationId);
        }
    }

    private static SellerAccountResponse ReuseOperation(
        SellerAccountOperation operation, byte[] requestHash)
    {
        if (!CryptographicOperations.FixedTimeEquals(operation.RequestHash, requestHash))
        {
            throw new SellerAccountConflictException(
                "La clave idempotente ya se usó con datos diferentes.");
        }

        return JsonSerializer.Deserialize<SellerAccountResponse>(
            operation.ResponseJson, JsonOptions)
            ?? throw new InvalidOperationException(
                "No se pudo recuperar la respuesta idempotente.");
    }

    private async Task RequireTenantAsync(
        long tenantId, CancellationToken cancellationToken)
    {
        if (tenantId <= 0 ||
            await _tenantRepository.GetDomainById(tenantId, cancellationToken) is null)
        {
            throw new SellerAccountNotFoundException("El tenant no existe.");
        }
    }

    private static byte[] HashRequest(
        long tenantId, string environment, SaveSellerAccountRequest request)
    {
        var serialized = JsonSerializer.Serialize(new
        {
            tenantId,
            environment,
            request.ProviderAccountId,
            request.AccessToken,
            request.WebhookSecret,
            request.ExpectedVersion
        }, JsonOptions);
        return SHA256.HashData(Encoding.UTF8.GetBytes(serialized));
    }

    private static SellerAccountResponse Map(
        long tenantId, string environment, SellerAccount? account)
        => new(
            tenantId,
            environment,
            account is null
                ? null
                : new SellerAccountMetadata(
                    account.Id,
                    account.ProviderAccountId,
                    account.Status,
                    account.Version,
                    account.UpdatedAt));
}
