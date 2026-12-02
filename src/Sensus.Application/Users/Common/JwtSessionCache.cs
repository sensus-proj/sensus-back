using Microsoft.Extensions.Logging;
using Sensus.Application.Common.Interfaces;
using Sensus.Domain.Entities;

namespace Sensus.Application.Users.Common;

/// <summary>
/// Instantánea ligera del estado de sesión del usuario almacenada en Redis/Valkey para
/// validar tokens JWT (SecurityStamp, baja lógica, estado activo y suspensión) con fallback a MongoDB.
/// </summary>
public sealed record JwtUserValidationSnapshot(
    string SecurityStamp,
    bool IsDeleted,
    bool Estatus,
    DateTime? SuspendedUntilUtc,
    bool PermanentlySuspended)
{
    public bool IsSuspended(DateTime nowUtc) =>
        PermanentlySuspended || (SuspendedUntilUtc is { } endsAt && endsAt > nowUtc);

    public static JwtUserValidationSnapshot FromUser(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new JwtUserValidationSnapshot(
            user.SecurityStamp,
            user.IsDeleted,
            user.Estatus,
            user.Suspension?.EndsAtUtc,
            user.Suspension is not null && user.Suspension.EndsAtUtc is null);
    }
}

/// <summary>
/// Claves y utilidades de invalidación en caché distribuida para sesiones JWT (Redis / Valkey).
/// </summary>
public static class JwtCacheKeys
{
    public const string EntityName = "JwtSession";
    public const string UserStatePrefix = "sensus:jwt:user:";
    public const string RevokedTokenPrefix = "sensus:jwt:revoked:";

    public static string UserState(Guid userId) => $"{UserStatePrefix}{userId:D}";

    public static string RevokedToken(string jti) => $"{RevokedTokenPrefix}{jti.Trim()}";

    /// <summary>Intentos de invalidación antes de registrar el fallo como evento de seguridad (FR-064-06).</summary>
    public const int MaxInvalidationAttempts = 3;

    public static Task<bool> InvalidateJwtSessionAsync(
        this ICacheService? cacheService,
        Guid userId,
        CancellationToken cancellationToken = default) =>
        InvalidateJwtSessionAsync(cacheService, userId, null, cancellationToken);

    /// <summary>
    /// Borra la instantánea de sesión con reintento. Si no se confirma, registra
    /// <c>SecurityAudit JwtSessionInvalidationFailed</c>; la ventana obsoleta queda acotada por el TTL
    /// <c>JwtSession</c> (Spec 064, FR-064-06 y NFR-064-04).
    /// </summary>
    public static async Task<bool> InvalidateJwtSessionAsync(
        this ICacheService? cacheService,
        Guid userId,
        ILogger? logger,
        CancellationToken cancellationToken = default)
    {
        if (cacheService is null || userId == Guid.Empty)
        {
            return true;
        }

        string key = UserState(userId);
        for (int attempt = 1; attempt <= MaxInvalidationAttempts; attempt++)
        {
            if (cacheService is not IConfirmingCacheInvalidator confirming)
            {
                await cacheService.RemoveAsync(key, cancellationToken);
                return true;
            }

            if (await confirming.TryRemoveAsync(key, cancellationToken))
            {
                return true;
            }

            if (attempt < MaxInvalidationAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), cancellationToken);
            }
        }

        logger?.LogWarning(
            "SecurityAudit JwtSessionInvalidationFailed UserId={UserId} Attempts={Attempts} Result=Failure",
            userId,
            MaxInvalidationAttempts);
        return false;
    }

    public static Task RevokeAccessTokenAsync(
        this ICacheService? cacheService,
        string? jti,
        DateTime? expiresAtUtc,
        DateTime nowUtc,
        TimeSpan fallbackTtl,
        CancellationToken cancellationToken = default)
    {
        if (cacheService is null || string.IsNullOrWhiteSpace(jti))
        {
            return Task.CompletedTask;
        }

        TimeSpan remaining = expiresAtUtc is { } exp && exp > nowUtc
            ? exp - nowUtc
            : fallbackTtl;
        if (remaining < TimeSpan.FromSeconds(1))
        {
            remaining = TimeSpan.FromSeconds(1);
        }

        return cacheService.SetAsync(RevokedToken(jti), true, remaining, cancellationToken);
    }
}
