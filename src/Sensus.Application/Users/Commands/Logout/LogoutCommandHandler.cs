using MediatR;
using Sensus.Application.Common.Interfaces;
using Sensus.Application.Users.Common;
using Sensus.Domain.Common;
using Sensus.Domain.Repositories;

namespace Sensus.Application.Users.Commands.Logout;

/// <summary>
/// Manejador para el cierre de sesión que rota el SecurityStamp del usuario e invalida
/// la sesión en Redis/Valkey y la lista de revocación jti con fallback a MongoDB (FR-004-01 / FR-004-04).
/// </summary>
public sealed class LogoutCommandHandler : IRequestHandler<LogoutCommand, Result>
{
    private static readonly TimeSpan DefaultAccessTokenRevocationTtl = TimeSpan.FromMinutes(15);

    private readonly IUserRepository _userRepository;
    private readonly ICurrentUserService _currentUserService;
    private readonly IDeviceRepository _deviceRepository;
    private readonly IRefreshTokenRepository? _refreshTokenRepository;
    private readonly IDateTimeProvider? _dateTimeProvider;
    private readonly ICacheService? _cacheService;

    public LogoutCommandHandler(
        IUserRepository userRepository,
        ICurrentUserService currentUserService,
        IDeviceRepository deviceRepository,
        IRefreshTokenRepository? refreshTokenRepository = null,
        IDateTimeProvider? dateTimeProvider = null,
        ICacheService? cacheService = null)
    {
        _userRepository = userRepository;
        _currentUserService = currentUserService;
        _deviceRepository = deviceRepository;
        _refreshTokenRepository = refreshTokenRepository;
        _dateTimeProvider = dateTimeProvider;
        _cacheService = cacheService;
    }

    public async Task<Result> Handle(LogoutCommand request, CancellationToken cancellationToken)
    {
        var rawUserId = _currentUserService.UserId;
        if (string.IsNullOrWhiteSpace(rawUserId) || !Guid.TryParse(rawUserId, out var userId))
        {
            return Result.Failure(Error.Unauthorized("Auth.Unauthorized", "Se requiere una sesión activa para cerrar sesión."));
        }

        if (request.DeviceId is { } deviceId && (string.IsNullOrWhiteSpace(deviceId) || deviceId.Length > 100))
        {
            return Result.Failure(Error.Validation("Device.InvalidDeviceId", "El identificador del dispositivo es inválido."));
        }

        DateTime nowUtc = _dateTimeProvider?.UtcNow ?? DateTime.UtcNow;

        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            await _cacheService.InvalidateJwtSessionAsync(userId, cancellationToken);
            await _cacheService.RevokeAccessTokenAsync(
                _currentUserService.TokenId,
                _currentUserService.TokenExpiresAtUtc,
                nowUtc,
                DefaultAccessTokenRevocationTtl,
                cancellationToken);
            // Idempotencia: si el usuario ya no existe, la sesión ya no tiene efecto
            return Result.Success();
        }

        if (request.DeviceId is { } installationId)
        {
            var device = await _deviceRepository.GetByUserAndDeviceIdAsync(userId, installationId, cancellationToken);
            if (device is { IsActive: true })
            {
                await _deviceRepository.DeactivateByTokenAsync(device.Id, device.Token, cancellationToken);
            }
        }

        user.RotateSecurityStamp();
        await _userRepository.UpdateAsync(user, cancellationToken);

        await _cacheService.InvalidateJwtSessionAsync(userId, cancellationToken);
        await _cacheService.RevokeAccessTokenAsync(
            _currentUserService.TokenId,
            _currentUserService.TokenExpiresAtUtc,
            nowUtc,
            DefaultAccessTokenRevocationTtl,
            cancellationToken);

        if (_refreshTokenRepository is not null)
        {
            await _refreshTokenRepository.RevokeAllByUserAsync(
                userId,
                nowUtc,
                "logout",
                cancellationToken);
        }

        return Result.Success();
    }
}
