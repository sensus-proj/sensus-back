using MediatR;
using Microsoft.Extensions.Logging;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Users.Commands.EraseAccountData;
using Sensus.Domain.Common;
using Sensus.Domain.Repositories;

namespace Sensus.Application.Users.Commands.PurgeDeletedAccounts;

/// <summary>
/// Purga de recuperación (Spec 064, FR-064-05): completa la cascada de borrado físico de las cuentas que quedaron
/// bloqueadas (<c>DeletedAtUtc &lt;= cutoff</c>) por un fallo intermedio o por la baja lógica de la spec 060.
/// Solo selecciona cuentas bloqueadas, nunca activas, y es idempotente ante reintentos.
/// </summary>
public sealed class PurgeDeletedAccountsCommandHandler
    : IRequestHandler<PurgeDeletedAccountsCommand, Result<PurgeDeletedAccountsResult>>
{
    /// <summary>Límite de documentos por ejecución para evitar recorridos ilimitados (NFR-060-02).</summary>
    public const int BatchSize = 100;

    private readonly IUserRepository _userRepository;
    private readonly ISender _sender;
    private readonly ILogger<PurgeDeletedAccountsCommandHandler>? _logger;
    private readonly ICorrelationIdAccessor? _correlationIdAccessor;

    public PurgeDeletedAccountsCommandHandler(
        IUserRepository userRepository,
        ISender sender,
        ILogger<PurgeDeletedAccountsCommandHandler>? logger = null,
        ICorrelationIdAccessor? correlationIdAccessor = null)
    {
        _userRepository = userRepository;
        _sender = sender;
        _logger = logger;
        _correlationIdAccessor = correlationIdAccessor;
    }

    public async Task<Result<PurgeDeletedAccountsResult>> Handle(
        PurgeDeletedAccountsCommand request,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> candidates = await _userRepository.GetIdsDeletedBeforeAsync(
            request.CutoffUtc,
            BatchSize,
            cancellationToken);

        int purgedCount = 0;
        foreach (Guid userId in candidates)
        {
            Result erased;
            try
            {
                erased = await _sender.Send(new EraseAccountDataCommand(userId), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Una cuenta problemática no detiene la purga del resto del lote.
                _logger?.LogError(ex, "Falló la purga de una cuenta bloqueada; se reintentará en la siguiente ejecución.");
                continue;
            }

            if (erased.IsFailure)
            {
                continue;
            }

            purgedCount++;
            _logger?.LogInformation(
                "SecurityAudit DeletedAccountPurged UserId={UserId} Result=Success CorrelationId={CorrelationId}",
                userId,
                _correlationIdAccessor?.CorrelationId ?? "unknown");
        }

        return Result.Success(new PurgeDeletedAccountsResult(purgedCount));
    }
}
