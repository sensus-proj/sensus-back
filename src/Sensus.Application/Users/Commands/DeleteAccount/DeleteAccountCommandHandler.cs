using MediatR;
using Microsoft.Extensions.Logging;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Users.Commands.EraseAccountData;
using Sensus.Application.Users.Common;
using Sensus.Domain.Common;
using Sensus.Domain.Repositories;

namespace Sensus.Application.Users.Commands.DeleteAccount;

/// <summary>
/// Eliminación de cuenta con borrado físico (Spec 064). Primero bloquea la cuenta (FR-064-01) y después ejecuta
/// la cascada de borrado (FR-064-02). Si la cascada falla, la cuenta queda bloqueada y la purga programada la
/// completa (FR-064-05), de modo que nunca queda utilizable ni con datos a medio borrar de forma permanente.
/// </summary>
public sealed class DeleteAccountCommandHandler : IRequestHandler<DeleteAccountCommand, Result>
{
    private static readonly TimeSpan DefaultAccessTokenRevocationTtl = TimeSpan.FromMinutes(15);

    private readonly IUserRepository _userRepository;
    private readonly ICurrentUserService _currentUserService;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ISender _sender;
    private readonly ICacheService? _cacheService;
    private readonly ILogger<DeleteAccountCommandHandler>? _logger;
    private readonly ICorrelationIdAccessor? _correlationIdAccessor;

    public DeleteAccountCommandHandler(
        IUserRepository userRepository,
        ICurrentUserService currentUserService,
        IPasswordHasher passwordHasher,
        IDateTimeProvider dateTimeProvider,
        ISender sender,
        ICacheService? cacheService = null,
        ILogger<DeleteAccountCommandHandler>? logger = null,
        ICorrelationIdAccessor? correlationIdAccessor = null)
    {
        _userRepository = userRepository;
        _currentUserService = currentUserService;
        _passwordHasher = passwordHasher;
        _dateTimeProvider = dateTimeProvider;
        _sender = sender;
        _cacheService = cacheService;
        _logger = logger;
        _correlationIdAccessor = correlationIdAccessor;
    }

    public async Task<Result> Handle(DeleteAccountCommand request, CancellationToken cancellationToken)
    {
        var rawUserId = _currentUserService.UserId;
        if (string.IsNullOrWhiteSpace(rawUserId) || !Guid.TryParse(rawUserId, out var userId))
        {
            return Result.Failure(Error.Unauthorized("Auth.Unauthorized", "Se requiere sesión activa para eliminar la cuenta."));
        }

        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return Result.Failure(Error.NotFound("User.NotFound", "No se encontró el usuario a eliminar."));
        }

        // Re-autenticación obligatoria con contraseña actual para evitar eliminaciones maliciosas
        var isPasswordValid = _passwordHasher.VerifyPassword(request.Password, user.PasswordHash);
        if (!isPasswordValid)
        {
            return Result.Failure(Error.Unauthorized("Auth.InvalidCredentials", "La contraseña provista para confirmar la eliminación es incorrecta."));
        }

        // FR-064-01: bloqueo previo. Doble invalidación (antes y después de persistir) para que una petición
        // concurrente no deje en caché una instantánea anterior a la baja.
        DateTime now = _dateTimeProvider.UtcNow;
        await _cacheService.InvalidateJwtSessionAsync(userId, _logger, cancellationToken);
        user.MarkAsDeleted(now);
        bool marked = await _userRepository.MarkAsDeletedAsync(
            userId,
            user.DeletedAtUtc!.Value,
            user.SecurityStamp,
            cancellationToken);
        await _cacheService.InvalidateJwtSessionAsync(userId, _logger, cancellationToken);
        await _cacheService.RevokeAccessTokenAsync(
            _currentUserService.TokenId,
            _currentUserService.TokenExpiresAtUtc,
            now,
            DefaultAccessTokenRevocationTtl,
            cancellationToken);

        if (marked)
        {
            _logger?.LogInformation(
                "SecurityAudit AccountDeletionRequested UserId={UserId} Result=Success CorrelationId={CorrelationId}",
                userId,
                _correlationIdAccessor?.CorrelationId ?? "unknown");
        }

        // FR-064-02: borrado físico en cascada. Un fallo aquí no reabre la cuenta: queda bloqueada y la purga
        // programada completa el borrado (FR-064-05, NFR-064-03).
        try
        {
            Result erased = await _sender.Send(new EraseAccountDataCommand(userId), cancellationToken);
            if (erased.IsFailure)
            {
                LogErasureDeferred(userId, erased.Error.Code);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogError(ex, "Falló la cascada de borrado; la purga programada la completará.");
            LogErasureDeferred(userId, "Exception");
        }

        return Result.Success();
    }

    private void LogErasureDeferred(Guid userId, string reason) =>
        _logger?.LogWarning(
            "SecurityAudit AccountErasureDeferred UserId={UserId} Reason={Reason} Result=Deferred CorrelationId={CorrelationId}",
            userId,
            reason,
            _correlationIdAccessor?.CorrelationId ?? "unknown");
}
